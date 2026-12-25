// EnemyDown — ação de evento "entity.died": pontos por inimigo abatido e derrota se o jogador cair.
//
// e.SourceId = quem morreu; e.TargetId = quem matou. Abate do jogador vale 10; outros abates (ex.: inimigos
// que se mataram) valem 5. Se quem caiu foi o jogador, a partida termina em derrota.

[OnEvent("entity.died")]
public sealed class EnemyDown : IEventHandler
{
    private const int PlayerKillPoints = 10;
    private const int OtherKillPoints = 5;

    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (!Match.InProgress)
        {
            return Task.CompletedTask;
        }

        if (e.SourceId == Match.PlayerId)
        {
            ctx.Log.Warn("o jogador caiu na arena!");
            ctx.Actions.Run("encerrar-partida", ActionArgs.Of(("vitoria", false), ("motivo", "o jogador caiu")));
            return Task.CompletedTask;
        }

        if (!Match.RegisterKill(e.SourceId))
        {
            return Task.CompletedTask; // não era inimigo da arena
        }

        var byPlayer = e.TargetId == Match.PlayerId;
        var points = byPlayer ? PlayerKillPoints : OtherKillPoints;
        var score = Match.AddScore(points);
        var kills = ctx.State.Increment("abates");
        ctx.Log.Info(
            $"inimigo abatido{(byPlayer ? " pelo jogador" : string.Empty)}! +{points} → {score} ponto(s); "
            + $"restam {Match.AliveCount} (abates de todas as partidas: {kills}).");
        return Task.CompletedTask;
    }
}
