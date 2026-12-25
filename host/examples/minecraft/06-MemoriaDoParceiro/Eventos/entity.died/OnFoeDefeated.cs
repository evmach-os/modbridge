// OnFoeDefeated — ação de evento "entity.died": o parceiro caiu, ou derrubou alguém.
//
// e.SourceId = quem morreu, e.TargetId = quem matou (vazio se não houver), data "cause".
// - o parceiro morreu: vira lembrança IMPORTANTE (0,9) na memória do mundo, com a causa e o dia do jogo, e conta no
//   fato "quedas"; o cérebro chama outro em instantes — e o novo é o mesmo personagem para a memória, então ele
//   lembra que caiu ("!lembra queda");
// - o parceiro derrubou alguém: conta no ctx.State (placar desta execução; a vitória "de verdade", com o nome do
//   inimigo, a ação "defender" guarda na memória).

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
            var cause = e.GetString("cause") ?? "desconhecida";
            var falls = PartnerMemory.Fall(ctx, cause);
            ctx.Log.Warn($"{Partner.Name} caiu (causa: {cause}); vai ser chamado de novo, com o mesmo nome. Quedas neste mundo: {falls}.");
            Partner.WarnQuickLoss(ctx, Partner.Lost()); // caiu logo depois de chegar? o próximo chamado espera mais
            return Task.CompletedTask;
        }

        if (e.TargetId == id)
        {
            var kills = ctx.State.Increment("abates");
            ctx.Log.Info($"{Partner.Name} derrubou {e.SourceId} ({kills} nesta execução).");
        }

        return Task.CompletedTask;
    }
}
