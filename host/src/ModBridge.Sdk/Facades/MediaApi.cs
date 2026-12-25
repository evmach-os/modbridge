using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Captura de tela e de áudio do bridge (serviço <c>Media</c>). Os quadros e o áudio vão para memória
/// compartilhada; leia com <see cref="FrameReader"/> e <see cref="AudioReader"/>.
/// </summary>
public sealed partial class MediaApi
{
    private readonly ModBridgeClient _client;

    internal MediaApi(ModBridgeClient client)
    {
        _client = client;
    }

    /// <summary>
    /// Inicia a captura de tela (<c>media.screen</c>). Alvo, em ordem: janela do processo da sessão,
    /// process_id, título de janela, monitor.
    /// </summary>
    public Task<MediaStatus> StartScreenCaptureAsync(StartScreenCaptureRequest? request = null, CancellationToken ct = default)
    {
        var r = request ?? new StartScreenCaptureRequest();
        return _client.InvokeAsync(o => _client.Raw.Media.StartScreenCaptureAsync(r, o), CapabilityNames.MediaScreen, ct);
    }

    /// <summary>Inicia a captura da janela do jogo de uma sessão (<c>media.screen</c>).</summary>
    public Task<MediaStatus> StartScreenCaptureAsync(
        GameSession session,
        uint maxWidth = 0,
        uint maxHeight = 0,
        uint fps = 0,
        bool onDemand = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        return StartScreenCaptureAsync(
            new StartScreenCaptureRequest
            {
                Session = session.Id,
                MaxWidth = maxWidth,
                MaxHeight = maxHeight,
                Fps = fps,
                OnDemand = onDemand,
            },
            ct);
    }

    /// <summary>Para a captura de tela.</summary>
    public Task<MediaStatus> StopScreenCaptureAsync(CancellationToken ct = default) =>
        _client.InvokeAsync(
            o => _client.Raw.Media.StopScreenCaptureAsync(new StopScreenCaptureRequest(), o),
            CapabilityNames.MediaScreen,
            ct);

    /// <summary>Pede um quadro (modo sob demanda) e espera ele ser escrito na memória compartilhada.</summary>
    public Task<CaptureFrameResponse> CaptureFrameAsync(TimeSpan timeout = default, CancellationToken ct = default)
    {
        var request = new CaptureFrameRequest
        {
            TimeoutMs = timeout <= TimeSpan.Zero ? 0 : (long)timeout.TotalMilliseconds,
        };
        return _client.InvokeAsync(o => _client.Raw.Media.CaptureFrameAsync(request, o), CapabilityNames.MediaScreen, ct);
    }

    /// <summary>Inicia a captura de áudio (WASAPI loopback) (<c>media.audio</c>).</summary>
    public Task<MediaStatus> StartAudioCaptureAsync(StartAudioCaptureRequest? request = null, CancellationToken ct = default)
    {
        var r = request ?? new StartAudioCaptureRequest();
        return _client.InvokeAsync(o => _client.Raw.Media.StartAudioCaptureAsync(r, o), CapabilityNames.MediaAudio, ct);
    }

    /// <summary>Para a captura de áudio.</summary>
    public Task<MediaStatus> StopAudioCaptureAsync(CancellationToken ct = default) =>
        _client.InvokeAsync(
            o => _client.Raw.Media.StopAudioCaptureAsync(new StopAudioCaptureRequest(), o),
            CapabilityNames.MediaAudio,
            ct);

    /// <summary>Estado da captura.</summary>
    public Task<MediaStatus> GetStatusAsync(CancellationToken ct = default) =>
        _client.InvokeAsync(o => _client.Raw.Media.GetMediaStatusAsync(new GetMediaStatusRequest(), o), null, ct);

    /// <summary>
    /// Abre o leitor de quadros (nome do mapeamento de <paramref name="status"/> ou o padrão
    /// <c>Local\ModBridge.Frames</c>). Só Windows.
    /// </summary>
    public FrameReader OpenFrameReader(MediaStatus? status = null)
    {
        var name = string.IsNullOrEmpty(status?.FramesMapping) ? FrameReader.DefaultMappingName : status!.FramesMapping;
        return new FrameReader(name);
    }

    /// <summary>
    /// Abre o leitor de áudio (nome do mapeamento de <paramref name="status"/> ou o padrão
    /// <c>Local\ModBridge.Audio</c>). Só Windows.
    /// </summary>
    public AudioReader OpenAudioReader(MediaStatus? status = null, bool startAtOldest = false)
    {
        var name = string.IsNullOrEmpty(status?.AudioMapping) ? AudioReader.DefaultMappingName : status!.AudioMapping;
        return new AudioReader(name, startAtOldest);
    }
}
