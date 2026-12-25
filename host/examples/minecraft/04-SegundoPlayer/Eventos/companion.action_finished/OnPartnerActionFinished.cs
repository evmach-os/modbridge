// OnPartnerActionFinished — ação de evento "companion.action_finished".
//
// O jogo avisa quando um companheiro termina (ou interrompe) uma ação: e.SourceId = o companheiro;
// data "action" ("pick_up", "give", "attack", "move_to", "say", "play_animation"...) e "success".
// 1. Repassa para o Compartilhado/Partner.cs acordar quem está esperando (coleta, defesa).
// 2. Se foi uma ação que tira o parceiro do lado do dono (pegar, entregar, atacar, andar até), pede ao cérebro
//    para mandá-lo seguir de novo.

[OnEvent("companion.action_finished")]
public sealed class OnPartnerActionFinished : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var action = e.GetString("action") ?? string.Empty;
        var success = e.GetBool("success") ?? false;
        Partner.Complete(e.SourceId, action, success);

        if (e.SourceId != Partner.CompanionId)
        {
            return Task.CompletedTask; // outro companheiro
        }

        ctx.Log.Debug($"o parceiro terminou {action}: {(success ? "ok" : "interrompida")}.");
        if (action is "pick_up" or "give" or "attack" or "move_to")
        {
            Partner.RequestFollow();
        }

        return Task.CompletedTask;
    }
}
