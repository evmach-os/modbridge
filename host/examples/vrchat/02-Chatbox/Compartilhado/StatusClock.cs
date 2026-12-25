// StatusClock — desde quando o projeto está no ar ("online há ...") e formatação de durações.
//
// O script principal marca o início (guardado no ctx.State dele, então sobrevive ao hot reload) e as ações leem
// daqui. Interlocked porque os componentes rodam em filas diferentes.

public static class StatusClock
{
    private static long _startedAtMs;

    /// <summary>Marca o início (Unix epoch em ms).</summary>
    public static void MarkStart(long unixMs) => Interlocked.Exchange(ref _startedAtMs, unixMs);

    /// <summary>Tempo desde o início (zero se ainda não marcado).</summary>
    public static TimeSpan Uptime
    {
        get
        {
            var start = Interlocked.Read(ref _startedAtMs);
            if (start == 0)
            {
                return TimeSpan.Zero;
            }

            var elapsed = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(start);
            return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
        }
    }

    /// <summary>Ex.: "2 h 05 min", "7 min 30 s", "12 s".</summary>
    public static string Format(TimeSpan t)
    {
        if (t.TotalHours >= 1)
        {
            return $"{(int)t.TotalHours} h {t.Minutes:00} min";
        }

        if (t.TotalMinutes >= 1)
        {
            return $"{t.Minutes} min {t.Seconds:00} s";
        }

        return $"{t.Seconds} s";
    }
}
