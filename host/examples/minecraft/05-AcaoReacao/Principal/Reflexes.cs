// Reflexes — ação principal: o laço de ação e reação do protagonista.
//
// Cada reflexo roda no seu ritmo (ctx.Time.Every), sem nunca segurar o tick por muito tempo:
// - a cada 1 s, INVENTÁRIO: lê a barra 1–9, as duas mãos e a fome (player.inventory; quem troca de item lê de novo
//   na hora). Depois de sentir os inimigos, decide se é hora de COMER (ação assíncrona "comer"):
//     fome ≤ 14 de 20, nenhum hostil a 16 m e sem levar dano há 5 s — ou vida abaixo de 40 % (com a fome não cheia)
//     e ninguém a menos de 8 m;
// - a cada 250 ms, SENTIR e DEFENDER: lê a vida e os hostis até 16 m (20 m à noite) e decide pela distância do mais
//   próximo:
//     no primeiro combate, escudo ainda na barra → "equipar" leva o escudo para a mão secundária e põe a espada;
//     atirador puxando o arco contra mim (ninguém a 4 m) → escudo virado para ele ("erguer-escudo");
//     ≥ 8 m, com arco e flechas → arco na mão ("equipar") e um tiro a cada 1,5 s ("atirar");
//     4 a 8 m                   → espada na mão e um passo curto na direção dele, renovado a cada 250 ms;
//     ≤ 4 m                     → espada + escudo: golpe quando a recarga deixa ("atacar", que ergue o escudo
//                                 enquanto a espada recarrega) e o companheiro no mesmo alvo ("chamar-reforco").
//   AS MÃOS (Reflex.HandsBusyWith): se alguém está com elas (golpe recarregando, tiro, refeição, escudo erguido),
//   espera — e, com um inimigo a 4 m, CANCELA a refeição ou o tiro (ctx.Actions.Cancel) para lutar. A troca de item
//   ("equipar", Replace) é a exceção: pode mudar de ideia no meio (pediu o arco, o inimigo chegou: espada);
// - a cada 5 s, NOITE: lê a hora (world.query). Anoiteceu: com world.time, anuncia no chat que dá para pular a noite
//   ("!amanhecer"); sem world.time (ex.: servidor sem essa permissão), só reage ao escuro — raio de defesa maior e
//   companheiro colado;
// - a cada 15 s, COMPANHEIRO: procura um companheiro do jogador (criado por outro projeto, como o 04-SegundoPlayer).
// O modo construtor (chat "!construir") pausa o combate: só observa — e só come se a vida estiver baixa (a barra é
// sua enquanto constrói).
// Sem player.inventory/player.equip (jogo antigo, outro jogo): o combate de antes — golpe com o que estiver na mão a
// até 4 m e de olho em quem chega; come pela mão secundária só com a vida baixa.
//
// Por que síncrona × assíncrona (resumo; detalhes em cada ação):
//   atacar, chamar-reforco, modo-construtor → SÍNCRONAS: decidem e disparam na hora, dentro deste tick;
//   equipar, atirar, erguer-escudo, esquivar, comer, anunciar → ASSÍNCRONAS: sequências que levam tempo (trocar de
//   slot e conferir, puxar o arco, segurar um botão, esperar).

public sealed class Reflexes : ModScript
{
    private static readonly TimeSpan SenseEvery = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan InventoryEvery = TimeSpan.FromSeconds(1);

