using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Opções de um print (<see cref="MediaApi.CaptureScreenshotAsync"/>). Alvo, na ordem de prioridade: janela do
/// jogo da <see cref="Session"/>, <see cref="ProcessId"/>, <see cref="WindowTitle"/> (contém, sem diferenciar
/// maiúsculas) e <see cref="MonitorIndex"/>. Tudo vazio = a janela da captura de tela ativa, ou a do jogo da única
/// sessão. Padrão: PNG no tamanho nativo, com arquivo salvo e bytes devolvidos.
/// <code>
/// var shot = await client.Media.CaptureScreenshotAsync(ScreenshotOptions.ForWindow("Notepad") with { MaxWidth = 640 });
/// </code>
/// </summary>
public sealed record ScreenshotOptions
{
    /// <summary>Qualidade JPEG usada pelo bridge quando <see cref="JpegQuality"/> é 0.</summary>
    public const uint DefaultJpegQuality = 85;

    /// <summary>Sessão cujo jogo será fotografado (nulo/vazio = sem sessão).</summary>
    public string? Session { get; init; }

    /// <summary>Processo alvo (0 = nenhum).</summary>
    public uint ProcessId { get; init; }

    /// <summary>Parte do título da janela alvo (nulo/vazio = nenhum).</summary>
    public string? WindowTitle { get; init; }

    /// <summary>Monitor alvo, quando não há sessão, processo nem janela.</summary>
    public uint MonitorIndex { get; init; }

    /// <summary>Formato da imagem (padrão PNG).</summary>
    public ImageFormat Format { get; init; } = ImageFormat.Png;

    /// <summary>Qualidade do JPEG, 1..100 (0 = <see cref="DefaultJpegQuality"/>). Ignorada no PNG.</summary>
    public uint JpegQuality { get; init; }

    /// <summary>Largura máxima, mantendo a proporção (0 = tamanho nativo).</summary>
    public uint MaxWidth { get; init; }

    /// <summary>Altura máxima, mantendo a proporção (0 = tamanho nativo).</summary>
    public uint MaxHeight { get; init; }

    /// <summary>Devolve os bytes da imagem em <see cref="ScreenshotResult.Data"/> (padrão: sim).</summary>
    public bool IncludeData { get; init; } = true;

    /// <summary>
    /// Grava o arquivo na pasta de mídia e emite <c>media.screenshot</c> (padrão: sim). A pasta segue a retenção do
    /// bridge (<c>bridge.json</c> → <c>media</c>).
    /// </summary>
    public bool SaveFile { get; init; } = true;

    /// <summary>Print da janela do jogo de uma sessão.</summary>
    public static ScreenshotOptions ForSession(GameSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new ScreenshotOptions { Session = session.Id };
    }

    /// <summary>Print de uma janela pelo título (contém, sem diferenciar maiúsculas).</summary>
    public static ScreenshotOptions ForWindow(string windowTitle)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(windowTitle);
        return new ScreenshotOptions { WindowTitle = windowTitle };
    }

    /// <summary>Print em JPEG (menor; bom para mandar a uma IA).</summary>
    public static ScreenshotOptions Jpeg(uint quality = DefaultJpegQuality) =>
        new() { Format = ImageFormat.Jpeg, JpegQuality = quality };

    /// <summary>Converte para a requisição gRPC (valida as opções).</summary>
    /// <exception cref="ArgumentException">Nem bytes nem arquivo pedidos, ou qualidade JPEG fora de 0..100.</exception>
    public CaptureScreenshotRequest ToRequest()
    {
        if (!IncludeData && !SaveFile)
        {
            throw new ArgumentException(
                "Print sem destino: peça os bytes (IncludeData), o arquivo (SaveFile) ou os dois.");
        }

        if (JpegQuality > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(JpegQuality), JpegQuality, "A qualidade JPEG vai de 1 a 100 (0 = 85).");
        }

        return new CaptureScreenshotRequest
        {
            Session = Session ?? string.Empty,
            ProcessId = ProcessId,
            WindowTitle = WindowTitle ?? string.Empty,
            MonitorIndex = MonitorIndex,
            Format = Format,
            JpegQuality = JpegQuality,
            MaxWidth = MaxWidth,
            MaxHeight = MaxHeight,
            IncludeData = IncludeData,
            SaveFile = SaveFile,
        };
    }
}

