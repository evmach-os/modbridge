// ObtainResource — ação assíncrona "obter": a tarefa COMPLETA ("procura ferro", "pega 20 pedras", "!obter ferro 3").
//
// Protocolo 1.8: quem decide é o HOST (ModBridge.Voxels, VoxelWorker.ObtainAsync — Compartilhado/PartnerTasks.cs); o
// jogo só quebra um bloco, põe um bloco e anda pelos pontos que o host manda. O host: conta o que ele já carrega (fica
// com PELO MENOS a quantidade), garante a ferramenta (madeira → tábuas → mesa → gravetos → picareta de madeira →
// pedregulho → picareta de pedra), junta o que está À VISTA (raios crescentes: 16, 32, 48, 64 blocos), vai a uma
// caverna/ravina/paredão com o alvo à vista, senão CAVA PROCURANDO — túnel 3x3 para a frente, ou escada para baixo se na
// frente é terra ou o minério é de subsolo (até a camada boa) — e VOLTA para o dono com tudo. "pedra" = pedra e
// pedregulho (o vocabulário do host), nunca diorito/andesito/granito. Para na água/lava.
// Esta ação:
// 1. traduz o alvo ("ferro", "madeira", "minério de carvão" → carvão...) e avisa ANTES de sair;
// 2. começa o trabalho do host ("obtain", PartnerTasks.RunHostAsync → VoxelJobs) e espera o fim; o andamento é
//    narrado pelo Eventos/host.work_progress/OnHostWorkProgress.cs, sem spam;
// 3. guarda na MEMÓRIA o que obteve e ONDE achou ("Obtive pedregulho x20 numa caverna em (12, 40, -30)") e fala o
//    resultado ("Pronto! Consegui pedregulho x20. No caminho peguei também carvão x5.");
// 4. interrompida por outra coisa que não o dono (o reflexo, uma briga, o desligamento): fica "a retomar" e o Principal
//    a retoma depois (Partner.SetResumable). Cancelada (uma ordem nova, "!parar"): o trabalho para e o corpo também.
//
// Concurrency = Skip: um "obter" no meio de outro é ignorado (o chat e a IA avisam antes). É uma TAREFA
// (Partner.Errands): o cérebro não manda seguir nem coletar enquanto ela roda.
// Argumentos: "alvo" (padrão ferro), "quantidade" (1 a 64, padrão 1), "raio" (m de busca à vista ao juntar; 0 = 24),
// "avisar" (padrão sim; não = a IA já falou) e "autonoma" (a tarefa útil escolhida sozinho: narra só o importante).

