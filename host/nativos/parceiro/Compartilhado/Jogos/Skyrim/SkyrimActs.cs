// SkyrimActs — o que a COMPANHEIRA DO SKYRIM sabe fazer, composto SÓ das primitivas do protocolo 1.9 (CONTRACTS §22):
// o jogo oferece wait, interact, use_ability e appearance; aqui o host decide o resto (ModBridge: "o jogo é a API, o
// host decide" — §21). Quem usa: as habilidades dos planos (PartnerSkills.Skyrim.cs), os comandos do chat
// (SkyrimCommands.cs) e, na versão com IA, as ferramentas do cérebro (Cerebros/PartnerMind.cs).
//
// | Rotina            | Primitiva                     | O que o host decide                                         |
// | ----------------- | ----------------------------- | ----------------------------------------------------------- |
// | WaitAsync         | wait (sandbox, raio)          | ficar parada ou "acampar" passeando num raio                |
// | InteractAsync     | interact (entity_id/posição)  | qual objeto (porta, alavanca, baú, corpo); espera o fim     |
// | LootAsync         | interact no CORPO             | qual corpo: o pedido, senão o morto mais perto (npc.query)  |
// | UseAbilityAsync   | use_ability                   | qual habilidade do conjunto dela (params.list) e em quem    |
// | HealOwnerAsync    | use_ability (cura) no jogador | que habilidade cura ("heal", "cura", "healing"...)          |
// | AppearanceAsync   | appearance (params.avatars)   | qual avatar; lembra dele em todos os mundos                 |
//
// O que o contrato ainda NÃO cobre no Skyrim fica atrás de uma capacidade/params que o shim declara quando souber
// fazer — sem ação nova no protocolo (as habilidades só aparecem com o que o jogo declarar):
// - minerar um veio:   TODO(fase-8, skyrim): falta uma primitiva para minerar UM veio (o interact não diz o que rendeu
//                      nem tem kind "ore_vein"). Aparece com companion.interact + params["kinds"] contendo "ore_vein":
//                      o interact no veio é a mineração, e o que ela ganhou chega por companion.item_received;
// - forjar:            TODO(fase-8, skyrim): falta usar uma ESTAÇÃO (forja, fundição, alquimia). Aparece com
//                      companion.craft + params["stations"] contendo "forge": o craft do protocolo 1.6 perto da forja;
// - acender a tocha:   TODO(fase-8, skyrim): o shim precisa expor a tocha como habilidade ("torch" em
//                      companion.abilities.params.list); então é um use_ability;
// - abrir fechadura:   TODO(fase-8, skyrim): o interact só responde reason "locked"; abrir precisa de "unlock" em
//                      companion.abilities.params.list (feitiço/gazua do shim) — então é um use_ability no alvo.
// Qual objeto ("o barril", "a porta") quem resolve é o host, na lista do jogo (Compartilhado/PartnerObjects.cs).

using ModBridge.Memory;

/// <summary>O fim de uma rotina: deu certo, a frase pronta, o motivo cru e os dados do jogo.</summary>
/// <param name="Success">Deu certo?</param>
/// <param name="Line">A frase pronta, em português.</param>
/// <param name="Reason">O motivo do jogo na falha (not_found, too_far, locked, no_magicka...).</param>
/// <param name="Kind">O tipo do objeto (door, container, corpse, npc, other) — interact.</param>
/// <param name="State">O estado depois (open, closed, on, off) — interact.</param>
/// <param name="Target">O alvo (id ou posição).</param>
/// <param name="Items">O que ela pegou (<c>"id xN"</c>) — interact.</param>
public sealed record ActResult(bool Success, string Line, string? Reason = null, string? Kind = null, string? State = null, string? Target = null, IReadOnlyList<string>? Items = null);

public static class SkyrimActs
{
    /// <summary>O fato global com a aparência pedida pelo dono (o "cor" do Minecraft).</summary>
    public const string AppearanceKey = "aparencia";

