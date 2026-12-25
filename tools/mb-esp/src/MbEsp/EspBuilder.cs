namespace ModBridge.Esp;

/// <summary>
/// Monta o <see cref="Plugin"/> a partir da descrição TOML (formato em <c>tools/mb-esp/README.md</c>). Cada tipo de
/// registro segue a ordem de subregistros que o Creation Kit grava (conferida contra o <c>Skyrim.esm</c>). Saída
/// determinística: grupos na ordem padrão do jogo, registros por form id, carimbos zerados.
/// </summary>
public sealed class EspBuilder
{
    /// <summary>Faixa de form ids de um ESL (12 bits; abaixo de 0x800 é reservado).</summary>
    public const uint EslFirst = 0x800;

    public const uint EslLast = 0xFFF;

    /// <summary>Versão do cabeçalho do Skyrim SE.</summary>
    public const float HeaderVersion = 1.71f;

    /// <summary>Ordem dos grupos de topo no Skyrim (a que o CK e o xEdit usam), só os tipos que o mb-esp gera.</summary>
    private static readonly string[] GroupOrder = ["FACT", "MGEF", "SPEL", "ARMO", "MISC", "STAT", "NPC_", "QUST", "PACK", "ARMA", "MESG"];

    /// <summary>Seções da descrição → tipo de registro.</summary>
    private static readonly (string Section, string Type)[] Sections =
    [
        ("faction", "FACT"), ("magic_effect", "MGEF"), ("spell", "SPEL"), ("static", "STAT"), ("npc", "NPC_"),
        ("quest", "QUST"), ("package", "PACK"), ("message", "MESG"), ("armor", "ARMO"), ("armor_addon", "ARMA"), ("misc", "MISC"),
    ];

    private readonly TomlTable _doc;
    private readonly FormResolver _forms;
    private readonly List<string> _masters;

    private EspBuilder(TomlTable doc, FormLock locked, bool collecting)
    {
        _doc = doc;
        var plugin = doc.OptTable("plugin") ?? throw new InvalidDataException("falta a tabela [plugin]");
        _masters = plugin.List("masters").Cast<string>().ToList();
        if (_masters.Count == 0)
        {
            throw new InvalidDataException("[plugin] masters vazio");
        }

        var own = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (var (section, _) in Sections)
        {
            foreach (var t in doc.Tables(section))
            {
                var edid = t.Str("edid");
                var id = (uint)t.Int("id");
                if (id is < EslFirst or > EslLast)
                {
                    throw new InvalidDataException($"{edid}: form id 0x{id:X3} fora da faixa ESL 0x800–0xFFF");
                }

                if (own.ContainsValue(id))
                {
                    throw new InvalidDataException($"{edid}: form id 0x{id:X3} repetido");
                }

                if (!own.TryAdd(edid, id))
                {
                    throw new InvalidDataException($"EditorID repetido: {edid}");
                }
            }
        }

        Own = own;
        _forms = new FormResolver(_masters, own, locked) { Collecting = collecting };
    }

    /// <summary>EditorID → id local dos registros da descrição.</summary>
    public IReadOnlyDictionary<string, uint> Own { get; }

    /// <summary>Gera o plugin.</summary>
    public static Plugin Build(TomlTable doc, FormLock locked) => new EspBuilder(doc, locked, collecting: false).Build();

    /// <summary>EditorIDs vanilla referenciados pela descrição (para o <c>resolve</c>).</summary>
    public static IReadOnlyCollection<string> CollectVanillaReferences(TomlTable doc)
    {
        var b = new EspBuilder(doc, new FormLock(), collecting: true);
        b.Build();
        return b._forms.Referenced;
    }

