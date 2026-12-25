// PlaceBlock — ação assíncrona "colocar": o parceiro coloca um bloco que carrega (protocolo 1.6, capacidade
// companion.craft) — "põe uma tocha aqui", "!colocar mesa".
//
// O bloco vai à frente dele, no chão (Companions.PlaceAsync sem posição). Com "recolher", ele pega o bloco de volta
// depois (útil para uma mesa de trabalho usada só uma vez). O jogo avisa o fim com companion.action_finished (action
// "place"); se não avisar em alguns segundos, a resposta do comando já basta.
// Concurrency = Skip. É uma TAREFA (Partner.Errands). Argumentos: "bloco" (tocha, mesa, fornalha, baú, pedra, terra...
// ou um ID), "recolher" (padrão não) e "avisar" (padrão sim).

[Action(Partner.PlaceAction, Description = "O parceiro coloca um bloco que carrega à frente dele (argumentos: bloco = tocha|mesa|fornalha|baú|pedra|..., recolher).", Concurrency = ActionConcurrency.Skip)]
public sealed class PlaceBlock : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var id = Partner.CompanionId;
        if (id is null || Partner.PoweredOff)
        {
            ctx.Log.Info(id is null ? "o parceiro ainda não chegou." : "o parceiro está desligado: \"colocar\" fica para depois.");
            return;
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionCraft))
        {
            Partner.WarnOnce(ctx, "semColocar", "sem companion.craft (protocolo 1.6): o parceiro não coloca blocos. Atualize o ModBridge no jogo.");
            await PartnerTalk.SayAsync(ctx, id, "Aqui eu não sei colocar blocos (precisa do ModBridge 0.3.6 no jogo).", ct);
            return;
        }

        var requested = args.Get("bloco", "tocha").Trim();
        if (PartnerTasks.PlaceBlockFor(requested) is not { } block)
        {
            await PartnerTalk.SayAsync(ctx, id, $"Não sei colocar \"{requested}\". Ex.: tocha, mesa, fornalha, baú, pedra.", ct);
            return;
        }

        var pickUp = args.Get("recolher", false);
        try
        {
            var run = await PartnerTasks.RunAsync(
                ctx,
                id,
                "place",
                () => ctx.Session.Companions.PlaceAsync(id, block.Id, pickUpAfter: pickUp, ct: ct),
                TimeSpan.FromSeconds(8),
                ct);
            if (run.Refused is { } refused)
            {
                if (!Partner.PoweredOff)
                {
                    ctx.Log.Info($"o jogo recusou colocar {block.Id}: {refused}");
                    await PartnerTalk.SayAsync(ctx, id, $"Não deu pra colocar {block.Label} ({refused}).", ct);
                }

                return;
            }

            if (run.Result is { Success: false } failed)
            {
                await PartnerTalk.SayAsync(ctx, id, PartnerTasks.ReasonLine(failed.Reason, $"colocar {block.Label}"), ct);
                return;
            }

            ctx.Log.Info($"o parceiro colocou {block.Label}{(pickUp ? " (e recolhe depois)" : string.Empty)}.");
            await PartnerGear.RefreshAsync(ctx, id, ct);
            if (args.Get("avisar", true))
            {
                await PartnerTalk.SayAsync(ctx, id, $"Pronto, coloquei {PartnerGear.WithArticle(block.Id)}.", ct);
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"\"colocar\" interrompido: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Info("o jogo demorou a responder ao colocar o bloco (tempo esgotado).");
        }
        finally
        {
            Partner.RequestFollow();
        }
    }
}
