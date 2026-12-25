// ActionFinished — ação de evento "companion.action_finished".
//
// O jogo avisa quando um companheiro termina (ou interrompe) uma ação: e.SourceId = o companheiro;
// e.GetString("action") = "pick_up", "give", "move_to"...; e.GetBool("success") = deu certo?
// Repassa para o Compartilhado/Collector.cs acordar quem está esperando (a ação "coletar").

[OnEvent("companion.action_finished")]
public sealed class ActionFinished : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var action = e.GetString("action") ?? string.Empty;
        var success = e.GetBool("success") ?? false;
        if (e.SourceId == Collector.AssistantId)
        {
            ctx.Log.Debug($"assistente terminou {action}: {(success ? "ok" : "interrompida")}");
        }

        Collector.Complete(e.SourceId, action, success);
        return Task.CompletedTask;
    }
}