    private Plugin Build()
    {
        var records = new List<Record>();
        foreach (var t in _doc.Tables("faction")) records.Add(Faction(t));
        foreach (var t in _doc.Tables("magic_effect")) records.Add(MagicEffect(t));
        foreach (var t in _doc.Tables("spell")) records.Add(Spell(t));
        foreach (var t in _doc.Tables("static")) records.Add(Static(t));
        foreach (var t in _doc.Tables("npc")) records.Add(Npc(t));
        foreach (var t in _doc.Tables("quest")) records.Add(Quest(t));
        foreach (var t in _doc.Tables("package")) records.Add(Package(t));
        foreach (var t in _doc.Tables("message")) records.Add(Message(t));
        foreach (var t in _doc.Tables("armor")) records.Add(Armor(t));
        foreach (var t in _doc.Tables("armor_addon")) records.Add(ArmorAddon(t));
        foreach (var t in _doc.Tables("misc")) records.Add(Misc(t));

        var groups = new List<Group>();
        foreach (var type in GroupOrder)
        {
            var inGroup = records.Where(r => r.Type == type).OrderBy(r => r.FormId).ToList();
            if (inGroup.Count == 0)
            {
                continue;
            }

            var g = new Group { Label = Sig.FromString(type) };
            g.Children.AddRange(inGroup);
            groups.Add(g);
        }

        var plugin = new Plugin { Header = Header(records.Count + groups.Count) };
        plugin.Groups.AddRange(groups);
        return plugin;
    }

    private Record Header(int recordsAndGroups)
    {
        var p = _doc.OptTable("plugin")!;
        var next = Own.Count == 0 ? EslFirst : Own.Values.Max() + 1;
        var h = new Record { Type = "TES4", Flags = p.Bool("light", true) ? Record.FlagLight : 0, FormVersion = 44 };
        h.Add("HEDR", w => w.F32(HeaderVersion).I32(recordsAndGroups).U32(next));
        h.AddZString("CNAM", p.OptStr("author") ?? "ModBridge");
        if (p.OptStr("description") is { } desc)
        {
            h.AddZString("SNAM", desc);
        }

        foreach (var m in _masters)
        {
            h.AddZString("MAST", m);
            h.Add("DATA", w => w.U64(0));
        }

        return h;
    }

    private Record NewRecord(string type, TomlTable t, uint flags = 0)
    {
        t.Path = $"{type} {t.Str("edid")}";
        var r = new Record { Type = type, FormId = _forms.OwnIndex << 24 | (uint)t.Int("id"), Flags = flags };
        r.AddZString("EDID", t.Str("edid"));
        return r;
    }

    // ------------------------------------------------------------------ FACT

    private static readonly Dictionary<string, uint> FactionFlags = new()
    {
        ["hidden"] = 0x1, ["special_combat"] = 0x2, ["track_crime"] = 0x40, ["ignore_murder"] = 0x80,
        ["ignore_assault"] = 0x100, ["ignore_stealing"] = 0x200, ["ignore_trespass"] = 0x400,
        ["do_not_report_crimes"] = 0x800, ["crime_gold_defaults"] = 0x1000, ["ignore_pickpocket"] = 0x2000,
        ["vendor"] = 0x4000, ["can_be_owner"] = 0x8000, ["ignore_werewolf"] = 0x10000,
    };

    private Record Faction(TomlTable t)
    {
        var r = NewRecord("FACT", t);
        if (t.OptStr("name") is { } name)
        {
            r.AddZString("FULL", name);
        }

        r.Add("DATA", w => w.U32(Flags(t, "flags", FactionFlags)));
        // Valores de crime padrão do CK (prender, atacar à vista; o resto zero).
        r.Add("CRVA", w => w.U8(1).U8(1).Zeros(18));
        foreach (var rank in t.List("ranks"))
        {
            r.Add("RNAM", w => w.I32((int)(long)rank));
        }

        r.Add("VENV", w => w.Zeros(12));
        return r;
    }

    // ------------------------------------------------------------------ MGEF

    private static readonly Dictionary<string, uint> EffectFlags = new()
    {
        ["hostile"] = 0x1, ["recover"] = 0x2, ["detrimental"] = 0x4, ["snap_to_navmesh"] = 0x8,
        ["no_hit_event"] = 0x10, ["dispel_with_keywords"] = 0x100, ["no_duration"] = 0x200,
        ["no_magnitude"] = 0x400, ["no_area"] = 0x800, ["fx_persist"] = 0x1000, ["gory_visuals"] = 0x4000,
        ["hide_in_ui"] = 0x8000, ["no_recast"] = 0x20000, ["power_affects_magnitude"] = 0x200000,
        ["power_affects_duration"] = 0x400000, ["painless"] = 0x4000000, ["no_hit_effect"] = 0x8000000,
        ["no_death_dispel"] = 0x10000000,
    };

    private static readonly Dictionary<string, uint> Archetypes = new() { ["value_modifier"] = 0, ["script"] = 1 };