    /// <summary>Quanto ela espera o fim de um interact (andar até o objeto + usar).</summary>
    public static readonly TimeSpan InteractTimeout = TimeSpan.FromSeconds(45);

    /// <summary>Quanto ela espera o fim de uma habilidade (chegar perto + conjurar).</summary>
    public static readonly TimeSpan AbilityTimeout = TimeSpan.FromSeconds(25);

    /// <summary>Até onde ela procura um corpo para saquear (m, em volta dela).</summary>
    public const double LootRadius = 16;

    /// <summary>Passou disto sem acabar, ela avisa que está tentando (nunca que fez).</summary>
    public static readonly TimeSpan NoticeAfter = TimeSpan.FromSeconds(2.5);

    private static readonly object Gate = new();
    private static (bool Sandbox, double Radius) _waitStyle;

    /// <summary>
    /// Como ela "fica" (o modo ficar do Principal, no Skyrim): parada ou passeando num raio — o último !esperar/!vaguear.
    /// </summary>
    public static (bool Sandbox, double Radius) WaitStyle
    {
        get
        {
            lock (Gate)
            {
                return _waitStyle;
            }
        }

        set
        {
            lock (Gate)
            {
                _waitStyle = value;
            }
        }
    }

    private static readonly Queue<string> Outcomes = new();

    /// <summary>
    /// Guarda o que deu num pedido: os últimos, para a IA responder "você abriu o barril?" com a verdade
    /// (<see cref="LastOutcomes"/>); o que deu certo vira lembrança.
    /// </summary>
    public static void NoteOutcome(ScriptContext ctx, string what, bool success, string line)
    {
        lock (Gate)
        {
            Outcomes.Enqueue($"{what}: {(success ? "feito" : "NÃO feito")} ({line.TrimEnd('.')})");
            while (Outcomes.Count > 4)
            {
                Outcomes.Dequeue();
            }
        }

        if (success)
        {
            PartnerMemory.Note(ctx, line, "feito", 0.2, Partner.OwnerName);
        }
    }

    /// <summary>O que deu nos últimos pedidos (vazio = nenhum ainda).</summary>
    public static string LastOutcomes()
    {
        lock (Gate)
        {
            return string.Join("; ", Outcomes);
        }
    }

    // Apelidos das habilidades (o que o dono diz → os nomes que o jogo costuma declarar). O nome declarado manda.
    private static readonly Dictionary<string, string[]> AbilityAliases = new(StringComparer.Ordinal)
    {
        ["heal"] = ["heal", "cura", "curar", "healing", "healing_hands", "maos_curadoras", "restoration", "restauracao"],
        ["flames"] = ["flames", "fogo", "chamas", "fire", "firebolt", "fireball", "bola_de_fogo"],
        ["frost"] = ["frost", "gelo", "frio", "ice", "ice_spike"],
        ["shock"] = ["shock", "raio", "choque", "sparks", "lightning"],
        ["shout"] = ["shout", "grito", "fus", "fus_ro_dah", "unrelenting_force"],
        ["torch"] = ["torch", "light_torch", "acender_tocha", "tocha", "luz", "candlelight", "magelight"],
        ["unlock"] = ["unlock", "destrancar", "abrir_fechadura", "gazua", "lockpick"],
        ["potion"] = ["potion", "pocao", "health_potion"],
    };

    // ------------------------------------------------------------------ o que o jogo declarou

    /// <summary>As habilidades dela (<c>companion.abilities</c>, <c>params.list</c>), na ordem do jogo.</summary>
    public static IReadOnlyList<string> Abilities(ScriptContext ctx) =>
        (ctx.Session.Capabilities.GetParam(CapabilityNames.CompanionAbilities, "list")?.AsStringList() ?? [])
        .Select(a => a.Trim())
        .Where(a => a.Length > 0)
        .Distinct(StringComparer.Ordinal)
        .ToList();

