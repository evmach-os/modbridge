// RunTour — ação assíncrona "passeio": percorre o roteiro (Compartilhado/Tour.cs) parada por parada.
//
// Em cada parada: espera se estiver pausado → gira → anda (em trechos curtos que respeitam a pausa) → narra as
// falas no chatbox com o emote tocando ao mesmo tempo → pula (se a parada pedir).
//
// Cancelamento: Concurrency = Replace (rodar de novo cancela o passeio anterior), ctx.Actions.Cancel("passeio")
// (ação "encerrar-passeio") e parar/recarregar o projeto. Cada await recebe o ct, então o cancelamento chega na
// hora; o finally sempre solta o movimento.
//
// A parada atual fica no ctx.State desta ação: depois de um hot reload (ou se o jogo cair e voltar), o passeio
// continua de onde estava. Argumentos opcionais: "parada" (1 = primeira; padrão: onde parou) e "repetir"
// (true = recomeça ao terminar; padrão false).

[Action("passeio", Description = "O guia percorre o roteiro: anda, gira, narra no chatbox e faz emotes.", Concurrency = ActionConcurrency.Replace)]
public sealed class RunTour : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerMovement))
        {
            ctx.Log.Warn("a sessão não tem player.movement: sem passeio.");
            return;
        }

        var stops = Tour.Stops;
        if (Guide.TakeFreshStart())
        {
            ctx.State.Set("proximaParada", 0L);
        }

        var requested = args.Get("parada", 0L);
        var start = requested > 0 ? requested - 1 : ctx.State.Get("proximaParada", 0L);
        var index = (int)Math.Clamp(start, 0, stops.Count - 1);
        var repeat = args.Get("repetir", false);
        ctx.Log.Info($"passeio começou na parada {index + 1} de {stops.Count}.");

        try
        {
            while (true)
            {
                for (; index < stops.Count; index++)
                {
                    ctx.State.Set("proximaParada", (long)index);
                    await VisitAsync(ctx, stops[index], index, stops.Count, ct);
                    ctx.State.Increment("paradasVisitadas");
                }

                ctx.State.Set("proximaParada", 0L);
                var tours = ctx.State.Increment("passeiosCompletos");
                ctx.Log.Info($"passeio nº {tours} completo.");
                if (!repeat)
                {
                    break;
                }

                index = 0;
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"passeio interrompido pelo jogo: {ex.Message}");
        }
        finally
        {
            await Guide.StopWalkingAsync(ctx);
        }
    }

    private static async Task VisitAsync(ScriptContext ctx, TourStop stop, int index, int total, CancellationToken ct)
    {
        await Guide.WaitWhilePausedAsync(ctx, ct);
        ctx.Log.Info($"parada {index + 1}/{total}: {stop.Title}");

        await Guide.TurnAsync(ctx, stop.TurnDegrees, ct);
        if (stop.WalkSeconds > 0)
        {
            await Guide.WalkAsync(ctx, TimeSpan.FromSeconds(stop.WalkSeconds), ct);
        }

        // O emote toca enquanto o guia fala; os dois terminam antes da próxima parada.
        var emote = Guide.PlayEmoteAsync(ctx, stop.Emote, ct);
        try
        {
            foreach (var line in stop.Lines)
            {
                await Guide.WaitWhilePausedAsync(ctx, ct);
                await Guide.NarrateAsync(ctx, line, ct);
                await Task.Delay(Guide.ReadingTime(line), ct);
            }
        }
        finally
        {
            await emote;
        }

        if (stop.Jump)
        {
            await Guide.JumpAsync(ctx, ct);
        }
    }
}