    private static readonly Dictionary<string, uint> CastingTypes = new()
    {
        ["constant"] = 0, ["fire_and_forget"] = 1, ["concentration"] = 2,
    };

    private static readonly Dictionary<string, uint> Deliveries = new()
    {
        ["self"] = 0, ["touch"] = 1, ["aimed"] = 2, ["target_actor"] = 3, ["target_location"] = 4,
    };

    private Record MagicEffect(TomlTable t)
    {
        var r = NewRecord("MGEF", t);
        AddScripts(r, t, null);
        r.AddZString("FULL", t.Str("name"));
        r.AddFormId("MDOB", 0);
        var flags = Flags(t, "flags", EffectFlags);
        var archetype = Enum(t, "archetype", Archetypes);
        var casting = Enum(t, "casting", CastingTypes);
        var delivery = Enum(t, "delivery", Deliveries);
        r.Add("DATA", w =>
        {
            w.U32(flags).F32((float)(t.OptFloat("base_cost") ?? 0)).U32(0) // custo base, item associado
                .I32(-1).I32(-1) // habilidade, resistência
                .U16(0).U16(0) // contra-efeitos, enchimento
                .U32(0).F32(0).U32(0).U32(0) // luz, peso do afunilamento, shader de golpe, shader de encantamento
                .U32(0).U32(0).F32(0) // nível mínimo, área, tempo de conjuração
                .F32(0).F32(0).F32(0) // curva e duração do afunilamento, peso do 2º atributo
                .U32(archetype).I32(-1) // arquétipo, atributo principal
                .U32(0).U32(0) // projétil, explosão
                .U32(casting).U32(delivery).I32(-1) // tipo de conjuração, entrega, 2º atributo
                .U32(0).U32(0).U32(0) // arte de conjuração, arte de golpe, dados de impacto
                .F32(0).U32(0).F32(1) // uso de habilidade, arte dupla, escala dupla
                .U32(0).U32(0).U32(0) // arte de encantamento, visuais
                .U32(0).U32(0).U32(0) // habilidade equipada, modificador de imagem, perk
                .U32(1) // nível de som da conjuração (normal)
                .F32(0).F32(0); // pontuação e atraso da IA para efeito de script
        });
        r.AddZString("DNAM", t.OptStr("description") ?? string.Empty);
        return r;
    }

    // ------------------------------------------------------------------ SPEL

    private static readonly Dictionary<string, uint> SpellTypes = new()
    {
        ["spell"] = 0, ["disease"] = 1, ["power"] = 2, ["lesser_power"] = 3, ["ability"] = 4, ["poison"] = 5,
        ["addiction"] = 10, ["voice"] = 11,
    };

    private Record Spell(TomlTable t)
    {
        var r = NewRecord("SPEL", t);
        r.Add("OBND", w => w.Zeros(12));
        r.AddZString("FULL", t.Str("name"));
        r.AddFormId("MDOB", 0);
        r.AddFormId("ETYP", Ref(t.Str("equip_type"), "EQUP"));
        r.AddZString("DESC", t.OptStr("description") ?? string.Empty);
        var type = Enum(t, "type", SpellTypes);
        var casting = Enum(t, "casting", CastingTypes);
        var delivery = Enum(t, "delivery", Deliveries);
        r.Add("SPIT", w => w
            .U32((uint)(t.OptInt("cost") ?? 0))
            .U32(t.Bool("manual_cost", true) ? 1u : 0u)
            .U32(type)
            .F32((float)(t.OptFloat("charge_time") ?? 0))
            .U32(casting).U32(delivery)
            .F32((float)(t.OptFloat("cast_duration") ?? 0))
            .F32((float)(t.OptFloat("range") ?? 0))
            .U32(0));
        foreach (var e in t.Tables("effects"))
        {
            r.AddFormId("EFID", Ref(e.Str("effect"), "MGEF"));
            r.Add("EFIT", w => w
                .F32((float)(e.OptFloat("magnitude") ?? 0))
                .U32((uint)(e.OptInt("area") ?? 0))
                .U32((uint)(e.OptInt("duration") ?? 0)));
        }

        return r;
    }

    // ------------------------------------------------------------------ STAT

    private Record Static(TomlTable t)
    {
        var r = NewRecord("STAT", t, t.Bool("marker", false) ? Record.FlagMarker : 0);
        AddBounds(r, t);
        r.AddZString("MODL", t.Str("model"));
        r.Add("DNAM", w => w.F32((float)(t.OptFloat("max_angle") ?? 90)).U32(0));
        return r;
    }

