// HeroCombat — as AÇÕES do reflexo de combate do jogador (nível 1), os IMPACTOS (o que é bom ou ruim) e o BOM SENSO.
//
// São os reflexos do 05 simples ("Ação e reação") promovidos a reflexo que APRENDE: lá, regras fixas pela distância;
// aqui, as mesmas rotinas viram AÇÕES e quem escolhe são os pesos aprendidos (e o motor, no nível 2):
//   atacar   — espada na mão (se tiver), passo curto até o alvo se estiver a 3–6 m, golpe com a recarga respeitada e o
//              escudo erguido entre um golpe e outro (o Strike do 05);
//   recuar   — de frente para a ameaça, anda para trás ~1 s;
//   bloquear — vira para a ameaça e segura o escudo da mão secundária ~1,1 s (o RaiseShield do 05);
//   comer    — comida da barra, segura "usar" ~1,8 s e volta ao slot de antes (o EatFood do 05);
//   fugir    — vira de costas para a ameaça, pula e corre ~2,3 s;
//   arco     — arco na mão, mira um pouco acima (queda da flecha) e puxa ~1,1 s (o ShootBow do 05).
// Antes de agir, cada executor LARGA o piloto automático (Autopilot.YieldToReflexAsync): o reflexo tem a vez; o passo do
// plano espera a calma e retoma. Um "não" do jogo vira log de depuração, nunca erro de script.
//
// Impactos (editáveis no Studio, painel Aprendizado): levo dano (−1 por coração), dou dano num hostil (+0,5 por coração),
// mato um hostil (+3), bato num provocável (−1), um provocável passa a mirar em mim (−1), MORRO (−15), vida abaixo de 30%
// (−0,1/s), caí (−2), lava (−5), PARADO à toa (−0,01/s: 5 min = −3) e a noite fechado no ABRIGO (−0,002/s: a noite
// inteira ≈ −1,1, menos que 2 corações) — a conta está em Compartilhado/PlayerIdle.cs. Bom senso: hostil → atacar; creeper → recuar; enderman → não atacar; warden → fugir;
// vida baixa → fugir/comer; atirador puxando o arco → bloquear; longe com arco → arco; fome → comer. Travas: nunca atacar
// jogador nem companheiro; vida < 15% com ameaça a menos de 10 m → fugir (emergência).

using ModBridge.Scripting.Minecraft;

public static class HeroCombat
{
    public const string Eat = "comer";

    /// <summary>Impacto: parado sem fazer nada (Compartilhado/PlayerIdle.cs).</summary>
    public const string IdleImpact = "parado";

    /// <summary>Impacto: fechado no abrigo no escuro (Compartilhado/PlayerIdle.cs).</summary>
    public const string ShelterNightImpact = "abrigo_noite";

    /// <summary>Recarga da espada (o golpe só tira o dano cheio depois dela).</summary>
    public static readonly TimeSpan AttackCooldown = TimeSpan.FromMilliseconds(650);

    private static readonly TimeSpan EatHold = TimeSpan.FromMilliseconds(1800);
    private static readonly TimeSpan BowDraw = TimeSpan.FromMilliseconds(1100);
    private static readonly TimeSpan ShieldHold = TimeSpan.FromMilliseconds(1100);
    private static readonly TimeSpan GuardBetweenStrikes = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan SwapSettle = TimeSpan.FromMilliseconds(200);