    /// <summary>
    /// A habilidade declarada que o pedido quer dizer ("cura" → "heal"; "Healing_Hands" → "healing_hands"), ou nula. O nome
    /// do jogo vale direto; senão, pelos apelidos.
    /// </summary>
    public static string? AbilityFor(ScriptContext ctx, string? wanted) => AbilityFor(Abilities(ctx), wanted);

    /// <summary>A mesma busca, numa lista dada (testável).</summary>
    public static string? AbilityFor(IReadOnlyList<string> declared, string? wanted)
    {
        var plain = Key(wanted);
        if (plain.Length == 0 || declared.Count == 0)
        {
            return null;
        }

        if (declared.FirstOrDefault(a => Key(a) == plain) is { } exact)
        {
            return exact;
        }

        foreach (var (canonical, aliases) in AbilityAliases)
        {
            if (!aliases.Contains(plain))
            {
                continue;
            }

            // A declarada com o nome canônico ou com um dos apelidos (o jogo escolhe o nome dele).
            if (declared.FirstOrDefault(a => Key(a) == canonical || aliases.Contains(Key(a))) is { } match)
            {
                return match;
            }
        }

        return null;
    }

    /// <summary>A habilidade de cura dela (nula = ela não cura).</summary>
    public static string? HealAbility(ScriptContext ctx) => AbilityFor(ctx, "heal");

    /// <summary>Ela usa objetos (portas, baús, corpos)?</summary>
    public static bool CanInteract(ScriptContext ctx) => ctx.Session.Capabilities.Has(CapabilityNames.CompanionInteract);

    /// <summary>Minerar um veio: companion.interact + "ore_vein" nos params.kinds dele ou da lista de objetos (world.objects).</summary>
    public static bool CanMineVeins(ScriptContext ctx) =>
        CanInteract(ctx)
        && (ParamList(ctx, CapabilityNames.CompanionInteract, "kinds").Contains("ore_vein")
            || (PartnerGame.IsSkyrim && ctx.Session.Capabilities.Has(CapabilityNames.WorldObjects)
                && ParamList(ctx, CapabilityNames.WorldObjects, "kinds") is var kinds && (kinds.Count == 0 || kinds.Contains("ore_vein"))));

    /// <summary>Forjar: só com companion.craft + params.stations contendo "forge" (TODO no topo).</summary>
    public static bool CanForge(ScriptContext ctx) =>
        ctx.Session.Capabilities.Has(CapabilityNames.CompanionCraft)
        && ParamList(ctx, CapabilityNames.CompanionCraft, "stations").Contains("forge");

    /// <summary>A habilidade de tocha (nula = o jogo não declarou; TODO no topo).</summary>
    public static string? TorchAbility(ScriptContext ctx) => AbilityFor(ctx, "torch");

    /// <summary>A habilidade de destrancar (nula = o jogo não declarou; TODO no topo).</summary>
    public static string? UnlockAbility(ScriptContext ctx) => AbilityFor(ctx, "unlock");

    /// <summary>As aparências aceitas (<c>companion.appearance</c>, <c>params.avatars</c>).</summary>
    public static IReadOnlyList<string> Avatars(ScriptContext ctx) => ParamList(ctx, CapabilityNames.CompanionAppearance, "avatars");

    // ------------------------------------------------------------------ rotinas