    // ------------------------------------------------------------------ MISC (item sem uso próprio: pega-se, larga-se, vende-se)

    private Record Misc(TomlTable t)
    {
        var r = NewRecord("MISC", t);
        AddBounds(r, t);
        r.AddZString("FULL", t.Str("name"));
        r.AddZString("MODL", t.Str("model"));
        r.Add("DATA", w => w.I32((int)(t.OptInt("value") ?? 0)).F32((float)(t.OptFloat("weight") ?? 0)));
        return r;
    }

    // ------------------------------------------------------------------ NPC_

    private static readonly Dictionary<string, uint> NpcFlags = new()
    {
        ["female"] = 0x1, ["essential"] = 0x2, ["chargen_preset"] = 0x4, ["respawn"] = 0x8, ["auto_calc"] = 0x10,
        ["unique"] = 0x20, ["no_stealth_meter"] = 0x40, ["pc_level_mult"] = 0x80, ["protected"] = 0x800,
        ["summonable"] = 0x4000, ["no_bleed"] = 0x10000, ["opposite_gender_anims"] = 0x80000,
        ["simple_actor"] = 0x100000, ["ghost"] = 0x20000000, ["invulnerable"] = 0x80000000,
    };

    private static readonly Dictionary<string, uint> TemplateFlags = new()
    {
        ["traits"] = 0x1, ["stats"] = 0x2, ["factions"] = 0x4, ["spells"] = 0x8, ["ai_data"] = 0x10,
        ["ai_packages"] = 0x20, ["base_data"] = 0x80, ["inventory"] = 0x100, ["script"] = 0x200,
        ["def_pack_list"] = 0x400, ["attack_data"] = 0x800, ["keywords"] = 0x1000,
    };

    private Record Npc(TomlTable t)
    {
        var r = NewRecord("NPC_", t);
        AddScripts(r, t, null);
        AddBounds(r, t);
        var flags = Flags(t, "flags", NpcFlags);
        var levelMult = (flags & NpcFlags["pc_level_mult"]) != 0;
        r.Add("ACBS", w => w
            .U32(flags)
            .I16(0).I16(0) // magia e vigor (deslocamento)
            .U16(levelMult ? (ushort)Math.Round((t.OptFloat("level_mult") ?? 1) * 1000) : (ushort)(t.OptInt("level") ?? 1))
            .U16((ushort)(t.OptInt("calc_min") ?? 1))
            .U16((ushort)(t.OptInt("calc_max") ?? 0))
            .U16((ushort)(t.OptInt("speed_mult") ?? 100))
            .I16((short)(t.OptInt("disposition") ?? 35))
            .U16((ushort)Flags(t, "template_flags", TemplateFlags))
            .I16(0) // vida (deslocamento)
            .U16(0)); // sangramento
        foreach (var f in t.List("factions"))
        {
            var pair = (List<object>)f;
            var faction = Ref((string)pair[0], "FACT");
            var rank = (sbyte)(long)pair[1];
            r.Add("SNAM", w => w.U32(faction).I8(rank).Zeros(3));
        }

        if (t.OptStr("voice") is { } voice)
        {
            r.AddFormId("VTCK", Ref(voice, "VTYP"));
        }

        if (t.OptStr("template") is { } template)
        {
            r.AddFormId("TPLT", Ref(template, "NPC_"));
        }

        r.AddFormId("RNAM", Ref(t.Str("race"), "RACE"));
        if (t.OptStr("skin") is { } skin)
        {
            // Pele (WNAM). Com template_flags "traits", o jogo usa a do template (ver tools/mb-avatar/SPIKE.md).
            r.AddFormId("WNAM", Ref(skin, "ARMO"));
        }

        var items = t.List("items");
        if (items.Count > 0)
        {
            r.Add("COCT", w => w.U32((uint)items.Count));
            foreach (var item in items)
            {
                var pair = (List<object>)item;
                var form = Ref((string)pair[0]);
                var count = (int)(long)pair[1];
                r.Add("CNTO", w => w.U32(form).I32(count));
            }
        }

        var ai = t.OptTable("ai") ?? new TomlTable();
        r.Add("AIDT", w => w
            .U8((byte)(ai.OptInt("aggression") ?? 0))
            .U8((byte)(ai.OptInt("confidence") ?? 2))
            .U8((byte)(ai.OptInt("energy") ?? 50))
            .U8((byte)(ai.OptInt("morality") ?? 3))
            .U8((byte)(ai.OptInt("mood") ?? 0))
            .U8((byte)(ai.OptInt("assistance") ?? 1))
            .U8(0).U8(0) // comportamento do raio de agressão, enchimento
            .U32(0).U32(0).U32(0)); // avisar, avisar/atacar, atacar
        foreach (var pkg in t.List("packages"))
        {
            r.AddFormId("PKID", Ref((string)pkg, "PACK"));
        }

        r.AddFormId("CNAM", Ref(t.Str("class"), "CLAS"));
        r.AddZString("FULL", t.Str("name"));
        if (t.OptStr("short_name") is { } shortName)
        {
            r.AddZString("SHRT", shortName);
        }

        r.Add("DATA", []);
        var stats = t.OptTable("stats") ?? new TomlTable();
        r.Add("DNAM", w =>
        {
            for (var i = 0; i < 18; i++)
            {
                w.U8((byte)(stats.OptInt("skill") ?? 15));
            }

            w.Zeros(18) // modificadores das habilidades
                .U16((ushort)(stats.OptInt("health") ?? 100))
                .U16((ushort)(stats.OptInt("magicka") ?? 50))
                .U16((ushort)(stats.OptInt("stamina") ?? 50))
                .U16(0)
                .F32(0) // distância "far away"
                .U8(1) // armas sacadas
                .U8(0).U8(1).U8(0); // enchimento (como o CK grava)
        });
        r.Add("NAM5", w => w.U8(0xFF).U8(0));
        r.Add("NAM6", w => w.F32((float)(t.OptFloat("height") ?? 1)));
        r.Add("NAM7", w => w.F32((float)(t.OptFloat("weight") ?? 50)));
        r.Add("NAM8", w => w.U32(1)); // nível de som: normal
        if (t.OptStr("outfit") is { } outfit)
        {
            r.AddFormId("DOFT", Ref(outfit, "OTFT"));
        }

        return r;
    }

