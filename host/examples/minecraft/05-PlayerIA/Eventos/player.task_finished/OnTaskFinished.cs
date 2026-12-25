// OnTaskFinished — ação de evento "player.task_finished" (protocolo 1.7): o FIM de uma ação longa do piloto automático
// do protagonista (walk, mine_block, collect, eat — e smelt, quando o jogo só respondeu "aceito").
//
// e.SourceId = o jogador; data: "action", "success", "reason" (na falha: stuck, too_far, missing_tool com "needed",
// protected, no_food, timeout, stopped, interrupted...) e os dados da ação (walk: position, reached; mine_block: block,
// drop; collect: items; eat: item, food). Repassa para o Compartilhado/Autopilot.cs acordar quem está esperando (a
// habilidade do passo em andamento). Só o próprio jogador interessa (num servidor, outros jogadores também usam o mod).

[OnEvent(EventTypes.PlayerTaskFinished)]
public sealed class OnTaskFinished : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (Hero.PlayerId is { } me && !string.IsNullOrEmpty(e.SourceId) && e.SourceId != me)
        {
            return Task.CompletedTask; // outro jogador
        }

        var action = e.GetString("action") ?? "?";
        var success = e.GetBool("success") ?? false;
        var reason = e.GetString("reason");
        ctx.Log.Debug($"piloto automático: {action} {(success ? "ok" : "falhou")}{(string.IsNullOrEmpty(reason) ? string.Empty : $" ({reason})")}.");
        Autopilot.Finished(e);
        return Task.CompletedTask;
    }
}
