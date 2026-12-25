// OnFoeDefeated — ação de evento "entity.died": o parceiro caiu, ou derrubou alguém.
//
// e.SourceId = quem morreu, e.TargetId = quem matou (vazio se não houver), data "cause".
// - o parceiro morreu de verdade — desde o protocolo 1.6, só caindo do mundo (void) ou com /kill: com a vida em 0 ele
//   DESLIGA (Eventos/companion.shutdown), não morre. Vira lembrança IMPORTANTE (0,9) na memória do mundo, com a causa e
//   o dia do jogo, e conta no fato "quedas"; o cérebro chama outro em instantes — e o novo é o mesmo personagem para a
//   memória, então ele lembra que caiu ("!lembra queda");
// - o parceiro derrubou alguém: conta no ctx.State (placar desta execução) e é uma VITÓRIA na memória, com o nome do
//   inimigo. No Skyrim ela luta sozinha (o combate é do jogo), sem passar pela ação "defender": é por aqui que a vitória
//   conta. Quando a "defender" também viu a mesma morte, conta uma vez só (PartnerMemory.Victory pelo id).

[OnEvent("entity.died")]
public sealed class OnFoeDefeated : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null)
        {
            return;
        }

        if (e.SourceId == id)
        {
            var cause = e.GetString("cause") ?? "desconhecida";
            var falls = PartnerMemory.Fall(ctx, cause);
            ctx.Log.Warn($"{Partner.Name} caiu (causa: {cause}); vai ser chamado de novo, com o mesmo nome. Quedas neste mundo: {falls}.");
            Partner.WarnQuickLoss(ctx, Partner.Lost()); // caiu logo depois de chegar? o próximo chamado espera mais
            return;
        }

        if (e.TargetId == id)
        {
            var kills = ctx.State.Increment("abates");
            var name = await NameOfAsync(ctx, e.SourceId);
            var wins = PartnerMemory.Victory(ctx, name, e.SourceId);
            ctx.Log.Info($"{Partner.Name} derrubou {name} ({e.SourceId}; {kills} nesta execução, {wins} neste mundo).");
        }
    }

    // O nome do inimigo (o corpo ainda está lá); sem ele, "um inimigo".
    private static async Task<string> NameOfAsync(ScriptContext ctx, string foeId)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.NpcQuery))
        {
            return "um inimigo";
        }

        try
        {
            return await ctx.Session.Npcs.TryGetAsync(foeId, ctx.CancellationToken) is { Name.Length: > 0 } foe ? foe.Name : "um inimigo";
        }
        catch (ModBridgeException)
        {
            return "um inimigo";
        }
    }
}
