using System.Diagnostics;
using Google.Protobuf;
using ModBridge.Protocol.V1;
using ModBridge.Runtime.Listening;
using ModBridge.Scripting;

namespace ModBridge.Runtime.Speaking;

/// <summary>
/// Uma fala tocada pelo jogo, na posição da companheira (CONTRACTS §25). Manda pedaços de 200 ms um pouco adiantados. Se o
/// dono não vai ouvir por lá (longe demais, jogo sem som, erro), a fala sai neste computador, do ponto em que o jogo parou.
/// </summary>
internal sealed class GamePlayback : IVoicePlayback
{
    private const double PieceSeconds = 0.2;

    /// <summary>Quanto o som vai adiantado: cobre uma travada do jogo sem picotar.</summary>
    private const double LeadSeconds = 1.5;

    /// <summary>O jogo guarda um pouco antes de começar a tocar.</summary>
    private const double GameDelaySeconds = 0.3;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan CutPatience = TimeSpan.FromSeconds(2);

    private readonly IVoiceSource _source;
    private readonly Func<CompanionVoiceSettings> _settings;
    private readonly Func<IVoicePlayback> _openHere;
    private readonly Func<float> _duck;
    private readonly string _emotion;
    private readonly VoiceMouth _mouth;
    private readonly VoiceEncoder _encoder;
    private readonly int _rate;
    private ulong _utterance = (ulong)Random.Shared.NextInt64(1, long.MaxValue);
    private readonly object _lock = new();
    private readonly SemaphoreSlim _more = new(0);
    private readonly CancellationTokenSource _cut = new();
    private readonly MemoryStream _pcm = new();
    private readonly Task _worker;
    private IVoicePlayback? _here;
    private int _encoded;  // bytes de _pcm que já foram ao codificador
    private int _written;  // bytes de _pcm que já foram à saída daqui
    private bool _finished;

    /// <param name="source">Quem fala.</param>
    /// <param name="settings">Os ajustes da tela Áudio.</param>
    /// <param name="sampleRate">Amostras por segundo do PCM (16 bits, mono).</param>
    /// <param name="openHere">Abre a saída deste computador.</param>
    /// <param name="duck">Parte do volume (0 a 1): menos que 1 enquanto o dono fala por cima.</param>
    /// <param name="emotion">A emoção, para o rosto.</param>
    public GamePlayback(
        IVoiceSource source, Func<CompanionVoiceSettings> settings, int sampleRate, Func<IVoicePlayback> openHere, Func<float>? duck = null, string emotion = "")
    {
        (_source, _settings, _rate, _openHere, _duck, _emotion) = (source, settings, sampleRate, openHere, duck ?? (() => 1), emotion);
        _mouth = new VoiceMouth(sampleRate);
        _encoder = new VoiceEncoder(sampleRate);
        var s = settings();
        var forOwner = s.Directional;
        if (!forOwner)
        {
            _here = openHere(); // o dono prefere a voz no centro: aqui; pelo jogo, só para os outros
        }

        _worker = Task.Run(() => SendAsync(!forOwner, !s.OthersHear));
    }

    public void Write(ReadOnlySpan<byte> pcm)
    {
        lock (_lock)
        {
            _pcm.Position = _pcm.Length;
            _pcm.Write(pcm);
            Feed();
        }

        _more.Release();
    }