    public override async Task OnStart(ScriptContext ctx)
    {
        Reflex.BuilderMode = ctx.State.Get("construtor", false);
        if (Reflex.BuilderMode)
        {
            ctx.Log.Info($"o modo construtor continua LIGADO (diga {Reflex.BuilderCommand} no chat para desligar).");
        }

        await FindPlayerAsync(ctx);
        ctx.Log.Info($"reflexos prontos. No chat: {Reflex.BuilderCommand} (pausa o combate), {Reflex.DawnCommand} (pula a noite), {Reflex.StatusCommand}.");
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        ctx.State.Set("construtor", Reflex.BuilderMode); // cópia durável: sobrevive ao hot reload

        if (Reflex.PlayerId is null)
        {
            if (ctx.Time.Every("procurarJogador", TimeSpan.FromSeconds(3)))
            {
                await FindPlayerAsync(ctx);
            }

            return;
        }

        var inventoryTurn = ctx.Time.Every("inventario", InventoryEvery);
        if (inventoryTurn)
        {
            await GuardedAsync(ctx, "inventário", () => ReadInventoryAsync(ctx));
        }

        if (ctx.Time.Every("sentir", SenseEvery))
        {
            await GuardedAsync(ctx, "defesa", () => SenseAndDefendAsync(ctx));
        }

        if (inventoryTurn)
        {
            CheckFood(ctx); // depois de sentir: a decisão de comer usa a ameaça mais próxima atualizada
        }

        if (ctx.Time.Every("noite", TimeSpan.FromSeconds(5)))
        {
            await GuardedAsync(ctx, "rotina noturna", () => NightWatchAsync(ctx));
        }

        if (ctx.Time.Every("companheiro", TimeSpan.FromSeconds(15)))
        {
            await GuardedAsync(ctx, "companheiro", () => FindCompanionAsync(ctx));
        }
    }

    private static async Task ReadInventoryAsync(ScriptContext ctx)
    {
        if (!Reflex.HasKit(ctx))
        {
            Reflex.Inventory = null; // jogo antigo ou outro jogo: combate de antes (o ReflexLink já avisou)
            return;
        }

        try
        {
            await Reflex.RefreshInventoryAsync(ctx, ctx.CancellationToken);
        }
        catch (ModBridgeException)
        {
            Reflex.Inventory = null; // sem leitura: luta como antes até a próxima
            throw;
        }
    }

