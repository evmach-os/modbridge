// ComeToOwner — ação assíncrona "vir-ate-mim": "vem aqui", "vem até mim", "vem cá", "!vem".
//
// O "seguir" (o modo) continua o follow do JOGO (só a navegação comum, sem cavar nem construir — protocolo 1.8). Quando
// o dono CHAMA ("vem aqui") ou o follow trava / fica longe demais (o Principal percebe: Principal/PartnerBrain.cs), ele
// vem pelo caminho do HOST (ModBridge.Voxels, VoxelWorker.ComeToAsync — um trabalho "come" do VoxelJobs): o pathfinder
// do host passa por onde dá, cava o que estiver no caminho, faz degrau, ponte e torre se precisar, até ficar a ~2,5 blocos do dono.
// No fim, volta a seguir (Partner.RequestFollow).
//
// Concurrency = Replace: chamar de novo recomeça (o dono andou). É uma TAREFA (Partner.Errands): enquanto ela roda, o
// cérebro não manda seguir por cima. Sem companion.dig/world.blocks (jogo antigo), cai no follow do jogo.
// Argumentos: "avisar" (padrão sim: "Tô indo."; não = chamado pelo Principal ou a IA já falou) e "alvo" (o id de quem;
// vazio = o dono).

[Action(Partner.ComeAction, Description = "O parceiro vem até o dono pelo caminho do host (cava e faz ponte se precisar) e volta a segui-lo (argumentos: alvo = id; vazio = o dono).", Concurrency = ActionConcurrency.Replace)]
public sealed class ComeToOwner : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var id = Partner.CompanionId;
        if (id is null || Partner.PoweredOff)
        {
            ctx.Log.Info(id is null ? "o parceiro ainda não chegou." : "o parceiro está desligado.");
            return;
        }

        var target = args.Get("alvo", string.Empty).Trim();
        if (target.Length == 0)
        {
            target = Partner.OwnerId ?? string.Empty;
        }

        if (target.Length == 0)
        {
            ctx.Log.Info("\"vem aqui\": ainda não sei quem é o dono.");
            return;
        }

        var caps = ctx.Session.Capabilities;
        var quiet = !args.Get("avisar", true);
        if (!caps.HasAll(CapabilityNames.WorldBlocks, CapabilityNames.CompanionDig))
        {
            // Jogo sem o protocolo 1.8: o follow do jogo é o que dá.
            Partner.RequestFollow();
            if (!quiet)
            {
                await PartnerTalk.SayAsync(ctx, id, "Tô indo.", ct);
            }

            return;
        }

        const string spoken = "ir até você";
        Partner.BeginTask(spoken);
        PartnerTasks.BeginNarration(quiet: true);
        try
        {
            if (!quiet)
            {
                await PartnerTalk.SayAsync(ctx, id, "Tô indo até você.", ct);
            }

            var run = await PartnerTasks.RunHostAsync(ctx, id, "come", (w, c) => w.ComeToAsync(target, 2.5, c), null, ct);
            var result = run.Result;
            ctx.Log.Info($"\"vem aqui\": {(result is null ? $"recusado ({run.Refused})" : result.Success ? "cheguei" : $"não cheguei ({result.Reason}: {result.Message})")}.");
            var failed = result is { Success: false, Reason: not "interrupted" and not "shutdown" };
            Partner.ComeFailedAt = failed ? DateTimeOffset.UtcNow : null;
            if (failed && quiet && ctx.Time.Every("presoSemCaminho", TimeSpan.FromMinutes(3)))
            {
                await PartnerTalk.SayAsync(ctx, id, "Não achei como chegar até você daqui. Vou tentar de novo já já.", ct);
            }
            else if (failed && !quiet)
            {
                await PartnerTalk.SayAsync(ctx, id, PartnerTasks.ReasonLine(result!.Reason, "chegar até você", result.Message), ct);
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"\"vem aqui\" interrompido: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Info("o jogo demorou a responder durante \"vem aqui\" (tempo esgotado).");
        }
        finally
        {
            Partner.EndTask(spoken);
            Partner.RequestFollow(); // perto do dono: volta ao follow do jogo
        }
    }
}
