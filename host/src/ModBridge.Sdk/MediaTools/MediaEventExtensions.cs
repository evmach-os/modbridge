using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Ajudantes para ler os eventos das ferramentas de mídia (<c>media.*</c>, docs/CONTRACTS.md seção 15):
/// <code>
/// if (e.ToAudioClip() is { } clip) Console.WriteLine($"{clip.Path}: {clip.Duration.TotalSeconds:0.0} s, {clip.RmsDb:0} dB");
/// </code>
/// </summary>
public static class MediaEventExtensions
{
    /// <summary>É um evento das ferramentas de mídia (<c>media.*</c>)?</summary>
    public static bool IsMediaEvent(this GameEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.Is(MediaEventTypes.Wildcard);
    }

    /// <summary>Bytes de <c>data</c> (valor <c>bytes</c>), ou nulo se ausente ou de outro tipo.</summary>
    public static byte[]? GetBytes(this GameEvent e, string key)
    {
        ArgumentNullException.ThrowIfNull(e);
        var value = e.Get(key);
        return value is { KindCase: Value.KindOneofCase.BytesValue } ? value.BytesValue.ToByteArray() : null;
    }

    /// <summary>Para <c>media.audio_clip</c>: o clipe (com os bytes do WAV, se vieram). Nulo para outros eventos.</summary>
    public static AudioClipInfo? ToAudioClip(this GameEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!e.Is(MediaEventTypes.AudioClip))
        {
            return null;
        }

        return new AudioClipInfo
        {
            Path = e.GetString("path") ?? string.Empty,
            Session = e.Session,
            Timestamp = e.Timestamp,
            Duration = Milliseconds(e.GetLong("duration_ms")),
            Reason = e.GetString("reason") ?? string.Empty,
            RmsDb = e.GetDouble("rms_db") ?? double.NegativeInfinity,
            PeakDb = e.GetDouble("peak_db") ?? double.NegativeInfinity,
            SampleRate = ToInt(e.GetLong("sample_rate")),
            Channels = ToInt(e.GetLong("channels")),
            SizeBytes = e.GetLong("size_bytes") ?? 0,
            Data = e.GetBytes("data"),
            Event = e,
        };
    }

    /// <summary>
    /// Para <c>media.screenshot</c>, <c>media.audio_clip</c>, <c>media.video_clip</c> e <c>media.replay_saved</c>: o
    /// arquivo gerado. Nulo para outros eventos.
    /// </summary>
    public static MediaFileInfo? ToMediaFile(this GameEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        string kind;
        if (e.Is(MediaEventTypes.Screenshot))
        {
            kind = MediaFileKinds.Screenshot;
        }
        else if (e.Is(MediaEventTypes.AudioClip))
        {
            kind = MediaFileKinds.AudioClip;
        }
        else if (e.Is(MediaEventTypes.VideoClip))
        {
            kind = MediaFileKinds.VideoClip;
        }
        else if (e.Is(MediaEventTypes.ReplaySaved))
        {
            kind = MediaFileKinds.Replay;
        }
        else
        {
            return null;
        }

        var label = e.GetString("label");
        return new MediaFileInfo
        {
            Path = e.GetString("path") ?? string.Empty,
            Kind = kind,
            Session = e.Session,
            Timestamp = e.Timestamp,
            Duration = Milliseconds(e.GetLong("duration_ms")),
            Width = ToInt(e.GetLong("width")),
            Height = ToInt(e.GetLong("height")),
            Fps = e.GetDouble("fps") ?? 0,
            HasAudio = e.GetBool("has_audio") ?? false,
            SizeBytes = e.GetLong("size_bytes") ?? 0,
            Label = string.IsNullOrEmpty(label) ? null : label,
            Format = e.GetString("format"),
            Event = e,
        };
    }

    /// <summary>Para <c>media.video_clip</c> e <c>media.replay_saved</c>: o vídeo. Nulo para outros eventos.</summary>
    public static MediaFileInfo? ToVideoFile(this GameEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.Is(MediaEventTypes.VideoClip) || e.Is(MediaEventTypes.ReplaySaved) ? e.ToMediaFile() : null;
    }

    /// <summary>Para <c>media.error</c>: a falha. Nulo para outros eventos.</summary>
    public static MediaErrorInfo? ToMediaError(this GameEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!e.Is(MediaEventTypes.Error))
        {
            return null;
        }

        return new MediaErrorInfo(
            e.GetString("tool") ?? string.Empty,
            e.GetString("message") ?? string.Empty,
            e.Session,
            e.Timestamp);
    }

    private static TimeSpan Milliseconds(long? value) =>
        value is > 0 ? TimeSpan.FromMilliseconds(value.Value) : TimeSpan.Zero;

    private static int ToInt(long? value) =>
        value is null ? 0 : (int)Math.Clamp(value.Value, int.MinValue, int.MaxValue);
}
