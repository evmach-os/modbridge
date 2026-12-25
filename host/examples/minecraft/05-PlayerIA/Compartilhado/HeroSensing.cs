// HeroSensing — a PERCEPÇÃO do reflexo de combate do JOGADOR (nível 1): o que ele sente num tique (250 ms).
//
// O pacote pronto do Minecraft (ModBridge.Scripting.Minecraft) é do PARCEIRO (o companheiro do ModBridge); aqui está a
// versão do protagonista, com as MESMAS características e rótulos onde fazem sentido (ameaca_tipo, ameaca_distancia,
// minha_vida...) — assim a frase canônica que vai ao nível 2 (motor) se parece com a do parceiro — e algumas próprias do
// jogador: fome, comida à mão, escudo na mão secundária e "atirador puxando o arco" (o caso do esqueleto, do 05 simples).
//
// A ameaça escolhida é a mais urgente: quem me bateu há pouco, o creeper chiando, quem mira em mim, a mais perto — hostis
// sempre; provocáveis (enderman, lobo, golem...) só bravos comigo; passivos só se me bateram. Outros jogadores e
// companheiros nunca viram ameaça (não ataco gente).
// Leitura: player.query (vida, posição, para onde olha) + npc.query (os mobs a até 16 m, 20 m à noite) a cada tique; o
// inventário vem do Principal (Hero.Inventory, relido a cada 1 s). Sem o jogador (ou morto), a percepção não devolve nada e
// o reflexo não age.

using ModBridge.Scripting.Minecraft;

/// <summary>O que o jogador percebe num tique do reflexo.</summary>
public sealed record HeroSense
{
    public required string Id { get; init; }

    public double HealthPct { get; init; } = 1;

    public Vec3? Position { get; init; }

    public double Yaw { get; init; }

    /// <summary>Fome de 0 a 20 (sem fome no jogo: 20).</summary>
    public double Food { get; init; } = 20;

    public bool HasHunger { get; init; }

    public HeroThreat? Threat { get; init; }

    public int ThreatCount { get; init; }

    public bool IsNight { get; init; }

    public bool AttackedRecently { get; init; }

    public string? LastAttackerId { get; init; }

    /// <summary>O que está na mão (espada, machado, arco, nada, outro — os valores de CompanionHands).</summary>
    public string Hand { get; init; } = CompanionHands.Empty;

    public bool ShieldInOffhand { get; init; }

    public bool HasSword { get; init; }

    public bool HasBow { get; init; }

    public int Arrows { get; init; }

    /// <summary>Comida na barra ou na mão secundária (dá para comer sem abrir o inventário).</summary>
    public bool HasFood { get; init; }

    /// <summary>O jogo deixa ler a barra e trocar o item da mão (player.inventory + player.equip)?</summary>
    public bool HasKit { get; init; }

    /// <summary>Parado à toa: sem plano andando, sem se mexer, sem perigo (Compartilhado/PlayerIdle.cs; impacto "parado").</summary>
    public bool Idle { get; init; }

    /// <summary>Fechado no abrigo no escuro (impacto "abrigo_noite": pesa bem menos que "parado").</summary>
    public bool ShelteredInDark { get; init; }

    public bool CanShoot => HasKit && HasBow && Arrows > 0;
}

/// <summary>A ameaça escolhida pela percepção.</summary>
public sealed record HeroThreat
{
    public required string Id { get; init; }

    public required string Type { get; init; }

    public required string Category { get; init; }

    public double Distance { get; init; }

    public bool Behind { get; init; }

    public Vec3? Position { get; init; }

    /// <summary>Em quem mira: "mim", "outro" ou "ninguem" (os valores de ThreatAims).</summary>
    public string Aim { get; init; } = ThreatAims.Nobody;

    public bool Swelling { get; init; }

    public bool Angry { get; init; }

    public bool AttackedMe { get; init; }

    /// <summary>Atira de longe (esqueleto, errante, saqueador... ou arco/besta na mão).</summary>
    public bool Archer { get; init; }

    /// <summary>Atirador PUXANDO a arma contra mim agora.</summary>
    public bool Drawing { get; init; }

    public string ShortType => MobKinds.ShortName(Type);

    /// <summary>Dá para atacar sem culpa (não é jogador nem companheiro)?</summary>
    public bool CanBeAttacked => Category is not (MobKinds.Jogador or MobKinds.Parceiro);
}

public static class HeroSensing
{
    /// <summary>Faixas da fome (0 a 20): 0-6 (faminto), 6-14, 14-20.</summary>
    public static readonly double[] FoodEdges = [0, 6, 14, 20];

    /// <summary>Até onde olha de dia e à noite (m).</summary>
    public const double Radius = 16;

    public const double NightRadius = 20;

    private static readonly HashSet<string> ArcherTypes = new(StringComparer.Ordinal)
    {
        "minecraft:skeleton", "minecraft:stray", "minecraft:bogged", "minecraft:parched", "minecraft:pillager",
    };

