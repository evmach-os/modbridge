// TimedEmote — ação assíncrona "emote": toca um emote do avatar por alguns segundos.
//
// VRCEmote = número → espera → VRCEmote = 0 (no finally, com token próprio: volta mesmo se o projeto parar no
// meio). Concurrency = Queue: emotes pedidos em sequência tocam um depois do outro, sem se atropelar.
// Argumentos: "numero" (padrão 1 = acenar nos avatares padrão) e "segundos" (padrão 3, de 0,5 a 30).
//
// Usa a sobrecarga com dicionário de World.SetEntityParametersAsync (vários parâmetros num comando só).

[Action("emote", Description = "Toca um emote do avatar (argumentos \"numero\" e \"segundos\").", Concurrency = ActionConcurrency.Queue)]
public sealed class TimedEmote : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var emote = (int)Math.Clamp(args.Get("numero", 1L), 0, 255);
        var duration = TimeSpan.FromSeconds(Math.Clamp(args.Get("segundos", 3.0), 0.5, 30));
        if (!ctx.Session.Capabilities.Has(CapabilityNames.EntityParameters))
        {
            ctx.Log.Info($"sem entity.parameters: o emote {emote} fica só no log.");
            return;
        }

        if (emote == 0)
        {
            return;
        }

        var count = ctx.State.Increment("emotes");
        ctx.Log.Info($"emote {emote} por {duration.TotalSeconds:0.#} s (nº {count}).");
        try
        {
            await ctx.Session.World.SetEntityParametersAsync(
                null,
                new Dictionary<string, object?> { [Assistant.EmoteParameter] = emote },
                ct);
            await Task.Delay(duration, ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o emote {emote} não tocou: {ex.Message}");
        }
        finally
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await ctx.Session.World.SetEntityParametersAsync(
                    null,
                    new Dictionary<string, object?> { [Assistant.EmoteParameter] = 0 },
                    timeout.Token);
            }
            catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException or ObjectDisposedException)
            {
                // O VRChat solta o emote sozinho quando ele acaba.
            }
        }
    }
}
