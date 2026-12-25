// OnPartnerRebooted — ação de evento "companion.rebooted" (protocolo 1.6): o parceiro desligado RELIGOU (minérios dados
// pelo jogador, ou a recarga lenta até 50% da vida).
//
// e.SourceId = o companheiro; data "health". Ele comemora curto e o Principal volta ao que fazia: entra de novo no modo
// escolhido (o jogo já o faz seguir o dono, se estava seguindo) e retoma a tarefa que o desligamento interrompeu
// (Compartilhado/PartnerPower.cs, Partner.TakeResumable).

[OnEvent("companion.rebooted")]
public sealed class OnPartnerRebooted : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null || e.SourceId != id)
        {
            return Task.CompletedTask;
        }

        return PartnerPower.RebootedAsync(ctx, id, e.GetDouble("health"), ctx.CancellationToken);
    }
}
