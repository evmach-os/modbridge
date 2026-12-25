// Vision — "ver" o mundo pela captura de tela do bridge (media.screen): brilho médio de um quadro.
//
// O VRChat não expõe o mundo pelo OSC; para "ver", o caminho é a captura da janela do jogo. O bridge escreve os
// quadros numa memória compartilhada (FrameReader, só Windows). Aqui a captura roda sob demanda e pequena
// (320×180): pede um quadro, lê, calcula a luminância média de uma amostra de pixels (0 = preto, 1 = branco).
//
// Se o bridge não tiver captura (sem media.screen, ex.: --no-media), a ação "observar-ambiente" nem chama isto.

public static class Vision
{
    private static readonly object Sync = new();
    private static bool _startedByUs;

    /// <summary>
    /// Brilho médio (0 a 1) de um quadro novo da janela do jogo, ou nulo se não veio quadro. Liga a captura sob
    /// demanda se ela estiver desligada.
    /// </summary>
    /// <exception cref="ModBridgeException">O bridge recusou a captura.</exception>
    public static async Task<double?> MeasureBrightnessAsync(ScriptContext ctx, CancellationToken ct)
    {
        var media = ctx.Client.Media;
        var status = await media.GetStatusAsync(ct);
        if (!status.ScreenActive)
        {
            status = await media.StartScreenCaptureAsync(ctx.Session, maxWidth: 320, maxHeight: 180, onDemand: true, ct: ct);
            lock (Sync)
            {
                _startedByUs = true;
            }
        }

        await media.CaptureFrameAsync(TimeSpan.FromSeconds(2), ct);
        using var reader = media.OpenFrameReader(status);
        if (!reader.TryReadLatest(out var frame))
        {
            return null;
        }

        var brightness = AverageBrightness(frame);
        return double.IsNaN(brightness) ? null : (double?)brightness;
    }

    /// <summary>Desliga a captura, se foi este projeto que ligou.</summary>
    public static async Task StopIfStartedAsync(ScriptContext ctx)
    {
        lock (Sync)
        {
            if (!_startedByUs)
            {
                return;
            }

            _startedByUs = false;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await ctx.Client.Media.StopScreenCaptureAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException or ObjectDisposedException)
        {
            ctx.Log.Debug($"não deu para desligar a captura: {ex.Message}");
        }
    }

    /// <summary>
    /// Luminância média (Rec. 709) de uma grade de ~64×36 pixels do quadro BGRA. NaN se o formato não for BGRA.
    /// </summary>
    public static double AverageBrightness(Frame frame)
    {
        if (frame.Format != FrameFormat.Bgra8 || frame.Width <= 0 || frame.Height <= 0)
        {
            return double.NaN;
        }

        var stepX = Math.Max(1, frame.Width / 64);
        var stepY = Math.Max(1, frame.Height / 36);
        double sum = 0;
        long count = 0;
        for (var y = 0; y < frame.Height; y += stepY)
        {
            var row = frame.GetRow(y);
            for (var x = 0; x < frame.Width; x += stepX)
            {
                var i = x * 4;
                if (i + 2 >= row.Length)
                {
                    break;
                }

                // BGRA: azul, verde, vermelho, alfa.
                sum += (0.0722 * row[i]) + (0.7152 * row[i + 1]) + (0.2126 * row[i + 2]);
                count++;
            }
        }

        return count == 0 ? double.NaN : sum / count / 255.0;
    }
}