[Action(Partner.ObtainAction, Description = "O parceiro vai buscar um recurso do começo ao fim: faz a ferramenta, junta o que está à vista, senão cava procurando (túnel ou escada), e volta (argumentos: alvo = ferro|carvão|madeira|pedra|..., quantidade, raio).", Concurrency = ActionConcurrency.Skip)]
public sealed class ObtainResource : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var id = Partner.CompanionId;
        if (id is null || Partner.PoweredOff)
        {
            ctx.Log.Info(id is null ? "o parceiro ainda não chegou." : "o parceiro está desligado: \"obter\" fica para depois.");
            return;
        }

        var requested = args.Get("alvo", "ferro").Trim();
        if (PartnerTasks.ObtainTargetFor(requested) is not { } target || PartnerTasks.SpecFor(ctx, target.Target) is not { } spec)
        {
            ctx.Log.Info($"alvo de \"obter\" desconhecido: \"{requested}\".");
            await PartnerTalk.SayAsync(ctx, id, $"Não sei obter \"{requested}\". Tenta: {PartnerTasks.ObtainAliases}.", ct);
            return;
        }

        var count = Math.Clamp(args.Get("quantidade", 1), 1, 64);
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.CompanionDig))
        {
            Partner.WarnOnce(ctx, "semCavar", "sem companion.dig (protocolo 1.8): o parceiro não busca recursos. Atualize o ModBridge no jogo.");
            await PartnerTalk.SayAsync(ctx, id, "Aqui eu não sei buscar recursos sozinho (precisa do ModBridge novo no jogo).", ct);
            return;
        }

        var radius = Math.Clamp(args.Get("raio", 0.0), 0, 64);
        var resumed = args.Get("retomadas", 0) > 0;
        var spoken = count > 1 ? $"obter {target.Label} x{count}" : $"obter {target.Label}";
        var generation = Partner.OrderGeneration;
        var owner = Partner.OwnerName;
        var ownerId = Partner.OwnerId;
        var options = new GatherOptions { Radius = radius > 0 ? (int)Math.Round(radius) : 24 };
        Partner.BeginTask(spoken);
        PartnerTasks.BeginNarration(quiet: args.Get("autonoma", false));
        try
        {
            if (args.Get("avisar", true) || resumed)
            {
                var line = resumed ? $"Voltando ao que eu fazia: {spoken}."
                    : count > 1 ? $"Vou atrás de {target.Label} e volto com {count}."
                    : $"Vou atrás de {target.Label}.";
                await PartnerTalk.SayAsync(ctx, id, line, ct);
            }

            ctx.Log.Info($"o parceiro foi {spoken} ({spec.Key}: blocos {spec.Blocks}{(radius > 0 ? $", raio {radius:0} m" : string.Empty)}).");
            var run = await PartnerTasks.RunHostAsync(
                ctx,
                id,
                "obtain",
                (w, c) => w.ObtainAsync(target.Target, count, ownerId, options, c),
                spec,
                ct);

            if (run.Refused is { } refused)
            {
                if (!Partner.PoweredOff)
                {
                    Report(ctx, run, refused);
                    await PartnerTalk.SayAsync(ctx, id, $"Não consigo {spoken} agora ({refused}).", ct);
                }

                return;
            }

            if (run.Result is not { } result)
            {
                return;
            }

            var (kind, spot) = PartnerTasks.Where();
            if (PartnerMemory.LearnFromSearch(ctx, target.Label, result, radius) is { } changed)
            {
                ctx.Log.Info($"lugares mudam — {changed}.");
            }

            PartnerMemory.Obtained(ctx, target.Label, result, owner, kind, spot);
            ctx.Log.Info($"\"{spoken}\": {(result.Success ? "ok" : $"falhou ({result.Reason})")} — {result.Message}; obtido [{PartnerGear.ListItems(result.Obtained)}], "
                         + $"extras [{PartnerGear.ListItems(result.Extras)}], fabricado [{PartnerGear.ListItems(result.Crafted)}].");
            if (result.Reason is "interrupted" or "shutdown" && Partner.SetResumable(Partner.ObtainAction, args, spoken, generation))
            {
                ctx.Log.Info($"\"{spoken}\" foi interrompida ({result.Reason}); retomo quando der.");
                return;
            }

            await PartnerGear.RefreshAsync(ctx, id, ct);
            if (result.Reason == "shutdown")
            {
                return; // desligado não fala; o aviso já saiu
            }

            if (result.Success && result.Obtained.Count > 0)
            {
                await PartnerTalk.AnimateAsync(ctx, id, "celebrate", TimeSpan.FromSeconds(1.5), ct);
            }

            await PartnerTalk.SayAsync(ctx, id, PartnerTasks.ObtainLine(result, target.Label), ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"\"{spoken}\" interrompida: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Info($"o jogo demorou a responder durante \"{spoken}\" (tempo esgotado).");
        }
        finally
        {
            Partner.EndTask(spoken);
            Partner.RequestFollow(); // no fim ele está perto do dono: volta a segui-lo
        }
    }

    // Recusa do jogo: "não deixa agora" vira aviso (uma vez); o resto, log.
    private static void Report(ScriptContext ctx, TaskRun run, string refused)
    {
        if (run.Degraded)
        {
            Partner.WarnOnce(ctx, "obterRecusado", $"o jogo não deixou o parceiro obter recursos ({refused}). Num servidor: falta a permissão \"companion.dig\".");
        }
        else
        {
            ctx.Log.Info($"o jogo recusou \"obter\": {refused}");
        }
    }
}
