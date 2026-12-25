// PartnerSkills (Skyrim) — as HABILIDADES dos planos no perfil do SKYRIM (Compartilhado/PartnerGame.cs). É a outra
// parte da classe de Compartilhado/PartnerSkills.cs: mesmas regras (GuardAsync: sem companheira, desligada, sem a
// capacidade → falha na hora com o motivo; o resultado vira o SkillResult do passo e a fala do fim do plano), outra
// lista. Tudo SÓ com as primitivas do protocolo 1.9 (Compartilhado/Jogos/Skyrim/SkyrimActs.cs). Receitas: Planos/skyrim/.
//
// | Habilidade      | Argumentos                         | Primitiva                    | Aparece com                       |
// | --------------- | ---------------------------------- | ---------------------------- | --------------------------------- |
// | seguir          | segundos                           | follow                       | companion.control                 |
// | esperar         | segundos, passear, raio            | wait (fica até outra ordem)  | companion.control                 |
// | vaguear         | segundos, raio                     | wait com sandbox             | companion.control                 |
// | ir_ate          | lugar (marcado, "dono", "x y z")   | move_to                      | companion.control                 |
// | interagir       | alvo (id) ou x/y/z                 | interact (porta, baú...)     | companion.interact                |
// | saquear_corpo   | alvo (id; vazio = o morto + perto) | interact no corpo            | companion.interact                |
// | usar_habilidade | habilidade, alvo                   | use_ability                  | companion.abilities               |
// | curar_jogador   | alvo (vazio = o dono)              | use_ability (cura) no jogador| companion.abilities com cura      |
// | mudar_aparencia | aparencia                          | appearance                   | companion.appearance              |
// | entregar        | item, quantidade, para             | give                         | companion.control                 |
// | equipar         | item, slot                         | equip                        | companion.inventory               |
// | falar           | texto                              | say                          | —                                 |
// Só com o que o jogo declarar (TODO(fase-8, skyrim) em SkyrimActs.cs — a primitiva que falta):
// | minerar_veio    | alvo (id do veio)                  | interact no veio             | interact + params.kinds "ore_vein"|
// | forjar          | item, quantidade                   | craft na forja               | craft + params.stations "forge"   |
// | acender_tocha   | —                                  | use_ability "torch"          | "torch" em abilities.list         |
// | abrir_fechadura | alvo                               | use_ability "unlock" no alvo | "unlock" em abilities.list        |
//
// CONDIÇÕES do núcleo (valem em qualquer jogo; usadas pelas receitas do Skyrim): magia>=<n> (parameters.magicka dela),
// dono_ferido[:pct] (vida do dono abaixo de pct %, padrão 60), habilidade:<nome> (o jogo declarou), local:<tipo ou nome>
// (onde o jogador está: dungeon, city... ou o nome) e missao:<id ou nome> (em andamento). E as de sempre: vida,
// perto_do_dono, noite, dia, algum e tem (fora do Minecraft, pelo nome, ID ou categoria do item: "tem:poção",
// "tem:weapon").

using System.Globalization;

