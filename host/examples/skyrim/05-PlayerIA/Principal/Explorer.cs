// Explorer — ação principal: a UTILIDADE do Player IA (decide sozinha, sem esperar a IA), a cada 1 s:
// 1. vida abaixo de 35 % → bebe uma poção (no máximo a cada 10 s);
// 2. sem tarefa rodando → vai ao próximo ponto de interesse (o que a IA escolheu, senão o seguinte da volta) e, ao
//    chegar (player.task_finished do path), ativa o objeto do ponto (Eventos/player.task_finished/OnTaskFinished.cs);
// 3. a cada 30 s acorda a IA (Cerebros/PlayerMind.cs) para escolher o próximo ponto — ela pensa enquanto ele anda.
// Sem player.autopilot não há piloto automático: o exemplo avisa e fica parado.

public sealed class Explorer : ModScript
{
    public override Task OnStart(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.HasAll(CapabilityNames.PlayerQuery, CapabilityNames.PlayerAutopilot))
        {
            ctx.Log.Warn("a sessão não tem player.query + player.autopilot: o Player IA fica parado.");
            return Task.CompletedTask;
        }

        Hero.SetBusy(false);
        ctx.Log.Info($"Player IA: pontos {string.Join(", ", Hero.Points.Select(p => p.Name))}. Peça \"ia, vai ao bau\" no chat.");
        return Task.CompletedTask;
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!ctx.Time.Every("utilidade", TimeSpan.FromSeconds(1)) || !caps.HasAll(CapabilityNames.PlayerQuery, CapabilityNames.PlayerAutopilot))
        {
            return;
        }

        var ct = ctx.CancellationToken;
        if (ctx.Time.Every("rumo", TimeSpan.FromSeconds(30)))
        {
            ctx.Brains.Wake(PlayerMind.BrainName, "rumo");
        }

        try
        {
            var me = await ctx.Session.Player.GetAsync(ct: ct);
            if (me.MaxHealth > 0 && me.HealthFraction < 0.35 && ctx.Time.Every("pocao", TimeSpan.FromSeconds(10)))
            {
                await ctx.Session.Player.EatAsync(null, ct);
                ctx.Log.Info($"vida em {me.HealthFraction:P0}: poção.");
                return;
            }

            if (Hero.Busy)
            {
                return;
            }

            var point = Hero.Next();
            ctx.State.Set("indo", point.Name);
            Hero.SetBusy(true);
            await ctx.Session.Player.PathAsync(point.Position, arriveDistance: 1.5, ct: ct);
            ctx.Log.Info($"indo a {point.Name}.");
        }
        catch (ModBridgeException ex)
        {
            Hero.SetBusy(false);
            if (ctx.Time.Every("erro", TimeSpan.FromSeconds(15)))
            {
                ctx.Log.Info($"o piloto automático recusou: {ex.Message}");
            }
        }
    }
}