    /// <summary>
    /// Esperar (wait): parada onde está (ou em <paramref name="position"/>); com <paramref name="sandbox"/>, passeia à
    /// toa e usa os móveis num raio (0 = o padrão do jogo). Vale até outra ordem — o Principal não a tira de lá enquanto
    /// o modo for "ficar".
    /// </summary>
    public static async Task<ActResult> WaitAsync(ScriptContext ctx, string id, bool sandbox, double radius, Vec3? position, CancellationToken ct)
    {
        await Partner.WaitReflexCalmAsync(ctx, ct);
        var reply = await ctx.Session.Companions.WaitAsync(id, sandbox, Math.Max(0, radius), position, ct);
        var mode = reply.Data.TryGetValue("mode", out var m) ? m.AsString() : sandbox ? "sandbox" : "stay";
        return mode == "sandbox"
            ? new ActResult(true, radius > 0 ? $"Vou ficar por aqui, andando por perto (uns {radius:0} m)." : "Vou ficar por aqui, andando por perto.")
            : new ActResult(true, "Fico aqui esperando.");
    }

    /// <summary>
    /// Usar um objeto (interact): <paramref name="entityId"/> OU <paramref name="position"/>; os dois nulos = o mais
    /// perto à frente dela. Espera o companion.action_finished (até <see cref="InteractTimeout"/>).
    /// </summary>
    public static async Task<ActResult> InteractAsync(ScriptContext ctx, string id, string? entityId, Vec3? position, CancellationToken ct)
    {
        await Partner.WaitReflexCalmAsync(ctx, ct);
        using var done = Partner.Expect(id, "interact");
        using (await Partner.TakeBodyAsync(ct))
        {
            await ctx.Session.Companions.InteractAsync(id, Blank(entityId), position, ct);
        }

        await PartnerClock.WaitAsync(ctx, done, InteractTimeout, ct); // não corre com o jogo pausado
        if (done.Finished is not { } fin)
        {
            return new ActResult(false, "Demorei demais e desisti de usar isso.", "timeout");
        }

        var success = fin.GetBool("success") ?? false;
        var kind = fin.GetString("kind");
        var state = fin.GetString("state");
        var reason = fin.GetString("reason");
        var target = fin.GetString("target") ?? entityId;
        var line = success ? InteractLine(kind, state) : FailLine(reason, "usar isso");
        return new ActResult(success, line, success ? null : reason ?? "falhou", kind, state, target, ObjectKinds.ItemsOf(fin.Raw.Data));
    }

    /// <summary>
    /// Destrancar o que o dono disse ("o cofre", ou um id): o host acha o objeto (PartnerObjects) e ela usa a habilidade
    /// de destrancar nele.
    /// </summary>
    public static async Task<ActResult> UnlockAsync(ScriptContext ctx, string id, string? what, CancellationToken ct)
    {
        if (UnlockAbility(ctx) is not { } unlock)
        {
            return new ActResult(false, "Não sei destrancar fechaduras aqui (o jogo ainda não deixa).", "unknown_ability");
        }

        var target = Blank(what);
        var label = "isso";
        if (target is not null)
        {
            var pick = PartnerObjects.Pick(await PartnerObjects.AroundAsync(ctx, ct), target);
            if (pick.Object is null && !PartnerObjects.LooksLikeId(target))
            {
                return new ActResult(false, pick.Missing!, "not_found");
            }

            target = pick.Object?.Id ?? target;
            label = pick.Object is null ? label : pick.Label;
        }

        var result = await UseAbilityAsync(ctx, id, unlock, target, null, ct);
        return result with { Line = result.Success ? $"Destranquei {label}." : $"Não consegui destrancar {label}: {ReasonText(result.Reason)}." };
    }

    /// <summary>
    /// Roda uma rotina que espera o jogo; se ela demora (<see cref="NoticeAfter"/>), ela avisa que está TENTANDO. O que
    /// aconteceu, só no fim, com a frase do resultado.
    /// </summary>
    public static async Task<ActResult> WithNoticeAsync(ScriptContext ctx, string id, string what, Func<Task<ActResult>> act, CancellationToken ct)
    {
        var running = act();
        if (await Task.WhenAny(running, Task.Delay(NoticeAfter, ct)) != running && !ct.IsCancellationRequested)
        {
            await PartnerTalk.SayAsync(ctx, id, $"Vou tentar {what}.", ct);
        }

        return await running;
    }