    // ------------------------------------------------------------------ QUST

    private static readonly Dictionary<string, uint> QuestFlags = new()
    {
        ["start_game_enabled"] = 0x1, ["allow_repeated_stages"] = 0x8, ["starts_enabled"] = 0x10,
        ["run_once"] = 0x100, ["exclude_from_dialogue_export"] = 0x200, ["warn_on_alias_fill_failure"] = 0x400,
    };

    private static readonly Dictionary<string, uint> AliasFlags = new()
    {
        ["reserves_reference"] = 0x1, ["optional"] = 0x2, ["quest_object"] = 0x4, ["allow_reuse"] = 0x8,
        ["allow_dead"] = 0x10, ["loaded_area_only"] = 0x20, ["essential"] = 0x40, ["allow_disabled"] = 0x80,
        ["stores_text"] = 0x100, ["allow_reserved"] = 0x200, ["protected"] = 0x400, ["allow_destroyed"] = 0x1000,
        ["initially_disabled"] = 0x8000, ["allow_cleared"] = 0x10000, ["clear_names_when_removed"] = 0x20000,
    };

    private Record Quest(TomlTable t)
    {
        var r = NewRecord("QUST", t);
        var aliases = t.Tables("alias").ToList();
        AddScripts(r, t, aliases);
        if (t.OptStr("name") is { } name)
        {
            r.AddZString("FULL", name);
        }

        r.Add("DNAM", w => w
            .U16((ushort)Flags(t, "flags", QuestFlags))
            .U8((byte)(t.OptInt("priority") ?? 50))
            .U8(0).U32(0)
            .U32((uint)(t.OptInt("type") ?? 0)));
        r.Add("NEXT", []);
        var ids = aliases.Select(a => (int)a.Int("id")).ToList();
        if (ids.Distinct().Count() != ids.Count)
        {
            throw new InvalidDataException($"{t.Path}: ids de alias repetidos");
        }

        r.Add("ANAM", w => w.U32(ids.Count == 0 ? 0u : (uint)ids.Max() + 1));
        foreach (var a in aliases)
        {
            r.Add("ALST", w => w.U32((uint)a.Int("id")));
            r.AddZString("ALID", a.Str("name"));
            r.Add("FNAM", w => w.U32(Flags(a, "flags", AliasFlags)));
            if (a.OptStr("forced") is { } forced)
            {
                r.AddFormId("ALFR", Ref(forced));
            }

            foreach (var f in a.List("factions"))
            {
                r.AddFormId("ALFC", Ref((string)f, "FACT"));
            }

            foreach (var p in a.List("packages"))
            {
                r.AddFormId("ALPC", Ref((string)p, "PACK"));
            }

            r.AddFormId("VTCK", 0);
            r.Add("ALED", []);
        }

        return r;
    }

