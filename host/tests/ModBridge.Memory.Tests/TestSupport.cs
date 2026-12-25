using System.Diagnostics;

namespace ModBridge.Memory.Tests;

/// <summary>
/// Relógio manual para as datas da memória (episódios, relações). Fuso local = UTC (datas do <c>Describe</c> previsíveis).
/// Os temporizadores (gravação automática) continuam os do sistema: os testes usam atrasos curtos.
/// </summary>
public sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _lock = new();
    private DateTimeOffset _now;

    public ManualTimeProvider(DateTimeOffset start)
    {
        _now = start;
    }

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_lock)
        {
            return _now;
        }
    }

    public void Advance(TimeSpan by)
    {
        lock (_lock)
        {
            _now += by;
        }
    }
}

/// <summary>Pastas temporárias e espera por condição.</summary>
internal static class TestUtil
{
    public static string NewTempDirectory(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), "modbridge-tests", $"memoria-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void TryDelete(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static async Task<bool> PollAsync(Func<Task<bool>> condition, TimeSpan timeout, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start) < timeout)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(25, ct);
        }

        return await condition();
    }

    public static Task<bool> PollAsync(Func<bool> condition, TimeSpan timeout, CancellationToken ct) =>
        PollAsync(() => Task.FromResult(condition()), timeout, ct);
}

/// <summary>Valor de fato com tipo próprio (como um record do script).</summary>
public sealed record Ponto(double X, double Y, double Z);
