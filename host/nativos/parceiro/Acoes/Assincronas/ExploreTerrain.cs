// ExploreTerrain — ação assíncrona "procurar" ("acha uma caverna", "!procurar ravina", "!procurar ferro").
//
// Protocolo 1.8: quem procura é o HOST (ModBridge.Voxels, VoxelWorker.ExploreAsync), lendo os blocos do mundo
// (world.blocks) — cavernas (ar fechado sob a superfície), ravinas (fenda funda aberta para o céu) e paredões (degrau de
// 4+ blocos), ou o bloco do material à vista mais perto — e VAI até lá pelo caminho do host. Não minera nem fabrica:
// para o pedido completo ("procura ferro" = trazer ferro), a ação "obter". Esta ação:
// 1. traduz o alvo: uma forma ("caverna", "ravina", "montanha"/"paredão") ou um material ("ferro": onde há ferro à vista);
// 2. começa o trabalho do host ("explore", PartnerTasks.RunHostAsync) e espera o fim;
// 3. guarda o lugar novo (fato "achados" e uma lembrança), fala onde está ("Achei! Estou numa ravina.") e espera 30 s
//    lá (para o dono vir ver) antes de voltar a segui-lo.
// Interrompida por outra coisa que não o dono: fica "a retomar" (o Principal retoma). Cancelada: o corpo para também.
//
// Concurrency = Skip. É uma TAREFA (Partner.Errands). Argumentos: "alvo" (padrão caverna), "raio" (m a partir de onde
// ele está; 0 = 64, o máximo) e "avisar" (padrão sim).

[Action(Partner.ExploreAction, Description = "O parceiro procura em volta (ravina, caverna, paredão) e vai até o melhor lugar (argumentos: alvo = caverna|ravina|montanha|ferro|..., raio).", Concurrency = ActionConcurrency.Skip)]
public sealed class ExploreTerrain : IAsyncAction
{
    /// <summary>Quanto ele espera no lugar achado antes de voltar a seguir o dono.</summary>
    private static readonly TimeSpan ShowPlaceFor = TimeSpan.FromSeconds(30);

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var id = Partner.CompanionId;
        if (id is null || Partner.PoweredOff)
        {
            ctx.Log.Info(id is null ? "o parceiro ainda não chegou." : "o parceiro está desligado: \"procurar\" fica para depois.");
            return;
        }

        var requested = args.Get("alvo", "caverna").Trim();
        if (PartnerTasks.ExploreTargetFor(requested) is not { } target)
        {
            await PartnerTalk.SayAsync(ctx, id, $"Procurar o quê? Ex.: caverna, ravina, montanha ou {PartnerTasks.ObtainAliases}.", ct);
            return;
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.WorldBlocks))
        {
            Partner.WarnOnce(ctx, "semProcurar", "sem world.blocks (protocolo 1.8): o parceiro não procura em volta. Atualize o ModBridge no jogo.");
            await PartnerTalk.SayAsync(ctx, id, "Aqui eu não sei procurar em volta (precisa do ModBridge novo no jogo).", ct);
            return;
        }

        var radius = Math.Clamp(args.Get("raio", 0.0), 0, 64);
        var spoken = $"procurar {target.Label}";
        var generation = Partner.OrderGeneration;
        var resumed = args.Get("retomadas", 0) > 0;
        Partner.BeginTask(spoken);
        PartnerTasks.BeginNarration(quiet: args.Get("autonoma", false));
        try
        {
            if (args.Get("avisar", true) || resumed)
            {
                await PartnerTalk.SayAsync(ctx, id, resumed ? $"Voltando ao que eu fazia: {spoken}." : $"Vou procurar {target.Label} por aqui.", ct);
            }

            var reach = radius > 0 ? (int)Math.Round(radius) : 64;
            var shape = VoxelWorker.ShapeOf(target.Target);
            var run = await PartnerTasks.RunHostAsync(ctx, id, "explore", (w, c) => w.ExploreAsync(target.Target, reach, c), null, ct);

            if (run.Refused is { } refused)
            {
                if (!Partner.PoweredOff)
                {
                    ctx.Log.Info($"o jogo recusou \"{spoken}\": {refused}");
                    await PartnerTalk.SayAsync(ctx, id, $"Não consigo {spoken} agora ({refused}).", ct);
                }

                return;
            }

            if (run.Result is not { } found)
            {
                return;
            }

            var result = await PartnerTasks.WithArrivalAsync(ctx, id, found, shape, ct);

            if (PartnerMemory.LearnFromSearch(ctx, target.Label, result, radius) is { } changed)
            {
                ctx.Log.Info($"lugares mudam — {changed}.");
            }

            PartnerMemory.Explored(ctx, target.Label, result, Partner.OwnerName);
            ctx.Log.Info($"\"{spoken}\": {(result.Success ? $"ok — {result.BestKind}, {result.Found.Count} lugares, {result.VisibleTargets} alvos à vista" : $"falhou ({result.Reason})")}.");
            if (result.Reason is "interrupted" or "shutdown" && Partner.SetResumable(Partner.ExploreAction, args, spoken, generation))
            {
                ctx.Log.Info($"\"{spoken}\" foi interrompida ({result.Reason}); retomo quando der.");
                return;
            }

            if (result.Reason != "shutdown")
            {
                await PartnerTalk.SayAsync(ctx, id, PartnerTasks.ExploreLine(result, target.Label), ct);
            }

            if (result.Success)
            {
                // Espera um pouco no lugar achado (para o dono vir ver) antes de voltar a segui-lo; uma ordem nova cancela.
                await Task.Delay(ShowPlaceFor, ct);
            }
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
            Partner.RequestFollow();
        }
    }
}