    // ------------------------------------------------------------------ PACK

    private Record Package(TomlTable t)
    {
        var r = NewRecord("PACK", t);
        r.Add("PKDT", Hex(t.Str("pkdt"), 12, "pkdt"));
        r.Add("PSDT", Hex(t.OptStr("psdt") ?? "FFFF00FFFF00000000000000", 12, "psdt"));
        AddConditions(r, t);
        if (t.OptStr("owner_quest") is { } quest)
        {
            r.AddFormId("QNAM", Ref(quest, "QUST"));
        }

        var inputs = t.Tables("inputs").ToList();
        var template = Ref(t.Str("template"), "PACK");
        r.Add("PKCU", w => w.U32((uint)inputs.Count).U32(template).U32((uint)t.Int("template_version")));
        foreach (var input in inputs)
        {
            var type = input.Str("type");
            r.AddZString("ANAM", type);
            switch (type)
            {
                case "Bool":
                    r.Add("CNAM", w => w.U8(input.Bool("value", false) ? (byte)1 : (byte)0));
                    break;
                case "Float":
                    r.Add("CNAM", w => w.F32((float)input.Float("value")));
                    break;
                case "Int":
                    r.Add("CNAM", w => w.I32((int)input.Int("value")));
                    break;
                case "SingleRef":
                    // Alvo "referência específica" (tipo 0) com contagem 0.
                    r.Add("PTDA", w => w.U32(0).U32(Ref(input.Str("ref"))).U32(0));
                    break;
                case "Location":
                    r.Add("PLDT", w => w
                        .I32((int)input.Int("location_type"))
                        .U32(input.OptStr("ref") is { } lr ? Ref(lr) : 0)
                        .I32((int)(input.OptInt("radius") ?? 0)));
                    break;
                default:
                    throw new InvalidDataException($"{t.Path}: entrada de pacote não suportada: {type}");
            }
        }

        foreach (var u in t.List("unam"))
        {
            r.Add("UNAM", w => w.U8((byte)(long)u));
        }

        r.Add("XNAM", w => w.U8((byte)t.Int("xnam")));
        foreach (var ev in new[] { "POBA", "POEA", "POCA" })
        {
            r.Add(ev, []);
            r.AddFormId("INAM", 0);
            r.Add("PDTO", w => w.U32(0).U32(0));
        }

        return r;
    }

    // ------------------------------------------------------------------ MESG

    private Record Message(TomlTable t)
    {
        var r = NewRecord("MESG", t);
        r.AddZString("DESC", t.Str("text"));
        if (t.OptStr("title") is { } title)
        {
            r.AddZString("FULL", title);
        }

        r.AddFormId("INAM", 0);
        var box = t.Bool("message_box", true);
        r.Add("DNAM", w => w.U32(box ? 1u : 0u));
        if (!box)
        {
            r.Add("TNAM", w => w.U32((uint)(t.OptInt("display_time") ?? 2)));
        }

        foreach (var button in t.List("buttons"))
        {
            r.AddZString("ITXT", (string)button);
        }

        return r;
    }

    // ------------------------------------------------------------------ ARMO / ARMA (avatares baked, 0x820+)

    private static readonly Dictionary<string, uint> ArmorTypes = new() { ["light"] = 0, ["heavy"] = 1, ["clothing"] = 2 };

    private static readonly Dictionary<string, uint> ArmorFlags = new() { ["non_playable"] = 0x4 };

    /// <summary>Máscara dos slots bípedes: slot N (30–61) → bit N−30.</summary>
    private static uint BipedMask(TomlTable t)
    {
        uint mask = 0;
        foreach (var o in t.List("biped_slots"))
        {
            var slot = (long)o;
            if (slot is < 30 or > 61)
            {
                throw new InvalidDataException($"{t.Path}: slot bípede fora de 30–61: {slot}");
            }

            mask |= 1u << (int)(slot - 30);
        }

        return mask;
    }

