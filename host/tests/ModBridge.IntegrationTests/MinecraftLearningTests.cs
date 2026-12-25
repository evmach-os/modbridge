using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Scripting.Minecraft;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Pacote de aprendizado do Minecraft (<see cref="MinecraftLearning"/>) com dados falsos, sem bridge: a percepção
/// (ameaça escolhida, faixas, frase estável, perigo crítico), as ações (condições e travas) e a tabela de impactos
/// casando eventos de exemplo. A declaração é a que o núcleo monta (<c>ReflexBuilder.Build</c>).
/// </summary>
public sealed class MinecraftLearningTests
{
    private const string SelfId = "parceiro-1";
    private const string OwnerId = "dono-1";
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);

    // ------------------------------------------------------------------ percepção

    [Fact]
    public void Sense_CreeperBehind_FeaturesInBuckets()
    {
        var sense = CompanionSensing.Build(CreeperScene());
        var features = Features(Definition(), sense);

        Assert.Equal("creeper", features[CombatFeatures.ThreatType]);
        Assert.Equal(MobKinds.Hostil, features[CombatFeatures.ThreatCategory]);
        Assert.Equal("2-4", features[CombatFeatures.ThreatDistance]);
        Assert.Equal(ThreatDirections.Behind, features[CombatFeatures.ThreatDirection]);
        Assert.Equal("1", features[CombatFeatures.ThreatCount]);
        Assert.Equal(ThreatAims.Me, features[CombatFeatures.ThreatAim]);
        Assert.Equal("sim", features[CombatFeatures.CreeperSwelling]);
        Assert.False(features.ContainsKey(CombatFeatures.ProvocableAngry)); // só com provocável
        Assert.Equal("30-60", features[CombatFeatures.MyHealth]);
        Assert.Equal("4-8", features[CombatFeatures.OwnerDistance]);
        Assert.Equal("60-100", features[CombatFeatures.OwnerHealth]);
        Assert.Equal("nao", features[CombatFeatures.OwnerAttacked]);
        Assert.Equal("nao", features[CombatFeatures.InWater]);
        Assert.False(features.ContainsKey(CombatFeatures.WaterNear)); // o estado não trouxe: ausente (não pesa)
        Assert.Equal("nao", features[CombatFeatures.Night]);
        Assert.Equal(CompanionHands.Sword, features[CombatFeatures.Hand]);
        Assert.Equal("sim", features[CombatFeatures.Shield]);
        Assert.Equal("nao", features[CombatFeatures.BowAndArrows]);
    }

    [Theory]
    [InlineData(1.0, "0-2")]
    [InlineData(2.0, "2-4")]
    [InlineData(7.9, "4-8")]
    [InlineData(12.0, "8-16")]
    [InlineData(18.0, "16+")]
    public void Sense_ThreatDistanceBuckets(double distance, string expected)
    {
        var scene = CreeperScene(night: true) with
        {
            Nearby = [Mob("z1", "minecraft:zombie", new Vec3(0, 64, distance))],
        };

        var features = Features(Definition(), CompanionSensing.Build(scene));

        Assert.Equal(expected, features[CombatFeatures.ThreatDistance]);
        Assert.Equal(ThreatDirections.Front, features[CombatFeatures.ThreatDirection]);
    }

    [Theory]
    [InlineData(20, "60-100")] // vida cheia não cai em "100+"
    [InlineData(12, "60-100")]
    [InlineData(10, "30-60")]
    [InlineData(5, "0-30")]
    public void Sense_HealthBuckets(double health, string expected)
    {
        var scene = CreeperScene() with { Self = Companion(health: health) };
        Assert.Equal(expected, Features(Definition(), CompanionSensing.Build(scene))[CombatFeatures.MyHealth]);
    }

    [Fact]
    public void Phrase_SameSituation_SamePhrase()
    {
        var definition = Definition();
        var zombie = Mob("z1", "minecraft:zombie", new Vec3(0, 64, 12));
        var creeper = Creeper(swelling: true);
        var a = CompanionSensing.Build(CreeperScene() with { Nearby = [creeper, zombie] });
        var b = CompanionSensing.Build(CreeperScene() with { Nearby = [zombie, creeper] });

        var phrase = Phrase(definition, a);

        Assert.Equal(phrase, Phrase(definition, b));
        Assert.Equal(
            "ameaça: creeper; tipo da ameaça: hostil; distância da ameaça: 2-4 blocos; direção da ameaça: atras; " +
            "ameaças por perto: 2; a ameaça mira em: mim; creeper chiando: sim; minha vida: 30-60 %; levei golpe agora: nao; " +
            "distância do dono: 4-8 blocos; vida do dono: 60-100 %; dono atacado: nao; na água: nao; noite: nao; mão: espada; " +
            "escudo: sim; arco e flechas: nao",
            phrase);
    }

    [Fact]
    public void Perception_DeclaresKeyCrossAndWho()
    {
        var definition = Definition();
        var sense = CompanionSensing.Build(CreeperScene());

        Assert.Contains((CombatFeatures.ThreatType, CombatFeatures.ThreatDistance), definition.Crosses);
        Assert.Equal(
            new[] { CombatFeatures.ThreatType, CombatFeatures.ThreatCategory, CombatFeatures.ThreatDistance, CombatFeatures.CreeperSwelling, CombatFeatures.OwnerAttacked, CombatFeatures.MyHealth },
            definition.Key);
        Assert.Equal(SelfId, definition.Subject!(sense));
        Assert.Equal(OwnerId, definition.Owner!(sense));
        Assert.Equal(MobKinds.Provocavel, definition.Categorize!("minecraft:enderman"));
        Assert.Equal(new[] { "creeper-1", OwnerId }, definition.Entities!(sense).ToArray());
    }

    [Fact]
    public void Critical_WhenMyOrOwnersHealthBelow30Percent()
    {
        var definition = Definition();
        Assert.False(definition.Critical!(CompanionSensing.Build(CreeperScene())));
        Assert.True(definition.Critical!(CompanionSensing.Build(CreeperScene() with { Self = Companion(health: 5) })));
        Assert.True(definition.Critical!(CompanionSensing.Build(CreeperScene() with { Owner = Owner(health: 4) })));
        Assert.True(MinecraftLearning.IsCritical(CompanionSensing.Build(CreeperScene() with { Owner = Owner(health: 4) })));
    }

    [Fact]
    public void Sense_AttackerOfOwnerComesFirst_AndOwnerAttacked()
    {
        var combat = new CombatMemory();
        combat.Observe(Event(EventTypes.EntityDamaged, OwnerId, "z-longe", Now.AddSeconds(-2), amount: 3));
        var scene = CreeperScene() with
        {
            Nearby =
            [
                Mob("sk-perto", "minecraft:skeleton", new Vec3(0, 64, 6)),
                Mob("z-longe", "minecraft:zombie", new Vec3(0, 64, 10)),
            ],
            Combat = combat,
        };

        var sense = CompanionSensing.Build(scene);

        Assert.Equal("z-longe", sense.Threat!.Id);
        Assert.True(sense.Threat.AttackedUs);
        Assert.True(sense.Owner!.AttackedRecently);
        Assert.Equal("z-longe", sense.Owner.LastAttackerId);
        Assert.Equal(2, sense.ThreatCount);
        Assert.Equal("sim", Features(Definition(), sense)[CombatFeatures.OwnerAttacked]);
        Assert.Contains("z-longe", MinecraftLearning.Involved(sense));
    }

    [Fact]
    public void Sense_MonsterNextToTheOwner_ComesBeforeTheOneNearMe()
    {
        var owner = Owner();
        var scene = CreeperScene() with
        {
            Owner = owner,
            Nearby =
            [
                Mob("perto-de-mim", "minecraft:zombie", new Vec3(-4, 64, 0)),
                Mob("no-dono", "minecraft:zombie", new Vec3(owner.Position.X + 1, 64, owner.Position.Z)),
            ],
        };

        Assert.Equal("no-dono", CompanionSensing.Build(scene).Threat!.Id);
    }

    [Fact]
    public void Sense_BehindAWall_IsNotAThreat_UnlessItIsOnTheOwner()
    {
        var hidden = Mob("z1", "minecraft:zombie", new Vec3(0, 64, -5));
        var scene = CreeperScene() with { Nearby = [hidden], Perceived = new HashSet<string>() };
        Assert.Null(CompanionSensing.Build(scene).Threat);
        Assert.Equal("z1", CompanionSensing.Build(scene with { Perceived = new HashSet<string> { "z1" } }).Threat!.Id);
        Assert.Equal("z1", CompanionSensing.Build(scene with { Perceived = null }).Threat!.Id); // jogo sem percepção: como antes

        var onOwner = Mob("z1", "minecraft:zombie", new Vec3(0, 64, 7), target: OwnerId);
        Assert.Equal("z1", CompanionSensing.Build(scene with { Nearby = [onOwner] }).Threat!.Id);
    }

    [Fact]
    public void Sense_AimFromTargetChangedEvent_WhenStateHasNoTarget()
    {
        var combat = new CombatMemory();
        combat.Observe(Event(EventTypes.EntityTargetChanged, "z1", OwnerId, Now.AddSeconds(-1)));
        var scene = CreeperScene() with { Nearby = [Mob("z1", "minecraft:zombie", new Vec3(0, 64, 5))], Combat = combat };

        Assert.Equal(ThreatAims.Owner, CompanionSensing.Build(scene).Threat!.Aim);

        // Evento velho (mais de 3 s) não vale: sem alvo.
        var old = new CombatMemory();
        old.Observe(Event(EventTypes.EntityTargetChanged, "z1", OwnerId, Now.AddSeconds(-10)));
        Assert.Equal(ThreatAims.Nobody, CompanionSensing.Build(scene with { Combat = old }).Threat!.Aim);
    }

    [Fact]
    public void Sense_CalmProvocableIsNotAThreat_AngryOneIs()
    {
        var calm = Mob("e1", "minecraft:enderman", new Vec3(0, 64, 4), angry: false);
        Assert.Null(CompanionSensing.Build(CreeperScene() with { Nearby = [calm] }).Threat);

        var angry = Mob("e1", "minecraft:enderman", new Vec3(0, 64, 4), angry: true, target: OwnerId);
        var sense = CompanionSensing.Build(CreeperScene() with { Nearby = [angry] });
        var features = Features(Definition(), sense);

        Assert.Equal(MobKinds.Provocavel, sense.Threat!.Category);
        Assert.Equal("sim", features[CombatFeatures.ProvocableAngry]);
        Assert.Equal(ThreatAims.Owner, features[CombatFeatures.ThreatAim]);
        Assert.False(features.ContainsKey(CombatFeatures.CreeperSwelling));
    }

    [Fact]
    public void Sense_SpiderCalmByDay_HostileAtNight()
    {
        var spider = Mob("s1", "minecraft:spider", new Vec3(0, 64, 5));
        Assert.Null(CompanionSensing.Build(CreeperScene(night: false) with { Nearby = [spider] }).Threat);
        Assert.Equal(MobKinds.Hostil, CompanionSensing.Build(CreeperScene(night: true) with { Nearby = [spider] }).Threat!.Category);
    }

    [Fact]
    public void Sense_SurroundingsAndGearFromState()
    {
        var self = Companion(health: 20);
        self.Extra["water_near"] = Value.From(true);
        self.Extra["water_pos"] = Value.From(new Vec3(3, 63, 4));
        self.Extra["drop_near"] = Value.From(true);
        self.Extra["lava_near"] = Value.From(false);
        var inventory = new InventoryState
        {
            MainHand = Item("minecraft:bow", "bow", "ranged", "weapon"),
            Backpack = { Item("minecraft:iron_sword", "sword", "melee", "weapon"), Item("minecraft:arrow", 12, "arrow", "ammo") },
        };

        var sense = CompanionSensing.Build(CreeperScene() with { Self = self, Inventory = inventory });
        var features = Features(Definition(), sense);

        Assert.Equal(new Vec3(3, 63, 4), sense.Self.WaterPosition);
        Assert.Equal("sim", features[CombatFeatures.WaterNear]);
        Assert.Equal("sim", features[CombatFeatures.DropNear]);
        Assert.Equal("nao", features[CombatFeatures.LavaNear]);
        Assert.Equal(CompanionHands.Bow, features[CombatFeatures.Hand]);
        Assert.Equal("sim", features[CombatFeatures.BowAndArrows]);
        Assert.Equal("nao", features[CombatFeatures.Shield]);
        Assert.Equal("minecraft:iron_sword", sense.Self.MeleeWeapon);
        Assert.Equal(12, sense.Self.Arrows);
    }

    [Fact]
    public void Geometry_BehindAndAwayPoints()
    {
        // yaw 0 = olhando para +Z (sul).
        Assert.True(CompanionSensing.IsBehind(new Vec3(0, 0, 0), 0, new Vec3(0, 0, -3)));
        Assert.False(CompanionSensing.IsBehind(new Vec3(0, 0, 0), 0, new Vec3(0, 0, 3)));
        Assert.True(CompanionSensing.IsBehind(new Vec3(0, 0, 0), 90, new Vec3(3, 0, 0))); // yaw 90 = olhando para −X

        var sense = CompanionSensing.Build(CreeperScene()); // creeper em z = −3, dono em z = +5
        var away = MinecraftLearning.AwayPoint(sense, 4);
        Assert.Equal(4, away.Z, 6);
        Assert.Equal(0, away.X, 6);
        Assert.Equal(new Vec3(0, 64, 5), MinecraftLearning.FleePoint(sense)); // o dono está do lado oposto: foge até ele
    }

    // ------------------------------------------------------------------ ações

    [Fact]
    public void Actions_AllDeclaredWithIdle()
    {
        var names = Definition().Actions.Select(a => a.Name).ToArray();
        Assert.Equal(
            new[] { CombatActions.Attack, CombatActions.Flee, CombatActions.Retreat, CombatActions.Dodge, CombatActions.GoToWater, CombatActions.Block, CombatActions.Bow, CombatActions.Nothing },
            names);
        Assert.All(Definition().Actions.Where(a => a.Name != CombatActions.Nothing), a => Assert.NotNull(a.Run));
    }

    [Fact]
    public void Actions_ConditionsFollowTheSituation()
    {
        var definition = Definition();
        var creeper = CompanionSensing.Build(CreeperScene());
        Assert.True(Allowed(definition, CombatActions.Attack, creeper));
        Assert.True(Allowed(definition, CombatActions.Retreat, creeper));
        Assert.True(Allowed(definition, CombatActions.Block, creeper));       // tem escudo
        Assert.False(Allowed(definition, CombatActions.GoToWater, creeper));  // sem água perto
        Assert.False(Allowed(definition, CombatActions.Bow, creeper));        // sem arco e sem ataque à distância
        Assert.Equal("creeper-1", definition.Actions.Single(a => a.Name == CombatActions.Attack).Target!(creeper));

        var calm = CompanionSensing.Build(CreeperScene() with { Nearby = [] });
        Assert.All(definition.Actions.Where(a => a.Name != CombatActions.Nothing), a => Assert.False(a.When!(calm)));

        var off = Companion(health: 0);
        off.Pose = "shutdown";
        var shutDown = CompanionSensing.Build(CreeperScene() with { Self = off });
        Assert.All(definition.Actions.Where(a => a.Name != CombatActions.Nothing), a => Assert.False(a.When!(shutDown)));
    }

    [Fact]
    public void Rules_NeverAttackTheOwner_FleeInEmergency()
    {
        var definition = Definition();
        var combat = new CombatMemory();
        combat.Observe(Event(EventTypes.EntityDamaged, SelfId, OwnerId, Now.AddSeconds(-1), amount: 1));
        var ownerHit = CompanionSensing.Build(CreeperScene() with { Nearby = [], Players = [Owner()], Combat = combat });

        Assert.True(ownerHit.Threat!.IsOwner);
        Assert.Contains(definition.Forbids, f => f.Action == CombatActions.Attack && f.When!(ownerHit));
        Assert.False(definition.Actions.Single(a => a.Name == CombatActions.Attack).When!(ownerHit));

        var dying = CompanionSensing.Build(CreeperScene() with { Self = Companion(health: 2) });
        Assert.Contains(definition.Forces, f => f.Action == CombatActions.Flee && f.When!(dying));
        Assert.DoesNotContain(definition.Forces, f => f.When!(CompanionSensing.Build(CreeperScene())));
    }

    [Fact]
    public void Defaults_PriorsFromTheProposal()
    {
        var priors = Definition().Priors;
        Assert.Contains(priors, p => p.Feature == CombatFeatures.ThreatType && p.Value == "creeper" && p.Action == CombatActions.Retreat && p.Weight == 2.1);
        Assert.Contains(priors, p => p.Feature == CombatFeatures.ThreatCategory && p.Value == MobKinds.Provocavel && p.Action == CombatActions.Attack && p.Weight < 0);
        Assert.Contains(priors, p => p.Feature == CombatFeatures.MyHealth && p.Value == "0-30" && p.Action == CombatActions.Flee && p.Weight > 0);
    }

    [Fact]
    public void BaseReflex_AppliesDefaultsAndProjectAdjustments()
    {
        var definition = ((IReflexDriver)new TestReflex()).Build(null!);
        var sense = CompanionSensing.Build(CreeperScene());

        Assert.Equal("outro-parceiro", definition.Subject!(sense));                     // o Subject do projeto vale
        Assert.Contains(definition.Priors, p => p.Value == "creeper" && p.Action == CombatActions.Retreat && p.Weight == 5);
        Assert.Equal(13, definition.Impacts.Count);
        Assert.True(definition.Training);
        Assert.NotNull(definition.Choose);
    }

    // ------------------------------------------------------------------ impactos

    [Fact]
    public void Impacts_OwnerDamaged_MinusTwoPerHeart()
    {
        // O zumbi tira 4 pontos (2 corações) do dono.
        var e = Event(EventTypes.EntityDamaged, OwnerId, "z1", Now, amount: 4, type: "minecraft:player", otherType: "minecraft:zombie");
        var matched = MatchAll(Definition(), e);

        Assert.Equal(-4.0, matched[CombatImpacts.OwnerHurt], 6);
        Assert.Single(matched);
    }

    [Fact]
    public void Impacts_KilledHostile_PlusThree()
    {
        var e = Event(EventTypes.EntityDied, "z1", SelfId, Now, type: "minecraft:zombie", otherType: MobKinds.CompanionType);
        var matched = MatchAll(Definition(), e);

        Assert.Equal(3.0, matched[CombatImpacts.KilledHostile], 6);
        Assert.Single(matched);
    }

    [Fact]
    public void Impacts_HitEnderman_IsBad_NotAHostileHit()
    {
        var definition = Definition();

        // Eu bato no enderman (6 pontos): −1 por bater num provocável, nada de "+0,5 por coração em hostil".
        var hit = MatchAll(definition, Event(EventTypes.EntityDamaged, "e812", SelfId, Now, amount: 6, type: "minecraft:enderman", otherType: MobKinds.CompanionType));
        Assert.Equal(-1.0, hit[CombatImpacts.HitProvocable], 6);
        Assert.False(hit.ContainsKey(CombatImpacts.HitHostile));

        // Ele passa a mirar em mim: −1 (impacto antecipado).
        var aim = MatchAll(definition, Event(EventTypes.EntityTargetChanged, "e812", SelfId, Now, type: "minecraft:enderman", otherType: MobKinds.CompanionType));
        Assert.Equal(-1.0, aim[CombatImpacts.ProvocableTargetsMe], 6);
        Assert.False(aim.ContainsKey(CombatImpacts.ProvocableTargetsOwner));

        // 8 s depois ele me tira 6 pontos (3 corações): −1 por coração.
        var back = MatchAll(definition, Event(EventTypes.EntityDamaged, SelfId, "e812", Now.AddSeconds(8), amount: 6, type: MobKinds.CompanionType, otherType: "minecraft:enderman"));
        Assert.Equal(-3.0, back[CombatImpacts.SelfHurt], 6);
        Assert.Single(back);
    }

    [Fact]
    public void Impacts_HitHostile_PlusHalfPerHeart()
    {
        var matched = MatchAll(Definition(), Event(EventTypes.EntityDamaged, "z1", SelfId, Now, amount: 6, type: "minecraft:zombie", otherType: MobKinds.CompanionType));
        Assert.Equal(1.5, matched[CombatImpacts.HitHostile], 6);
        Assert.False(matched.ContainsKey(CombatImpacts.HitProvocable));
    }

    [Fact]
    public void Impacts_ShutdownOwnerDeathFallAndLava()
    {
        var definition = Definition();

        Assert.Equal(-10.0, MatchAll(definition, Event(EventTypes.CompanionShutdown, SelfId, null, Now))[CombatImpacts.ShutDown], 6);
        Assert.Equal(-15.0, MatchAll(definition, Event(EventTypes.EntityDied, OwnerId, "z1", Now, type: "minecraft:player", otherType: "minecraft:zombie"))[CombatImpacts.OwnerDied], 6);

        var fall = MatchAll(definition, Event(EventTypes.EntityDamaged, SelfId, null, Now, amount: 2, cause: "minecraft:fall"));
        Assert.Equal(-2.0, fall[CombatImpacts.Fell], 6);
        Assert.Equal(-1.0, fall[CombatImpacts.SelfHurt], 6);

        var lava = MatchAll(definition, Event(EventTypes.EntityDamaged, SelfId, null, Now, amount: 4, cause: "minecraft:lava"));
        Assert.Equal(-5.0, lava[CombatImpacts.Lava], 6);
        Assert.False(lava.ContainsKey(CombatImpacts.Fell));
    }

    [Fact]
    public void Impacts_ContinuousOwnerLowHealthAndFar()
    {
        var definition = Definition();
        var lowOwner = definition.Impacts.Single(i => i.Id == CombatImpacts.OwnerLowHealth);
        var far = definition.Impacts.Single(i => i.Id == CombatImpacts.FarFromOwner);

        Assert.Equal(-0.1, lowOwner.PerSecond!.Value, 6);
        Assert.True(lowOwner.While!(CompanionSensing.Build(CreeperScene() with { Owner = Owner(health: 4) })));
        Assert.False(lowOwner.While!(CompanionSensing.Build(CreeperScene())));

        Assert.Equal(-0.05, far.PerSecond!.Value, 6);
        Assert.True(far.While!(CompanionSensing.Build(CreeperScene() with { Owner = Owner(z: 40) })));
        Assert.False(far.While!(CompanionSensing.Build(CreeperScene())));
    }

    // ------------------------------------------------------------------ apoio

    private sealed class TestReflex : MinecraftCompanionReflex
    {
        protected override Func<ScriptContext, string?>? CompanionSelector => _ => "outro-parceiro";

        protected override void Adjust(ReflexBuilder<CompanionSense> r, ScriptContext ctx)
        {
            r.Subject(_ => "outro-parceiro");
            r.Prior("ameaca_tipo=creeper", CombatActions.Retreat, 5);
            r.Training(true);
            r.Choose(c => c.Motor(sessionOfBrain: "parceiro").Role("teste"));
        }
    }

    private static ReflexDefinition Definition()
    {
        var r = new ReflexBuilder<CompanionSense>();
        r.Perception(MinecraftLearning.CombatPerception);
        r.Actions(MinecraftLearning.CompanionCombatActions);
        r.Impacts(MinecraftLearning.CompanionImpacts);
        MinecraftLearning.UseDefaults(r);
        return r.Build();
    }

    /// <summary>As características presentes (nome → valor), como o núcleo calcula.</summary>
    private static Dictionary<string, string> Features(ReflexDefinition definition, CompanionSense sense) =>
        definition.Features
            .Select(f => (f.Name, Value: f.Evaluate(sense)))
            .Where(f => f.Value is not null)
            .ToDictionary(f => f.Name, f => f.Value!, StringComparer.Ordinal);

    /// <summary>"rótulo: valor[ unidade]" na ordem declarada (a ordem e os rótulos da frase canônica).</summary>
    private static string Phrase(ReflexDefinition definition, CompanionSense sense)
    {
        var parts = definition.Features
            .Select(f => (f.Label, f.Unit, Value: f.Evaluate(sense)))
            .Where(f => f.Value is not null)
            .Select(f => f.Unit is null ? $"{f.Label}: {f.Value}" : $"{f.Label}: {f.Value} {f.Unit}")
            .Concat(definition.Describers.Select(d => d(sense)).Where(t => !string.IsNullOrEmpty(t)).Select(t => t!));
        return string.Join("; ", parts);
    }

    private static bool Allowed(ReflexDefinition definition, string action, CompanionSense sense) =>
        definition.Actions.Single(a => a.Name == action).When is not { } when || when(sense);

    /// <summary>
    /// Casa um evento com cada impacto por evento da tabela, pela regra do contrato (§9.1): Victim = source,
    /// Attacker = target, TargetCategory/TargetType = a OUTRA entidade (o tipo vem de <c>data.type</c> para o source e
    /// de <c>attacker_type</c>/<c>killer_type</c>/<c>target_type</c> para o target, como o mod manda), valor =
    /// PerAmount × amount (com teto Max) ou Value.
    /// </summary>
    private static Dictionary<string, double> MatchAll(ReflexDefinition definition, GameEvent e)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var impact in definition.Impacts.Where(i => i.EventType is not null))
        {
            if (Match(definition, impact, e) is { } value)
            {
                result[impact.Id] = value;
            }
        }

        return result;
    }

    private static double? Match(ReflexDefinition definition, ImpactDefinition impact, GameEvent e)
    {
        if (!EventTypes.Matches(e.Type, impact.EventType!))
        {
            return null;
        }

        if (impact.Victim is { } victim && !IsWho(victim, e.SourceId))
        {
            return null;
        }

        if (impact.Attacker is { } attacker && !IsWho(attacker, e.TargetId))
        {
            return null;
        }

        if (impact.TargetCategory is not null || impact.TargetType is not null)
        {
            var otherIsSource = impact.Attacker is not null && impact.Victim is null;
            var otherType = otherIsSource
                ? e.GetString("type")
                : e.GetString(e.Type == EventTypes.EntityDied ? "killer_type" : e.Type == EventTypes.EntityTargetChanged ? "target_type" : "attacker_type");
            if (otherType is null
                || (impact.TargetType is { } type && !string.Equals(type, otherType, StringComparison.Ordinal))
                || (impact.TargetCategory is { } category && definition.Categorize?.Invoke(otherType) != category))
            {
                return null;
            }
        }

        if (impact.Where is { } where && !where(e))
        {
            return null;
        }

        var value = impact.PerAmount is { } per ? per * (e.GetDouble(impact.AmountKey) ?? 0) : impact.Value ?? 0;
        return impact.Max is { } max ? Math.Clamp(value, -max, max) : value;
    }

    private static bool IsWho(Who who, string id) => who switch
    {
        Who.Any => true,
        Who.Self => id == SelfId,
        Who.Owner => id == OwnerId,
        _ => false,
    };

    private static CompanionReading CreeperScene(bool night = false) => new()
    {
        Self = Companion(health: 10),
        Owner = Owner(),
        Nearby = [Creeper(swelling: true)],
        Inventory = new InventoryState
        {
            MainHand = Item("minecraft:iron_sword", "sword", "melee", "weapon"),
            OffHand = Item("minecraft:shield", "shield"),
        },
        IsNight = night,
        Now = Now,
    };

    private static EntityState Companion(double health)
    {
        var state = new EntityState
        {
            Ref = new EntityRef { Id = SelfId },
            Type = MobKinds.CompanionType,
            Name = "Nova",
            Position = new Vec3(0, 64, 0),
            Rotation = new Rotation(0, 0),
            Health = health,
            MaxHealth = 20,
            Alive = true,
            Tags = { EntityTags.Companion },
        };
        state.Extra["owner"] = Value.From(OwnerId);
        state.Extra["in_water"] = Value.From(false);
        return state;
    }

    private static EntityState Owner(double health = 18, double z = 5) => new()
    {
        Ref = new EntityRef { Id = OwnerId },
        Type = MobKinds.PlayerType,
        Name = "Pedro",
        Position = new Vec3(0, 64, z),
        Health = health,
        MaxHealth = 20,
        Alive = true,
        Tags = { EntityTags.Player, EntityTags.Local },
    };

    private static EntityState Creeper(bool swelling)
    {
        var creeper = Mob("creeper-1", "minecraft:creeper", new Vec3(0, 64, -3), target: SelfId);
        creeper.Extra["swelling"] = Value.From(swelling);
        return creeper;
    }

    private static EntityState Mob(string id, string type, Vec3 position, bool angry = false, string? target = null)
    {
        var mob = new EntityState
        {
            Ref = new EntityRef { Id = id },
            Type = type,
            Position = position,
            Health = 20,
            MaxHealth = 20,
            Alive = true,
            Tags = { EntityTags.Npc, MobKinds.IsHostile(type) ? EntityTags.Hostile : EntityTags.Passive },
        };
        mob.Extra["angry"] = Value.From(angry || target is not null);
        if (target is not null)
        {
            mob.Target = new EntityRef { Id = target };
        }

        return mob;
    }

    private static InventoryItem Item(string id, params string[] kinds) => Item(id, 1, kinds);

    private static InventoryItem Item(string id, int count, params string[] kinds)
    {
        var item = new InventoryItem { Id = id, Count = count, Slot = -1 };
        item.Kinds.AddRange(kinds);
        return item;
    }

    /// <summary>
    /// Um evento como o mod manda: <paramref name="type"/> = tipo do source (<c>data.type</c>) e
    /// <paramref name="otherType"/> = tipo do target (<c>attacker_type</c>, <c>killer_type</c> ou <c>target_type</c>).
    /// </summary>
    private static GameEvent Event(
        string eventType,
        string? source,
        string? target,
        DateTimeOffset at,
        double? amount = null,
        string? cause = null,
        string? type = null,
        string? otherType = null)
    {
        var raw = new Event { Type = eventType, Session = "minecraft-1", TimestampMs = at.ToUnixTimeMilliseconds() };
        if (source is not null)
        {
            raw.Source = new EntityRef { Id = source };
        }

        if (target is not null)
        {
            raw.Target = new EntityRef { Id = target };
        }

        if (amount is { } a)
        {
            raw.Data["amount"] = Value.From(a);
        }

        if (cause is not null)
        {
            raw.Data["cause"] = Value.From(cause);
        }

        if (type is not null)
        {
            raw.Data["type"] = Value.From(type);
        }

        if (otherType is not null)
        {
            var key = eventType == EventTypes.EntityDied ? "killer_type" : eventType == EventTypes.EntityTargetChanged ? "target_type" : "attacker_type";
            raw.Data[key] = Value.From(otherType);
        }

        return new GameEvent(raw);
    }
}
