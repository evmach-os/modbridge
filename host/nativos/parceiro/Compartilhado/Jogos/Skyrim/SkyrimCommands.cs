// SkyrimCommands — os comandos de chat da COMPANHEIRA no Skyrim (perfil do Compartilhado/PartnerGame.cs). Quem chama:
// Eventos/player.chat/OnChatCommand.cs, ANTES da lista do Minecraft — o que não é daqui (!seguir, !ficar, !marcar, !ir,
// !lembra, !nome, !parar, !plano, !me-da, !equipar...) segue para lá, igual nos dois jogos.
//   !esperar [passear] [raio] → fica esperando aqui (wait; "!esperar passear 8" = passeia num raio de 8 m) até outra
//                       ordem — o modo vira "ficar" (o Principal não a tira de lá);
//   !vaguear [raio]    → acampa: passeia e usa os móveis perto (wait com sandbox);
//   !abrir [alvo], !fechar [alvo], !pegar [item] → usa um objeto (interact): pela palavra ("!abrir barril": o host acha o
//                       mais perto — Compartilhado/PartnerObjects.cs), pelo id, ou o que estiver à frente dela;
//   !saquear [alvo]    → revista um corpo (interact no corpo; vazio = o morto mais perto, pelo npc.query);
//   !curar             → usa a magia de cura em você (use_ability "heal" no jogador);
//   !habilidade <nome> [alvo] → usa uma habilidade dela (feitiço, grito; os nomes vêm de companion.abilities);
//   !aparencia [nome]  → troca a aparência (params.avatars; sem nome: lista); lembrada em todos os personagens;
//   !missoes, !locais, !falas → o que ela lembra da aventura (Compartilhado/PartnerChronicle.cs); qualquer um pode.
//   Só com o que o jogo declarar (TODO(fase-8, skyrim) em SkyrimActs.cs — a primitiva que falta):
//   !minerar <veio>, !forjar <item> [n], !tocha, !destrancar <alvo>.
//   !vem / !aqui       → no Skyrim é o "seguir" do jogo (o caminho do host que cava e faz ponte é do Minecraft).
//   !cor               → no Skyrim, a aparência se troca com !aparencia.
// Só o DONO dá ordens (as de informação valem para todos). Uma ordem de cada vez: com uma tarefa em andamento, avisa.

public static class SkyrimCommands
{
    /// <summary>A ajuda do Skyrim (no lugar da do Minecraft).</summary>
    public static readonly IReadOnlyList<string> HelpLines =
    [
        "Comandos: !seguir, !ficar, !esperar [passear] [raio], !vaguear, !vem, !parar.",
        "Mundo: !abrir [porta, baú, barril...], !fechar [alvo], !pegar [item], !saquear [corpo], !curar, !habilidade <nome>, !aparencia [nome].",
        "Memória: !missoes, !locais, !falas, !lembra [palavra], !marcar <lugar>, !ir <lugar>, !plano [receita].",
    ];

