// Arena — o juiz da partida (roda a cada tick).
//
// - Starting: 2 s depois de "iniciar-partida", chama a primeira onda;
// - Fighting: quando todos os inimigos da onda caem, dá um intervalo — ou encerra com vitória, se era a última;
// - Break: depois do intervalo, chama a próxima onda;
// - a cada 10 s mostra o placar.
// Combate assistido (AssistedCombat): o jogador vai até o inimigo mais próximo e ataca. Bom para ver a arena
// andar sozinha (no mock, por exemplo); no jogo de verdade, troque para false e lute você mesmo!

public sealed class Arena : ModScript
{
    private const bool AssistedCombat = true;
    private const double AttackRange = 3.5;
    private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(2);

    public override Task OnStart(ScriptContext ctx)
    {
        ctx.Log.Info($"juiz pronto (versão {ctx.Version}); a partida começa quando a conexão montar a arena.");
        return Task.CompletedTask;
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        var phase = Match.Phase;
        if (phase == MatchPhase.Starting && Match.TimeInPhase >= StartDelay)
        {
            ctx.Actions.Run("proxima-onda");
        }
        else if (phase == MatchPhase.Fighting && !Match.Spawning && Match.AliveCount == 0)
        {
            if (Match.Wave >= Match.TotalWaves)
            {
                ctx.Actions.Run("encerrar-partida", ActionArgs.Of(("vitoria", true)));
            }
            else
            {
                Match.SetPhase(MatchPhase.Break);
                ctx.Log.Info($"onda {Match.Wave} vencida! Próxima em {Match.BreakTime.TotalSeconds:0} s.");
            }
        }
        else if (phase == MatchPhase.Break && Match.TimeInPhase >= Match.BreakTime)
        {
            ctx.Actions.Run("proxima-onda");
        }

        if (Match.Phase == MatchPhase.Fighting && AssistedCombat && ctx.Time.Every("combate", TimeSpan.FromMilliseconds(600)))
        {
            await FightAsync(ctx);
        }

        if (Match.InProgress && ctx.Time.Every("placar", TimeSpan.FromSeconds(10)))
        {
            ctx.Log.Info($"placar: {Match.Score} ponto(s) — onda {Match.Wave}/{Match.TotalWaves}, {Match.AliveCount} inimigo(s) de pé.");
        }
    }

    private static async Task FightAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.PlayerQuery, CapabilityNames.PlayerAttack))
        {
            return;
        }

        var ct = ctx.CancellationToken;
        try
        {
            var me = await ctx.Session.Player.GetLocalAsync(ct);
            EntityState? nearest = null;
            foreach (var id in Match.AliveEnemies)
            {
                var enemy = await ctx.Session.FindEntityAsync(id, ct);
                if (enemy is null || !enemy.Alive)
                {
                    continue;
                }

                if (nearest is null || enemy.DistanceTo(me) < nearest.DistanceTo(me))
                {
                    nearest = enemy;
                }
            }

            if (nearest is null)
            {
                return;
            }

            if (caps.Has(CapabilityNames.PlayerLook))
            {
                await ctx.Session.Player.LookAtEntityAsync(nearest.Id, ct: ct);
            }

            if (nearest.DistanceTo(me) > AttackRange)
            {
                // Longe demais: dá uns passos na direção do inimigo (já estamos olhando para ele).
                if (caps.Has(CapabilityNames.PlayerMovement))
                {
                    await ctx.Session.Player.SetMovementAsync(forward: 1, duration: TimeSpan.FromMilliseconds(500), ct: ct);
                }

                return;
            }

            await ctx.Session.Player.AttackAsync(nearest.Id, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            // O inimigo pode ter sumido entre a busca e o golpe: não é erro.
            ctx.Log.Debug($"combate assistido: {ex.Message}");
        }
    }
}