/// <summary>
/// Opções dos clipes de áudio (<see cref="MediaApi.StartAudioClipsAsync"/>). Padrão: <b>só o áudio do jogo</b>
/// (process loopback do processo da sessão), clipes de duração fixa de 3 s, sem os bytes nos eventos. O áudio do
/// sistema todo só com <see cref="SystemAudio"/> = verdadeiro, pedido explicitamente.
/// <code>
/// await client.Media.StartAudioClipsAsync(AudioClipOptions.SilenceSplit() with { Session = session.Id });
/// </code>
/// </summary>
public sealed record AudioClipOptions
{
    /// <summary>Limiar de silêncio padrão (dBFS).</summary>
    public const float DefaultSilenceThresholdDb = -45f;

    /// <summary>Duração padrão dos clipes no modo fixo (3 s).</summary>
    public static TimeSpan DefaultClipLength { get; } = TimeSpan.FromMilliseconds(3000);

    /// <summary>Silêncio que fecha um clipe no modo por silêncio (300 ms).</summary>
    public static TimeSpan DefaultSilenceDuration { get; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Tamanho máximo de um clipe no modo por silêncio (15 s).</summary>
    public static TimeSpan DefaultMaxSilenceClipLength { get; } = TimeSpan.FromMilliseconds(15000);

    /// <summary>Clipes menores que isto são descartados no modo por silêncio (250 ms).</summary>
    public static TimeSpan DefaultMinClipLength { get; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Sessão cujo jogo será ouvido (nulo/vazio = a única sessão, ou <see cref="ProcessId"/>).</summary>
    public string? Session { get; init; }

    /// <summary>Processo cujo áudio será gravado (0 = o da sessão).</summary>
    public uint ProcessId { get; init; }

    /// <summary>
    /// Grava o áudio do <b>sistema todo</b> (tudo o que toca no computador, inclusive outros programas e chamadas de
    /// voz). Desligado por padrão; ligue só quando o usuário pedir.
    /// </summary>
    public bool SystemAudio { get; init; }

    /// <summary>Modo: duração fixa (padrão) ou um clipe por trecho com som (<see cref="AudioClipMode.Silence"/>).</summary>
    public AudioClipMode Mode { get; init; } = AudioClipMode.Fixed;

    /// <summary>
    /// Modo fixo: duração de cada clipe (padrão 3 s). Modo por silêncio: tamanho máximo de um clipe (o bridge usa
    /// 15 s quando é zero). Zero = padrão do bridge.
    /// </summary>
    public TimeSpan ClipLength { get; init; } = DefaultClipLength;

    /// <summary>Modo por silêncio: quanto silêncio fecha o clipe (padrão 300 ms).</summary>
    public TimeSpan SilenceDuration { get; init; } = DefaultSilenceDuration;

    /// <summary>Modo por silêncio: limiar em dBFS (negativo; padrão −45 dB). Abaixo dele é silêncio.</summary>
    public float SilenceThresholdDb { get; init; } = DefaultSilenceThresholdDb;

    /// <summary>Modo por silêncio: clipes menores que isso são descartados (padrão 250 ms).</summary>
    public TimeSpan MinClipLength { get; init; } = DefaultMinClipLength;

    /// <summary>
    /// Os eventos <c>media.audio_clip</c> também trazem os bytes do WAV (<see cref="AudioClipInfo.Data"/>), para
    /// processar sem ler o arquivo (ex.: reconhecimento de fala). Padrão: não.
    /// </summary>
    public bool IncludeData { get; init; }

    /// <summary>Clipes de duração fixa (padrão 3 s) do jogo.</summary>
    public static AudioClipOptions Fixed(TimeSpan? length = null) =>
        new() { Mode = AudioClipMode.Fixed, ClipLength = length ?? DefaultClipLength };

    /// <summary>
    /// Um clipe por trecho com som: abre quando o nível passa de <paramref name="thresholdDb"/> e fecha depois de
    /// <paramref name="silence"/> abaixo dele (padrão 300 ms e −45 dB), ou ao atingir <paramref name="maxClip"/>
    /// (padrão 15 s). Clipes menores que <paramref name="minClip"/> (padrão 250 ms) são descartados.
    /// </summary>
    public static AudioClipOptions SilenceSplit(
        TimeSpan? silence = null,
        float thresholdDb = DefaultSilenceThresholdDb,
        TimeSpan? maxClip = null,
        TimeSpan? minClip = null) =>
        new()
        {
            Mode = AudioClipMode.Silence,
            SilenceDuration = silence ?? DefaultSilenceDuration,
            SilenceThresholdDb = thresholdDb,
            ClipLength = maxClip ?? DefaultMaxSilenceClipLength,
            MinClipLength = minClip ?? DefaultMinClipLength,
        };

    /// <summary>Clipes (padrão: fixos de 3 s) do jogo de uma sessão.</summary>
    public static AudioClipOptions ForSession(GameSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new AudioClipOptions { Session = session.Id };
    }

    /// <summary>Converte para a requisição gRPC (valida as opções).</summary>
    /// <exception cref="ArgumentOutOfRangeException">Duração negativa ou limiar positivo.</exception>
    public StartAudioClipsRequest ToRequest()
    {
        if (float.IsNaN(SilenceThresholdDb) || SilenceThresholdDb > 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(SilenceThresholdDb),
                SilenceThresholdDb,
                "O limiar de silêncio é em dBFS e precisa ser negativo (ex.: -45).");
        }

        return new StartAudioClipsRequest
        {
            Session = Session ?? string.Empty,
            ProcessId = ProcessId,
            SystemAudio = SystemAudio,
            Mode = Mode,
            ClipMs = MediaOptionMath.ToMilliseconds(ClipLength, nameof(ClipLength)),
            SilenceMs = MediaOptionMath.ToMilliseconds(SilenceDuration, nameof(SilenceDuration)),
            SilenceThresholdDb = SilenceThresholdDb,
            MinClipMs = MediaOptionMath.ToMilliseconds(MinClipLength, nameof(MinClipLength)),
            IncludeData = IncludeData,
        };
    }
}

/// <summary>
/// Opções dos clipes de vídeo e do replay buffer (<see cref="MediaApi.StartVideoClipsAsync"/>). Padrão: até
/// 1280x720 (HD, mantendo a proporção), 15 fps, com o áudio do jogo (AAC), clipes contínuos de 10 s e replay dos
/// últimos 30 s. Limites do bridge: no máximo <see cref="MaxFpsLimit"/> fps e
/// <see cref="MaxWidthLimit"/>x<see cref="MaxHeightLimit"/>. Alvo como no print.
/// <code>
/// await client.Media.StartVideoClipsAsync(VideoClipOptions.ReplayOnly(30) with { Session = session.Id });
/// var replay = await client.Media.SaveReplayAsync(15, "vitória");
/// </code>
/// </summary>
public sealed record VideoClipOptions
{
    /// <summary>Quadros por segundo máximos.</summary>
    public const uint MaxFpsLimit = 15;

