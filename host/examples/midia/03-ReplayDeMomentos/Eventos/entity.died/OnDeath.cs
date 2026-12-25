// OnDeath — ação de evento "entity.died": uma morte é um momento marcante.
//
// e.SourceId = quem morreu, e.TargetId = quem matou (vazio se ninguém). Em jogos com muitas mortes, o Cooldown do
// Compartilhado/Moments.cs junta as seguidas num vídeo só.

[OnEvent("entity.died")]
public sealed class OnDeath : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var reason = string.IsNullOrEmpty(e.TargetId)
            ? $"{e.SourceId} caiu"
            : $"{e.TargetId} derrubou {e.SourceId}";
        Moments.Trigger(ctx, reason);
        return Task.CompletedTask;
    }
}
