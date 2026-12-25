// PrintOnDeath — ação de evento "entity.died": um print a cada morte.
//
// e.SourceId = quem morreu, e.TargetId = quem matou (vazio se ninguém). O evento exige events.entity na sessão; em
// jogos sem esse evento (ou sem shim) o projeto continua só com os prints periódicos.

[OnEvent("entity.died")]
public sealed class PrintOnDeath : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var reason = string.IsNullOrEmpty(e.TargetId)
            ? $"morte de {e.SourceId}"
            : $"{e.TargetId} derrubou {e.SourceId}";
        Prints.Request(ctx, reason);
        return Task.CompletedTask;
    }
}
