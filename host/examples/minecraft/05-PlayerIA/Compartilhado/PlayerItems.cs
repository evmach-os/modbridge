// PlayerItems — os ITENS em português: apelidos ("madeira", "picareta de pedra", "ferro") → IDs do Minecraft, contagem
// na mochila, a progressão das picaretas e os ALVOS do "obter"/"minerar" (o que procurar, em que camada, com que
// ferramenta).
//
// Os apelidos valem em todo lugar: nos argumentos das habilidades, nas condições das receitas ("tem:ferro>=3",
// "tem:picareta_pedra") e no que a IA escreve. "picareta de pedra", "picareta_pedra" e "Picareta de Pedra" são o mesmo.
// Um GRUPO conta vários IDs juntos: "madeira" = qualquer tronco; "pedra" = pedregulho (e o de ardósia); "ferro" = ferro
// bruto + lingote + minério; "blocos" = o que serve para fechar um abrigo (pedra, terra, tábuas). As picaretas contam
// "esta OU melhor": quem tem picareta de ferro também "tem:picareta_pedra" — assim as receitas pulam o que já foi feito.
// Um ID ("minecraft:torch" ou "torch") também vale.
//
// Números do Minecraft: picareta de madeira minera pedra e carvão; de pedra, ferro, cobre e lápis; de ferro, ouro,
// diamante, redstone e esmeralda. Camadas: ferro mais comum por volta de y 16 (e nas montanhas); diamante perto de
// y −58 (a partir de y 16 para baixo); abaixo de y 0 é ardósia (mais lenta de cavar).

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>Uma quantidade de um item.</summary>
public sealed record ItemAmount(string Id, int Count);

/// <summary>
/// Um alvo do "obter"/"minerar": a chave (para a memória e as condições), o alvo do scan do jogo, o nome falado, o grupo
/// que conta o que já tem, a picareta mínima (0 = mão), a melhor camada (y; nulo = qualquer) e se fica no subsolo.
/// </summary>
public sealed record ObtainTarget(string Key, string Scan, string Label, string CountKey, int Tier, int? BestY, bool Underground);

