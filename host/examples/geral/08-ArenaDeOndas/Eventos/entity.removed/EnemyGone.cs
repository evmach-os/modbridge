// EnemyGone — ação de evento "entity.removed": um inimigo saiu do mundo.
//
// Pode ser depois de morrer (alguns jogos removem o corpo na hora) ou sem morrer (removido, descarregado).
// Não vale ponto — quem dá ponto é Eventos/entity.died/ — mas tira o inimigo da onda, para a onda não ficar
// presa esperando alguém que não existe mais.

[OnEvent("entity.removed")]
public sealed class EnemyGone : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (Match.InProgress && Match.RegisterGone(e.SourceId))
        {
            ctx.Log.Debug($"{e.SourceId} saiu da arena; restam {Match.AliveCount}.");
        }

        return Task.CompletedTask;
    }
}