    /// <summary>
    /// Trata um comando do Skyrim; falso = não é daqui (segue para a lista comum). <paramref name="command"/> já vem
    /// simplificado ("!aparência" → "!aparencia").
    /// </summary>
    public static async Task<bool> HandleAsync(
        ScriptContext ctx, string id, string command, string rest, bool isOwner, string who, string sourceId, CancellationToken ct)
    {
        switch (command)
        {
            case "!ajuda":
                await PartnerTalk.SayLinesAsync(ctx, id, HelpLines, ct, aloud: false);
                return true;

            case "!missoes" or "!missao" or "!quests":
                var quests = PartnerChronicle.ActiveQuests(ctx);
                var done = PartnerChronicle.CompletedQuests(ctx);
                await PartnerTalk.SayAsync(
                    ctx,
                    id,
                    quests.Count == 0
                        ? done == 0 ? "Nenhuma missão em andamento que eu saiba." : $"Nada em andamento; já terminamos {done}."
                        : $"Missões: {string.Join("; ", quests)}.",
                    ct);
                return true;

            case "!locais" or "!viagens":
                var places = PartnerChronicle.Places(ctx);
                await PartnerTalk.SayAsync(ctx, id, places.Count == 0 ? "Ainda não fomos a lugar nenhum juntas." : $"Por onde passamos: {string.Join(", ", places)}.", ct);
                return true;

            case "!falas" or "!dialogo":
                var lines = PartnerChronicle.DescribeLines();
                await PartnerTalk.SayAsync(ctx, id, lines.Count == 0 ? "Não ouvi conversa nenhuma ainda." : $"Ouvi: {string.Join(" | ", lines)}", ct);
                return true;

            case "!aparencia" or "!visual" when rest.Length == 0:
                var avatars = SkyrimActs.Avatars(ctx);
                var mine = PartnerMemory.Global(ctx).GetFact<string>(SkyrimActs.AppearanceKey) ?? "default";
                await PartnerTalk.SayAsync(ctx, id, avatars.Count == 0 ? "Aqui eu não troco de aparência." : $"Estou com \"{mine}\". Tenho: {string.Join(", ", avatars)}.", ct);
                return true;

            case "!cor":
                await PartnerTalk.SayAsync(ctx, id, "Aqui eu não mudo de cor; pede !aparencia (sem nome, eu digo quais tenho).", ct);
                return true;
        }

        if (!IsOrder(command))
        {
            return false;
        }

        if (!isOwner)
        {
            ctx.Log.Info($"{who} tentou \"{command}\"; só o dono manda na companheira.");
            return true;
        }

        Partner.OwnerOrdered(ctx);
        switch (command)
        {
            case "!vem" or "!aqui" or "!vir":
                // No Skyrim o follow do jogo acha o caminho (portas, escadas, células); o "vir" do host cava — é do Minecraft.
                ctx.Actions.Run(Partner.CycleAction, ActionArgs.Of(("modo", "seguir")));
                return true;

            case "!esperar" or "!aguardar":
                var (sandbox, radius) = WaitArgs(rest);
                await RunAsync(ctx, id, $"esperar{(sandbox ? " passeando" : string.Empty)}", async () =>
                {
                    using var body = await Partner.TakeBodyAsync(ct);
                    SkyrimActs.WaitStyle = (sandbox, radius); // o Principal repete este wait ao voltar ao modo
                    Partner.ChosenMode = PartnerState.Idle; // "ficar": o Principal não a tira daqui
                    Partner.Current = PartnerState.Idle;
                    return await SkyrimActs.WaitAsync(ctx, id, sandbox, radius, null, ct);
                }, ct);
                return true;

            case "!vaguear" or "!acampar":
                var wander = double.TryParse(rest.Split(' ', 2)[0], out var r) ? r : 0;
                await RunAsync(ctx, id, "acampar", async () =>
                {
                    using var body = await Partner.TakeBodyAsync(ct);
                    SkyrimActs.WaitStyle = (true, Math.Clamp(wander, 0, 64));
                    Partner.ChosenMode = PartnerState.Idle;
                    Partner.Current = PartnerState.Idle;
                    return await SkyrimActs.WaitAsync(ctx, id, true, Math.Clamp(wander, 0, 64), null, ct);
                }, ct);
                return true;

            case "!abrir" or "!usar-objeto" or "!interagir" or "!puxar":
                await RunAsync(ctx, id, rest.Length == 0 || PartnerObjects.LooksLikeId(rest) ? "usar o objeto" : $"{(command == "!abrir" ? "abrir" : "usar")} {PartnerObjects.LabelFor(rest)}", () => PartnerObjects.UseAsync(ctx, id, rest, command == "!abrir" ? "abrir" : "usar", ct), ct);
                return true;

            case "!fechar":
                await RunAsync(ctx, id, $"fechar {PartnerObjects.LabelFor(rest.Length == 0 ? "porta" : rest)}", () => PartnerObjects.UseAsync(ctx, id, rest.Length == 0 ? "porta" : rest, "fechar", ct), ct);
                return true;

            case "!pegar":
                await RunAsync(ctx, id, "pegar o item", () => PartnerObjects.UseAsync(ctx, id, rest.Length == 0 ? "item" : rest, "pegar", ct), ct);
                return true;

            case "!saquear" or "!revistar" or "!lootear":
                await RunAsync(ctx, id, "revistar o corpo", () => SkyrimActs.LootAsync(ctx, id, SkyrimActs.Blank(rest), ct), ct);
                return true;

            case "!curar" or "!cura":
                var target = rest.Length == 0 ? sourceId : rest;
                await RunAsync(ctx, id, "curar", () => SkyrimActs.HealOwnerAsync(ctx, id, target, ct), ct);
                return true;

            case "!habilidade" or "!magia" or "!feitico":
                var words = rest.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 0)
                {
                    var known = SkyrimActs.Abilities(ctx);
                    await PartnerTalk.SayAsync(ctx, id, known.Count == 0 ? "Não tenho habilidades aqui." : $"Sei usar: {string.Join(", ", known)}. Ex.: !habilidade {known[0]}", ct);
                    return true;
                }

                var on = words.Length > 1 ? words[1] : null;
                await RunAsync(ctx, id, $"usar {words[0]}", () => SkyrimActs.UseAbilityAsync(ctx, id, words[0], on, null, ct), ct);
                return true;

            case "!aparencia" or "!visual":
                var looked = await SkyrimActs.AppearanceAsync(ctx, id, rest, who, ct);
                ctx.Log.Info($"!aparencia {rest}: {(looked.Success ? "ok" : "não deu")} — {looked.Line}");
                await PartnerTalk.SayAsync(ctx, id, looked.Line, ct);
                return true;

            // ---- só com o que o jogo declarar (TODO(fase-8, skyrim) em SkyrimActs.cs) ----
            case "!minerar":
                if (!SkyrimActs.CanMineVeins(ctx))
                {
                    await PartnerTalk.SayAsync(ctx, id, "Aqui eu não sei minerar veios (o jogo ainda não deixa).", ct);
                    return true;
                }

                await RunAsync(ctx, id, "minerar o veio", () => PartnerObjects.UseAsync(ctx, id, rest.Length == 0 ? "veio" : rest, "minerar", ct), ct);
                return true;

            case "!forjar":
                if (!SkyrimActs.CanForge(ctx))
                {
                    await PartnerTalk.SayAsync(ctx, id, "Aqui eu não sei usar a forja (o jogo ainda não deixa).", ct);
                    return true;
                }

                var (item, count) = PartnerGear.SplitCount(rest);
                ctx.Actions.Run(PartnerPlans.PlanAction, PartnerPlans.PlanActionArgs(
                    new Plan(
                        $"forjar#{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
                        $"Forjar {item}",
                        [new PlanStep("forjar", "forjar", new Dictionary<string, object?> { ["item"] = item, ["quantidade"] = count ?? 1 }, $"Forjar {item}")],
                        PlanOrigins.Ai),
                    new PlanOrder($"{command} {rest}", who)));
                return true;

            case "!tocha":
                if (SkyrimActs.TorchAbility(ctx) is not { } torch)
                {
                    await PartnerTalk.SayAsync(ctx, id, "Aqui eu não tenho como acender tocha (o jogo ainda não deixa).", ct);
                    return true;
                }

                await RunAsync(ctx, id, "acender a tocha", () => SkyrimActs.UseAbilityAsync(ctx, id, torch, null, null, ct), ct);
                return true;

            case "!destrancar":
                await RunAsync(ctx, id, rest.Length == 0 ? "destrancar" : $"destrancar {PartnerObjects.LabelFor(rest)}", () => SkyrimActs.UnlockAsync(ctx, id, rest, ct), ct);
                return true;
        }

