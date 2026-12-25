// EatFood — ação assíncrona "comer": pega a comida da barra, segura o botão de usar e volta ao slot de antes.
//
// POR QUE ASSÍNCRONA: comer leva tempo — no Minecraft, 1,6 s segurando o botão (seguramos 1,8 s de folga) — e é uma
// sequência: ler o inventário, selecionar o slot da comida, segurar "usar", ESPERAR, voltar ao slot anterior e
// conferir a fome.
// POR QUE Concurrency = Skip: o Principal confere a fome e a vida a cada segundo; enquanto o jogador está comendo (ou
// na pausa curta depois), os pedidos repetidos são simplesmente ignorados.
// AS MÃOS: a refeição segura o "uso das mãos" do começo até voltar ao slot de antes — ninguém golpeia, atira ou troca
// de item com a comida na mão. Se um inimigo chega a 4 m, o Principal CANCELA a refeição (ctx.Actions.Cancel): o
// finally volta ao slot anterior (com um token próprio, porque o da ação já foi cancelado) e o using devolve as mãos.
//
// De onde vem a comida (com player.inventory + player.equip): a mão principal, se já for comida; senão o primeiro slot
// da barra (1–9) com comida; senão a mão secundária. Sem essas capacidades (jogo antigo, outro jogo), come o que
// estiver na mão secundária, como antes, com uma pausa maior depois (sem saber a fome, espera a vida subir).
// Argumentos opcionais: "segurarMs" (padrão 1800) e, sem inventário, "mao" ("off" = secundária, padrão; "main").

[Action(Reflex.EatAction, Description = "Come: comida da barra, segura usar ~1,8 s e volta ao slot anterior; sem player.equip, come o que estiver na mão secundária (argumentos segurarMs, mao).", Concurrency = ActionConcurrency.Skip)]
public sealed class EatFood : IAsyncAction
{
    private static readonly TimeSpan MealPause = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan BlindRest = TimeSpan.FromSeconds(8);

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerUseItem))
        {
            Reflex.WarnOnce(ctx, "player.use_item", "sem player.use_item: não consigo comer.");
            return;
        }

        var hold = TimeSpan.FromMilliseconds(Math.Clamp(args.Get("segurarMs", Reflex.EatHold.TotalMilliseconds), 200, 5000));
        if (Reflex.HasKit(ctx))
        {
            if (await EatFromHotbarAsync(ctx, hold, ct))
            {
                await Task.Delay(MealPause, ct); // a fome do jogo chega um pouco depois; não come duas vezes seguidas
            }

            return;
        }

        if (await EatFromHandAsync(ctx, args, hold, ct))
        {
            await Task.Delay(BlindRest, ct); // sem saber a fome: a próxima refeição só depois de a vida ter chance de subir
        }
    }

    /// <summary>Com inventário: seleciona a comida, segura "usar", volta ao slot anterior. Falso se não comeu.</summary>
    private static async Task<bool> EatFromHotbarAsync(ScriptContext ctx, TimeSpan hold, CancellationToken ct)
    {
        using var hands = await Reflex.TakeHandsAsync(Reflex.EatAction, hold + TimeSpan.FromSeconds(2), ct);
        if (hands is null)
        {
            ctx.Log.Debug($"mãos ocupadas ({Reflex.HandsBusyWith ?? "outra ação"}): como depois.");
            return false;
        }

        int? back = null; // slot para voltar depois de comer (nulo = não trocou)
        try
        {
            var inv = await Reflex.RefreshInventoryAsync(ctx, ct);
            var before = inv.Food;
            string hand;
            InventoryItem food;
            if (inv.MainHand is { } main && main.Is(ItemKinds.Food))
            {
                (hand, food) = ("main", main);
            }
            else if (inv.FindInHotbar(ItemKinds.Food) is { } inBar)
            {
                back = inv.SelectedSlot;
                await Reflex.SwitchToSlotAsync(ctx, inBar.Slot, ct);
                (hand, food) = ("main", inBar);
            }
            else if (inv.OffHand is { } off && off.Is(ItemKinds.Food))
            {
                (hand, food) = ("off", off);
            }
            else
            {
                Reflex.WarnOnce(ctx, "semComida", "sem comida na barra (1–9) nem na mão secundária: não tenho o que comer.");
                return false;
            }

            await ctx.Session.Player.UseItemAsync(hand, hold, ct: ct);
            await Task.Delay(hold + TimeSpan.FromMilliseconds(200), ct);
            if (back is int slot)
            {
                await Reflex.SwitchToSlotAsync(ctx, slot, ct); // de volta à arma (ou ao que estava na mão)
                back = null;
            }

            var after = await Reflex.RefreshInventoryAsync(ctx, ct);
            var meals = ctx.State.Increment("refeicoes");
            var hunger = after.HasHunger ? $": fome {before:0} → {after.Food:0} de {after.MaxFood:0}" : string.Empty;
            ctx.Log.Info($"comi {Reflex.Describe(food)} ({meals}ª refeição){hunger}.");
            return true;
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"não deu para comer: {ex.Message}");
            return false;
        }
        finally
        {
            if (back is int slot)
            {
                await Reflex.RestoreSlotAsync(ctx, slot); // cancelada ou falhou no meio: volta mesmo assim
            }
        }
    }

    /// <summary>Sem inventário: come o que estiver na mão pedida (secundária por padrão), como antes.</summary>
    private static async Task<bool> EatFromHandAsync(ScriptContext ctx, ActionArgs args, TimeSpan hold, CancellationToken ct)
    {
        var hand = args.Get("mao", "off");
        if (hand != "main" && hand != "off")
        {
            hand = "off";
        }

        using var hands = await Reflex.TakeHandsAsync(Reflex.EatAction, hold + TimeSpan.FromSeconds(1), ct);
        if (hands is null)
        {
            ctx.Log.Debug($"mãos ocupadas ({Reflex.HandsBusyWith ?? "outra ação"}): como depois.");
            return false;
        }

        var before = Reflex.LastHealth;
        try
        {
            await ctx.Session.Player.UseItemAsync(hand, hold, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"não deu para comer: {ex.Message}");
            return false;
        }

        await Task.Delay(hold + TimeSpan.FromMilliseconds(200), ct);
        var meals = ctx.State.Increment("refeicoes");
        var handName = hand == "off" ? "secundária" : "principal";
        ctx.Log.Info($"comi com a mão {handName} ({meals}ª refeição); vida antes: {before:P0}. "
                     + "No Minecraft a vida volta aos poucos com a fome cheia.");
        return true;
    }
}
