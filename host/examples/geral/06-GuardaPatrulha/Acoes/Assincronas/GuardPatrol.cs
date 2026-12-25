// GuardPatrol — ação assíncrona "patrulhar".
//
// Leva o guarda de ponto em ponto da ronda, sem parar, até ser cancelada: ao parar ou recarregar o projeto,
// por ctx.Actions.Cancel("patrulhar") (o alarme faz isso) ou por outra chamada — Concurrency = Replace cancela a
// ronda anterior e começa uma nova.
//
// Mostra como esperar o jogo sem travar ninguém: cada passo é um await com o ct (cancelamento chega na hora).
// Argumentos opcionais: "velocidade" (padrão 1,0) e "pausaMs" (pausa em cada ponto, padrão 800).

[Action("patrulhar", Description = "O guarda percorre a ronda ao redor da casa dele.", Concurrency = ActionConcurrency.Replace)]
public sealed class GuardPatrol : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var guardId = Guard.Id;
        var route = Guard.Route;
        if (guardId is null || route.Length == 0)
        {
            ctx.Log.Warn("sem guarda ou sem ronda (a conexão ainda não escolheu o guarda).");
            return;
        }

        var speed = args.Get("velocidade", 1.0);
        var pause = TimeSpan.FromMilliseconds(args.Get("pausaMs", 800.0));
        var index = (int)(ctx.State.Get("proximoPonto", 0L) % route.Length);
        ctx.Log.Info($"ronda começou (ponto {index + 1} de {route.Length}).");

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var target = route[index];
                await ctx.Session.Npcs.MoveToAsync(guardId, target, speed, ct: ct);
                var arrived = await Guard.WaitUntilNearAsync(ctx, guardId, target, 1.5, TimeSpan.FromSeconds(15), ct);
                if (!arrived)
                {
                    ctx.Log.Debug($"o guarda não chegou ao ponto {index + 1}; seguindo para o próximo.");
                }

                ctx.State.Increment("pontosVisitados");
                index = (index + 1) % route.Length;
                ctx.State.Set("proximoPonto", (long)index);
                await Task.Delay(pause, ct);
            }
        }
        catch (ModBridgeNotFoundException)
        {
            ctx.Log.Warn("o guarda sumiu do mundo; ronda encerrada.");
        }
    }
}
