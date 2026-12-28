// SummonPartner — ação assíncrona "chamar-parceiro": reencontra o parceiro ou chama um novo.
//
// Ordem de busca, sempre só entre os companheiros DO JOGADOR (extra["owner"]):
// 1. o mesmo ID de antes (fica no ctx.State desta ação: sobrevive ao hot reload e, com o estado salvo em .state/,
//    a reinícios do projeto);
// 2. um companheiro dele com o nome próprio que a memória lembra (ex.: o mundo foi recarregado e o ID mudou) — ou
//    com o nome fixo "Parceiro" da versão antiga do exemplo;
// 3. qualquer outro companheiro dele (com outro nome): é reaproveitado e ganha o nome e o rótulo do parceiro — nunca
//    dois parceiros do mesmo dono;
// 4. senão, cria um novo ao lado do jogador (companion.spawn), já com o nome.
//
// Parceiro DESLIGADO (protocolo 1.6: a vida dele chegou a 0 — ele não morre, desliga): continua sendo o parceiro. É
// reencontrado como qualquer outro e nunca vira motivo para chamar um novo; religa com um minério ou sozinho.
//
// Dono MORTO (a tela de morte do Minecraft: Partner.IsDead — vida 0, "alive" falso): não chama ninguém. Um parceiro
// chamado agora sumia logo, e o Principal chamava outro a cada 5 s (8 parceiros em 30 s). Avisa uma vez ("o dono
// morreu; espero ele voltar") e espera ele renascer — o Principal tenta de novo a cada 5 s. Se mesmo assim o parceiro
// some logo depois de chegar, o Principal espera cada vez mais antes do próximo chamado (Partner.Lost).
//
// O nome (Compartilhado/PartnerNames.cs): o fato global "nome" da memória; na primeira vez, um da lista de "nomes de
// IA", pelo dono e livre entre os outros companheiros da sessão. O rótulo vai junto: "Nova" sozinho no mundo, "Nova
// (Pedro)" com mais jogadores; reencontrado com outro rótulo (o nome mudou, alguém entrou ou saiu), troca na hora
// (RenameAsync).
//
// No Cyberpunk, a aparência é a da opção e já vale ao nascer; depois de uma cena da história ele volta sem se apresentar
// (Compartilhado/Jogos/Cyberpunk/CyberpunkScenes.cs).
// No Skyrim, no lugar da cor, a aparência lembrada (!aparencia — Compartilhado/Jogos/Skyrim/SkyrimActs.cs).
// A cor (Compartilhado/PartnerColors.cs): a da opção "cor", senão a pedida pelo dono (fato global "cor" da memória),
// senão a automática — uma por parceiro, diferente da dos outros companheiros da lista. Vai logo depois de chegar (antes
// do "Cheguei!") ou ao ser reencontrado (até desligado), e só se a cor que ele mostra for outra. Jogo sem as cores: um
// aviso, e o chamado segue normalmente. Como a conexão roda esta ação a cada recarga, mudar a opção vale na hora.
//
// Quem chama: a conexão (ao conectar e a cada recarga) e o Principal (quando o parceiro some). Concurrency = Skip:
// se as duas pedirem ao mesmo tempo, a segunda chamada é ignorada — nada de dois parceiros. Um parceiro NOVO (o
// anterior caiu) é a mesma pessoa para a memória: ela é do personagem (a chave "Parceiro", que não muda com o nome
// próprio), não da entidade no jogo — e ele volta com o mesmo nome.
//
// Multiplayer (servidor com o ModBridge): criar e controlar o próprio companheiro exige o grupo "companion"
// (padrão da política "owner"). Sem ele, o servidor responde "sem permissão" (CapabilityMissingException); com o
// limite "maxCompanionsPerPlayer" atingido, UNAVAILABLE (ModBridgeUnavailableException). Nos dois casos: aviso no
// log e nova tentativa só daqui a 2 minutos.
//
// Tempo esgotado: logo que o mundo abre (ou com a IA carregando um modelo na placa), o jogo pode demorar mais que o
// prazo de uma chamada (10 s). O SDK avisa isso com OperationCanceledException SEM o nosso token ter sido cancelado —
// não é erro do script: vira Info e nova tentativa em instantes (o Principal chama de novo).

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
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Partner.RetryLater(TimeSpan.FromSeconds(5));
            ctx.Log.Info("o jogo demorou a responder (tempo esgotado); chamo o parceiro de novo em instantes.");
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
            Partner.UpdateOwner(owner); // o nome do dono: é por ele que a memória o reconhece (e vai no rótulo)
            var all = await ctx.Session.Companions.ListAsync(ct);
            var savedId = ctx.State.Get<string?>("parceiro", null);
            var known = PartnerMemory.RememberedName(ctx);
            // Um parceiro DESLIGADO (protocolo 1.6: vida 0, sentado e apagado) continua sendo o parceiro: nunca chama outro.
            var mine = all.Where(c => (c.Alive || Partner.IsShutDown(c)) && Partner.BelongsTo(c, owner.Id)).ToList();
            var partner = mine.FirstOrDefault(c => c.Id == savedId)
                          ?? mine.FirstOrDefault(c => known is not null && PartnerNames.Same(PartnerNames.BaseOf(c.Name), known))
                          ?? mine.FirstOrDefault(c => PartnerNames.Same(c.Name, Partner.MemoryName))
                          ?? mine.FirstOrDefault(); // outro companheiro seu: reaproveita (ganha o nome e o rótulo) — nunca acumula
            if (mine.Count > 1)
            {
                ctx.Log.Info($"há {mine.Count} companheiros seus no mundo; fico com {partner?.Id} e não chamo outro.");
            }

            if (partner is null && !await CyberpunkScenes.MayReturnAsync(ctx, ct))
            {
                Partner.RetryLater(TimeSpan.FromSeconds(1));
                return; // ainda é a cena da história
            }

            var others = all.Where(c => c.Alive && c.Id != partner?.Id).Select(c => c.Name).ToList();
            var name = PartnerNames.Settle(ctx, owner.Id, others);
            var players = await ctx.Session.Player.GetPlayersAsync(ct);
            if (partner is null)
            {
                var label = PartnerNames.Label(name, Partner.OwnerName, players.Count > 1);
                partner = await ctx.Session.Companions.SpawnAsync(name: label, variant: PartnerGame.IsCyberpunk ? CyberpunkScenes.Look(ctx) : null, ct: ct);
                var calls = ctx.State.Increment("chamados");
                ctx.Log.Info($"{name} chegou ({calls}º chamado): {partner.Describe()}");
                ctx.State.Set("parceiro", partner.Id);
                Partner.Assign(partner.Id, owner.Id, label);
                await KeepLookAsync(ctx, partner, owner.Id, all, ct); // a cor dele (opção, memória ou automática) / a aparência
                CyberpunkScenes.Returned();
                // No Cyberpunk não há chat para o !ajuda: ele se apresenta no cumprimento.
                if (!PartnerGame.IsCyberpunk)
                {
                    await PartnerTalk.SayAsync(ctx, Partner.CompanionId ?? partner.Id, $"Cheguei, eu sou {name}. Escreve !ajuda no chat pra ver o que eu sei fazer.", ct);
                }
            }
            else
            {
                ctx.Log.Info($"{name} reencontrado ({partner.Id}).");
                ctx.State.Set("parceiro", partner.Id);
                Partner.Assign(partner.Id, owner.Id, partner.Name);
                await KeepLookAsync(ctx, partner, owner.Id, all, ct); // outra cor? troca agora (vale até desligado)
                if (Partner.IsShutDown(partner))
                {
                    Partner.PowerOff();
                    ctx.Log.Info($"{name} está desligado: {PartnerPower.WakeHint}.");
                    return;
                }

                await PartnerNames.KeepLabelAsync(ctx, Partner.CompanionId ?? partner.Id, players.Count, ct); // outro rótulo? troca agora
            }
        }
        catch (ModBridgeUnavailableException ex) when (PartnerGame.IsCyberpunk)
        {
            Partner.RetryLater(TimeSpan.FromSeconds(3)); // menu aberto, cena ou carregamento: passa logo
            if (ctx.Time.Every("cyberpunkOcupado", TimeSpan.FromSeconds(60)))
            {
                ctx.Log.Info($"o jogo não deixou o parceiro chegar agora ({ex.Message}); tento de novo em instantes.");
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
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Partner.RetryLater(TimeSpan.FromSeconds(5));
            ctx.Log.Info("o jogo demorou a responder ao chamar o parceiro (tempo esgotado); tento de novo em instantes.");
        }
    }

    // A cor é do Minecraft (Compartilhado/PartnerColors.cs); no Skyrim, a aparência lembrada (params.avatars —
    // Compartilhado/Jogos/Skyrim/SkyrimActs.cs).
    private static Task KeepLookAsync(ScriptContext ctx, EntityState partner, string ownerId, IEnumerable<EntityState> all, CancellationToken ct) =>
        PartnerGame.IsMinecraft
            ? PartnerColors.KeepAsync(ctx, partner, ownerId, all, ct)
            : SkyrimActs.KeepAppearanceAsync(ctx, partner, ct);
}
