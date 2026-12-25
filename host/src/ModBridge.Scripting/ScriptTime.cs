using System.Diagnostics;

namespace ModBridge.Scripting;

/// <summary>Relógio de uma versão de script: ticks, tempo decorrido e delta entre ticks.</summary>
public sealed class ScriptTime
{
    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly Dictionary<string, long> _every = new(StringComparer.Ordinal);
    private long _lastTick;

    /// <summary>Ticks já executados por esta versão do script.</summary>
    public long TickCount { get; private set; }

    /// <summary>Tempo desde que esta versão foi carregada.</summary>
    public TimeSpan Elapsed => Stopwatch.GetElapsedTime(_start);

    /// <summary>Tempo entre o tick atual e o anterior (zero no primeiro).</summary>
    public TimeSpan Delta { get; private set; }

    /// <summary>Momento em que esta versão foi carregada.</summary>
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;

    /// <summary>Agora (UTC).</summary>
    public DateTimeOffset Now => DateTimeOffset.UtcNow;

    /// <summary>
    /// Verdadeiro na primeira chamada e depois sempre que <paramref name="interval"/> passou desde a última
    /// vez que devolveu verdadeiro para a mesma <paramref name="key"/>. Ex.:
    /// <c>if (ctx.Time.Every("scan", TimeSpan.FromSeconds(1))) { ... }</c>
    /// </summary>
    public bool Every(string key, TimeSpan interval)
    {
        ArgumentNullException.ThrowIfNull(key);
        var now = Stopwatch.GetTimestamp();
        lock (_every)
        {
            if (_every.TryGetValue(key, out var last) && Stopwatch.GetElapsedTime(last, now) < interval)
            {
                return false;
            }

            _every[key] = now;
            return true;
        }
    }

    /// <summary>Esquece o controle de <see cref="Every"/> para a chave (a próxima chamada devolve verdadeiro).</summary>
    public void ResetEvery(string key)
    {
        lock (_every)
        {
            _every.Remove(key);
        }
    }

    internal void Advance()
    {
        var now = Stopwatch.GetTimestamp();
        Delta = _lastTick == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(_lastTick, now);
        _lastTick = now;
        TickCount++;
    }
}
