// StartMatch — ação síncrona "iniciar-partida".
//
// Zera o placar e põe a partida em "Starting"; o juiz (Principal/Arena.cs) chama a primeira onda logo depois.
// Dá o tom com ctx.Fire (sem esperar): começa a chover, anoitece e avisa no chat.
// Se uma partida já estiver rolando, encerra antes (chamando outra ação síncrona, que roda na hora).

[Action("iniciar-partida", Description = "Zera o placar e começa uma partida nova.")]
public sealed class StartMatch : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        if (Match.Center is null)
        {
            ctx.Log.Warn("a arena ainda não foi montada (veja Conexoes/ArenaSetup.cs).");
            return;
        }

        if (Match.InProgress)
        {
            ctx.Actions.Run("encerrar-partida", ActionArgs.Of(("motivo", "reinício")));
        }

        Match.Reset();
        var matches = ctx.State.Increment("partidas");
        ctx.Log.Info($"=== partida nº {matches}: {Match.TotalWaves} ondas. Prepare-se! ===");

        var caps = ctx.Session.Capabilities;
        var ct = ctx.CancellationToken;
        if (caps.Has(CapabilityNames.WorldWeather))
        {
            ctx.Fire(() => ctx.Session.World.SetWeatherAsync(WeatherKinds.Rain, ct: ct), "chuva");
        }

        ctx.Fire(() => Atmosphere.SetDayFractionAsync(ctx, Atmosphere.DuskFraction, ct), "anoitecer");

        if (caps.Has(CapabilityNames.PlayerChat))
        {
            ctx.Fire(() => ctx.Session.Player.ChatAsync("A arena vai começar!", ct: ct), "anúncio");
        }
    }
}