    private Record Armor(TomlTable t)
    {
        var r = NewRecord("ARMO", t, Flags(t, "flags", ArmorFlags));
        AddBounds(r, t);
        if (t.OptStr("name") is { } name)
        {
            r.AddZString("FULL", name);
        }

        var slots = BipedMask(t);
        var type = t.ContainsKey("armor_type") ? Enum(t, "armor_type", ArmorTypes) : 2u;
        r.Add("BOD2", w => w.U32(slots).U32(type));
        r.AddFormId("RNAM", Ref(t.Str("race"), "RACE"));
        r.AddZString("DESC", t.OptStr("description") ?? string.Empty);
        foreach (var addon in t.List("addons"))
        {
            r.AddFormId("MODL", Ref((string)addon, "ARMA"));
        }

        r.Add("DATA", w => w.I32((int)(t.OptInt("value") ?? 0)).F32((float)(t.OptFloat("weight") ?? 0)));
        r.Add("DNAM", w => w.I32((int)Math.Round((t.OptFloat("armor_rating") ?? 0) * 100)));
        return r;
    }

    private Record ArmorAddon(TomlTable t)
    {
        var r = NewRecord("ARMA", t);
        var slots = BipedMask(t);
        var type = t.ContainsKey("armor_type") ? Enum(t, "armor_type", ArmorTypes) : 2u;
        r.Add("BOD2", w => w.U32(slots).U32(type));
        r.AddFormId("RNAM", Ref(t.Str("race"), "RACE"));
        var priority = t.OptTable("priority") ?? new TomlTable();
        var slider = t.OptTable("weight_slider") ?? new TomlTable();
        r.Add("DNAM", w => w
            .U8((byte)(priority.OptInt("male") ?? 0))
            .U8((byte)(priority.OptInt("female") ?? 0))
            .U8(slider.Bool("male", false) ? (byte)2 : (byte)0)
            .U8(slider.Bool("female", false) ? (byte)2 : (byte)0)
            .U8(2).U8(0) // desconhecido (como o vanilla)
            .U8(0).U8(0x17) // valor do som de detecção, desconhecido (como o vanilla)
            .F32(0)); // ajuste da arma
        if (t.OptStr("male_model") is { } male)
        {
            r.AddZString("MOD2", male);
        }

        if (t.OptStr("female_model") is { } female)
        {
            r.AddZString("MOD3", female);
        }

        if (t.OptStr("male_model_1st") is { } male1)
        {
            r.AddZString("MOD4", male1);
        }

        if (t.OptStr("female_model_1st") is { } female1)
        {
            r.AddZString("MOD5", female1);
        }

        foreach (var race in t.List("additional_races"))
        {
            r.AddFormId("MODL", Ref((string)race, "RACE"));
        }

        return r;
    }

    // ------------------------------------------------------------------ partes comuns

    private static readonly Dictionary<string, ushort> ConditionFunctions = new()
    {
        ["GetIsID"] = 72, ["GetInFaction"] = 71, ["GetFactionRank"] = 73, ["GetDead"] = 46,
    };

    private static readonly Dictionary<string, byte> ConditionOps = new()
    {
        ["=="] = 0x00, ["!="] = 0x20, [">"] = 0x40, [">="] = 0x60, ["<"] = 0x80, ["<="] = 0xA0,
    };

    private void AddConditions(Record r, TomlTable t)
    {
        foreach (var c in t.Tables("conditions"))
        {
            var fn = c.Str("function");
            if (!ConditionFunctions.TryGetValue(fn, out var index))
            {
                throw new InvalidDataException($"{t.Path}: função de condição não suportada: {fn}");
            }

            if (!ConditionOps.TryGetValue(c.OptStr("op") ?? "==", out var op))
            {
                throw new InvalidDataException($"{t.Path}: operador inválido: {c.OptStr("op")}");
            }

            var param = c.OptStr("form") is { } form ? Ref(form) : 0u;
            var or = c.Bool("or", false) ? (byte)0x01 : (byte)0;
            r.Add("CTDA", w => w
                .U8((byte)(op | or)).Zeros(3)
                .F32((float)c.Float("value"))
                .U16(index).U16(0)
                .U32(param).U32(0)
                .U32(0) // executa no sujeito
                .U32(0) // referência
                .I32(-1));
        }
    }