    /// <summary>As ações (atacar, recuar, bloquear, comer, fugir, arco; "nada" vem do núcleo).</summary>
    public static ActionSet<HeroSense> Actions => ActionSet<HeroSense>.Create()
        .Add(CombatActions.Attack, "ataca a ameaça com a espada (chega perto se estiver a poucos passos), com o escudo entre os golpes", a => a
            .When(s => s.Threat is { CanBeAttacked: true, Distance: <= 6 } && s.Position is not null)
            .Cooldown(TimeSpan.FromMilliseconds(300))
            .Duration(AttackCooldown)
            .Target(s => s.Threat?.Id)
            .Run(AttackAsync))
        .Add(CombatActions.Retreat, "recua de frente para a ameaça (uns 3 blocos)", a => a
            .When(s => s.Threat is { Distance: < 10 })
            .Cooldown(TimeSpan.FromMilliseconds(300))
            .Duration(TimeSpan.FromSeconds(1))
            .Target(s => s.Threat?.Id)
            .Run(RetreatAsync))
        .Add(CombatActions.Block, "para e ergue o escudo virado para a ameaça", a => a
            .When(s => s.ShieldInOffhand && s.Threat is { Distance: <= 14 })
            .Cooldown(TimeSpan.FromMilliseconds(600))
            .Duration(ShieldHold)
            .Target(s => s.Threat?.Id)
            .Run(BlockAsync))
        .Add(Eat, "come a comida da barra (só sem ameaça colada)", a => a
            .When(s => s.HasFood && s.HasKit && (s.Food <= 14 || (s.HealthPct < 0.5 && s.Food < 20)) && (s.Threat is null || s.Threat.Distance > 8))
            .Cooldown(TimeSpan.FromSeconds(3))
            .Duration(TimeSpan.FromMilliseconds(2300))
            .Run(EatAsync))
        .Add(Breathe, "nada para cima para respirar (debaixo d'água com pouco fôlego)", a => a
            .When(_ => Hero.Underwater)
            .Cooldown(TimeSpan.FromMilliseconds(300))
            .Duration(TimeSpan.FromMilliseconds(1800))
            .Run(BreatheAsync))
        .Add(CombatActions.Flee, "foge correndo para longe da ameaça", a => a
            .When(s => s.Threat is not null && s.Position is not null)
            .Cooldown(TimeSpan.FromSeconds(1))
            .Duration(TimeSpan.FromMilliseconds(2500))
            .Target(s => s.Threat?.Id)
            .Run(FleeAsync))
        .Add(CombatActions.Bow, "atira com o arco de longe", a => a
            .When(s => s.CanShoot && s.Threat is { CanBeAttacked: true, Distance: >= 7 and <= 24 })
            .Cooldown(TimeSpan.FromMilliseconds(1500))
            .Duration(TimeSpan.FromMilliseconds(1600))
            .Target(s => s.Threat?.Id)
            .Run(ShootAsync));

    /// <summary>Os impactos (o que é bom ou ruim) do jogador.</summary>
    public static ImpactSet Impacts => ImpactSet.Create()
        .Add(CombatImpacts.SelfHurt, "eu levo dano (−1 por coração)", i => i
            .On(EventTypes.EntityDamaged).Victim(Who.Self).PerAmount(-0.5).Max(10))
        .Add(CombatImpacts.HitHostile, "dou dano num hostil (+0,5 por coração)", i => i
            .On(EventTypes.EntityDamaged).Attacker(Who.Self).TargetCategory(MobKinds.Hostil).PerAmount(0.25).Max(5))
        .Add(CombatImpacts.KilledHostile, "mato um hostil (+3)", i => i
            .On(EventTypes.EntityDied).Attacker(Who.Self).TargetCategory(MobKinds.Hostil).Value(3))
        .Add(CombatImpacts.HitProvocable, "bato num provocável: enderman, lobo, golem, piglin-zumbi... (−1)", i => i
            .On(EventTypes.EntityDamaged).Attacker(Who.Self).TargetCategory(MobKinds.Provocavel).Value(-1))
        .Add(CombatImpacts.ProvocableTargetsMe, "um provocável passa a mirar em mim (−1)", i => i
            .On(EventTypes.EntityTargetChanged).Attacker(Who.Self).TargetCategory(MobKinds.Provocavel).Value(-1))
        .Add("morri", "eu morro (−15)", i => i
            .On(EventTypes.EntityDied).Victim(Who.Self).Value(-15))
        .Add("vida_baixa", "minha vida abaixo de 30% (−0,1/s)", i => i
            .While<HeroSense>(s => s.HealthPct < MinecraftLearning.CriticalHealth).PerSecond(-0.1))
        .Add(CombatImpacts.Fell, "caí mais de 3 blocos (−2)", i => i
            .On(EventTypes.EntityDamaged).Victim(Who.Self).Where(e => MinecraftLearning.IsCause(e, "fall")).Value(-2).Causal(false))
        .Add(CombatImpacts.Lava, "entrei em lava (−5 a cada dano de lava)", i => i
            .On(EventTypes.EntityDamaged).Victim(Who.Self).Where(e => MinecraftLearning.IsCause(e, "lava")).Value(-5).Causal(false))
        .Add(IdleImpact, "fico parado sem fazer nada: sem plano andando, sem me mexer, sem perigo (−0,01/s; 5 min = −3)", i => i
            .While<HeroSense>(s => s.Idle).PerSecond(PlayerIdle.IdlePerSecond))
        .Add(ShelterNightImpact, "passo o escuro fechado no abrigo (−0,002/s; a noite inteira ≈ −1,1, menos que 2 corações)", i => i
            .While<HeroSense>(s => s.ShelteredInDark).PerSecond(PlayerIdle.ShelterNightPerSecond));