    /// <summary>Largura máxima aceita.</summary>
    public const uint MaxWidthLimit = 1280;

    /// <summary>Altura máxima aceita.</summary>
    public const uint MaxHeightLimit = 720;

    /// <summary>Sessão cujo jogo será gravado (nulo/vazio = sem sessão).</summary>
    public string? Session { get; init; }

    /// <summary>Processo alvo (0 = nenhum).</summary>
    public uint ProcessId { get; init; }

    /// <summary>Parte do título da janela alvo (nulo/vazio = nenhum).</summary>
    public string? WindowTitle { get; init; }

    /// <summary>Monitor alvo, quando não há sessão, processo nem janela.</summary>
    public uint MonitorIndex { get; init; }

    /// <summary>Largura máxima, mantendo a proporção (padrão e máximo 1280; 0 = 1280).</summary>
    public uint MaxWidth { get; init; } = MaxWidthLimit;

    /// <summary>Altura máxima, mantendo a proporção (padrão e máximo 720; 0 = 720).</summary>
    public uint MaxHeight { get; init; } = MaxHeightLimit;

    /// <summary>Quadros por segundo (padrão e máximo 15; 0 = 15).</summary>
    public uint Fps { get; init; } = MaxFpsLimit;

    /// <summary>Duração dos clipes contínuos, em segundos (cada um gera <c>media.video_clip</c>). 0 = sem clipes.</summary>
    public uint ClipSeconds { get; init; } = 10;

