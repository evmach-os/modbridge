// OnPartnerActionFinished — ação de evento "companion.action_finished".
//
// O jogo avisa quando um companheiro termina (ou interrompe) uma ação: e.SourceId = o companheiro;
// data "action" ("pick_up", "give", "attack", "move_to", "mine", "say", "play_animation"...), "success" e, na
// falha, "reason". A mineração (protocolo 1.4) traz também "mined", "items" e, sem a ferramenta certa, "needed".
// 1. Repassa para o Compartilhado/Partner.cs acordar quem está esperando (coleta, defesa, viagem, mineração,
//    pegar e entregar) — com o evento, para quem precisa dos dados (Partner.Complete → PendingAction.Finished).
// 2. Se foi uma ação que tira o parceiro do lado do dono (pegar, entregar, atacar, andar até, minerar), pede ao
//    cérebro para mandá-lo seguir de novo.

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
        if (action is "pick_up" or "give" or "attack" or "move_to")
        {
            Partner.RequestFollow();
        }

        return Task.CompletedTask;
    }
}
