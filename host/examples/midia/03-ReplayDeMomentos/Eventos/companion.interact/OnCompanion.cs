// OnCompanion — ação de evento "companion.interact": o jogador interagiu com o companheiro.
//
// e.SourceId = o jogador, e.TargetId = o companheiro; data: hand, item, sneaking.

[OnEvent("companion.interact")]
public sealed class OnCompanion : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var item = e.GetString("item");
        var reason = string.IsNullOrEmpty(item)
            ? $"interação com o companheiro {e.TargetId}"
            : $"interação com o companheiro {e.TargetId} ({item})";
        Moments.Trigger(ctx, reason);
        return Task.CompletedTask;
    }
}