    /// <summary>Segundos guardados no replay buffer para <see cref="MediaApi.SaveReplayAsync"/>. 0 = sem replay.</summary>
    public uint ReplaySeconds { get; init; } = 30;

    /// <summary>Inclui o áudio do jogo (AAC) no vídeo (padrão: sim).</summary>
    public bool IncludeAudio { get; init; } = true;

    /// <summary>Taxa de bits do vídeo em kbit/s (0 = 4000).</summary>
    public uint BitrateKbps { get; init; }

    /// <summary>Só o replay buffer (sem clipes contínuos): guarda os últimos <paramref name="seconds"/> segundos.</summary>
    public static VideoClipOptions ReplayOnly(uint seconds = 30) => new() { ClipSeconds = 0, ReplaySeconds = seconds };

    /// <summary>Só clipes contínuos de <paramref name="seconds"/> segundos (sem replay buffer).</summary>
    public static VideoClipOptions ClipsOnly(uint seconds = 10) => new() { ClipSeconds = seconds, ReplaySeconds = 0 };

    /// <summary>Clipes e replay (padrões) do jogo de uma sessão.</summary>
    public static VideoClipOptions ForSession(GameSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new VideoClipOptions { Session = session.Id };
    }

    /// <summary>Clipes e replay (padrões) de uma janela pelo título.</summary>
    public static VideoClipOptions ForWindow(string windowTitle)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(windowTitle);
        return new VideoClipOptions { WindowTitle = windowTitle };
    }

    /// <summary>Converte para a requisição gRPC (valida os limites).</summary>
    /// <exception cref="ArgumentOutOfRangeException">Acima de 15 fps ou de 1280x720.</exception>
    /// <exception cref="ArgumentException">Sem clipes e sem replay.</exception>
    public StartVideoClipsRequest ToRequest()
    {
        if (Fps > MaxFpsLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(Fps), Fps, $"O vídeo vai até {MaxFpsLimit} fps.");
        }

        if (MaxWidth > MaxWidthLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxWidth), MaxWidth, $"O vídeo vai até {MaxWidthLimit}x{MaxHeightLimit} (HD).");
        }

        if (MaxHeight > MaxHeightLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxHeight), MaxHeight, $"O vídeo vai até {MaxWidthLimit}x{MaxHeightLimit} (HD).");
        }

        if (ClipSeconds == 0 && ReplaySeconds == 0)
        {
            throw new ArgumentException(
                "Nada a gravar: peça clipes contínuos (ClipSeconds > 0), replay buffer (ReplaySeconds > 0) ou os dois.");
        }

        return new StartVideoClipsRequest
        {
            Session = Session ?? string.Empty,
            ProcessId = ProcessId,
            WindowTitle = WindowTitle ?? string.Empty,
            MonitorIndex = MonitorIndex,
            MaxWidth = MaxWidth,
            MaxHeight = MaxHeight,
            Fps = Fps,
            ClipSeconds = ClipSeconds,
            ReplaySeconds = ReplaySeconds,
            IncludeAudio = IncludeAudio,
            BitrateKbps = BitrateKbps,
        };
    }
}

/// <summary>Conversões comuns das opções de mídia.</summary>
internal static class MediaOptionMath
{
    /// <summary>Duração em milissegundos (arredondada) para os campos <c>uint32</c> do protocolo.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Negativa ou grande demais.</exception>
    public static uint ToMilliseconds(TimeSpan value, string name)
    {
        if (value < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(name, value, "A duração não pode ser negativa.");
        }

        var ms = Math.Round(value.TotalMilliseconds);
        if (ms > uint.MaxValue)
        {
            throw new ArgumentOutOfRangeException(name, value, "Duração grande demais.");
        }

        return (uint)ms;
    }
}