public static partial class PartnerSkills
{
    /// <summary>As habilidades do SKYRIM, na ordem em que vão para a IA (as condicionais no fim).</summary>
    public static readonly IReadOnlyList<SkillSpec> Skyrim =
    [
        new("seguir", "Volta para perto do dono e fica seguindo (o \"voltar\" das receitas).",
            "segundos (opcional: segue por esse tempo; vazio = até chegar perto)",
            "quantidade = segundos (0 = até chegar perto do dono)", TimeSpan.FromMinutes(2)),
        new("esperar", "Fica esperando aqui (parada, ou passeando com passear = sim) por alguns segundos; depois o plano segue.",
            "segundos (padrão 5, até 600), passear (sim/não), raio (m)",
            "quantidade = segundos", TimeSpan.FromMinutes(11)),
        new("vaguear", "Acampa: passeia à toa e usa os móveis perto (o sandbox do jogo) por um tempo.",
            "segundos (padrão 60, até 1800), raio (m; vazio = o padrão do jogo)",
            "quantidade = segundos", TimeSpan.FromMinutes(31)),
        new("ir_ate", "Anda até um lugar marcado, até o dono ou até uma coordenada.",
            "lugar (um lugar marcado, \"dono\" ou \"x y z\") — ou x, y, z",
            "alvo = um lugar marcado, \"dono\" ou \"x y z\"", TimeSpan.FromMinutes(2)),
        new("interagir", "Usa um objeto como o jogador: abre/fecha porta, puxa alavanca, abre baú.",
            "alvo (o id do objeto; vazio = o mais perto à frente dela) — ou x, y, z",
            "alvo = o id do objeto (vazio = o que estiver à frente)", TimeSpan.FromMinutes(1)),
        new("saquear_corpo", "Revista um corpo (pega o que ele tinha).",
            "alvo (o id do corpo; vazio = o morto mais perto)",
            "alvo = o id do corpo (vazio = o mais perto)", TimeSpan.FromMinutes(1)),
        new("usar_habilidade", "Usa uma habilidade dela (feitiço, grito, poção) pelo nome.",
            "habilidade (um nome do jogo: cura, fogo...), alvo (id; vazio = ela mesma ou o inimigo)",
            "alvo = a habilidade (cura, fogo...)", TimeSpan.FromSeconds(40)),
        new("curar_jogador", "Cura o dono (ou outro jogador) com a magia de cura dela.",
            "alvo (id do jogador; vazio = o dono)",
            "alvo = vazio (o dono)", TimeSpan.FromSeconds(40)),
        new("mudar_aparencia", "Troca a aparência dela (um dos avatares do jogo).",
            "aparencia (um nome do jogo; \"padrão\" = a de sempre)",
            "alvo = o nome da aparência", TimeSpan.FromSeconds(15)),
        new("entregar", "Entrega itens que carrega a um jogador.",
            "item (vazio = a mochila toda), quantidade (vazio = a pilha toda), para (vazio = o dono)",
            "alvo = o item (vazio = a mochila toda); quantidade (0 = a pilha toda)", TimeSpan.FromMinutes(1)),
        new("equipar", "Põe na mão (ou no corpo) um item que carrega.",
            "item (espada, arco, escudo...; vazio = o melhor), slot (main, off, head, chest, legs, feet ou auto)",
            "alvo = o item", TimeSpan.FromSeconds(30)),
        new("falar", "Fala uma frase curta.",
            "texto",
            "alvo = a frase", TimeSpan.FromSeconds(15)),
        new("minerar_veio", "Minera UM veio de minério (só se o jogo souber: interact com kind \"ore_vein\").",
            "alvo (o id do veio)",
            "alvo = o id do veio", TimeSpan.FromMinutes(2)),
        new("forjar", "Forja um item na forja perto (só se o jogo souber: companion.craft com a estação \"forge\").",
            "item, quantidade (padrão 1)",
            "alvo = o item; quantidade", TimeSpan.FromMinutes(3)),
        new("acender_tocha", "Acende uma tocha (só se o jogo declarar a habilidade \"torch\").",
            "—",
            "alvo = vazio", TimeSpan.FromSeconds(30)),
        new("abrir_fechadura", "Abre uma fechadura (só se o jogo declarar a habilidade \"unlock\").",
            "alvo (o id da porta/baú trancado)",
            "alvo = o id do objeto trancado", TimeSpan.FromMinutes(1)),
    ];

    /// <summary>As habilidades do Skyrim que este jogo deixa usar agora (as condicionais só com o que ele declarar).</summary>
    public static IReadOnlyList<SkillSpec> SkyrimAvailable(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        return Skyrim.Where(s => s.Name switch
        {
            "interagir" or "saquear_corpo" => caps.Has(CapabilityNames.CompanionInteract),
            "usar_habilidade" => caps.Has(CapabilityNames.CompanionAbilities),
            "curar_jogador" => SkyrimActs.HealAbility(ctx) is not null,
            "mudar_aparencia" => caps.Has(CapabilityNames.CompanionAppearance),
            "equipar" => caps.Has(CapabilityNames.CompanionInventory),
            "minerar_veio" => SkyrimActs.CanMineVeins(ctx),
            "forjar" => SkyrimActs.CanForge(ctx),
            "acender_tocha" => SkyrimActs.TorchAbility(ctx) is not null,
            "abrir_fechadura" => SkyrimActs.UnlockAbility(ctx) is not null,
            _ => true,
        }).ToList();
    }

