// ShootBow — ação assíncrona "atirar": arco na mão, mira no alvo (compensando a queda da flecha) e puxa ~1 s.
//
// POR QUE ASSÍNCRONA: o tiro é uma sequência no tempo — confere as flechas, seleciona o arco (se precisar), gira a mira
// até o alvo (o await só volta quando a mira chega: mira suave do protocolo 1.3), começa a puxar (UseItem segurando
// 1,1 s; o jogo segura o botão sozinho), ESPERA, re-mira no fim da puxada onde o alvo está agora — um pouco acima,
// pela queda da flecha — e espera a flecha sair.
// POR QUE Concurrency = Skip: o Principal pede um tiro a cada 0,25 s enquanto o alvo está longe; com um tiro em
// andamento, esses pedidos são ignorados. O intervalo entre tiros (1,5 s) fica com o Principal (Reflex.ShotReady).
// AS MÃOS: o tiro segura o "uso das mãos" do começo ao fim — ninguém troca de slot, come ou ergue o escudo no meio da
// puxada (o botão de "usar" é um só). Se um inimigo chega a 4 m, o Principal CANCELA o tiro (ctx.Actions.Cancel): o
// using devolve as mãos e o "equipar" põe a espada — trocar de item no meio da puxada desarma o arco sem atirar.
//
// Compensação: mira no corpo (1 m acima dos pés) + 5 cm por metro de distância (a 16 m, 0,8 m acima), no eixo
// vertical do jogo (world.query → up_axis). Argumento "alvo" (ID).

[Action(Reflex.ShootAction, Description = "Atira com o arco no alvo (argumento alvo = ID): seleciona o arco, mira compensando a queda da flecha e puxa ~1 s.", Concurrency = ActionConcurrency.Skip)]
public sealed class ShootBow : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var target = args.Get("alvo", string.Empty);
        if (string.IsNullOrEmpty(target))
        {
            ctx.Log.Info("\"atirar\" precisa do argumento \"alvo\" (ID do inimigo); os reflexos escolhem o alvo sozinhos.");
            return;
        }

        var caps = ctx.Session.Capabilities;
        if (!Reflex.HasKit(ctx) || !caps.Has(CapabilityNames.PlayerUseItem))
        {
            Reflex.WarnOnce(ctx, "atirarSemKit", "sem player.inventory/player.equip/player.use_item: não atiro com o arco.");
            return;
        }

        if (Reflex.BuilderMode)
        {
            return;
        }

        using var hands = await Reflex.TakeHandsAsync(Reflex.ShootAction, Reflex.BowDraw + TimeSpan.FromSeconds(2), ct);
        if (hands is null)
        {
            ctx.Log.Debug($"mãos ocupadas ({Reflex.HandsBusyWith ?? "outra ação"}): tiro ignorado.");
            return;
        }

        var player = ctx.Session.Player;
        var aim = caps.Has(CapabilityNames.PlayerLook);
        try
        {
            var inv = await Reflex.RefreshInventoryAsync(ctx, ct);
            if (!inv.Has(ItemKinds.Arrow))
            {
                ctx.Log.Info("sem flechas: fico na espada.");
                return;
            }

            if (!await Reflex.HoldAsync(ctx, inv, ItemKinds.Bow, ct))
            {
                ctx.Log.Info("sem arco na barra (1–9): fico na espada.");
                return;
            }

            if (aim)
            {
                await player.LookAtEntityAsync(target, ct: ct); // giro suave até o alvo (automático: 100 a 250 ms)
            }

            await player.UseItemAsync("main", Reflex.BowDraw, ct: ct); // começa a puxar; o jogo solta no fim do tempo
            await Task.Delay(Reflex.BowDraw - Reflex.BowReaimBefore, ct);
            var distance = aim ? await AimWithDropAsync(ctx, target, ct) : double.NaN;
            await Task.Delay(Reflex.BowReaimBefore + TimeSpan.FromMilliseconds(100), ct); // a flecha sai quando o botão solta

            var shots = ctx.State.Increment("flechas");
            var range = double.IsNaN(distance) ? string.Empty : $" a {distance:0.#} m";
            ctx.Log.Info($"flecha #{shots} em {target}{range}.");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"tiro em {target} falhou: {ex.Message}");
        }
        finally
        {
            Reflex.MarkShot(); // o intervalo entre tiros conta também para tentativas que falharam
        }
    }

    /// <summary>
    /// Re-mira no alvo onde ele está AGORA, um pouco acima (queda da flecha), com um giro curto. Devolve a distância
    /// (NaN se não deu para saber onde ele está).
    /// </summary>
    private static async Task<double> AimWithDropAsync(ScriptContext ctx, string target, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.NpcQuery))
        {
            return double.NaN; // fica a mira do LookAtEntity, sem compensação
        }

        var foe = await ctx.Session.Npcs.TryGetAsync(target, ct);
        var me = await ctx.Session.Player.GetLocalAsync(ct);
        if (foe?.Position is null || me.Position is null)
        {
            return double.NaN;
        }

        var distance = me.DistanceTo(foe);
        var lift = Reflex.BowAimHeight + (distance * Reflex.ArrowLiftPerMeter);
        var point = Reflex.Raised(foe.Position, lift, Reflex.UpAxis(ctx));
        await ctx.Session.Player.LookAtAsync(point, duration: Reflex.BowReaim, ct: ct);
        return distance;
    }
}