    /// <summary>O bom senso inicial (pesos antes de qualquer experiência) e as travas.</summary>
    public static void UseDefaults(ReflexBuilder<HeroSense> r)
    {
        const string hostile = CombatFeatures.ThreatCategory + "=" + MobKinds.Hostil;
        const string provocable = CombatFeatures.ThreatCategory + "=" + MobKinds.Provocavel;
        const string creeper = CombatFeatures.ThreatType + "=creeper";
        const string swelling = CombatFeatures.CreeperSwelling + "=sim";
        const string lowHealth = CombatFeatures.MyHealth + "=0-30";

        r.Prior(hostile, CombatActions.Attack, 1.0)
         .Prior(provocable, CombatActions.Attack, -1.5)
         .Prior(provocable, CombatActions.Retreat, 0.5)
         .Prior(creeper, CombatActions.Retreat, 2.1)
         .Prior(creeper, CombatActions.Attack, -0.2)
         .Prior(creeper, CombatActions.Block, 0.4)
         .Prior(swelling, CombatActions.Retreat, 1.5)
         .Prior(swelling, CombatActions.Flee, 0.5)
         .Prior(swelling, CombatActions.Attack, -1.0)
         .Prior(CombatFeatures.ThreatType + "=enderman", CombatActions.Attack, -2.0)
         .Prior(CombatFeatures.ThreatType + "=warden", CombatActions.Flee, 3.0)
         .Prior(CombatFeatures.ThreatType + "=warden", CombatActions.Attack, -3.0)
         .Prior(lowHealth, CombatActions.Flee, 1.5)
         .Prior(lowHealth, CombatActions.Attack, -0.5)
         .Prior(lowHealth, Eat, 0.8)
         .Prior(HeroFeatures.ArcherDrawing + "=sim", CombatActions.Block, 1.2)
         .Prior(CombatFeatures.ThreatDistance + "=8-16", CombatActions.Bow, 1.2)
         .Prior(CombatFeatures.ThreatDistance + "=8-16", CombatActions.Attack, -0.6)
         .Prior(HeroFeatures.Hunger + "=0-6", Eat, 1.2)
         .Prior(HeroFeatures.Hunger + "=6-14", Eat, 0.6)
         .Bias(Eat, -0.3)
         .Bias(CombatActions.Flee, -0.4);

        r.Forbid(CombatActions.Attack).When(s => s.Threat is { CanBeAttacked: false })
            .Because("nunca atacar um jogador ou um companheiro");
        r.Forbid(CombatActions.Bow).When(s => s.Threat is { CanBeAttacked: false })
            .Because("nunca atirar num jogador ou num companheiro");
        r.Force(Breathe)
            .When(_ => Hero.Underwater && Hero.Air < 0.45)
            .Because("emergência: debaixo d'água com menos de 45% de fôlego → subir para respirar");
        r.Force(CombatActions.Flee)
            .When(s => s.HealthPct < 0.15 && s.Threat is { Distance: < 10 })
            .Because("emergência: vida abaixo de 15% com ameaça a menos de 10 blocos → fugir");
    }

    // ------------------------------------------------------------------ executores

