// SummonPartner — ação assíncrona "chamar-parceiro": reencontra o parceiro ou chama um novo.
//
// Ordem de busca, sempre só entre os companheiros DO JOGADOR (extra["owner"]):
// 1. o mesmo ID de antes (fica no ctx.State desta ação: sobrevive ao hot reload e, com o estado salvo em .state/,
//    a reinícios do projeto);
// 2. um companheiro dele com o nome próprio do parceiro (ex.: o mundo foi recarregado e o ID mudou) — ou com o nome
//    fixo "Parceiro" da versão antiga do exemplo (aí ele ganha um nome da lista);
// 3. qualquer outro companheiro dele (com outro nome): é reaproveitado e ganha o nome e o rótulo do parceiro — nunca
//    dois parceiros do mesmo dono;
// 4. senão, cria um novo ao lado do jogador (companion.spawn), já com o nome.
//
// Dono MORTO (a tela de morte do Minecraft: Partner.IsDead — vida 0, "alive" falso): não chama ninguém. Um parceiro
// chamado agora sumia logo, e o Principal chamava outro a cada 5 s (8 parceiros em 30 s). Avisa uma vez ("o dono
// morreu; espero ele voltar") e espera ele renascer — o Principal tenta de novo a cada 5 s. Se mesmo assim o parceiro
// some logo depois de chegar, o Principal espera cada vez mais antes do próximo chamado (Partner.Lost).
//
// O nome (Compartilhado/PartnerNames.cs): o que o Principal guardou no ctx.State; senão um da lista de "nomes de IA",
// pelo dono e livre entre os outros companheiros da sessão. O rótulo vai junto: "Nova" sozinho no mundo, "Nova (Pedro)"
// com mais jogadores; reencontrado com outro rótulo (o nome mudou, alguém entrou ou saiu), troca na hora (RenameAsync).
//
// Quem chama: a conexão (ao conectar e a cada recarga) e o Principal (quando o parceiro some). Concurrency = Skip:
// se as duas pedirem ao mesmo tempo, a segunda chamada é ignorada — nada de dois parceiros.
//
// Multiplayer (servidor com o ModBridge): criar e controlar o próprio companheiro exige o grupo "companion"
// (padrão da política "owner"). Sem ele, o servidor responde "sem permissão" (CapabilityMissingException); com o
// limite "maxCompanionsPerPlayer" atingido, UNAVAILABLE (ModBridgeUnavailableException). Nos dois casos: aviso no
// log e nova tentativa só daqui a 2 minutos.

[Action(Partner.SummonAction, Description = "Reencontra o parceiro do jogador ou chama um novo.", Concurrency = ActionConcurrency.Skip)]
public sealed class SummonPartner : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.CompanionSpawn, CapabilityNames.CompanionControl, CapabilityNames.PlayerQuery))
        {
            Partner.RetryLater(TimeSpan.FromMinutes(1));
            Partner.WarnOnce(
                ctx,
                "semCapacidades",
                "a sessão não tem companion.spawn + companion.control + player.query: sem parceiro. Num servidor, o dono "
                + "precisa conceder o grupo \"companion\" (padrão da política \"owner\"); num servidor sem o ModBridge não há companheiro.");
            return;
        }

        EntityState owner;
        try
        {
            owner = await ctx.Session.Player.GetLocalAsync(ct);
        }
        catch (ModBridgeException ex)
        {
            Partner.RetryLater(TimeSpan.FromSeconds(10));
            ctx.Log.Warn($"sem dono no mundo agora ({ex.Message}); tento de novo em instantes.");
            return;
        }

        if (Partner.IsDead(owner))
        {
            if (Partner.OwnerDied())
            {
                ctx.Log.Info("o dono morreu; espero ele voltar (renascer) para chamar o parceiro.");
            }

            return;
        }

        if (Partner.OwnerAlive())
        {
            ctx.Log.Info("o dono voltou; chamando o parceiro.");
        }

        try
        {
            var all = await ctx.Session.Companions.ListAsync(ct);
            var savedId = ctx.State.Get<string?>("parceiro", null);
            var known = Partner.ChosenName;
            var mine = all.Where(c => c.Alive && Partner.BelongsTo(c, owner.Id)).ToList();
            var found = mine.FirstOrDefault(c => c.Id == savedId)
                        ?? mine.FirstOrDefault(c => known is not null && PartnerNames.Same(PartnerNames.BaseOf(c.Name), known))
                        ?? mine.FirstOrDefault(c => PartnerNames.Same(c.Name, Partner.DefaultName));
            var partner = found ?? mine.FirstOrDefault(); // outro companheiro seu: reaproveita (com o nome do parceiro) — nunca acumula
            if (mine.Count > 1)
            {
                ctx.Log.Info($"há {mine.Count} companheiros seus no mundo; fico com {partner?.Id} e não chamo outro.");
            }

            var others = all.Where(c => c.Alive && c.Id != partner?.Id).Select(c => c.Name).ToList();
            var name = PartnerNames.Settle(owner.Id, found?.Name, others); // o nome de um companheiro qualquer não vale
            var ownerName = Partner.PlayerName(owner);
            var players = await ctx.Session.Player.GetPlayersAsync(ct);
            if (partner is null)
            {
                var label = PartnerNames.Label(name, ownerName, players.Count > 1);
                partner = await ctx.Session.Companions.SpawnAsync(name: label, ct: ct);
                var calls = ctx.State.Increment("chamados");
                ctx.Log.Info($"{name} chegou ({calls}º chamado): {partner.Describe()}");
                ctx.State.Set("parceiro", partner.Id);
                Partner.Assign(partner.Id, owner.Id, ownerName, label);
                await PartnerTalk.SayAsync(ctx, partner.Id, $"Cheguei! Eu sou {name}. Clique em mim para trocar de modo.", ct);
            }
            else
            {
                ctx.Log.Info($"{name} reencontrado ({partner.Id}).");
                ctx.State.Set("parceiro", partner.Id);
                Partner.Assign(partner.Id, owner.Id, ownerName, partner.Name);
                await PartnerNames.KeepLabelAsync(ctx, partner.Id, players.Count, ct); // outro rótulo? troca agora
            }
        }
        catch (ModBridgeException ex) when (Partner.IsDegraded(ex))
        {
            Partner.RetryLater(TimeSpan.FromMinutes(2));
            ctx.Log.Warn($"o jogo não deixou chamar o parceiro ({ex.Message}). Num servidor: falta o grupo \"companion\" "
                         + "ou o limite de companheiros por jogador foi atingido. Nova tentativa em 2 min.");
        }
        catch (ModBridgeException ex)
        {
            Partner.RetryLater(TimeSpan.FromSeconds(15));
            ctx.Log.Warn($"não deu para chamar o parceiro: {ex.Message}");
        }
    }
}