    private void AddScripts(Record r, TomlTable t, List<TomlTable>? aliases)
    {
        var scripts = ParseScripts(t);
        var aliasScripts = aliases?
            .Select(a => (Id: (int)a.Int("id"), Scripts: ParseScripts(a)))
            .Where(a => a.Scripts.Count > 0)
            .ToList();
        if (scripts.Count == 0 && (aliasScripts is null || aliasScripts.Count == 0))
        {
            return;
        }

        var vmad = new Vmad();
        vmad.Scripts.AddRange(scripts);
        if (aliases is not null)
        {
            vmad.Aliases = [];
            foreach (var (id, list) in aliasScripts!)
            {
                var va = new VmadAlias(r.FormId, id);
                va.Scripts.AddRange(list);
                vmad.Aliases.Add(va);
            }
        }

        r.Add("VMAD", vmad.Encode());
    }

    /// <summary><c>script = "Nome"</c> + <c>properties = { Nome = { form = ".." } | { int = 1 } | ... }</c>.</summary>
    private List<VmadScript> ParseScripts(TomlTable t)
    {
        var list = new List<VmadScript>();
        if (t.OptStr("script") is not { } name)
        {
            return list;
        }

        var script = new VmadScript(name);
        foreach (var (propName, raw) in (t.OptTable("properties") ?? new TomlTable()).OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var p = raw as TomlTable ?? throw new InvalidDataException($"{t.Path}: propriedade {propName} deveria ser tabela");
            VmadProperty prop;
            if (p.OptStr("form") is { } form)
            {
                prop = new VmadProperty(propName, VmadType.Object, new VmadObject(Ref(form)));
            }
            else if (p.OptInt("alias") is { } alias)
            {
                // Propriedade que aponta para um alias da própria quest.
                prop = new VmadProperty(propName, VmadType.Object, new VmadObject(_forms.OwnIndex << 24 | (uint)t.Int("id"), (short)alias));
            }
            else if (p.OptInt("int") is { } i)
            {
                prop = new VmadProperty(propName, VmadType.Int, (int)i);
            }
            else if (p.OptFloat("float") is { } f)
            {
                prop = new VmadProperty(propName, VmadType.Float, (float)f);
            }
            else if (p.ContainsKey("bool"))
            {
                prop = new VmadProperty(propName, VmadType.Bool, p.Bool("bool", false));
            }
            else if (p.OptStr("string") is { } s)
            {
                prop = new VmadProperty(propName, VmadType.String, s);
            }
            else
            {
                throw new InvalidDataException($"{t.Path}: propriedade {propName} sem valor (form/alias/int/float/bool/string)");
            }

            script.Properties.Add(prop);
        }

        list.Add(script);
        return list;
    }

    private static void AddBounds(Record r, TomlTable t)
    {
        var b = t.List("bounds");
        if (b.Count is not (0 or 6))
        {
            throw new InvalidDataException($"{t.Path}: bounds precisa de 6 números (x1 y1 z1 x2 y2 z2)");
        }

        r.Add("OBND", w =>
        {
            for (var i = 0; i < 6; i++)
            {
                w.I16(b.Count == 0 ? (short)0 : (short)(long)b[i]);
            }
        });
    }

    private uint Ref(string reference, string? expectedType = null) => _forms.Resolve(reference, expectedType);

    private static uint Flags(TomlTable t, string key, Dictionary<string, uint> names)
    {
        uint value = 0;
        foreach (var f in t.List(key))
        {
            var name = f as string ?? throw new InvalidDataException($"{t.Path}: {key} deveria ser lista de nomes");
            if (!names.TryGetValue(name, out var bit))
            {
                throw new InvalidDataException($"{t.Path}: flag desconhecida em {key}: {name}");
            }

            value |= bit;
        }

        return value;
    }

    private static uint Enum(TomlTable t, string key, Dictionary<string, uint> names)
    {
        var name = t.Str(key);
        return names.TryGetValue(name, out var v) ? v : throw new InvalidDataException($"{t.Path}: valor inválido em {key}: {name}");
    }

    private static byte[] Hex(string text, int length, string what)
    {
        var bytes = Convert.FromHexString(text.Replace(" ", string.Empty));
        if (bytes.Length != length)
        {
            throw new InvalidDataException($"{what}: esperado {length} bytes, achado {bytes.Length}");
        }

        return bytes;
    }
}
