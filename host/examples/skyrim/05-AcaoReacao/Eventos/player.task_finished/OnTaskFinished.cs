// OnTaskFinished — ação de evento "player.task_finished": o fim de uma tarefa do piloto automático. Para o activate
// (protocolo 1.9): "target", "kind" (door, container, lever, npc...), "state" (open/closed) e, na falha, "reason"
// (not_found, too_far, locked...). Conta portas e baús abertos.

[OnEvent("player.task_finished")]
public sealed class OnTaskFinished : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var action = e.GetString("action") ?? "?";
        var success = e.GetBool("success") ?? false;
        if (action == "activate" && success && e.GetString("state") == "open")
        {
            ctx.State.Increment("abertos");
        }

        ctx.Log.Info(success
            ? $"tarefa {action} ok{(e.GetString("kind") is { } kind ? $" ({kind}: {e.GetString("state") ?? "-"})" : string.Empty)}."
            : $"tarefa {action} falhou: {e.GetString("reason") ?? "?"}.");
        return Task.CompletedTask;
    }
}
