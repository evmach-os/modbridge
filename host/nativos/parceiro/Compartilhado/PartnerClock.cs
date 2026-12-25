// PartnerClock — o prazo de uma ordem conta o tempo do JOGO, não o do relógio: com o jogo pausado num menu, ela não anda, e o
// prazo (45 s de um "abre o baú") não pode correr.
//
// O contrato não tem um "pausado", mas o relógio do mundo diz (world.query, WorldState.game_time_ms): pausado, ele para. A
// cada segundo o host confere; o segundo em que o relógio não andou — ou em que o jogo nem respondeu — não conta. Teto:
// MaxPause de pausa no total, para um jogo cujo relógio não anda (ou que travou) não prender a ordem para sempre.
// Sem world.query, vale o relógio comum, como antes.

/// <summary>A conta do prazo, sem o jogo (testável): o tempo só passa quando o relógio do mundo anda.</summary>
public sealed class GameDeadline(TimeSpan timeout)
{
    /// <summary>Quanto de pausa ela aguenta, no total.</summary>
    public static readonly TimeSpan MaxPause = TimeSpan.FromMinutes(10);

    private TimeSpan _played;
    private TimeSpan _paused;
    private long? _last;

    /// <summary>
    /// Passou <paramref name="elapsed"/> de tempo real e o relógio do mundo está em <paramref name="gameTimeMs"/> (nulo = o
    /// jogo não respondeu). Verdadeiro = o prazo acabou.
    /// </summary>
    public bool Advance(long? gameTimeMs, TimeSpan elapsed)
    {
        var running = gameTimeMs is { } now && now != _last;
        _last = gameTimeMs ?? _last;
        if (running)
        {
            _played += elapsed;
        }
        else
        {
            _paused += elapsed;
        }

        return _played >= timeout || _paused >= MaxPause;
    }
}

public static class PartnerClock
{
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(1);

    /// <summary>Espera a ação terminar por até <paramref name="timeout"/> de jogo ANDANDO. Verdadeiro se deu certo.</summary>
    public static async Task<bool> WaitAsync(ScriptContext ctx, PendingAction action, TimeSpan timeout, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.WorldQuery))
        {
            return await action.WaitAsync(timeout, ct);
        }

        var deadline = new GameDeadline(timeout);
        while (true)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            await action.WaitAsync(Step, ct);
            if (action.IsDone)
            {
                return action.Succeeded;
            }

            long? clock = null;
            try
            {
                clock = (await ctx.Session.World.GetAsync(ct: ct)).GameTimeMs;
            }
            catch (ModBridgeTimeoutException)
            {
                // Pausado (ou carregando), alguns jogos nem respondem.
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
            }

            if (deadline.Advance(clock, System.Diagnostics.Stopwatch.GetElapsedTime(started)))
            {
                return action.IsDone && action.Succeeded;
            }
        }
    }
}
