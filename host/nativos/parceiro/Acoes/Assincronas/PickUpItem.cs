// PickUpItem — ação assíncrona "pegar-item": o parceiro pega um item do chão e FICA com ele (é o "!pegar [item]").
//
// Diferente da coleta (Acoes/Assincronas/CollectAndDeliver.cs, que pega e entrega ao dono), aqui o item é para ele:
// o jogo guarda sozinho onde fizer sentido (protocolo 1.4) — uma arma melhor que a atual vai para a mão, armadura
// melhor para o corpo, escudo para a mão secundária e o resto para a mochila. Pegar uma maçã NÃO tira a espada da mão.
// 1. traduz o item (PartnerGear.ItemIdFor: "pão" → minecraft:bread; vazio ou "espada" = o item mais próximo);
// 2. manda pegar (pick_up) e espera o jogo avisar o fim (companion.action_finished, via Partner.Expect);
// 3. relê o inventário e conta onde o item foi parar ("Peguei espada de ferro e já equipei.").
//
// Concurrency = Skip. É uma TAREFA (Partner.Errands): o cérebro não manda seguir nem coletar enquanto ela roda.
// Argumentos: "item" (apelido ou ID; vazio = o mais próximo), "raio" (m, padrão 12) e "avisar" (padrão true; false =
// não fala o "Peguei" — a IA já falou).

[Action(Partner.PickUpAction, Description = "O parceiro pega um item do chão e fica com ele (argumentos: item = apelido ou ID, vazio = o mais próximo; raio).", Concurrency = ActionConcurrency.Skip)]
public sealed class PickUpItem : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var id = Partner.CompanionId;
        if (id is null || Partner.PoweredOff)
        {
            ctx.Log.Info(id is null ? "o parceiro ainda não chegou." : "o parceiro está desligado.");
            return;
        }

        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.CompanionControl))
        {
            Partner.WarnOnce(ctx, "pegarSemControle", "sem companion.control: o parceiro não pega itens.");
            return;
        }

        var wanted = args.Get("item", string.Empty).Trim();
        var itemId = PartnerGear.ItemIdFor(wanted);
        var what = itemId is null ? "o item mais próximo" : PartnerGear.ItemName(itemId);
        var radius = Math.Clamp(args.Get("raio", Partner.CollectRadius), 1, 32);
        var withEvents = caps.Has(CapabilityNames.EventsCompanion);
        var companions = ctx.Session.Companions;

        try
        {
            using var pickUp = Partner.Expect(id, "pick_up");
            try
            {
                await companions.PickUpAsync(id, item: itemId, radius: radius, ct: ct);
            }
            catch (ModBridgeException ex) when (!Partner.IsDegraded(ex))
            {
                ctx.Log.Info($"nada para pegar ({ex.Message}).");
                await PartnerTalk.SayAsync(ctx, id, $"Não vejo {what} no chão por perto.", ct);
                return;
            }

            var picked = await PartnerClock.WaitAsync(ctx, pickUp, TimeSpan.FromSeconds(withEvents ? 20 : 6), ct);
            if (withEvents && !picked)
            {
                var reason = pickUp.Finished?.GetString("reason");
                ctx.Log.Info($"o parceiro não pegou {what} ({reason ?? "sem aviso do jogo"}).");
                await PartnerTalk.SayAsync(ctx, id, reason == "no_item_in_radius" ? $"Não vejo {what} no chão por perto." : $"Não consegui pegar {what}.", ct);
                return;
            }

            var got = pickUp.Finished?.GetString("item") ?? itemId;
            var name = got is null ? "o item" : PartnerGear.ItemName(got);
            var gear = await PartnerGear.RefreshAsync(ctx, id, ct);
            var place = gear is null || got is null ? "na mochila" : WhereIs(gear, got);
            var taken = ctx.State.Increment("pegos");
            ctx.Log.Info($"o parceiro pegou {name} ({place}; {taken}º nesta execução).");
            if (args.Get("avisar", true))
            {
                await PartnerTalk.SayAsync(ctx, id, place == "na mochila" ? $"Peguei {name} e guardei na mochila." : $"Peguei {name} e já equipei ({place}).", ct);
            }
        }
        catch (ModBridgeException ex) when (Partner.IsDegraded(ex))
        {
            Partner.WarnOnce(ctx, "pegarRecusado", $"o jogo não deixou o parceiro pegar itens ({ex.Message}).");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"\"pegar\" interrompido: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Info("o jogo demorou a responder ao pegar o item (tempo esgotado).");
        }
        finally
        {
            Partner.RequestFollow();
        }
    }

    // Onde o item está agora: na mão, na outra mão, vestido ou na mochila.
    private static string WhereIs(InventoryState gear, string item)
    {
        static bool Same(InventoryItem? slot, string id) =>
            slot is { IsEmpty: false } && string.Equals(slot.Id, id, StringComparison.OrdinalIgnoreCase);

        if (Same(gear.MainHand, item))
        {
            return "na mão";
        }

        if (Same(gear.OffHand, item))
        {
            return "na outra mão";
        }

        return gear.Armor.Any(a => Same(a, item)) ? "vestindo" : "na mochila";
    }
}