    /// <summary>A percepção do reflexo (características, combinação, chave, perigo crítico, quem é quem).</summary>
    public static ModBridge.Scripting.Perception<HeroSense> CreatePerception()
    {
        var p = ModBridge.Scripting.Perception<HeroSense>.Create(ReadAsync);

        // A ordem aqui é a ordem da frase canônica (nível 2): ameaça, eu, equipamento, lugar.
        p.Category(CombatFeatures.ThreatType, s => s.Threat?.ShortType, "ameaça")
         .Category(CombatFeatures.ThreatCategory, s => s.Threat?.Category, "tipo da ameaça")
         .Buckets(CombatFeatures.ThreatDistance, s => s.Threat?.Distance, MinecraftLearning.ThreatDistanceEdges, "distância da ameaça", "blocos")
         .Category(CombatFeatures.ThreatDirection, s => s.Threat is null ? null : s.Threat.Behind ? ThreatDirections.Behind : ThreatDirections.Front, "direção da ameaça")
         .Category(CombatFeatures.ThreatCount, s => s.ThreatCount switch { <= 0 => null, 1 => "1", 2 => "2", _ => "3+" }, "ameaças por perto")
         .Category(CombatFeatures.ThreatAim, s => s.Threat?.Aim, "a ameaça mira em")
         .Flag(CombatFeatures.CreeperSwelling, s => s.Threat is { ShortType: "creeper" } t ? t.Swelling : null, "creeper chiando")
         .Flag(HeroFeatures.ArcherDrawing, s => s.Threat is { Archer: true } t ? t.Drawing : null, "atirador puxando o arco")
         .Buckets(CombatFeatures.MyHealth, s => Math.Clamp(s.HealthPct * 100, 0, 99.9), MinecraftLearning.HealthEdges, "minha vida", "%")
         .Flag(CombatFeatures.MeAttacked, s => s.AttackedRecently, "levei golpe agora")
         .Buckets(HeroFeatures.Hunger, s => s.HasHunger ? Math.Clamp(s.Food, 0, 19.9) : null, FoodEdges, "fome", "de 20")
         .Flag(CombatFeatures.Night, s => s.IsNight, "noite")
         .Category(CombatFeatures.Hand, s => s.Hand, "mão")
         .Flag(CombatFeatures.Shield, s => s.ShieldInOffhand, "escudo na mão secundária")
         .Flag(CombatFeatures.BowAndArrows, s => s.CanShoot, "arco e flechas")
         .Flag(HeroFeatures.FoodAtHand, s => s.HasFood, "comida à mão")
         .Cross(CombatFeatures.ThreatType, CombatFeatures.ThreatDistance)
         .Key(CombatFeatures.ThreatType, CombatFeatures.ThreatCategory, CombatFeatures.ThreatDistance, CombatFeatures.CreeperSwelling, CombatFeatures.MyHealth)
         .Describe(s => s.Threat is { CanBeAttacked: false } ? "quem está perto é um jogador ou companheiro" : null)
         .Critical(s => s.HealthPct < MinecraftLearning.CriticalHealth)
         .Entities(s => new[] { s.Threat?.Id, s.LastAttackerId }.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal))
         .Subject(s => s.Id)
         .Categorize(type => MobKinds.Category(type));
        return p;
    }

    /// <summary>Lê o jogo e monta o que ele sente (nulo = sem jogador, morto ou sem player.query: o reflexo não age).</summary>
    public static async Task<HeroSense?> ReadAsync(ScriptContext ctx, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        if (Hero.PlayerId is not { } id || !caps.Has(CapabilityNames.PlayerQuery))
        {
            return null;
        }

        EntityState me;
        try
        {
            me = await ctx.Session.Player.GetAsync(id, ct);
        }
        catch (ModBridgeException)
        {
            return null;
        }

        Hero.Observe(me);
        if (!me.Alive || me.Position is null)
        {
            return null;
        }

        var night = Hero.IsNight;
        IReadOnlyList<EntityState> npcs = [];
        if (caps.Has(CapabilityNames.NpcQuery))
        {
            try
            {
                npcs = await ctx.Session.Npcs.ListAsync(near: me.Position, radius: night ? NightRadius : Radius, ct: ct);
            }
            catch (ModBridgeException)
            {
                // Sem enxergar agora: só o que se sabe do próprio jogador.
            }
        }

        var attacker = Hero.RecentAttacker(TimeSpan.FromSeconds(8));
        var candidates = npcs
            .Select(n => Candidate(n, me, night, attacker))
            .Where(c => c is not null)
            .Select(c => c!.Value)
            .OrderBy(c => c.Rank)
            .ToList();
        var threat = candidates.FirstOrDefault().Threat;
        Hero.SeeThreats(threat?.Distance ?? double.PositiveInfinity, candidates.Count, threat?.Type);

        var inv = Hero.Inventory;
        var kit = caps.Has(CapabilityNames.PlayerInventory) && caps.Has(CapabilityNames.PlayerEquip);
        var (idle, shelteredInDark) = PlayerIdle.Classify(ctx, me.Position, threat is not null);
        return new HeroSense
        {
            Id = me.Id,
            HealthPct = me.MaxHealth > 0 ? me.HealthFraction : 1,
            Position = me.Position,
            Yaw = me.Rotation?.Yaw ?? 0,
            Food = inv is { HasHunger: true } ? inv.Food * Hero.FoodScale / inv.MaxFood : Hero.FoodScale,
            HasHunger = inv is { HasHunger: true },
            Threat = threat,
            ThreatCount = candidates.Count,
            IsNight = night,
            AttackedRecently = Hero.HurtWithin(TimeSpan.FromSeconds(5)),
            LastAttackerId = attacker,
            Hand = inv is null ? CompanionSensing.HandOf(me.Extra.TryGetValue("held_item", out var held) ? held.AsString() : null) : CompanionSensing.HandOf(inv.MainHand),
            ShieldInOffhand = inv?.OffHand is { } off && off.Is(ItemKinds.Shield),
            HasSword = inv?.FindInHotbar(ItemKinds.Sword) is not null,
            HasBow = inv?.FindInHotbar(ItemKinds.Bow) is not null,
            Arrows = inv?.CountOf(ItemKinds.Arrow) ?? 0,
            HasFood = inv is not null && (inv.FindInHotbar(ItemKinds.Food) is not null || inv.OffHand is { } o && o.Is(ItemKinds.Food)),
            HasKit = kit && inv is not null,
            Idle = idle,
            ShelteredInDark = shelteredInDark,
        };
    }

    // Uma ameaça possível e a urgência dela (menor = primeiro), ou nulo.
    private static (HeroThreat Threat, double Rank)? Candidate(EntityState e, EntityState me, bool night, string? attacker)
    {
        if (string.IsNullOrEmpty(e.Id) || e.Id == me.Id || !e.Alive || e.IsCompanion || e.IsPlayer)
        {
            return null;
        }

        var distance = me.DistanceTo(e);
        if (!double.IsFinite(distance))
        {
            return null;
        }

        var category = MobKinds.Category(e, night) ?? (e.IsHostile ? MobKinds.Hostil : MobKinds.Passivo);
        var attackedMe = e.Id == attacker;
        var targetId = e.Target is { IsEmpty: false } t ? t.Id : null;
        var aim = targetId is null ? ThreatAims.Nobody : targetId == me.Id ? ThreatAims.Me : ThreatAims.Other;
        var angry = Extra(e, "angry") == true || aim == ThreatAims.Me;
        switch (category)
        {
            case MobKinds.Hostil:
                break;
            case MobKinds.Provocavel when aim == ThreatAims.Me || attackedMe || (angry && distance <= 8):
                break;
            default:
                if (!attackedMe)
                {
                    return null;
                }

                break;
        }

        var held = e.Extra.TryGetValue("held_item", out var item) ? item.AsString() ?? string.Empty : string.Empty;
        var archer = ArcherTypes.Contains(e.Type) || held.EndsWith(":bow", StringComparison.Ordinal) || held.EndsWith(":crossbow", StringComparison.Ordinal);
        var drawing = archer && Extra(e, "using_item") == true && aim != ThreatAims.Other;
        var swelling = Extra(e, "swelling") == true;
        var threat = new HeroThreat
        {
            Id = e.Id,
            Type = string.IsNullOrEmpty(e.Type) ? "desconhecido" : e.Type,
            Category = category,
            Distance = distance,
            Behind = CompanionSensing.IsBehind(me.Position, me.Rotation?.Yaw ?? 0, e.Position),
            Position = e.Position,
            Aim = aim,
            Swelling = swelling,
            Angry = angry,
            AttackedMe = attackedMe,
            Archer = archer,
            Drawing = drawing,
        };
        var rank = distance - (attackedMe ? 6 : 0) - (swelling ? 6 : 0) - (aim == ThreatAims.Me ? 3 : 0) - (drawing ? 2 : 0);
        return (threat, rank);
    }

    private static bool? Extra(EntityState e, string key) => e.Extra.TryGetValue(key, out var value) ? value.AsBool() : null;
}

/// <summary>Características próprias do jogador (as outras são as de CombatFeatures, do pacote do Minecraft).</summary>
public static class HeroFeatures
{
    /// <summary>Fome em faixas (0-6, 6-14, 14-20).</summary>
    public const string Hunger = "fome";

    /// <summary>Comida na barra ou na mão secundária.</summary>
    public const string FoodAtHand = "comida";

    /// <summary>Atirador puxando o arco contra mim.</summary>
    public const string ArcherDrawing = "atirador_mirando";
}