public static class PlayerItems
{
    // Grupos: apelidos (já simplificados) → nome falado e quem conta.
    private static readonly (string[] Aliases, string Label, Func<InventoryItem, bool> Match)[] Groups =
    [
        (["madeira", "madeiras", "tronco", "troncos", "lenha", "arvore"], "madeira", i => PathOf(i.Id).EndsWith("_log", StringComparison.Ordinal) || PathOf(i.Id).EndsWith("_stem", StringComparison.Ordinal)),
        (["tabuas", "tabua", "tabuas_madeira"], "tábuas", i => PathOf(i.Id).EndsWith("_planks", StringComparison.Ordinal)),
        (["graveto", "gravetos", "vareta", "varetas"], "gravetos", i => PathOf(i.Id) == "stick"),
        (["pedra", "pedras", "pedregulho", "pedregulhos"], "pedra", i => PathOf(i.Id) is "cobblestone" or "cobbled_deepslate" or "blackstone" or "stone" or "deepslate"),
        (["terra"], "terra", i => PathOf(i.Id) is "dirt" or "coarse_dirt" or "rooted_dirt"),
        (["blocos", "bloco"], "blocos", i => IsBuildingBlock(PathOf(i.Id))),
        (["carvao", "carvoes"], "carvão", i => PathOf(i.Id) is "coal" or "charcoal"),
        (["ferro", "ferros"], "ferro", i => PathOf(i.Id) is "raw_iron" or "iron_ingot" or "iron_ore" or "deepslate_iron_ore"),
        (["ferro_bruto"], "ferro bruto", i => PathOf(i.Id) is "raw_iron" or "iron_ore" or "deepslate_iron_ore"),
        (["lingote_ferro", "lingotes_ferro", "lingote"], "lingote de ferro", i => PathOf(i.Id) == "iron_ingot"),
        (["cobre"], "cobre", i => PathOf(i.Id) is "raw_copper" or "copper_ingot" or "copper_ore" or "deepslate_copper_ore"),
        (["ouro"], "ouro", i => PathOf(i.Id) is "raw_gold" or "gold_ingot" or "gold_ore" or "deepslate_gold_ore"),
        (["diamante", "diamantes"], "diamante", i => PathOf(i.Id) is "diamond" or "diamond_ore" or "deepslate_diamond_ore"),
        (["redstone"], "redstone", i => PathOf(i.Id) is "redstone" or "redstone_ore" or "deepslate_redstone_ore"),
        (["lapis", "lapis_lazuli"], "lápis-lazúli", i => PathOf(i.Id) is "lapis_lazuli" or "lapis_ore" or "deepslate_lapis_ore"),
        (["esmeralda", "esmeraldas"], "esmeralda", i => PathOf(i.Id) is "emerald" or "emerald_ore" or "deepslate_emerald_ore"),
        (["comida"], "comida", i => i.Is(ItemKinds.Food)),
        (["tocha", "tochas"], "tochas", i => PathOf(i.Id) == "torch"),
        (["mesa", "mesa_trabalho", "bancada"], "mesa de trabalho", i => PathOf(i.Id) == "crafting_table"),
        (["fornalha", "forno"], "fornalha", i => PathOf(i.Id) == "furnace"),
        (["bau", "baus"], "baú", i => PathOf(i.Id) == "chest"),
        (["espada"], "espada", i => i.Is(ItemKinds.Sword) || PathOf(i.Id).EndsWith("_sword", StringComparison.Ordinal)),
        (["machado"], "machado", i => PathOf(i.Id).EndsWith("_axe", StringComparison.Ordinal)),
        (["escudo"], "escudo", i => i.Is(ItemKinds.Shield) || PathOf(i.Id) == "shield"),
        (["arco"], "arco", i => i.Is(ItemKinds.Bow) || PathOf(i.Id) == "bow"),
        (["flecha", "flechas"], "flechas", i => i.Is(ItemKinds.Arrow) || PathOf(i.Id) == "arrow"),
        (["balde"], "balde", i => PathOf(i.Id) == "bucket"),
        (["areia"], "areia", i => PathOf(i.Id) == "sand"),
        (["cascalho"], "cascalho", i => PathOf(i.Id) == "gravel"),
    ];

    // Picaretas: apelido → degrau mínimo (conta "esta ou melhor").
    private static readonly Dictionary<string, int> PickaxeAliases = new(StringComparer.Ordinal)
    {
        ["picareta"] = 1,
        ["picaretas"] = 1,
        ["picareta_madeira"] = 1,
        ["picareta_pedra"] = 2,
        ["picareta_ferro"] = 3,
        ["picareta_diamante"] = 4,
    };

    // Itens que se fabricam pelo nome.
    private static readonly (string[] Aliases, string Id)[] CraftNames =
    [
        (["mesa", "mesa_trabalho", "bancada"], "minecraft:crafting_table"),
        (["fornalha", "forno"], "minecraft:furnace"),
        (["bau", "baus"], "minecraft:chest"),
        (["tocha", "tochas"], "minecraft:torch"),
        (["graveto", "gravetos", "vareta", "varetas"], "minecraft:stick"),
        (["balde"], "minecraft:bucket"),
        (["escudo"], "minecraft:shield"),
        (["porta"], "minecraft:oak_door"),
        (["escada_mao", "escadas_mao"], "minecraft:ladder"),
    ];

    private static readonly Dictionary<string, string> Pieces = new(StringComparer.Ordinal)
    {
        ["picareta"] = "pickaxe",
        ["espada"] = "sword",
        ["machado"] = "axe",
        ["pa"] = "shovel",
        ["enxada"] = "hoe",
        ["capacete"] = "helmet",
        ["peitoral"] = "chestplate",
        ["calca"] = "leggings",
        ["calcas"] = "leggings",
        ["botas"] = "boots",
    };

