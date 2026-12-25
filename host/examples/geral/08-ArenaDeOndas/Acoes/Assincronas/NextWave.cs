// NextWave — ação assíncrona "proxima-onda".
//
// Começa a próxima onda: ajusta clima e hora (cada onda mais escura) e cria os inimigos em volta da arena, um a
// cada 0,4 s. Concurrency = Skip: se o juiz chamar de novo enquanto a onda ainda está sendo criada, a chamada é
// ignorada (nada de duas ondas ao mesmo tempo). Argumento opcional "inimigos" muda a quantidade.

[Action("proxima-onda", Description = "Cria a próxima onda de inimigos ao redor da arena.", Concurrency = ActionConcurrency.Skip)]
public sealed class NextWave : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var center = Match.Center;
        if (center is null || !Match.InProgress)
        {
            ctx.Log.Warn("não há partida em andamento (rode a ação \"iniciar-partida\").");
            return;
        }

        var wave = Match.BeginWave();
        try
        {
            var count = Math.Max(1, args.Get("inimigos", Match.EnemiesPerWave(wave)));
            ctx.Log.Info($"--- onda {wave} de {Match.TotalWaves}: {count} inimigo(s)! ---");
            await Atmosphere.ForWaveAsync(ctx, wave, ct);

            for (var i = 0; i < count; i++)
            {
                var angle = (360.0 * i / count) + (wave * 25);
                var position = Match.PointAround(center, Match.SpawnRadius, angle);
                try
                {
                    var enemy = await ctx.Session.World.SpawnEntityAsync(
                        Match.EnemyType,
                        position,
                        name: $"Inimigo {wave}.{i + 1}",
                        ct: ct);
                    Match.AddEnemy(enemy.Id);
                    ctx.State.Increment("inimigosCriados");
                }
                catch (ModBridgeException ex)
                {
                    ctx.Log.Warn($"não deu para criar um inimigo '{Match.EnemyType}': {ex.Message}");
                    break;
                }

                await Task.Delay(400, ct);
            }
        }
        finally
        {
            Match.EndSpawning();
        }
    }
}
