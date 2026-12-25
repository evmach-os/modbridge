// OnPartnerShutdown — ação de evento "companion.shutdown" (protocolo 1.6): a vida do parceiro chegou a 0 e ele
// DESLIGOU (não morreu: fica sentado, apagado e invulnerável, com a mochila, até religar).
//
// e.SourceId = o companheiro; data "cause". Avisa o dono UMA vez ("Desliguei! Me dá um minério..."), guarda na memória
// e, até religar, ninguém chama outro parceiro nem manda ações (Compartilhado/PartnerPower.cs). Outro companheiro (de
// outro jogador, ou de outro projeto): ignorado.

[OnEvent("companion.shutdown")]
public sealed class OnPartnerShutdown : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null || e.SourceId != id)
        {
            return Task.CompletedTask;
        }

        return PartnerPower.ShutDownAsync(ctx, id, e.GetString("cause") ?? "desconhecida", ctx.CancellationToken);
    }
}
