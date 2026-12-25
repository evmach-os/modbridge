// OnObjectUsed — ação de evento "companion.action_finished": o fim do interact da Brisa (action = "interact"). Dados:
// "success", "target", "kind" (door, container, lever, corpse, npc, other), "state" (open/closed/on/off) e, na falha,
// "reason" (not_found, too_far, unreachable, locked, interrupted, timeout). Ela fala o resultado e o script conta, no
// ctx.State, quantas portas e baús já abriu.

[OnEvent("companion.action_finished")]
public sealed class OnObjectUsed : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.SourceId != Brisa.Id || e.GetString("action") != "interact")
        {
            return;
        }

        var success = e.GetBool("success") ?? false;
        var kind = e.GetString("kind");
        var state = e.GetString("state");
        if (success && state == "open")
        {
            var opened = ctx.State.Increment(kind == "container" ? "baus" : "portas");
            ctx.Log.Info($"{(kind == "container" ? "baús abertos" : "portas abertas")} até agora: {opened}.");
        }

        await Brisa.SayAsync(ctx, Objects.Line(success, kind, state, e.GetString("reason")));
    }
}
