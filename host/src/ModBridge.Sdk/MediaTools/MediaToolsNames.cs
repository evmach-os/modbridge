namespace ModBridge.Sdk;

/// <summary>
/// Tipos de evento das ferramentas de mídia (docs/CONTRACTS.md, seção 15). Eventos do próprio bridge: vêm sem
/// <c>session</c> quando a fonte é o sistema (alvo por título de janela, monitor ou <c>system_audio</c>).
/// </summary>
public static class MediaEventTypes
{
    /// <summary>Print salvo. data: <c>path</c>, <c>width</c>, <c>height</c>, <c>format</c>, <c>size_bytes</c>.</summary>
    public const string Screenshot = "media.screenshot";

    /// <summary>
    /// Clipe de áudio fechado. data: <c>path</c>, <c>duration_ms</c>, <c>reason</c> (<see cref="AudioClipReasons"/>),
    /// <c>rms_db</c>, <c>peak_db</c>, <c>sample_rate</c>, <c>channels</c>, <c>size_bytes</c> e <c>data</c> (bytes do
    /// WAV, só com <see cref="AudioClipOptions.IncludeData"/>).
    /// </summary>
    public const string AudioClip = "media.audio_clip";

    /// <summary>
    /// Clipe de vídeo contínuo fechado. data: <c>path</c>, <c>duration_ms</c>, <c>width</c>, <c>height</c>,
    /// <c>fps</c>, <c>has_audio</c>, <c>size_bytes</c>.
    /// </summary>
    public const string VideoClip = "media.video_clip";

    /// <summary>Replay salvo (<c>SaveReplay</c>). data: as de <see cref="VideoClip"/> + <c>label</c>.</summary>
    public const string ReplaySaved = "media.replay_saved";

    /// <summary>
    /// Falha numa ferramenta. data: <c>tool</c> (<see cref="MediaToolNames"/>) e <c>message</c>.
    /// </summary>
    public const string Error = "media.error";

    /// <summary>Curinga que casa com todos os eventos de mídia (<c>media.*</c>).</summary>
    public const string Wildcard = "media.*";

    /// <summary>Todos os tipos de evento de mídia, na ordem do CONTRACTS §15.</summary>
    public static IReadOnlyList<string> All { get; } = [Screenshot, AudioClip, VideoClip, ReplaySaved, Error];
}

/// <summary>Capacidades de mídia do bridge (independem do jogo). Ver docs/CONTRACTS.md, seções 4 e 15.</summary>
public static class MediaCapabilities
{
    /// <summary>Captura de tela (memória compartilhada) e prints (<c>CaptureScreenshot</c>).</summary>
    public const string Screen = CapabilityNames.MediaScreen;

    /// <summary>Captura de áudio para a memória compartilhada.</summary>
    public const string Audio = CapabilityNames.MediaAudio;

    /// <summary>
    /// Clipes de áudio, clipes de vídeo e replay buffer. Só existe quando o Windows tem Media Foundation com
    /// encoder H.264 (sem ele, os RPCs de clipes respondem <c>UNIMPLEMENTED</c>).
    /// </summary>
    public const string Clips = CapabilityNames.MediaClips;

    /// <summary>Todas as capacidades de mídia.</summary>
    public static IReadOnlyList<string> All { get; } = [Screen, Audio, Clips];
}

/// <summary>Valores de <see cref="MediaFileInfo.Kind"/> (<c>MediaFile.kind</c>).</summary>
public static class MediaFileKinds
{
    /// <summary>Print (PNG ou JPEG).</summary>
    public const string Screenshot = "screenshot";

    /// <summary>Clipe de áudio (WAV PCM 16 bits).</summary>
    public const string AudioClip = "audio_clip";

    /// <summary>Clipe de vídeo contínuo (MP4: H.264 + AAC opcional).</summary>
    public const string VideoClip = "video_clip";

    /// <summary>Replay salvo do buffer (MP4).</summary>
    public const string Replay = "replay";
}

/// <summary>Por que um clipe de áudio fechou (<c>reason</c> de <c>media.audio_clip</c>).</summary>
public static class AudioClipReasons
{
    /// <summary>Modo fixo: o clipe atingiu <see cref="AudioClipOptions.ClipLength"/>.</summary>
    public const string Fixed = "fixed";

    /// <summary>Modo por silêncio: o som parou por <see cref="AudioClipOptions.SilenceDuration"/>.</summary>
    public const string Silence = "silence";

    /// <summary>Modo por silêncio: o trecho com som atingiu o tamanho máximo (<see cref="AudioClipOptions.ClipLength"/>).</summary>
    public const string Max = "max";

    /// <summary>O clipe em andamento foi fechado por <c>StopAudioClips</c>.</summary>
    public const string Stop = "stop";
}

/// <summary>Valores de <c>tool</c> em <c>media.error</c>.</summary>
public static class MediaToolNames
{
    /// <summary>Prints.</summary>
    public const string Screenshot = "screenshot";

    /// <summary>Clipes de áudio.</summary>
    public const string AudioClips = "audio_clips";

    /// <summary>Clipes de vídeo e replay buffer.</summary>
    public const string Video = "video";
}
