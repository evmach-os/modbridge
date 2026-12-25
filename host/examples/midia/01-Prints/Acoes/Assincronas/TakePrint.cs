// TakePrint — ação assíncrona "tirar-print" (argumento opcional "motivo").
//
// 1. Pede o print ao bridge (CaptureScreenshotAsync, capacidade media.screen): PNG no tamanho nativo, salvo na
//    pasta de mídia (%LOCALAPPDATA%\ModBridge\media\<sessão>\screenshots\, ou MODBRIDGE_MEDIA_DIR).
// 2. Guarda o caminho em ctx.State["prints"] e apaga os mais antigos quando passa de Prints.KeepLatest (20).
//    Só apaga arquivos que ESTE projeto criou; o bridge ainda tem a retenção dele (bridge.json → media).
// 3. Se falhar (o mock não tem janela, o jogo minimizou ou fechou), avisa e pausa os prints por 30 s.
//
// Concurrency = Queue: o print periódico e os das mortes entram numa fila, um de cada vez.

using System.IO;

[Action("tirar-print", Description = "Tira um print da janela do jogo (argumento opcional: motivo).", Concurrency = ActionConcurrency.Queue)]
public sealed class TakePrint : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var reason = args.Get("motivo", "manual");
        if (!Prints.CanCapture(ctx))
        {
            return;
        }

        ScreenshotResult shot;
        try
        {
            shot = await ctx.Client.Media.CaptureScreenshotAsync(Prints.Options(ctx), ct);
        }
        catch (ModBridgeException ex)
        {
            Prints.PauseAfterError();
            var failures = ctx.State.Increment("falhas");
            ctx.Log.Warn(
                $"print ({reason}) falhou: {ex.Message} — nova tentativa em {Prints.PauseAfterFailure.TotalSeconds:0} s "
                + $"({failures} falha(s) até agora).");
            return;
        }

        if (!shot.HasFile)
        {
            ctx.Log.Warn($"print ({reason}) sem arquivo: o bridge não salvou.");
            return;
        }

        // Retenção própria: a lista fica no estado e sobrevive ao hot reload.
        var kept = ctx.State.Get("prints", new List<string>());
        kept.Add(shot.Path);
        var removed = 0;
        while (kept.Count > Prints.KeepLatest)
        {
            if (TryDelete(kept[0]))
            {
                removed++;
            }

            kept.RemoveAt(0);
        }

        ctx.State.Set("prints", kept);
        var total = ctx.State.Increment("total");
        var cleanup = removed > 0 ? $"; {removed} antigo(s) apagado(s)" : string.Empty;
        ctx.Log.Info(
            $"print nº {total} ({reason}): {shot.Width}x{shot.Height}, {shot.SizeBytes / 1024.0:0} KB → {shot.Path} "
            + $"({kept.Count} guardado(s){cleanup}).");
    }

    /// <summary>Apaga um print antigo (só imagens; ignora se já sumiu ou está em uso).</summary>
    private static bool TryDelete(string path)
    {
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
