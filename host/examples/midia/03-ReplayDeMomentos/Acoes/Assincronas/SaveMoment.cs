// SaveMoment — ação assíncrona "salvar-momento" (argumento opcional "motivo").
//
// 1. Sem replay buffer ligado, só avisa. Com o último replay salvo há menos de Moments.Cooldown, ignora (vários
//    momentos seguidos viram um vídeo só).
// 2. Espera Moments.AfterEvent (3 s) para o vídeo mostrar também o que veio logo depois do momento.
// 3. SaveReplayAsync(20 s, motivo): o bridge remuxa o buffer num MP4 sem recodificar (rápido) e emite
//    media.replay_saved com o motivo em "label".
// 4. Guarda um histórico dos 10 últimos no ctx.State.
//
// Concurrency = Skip: enquanto um replay está sendo salvo, novos pedidos são ignorados.

[Action("salvar-momento", Description = "Salva os últimos segundos do jogo num MP4 (argumento opcional: motivo).", Concurrency = ActionConcurrency.Skip)]
public sealed class SaveMoment : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var reason = args.Get("motivo", "manual");
        if (!Moments.Ready)
        {
            ctx.Log.Info($"replay desligado: o momento \"{reason}\" não foi salvo.");
            return;
        }

        if (!Moments.TryBeginSave())
        {
            ctx.Log.Debug($"momento \"{reason}\" ignorado: o último replay foi salvo há menos de {Moments.Cooldown.TotalSeconds:0} s.");
            return;
        }

        ctx.Log.Info($"momento: {reason}! Salvando o replay em {Moments.AfterEvent.TotalSeconds:0} s...");
        await Task.Delay(Moments.AfterEvent, ct);

        try
        {
            var file = await ctx.Client.Media.SaveReplayAsync(Moments.SaveSeconds, reason, ct);
            var count = ctx.State.Increment("momentos");
            var history = ctx.State.Get("historico", new List<string>());
            history.Add($"{DateTimeOffset.Now:dd/MM HH:mm:ss} {reason} → {file.Path}");
            while (history.Count > 10)
            {
                history.RemoveAt(0);
            }

            ctx.State.Set("historico", history);
            ctx.Log.Info(
                $"momento nº {count} salvo: {file.Duration.TotalSeconds:0} s, {file.SizeBytes / (1024.0 * 1024.0):0.0} MB"
                + $"{(file.HasAudio ? ", com áudio" : string.Empty)} → {file.Path}");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"não deu para salvar o replay ({reason}): {ex.Message}");
        }
    }
}