    /// <summary>
    /// Saquear um corpo = o interact no CORPO. Sem <paramref name="corpseId"/>, o morto mais perto dela (npc.query, até
    /// <see cref="LootRadius"/> m); sem nenhum, o que estiver à frente.
    /// </summary>
    public static async Task<ActResult> LootAsync(ScriptContext ctx, string id, string? corpseId, CancellationToken ct)
    {
        var target = Blank(corpseId) ?? await NearestCorpseAsync(ctx, id, ct);
        var result = await InteractAsync(ctx, id, target, null, ct);
        if (!result.Success)
        {
            return result;
        }

        // O jogo diz o que era: corpo (ou um baú/NPC, que também se revista); outra coisa não conta como saque.
        return result.Kind is "corpse" or "container" or "npc" or null
            ? result with { Line = result.Kind == "corpse" || result.Kind is null ? "Revistei o corpo." : result.Line }
            : result with { Success = false, Line = "Isso não é um corpo.", Reason = "not_a_corpse" };
    }

    /// <summary>Usar uma habilidade do conjunto dela (use_ability) e esperar o fim.</summary>
    public static async Task<ActResult> UseAbilityAsync(ScriptContext ctx, string id, string? wanted, string? targetId, Vec3? position, CancellationToken ct)
    {
        var ability = AbilityFor(ctx, wanted);
        if (ability is null)
        {
            var known = Abilities(ctx);
            return new ActResult(false, known.Count == 0 ? "Não tenho habilidades pra usar aqui." : $"Não sei \"{wanted}\" (sei: {string.Join(", ", known)}).", "unknown_ability");
        }

        await Partner.WaitReflexCalmAsync(ctx, ct);
        using var done = Partner.Expect(id, "use_ability");
        using (await Partner.TakeBodyAsync(ct))
        {
            await ctx.Session.Companions.UseAbilityAsync(id, ability, Blank(targetId), position, ct);
        }

        await PartnerClock.WaitAsync(ctx, done, AbilityTimeout, ct);
        if (done.Finished is not { } fin)
        {
            return new ActResult(false, $"Não consegui usar {ability} a tempo.", "timeout");
        }

        var success = fin.GetBool("success") ?? false;
        var reason = fin.GetString("reason");
        var target = fin.GetString("target") ?? targetId;
        return success
            ? new ActResult(true, UsedLine(ability), null, Target: target)
            : new ActResult(false, FailLine(reason, $"usar {ability}"), reason ?? "falhou", Target: target);
    }

    /// <summary>Curar o jogador (o dono, ou <paramref name="playerId"/>) com a habilidade de cura dela.</summary>
    public static async Task<ActResult> HealOwnerAsync(ScriptContext ctx, string id, string? playerId, CancellationToken ct)
    {
        if (HealAbility(ctx) is not { } heal)
        {
            return new ActResult(false, "Não sei curar (não tenho magia de cura aqui).", "unknown_ability");
        }

        var who = Blank(playerId) ?? Partner.OwnerId;
        var result = await UseAbilityAsync(ctx, id, heal, who, null, ct);
        if (result.Success)
        {
            PartnerMemory.Note(ctx, $"Curei {(who == Partner.OwnerId ? Partner.OwnerName ?? "o dono" : Partner.NameOf(who ?? string.Empty) ?? "alguém")}.", "cura", 0.3, Partner.OwnerName);
            return result with { Line = who == Partner.OwnerId ? "Pronto, isso deve ajudar." : "Curei." };
        }

        return result;
    }