    // Registra as habilidades do Skyrim (as condicionais só com o que o jogo declarar) e as condições do núcleo.
    private static void RegisterSkyrim(ScriptContext ctx, IPlans plans)
    {
        var available = SkyrimAvailable(ctx).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        void Add(string name, string? capability, SkillBody body)
        {
            if (available.Contains(name))
            {
                plans.RegisterSkill(name, Describe(name), (s, a, ct) => GuardAsync(s, a, ct, capability, body));
            }
        }

        Add("seguir", CapabilityNames.CompanionControl, FollowAsync);
        Add("esperar", CapabilityNames.CompanionControl, SkyrimWaitAsync);
        Add("vaguear", CapabilityNames.CompanionControl, WanderAsync);
        Add("ir_ate", CapabilityNames.CompanionControl, GoToAsync);
        Add("interagir", CapabilityNames.CompanionInteract, InteractSkillAsync);
        Add("saquear_corpo", CapabilityNames.CompanionInteract, LootSkillAsync);
        Add("usar_habilidade", CapabilityNames.CompanionAbilities, AbilitySkillAsync);
        Add("curar_jogador", CapabilityNames.CompanionAbilities, HealSkillAsync);
        Add("mudar_aparencia", CapabilityNames.CompanionAppearance, AppearanceSkillAsync);
        Add("entregar", CapabilityNames.CompanionControl, DeliverAsync);
        Add("equipar", CapabilityNames.CompanionInventory, EquipAsync);
        Add("falar", null, SayAsync);
        Add("minerar_veio", CapabilityNames.CompanionInteract, MineVeinAsync);
        Add("forjar", CapabilityNames.CompanionCraft, ForgeAsync);
        Add("acender_tocha", CapabilityNames.CompanionAbilities, TorchAsync);
        Add("abrir_fechadura", CapabilityNames.CompanionAbilities, UnlockAsync);
        foreach (var (name, test) in Conditions)
        {
            plans.RegisterCondition(name, test);
        }

        ctx.Log.Debug($"planos (Skyrim): {available.Count} habilidades ({string.Join(", ", available)}) e {Conditions.Count} condições registradas.");
    }

    // Os argumentos de um passo composto pela IA, no Skyrim (nulo = passo descartado).
    private static IReadOnlyDictionary<string, object?>? SkyrimArgsFor(string skill, string alvo, int? n)
    {
        Dictionary<string, object?> Args(params (string Key, object? Value)[] items) =>
            items.Where(i => i.Value is not null).ToDictionary(i => i.Key, i => i.Value, StringComparer.Ordinal);

        return skill switch
        {
            "seguir" => Args(("segundos", n is { } seconds ? (object)Math.Clamp(seconds, 1, 600) : null)),
            "esperar" => Args(("segundos", Math.Clamp(n ?? 5, 1, 600))),
            "vaguear" => Args(("segundos", Math.Clamp(n ?? 60, 5, 1800))),
            "ir_ate" => alvo.Length == 0 ? null : Args(("lugar", alvo)),
            "interagir" or "saquear_corpo" or "abrir_fechadura" or "minerar_veio" => Args(("alvo", alvo.Length == 0 ? null : alvo)),
            "usar_habilidade" => alvo.Length == 0 ? null : Args(("habilidade", alvo)),
            "curar_jogador" or "acender_tocha" => Args(),
            "mudar_aparencia" => Args(("aparencia", alvo)),
            "forjar" => alvo.Length == 0 ? null : Args(("item", alvo), ("quantidade", Math.Clamp(n ?? 1, 1, 64))),
            "entregar" => Args(("item", alvo), ("quantidade", n ?? 0)),
            "equipar" => Args(("item", alvo)),
            "falar" => alvo.Length == 0 ? null : Args(("texto", alvo)),
            _ => null,
        };
    }

    // ------------------------------------------------------------------ as habilidades do Skyrim