    private static async Task SenseAndDefendAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.PlayerQuery))
        {
            Reflex.WarnOnce(ctx, "player.query", "sem player.query: não sei minha vida nem onde estou — sem defesa automática.");
            return;
        }

        var ct = ctx.CancellationToken;
        var me = await ctx.Session.Player.GetLocalAsync(ct);
        Reflex.LastHealth = me.MaxHealth > 0 ? me.HealthFraction : 1.0;

        if (!caps.Has(CapabilityNames.NpcQuery) || me.Position is null)
        {
            Reflex.WarnOnce(ctx, "npc.query", "sem npc.query: não enxergo inimigos — sem defesa automática (a esquiva ao levar dano continua).");
            Reflex.NearestThreat = double.PositiveInfinity;
            return;
        }

        // Enxerga até o maior dos raios (o de comer em paz pode ser maior que o de briga), mas só enfrenta até o da briga.
        var guard = Reflex.IsNight ? Reflex.NightGuardRadius : Reflex.GuardRadius;
        var npcs = await ctx.Session.Npcs.ListAsync(near: me.Position, radius: Math.Max(guard, Reflex.SafeToEatRadius), ct: ct);
        var attacker = Reflex.RecentAttacker(TimeSpan.FromSeconds(8));
        var hostiles = npcs
            .Where(n => n.Alive && (n.IsHostile || n.Id == attacker))
            .OrderBy(n => n.DistanceTo(me))
            .ToList();
        var nearest = hostiles.FirstOrDefault();
        var distance = nearest is null ? double.PositiveInfinity : nearest.DistanceTo(me);
        Reflex.NearestThreat = distance;
        if (nearest is null || distance > guard || Reflex.BuilderMode)
        {
            return; // nada por perto, ou modo construtor (só observa)
        }

        if (!HandsFree(ctx, distance))
        {
            return; // alguém está com as mãos: decide de novo daqui a 250 ms
        }

        if (Reflex.HasKit(ctx) && Reflex.Inventory is { } inv)
        {
            Fight(ctx, me, nearest, distance, hostiles, inv);
        }
        else
        {
            FightLikeBefore(ctx, nearest, distance);
        }
    }

    /// <summary>
    /// As mãos estão livres para decidir? Se alguém está com elas, espera — mas um inimigo a 4 m cancela a refeição
    /// ou o tiro: golpear vem primeiro (o using/finally dessas ações devolve as mãos e o slot). A troca de item
    /// ("equipar") não bloqueia a decisão: ela é Replace e pode mudar de ideia no meio.
    /// </summary>
    private static bool HandsFree(ScriptContext ctx, double distance)
    {
        var busy = Reflex.HandsBusyWith;
        if (busy is null || busy == Reflex.EquipAction)
        {
            return true;
        }

        if (distance <= Reflex.MeleeRange && (busy == Reflex.EatAction || busy == Reflex.ShootAction))
        {
            ctx.Actions.Cancel(busy); // quem está com as mãos é a própria ação (o nome dela)
            if (ctx.Time.Every("largar", TimeSpan.FromSeconds(1)))
            {
                var what = busy == Reflex.EatAction ? "parei de comer" : "larguei o arco";
                ctx.Log.Info($"inimigo a {distance:0.0} m: {what} para lutar.");
            }
        }

        return false;
    }

    /// <summary>Combate com o inventário (protocolo 1.3): arma pela distância, escudo, aproximação.</summary>
    private static void Fight(ScriptContext ctx, EntityState me, EntityState foe, double distance, List<EntityState> hostiles, InventoryState inv)
    {
        // Primeiro combate com o escudo na barra: "equipar" leva o escudo para a mão secundária e põe a espada.
        if (Reflex.ShieldSetupPending(inv))
        {
            Wield(ctx, Reflex.Sword);
            return;
        }

        // Atirador puxando o arco contra mim e ninguém colado: escudo virado para ele.
        if (distance > Reflex.MeleeRange && Reflex.CanBlock(ctx)
            && hostiles.FirstOrDefault(h => Reflex.IsAimingAt(h, me.Id)) is { } archer)
        {
            ctx.Actions.Run(Reflex.ShieldAction, ActionArgs.Of(("alvo", archer.Id))); // assíncrona, Skip
            return;
        }

        // Longe (≥ 8 m) com arco e flechas: arco.
        if (distance >= Reflex.BowRange && Reflex.CanShoot(ctx, inv))
        {
            if (!Reflex.IsHolding(inv, ItemKinds.Bow))
            {
                Wield(ctx, Reflex.Bow);
            }
            else if (Reflex.ShotReady)
            {
                Engage(ctx, Reflex.ShootAction, foe); // assíncrona: começa em segundo plano; Skip ignora os repetidos
            }
            else
            {
                KeepAnEye(ctx, foe); // esperando o intervalo entre tiros
            }

            return;
        }

        // Mais perto (ou longe sem arco): espada na mão.
        if (inv.FindInHotbar(ItemKinds.Sword) is not null && !Reflex.IsHolding(inv, ItemKinds.Sword))
        {
            Wield(ctx, Reflex.Sword);
            return;
        }

        if (distance > Reflex.MeleeRange)
        {
            if (distance < Reflex.BowRange)
            {
                Approach(ctx, foe); // 4 a 8 m: chega mais perto
            }
            else
            {
                KeepAnEye(ctx, foe); // longe e sem arco (ou sem flechas): só de olho
            }

            return;
        }

        // Até 4 m: golpe quando a recarga deixa; o escudo sobe entre um golpe e outro (na própria ação "atacar").
        if (Reflex.StrikeReady)
        {
            Engage(ctx, Reflex.StrikeAction, foe);
        }
    }

    /// <summary>Sem inventário (jogo antigo, outro jogo): golpe no alcance com o que estiver na mão, de olho em quem chega.</summary>
    private static void FightLikeBefore(ScriptContext ctx, EntityState foe, double distance)
    {
        if (distance > Reflex.MeleeRange)
        {
            KeepAnEye(ctx, foe);
            return;
        }

        if (Reflex.StrikeReady) // recarregando, espera: bater antes da hora tira quase nada no Minecraft
        {
            Engage(ctx, Reflex.StrikeAction, foe);
        }
    }

    /// <summary>Golpe ou tiro no alvo — e, se houver companheiro, ele ataca o MESMO alvo.</summary>
    private static void Engage(ScriptContext ctx, string action, EntityState foe)
    {
        var target = ActionArgs.Of(("alvo", foe.Id));
        ctx.Actions.Run(action, target); // atacar: síncrona, sai agora; atirar: assíncrona, começa em segundo plano
        if (Reflex.CompanionId is not null)
        {
            ctx.Actions.Run(Reflex.BackupAction, target); // síncrona: o companheiro ataca o MESMO alvo
        }
    }

    /// <summary>Pede a arma (ação assíncrona "equipar", Replace) — a menos que ela já esteja a caminho da mão.</summary>
    private static void Wield(ScriptContext ctx, string weapon)
    {
        if (Reflex.Equipping == weapon)
        {
            return; // já trocando para ela: pedir de novo só recomeçaria a troca (Replace)
        }

        ctx.Actions.Run(Reflex.EquipAction, ActionArgs.Of(("arma", weapon)));
    }

    /// <summary>De olho em quem se aproxima (no máximo a cada 0,7 s; sem segurar o tick esperando a mira).</summary>
    private static void KeepAnEye(ScriptContext ctx, EntityState foe)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerLook) || !ctx.Time.Every("deOlho", TimeSpan.FromMilliseconds(700)))
        {
            return;
        }

        var id = foe.Id;
        var ct = ctx.CancellationToken;
        ctx.Fire(() => Reflex.WatchAsync(ctx, id, ct), "de olho");
    }

    /// <summary>Passo curto na direção do alvo (renovado a cada sentir). No meio de uma esquiva, não anda.</summary>
    private static void Approach(ScriptContext ctx, EntityState foe)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerMovement) || ctx.Actions.IsRunning(Reflex.DodgeAction))
        {
            KeepAnEye(ctx, foe);
            return;
        }

        var id = foe.Id;
        var ct = ctx.CancellationToken;
        ctx.Fire(() => Reflex.ApproachAsync(ctx, id, ct), "aproximar");
    }

    private static void CheckFood(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerUseItem))
        {
            Reflex.WarnOnce(ctx, "player.use_item", "sem player.use_item: não consigo comer, atirar com o arco nem erguer o escudo.");
            return;
        }

        if (ctx.Actions.IsRunning(Reflex.EatAction) || Reflex.HandsBusyWith is not null)
        {
            return; // comendo (ou na pausa depois), ou as mãos estão ocupadas: vê de novo daqui a 1 s
        }

        var inv = Reflex.HasKit(ctx) ? Reflex.Inventory : null;
        var reason = WhyEat(inv);
        if (reason is null)
        {
            return;
        }

        if (inv is not null && !Reflex.HasFoodAtHand(inv))
        {
            Reflex.WarnOnce(ctx, "semComida", $"{reason}, mas não há comida na barra (1–9) nem na mão secundária.");
            return;
        }

        ctx.Log.Info($"hora de comer: {reason}.");
        ctx.Actions.Run(Reflex.EatAction); // assíncrona: começa em segundo plano; Skip ignora pedidos repetidos
    }

    /// <summary>Por que comer agora (texto para o log), ou nulo se não é hora.</summary>
    private static string? WhyEat(InventoryState? inv)
    {
        if (inv is not null && Reflex.IsHungry(inv) && !Reflex.BuilderMode && Reflex.IsCalm)
        {
            return $"fome {inv.Food:0} de {inv.MaxFood:0}, nenhum hostil a {Reflex.SafeToEatRadius:0} m e sem dano há "
                   + $"{Reflex.CalmAfterHit.TotalSeconds:0} s";
        }

        var health = Reflex.LastHealth;
        var full = inv is { HasHunger: true } && inv.Food >= inv.MaxFood; // fome cheia: o jogo não deixa comer
        if (health < Reflex.LowHealth && !full && Reflex.NearestThreat > Reflex.LowHealthEatRadius)
        {
            return $"vida em {health:P0} e ninguém a menos de {Reflex.LowHealthEatRadius:0} m";
        }

        return null; // vida boa e sem fome — ou no meio da briga, quando parar para comer é pior
    }

    private static async Task NightWatchAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.WorldQuery))
        {
            Reflex.WarnOnce(ctx, "world.query", "sem world.query: não sei se é dia ou noite — sem rotina noturna.");
            return;
        }

        var world = await ctx.Session.World.GetAsync(ct: ctx.CancellationToken);
        var night = Reflex.IsNightTime(world.TimeOfDayMs, world.DayLengthMs);
        if (night == Reflex.IsNight)
        {
            return;
        }

        Reflex.IsNight = night;
        if (!night)
        {
            ctx.Log.Info("amanheceu: rotina normal (raio de defesa padrão).");
            return;
        }

        var nights = ctx.State.Increment("noites");
        if (caps.Has(CapabilityNames.WorldTime))
        {
            var message = $"[ModBridge] Anoiteceu (noite {nights}). Digite {Reflex.DawnCommand} para pular a noite.";
            ctx.Actions.Run(Reflex.AnnounceAction, ActionArgs.Of(("mensagem", message)));
        }
        else
        {
            ctx.Log.Info($"anoiteceu (noite {nights}) e não posso mudar a hora (sem world.time): mais atenção — raio de defesa "
                         + $"de {Reflex.NightGuardRadius:0} m e companheiro colado.");
        }

        var companionId = Reflex.CompanionId;
        if (companionId is not null && caps.Has(CapabilityNames.CompanionControl))
        {
            await Reflex.CompanionStayCloseAsync(ctx, companionId, ctx.CancellationToken);
        }
    }

    private static async Task FindCompanionAsync(ScriptContext ctx)
    {
        var playerId = Reflex.PlayerId;
        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionSpawn) || playerId is null)
        {
            Reflex.CompanionId = null;
            return;
        }

        var all = await ctx.Session.Companions.ListAsync(ctx.CancellationToken);
        var mine = all.FirstOrDefault(c => c.Alive && Reflex.BelongsTo(c, playerId));
        var previous = Reflex.CompanionId;
        Reflex.CompanionId = mine?.Id;
        if (mine is not null && mine.Id != previous)
        {
            ctx.Log.Info($"companheiro por perto: {mine.Name} ({mine.Id}) — ele vai ajudar nas brigas.");
        }
        else if (mine is null && previous is not null)
        {
            ctx.Log.Info("o companheiro não está mais por aqui.");
        }
    }

    private static async Task FindPlayerAsync(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            Reflex.WarnOnce(ctx, "semJogador", "sem player.query: os reflexos dependem de saber quem é o jogador. No Minecraft, isso vem "
                                               + "do lado servidor ou do relé (servidor com o ModBridge).");
            return;
        }

        try
        {
            var me = await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken);
            Reflex.PlayerId = me.Id;
            ctx.Log.Info($"protagonista: {me.Describe()}");
        }
        catch (ModBridgeException ex)
        {
            if (ctx.Time.Every("avisoJogador", TimeSpan.FromSeconds(30)))
            {
                ctx.Log.Warn($"ainda sem jogador no mundo ({ex.Message}).");
            }
        }
    }

    /// <summary>Roda um passo do laço; um "não" do jogo vira aviso (uma vez, se for falta de permissão), nunca erro.</summary>
    private static async Task GuardedAsync(ScriptContext ctx, string what, Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (ModBridgeException ex) when (Reflex.IsDegraded(ex))
        {
            Reflex.WarnOnce(ctx, what + ":" + ex.GetType().Name, $"{what}: o jogo não deixa agora ({ex.Message}); sigo sem isso.");
        }
        catch (ModBridgeException ex)
        {
            if (ctx.Time.Every("erro:" + what, TimeSpan.FromSeconds(30)))
            {
                ctx.Log.Warn($"{what}: {ex.Message}");
            }
        }
    }
}
