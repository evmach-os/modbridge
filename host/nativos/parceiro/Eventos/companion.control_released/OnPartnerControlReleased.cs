// OnPartnerControlReleased — ação de evento "companion.control_released" (protocolo 1.9, CONTRACTS §22.5): o JOGO pegou
// o corpo dela — um diálogo, uma cena, um carregamento ou a queda. A ação em andamento termina com "interrupted" e toda
// ordem responde UNAVAILABLE até o companion.control_restored.
//
// e.SourceId = a companheira; data "cause" (dialogue, scene, load, downed, game). O parceiro NÃO briga com o jogo
// (Compartilhado/PartnerControl.cs): larga coletar/defender/ir até, não manda nada e espera. Outra companheira: ignorada.

[OnEvent("companion.control_released")]
public sealed class OnPartnerControlReleased : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null || e.SourceId != id)
        {
            return Task.CompletedTask;
        }

        var cause = e.GetString("cause");
        if (PartnerControl.Release(cause))
        {
            ctx.Actions.Cancel(Partner.CollectAction);
            ctx.Actions.Cancel(Partner.DefendAction);
            ctx.Actions.Cancel(Partner.GoToAction);
            ctx.Log.Info($"o jogo pegou {Partner.Name} ({PartnerControl.Describe(cause)}): o ModBridge espera ele soltar, sem mandar ordens.");
        }

        return Task.CompletedTask;
    }
}