    private static Task AttackAsync(ScriptContext ctx, HeroSense s, CancellationToken ct) =>
        SafelyAsync(ctx, CombatActions.Attack, async () =>
        {
            if (s.Threat is not { } threat || !ctx.Session.Capabilities.Has(CapabilityNames.PlayerAttack))
            {
                return;
            }

            var player = ctx.Session.Player;
            if (s.HasKit && s.HasSword && s.Hand != CompanionHands.Sword && Hero.Inventory?.FindInHotbar(ItemKinds.Sword) is { } sword)
            {
                await player.SelectSlotAsync(sword.Slot, ct: ct); // trocar de item recomeça a recarga: o próximo golpe espera
                await Task.Delay(SwapSettle, ct);
                return;
            }

            if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerLook))
            {
                await player.LookAtEntityAsync(threat.Id, duration: TimeSpan.FromMilliseconds(80), ct: ct);
            }

            if (threat.Distance > 3.2)
            {
                await player.SetMovementAsync(forward: 1f, duration: TimeSpan.FromMilliseconds(350), ct: ct); // chega mais perto
                return;
            }

            await player.AttackAsync(threat.Id, ct: ct);
            if (s.ShieldInOffhand && ctx.Session.Capabilities.Has(CapabilityNames.PlayerUseItem))
            {
                await player.UseItemAsync("off", GuardBetweenStrikes, ct: ct); // escudo até perto da próxima recarga
            }
        });

    private static Task RetreatAsync(ScriptContext ctx, HeroSense s, CancellationToken ct) =>
        SafelyAsync(ctx, CombatActions.Retreat, async () =>
        {
            var player = ctx.Session.Player;
            if (s.Threat is { } threat && ctx.Session.Capabilities.Has(CapabilityNames.PlayerLook))
            {
                await player.LookAtEntityAsync(threat.Id, duration: TimeSpan.FromMilliseconds(100), ct: ct);
            }

            await player.SetMovementAsync(forward: -1f, duration: TimeSpan.FromMilliseconds(900), ct: ct);
        });

    private static Task BlockAsync(ScriptContext ctx, HeroSense s, CancellationToken ct) =>
        SafelyAsync(ctx, CombatActions.Block, async () =>
        {
            var player = ctx.Session.Player;
            if (s.Threat is { } threat && ctx.Session.Capabilities.Has(CapabilityNames.PlayerLook))
            {
                await player.LookAtEntityAsync(threat.Id, duration: TimeSpan.FromMilliseconds(120), ct: ct); // o escudo só protege pela frente
            }

            await player.UseItemAsync("off", ShieldHold, ct: ct);
        });

    private static Task EatAsync(ScriptContext ctx, HeroSense s, CancellationToken ct) =>
        SafelyAsync(ctx, Eat, async () => await EatFromHotbarAsync(ctx, ct));

    /// <summary>Ação de fôlego: olha para cima e segura o pulo (nadar para cima), com um pouco de frente para achar a margem.</summary>
    public const string Breathe = "respirar";

    private static Task BreatheAsync(ScriptContext ctx, HeroSense s, CancellationToken ct) =>
        SafelyAsync(ctx, Breathe, async () =>
        {
            var player = ctx.Session.Player;
            if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerLook) && s.Position is { } me)
            {
                var yaw = Hero.Yaw * System.Math.PI / 180;
                await player.LookAtAsync(new Vec3(me.X - (System.Math.Sin(yaw) * 2), me.Y + 6, me.Z + (System.Math.Cos(yaw) * 2)), duration: TimeSpan.Zero, ct: ct);
            }

            var until = DateTime.UtcNow.AddMilliseconds(1600);
            while (DateTime.UtcNow < until && !ct.IsCancellationRequested)
            {
                if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerJump))
                {
                    await player.JumpAsync(ct: ct);
                }

                await player.SetMovementAsync(forward: 0.4f, duration: TimeSpan.FromMilliseconds(250), ct: ct);
                await Task.Delay(150, ct);
            }
        });

    private static Task FleeAsync(ScriptContext ctx, HeroSense s, CancellationToken ct) =>
        SafelyAsync(ctx, CombatActions.Flee, async () =>
        {
            if (s.Threat?.Position is not { } danger || s.Position is not { } me)
            {
                return;
            }

            var player = ctx.Session.Player;
            var away = new Vec3(me.X - danger.X, 0, me.Z - danger.Z);
            var direction = away.Length > 0.01 ? away.Normalized() : new Vec3(1, 0, 0);
            if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerLook))
            {
                await player.LookAtAsync(new Vec3(me.X + (direction.X * 10), me.Y + 1.6, me.Z + (direction.Z * 10)), duration: TimeSpan.FromMilliseconds(150), ct: ct);
            }

            if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerJump))
            {
                await player.JumpAsync(ct: ct);
            }

            await player.SetMovementAsync(forward: 1f, sprint: true, duration: TimeSpan.FromMilliseconds(2300), ct: ct);
        });

    private static Task ShootAsync(ScriptContext ctx, HeroSense s, CancellationToken ct) =>
        SafelyAsync(ctx, CombatActions.Bow, async () =>
        {
            if (s.Threat is not { Position: { } target } threat || Hero.Inventory?.FindInHotbar(ItemKinds.Bow) is not { } bow)
            {
                return;
            }

            var player = ctx.Session.Player;
            if (s.Hand != CompanionHands.Bow)
            {
                await player.SelectSlotAsync(bow.Slot, ct: ct);
                await Task.Delay(SwapSettle, ct);
            }

            // Mira no corpo (1 m acima dos pés) e mais 5 cm por metro, pela queda da flecha.
            var aim = target.With(y: target.Y + 1.0 + (0.05 * threat.Distance));
            await player.LookAtAsync(aim, duration: TimeSpan.FromMilliseconds(120), ct: ct);
            await player.UseItemAsync("main", BowDraw, ct: ct);
        });

    // Larga o piloto automático e roda; um "não" do jogo é só log.
    private static async Task SafelyAsync(ScriptContext ctx, string action, Func<Task> run)
    {
        try
        {
            await Autopilot.YieldToReflexAsync(ctx);
            await run();
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"reflexo \"{action}\": o jogo recusou ({ex.Message}).");
        }
    }

    // ------------------------------------------------------------------ comer (do 05 simples)

    /// <summary>
    /// Come a comida da barra: seleciona o slot, segura "usar" ~1,8 s e volta ao slot de antes (também se for cancelado).
    /// Comida já na mão (ou na secundária) come de lá. Falso se não comeu.
    /// </summary>
    public static async Task<bool> EatFromHotbarAsync(ScriptContext ctx, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.PlayerUseItem) || !caps.Has(CapabilityNames.PlayerInventory) || !caps.Has(CapabilityNames.PlayerEquip))
        {
            return false;
        }

        var player = ctx.Session.Player;
        var inv = await Hero.RefreshInventoryAsync(ctx, ct);
        if (inv is null)
        {
            return false;
        }

        int? back = null;
        try
        {
            string hand;
            if (inv.MainHand is { } main && main.Is(ItemKinds.Food))
            {
                hand = "main";
            }
            else if (inv.FindInHotbar(ItemKinds.Food) is { } food)
            {
                back = inv.SelectedSlot;
                await player.SelectSlotAsync(food.Slot, ct: ct);
                hand = "main";
            }
            else if (inv.OffHand is { } off && off.Is(ItemKinds.Food))
            {
                hand = "off";
            }
            else
            {
                return false;
            }

            await player.UseItemAsync(hand, EatHold, ct: ct);
            await Task.Delay(EatHold + TimeSpan.FromMilliseconds(200), ct);
            await Hero.RefreshInventoryAsync(ctx, ct);
            return true;
        }
        finally
        {
            if (back is int slot)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await player.SelectSlotAsync(slot, ct: cleanup.Token); // de volta à arma (ou ao que estava na mão)
                }
                catch (ModBridgeException)
                {
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
    }

    /// <summary>Solta as teclas de movimento (token próprio: funciona com tudo cancelado).</summary>
    public static async Task ReleaseMovementAsync(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerMovement))
        {
            return;
        }

        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await ctx.Session.Player.StopAsync(ct: cleanup.Token);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para soltar o movimento: {ex.Message}");
        }
        catch (OperationCanceledException)
        {
        }
    }
}
