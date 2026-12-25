// OnAudioClip — ação de evento "media.audio_clip": um clipe de áudio ficou pronto.
//
// e.ToAudioClip() lê o evento: caminho do WAV, duração, motivo do fechamento (fixed | silence | max | stop), nível
// RMS e pico em dBFS (0 = máximo; −60 = quase silêncio), taxa de amostragem e canais.
//
// include_data: com AudioClipOptions.IncludeData = true (ver Conexoes/AudioClipsSetup.cs), clip.Data traz o WAV
// inteiro dentro do evento — dá para processar sem tocar no disco (ex.: mandar a um reconhecedor de fala). Aqui o
// Compartilhado/Wav.cs lê o cabeçalho e recalcula o nível a partir das amostras, só para mostrar que os bytes são
// o próprio arquivo.
//
// Estado: quantos clipes, quantos segundos gravados e o clipe mais alto.

[OnEvent("media.audio_clip")]
public sealed class OnAudioClip : IEventHandler
{
    private const double Floor = -120;

    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var clip = e.ToAudioClip();
        if (clip is null)
        {
            return Task.CompletedTask;
        }

        var rms = double.IsFinite(clip.RmsDb) ? clip.RmsDb : Floor;
        var peak = double.IsFinite(clip.PeakDb) ? clip.PeakDb : Floor;
        var count = ctx.State.Increment("clipes");
        var totalMs = ctx.State.Increment("msGravados", (long)clip.Duration.TotalMilliseconds);
        if (rms > ctx.State.Get("maisAltoDb", Floor))
        {
            ctx.State.Set("maisAltoDb", rms);
        }

        ctx.Log.Info(
            $"clipe {count}: {clip.Duration.TotalSeconds:0.0} s [{Meter(rms)}] {rms:0} dB (pico {peak:0} dB), "
            + $"fechou por {Reason(clip.Reason)} → {clip.Path}");

        if (clip.HasData)
        {
            var wav = Wav.Analyze(clip.Data!);
            ctx.Log.Info(wav is null
                ? $"  {clip.Data!.Length / 1024.0:0} KB no evento, mas não é um WAV PCM 16 bits."
                : $"  {clip.Data!.Length / 1024.0:0} KB de WAV no evento ({wav.SampleRate} Hz, {wav.Channels} canal(is), "
                  + $"{wav.Duration.TotalSeconds:0.0} s); nível recalculado aqui: {(double.IsFinite(wav.RmsDb) ? wav.RmsDb : Floor):0} dB.");
        }
        else
        {
            ctx.Log.Debug("  sem bytes no evento (include_data desligado): o WAV está em clip.Path.");
        }

        if (count % 10 == 0)
        {
            ctx.Log.Info(
                $"resumo: {count} clipe(s), {totalMs / 1000.0:0} s de áudio; o mais alto chegou a "
                + $"{ctx.State.Get("maisAltoDb", Floor):0} dB.");
        }

        return Task.CompletedTask;
    }

    /// <summary>Barra de nível de −60 dB (vazia) a 0 dB (cheia).</summary>
    private static string Meter(double db)
    {
        var filled = (int)Math.Round(Math.Clamp((db + 60) / 6, 0, 10));
        return new string('#', filled) + new string('.', 10 - filled);
    }

    private static string Reason(string reason) => reason switch
    {
        AudioClipReasons.Silence => "silêncio",
        AudioClipReasons.Max => "tamanho máximo",
        AudioClipReasons.Fixed => "duração fixa",
        AudioClipReasons.Stop => "parada",
        _ => reason,
    };
}
