using ModBridge.Runtime.Listening;
using ModBridge.Scripting;

namespace ModBridge.Runtime.Speaking;

/// <summary>
/// De onde a voz vem, na saída deste computador: acompanha a posição durante a fala e a transforma no volume de cada ouvido.
/// Sem posição conhecida, sai do centro.
/// </summary>
internal sealed class VoiceDirection : IDisposable
{
    private static readonly TimeSpan Every = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    private readonly Func<CompanionVoiceSettings> _settings;
    private readonly CancellationTokenSource _stop = new();
    private volatile StrongBox? _place;

    public VoiceDirection(IVoiceSource? source, Func<CompanionVoiceSettings> settings)
    {
        _settings = settings;
        if (source is not null)
        {
            _ = Task.Run(() => FollowAsync(source, _stop.Token));
        }
    }

    /// <summary>O volume de cada ouvido agora.</summary>
    public VoiceGain Gain => Of(_place?.Value, _settings());

    /// <summary>
    /// À direita, o ouvido esquerdo abaixa (nunca some: é assim fora dos fones). Até 3 m o volume é cheio; depois cai com a
    /// distância até o mínimo escolhido.
    /// </summary>
    internal static VoiceGain Of(VoicePlace? place, CompanionVoiceSettings s)
    {
        var volume = s.Volume / 100f;
        if (!s.Directional || place is not { } p)
        {
            return new VoiceGain(volume, volume);
        }

        var side = Math.Clamp(p.Side, -1, 1) * Math.Min(1, p.DistanceM); // colada em quem ouve: quase no centro
        var floor = s.MinimumVolume / 100.0;
        var level = floor + ((1 - floor) * Math.Min(1, 3 / Math.Max(p.DistanceM, 0.01)));
        level *= 1 - (0.15 * Math.Clamp(-p.Front, 0, 1)); // atrás, um pouco abafada
        level = Math.Max(level, floor);
        return new VoiceGain(
            (float)(volume * level * (1 - (0.8 * Math.Max(0, side)))),
            (float)(volume * level * (1 - (0.8 * Math.Max(0, -side)))));
    }

    private async Task FollowAsync(IVoiceSource source, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_settings().Directional)
                {
                    try
                    {
                        using var late = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        late.CancelAfter(Patience);
                        _place = await source.LocateAsync(late.Token).ConfigureAwait(false) is { } place ? new StrongBox(place) : null;
                    }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    {
                        // O jogo não respondeu: fica na última posição conhecida.
                    }
                }

                await Task.Delay(Every, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // a fala acabou
        }
    }

    public void Dispose() => _stop.Cancel();

    private sealed record StrongBox(VoicePlace Value);
}
