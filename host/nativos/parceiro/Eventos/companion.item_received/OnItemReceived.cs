// OnItemReceived — ação de evento "companion.item_received" (protocolo 1.4): alguém DEU um item ao parceiro.
//
// Dois jeitos de dar, no Minecraft: agachado (Shift) + clique direito nele COM o item na mão (source = "click"), ou
// jogar o item (Q) perto dele (source = "thrown") — ele pega sozinho. O jogo já guardou o item onde faz sentido: a
// melhor arma na mão principal, escudo na mão secundária, armadura no corpo se for melhor; o resto na mochila.
// e.SourceId = quem deu, e.TargetId = o parceiro; data "item" (ID), "count", "from" (quem deu), "source", "slot"
// ("main", "off", "head", "chest", "legs", "feet" ou "backpack") e "equipped".
// 1. agradece pelo que ganhou ("Espada de ferro na mão! Agora sim eu te defendo, Pedro.");
// 2. guarda na MEMÓRIA do mundo: a afinidade com quem deu sobe (comida e equipamento +0,10, flor +0,05, outra coisa
//    +0,03, com a nota "me deu ...") e vira lembrança ("Pedro me deu espada de ferro e equipei (na mão).");
// 3. relê o inventário: o fato "equipamento" da memória acompanha, e o cérebro passa a defender o dono se agora ele
//    tem uma arma.
// Um item que ele PEGOU do chão numa coleta ou num "!pegar" (o jogo pode avisar como "thrown") não é presente: só relê.

[OnEvent("companion.item_received")]
public sealed class OnItemReceived : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        var item = e.GetString("item");
        if (id is null || e.TargetId != id || string.IsNullOrEmpty(item))
        {
            return; // outro companheiro (de outro jogador, ou de outro projeto)
        }

        var ct = ctx.CancellationToken;
        var source = e.GetString("source") ?? "click";
        var collecting = ctx.Actions.IsRunning(Partner.CollectAction) || Partner.Errands.Any(ctx.Actions.IsRunning);
        if (source != "click" && collecting)
        {
            ctx.Log.Debug($"o parceiro pegou {PartnerGear.ItemName(item)} numa tarefa (não é presente).");
            await PartnerGear.RefreshAsync(ctx, id, ct);
            return;
        }

        var count = (int)Math.Max(1, e.GetLong("count") ?? 1);
        var slot = e.GetString("slot") ?? "backpack";
        var equipped = e.GetBool("equipped") == true;
        var fromId = string.IsNullOrEmpty(e.SourceId) ? e.GetString("from") : e.SourceId;
        var who = await GiverNameAsync(ctx, fromId);

        var line = PartnerMemory.Received(ctx, who, item, count, slot, equipped);
        var gear = await PartnerGear.RefreshAsync(ctx, id, ct);
        var gifts = ctx.State.Increment("presentes");
        var relation = who is null ? string.Empty : $", afinidade {PartnerMemory.World(ctx).About(who).Affinity:+0.00;-0.00;0}";
        ctx.Log.Info($"{who ?? "alguém"} deu {count}× {PartnerGear.ItemName(item)} ao parceiro ({source}) → {PartnerGear.SlotName(slot)}"
                     + $"{(equipped ? ", equipado" : string.Empty)}{relation} ({gifts}º presente nesta execução)."
                     + (gear is null ? string.Empty : $" Agora: {PartnerGear.Describe(gear)}."));
        await PartnerTalk.AnimateAsync(ctx, id, "celebrate", TimeSpan.FromSeconds(2), ct);
        await PartnerTalk.SayAsync(ctx, id, line, ct, PartnerMood.Glad);
    }

    /// <summary>Nome de quem deu: do cache do cérebro, o dono, ou perguntando ao jogo. Nulo = não se sabe.</summary>
    private static async Task<string?> GiverNameAsync(ScriptContext ctx, string? playerId)
    {
        if (string.IsNullOrEmpty(playerId))
        {
            return null;
        }

        if (Partner.NameOf(playerId) is { } known)
        {
            return known;
        }

        if (playerId == Partner.OwnerId && Partner.OwnerName is { } owner)
        {
            return owner;
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            return playerId;
        }

        try
        {
            var players = await ctx.Session.Player.GetPlayersAsync(ctx.CancellationToken);
            if (players.FirstOrDefault(p => p.Id == playerId) is { } player)
            {
                var name = Partner.PlayerName(player);
                Partner.RememberName(playerId, name);
                return name;
            }
        }
        catch (Exception ex) when (ex is ModBridgeException || (ex is OperationCanceledException && !ctx.CancellationToken.IsCancellationRequested))
        {
            // sem acesso agora (ou o jogo demorou): fica o ID
        }

        return playerId;
    }
}
