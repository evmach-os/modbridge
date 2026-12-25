// Atmosphere — clima e hora que acompanham a partida.
//
// O contrato só diz que a hora vai de 0 até a duração do dia (WorldState.DayLengthMs); o que cada fração
// significa (amanhecer, anoitecer...) depende do jogo. Ajuste as frações abaixo para o seu jogo.

public static class Atmosphere
{
    /// <summary>Fração do dia usada como "anoitecer" (começo da partida).</summary>
    public const double DuskFraction = 0.55;

    /// <summary>Quanto a noite avança a cada onda.</summary>
    public const double FractionPerWave = 0.08;

    /// <summary>Fração do dia usada como "amanhecer" (fim da partida).</summary>
    public const double DawnFraction = 0.02;

    /// <summary>Põe o relógio do mundo numa fração do dia (0 a 1).</summary>
    public static async Task SetDayFractionAsync(ScriptContext ctx, double fraction, CancellationToken ct = default)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.WorldQuery, CapabilityNames.WorldTime))
        {
            return;
        }

        var world = await ctx.Session.World.GetAsync(ct: ct);
        if (world.DayLengthMs <= 0)
        {
            return;
        }

        var time = (long)(world.DayLengthMs * Math.Clamp(fraction, 0, 1)) % world.DayLengthMs;
        await ctx.Session.World.SetTimeAsync(time, ct: ct);
    }

    /// <summary>Clima e hora de cada onda: chuva que vira tempestade na última, noite cada vez mais funda.</summary>
    public static async Task ForWaveAsync(ScriptContext ctx, int wave, CancellationToken ct)
    {
        try
        {
            if (ctx.Session.Capabilities.Has(CapabilityNames.WorldWeather))
            {
                var weather = wave >= Match.TotalWaves ? WeatherKinds.Thunder : WeatherKinds.Rain;
                await ctx.Session.World.SetWeatherAsync(weather, ct: ct);
            }

            await SetDayFractionAsync(ctx, DuskFraction + (FractionPerWave * (wave - 1)), ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"clima/hora da onda {wave}: {ex.Message}");
        }
    }
}
