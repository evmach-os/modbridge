// Equip — ação assíncrona "equipar": põe a arma pedida na mão (espada ou arco) e, no primeiro combate, leva o escudo
// da barra para a mão secundária.
//
// POR QUE ASSÍNCRONA: trocar de item é uma conversa com o jogo em vários passos — ler o inventário, selecionar o slot
// do escudo, trocar as mãos (tecla F), ESPERAR o jogo concluir a troca (no Minecraft quem troca é o servidor; o
// inventário do cliente chega depois), conferir e voltar para a espada. Nada disso cabe num tick.
// POR QUE Concurrency = Replace: vale o pedido mais NOVO. O Principal pede o arco com o inimigo a 9 m; se no meio da
// troca ele chega a 5 m, o pedido da espada cancela o do arco (o token) e começa na hora. Skip ficaria com a arma
// errada; Queue trocaria duas vezes à toa. (O Principal não repete o pedido da MESMA arma enquanto ela está a
// caminho — Reflex.Equipping — senão cada repetição recomeçaria a troca.)
// AS MÃOS: enquanto troca, a ação segura o "uso das mãos" — ninguém come, atira ou ergue o escudo com o slot mudando.
// Por ser assíncrona, pode ESPERAR um pouco as mãos ficarem livres (até 0,4 s); se não ficarem, desiste e o Principal
// pede de novo. O using devolve as mãos no fim, também quando é cancelada (Replace, modo construtor).
//
// Argumento "arma": "espada" (padrão) ou "arco". Precisa de player.inventory + player.equip (protocolo 1.3).

[Action(Reflex.EquipAction, Description = "Põe a arma na mão (argumento arma = espada|arco); no primeiro combate, leva o escudo da barra para a mão secundária.", Concurrency = ActionConcurrency.Replace)]
public sealed class Equip : IAsyncAction
{
    private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(3);

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        if (!Reflex.HasKit(ctx))
        {
            Reflex.WarnOnce(ctx, "equiparSemKit", "sem player.inventory/player.equip: não troco de item — luto com o que estiver na mão.");
            return;
        }

        var weapon = args.Get("arma", Reflex.Sword) == Reflex.Bow ? Reflex.Bow : Reflex.Sword;
        Reflex.Equipping = weapon;
        try
        {
            using var hands = await Reflex.TakeHandsAsync(Reflex.EquipAction, MaxTime, ct);
            if (hands is null)
            {
                ctx.Log.Debug($"mãos ocupadas ({Reflex.HandsBusyWith ?? "outra ação"}): troco de arma depois.");
                return;
            }

            var inv = await Reflex.RefreshInventoryAsync(ctx, ct);
            if (Reflex.ShieldSetupPending(inv))
            {
                inv = await MoveShieldToOffHandAsync(ctx, inv, ct);
            }

            var kind = Reflex.KindOf(weapon);
            if (Reflex.IsHolding(inv, kind))
            {
                return; // já na mão
            }

            if (inv.FindInHotbar(kind) is not { } item)
            {
                Reflex.WarnOnce(ctx, "semArma:" + weapon, $"sem {weapon} na barra (1–9): fico com {Reflex.Describe(inv.MainHand)} na mão.");
                return;
            }

            var after = await Reflex.SwitchToSlotAsync(ctx, item.Slot, ct);
            var swaps = ctx.State.Increment("trocas");
            ctx.Log.Info($"na mão: {Reflex.Describe(after.MainHand)} (slot {item.Slot + 1}; {swaps}ª troca).");
        }
        catch (ModBridgeException ex)
        {
            Reflex.WarnOnce(ctx, "equipar:" + ex.GetType().Name, $"não deu para trocar de item ({ex.Message}).");
        }
        finally
        {
            Reflex.DoneEquipping(weapon); // só limpa se ninguém pediu outra arma no meio
        }
    }

    /// <summary>
    /// Primeiro combate: escudo da barra para a mão secundária — seleciona o slot dele e troca as mãos (tecla F). O que
    /// estava na secundária vai para aquele slot. Uma tentativa por sessão (Reflex.ShieldSetupDone).
    /// </summary>
    private static async Task<InventoryState> MoveShieldToOffHandAsync(ScriptContext ctx, InventoryState inv, CancellationToken ct)
    {
        var shield = inv.FindInHotbar(ItemKinds.Shield)!;
        var offBefore = inv.OffHand;
        Reflex.ShieldSetupDone = true;

        await Reflex.SwitchToSlotAsync(ctx, shield.Slot, ct);
        await ctx.Session.Player.SwapHandsAsync(ct: ct);
        await Task.Delay(Reflex.SwapSettle, ct); // a troca é feita pelo servidor: espera o inventário chegar
        var after = await Reflex.RefreshInventoryAsync(ctx, ct);
        if (after.OffHand is { } off && off.Is(ItemKinds.Shield))
        {
            var moved = offBefore is null || offBefore.IsEmpty
                ? "a mão secundária estava vazia"
                : $"{Reflex.Describe(offBefore)}, que estava na secundária, foi para o slot {shield.Slot + 1}";
            ctx.Log.Info($"primeiro combate: escudo na mão secundária — {moved}.");
        }
        else
        {
            ctx.Log.Warn($"troquei as mãos, mas o escudo não apareceu na secundária (lá está: {Reflex.Describe(after.OffHand)}); "
                         + "sigo sem escudo.");
        }

        return after;
    }
}