        return false;
    }

    /// <summary>"passear 8" → (sandbox, 8 m); "" → (parada, padrão).</summary>
    public static (bool Sandbox, double Radius) WaitArgs(string rest)
    {
        var sandbox = false;
        double radius = 0;
        foreach (var word in rest.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var plain = PartnerGear.Plain(word);
            if (plain is "passear" or "passeando" or "sandbox" or "acampar" or "andando")
            {
                sandbox = true;
            }
            else if (double.TryParse(plain, out var n) && n >= 0)
            {
                radius = Math.Min(n, 64);
            }
        }

        return (sandbox, radius);
    }

    // As ordens daqui (as de informação já foram tratadas acima).
    private static bool IsOrder(string command) => command is
        "!vem" or "!aqui" or "!vir" or "!esperar" or "!aguardar" or "!vaguear" or "!acampar"
        or "!abrir" or "!usar-objeto" or "!interagir" or "!puxar" or "!fechar" or "!pegar" or "!saquear" or "!revistar" or "!lootear"
        or "!curar" or "!cura" or "!habilidade" or "!magia" or "!feitico" or "!aparencia" or "!visual"
        or "!minerar" or "!forjar" or "!tocha" or "!destrancar";

    // Roda uma rotina curta (o fim em até ~45 s) e fala o resultado — antes, no máximo "Vou tentar". Uma tarefa em andamento tem a vez; o jogo
    // segurando ela (cena, diálogo) responde UNAVAILABLE: vira uma fala, não um erro.
    public static async Task RunAsync(ScriptContext ctx, string id, string what, Func<Task<ActResult>> act, CancellationToken ct)
    {
        if (Partner.OnErrand(ctx))
        {
            var busy = Partner.CurrentTask.Task;
            await PartnerTalk.SayAsync(ctx, id, busy is null ? "Peraí, já tô fazendo uma coisa. Diz !parar se quiser outra." : $"Tô {(PartnerGame.IsSkyrim ? "ocupada" : "ocupado")}: {busy}. Diz !parar e pede de novo.", ct);
            return;
        }

        ActResult result;
        var order = Partner.OrderGeneration;
        try
        {
            result = await SkyrimActs.WithNoticeAsync(ctx, id, what, act, ct);
        }
        catch (ModBridgeUnavailableException ex)
        {
            PartnerControl.Release(null);
            ctx.Log.Info($"{what}: o jogo está com {Partner.Name} ({ex.Message}); fica para depois.");
            return;
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"{what}: o jogo recusou — {ex.Message}");
            await PartnerTalk.SayAsync(ctx, id, $"Não deu pra {what}.", ct);
            return;
        }

        ctx.Log.Info($"{what}: {(result.Success ? "ok" : $"não deu ({result.Reason})")} — {result.Line}");
        if (!result.Success && order != Partner.OrderGeneration)
        {
            return; // outra ordem do dono tomou o lugar desta: quem fala agora é ela
        }

        SkyrimActs.NoteOutcome(ctx, what, result.Success, result.Line);
        await PartnerTalk.SayAsync(ctx, id, result.Line, ct);
    }
}
