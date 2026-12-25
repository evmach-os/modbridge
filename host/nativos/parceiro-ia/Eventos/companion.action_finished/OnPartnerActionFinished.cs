// OnPartnerActionFinished — ação de evento "companion.action_finished".
//
// O jogo avisa quando um companheiro termina (ou interrompe) uma ação: e.SourceId = o companheiro;
// data "action" ("pick_up", "give", "attack", "move_to", "say", "play_animation", "craft", "place", "walk",
// "break_block"...), "success" e, na falha, "reason". As tarefas do jogo que ficaram ("craft", "place") trazem o
// resultado delas (Compartilhado/PartnerTasks.cs, TaskResult); desligado no meio, reason = "shutdown".
// Protocolo 1.8: minerar, obter, procurar e cavar escada são TRABALHOS DO HOST (ModBridge.Voxels) — o fim deles é o
// evento "host.work_finished" (Eventos/host.work_finished), não este.
// 1. Repassa para o Compartilhado/Partner.cs acordar quem está esperando (coleta, defesa, viagem, mineração,
//    pegar e entregar) — com o evento, para quem precisa dos dados (Partner.Complete → PendingAction.Finished).
// 2. Se foi uma ação que tira o parceiro do lado do dono (pegar, entregar, atacar, andar até, fabricar, colocar), pede
//    ao cérebro para mandá-lo seguir de novo (quando a tarefa do projeto terminar: enquanto ela roda, o cérebro não
//    atropela). Os passos do host (walk, break_block) não: quem segue depois é o fim do trabalho do host.

[OnEvent("companion.action_finished")]
public sealed class OnPartnerActionFinished : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var action = e.GetString("action") ?? string.Empty;
        var success = e.GetBool("success") ?? false;
        Partner.Complete(e.SourceId, action, success, e);

        if (e.SourceId != Partner.CompanionId)
        {
            return Task.CompletedTask; // outro companheiro
        }

        var reason = e.GetString("reason");
        ctx.Log.Debug($"o parceiro terminou {action}: {(success ? "ok" : "interrompida")}{(string.IsNullOrEmpty(reason) ? string.Empty : $" ({reason})")}.");
        if (action is "pick_up" or "give" or "attack" or "move_to" or "craft" or "place" or "interact" or "use_ability")
        {
            Partner.RequestFollow();
        }

        return Task.CompletedTask;
    }
}