    // esperar: o wait do jogo (parada, ou passeando) e o plano segue depois dos segundos — ela continua esperando lá até
    // o próximo passo (um "seguir" a traz de volta).
    private static async Task<Outcome> SkyrimWaitAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var seconds = Math.Clamp(Int(a, "segundos", Int(a, "quantidade", 5)), 1, 600);
        var sandbox = Bool(a, "passear", false);
        await SkyrimActs.WaitAsync(s.Ctx, id, sandbox, Math.Clamp(Number(a, "raio", 0), 0, 64), null, ct);
        await HoldAsync(s, seconds, sandbox ? "passeando por perto" : "esperando", ct);
        return new(true, sandbox ? $"Passeei por aqui {seconds} s." : $"Esperei {seconds} s.", null);
    }

    // vaguear: o sandbox do jogo (passeia, senta, usa os móveis) num raio.
    private static async Task<Outcome> WanderAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var seconds = Math.Clamp(Int(a, "segundos", Int(a, "quantidade", 60)), 5, 1800);
        await SkyrimActs.WaitAsync(s.Ctx, id, true, Math.Clamp(Number(a, "raio", 0), 0, 64), null, ct);
        await HoldAsync(s, seconds, "acampando", ct);
        return new(true, $"Fiquei acampada por {Duration(seconds)}.", null);
    }

    private static async Task<Outcome> InteractSkillAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        s.Report("indo usar o objeto");
        var what = Text(a, "alvo") ?? Text(a, "objeto");
        var result = what is not null && Point(a) is null
            ? await PartnerObjects.UseAsync(s.Ctx, id, what, "usar", ct) // "porta", "barril" ou um id: o host acha
            : await SkyrimActs.InteractAsync(s.Ctx, id, what, Point(a), ct);
        return FromAct(result);
    }

    private static async Task<Outcome> LootSkillAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        s.Report("indo revistar o corpo");
        var result = await SkyrimActs.LootAsync(s.Ctx, id, Text(a, "alvo") ?? Text(a, "corpo"), ct);
        if (result.Success)
        {
            PartnerMemory.Note(s.Ctx, "Revistei um corpo depois da luta.", "saque", 0.2, Partner.OwnerName);
        }

        return FromAct(result);
    }

    private static async Task<Outcome> AbilitySkillAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var ability = Text(a, "habilidade") ?? Text(a, "alvo");
        if (ability is null)
        {
            return new(false, "Usar qual habilidade?", "sem_habilidade");
        }

        s.Report($"usando {ability}");
        var target = Text(a, "alvo") is { } t && !string.Equals(t, ability, StringComparison.Ordinal) ? t : null;
        return FromAct(await SkyrimActs.UseAbilityAsync(s.Ctx, id, ability, target, Point(a), ct));
    }

    private static async Task<Outcome> HealSkillAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        s.Report("curando o dono");
        return FromAct(await SkyrimActs.HealOwnerAsync(s.Ctx, id, Text(a, "alvo") ?? Text(a, "para"), ct));
    }

    private static async Task<Outcome> AppearanceSkillAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct) =>
        FromAct(await SkyrimActs.AppearanceAsync(s.Ctx, id, Text(a, "aparencia") ?? Text(a, "alvo"), Partner.OwnerName, ct));

    // TODO(fase-8, skyrim): minerar UM veio — o interact no veio (params.kinds "ore_vein"); o que rendeu chega por
    // companion.item_received. Falta no contrato: o kind "ore_vein" e o resultado (itens) no fim do interact.
    private static async Task<Outcome> MineVeinAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        s.Report("minerando o veio");
        var result = Point(a) is null
            ? await PartnerObjects.UseAsync(s.Ctx, id, Text(a, "alvo") ?? "veio", "minerar", ct)
            : await SkyrimActs.InteractAsync(s.Ctx, id, Text(a, "alvo"), Point(a), ct);
        return FromAct(result);
    }

    // TODO(fase-8, skyrim): forjar = o craft do protocolo 1.6 perto da forja (params.stations "forge"). Falta no contrato:
    // escolher a estação e a receita do jogo (hoje o craft só tem item e quantidade).
    private static async Task<Outcome> ForgeAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var item = Text(a, "item") ?? Text(a, "alvo");
        if (item is null)
        {
            return new(false, "Forjar o quê?", "sem_item");
        }

        var count = Math.Clamp(Int(a, "quantidade", 1), 1, 64);
        s.Report($"forjando {item}");
        var (result, failed) = await RunTaskAsync(
            s, id, "craft", () => s.Ctx.Session.Companions.CraftAsync(id, item, count, ct), TimeSpan.FromMinutes(2), $"forjar {item}", ct);
        if (failed is not null || result is null)
        {
            return failed ?? new Outcome(false, $"Não deu pra forjar {item}.", "sem_resposta");
        }

        return new(result.Success, result.Success ? $"Forjei {item}." : SkyrimActs.FailLine(result.Reason, $"forjar {item}"), result.Reason);
    }

    // TODO(fase-8, skyrim): a tocha como habilidade ("torch" em companion.abilities.params.list).
    private static async Task<Outcome> TorchAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var torch = SkyrimActs.TorchAbility(s.Ctx);
        var result = await SkyrimActs.UseAbilityAsync(s.Ctx, id, torch, null, null, ct);
        return FromAct(result.Success ? result with { Line = "Tocha acesa." } : result);
    }

    // TODO(fase-8, skyrim): destrancar como habilidade ("unlock" em companion.abilities.params.list) no alvo.
    private static async Task<Outcome> UnlockAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var target = Text(a, "alvo");
        if (target is null)
        {
            return new(false, "Destrancar o quê? (a porta, o baú, o cofre...)", "sem_alvo");
        }

        return FromAct(await SkyrimActs.UnlockAsync(s.Ctx, id, target, ct));
    }

    // ------------------------------------------------------------------ condições do núcleo

    // magia>=<n>: a magia dela (parameters.magicka, relida nos planos). Jogo sem magia: falso.
    private static bool MagickaAtLeast(ScriptContext ctx, string? arg)
    {
        var (_, op, n) = Comparison(arg, 20);
        double? magicka;
        lock (Sync)
        {
            magicka = _selfMagicka;
        }

        return magicka is { } m && Compare(m, op, n);
    }

    // dono_ferido[:pct]: a vida do dono abaixo de pct % (padrão 60).
    private static bool OwnerHurt(ScriptContext ctx, string? arg)
    {
        var limit = double.TryParse((arg ?? string.Empty).TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) && p > 0 ? p : 60;
        return Partner.OwnerHealth is { } health && health * 100 < limit;
    }

    // habilidade:<nome>: o jogo declarou essa habilidade (pelo nome ou pelo apelido: "cura").
    private static bool HasAbility(ScriptContext ctx, string? arg) => SkyrimActs.AbilityFor(ctx, arg) is not null;

    // local:<tipo ou nome>: onde o jogador está agora (último location.changed).
    private static bool AtLocation(ScriptContext ctx, string? arg)
    {
        var wanted = PartnerGear.Plain(arg);
        var (name, kind) = PartnerChronicle.Here;
        if (wanted.Length == 0 || (name is null && kind is null))
        {
            return false;
        }

        return PartnerGear.Plain(kind) == wanted
               || PartnerGear.Plain(PartnerChronicle.KindWords(kind)) == wanted
               || PartnerGear.Plain(name) == wanted;
    }

    // missao:<id ou nome>: a missão está em andamento (fato "missoes").
    private static bool OnQuest(ScriptContext ctx, string? arg) => PartnerChronicle.FindQuest(ctx, arg, activeOnly: true) is not null;

    // tem:<item> fora do Minecraft: pelo ID, pelo nome exibido ou pela categoria genérica (kinds: "potion", "weapon").
    private static int CountByName(InventoryState gear, string what)
    {
        var wanted = PartnerGear.Plain(what);
        return PartnerGear.Carried(gear)
            .Where(i => PartnerGear.Plain(i.Id) == wanted
                        || PartnerGear.Plain(i.Name).Contains(wanted, StringComparison.Ordinal)
                        || i.Kinds.Any(k => PartnerGear.Plain(k) == wanted))
            .Sum(i => Math.Max(1, i.Count));
    }

    // ------------------------------------------------------------------ ajudantes

    private static Outcome FromAct(ActResult result) => new(result.Success, result.Line, result.Success ? null : result.Reason);

    // x/y/z nos argumentos → o ponto; senão nulo.
    private static Vec3? Point(ActionArgs a) =>
        a.TryGet<double>("x", out var x) && a.TryGet<double>("y", out var y) && a.TryGet<double>("z", out var z) ? new Vec3(x, y, z) : null;

    // Espera os segundos contando o andamento (zera o relógio de "parado" do plano).
    private static async Task HoldAsync(ISkillContext s, int seconds, string what, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(seconds);
        while (DateTimeOffset.UtcNow < until)
        {
            var left = until - DateTimeOffset.UtcNow;
            s.Report($"{what} ({Math.Ceiling(left.TotalSeconds):0} s)", Math.Clamp(1 - (left.TotalSeconds / seconds), 0, 1));
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(left.TotalSeconds, 0.1, 5)), ct);
        }
    }

    private static string Duration(int seconds) => seconds >= 120 ? $"{seconds / 60} min" : $"{seconds} s";
}
