using System.Globalization;
using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Um print (<see cref="MediaApi.CaptureScreenshotAsync"/>). <see cref="Data"/> traz os bytes PNG/JPEG (se
/// pedidos) e <see cref="Path"/> o arquivo salvo (se pedido). Os bytes servem para gravar, anexar ou mandar a uma
/// IA; para medir brilho/cor sem decodificar imagem, use a captura de tela (<see cref="FrameReader"/>) com
/// <see cref="ImageStats"/>.
/// </summary>
public sealed class ScreenshotResult
{
    /// <summary>Arquivo salvo na pasta de mídia (vazio se <see cref="ScreenshotOptions.SaveFile"/> = falso).</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>Bytes da imagem (vazio se <see cref="ScreenshotOptions.IncludeData"/> = falso).</summary>
    public byte[] Data { get; init; } = [];

    /// <summary>Largura em pixels.</summary>
    public int Width { get; init; }

    /// <summary>Altura em pixels.</summary>
    public int Height { get; init; }

    /// <summary>Formato (PNG ou JPEG).</summary>
    public ImageFormat Format { get; init; }

    /// <summary>Momento da captura (Unix epoch, µs).</summary>
    public long TimestampUs { get; init; }

    /// <summary>Tamanho da imagem codificada, em bytes.</summary>
    public long SizeBytes { get; init; }

    /// <summary>Momento da captura.</summary>
    public DateTimeOffset Timestamp => DateTimeOffset.UnixEpoch.AddTicks(TimestampUs * 10);

    /// <summary>Há arquivo salvo?</summary>
    public bool HasFile => !string.IsNullOrEmpty(Path);

    /// <summary>Os bytes vieram na resposta?</summary>
    public bool HasData => Data.Length > 0;

    /// <summary>Tipo MIME (<c>image/png</c> ou <c>image/jpeg</c>), útil para mandar a uma IA.</summary>
    public string MimeType => Format == ImageFormat.Jpeg ? "image/jpeg" : "image/png";

    /// <summary>Extensão de arquivo (<c>.png</c> ou <c>.jpg</c>).</summary>
    public string Extension => Format == ImageFormat.Jpeg ? ".jpg" : ".png";

    /// <summary>Converte a resposta do bridge.</summary>
    public static ScreenshotResult FromProto(Screenshot screenshot)
    {
        ArgumentNullException.ThrowIfNull(screenshot);
        return new ScreenshotResult
        {
            Path = screenshot.Path,
            Data = screenshot.Data.IsEmpty ? [] : screenshot.Data.ToByteArray(),
            Width = (int)screenshot.Width,
            Height = (int)screenshot.Height,
            Format = screenshot.Format,
            TimestampUs = screenshot.TimestampUs,
            SizeBytes = (long)screenshot.SizeBytes,
        };
    }

    /// <summary>Os bytes começam com a assinatura PNG (<c>89 50 4E 47 0D 0A 1A 0A</c>)?</summary>
    public static bool IsPng(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 8
        && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
        && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A;

    /// <summary>Os bytes começam com a assinatura JPEG (<c>FF D8 FF</c>)?</summary>
    public static bool IsJpeg(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;

    /// <summary>Os bytes em Base64 (para APIs que recebem imagem em texto). Vazio sem <see cref="Data"/>.</summary>
    public string ToBase64() => Convert.ToBase64String(Data);

    /// <summary>Os bytes: os da resposta ou, sem eles, os do arquivo salvo.</summary>
    /// <exception cref="InvalidOperationException">Sem bytes e sem arquivo.</exception>
    public async Task<byte[]> ReadBytesAsync(CancellationToken ct = default)
    {
        if (HasData)
        {
            return Data;
        }

        if (!HasFile)
        {
            throw new InvalidOperationException("O print não tem bytes nem arquivo (IncludeData e SaveFile desligados).");
        }

        return await File.ReadAllBytesAsync(Path, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override string ToString()
    {
        var where = HasFile ? Path : "(sem arquivo)";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"print {Width}x{Height} {Extension.TrimStart('.')} {SizeBytes / 1024.0:0.#} KB {where}");
    }
}

/// <summary>Um clipe de áudio (evento <c>media.audio_clip</c>): WAV PCM 16 bits na pasta de mídia.</summary>
public sealed class AudioClipInfo
{
    /// <summary>Arquivo WAV.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>Sessão de origem (vazio quando a fonte é o sistema).</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>Momento do evento (fim do clipe).</summary>
    public DateTimeOffset Timestamp { get; init; }

    /// <summary>Duração do clipe.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>Por que fechou (<see cref="AudioClipReasons"/>: <c>fixed</c>, <c>silence</c>, <c>max</c>, <c>stop</c>).</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>Nível médio (RMS) em dBFS (0 = máximo; mais negativo = mais baixo).</summary>
    public double RmsDb { get; init; }

    /// <summary>Pico em dBFS.</summary>
    public double PeakDb { get; init; }

    /// <summary>Taxa de amostragem (Hz).</summary>
    public int SampleRate { get; init; }

    /// <summary>Canais.</summary>
    public int Channels { get; init; }

    /// <summary>Tamanho do arquivo, em bytes.</summary>
    public long SizeBytes { get; init; }

    /// <summary>Bytes do WAV (só com <see cref="AudioClipOptions.IncludeData"/>; nulo sem eles).</summary>
    public byte[]? Data { get; init; }

    /// <summary>Os bytes do WAV vieram no evento?</summary>
    public bool HasData => Data is { Length: > 0 };

    /// <summary>Evento de origem (nulo se o objeto não veio de um evento).</summary>
    public GameEvent? Event { get; init; }

    /// <inheritdoc />
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"clipe de áudio {Duration.TotalMilliseconds:0} ms ({Reason}) rms {RmsDb:0.0} dB pico {PeakDb:0.0} dB {Path}");
}

/// <summary>
/// Um arquivo de mídia: resposta de <see cref="MediaApi.SaveReplayAsync"/> ou eventos <c>media.screenshot</c>,
/// <c>media.audio_clip</c>, <c>media.video_clip</c> e <c>media.replay_saved</c>.
/// </summary>
public sealed class MediaFileInfo
{
    /// <summary>Caminho do arquivo.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>Tipo (<see cref="MediaFileKinds"/>: <c>screenshot</c>, <c>audio_clip</c>, <c>video_clip</c>, <c>replay</c>).</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>Sessão de origem (vazio quando a fonte é o sistema ou desconhecida).</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>Momento do evento (ou da resposta, para <see cref="MediaApi.SaveReplayAsync"/>).</summary>
    public DateTimeOffset Timestamp { get; init; }

    /// <summary>Início do conteúdo gravado, quando o bridge informa.</summary>
    public DateTimeOffset? StartTime { get; init; }

    /// <summary>Duração (zero para prints).</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>Largura em pixels (0 para áudio).</summary>
    public int Width { get; init; }

    /// <summary>Altura em pixels (0 para áudio).</summary>
    public int Height { get; init; }

    /// <summary>Quadros por segundo do vídeo (0 quando não informado).</summary>
    public double Fps { get; init; }

    /// <summary>O vídeo tem áudio (AAC)?</summary>
    public bool HasAudio { get; init; }

    /// <summary>Tamanho do arquivo, em bytes.</summary>
    public long SizeBytes { get; init; }

    /// <summary>Rótulo do replay (<see cref="MediaApi.SaveReplayAsync"/>), ou nulo.</summary>
    public string? Label { get; init; }

    /// <summary>Formato do print (<c>png</c>/<c>jpeg</c>), quando informado.</summary>
    public string? Format { get; init; }

    /// <summary>Evento de origem (nulo para a resposta de um RPC).</summary>
    public GameEvent? Event { get; init; }

    /// <summary>É vídeo (clipe ou replay)?</summary>
    public bool IsVideo => Kind is MediaFileKinds.VideoClip or MediaFileKinds.Replay;

    /// <summary>Converte a resposta de <c>SaveReplay</c>.</summary>
    public static MediaFileInfo FromProto(MediaFile file, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        return new MediaFileInfo
        {
            Path = file.Path,
            Kind = file.Kind,
            Timestamp = DateTimeOffset.UtcNow,
            StartTime = file.StartUs > 0 ? DateTimeOffset.UnixEpoch.AddTicks(file.StartUs * 10) : null,
            Duration = TimeSpan.FromMilliseconds(Math.Max(0, file.DurationMs)),
            Width = (int)file.Width,
            Height = (int)file.Height,
            HasAudio = file.HasAudio,
            SizeBytes = (long)file.SizeBytes,
            Label = string.IsNullOrEmpty(label) ? null : label,
        };
    }

    /// <inheritdoc />
    public override string ToString()
    {
        var label = string.IsNullOrEmpty(Label) ? string.Empty : $" \"{Label}\"";
        var size = Width > 0 ? $" {Width}x{Height}" : string.Empty;
        var duration = Duration > TimeSpan.Zero ? $" {Duration.TotalSeconds:0.0} s" : string.Empty;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{Kind}{label}{size}{duration} {SizeBytes / 1024.0:0.#} KB {Path}");
    }
}

/// <summary>Falha numa ferramenta de mídia (evento <c>media.error</c>).</summary>
/// <param name="Tool">Ferramenta (<see cref="MediaToolNames"/>: <c>screenshot</c>, <c>audio_clips</c>, <c>video</c>).</param>
/// <param name="Message">Mensagem do bridge.</param>
/// <param name="Session">Sessão de origem (vazio quando a fonte é o sistema).</param>
/// <param name="Timestamp">Momento do evento.</param>
public sealed record MediaErrorInfo(string Tool, string Message, string Session, DateTimeOffset Timestamp)
{
    /// <inheritdoc />
    public override string ToString() => $"erro de mídia ({Tool}): {Message}";
}
