using System.Globalization;

namespace ModBridge.Sdk;

/// <summary>
/// Estatísticas simples de uma imagem BGRA (brilho, contraste, cor média), calculadas em código gerenciado sem
/// decodificar PNG/JPEG. Use com os quadros da captura de tela (<see cref="FrameReader"/>, <c>media.screen</c>):
/// <code>
/// var status = await client.Media.StartScreenCaptureAsync(session, maxWidth: 320, maxHeight: 180, fps: 2);
/// using var frames = client.Media.OpenFrameReader(status);
/// var frame = await frames.WaitNextAsync(TimeSpan.FromSeconds(2));
/// var stats = ImageStats.FromFrame(frame);
/// if (stats.IsDark()) Console.WriteLine("tela escura (noite, caverna ou carregando)");
/// </code>
/// Os bytes PNG/JPEG de um print (<see cref="ScreenshotResult.Data"/>) são para gravar, anexar ou mandar a uma IA;
/// para medir a imagem no script, use os quadros BGRA.
/// </summary>
/// <param name="Width">Largura da imagem.</param>
/// <param name="Height">Altura da imagem.</param>
/// <param name="SampledPixels">Pixels amostrados (a amostragem pula pixels em imagens grandes).</param>
/// <param name="Brightness">Brilho médio: luma Rec. 709, de 0 (preto) a 1 (branco).</param>
/// <param name="Contrast">Desvio padrão da luma (0 = imagem de uma cor só; ~0,5 = metade preta, metade branca).</param>
/// <param name="AverageRed">Vermelho médio, 0..255.</param>
/// <param name="AverageGreen">Verde médio, 0..255.</param>
/// <param name="AverageBlue">Azul médio, 0..255.</param>
/// <param name="DarkFraction">Fração dos pixels com luma abaixo de <see cref="DarkLuma"/>.</param>
/// <param name="BrightFraction">Fração dos pixels com luma acima de <see cref="BrightLuma"/>.</param>
public sealed record ImageStats(
    int Width,
    int Height,
    int SampledPixels,
    double Brightness,
    double Contrast,
    double AverageRed,
    double AverageGreen,
    double AverageBlue,
    double DarkFraction,
    double BrightFraction)
{
    /// <summary>Luma abaixo da qual um pixel conta como escuro.</summary>
    public const double DarkLuma = 0.1;

    /// <summary>Luma acima da qual um pixel conta como claro.</summary>
    public const double BrightLuma = 0.9;

    /// <summary>Quantas amostras, no máximo, a amostragem automática tenta usar.</summary>
    public const int AutoSampleTarget = 65536;

    /// <summary>A imagem está escura (brilho médio abaixo de <paramref name="threshold"/>)?</summary>
    public bool IsDark(double threshold = 0.15) => Brightness < threshold;

    /// <summary>A imagem está clara (brilho médio acima de <paramref name="threshold"/>)?</summary>
    public bool IsBright(double threshold = 0.85) => Brightness > threshold;

    /// <summary>A imagem é quase de uma cor só (tela preta, branca ou de carregamento)?</summary>
    public bool IsUniform(double maxContrast = 0.02) => Contrast <= maxContrast;

    /// <summary>Estatísticas de um quadro da memória compartilhada.</summary>
    /// <param name="frame">Quadro (formato <see cref="FrameFormat.Bgra8"/>).</param>
    /// <param name="step">Amostra 1 a cada <paramref name="step"/> pixels nas duas direções (0 = automático).</param>
    /// <exception cref="NotSupportedException">Formato de pixel diferente de BGRA.</exception>
    public static ImageStats FromFrame(Frame frame, int step = 0)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Format != FrameFormat.Bgra8)
        {
            throw new NotSupportedException($"Formato de quadro não suportado: {frame.Format} (esperado Bgra8).");
        }

        return FromBgra(frame.Data, frame.Width, frame.Height, frame.Stride, step);
    }

    /// <summary>Estatísticas de pixels BGRA de 8 bits por canal.</summary>
    /// <param name="pixels">Pixels, linha a linha.</param>
    /// <param name="width">Largura.</param>
    /// <param name="height">Altura.</param>
    /// <param name="stride">Bytes por linha (0 = <c>width * 4</c>).</param>
    /// <param name="step">Amostra 1 a cada <paramref name="step"/> pixels nas duas direções (0 = automático).</param>
    /// <exception cref="ArgumentOutOfRangeException">Dimensões inválidas.</exception>
    /// <exception cref="ArgumentException">Menos bytes do que as dimensões pedem.</exception>
    public static ImageStats FromBgra(ReadOnlySpan<byte> pixels, int width, int height, int stride = 0, int step = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegative(stride);
        ArgumentOutOfRangeException.ThrowIfNegative(step);
        var rowBytes = checked(width * 4);
        if (stride == 0)
        {
            stride = rowBytes;
        }

        if (stride < rowBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(stride), stride, $"O stride precisa ter pelo menos {rowBytes} bytes (largura × 4).");
        }

        var needed = (long)stride * (height - 1) + rowBytes;
        if (pixels.Length < needed)
        {
            throw new ArgumentException($"Faltam pixels: {pixels.Length} bytes para {width}x{height} (precisa de {needed}).", nameof(pixels));
        }

        if (step == 0)
        {
            step = AutoStep(width, height);
        }

        double sumR = 0, sumG = 0, sumB = 0, sumLuma = 0, sumLuma2 = 0;
        long samples = 0, dark = 0, bright = 0;
        for (var y = 0; y < height; y += step)
        {
            var row = pixels.Slice(y * stride, rowBytes);
            for (var x = 0; x < width; x += step)
            {
                var i = x * 4;
                double b = row[i];
                double g = row[i + 1];
                double r = row[i + 2];
                var luma = ((0.2126 * r) + (0.7152 * g) + (0.0722 * b)) / 255.0;
                sumR += r;
                sumG += g;
                sumB += b;
                sumLuma += luma;
                sumLuma2 += luma * luma;
                if (luma < DarkLuma)
                {
                    dark++;
                }
                else if (luma > BrightLuma)
                {
                    bright++;
                }

                samples++;
            }
        }

        var n = (double)samples;
        var mean = sumLuma / n;
        var variance = Math.Max(0, (sumLuma2 / n) - (mean * mean));
        return new ImageStats(
            width,
            height,
            (int)Math.Min(samples, int.MaxValue),
            mean,
            Math.Sqrt(variance),
            sumR / n,
            sumG / n,
            sumB / n,
            dark / n,
            bright / n);
    }

    /// <summary>Passo de amostragem para usar no máximo ~<see cref="AutoSampleTarget"/> pixels.</summary>
    public static int AutoStep(int width, int height)
    {
        var pixels = (double)width * height;
        return pixels <= AutoSampleTarget ? 1 : Math.Max(1, (int)Math.Ceiling(Math.Sqrt(pixels / AutoSampleTarget)));
    }

    /// <inheritdoc />
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"{Width}x{Height} brilho {Brightness:0.00} contraste {Contrast:0.00} cor média R{AverageRed:0} G{AverageGreen:0} B{AverageBlue:0} escuros {DarkFraction:P0} claros {BrightFraction:P0}");
}