    public async Task FinishAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            _finished = true;
        }

        _more.Release();
        await _worker.WaitAsync(ct).ConfigureAwait(false);
        if (_here is { } here)
        {
            await here.FinishAsync(ct).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _cut.Cancel();
        lock (_lock)
        {
            _here?.Dispose();
        }
    }

    private async Task SendAsync(bool skipOwner, bool skipOthers)
    {
        var clock = new Stopwatch();
        var (sent, seq, done) = (0.0, 0u, false);
        (byte[] Data, bool End)? again = null;
        var restarts = 0;
        try
        {
            while (!done)
            {
                var (data, end) = again ?? await NextAsync().ConfigureAwait(false);
                again = null;
                if (sent - clock.Elapsed.TotalSeconds > LeadSeconds)
                {
                    await Task.Delay(TimeSpan.FromSeconds(sent - clock.Elapsed.TotalSeconds - LeadSeconds), _cut.Token).ConfigureAwait(false);
                }

                bool owner;
                int listeners;
                try
                {
                    using var late = CancellationTokenSource.CreateLinkedTokenSource(_cut.Token);
                    late.CancelAfter(Patience);
                    (owner, listeners) = await _source.SendAsync(
                        new CompanionVoiceChunk
                        {
                            Utterance = _utterance,
                            Seq = seq,
                            Data = ByteString.CopyFrom(data),
                            SampleRate = (uint)_encoder.Rate,
                            End = end,
                            Volume = Volume,
                            Mouth = ByteString.CopyFrom(MouthOf(sent, data.Length)),
                            Emotion = seq == 0 ? _emotion : "",
                            SkipOwner = skipOwner,
                            SkipOthers = skipOthers,
                        },
                        late.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (!_cut.IsCancellationRequested && (e is OperationCanceledException || e.InnerException is OperationCanceledException) && !skipOthers && restarts < 3)
                {
                    // O jogo demorou (travou um instante): o dono passa a ouvir daqui na hora, e os outros continuam pelo jogo,
                    // numa fala nova a partir deste pedaço (que substitui a anterior no servidor).
                    restarts++;
                    PlayHere(Math.Min(sent, clock.Elapsed.TotalSeconds), clock);
                    _utterance = NewUtterance();
                    (skipOwner, seq, again) = (true, 0, (data, end));
                    continue;
                }
                catch (Exception) when (!_cut.IsCancellationRequested)
                {
                    // Sem permissão, jogo pausado, conexão caiu...: o resto sai aqui, depois do que o jogo já tem.
                    Cancel(when: sent - clock.Elapsed.TotalSeconds);
                    PlayHere(sent, clock);
                    return;
                }

                if (seq == 0)
                {
                    clock.Start();
                    if (!owner && restarts == 0)
                    {
                        PlayHere(0, clock);
                    }

                    if (listeners == 0)
                    {
                        return;
                    }
                }

                seq++;
                sent += Math.Max(0, data.Length - 4) * 2.0 / _encoder.Rate;
                done = end;
            }

            var left = sent + GameDelaySeconds - clock.Elapsed.TotalSeconds;
            if (left > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(left), _cut.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_cut.IsCancellationRequested)
        {
            Cancel(when: 0);
        }
    }

    private static ulong NewUtterance() => (ulong)Random.Shared.NextInt64(1, long.MaxValue);

    private float Volume => Math.Clamp(_settings().Volume / 100f * _duck(), 0, 1);

    /// <summary>O volume mudou: o que já está no jogo muda também. Nunca espera nem falha (um mod antigo só ignora).</summary>
    public void VolumeChanged() => _ = Task.Run(async () =>
    {
        try
        {
            using var late = CancellationTokenSource.CreateLinkedTokenSource(_cut.Token);
            late.CancelAfter(Patience);
            await _source.SendAsync(new CompanionVoiceChunk { Utterance = _utterance, SetVolume = true, Volume = Volume }, late.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // o próximo pedaço leva o volume novo
        }
    });

    // A boca do pedaço que começa em `from` segundos.
    private byte[] MouthOf(double from, int bytes)
    {
        var samples = Math.Max(0, bytes - 4) * 2.0 / _encoder.Rate * _rate;
        lock (_lock)
        {
            var start = Math.Min((int)(from * _rate) * 2, (int)_pcm.Length & ~1);
            var end = Math.Min(start + ((int)Math.Round(samples) * 2), (int)_pcm.Length & ~1);
            return _mouth.Track(_pcm.GetBuffer().AsSpan(start, end - start));
        }
    }

    /// <summary>Espera um pedaço completo (ou o fim da fala).</summary>
    private async Task<(byte[] Data, bool End)> NextAsync()
    {
        var size = (int)(_encoder.Rate * PieceSeconds);
        while (true)
        {
            lock (_lock)
            {
                if (_finished && _encoded >= 0)
                {
                    _encoder.Add([], last: true);
                    _encoded = -1;
                }

                if (_encoder.Ready >= size || _finished)
                {
                    var data = _encoder.Take(size);
                    return (data, _finished && _encoder.Ready == 0);
                }
            }

            await _more.WaitAsync(_cut.Token).ConfigureAwait(false);
        }
    }

    // Com _lock: o áudio novo vai ao codificador e, se já aberta, à saída daqui.
    private void Feed()
    {
        var all = _pcm.GetBuffer().AsSpan(0, (int)_pcm.Length & ~1);
        if (_encoded >= 0)
        {
            _encoder.Add(all[_encoded..]);
            _encoded = all.Length;
        }

        if (_here is not null && _written < all.Length)
        {
            _here.Write(all[_written..]);
            _written = all.Length;
        }
    }

    /// <summary>Passa a tocar neste computador a partir de <paramref name="from"/> segundos da fala.</summary>
    private void PlayHere(double from, Stopwatch clock)
    {
        lock (_lock)
        {
            if (_here is not null || _cut.IsCancellationRequested)
            {
                return;
            }

            _here = _openHere();
            var wait = Math.Clamp(from - clock.Elapsed.TotalSeconds, 0, LeadSeconds + 1);
            if (wait > 0)
            {
                _here.Write(new byte[(int)(wait * _rate) * 2]); // o que o jogo ainda está tocando
            }

            _written = (int)Math.Min((long)(from * _rate) * 2, _pcm.Length & ~1L);
            Feed();
        }
    }

    /// <summary>Avisa o jogo para calar. Nunca espera nem falha.</summary>
    private void Cancel(double when) => _ = Task.Run(async () =>
    {
        try
        {
            if (when > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(when), _cut.Token).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
            }

            using var late = new CancellationTokenSource(CutPatience);
            await _source.SendAsync(new CompanionVoiceChunk { Utterance = _utterance, Cancel = true }, late.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // o jogo esquece a fala sozinho em poucos segundos
        }
    });
}
