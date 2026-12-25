using System.Runtime.CompilerServices;
using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Ferramentas de mídia do bridge (docs/CONTRACTS.md, seção 15): prints, clipes de áudio do jogo, clipes de vídeo
/// e replay buffer. Tudo fica <b>desligado até ser pedido</b>; os arquivos ficam na pasta local de mídia
/// (<c>%LOCALAPPDATA%\ModBridge\media</c> ou <c>MODBRIDGE_MEDIA_DIR</c>), com retenção, e cada arquivo novo gera um
/// evento <c>media.*</c> (<see cref="MediaEventTypes"/>).
/// </summary>
/// <remarks>
/// Há um único trabalho de clipes de áudio e um de vídeo por bridge: <see cref="StopAudioClipsAsync"/> e
/// <see cref="StopVideoClipsAsync"/> param o que estiver rodando, seja de quem for. Capacidades: prints exigem
/// <c>media.screen</c>; clipes e replay, <c>media.clips</c> (<see cref="MediaCapabilities"/>).
/// </remarks>
public sealed partial class MediaApi
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(3);

    // ------------------------------------------------------------------ prints

    /// <summary>
    /// Tira um print (<c>media.screen</c>). Padrão: PNG da janela do jogo da única sessão (ou da captura de tela
    /// ativa), no tamanho nativo, com arquivo salvo (evento <c>media.screenshot</c>) e bytes devolvidos.
    /// </summary>
    /// <exception cref="CapabilityMissingException">O bridge não tem <c>media.screen</c>.</exception>
    /// <exception cref="ModBridgeException">Sem janela para capturar ou falha na captura.</exception>
    public async Task<ScreenshotResult> CaptureScreenshotAsync(ScreenshotOptions? options = null, CancellationToken ct = default)
    {
        var request = (options ?? new ScreenshotOptions()).ToRequest();
        var reply = await _client.InvokeAsync(
            o => _client.Raw.Media.CaptureScreenshotAsync(request, o),
            MediaCapabilities.Screen,
            ct).ConfigureAwait(false);
        return ScreenshotResult.FromProto(reply);
    }

    /// <summary>Print PNG da janela do jogo de <paramref name="session"/> (nulo = alvo padrão).</summary>
    public Task<ScreenshotResult> CaptureScreenshotPngAsync(
        GameSession? session = null,
        bool includeData = true,
        bool saveFile = true,
        CancellationToken ct = default) =>
        CaptureScreenshotAsync(
            new ScreenshotOptions
            {
                Session = session?.Id,
                Format = ImageFormat.Png,
                IncludeData = includeData,
                SaveFile = saveFile,
            },
            ct);

    /// <summary>
    /// Print JPEG da janela do jogo de <paramref name="session"/> (nulo = alvo padrão), opcionalmente reduzido
    /// (<paramref name="maxWidth"/>/<paramref name="maxHeight"/>, 0 = nativo). Menor que o PNG: bom para IA.
    /// </summary>
    public Task<ScreenshotResult> CaptureScreenshotJpegAsync(
        GameSession? session = null,
        uint quality = ScreenshotOptions.DefaultJpegQuality,
        uint maxWidth = 0,
        uint maxHeight = 0,
        bool includeData = true,
        bool saveFile = true,
        CancellationToken ct = default) =>
        CaptureScreenshotAsync(
            new ScreenshotOptions
            {
                Session = session?.Id,
                Format = ImageFormat.Jpeg,
                JpegQuality = quality,
                MaxWidth = maxWidth,
                MaxHeight = maxHeight,
                IncludeData = includeData,
                SaveFile = saveFile,
            },
            ct);

    // ------------------------------------------------------------------ clipes de áudio

    /// <summary>
    /// Começa os clipes de áudio (<c>media.clips</c>). Padrão: só o áudio do jogo, clipes fixos de 3 s. Cada clipe
    /// vira um WAV na pasta de mídia e um evento <c>media.audio_clip</c> (leia com <see cref="AudioClipsAsync"/>).
    /// </summary>
    /// <exception cref="CapabilityMissingException">O bridge não tem <c>media.clips</c>.</exception>
    /// <exception cref="ModBridgeException">Sem processo/dispositivo de áudio, ou falha ao começar.</exception>
    public Task<MediaToolsStatus> StartAudioClipsAsync(AudioClipOptions? options = null, CancellationToken ct = default)
    {
        var request = (options ?? new AudioClipOptions()).ToRequest();
        return _client.InvokeAsync(o => _client.Raw.Media.StartAudioClipsAsync(request, o), MediaCapabilities.Clips, ct);
    }

    /// <summary>Para os clipes de áudio (o clipe em andamento fecha com <c>reason = "stop"</c>).</summary>
    public Task<MediaToolsStatus> StopAudioClipsAsync(CancellationToken ct = default) =>
        _client.InvokeAsync(
            o => _client.Raw.Media.StopAudioClipsAsync(new StopAudioClipsRequest(), o),
            MediaCapabilities.Clips,
            ct);

    /// <summary>
    /// Lê os clipes de áudio (eventos <c>media.audio_clip</c>) até <paramref name="ct"/> cancelar. Não liga nada: use
    /// com <see cref="StartAudioClipsAsync"/>, ou prefira <see cref="RecordAudioClipsAsync"/>, que assina antes de
    /// começar (não perde o primeiro clipe) e para no fim.
    /// </summary>
    /// <param name="session">Só clipes desta sessão (e os do sistema, que vêm sem sessão). Nulo = todos.</param>
    /// <param name="ct">Cancelamento.</param>
    public async IAsyncEnumerable<AudioClipInfo> AudioClipsAsync(
        string? session = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var e in _client.Events.SubscribeAsync(EventFilter.ForTypes(MediaEventTypes.AudioClip), ct)
                           .ConfigureAwait(false))
        {
            if (FromSession(e, session) && e.ToAudioClip() is { } clip)
            {
                yield return clip;
            }
        }
    }

    /// <summary>
    /// Assina <c>media.audio_clip</c>, começa os clipes com <paramref name="options"/> e entrega cada clipe; ao sair
    /// do <c>await foreach</c> (ou cancelar), para os clipes.
    /// <code>
    /// await foreach (var clip in client.Media.RecordAudioClipsAsync(AudioClipOptions.SilenceSplit(), ct))
    ///     Console.WriteLine(clip);
    /// </code>
    /// </summary>
    public async IAsyncEnumerable<AudioClipInfo> RecordAudioClipsAsync(
        AudioClipOptions? options = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var effective = options ?? new AudioClipOptions();
        var subscription = await _client.Events.OpenAsync(EventFilter.ForTypes(MediaEventTypes.AudioClip), ct)
            .ConfigureAwait(false);
        await using (subscription.ConfigureAwait(false))
        {
            await StartAudioClipsAsync(effective, ct).ConfigureAwait(false);
            try
            {
                await foreach (var e in subscription.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    if (FromSession(e, effective.Session) && e.ToAudioClip() is { } clip)
                    {
                        yield return clip;
                    }
                }
            }
            finally
            {
                await StopQuietlyAsync(t => StopAudioClipsAsync(t)).ConfigureAwait(false);
            }
        }
    }

    // ------------------------------------------------------------------ clipes de vídeo e replay

    /// <summary>
    /// Começa a gravação de vídeo (<c>media.clips</c>): clipes contínuos (evento <c>media.video_clip</c> a cada
    /// clipe) e/ou replay buffer (salve com <see cref="SaveReplayAsync"/>). Padrão: até 1280x720, 15 fps, com o
    /// áudio do jogo, clipes de 10 s e replay de 30 s.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Acima de 15 fps ou de 1280x720.</exception>
    /// <exception cref="CapabilityMissingException">O bridge não tem <c>media.clips</c> (ex.: sem encoder H.264).</exception>
    /// <exception cref="ModBridgeException">Sem janela para gravar, ou falha ao começar.</exception>
    public Task<MediaToolsStatus> StartVideoClipsAsync(VideoClipOptions? options = null, CancellationToken ct = default)
    {
        var request = (options ?? new VideoClipOptions()).ToRequest();
        return _client.InvokeAsync(o => _client.Raw.Media.StartVideoClipsAsync(request, o), MediaCapabilities.Clips, ct);
    }

    /// <summary>Para a gravação de vídeo (fecha o clipe em andamento e descarta o replay buffer).</summary>
    public Task<MediaToolsStatus> StopVideoClipsAsync(CancellationToken ct = default) =>
        _client.InvokeAsync(
            o => _client.Raw.Media.StopVideoClipsAsync(new StopVideoClipsRequest(), o),
            MediaCapabilities.Clips,
            ct);

    /// <summary>
    /// Salva os últimos <paramref name="seconds"/> segundos do replay buffer num MP4 (0 = tudo o que houver), sem
    /// recodificar. Também emite <c>media.replay_saved</c>.
    /// </summary>
    /// <param name="seconds">Segundos a salvar (0 = tudo).</param>
    /// <param name="label">Rótulo livre (vai no evento; ex.: "vitória").</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ModBridgeException">Replay buffer desligado ou vazio.</exception>
    public async Task<MediaFileInfo> SaveReplayAsync(int seconds = 0, string? label = null, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        var request = new SaveReplayRequest { Seconds = (uint)seconds, Label = label ?? string.Empty };
        var reply = await _client.InvokeAsync(
            o => _client.Raw.Media.SaveReplayAsync(request, o),
            MediaCapabilities.Clips,
            ct).ConfigureAwait(false);
        return MediaFileInfo.FromProto(reply, label);
    }

    /// <summary>
    /// Lê os clipes de vídeo (eventos <c>media.video_clip</c> e, com <paramref name="includeReplays"/>,
    /// <c>media.replay_saved</c>) até <paramref name="ct"/> cancelar. Não liga nada (ver
    /// <see cref="RecordVideoClipsAsync"/>).
    /// </summary>
    /// <param name="session">Só vídeos desta sessão (e os do sistema, que vêm sem sessão). Nulo = todos.</param>
    /// <param name="includeReplays">Inclui os replays salvos.</param>
    /// <param name="ct">Cancelamento.</param>
    public async IAsyncEnumerable<MediaFileInfo> VideoClipsAsync(
        string? session = null,
        bool includeReplays = false,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var filter = includeReplays
            ? EventFilter.ForTypes(MediaEventTypes.VideoClip, MediaEventTypes.ReplaySaved)
            : EventFilter.ForTypes(MediaEventTypes.VideoClip);
        await foreach (var e in _client.Events.SubscribeAsync(filter, ct).ConfigureAwait(false))
        {
            if (FromSession(e, session) && e.ToVideoFile() is { } file)
            {
                yield return file;
            }
        }
    }

    /// <summary>
    /// Assina <c>media.video_clip</c>, começa a gravação com <paramref name="options"/> (padrão: clipes de 10 s e
    /// replay de 30 s) e entrega cada clipe; ao sair do <c>await foreach</c> (ou cancelar), para a gravação.
    /// </summary>
    public async IAsyncEnumerable<MediaFileInfo> RecordVideoClipsAsync(
        VideoClipOptions? options = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var effective = options ?? new VideoClipOptions();
        var subscription = await _client.Events.OpenAsync(EventFilter.ForTypes(MediaEventTypes.VideoClip), ct)
            .ConfigureAwait(false);
        await using (subscription.ConfigureAwait(false))
        {
            await StartVideoClipsAsync(effective, ct).ConfigureAwait(false);
            try
            {
                await foreach (var e in subscription.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    if (FromSession(e, effective.Session) && e.ToVideoFile() is { } file)
                    {
                        yield return file;
                    }
                }
            }
            finally
            {
                await StopQuietlyAsync(t => StopVideoClipsAsync(t)).ConfigureAwait(false);
            }
        }
    }

    // ------------------------------------------------------------------ estado e eventos

    /// <summary>
    /// Estado das ferramentas: clipes de áudio e vídeo ativos, alvo, segundos no replay buffer, pasta de saída e
    /// uso de disco. Não exige capacidade.
    /// </summary>
    public Task<MediaToolsStatus> GetMediaToolsStatusAsync(CancellationToken ct = default) =>
        _client.InvokeAsync(
            o => _client.Raw.Media.GetMediaToolsStatusAsync(new GetMediaToolsStatusRequest(), o),
            null,
            ct);

    /// <summary>Assina todos os eventos de mídia (<c>media.*</c>), inclusive <c>media.error</c>.</summary>
    public IAsyncEnumerable<GameEvent> MediaEventsAsync(CancellationToken ct = default) =>
        _client.Events.SubscribeAsync(EventFilter.ForTypes(MediaEventTypes.Wildcard), ct);

    private static bool FromSession(GameEvent e, string? session) =>
        string.IsNullOrEmpty(session)
        || string.IsNullOrEmpty(e.Session)
        || string.Equals(e.Session, session, StringComparison.Ordinal);

    private static async Task StopQuietlyAsync(Func<CancellationToken, Task> stop)
    {
        try
        {
            using var cts = new CancellationTokenSource(StopTimeout);
            await stop(cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException or ObjectDisposedException)
        {
            // Melhor esforço: o bridge pode ter caído ou o cliente pode ter sido descartado.
        }
    }
}
