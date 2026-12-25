// OnFoeDefeated — ação de evento "entity.died": placar do parceiro.
//
// e.SourceId = quem morreu, e.TargetId = quem matou (vazio se não houver), data "cause".
// - o parceiro morreu: avisa e marca como perdido (o cérebro chama outro em instantes);
// - o parceiro derrubou alguém: conta no ctx.State (o placar sobrevive ao hot reload).

[OnEvent("entity.died")]
public sealed class OnFoeDefeated : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null)
        {
            return Task.CompletedTask;
        }

        if (e.SourceId == id)
        {
            var falls = ctx.State.Increment("quedasDoParceiro");
            var cause = e.GetString("cause") ?? "desconhecida";
            ctx.Log.Warn($"{Partner.Name} caiu (causa: {cause}); vai ser chamado de novo, com o mesmo nome. Quedas até agora: {falls}.");
            Partner.WarnQuickLoss(ctx, Partner.Lost()); // caiu logo depois de chegar? o próximo chamado espera mais
            return Task.CompletedTask;
        }

        if (e.TargetId == id)
        {
            var kills = ctx.State.Increment("abates");
            ctx.Log.Info($"{Partner.Name} derrubou {e.SourceId} ({kills} no total).");
        }

        return Task.CompletedTask;
    }
}