    /// <summary>
    /// Trocar a aparência (appearance): <paramref name="wanted"/> = um nome de params.avatars (vazio ou "padrão" =
    /// "default"). Guarda a pedida na memória GLOBAL (fato "aparencia"), como a cor do Minecraft.
    /// </summary>
    public static async Task<ActResult> AppearanceAsync(ScriptContext ctx, string id, string? wanted, string? by, CancellationToken ct)
    {
        var avatars = Avatars(ctx);
        var plain = Key(wanted);
        var avatar = plain is "" or "padrao" or "normal" or "original" ? "default" : avatars.FirstOrDefault(a => Key(a) == plain);
        if (avatar is null)
        {
            return new ActResult(false, avatars.Count == 0 ? "Aqui eu não troco de aparência." : $"Não conheço \"{wanted}\" (tenho: {string.Join(", ", avatars)}).", "unknown_avatar");
        }

        NoteNewId(ctx, id, await ctx.Session.Companions.SetAppearanceAsync(id, avatar, ct));
        var global = PartnerMemory.Global(ctx);
        var old = global.GetFact<string>(AppearanceKey);
        if (old != avatar)
        {
            global.SetFact(AppearanceKey, avatar);
            PartnerMemory.Note(ctx, $"{by ?? "O dono"} pediu a aparência \"{avatar}\"{(old is null ? string.Empty : $" (antes era \"{old}\")")}.", "aparencia", 0.4, by);
        }

        return new ActResult(true, avatar == "default" ? "Voltei ao meu jeito de sempre." : $"Pronto: agora tô com a aparência \"{avatar}\".");
    }

    // A resposta traz o ID em vigor (data.companion_id): outro ID = o jogo recriou o corpo, e é a mesma companheira.
    private static void NoteNewId(ScriptContext ctx, string oldId, CommandReply reply)
    {
        var newId = reply.Data.TryGetValue("companion_id", out var value) ? value.AsString() : null;
        if (Partner.Replaced(oldId, newId))
        {
            ctx.Log.Info($"{Partner.Name}: corpo novo com a aparência ({oldId} → {newId}).");
        }
    }