    private static readonly Dictionary<string, string> Materials = new(StringComparer.Ordinal)
    {
        ["madeira"] = "wooden",
        ["pedra"] = "stone",
        ["ferro"] = "iron",
        ["ouro"] = "golden",
        ["diamante"] = "diamond",
        ["couro"] = "leather",
    };

    // Nomes falados dos IDs mais comuns (o resto: o caminho do ID com espaços).
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["oak_log"] = "tronco de carvalho",
        ["stick"] = "graveto",
        ["crafting_table"] = "mesa de trabalho",
        ["furnace"] = "fornalha",
        ["chest"] = "baú",
        ["torch"] = "tocha",
        ["cobblestone"] = "pedregulho",
        ["cobbled_deepslate"] = "pedregulho de ardósia",
        ["dirt"] = "terra",
        ["coal"] = "carvão",
        ["charcoal"] = "carvão vegetal",
        ["raw_iron"] = "ferro bruto",
        ["iron_ingot"] = "lingote de ferro",
        ["raw_gold"] = "ouro bruto",
        ["gold_ingot"] = "lingote de ouro",
        ["raw_copper"] = "cobre bruto",
        ["copper_ingot"] = "lingote de cobre",
        ["diamond"] = "diamante",
        ["emerald"] = "esmeralda",
        ["lapis_lazuli"] = "lápis-lazúli",
        ["redstone"] = "redstone",
        ["wooden_pickaxe"] = "picareta de madeira",
        ["stone_pickaxe"] = "picareta de pedra",
        ["iron_pickaxe"] = "picareta de ferro",
        ["diamond_pickaxe"] = "picareta de diamante",
        ["bread"] = "pão",
        ["beef"] = "carne crua",
        ["cooked_beef"] = "bife",
        ["porkchop"] = "costeleta crua",
        ["cooked_porkchop"] = "costeleta assada",
        ["chicken"] = "frango cru",
        ["cooked_chicken"] = "frango assado",
        ["mutton"] = "carneiro cru",
        ["cooked_mutton"] = "carneiro assado",
        ["apple"] = "maçã",
        ["shield"] = "escudo",
        ["bow"] = "arco",
        ["arrow"] = "flecha",
    };

    private static readonly HashSet<string> Fillers = new(StringComparer.Ordinal) { "de", "do", "da", "dos", "das", "um", "uma", "o", "a", "os", "as" };

    private static readonly Regex TextItem = new(@"^(?<id>\S+?)\s*[x×*]\s*(?<n>\d+)$|^(?<n>\d+)\s*[x×*]?\s+(?<id>\S+)$", RegexOptions.CultureInvariant);

    // ------------------------------------------------------------------ alvos do obter / minerar

    /// <summary>
    /// "ferro" → procura "iron" (o vocabulário do host: VoxelGame), conta "ferro", picareta de pedra, melhor camada y 16, subsolo. Também um ID de bloco
    /// ("minecraft:iron_ore"). Nulo = não entendi.
    /// </summary>
    public static ObtainTarget? ObtainTargetFor(string? text)
    {
        var key = Key(text);
        return key switch
        {
            "" => null,
            "madeira" or "madeiras" or "tronco" or "troncos" or "lenha" or "arvore" or "arvores" => new("madeira", "madeira", "madeira", "madeira", 0, null, false),
            "pedra" or "pedras" or "pedregulho" => new("pedra", "pedra", "pedra", "pedra", 1, null, false),
            "carvao" or "carvoes" => new("carvao", "coal", "carvão", "carvao", 1, 40, false),
            "ferro" or "ferros" or "ferro_bruto" => new("ferro", "iron", "ferro", "ferro", 2, 16, true),
            "cobre" => new("cobre", "copper", "cobre", "cobre", 2, 48, false),
            "ouro" => new("ouro", "gold", "ouro", "ouro", 3, -16, true),
            "diamante" or "diamantes" => new("diamante", "diamond", "diamante", "diamante", 3, PlayerGoals.DiamondLayer, true),
            "redstone" => new("redstone", "redstone", "redstone", "redstone", 3, -58, true),
            "lapis" or "lapis_lazuli" => new("lapis", "lapis", "lápis-lazúli", "lapis", 2, 0, true),
            "esmeralda" or "esmeraldas" => new("esmeralda", "emerald", "esmeralda", "esmeralda", 3, null, false),
            "terra" => new("terra", "terra", "terra", "terra", 0, null, false),
            "blocos" or "bloco" => new("blocos", "terra", "blocos (terra)", "blocos", 0, null, false),
            "areia" => new("areia", "areia", "areia", "areia", 0, null, false),
            "cascalho" => new("cascalho", "cascalho", "cascalho", "cascalho", 0, null, false),
            "comida" or "carne" or "cacar" => new("comida", "food", "comida", "comida", 0, null, false),
            _ when key.Contains(':', StringComparison.Ordinal) || key.Contains('_', StringComparison.Ordinal) =>
                new(key, FullId(key), Label(key), FullId(key), 0, null, false),
            _ => null,
        };
    }

    /// <summary>O ID a fabricar: "mesa", "tocha", "picareta de pedra", "picareta" (o melhor material que dá) ou um ID.</summary>
    public static string? CraftIdFor(string? text, InventoryState? inv)
    {
        var key = Key(text);
        if (key.Length == 0)
        {
            return null;
        }

        foreach (var (aliases, id) in CraftNames)
        {
            if (aliases.Contains(key, StringComparer.Ordinal))
            {
                return id;
            }
        }

        if (key is "tabuas" or "tabua")
        {
            return PlanksFor(inv);
        }

        var words = key.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (Pieces.TryGetValue(words[0], out var piece))
        {
            if (words.Length >= 2 && Materials.TryGetValue(words[1], out var material))
            {
                return $"minecraft:{material}_{piece}";
            }

            return words.Length == 1 ? $"minecraft:{BestMaterial(inv)}_{piece}" : null;
        }

        return key.Contains(':', StringComparison.Ordinal) ? key : key.Contains('_', StringComparison.Ordinal) || Names.ContainsKey(key) ? FullId(key) : null;
    }

    /// <summary>O que pôr na fornalha: "ferro" → minecraft:raw_iron, "ouro", "cobre", "areia", "pedra", "madeira" (carvão vegetal), "carne" ou um ID.</summary>
    public static string? SmeltInputFor(string? text, InventoryState? inv)
    {
        var key = Key(text);
        return key switch
        {
            "" => null,
            "ferro" or "ferro_bruto" or "ferros" => "minecraft:raw_iron",
            "ouro" or "ouro_bruto" => "minecraft:raw_gold",
            "cobre" or "cobre_bruto" => "minecraft:raw_copper",
            "areia" => "minecraft:sand",
            "pedra" or "pedregulho" => "minecraft:cobblestone",
            "madeira" or "tronco" or "troncos" => FirstCarried(inv, "madeira") ?? "minecraft:oak_log",
            "carne" or "comida" => Carried(inv).Select(i => FullId(i.Id)).FirstOrDefault(id => SmeltOutputFor(id) is { } o && PathOf(o).StartsWith("cooked_", StringComparison.Ordinal)) ?? "minecraft:beef",
            _ => key.Contains(':', StringComparison.Ordinal) || key.Contains('_', StringComparison.Ordinal) ? FullId(key) : null,
        };
    }

    /// <summary>O que sai da fornalha (nulo = não sei).</summary>
    public static string? SmeltOutputFor(string inputId)
    {
        var path = PathOf(inputId);
        return path switch
        {
            "raw_iron" or "iron_ore" or "deepslate_iron_ore" => "minecraft:iron_ingot",
            "raw_gold" or "gold_ore" or "deepslate_gold_ore" => "minecraft:gold_ingot",
            "raw_copper" or "copper_ore" or "deepslate_copper_ore" => "minecraft:copper_ingot",
            "sand" => "minecraft:glass",
            "cobblestone" => "minecraft:stone",
            "beef" => "minecraft:cooked_beef",
            "porkchop" => "minecraft:cooked_porkchop",
            "chicken" => "minecraft:cooked_chicken",
            "mutton" => "minecraft:cooked_mutton",
            "rabbit" => "minecraft:cooked_rabbit",
            _ when path.EndsWith("_log", StringComparison.Ordinal) => "minecraft:charcoal",
            _ => null,
        };
    }

    // ------------------------------------------------------------------ contar

    /// <summary>
    /// Quantos tem de <paramref name="what"/>: um grupo ("madeira", "ferro", "blocos", "comida"), uma picareta
    /// ("picareta_pedra" = de pedra ou melhor) ou um ID.
    /// </summary>
    public static int Count(InventoryState? inv, string? what)
    {
        if (inv is null || string.IsNullOrWhiteSpace(what))
        {
            return 0;
        }

        var key = Key(what);
        if (PickaxeAliases.TryGetValue(key, out var tier))
        {
            return Carried(inv).Where(i => PickaxeTierOf(i.Id) >= tier).Sum(i => i.Count);
        }

        foreach (var (aliases, _, match) in Groups)
        {
            if (aliases.Contains(key, StringComparer.Ordinal))
            {
                return Carried(inv).Where(match).Sum(i => i.Count);
            }
        }

        var id = FullId(key);
        return Carried(inv).Where(i => string.Equals(FullId(i.Id), id, StringComparison.OrdinalIgnoreCase)).Sum(i => i.Count);
    }

    /// <summary>Tem pelo menos <paramref name="n"/> de <paramref name="what"/>?</summary>
    public static bool Has(InventoryState? inv, string what, int n = 1) => Count(inv, what) >= n;

    /// <summary>O ID do primeiro item carregado de um grupo ("blocos" → "minecraft:dirt"), ou nulo.</summary>
    public static string? FirstCarried(InventoryState? inv, string group)
    {
        var key = Key(group);
        foreach (var (aliases, _, match) in Groups)
        {
            if (aliases.Contains(key, StringComparer.Ordinal))
            {
                return Carried(inv).Where(match).OrderByDescending(i => i.Count).Select(i => FullId(i.Id)).FirstOrDefault();
            }
        }

        return Carried(inv).Select(i => FullId(i.Id)).FirstOrDefault(id => string.Equals(id, FullId(key), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Barra, mãos e mochila (sem contar duas vezes a mão principal que já é um slot da barra; sem vazios).</summary>
    public static IEnumerable<InventoryItem> Carried(InventoryState? inv)
    {
        if (inv is null)
        {
            yield break;
        }

        foreach (var item in inv.Hotbar.Where(i => !i.IsEmpty))
        {
            yield return item;
        }

        if (inv.MainHand is { IsEmpty: false } main && !(main.Slot >= 0 && inv.Hotbar.Any(i => i.Slot == main.Slot)))
        {
            yield return main;
        }

        if (inv.OffHand is { IsEmpty: false } off)
        {
            yield return off;
        }

        foreach (var item in inv.Backpack.Where(i => !i.IsEmpty))
        {
            yield return item;
        }
    }

    // ------------------------------------------------------------------ picaretas

    /// <summary>A melhor picareta que carrega: 0 nenhuma, 1 madeira (ou ouro), 2 pedra (ou cobre), 3 ferro, 4 diamante, 5 netherite.</summary>
    public static int PickaxeTier(InventoryState? inv) => Carried(inv).Select(i => PickaxeTierOf(i.Id)).DefaultIfEmpty(0).Max();

    /// <summary>O degrau de uma picareta pelo ID (0 = não é picareta).</summary>
    public static int PickaxeTierOf(string? id) => PathOf(id ?? string.Empty) switch
    {
        "wooden_pickaxe" or "golden_pickaxe" => 1,
        "stone_pickaxe" or "copper_pickaxe" => 2,
        "iron_pickaxe" => 3,
        "diamond_pickaxe" => 4,
        "netherite_pickaxe" => 5,
        _ => 0,
    };

    /// <summary>"picareta de pedra" (o nome falado do degrau).</summary>
    public static string TierLabel(int tier) => tier switch
    {
        <= 0 => "nenhuma picareta",
        1 => "picareta de madeira",
        2 => "picareta de pedra",
        3 => "picareta de ferro",
        4 => "picareta de diamante",
        _ => "picareta de netherite",
    };

    /// <summary>O ID da picareta de um degrau (1 a 4).</summary>
    public static string TierItem(int tier) => tier switch
    {
        <= 1 => "minecraft:wooden_pickaxe",
        2 => "minecraft:stone_pickaxe",
        3 => "minecraft:iron_pickaxe",
        _ => "minecraft:diamond_pickaxe",
    };

    // ------------------------------------------------------------------ nomes e IDs

    /// <summary>Nome falado de um ID ou apelido: "minecraft:raw_iron" → "ferro bruto".</summary>
    public static string Label(string? idOrAlias)
    {
        if (string.IsNullOrWhiteSpace(idOrAlias))
        {
            return "um item";
        }

        var key = Key(idOrAlias);
        foreach (var (aliases, label, _) in Groups)
        {
            if (aliases.Contains(key, StringComparer.Ordinal))
            {
                return label;
            }
        }

        if (PickaxeAliases.TryGetValue(key, out var tier))
        {
            return TierLabel(tier);
        }

        var path = PathOf(idOrAlias.Trim().ToLowerInvariant());
        if (Names.TryGetValue(path, out var name))
        {
            return name;
        }

        var cut = path.LastIndexOf('_');
        if (cut > 0)
        {
            var piece = Pieces.FirstOrDefault(p => p.Value == path[(cut + 1)..]).Key;
            var material = Materials.FirstOrDefault(m => m.Value == path[..cut]).Key;
            if (piece is not null && material is not null)
            {
                return $"{piece} de {material}";
            }
        }

        return path.Replace('_', ' ');
    }

    /// <summary>"minecraft:x" para "x"; um ID com namespace fica como está.</summary>
    public static string FullId(string id)
    {
        var text = id.Trim().ToLowerInvariant();
        return text.Contains(':', StringComparison.Ordinal) ? text : "minecraft:" + text;
    }

    /// <summary>O caminho do ID, sem o namespace: "minecraft:iron_ore" → "iron_ore".</summary>
    public static string PathOf(string id)
    {
        var cut = id.LastIndexOfAny(new[] { ':', '/' });
        return (cut >= 0 ? id[(cut + 1)..] : id).ToLowerInvariant();
    }

    /// <summary>
    /// A chave de um apelido: sem acento, minúscula, sem "de/do/um...", palavras unidas por "_": "Picareta de Pedra" →
    /// "picareta_pedra"; um ID ("minecraft:torch") fica como está.
    /// </summary>
    public static string Key(string? text)
    {
        var plain = Plain(text);
        if (plain.Contains(':', StringComparison.Ordinal))
        {
            return plain.Replace(' ', '_');
        }

        var words = plain.Replace('_', ' ').Replace('-', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !Fillers.Contains(w));
        return string.Join('_', words);
    }

    /// <summary>Texto sem acento, minúsculo e com espaços simples.</summary>
    public static string Plain(string? text)
    {
        var decomposed = (text ?? string.Empty).Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }

        return string.Join(' ', sb.ToString().Normalize(NormalizationForm.FormC).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>As tábuas do tipo dos troncos que carrega ("birch_log" → "minecraft:birch_planks"); sem troncos, as de carvalho.</summary>
    public static string PlanksFor(InventoryState? inv)
    {
        var log = Carried(inv).Select(i => PathOf(i.Id)).FirstOrDefault(p => p.EndsWith("_log", StringComparison.Ordinal) || p.EndsWith("_stem", StringComparison.Ordinal));
        if (log is null)
        {
            return "minecraft:oak_planks";
        }

        var wood = log.Replace("stripped_", string.Empty, StringComparison.Ordinal);
        wood = wood[..wood.LastIndexOf('_')];
        return $"minecraft:{wood}_planks";
    }

    /// <summary>Um ingrediente básico que ele sabe fazer sozinho quando falta numa receita (tábuas, gravetos, mesa), ou nulo.</summary>
    public static string? BasicIngredient(string missingId, InventoryState? inv)
    {
        var path = PathOf(missingId);
        if (path is "stick" or "crafting_table")
        {
            return "minecraft:" + path;
        }

        return path.EndsWith("_planks", StringComparison.Ordinal) || path == "planks" ? PlanksFor(inv) : null;
    }

    /// <summary>Precisa de uma mesa de trabalho perto (receita 3x3)? Tábuas, gravetos, a mesa e a tocha saem no 2x2 da mochila.</summary>
    public static bool Needs3x3(string id)
    {
        var path = PathOf(id);
        return !(path.EndsWith("_planks", StringComparison.Ordinal) || path is "stick" or "crafting_table" or "torch" or "charcoal");
    }

    /// <summary>
    /// A lista de itens de uma resposta ou evento: textos "id x2" (ou "2x id", vários separados por vírgula) ou mapas
    /// {id/item, count}.
    /// </summary>
    public static IReadOnlyList<ItemAmount> ReadItems(Value? value)
    {
        var result = new List<ItemAmount>();
        if (value is null)
        {
            return result;
        }

        var entries = value.KindCase == Value.KindOneofCase.ListValue ? value.ListValue.Values.ToList() : new List<Value> { value };
        foreach (var entry in entries)
        {
            if (entry.KindCase == Value.KindOneofCase.MapValue)
            {
                var fields = entry.MapValue.Fields;
                var id = (fields.TryGetValue("id", out var i) ? i.AsString() : null) ?? (fields.TryGetValue("item", out var it) ? it.AsString() : null);
                var count = fields.TryGetValue("count", out var c) ? (int)(c.AsLong() ?? 1) : 1;
                if (!string.IsNullOrWhiteSpace(id))
                {
                    result.Add(new ItemAmount(FullId(id), Math.Max(1, count)));
                }

                continue;
            }

            foreach (var piece in (entry.AsString() ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var match = TextItem.Match(piece);
                result.Add(match.Success
                    ? new ItemAmount(FullId(match.Groups["id"].Value), int.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture))
                    : new ItemAmount(FullId(piece), 1));
            }
        }

        return result;
    }

    /// <summary>"pão x2, ferro bruto x3" (para falas e logs).</summary>
    public static string Describe(IEnumerable<ItemAmount> items)
    {
        var list = items.Select(i => i.Count > 1 ? $"{Label(i.Id)} x{i.Count}" : Label(i.Id)).ToList();
        return list.Count == 0 ? "nada" : string.Join(", ", list);
    }

    // Pedra, terra, tábuas... (o que serve para fechar um abrigo ou pôr de chão numa escada).
    private static bool IsBuildingBlock(string path) =>
        path is "cobblestone" or "cobbled_deepslate" or "dirt" or "coarse_dirt" or "stone" or "deepslate" or "netherrack"
            or "blackstone" or "andesite" or "diorite" or "granite" or "tuff"
        || path.EndsWith("_planks", StringComparison.Ordinal);

    // O melhor material para uma ferramenta sem material dito ("picareta"): ferro, pedra ou madeira.
    private static string BestMaterial(InventoryState? inv) =>
        Count(inv, "lingote_ferro") >= 3 ? "iron" : Count(inv, "pedra") >= 3 ? "stone" : "wooden";
}
