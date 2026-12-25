// ChangeWeather — ação síncrona "trocar-clima".
//
// Alterna o clima: limpo → chuva → tempestade → limpo... O passo atual fica no ctx.State desta ação.
// Argumento opcional "clima" escolhe direto: "clear", "rain" ou "thunder" (WeatherKinds).

[Action("trocar-clima", Description = "Alterna o clima: limpo, chuva, tempestade.")]
public sealed class ChangeWeather : ISyncAction
{
    private static readonly string[] Cycle = [WeatherKinds.Clear, WeatherKinds.Rain, WeatherKinds.Thunder];

    public void Run(ScriptContext ctx, ActionArgs args)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.WorldWeather))
        {
            ctx.Log.Warn("a sessão não tem world.weather: o clima fica como está.");
            return;
        }

        var requested = args.Get("clima", string.Empty);
        string weather;
        if (Cycle.Contains(requested))
        {
            weather = requested;
        }
        else
        {
            var step = ctx.State.Increment("passo");
            weather = Cycle[(int)(step % Cycle.Length)];
        }

        ctx.Log.Info($"clima → {weather}");
        ctx.Fire(
            () => ctx.Session.World.SetWeatherAsync(weather, TimeSpan.FromMinutes(5), ct: ctx.CancellationToken),
            "mudar o clima");
    }
}