    /// <summary>Ao chegar (e a cada recarga): aplica a aparência lembrada, se o jogo aceita. Nunca lança.</summary>
    public static async Task KeepAppearanceAsync(ScriptContext ctx, EntityState partner, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionAppearance))
        {
            return;
        }

        // Ninguém pediu nenhuma ainda: se há um avatar com o nome dela ("Lucy" → lucy), é o dela.
        var wanted = PartnerMemory.Global(ctx).GetFact<string>(AppearanceKey);
        if (string.IsNullOrEmpty(wanted))
        {
            var own = Key(PartnerNames.BaseOf(partner.Name));
            wanted = Avatars(ctx).FirstOrDefault(a => Key(a) == own);
        }

        if (string.IsNullOrEmpty(wanted))
        {
            return;
        }

        var now = partner.Extra.TryGetValue("avatar", out var a) ? a.AsString() : null;
        if (now == wanted || !Avatars(ctx).Contains(wanted))
        {
            return;
        }

        try
        {
            NoteNewId(ctx, partner.Id, await ctx.Session.Companions.SetAppearanceAsync(partner.Id, wanted, ct));
            ctx.Log.Info($"{Partner.Name}: aparência \"{wanted}\".");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para pôr a aparência \"{wanted}\": {ex.Message}");
        }
    }

    /// <summary>
    /// O morto mais perto dela (npc.query, até <see cref="LootRadius"/> m); nulo = nenhum (ou o jogo não lista atores).
    /// </summary>
    public static async Task<string?> NearestCorpseAsync(ScriptContext ctx, string id, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.NpcQuery))
        {
            return null;
        }

        try
        {
            var me = await ctx.Session.Companions.TryGetAsync(id, ct);
            var around = me?.Position ?? Partner.OwnerPosition;
            if (around is null)
            {
                return null;
            }

            var npcs = await ctx.Session.Npcs.ListAsync(near: around, radius: LootRadius, ct: ct);
            return npcs.Where(n => !n.Alive).OrderBy(n => n.Position is { } p ? p.DistanceTo(around) : double.MaxValue).FirstOrDefault()?.Id;
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para procurar um corpo: {ex.Message}");
            return null;
        }
    }

    // ------------------------------------------------------------------ frases

    /// <summary>A frase de um interact que deu certo, pelo tipo e estado do objeto.</summary>
    public static string InteractLine(string? kind, string? state) => (kind, state) switch
    {
        ("door" or "gate" or "trapdoor", "open") => "Abri a porta.",
        ("door" or "gate" or "trapdoor", "closed") => "Fechei a porta.",
        ("container", "open") => "Abri o baú.",
        ("container", "closed") => "Fechei o baú.",
        ("container", _) => "Mexi no baú.",
        ("lever" or "button", "on") => "Puxei a alavanca.",
        ("lever" or "button", "off") => "Voltei a alavanca.",
        ("lever" or "button", _) => "Acionei.",
        ("corpse", _) => "Revistei o corpo.",
        ("npc", _) => "Falei com a pessoa.",
        _ => "Pronto.",
    };

    // O que ela fez, pela habilidade: "light_torch" é nome do jogo, não fala.
    private static string UsedLine(string ability) =>
        AbilityAliases["torch"].Contains(Key(ability)) ? "Acendi a tocha."
        : AbilityAliases["unlock"].Contains(Key(ability)) ? "Destranquei."
        : AbilityAliases["heal"].Contains(Key(ability)) ? "Usei a magia de cura."
        : $"Usei {ability}.";

    /// <summary>A frase de uma falha, pelo motivo do jogo.</summary>
    public static string FailLine(string? reason, string what) => reason switch
    {
        "not_found" => $"Não achei o que era pra {what}.",
        "too_far" => $"Tá longe demais pra {what}.",
        "unreachable" or "stuck" => $"Não consigo chegar lá pra {what}.",
        "locked" => "Tá trancado.",
        "no_magicka" => "Tô sem magia agora; me dá um tempo.",
        "cooldown" => "Ainda não posso de novo; espera um pouco.",
        "no_target" => "Não tenho em quem usar isso.",
        "unknown_ability" => "Não sei fazer isso.",
        "missing_tool" => $"Falta a ferramenta pra {what}.",
        "inventory_full" => "Não tenho mais onde guardar.",
        "no_lockpick" => "Tô sem gazua.",
        "no_torch" => "Tô sem tocha.",
        "interrupted" => $"Fui interrompida antes de {what}.",
        "timeout" => $"Demorei demais pra {what}.",
        _ => $"Não deu pra {what}.",
    };

    /// <summary>O motivo do jogo no meio de uma frase ("Não consegui abrir o cofre: está trancado.").</summary>
    public static string ReasonText(string? reason) => reason switch
    {
        "not_found" => "não achei",
        "too_far" => "está longe demais",
        "unreachable" or "stuck" => "não consigo chegar lá",
        "locked" => "está trancado",
        "not_locked" => "não está trancado",
        "missing_tool" => "falta a ferramenta certa (uma picareta)",
        "no_lockpick" => "estou sem gazua",
        "too_hard" => "a fechadura é difícil demais para mim",
        "inventory_full" => "não tenho mais onde guardar",
        "no_target" => "não achei",
        "no_magicka" => "estou sem magia agora",
        "timeout" => "demorei demais e desisti",
        "interrupted" => "fui interrompida",
        _ => "não deu certo",
    };

    // ------------------------------------------------------------------ ajudantes

    /// <summary>Texto vazio → nulo.</summary>
    public static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // "Mãos Curadoras" → "maos_curadoras" (sem acento, minúsculas, "_" no lugar de espaço e hífen).
    private static string Key(string? text) => PartnerGear.Plain(text).Replace(' ', '_').Replace('-', '_');

    private static IReadOnlyList<string> ParamList(ScriptContext ctx, string capability, string param) =>
        (ctx.Session.Capabilities.GetParam(capability, param)?.AsStringList() ?? []).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
}
