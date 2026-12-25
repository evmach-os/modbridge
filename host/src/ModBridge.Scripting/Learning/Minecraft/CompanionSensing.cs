using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Scripting.Minecraft;

/// <summary>
/// Os dados crus de um tique (o que veio do jogo), de onde <see cref="CompanionSensing.Build"/> monta o
/// <see cref="CompanionSense"/>. A percepção pronta preenche sozinha (com cache); um teste preenche à mão.
/// </summary>
public sealed record CompanionReading
{
    /// <summary>O estado do parceiro (<c>companion.spawn</c> → <c>ListCompanions</c>).</summary>
    public required EntityState Self { get; init; }

    /// <summary>O estado do dono (nulo = não está na sessão).</summary>
    public EntityState? Owner { get; init; }

    /// <summary>Mobs perto do parceiro (<c>npc.query</c>, raio ~24).</summary>
    public IReadOnlyList<EntityState> Nearby { get; init; } = [];

    /// <summary>Jogadores (<c>player.query</c>): só contam como ameaça se bateram no parceiro ou no dono.</summary>
    public IReadOnlyList<EntityState> Players { get; init; } = [];

    /// <summary>Todos os companheiros (para os aliados: os outros do mesmo dono).</summary>
    public IReadOnlyList<EntityState> Companions { get; init; } = [];

    /// <summary>O inventário do parceiro (<c>companion.inventory</c>); nulo = sem (a mão vem do <c>extra.held_item</c>).</summary>
    public InventoryState? Inventory { get; init; }

    /// <summary>Quem ele vê (linha de visada) ou ouve, agora ou há pouco; nulo = não sei (conta todos os de perto).</summary>
    public IReadOnlySet<string>? Perceived { get; init; }

    /// <summary>É noite? Nulo = não sei (vale dia, e a aranha conta como hostil).</summary>
    public bool? IsNight { get; init; }

    /// <summary>Hora do dia (ms desde o amanhecer), se o jogo informou.</summary>
    public long? TimeOfDayMs { get; init; }

    /// <summary>Memória curta do combate (quem bateu, quem mira em quem); nulo = só o estado.</summary>
    public CombatMemory? Combat { get; init; }

    /// <summary>O que o jogo deixa o parceiro fazer.</summary>
    public CompanionAbilities Abilities { get; init; } = CompanionAbilities.Default;

    /// <summary>Agora (para "recente").</summary>
    public DateTimeOffset Now { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Monta o <see cref="CompanionSense"/>: escolhe a ameaça (a mais urgente), lê vida, mão, escudo, arco, água, queda e
/// noite. <see cref="Build"/> é puro (dados prontos); <see cref="ReadAsync"/> lê o jogo pelas APIs do SDK com cache —
/// barato o bastante para rodar a cada ~150 ms por parceiro (listas de companheiros, jogadores e mobs: 120 ms;
/// inventário: 1 s; hora do dia: 5 s; consultas iguais de parceiros diferentes no mesmo instante são uma só).
/// </summary>
public static class CompanionSensing
{
    /// <summary>Até onde uma ameaça conta, de dia (blocos).</summary>
    public const double GuardRadius = 16;

    /// <summary>Até onde uma ameaça conta, à noite (blocos).</summary>
    public const double NightGuardRadius = 20;

    /// <summary>Um monstro que mira no dono e está a até isto dele (blocos) conta mesmo sem o parceiro ver.</summary>
    public const double OwnerCallRadius = 10;

    /// <summary>Raio da consulta de mobs em volta do parceiro (blocos).</summary>
    public const double QueryRadius = 24;

    /// <summary>Começo da noite (fração do dia do Minecraft: 13 000 de 24 000 ticks; 0 = amanhecer).</summary>
    public const double NightStarts = 13000.0 / 24000;

    /// <summary>Fim da noite (23 000 de 24 000 ticks).</summary>
    public const double NightEnds = 23000.0 / 24000;

    /// <summary>Um dia do Minecraft em ms (20 min).</summary>
    public const long MinecraftDayMs = 1_200_000;

    /// <summary>Monta a percepção a partir dos dados crus (puro: sem chamar o jogo).</summary>
    public static CompanionSense Build(CompanionReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        var now = reading.Now;
        var selfState = reading.Self;
        var combat = reading.Combat;
        var night = reading.IsNight;
        var ownerState = reading.Owner;

        var selfHit = combat?.LastHitOn(selfState.Id, now, CombatMemory.AttackerMemory);
        var ownerHit = ownerState is null ? null : combat?.LastHitOn(ownerState.Id, now, CombatMemory.AttackerMemory);

        var self = ReadSelf(selfState, reading.Inventory) with
        {
            AttackedRecently = selfHit is { } sh && now - sh.At <= CombatMemory.RecentAttack,
            LastAttackerId = selfHit?.AttackerId,
        };

        OwnerSense? owner = null;
        if (ownerState is not null)
        {
            owner = new OwnerSense
            {
                Id = ownerState.Id,
                Name = ownerState.Name ?? string.Empty,
                Distance = selfState.DistanceTo(ownerState),
                HealthPct = ownerState.MaxHealth > 0 ? ownerState.HealthFraction : 1,
                Position = ownerState.Position,
                AttackedRecently = ownerHit is { } oh && now - oh.At <= CombatMemory.RecentAttack,
                LastAttackerId = ownerHit?.AttackerId,
                Dead = !ownerState.Alive || (ownerState.MaxHealth > 0 && ownerState.Health <= 0),
            };
        }

        var attackers = new HashSet<string>(StringComparer.Ordinal);
        if (selfHit is { } a1)
        {
            attackers.Add(a1.AttackerId);
        }

        if (ownerHit is { } a2)
        {
            attackers.Add(a2.AttackerId);
        }

        var radius = night == true ? NightGuardRadius : GuardRadius;
        var candidates = new List<(ThreatSense Threat, double Rank)>();
        foreach (var npc in reading.Nearby)
        {
            if (Candidate(npc, selfState, owner, night, combat, now, attackers, radius, isPlayer: false, reading.Perceived) is { } c)
            {
                candidates.Add(c);
            }
        }

        foreach (var player in reading.Players)
        {
            // Jogador só é ameaça se bateu no parceiro ou no dono há pouco (o dono batendo no parceiro conta, mas
            // vem por último e nunca pode ser atacado).
            if (attackers.Contains(player.Id)
                && Candidate(player, selfState, owner, night, combat, now, attackers, radius, isPlayer: true, perceived: null) is { } c)
            {
                candidates.Add(c);
            }
        }

        var threat = candidates.Count == 0 ? null : candidates.MinBy(c => c.Rank).Threat;
        var ownerId = owner?.Id;
        var allies = reading.Companions
            .Where(c => c.Id != selfState.Id && !string.IsNullOrEmpty(c.Id)
                        && (ownerId is null || OwnerOf(c) is not { } o || o == ownerId))
            .Select(c => c.Id)
            .ToList();

        return new CompanionSense
        {
            Self = self,
            Owner = owner,
            Threat = threat,
            ThreatCount = candidates.Count(c => !c.Threat.IsOwner),
            World = new WorldSense { IsNight = night == true, TimeOfDayMs = reading.TimeOfDayMs },
            Allies = allies,
            Abilities = reading.Abilities,
            At = now,
        };
    }

    /// <summary>
    /// Lê o jogo e monta a percepção. <paramref name="companionId"/> escolhe o parceiro (nulo ou vazio no retorno =
    /// automático: o companheiro do dono mais perto dele); <paramref name="ownerId"/> escolhe o dono (nulo = o do
    /// companheiro, <c>extra.owner</c>, senão o jogador local). Nulo = nada a perceber (sem parceiro, sem
    /// <c>companion.spawn</c>, o parceiro sumiu).
    /// </summary>
    public static async Task<CompanionSense?> ReadAsync(
        ScriptContext ctx,
        Func<ScriptContext, string?>? companionId,
        Func<ScriptContext, string?>? ownerId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var session = ctx.Session;
        var caps = session.Capabilities;
        if (!caps.Has(CapabilityNames.CompanionSpawn))
        {
            return null;
        }

        var cache = SenseCache.For(session);
        var combat = CombatMemory.For(session.Id);
        combat.EnsureListening(ctx);

        var wantedCompanion = companionId?.Invoke(ctx);
        var wantedOwner = ownerId?.Invoke(ctx);
        if (companionId is not null && string.IsNullOrEmpty(wantedCompanion))
        {
            return null; // o projeto diz quem é o parceiro e ainda não tem (não chegou, ou caiu)
        }

        // Cada consulta espera um tique do servidor (~50 ms): as independentes vão JUNTAS (1ª leva: parceiros, jogadores e
        // mundo; 2ª leva: entidades perto e mochila, que dependem de quem ele é). Em série, um tique levava ~350 ms.
        var worldTask = caps.Has(CapabilityNames.WorldQuery)
            ? TryAsync(cache.World.GetAsync(c => session.World.GetAsync(ct: c)), ct)
            : Task.FromResult<WorldState?>(null);
        IReadOnlyList<EntityState> companions;
        IReadOnlyList<EntityState> players;
        try
        {
            var companionsTask = cache.Companions.GetAsync(c => session.Companions.ListAsync(c)).WaitAsync(ct);
            var playersTask = caps.Has(CapabilityNames.PlayerQuery)
                ? cache.Players.GetAsync(c => session.Player.GetPlayersAsync(c)).WaitAsync(ct)
                : Task.FromResult<IReadOnlyList<EntityState>>([]);
            companions = await companionsTask.ConfigureAwait(false);
            players = await playersTask.ConfigureAwait(false);
        }
        catch (ModBridgeException)
        {
            return null; // o jogo não respondeu (lado fora, sessão caindo): nada a perceber neste tique
        }

        var localId = (players.FirstOrDefault(p => p.IsLocal) ?? players.FirstOrDefault())?.Id;
        var self = PickSelf(companions, players, wantedCompanion, wantedOwner ?? localId);
        if (self is null)
        {
            return null;
        }

        var ownerKey = !string.IsNullOrEmpty(wantedOwner) ? wantedOwner : OwnerOf(self) ?? localId;
        var owner = string.IsNullOrEmpty(ownerKey) ? null : players.FirstOrDefault(p => p.Id == ownerKey);

        var nearbyTask = caps.Has(CapabilityNames.NpcQuery) && self.Position is { } here
            ? TryAsync(cache.NearbyOf(self.Id).GetAsync(c => session.Npcs.ListAsync(near: here, radius: QueryRadius, ct: c)), ct)
            : Task.FromResult<IReadOnlyList<EntityState>?>(null);
        var inventoryTask = caps.Has(CapabilityNames.CompanionInventory) && !self.IsShutDown
            ? TryAsync(cache.InventoryOf(self.Id).GetAsync(c => session.Companions.GetInventoryAsync(self.Id, c)), ct)
            : Task.FromResult<InventoryState?>(null);
        var perceptionTask = caps.Has(CapabilityNames.PerceptionVision)
            ? TryAsync(cache.PerceptionOf(self.Id).GetAsync(c => session.Perception.GetAsync(self.Id, c)), ct)
            : Task.FromResult<PerceptionReport?>(null);
        IReadOnlyList<EntityState> nearby = await nearbyTask.ConfigureAwait(false) ?? Array.Empty<EntityState>();
        var inventory = await inventoryTask.ConfigureAwait(false);
        var world = await worldTask.ConfigureAwait(false);
        var perceived = await perceptionTask.ConfigureAwait(false) is { } report
            ? cache.Remember(
                self.Id,
                report.Seen.Where(s => s.LineOfSight && s.Entity is not null).Select(s => s.Entity.Id)
                    .Concat(report.Heard.Where(h => !string.IsNullOrEmpty(h.Source?.Id)).Select(h => h.Source.Id)),
                DateTimeOffset.UtcNow)
            : null;

        return Build(new CompanionReading
        {
            Self = self,
            Owner = owner,
            Nearby = nearby,
            Players = players,
            Companions = companions,
            Inventory = inventory,
            IsNight = world is null ? null : IsNightTime(world.TimeOfDayMs, world.DayLengthMs),
            TimeOfDayMs = world?.TimeOfDayMs,
            Combat = combat,
            Perceived = perceived,
            Abilities = CompanionAbilities.From(caps),
            Now = DateTimeOffset.UtcNow,
        });
    }

    /// <summary>Esquece o inventário guardado do parceiro (depois de equipar, para o próximo tique ver a mão nova).</summary>
    public static void ForgetInventory(ScriptContext ctx, string companionId)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        SenseCache.For(ctx.Session).InventoryOf(companionId).Invalidate();
    }

    /// <summary>É noite? (fração do dia entre 13 000 e 23 000 ticks do Minecraft; 0 = amanhecer.)</summary>
    public static bool IsNightTime(long timeOfDayMs, long dayLengthMs)
    {
        var length = dayLengthMs > 0 ? dayLengthMs : MinecraftDayMs;
        var fraction = (double)(((timeOfDayMs % length) + length) % length) / length;
        return fraction >= NightStarts && fraction < NightEnds;
    }

    /// <summary>
    /// A <paramref name="other"/> está atrás de quem está em <paramref name="from"/> olhando para
    /// <paramref name="yaw"/> (graus do Minecraft: a frente é (−sen yaw, 0, cos yaw))? Na mesma posição = na frente.
    /// </summary>
    public static bool IsBehind(Vec3? from, double yaw, Vec3? other)
    {
        if (from is null || other is null)
        {
            return false;
        }

        var radians = yaw * Math.PI / 180.0;
        var forwardX = -Math.Sin(radians);
        var forwardZ = Math.Cos(radians);
        var dx = other.X - from.X;
        var dz = other.Z - from.Z;
        return (dx * forwardX) + (dz * forwardZ) < -1e-6;
    }

    /// <summary>O que está na mão, pelo item do inventário: espada, machado, arco, nada ou outro.</summary>
    public static string HandOf(InventoryItem? item)
    {
        if (item is null || item.IsEmpty)
        {
            return CompanionHands.Empty;
        }

        if (item.Is(ItemKinds.Sword))
        {
            return CompanionHands.Sword;
        }

        if (item.Is(ItemKinds.Axe))
        {
            return CompanionHands.Axe;
        }

        return item.Is(ItemKinds.Bow) || item.Is(ItemKinds.Crossbow) ? CompanionHands.Bow : HandOf(item.Id);
    }

    /// <summary>O que está na mão, pelo id do item (<c>extra.held_item</c>): espada, machado, arco, nada ou outro.</summary>
    public static string HandOf(string? itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId))
        {
            return CompanionHands.Empty;
        }

        var id = itemId.Trim().ToLowerInvariant();
        if (id.EndsWith("_sword", StringComparison.Ordinal) || id.EndsWith(":sword", StringComparison.Ordinal))
        {
            return CompanionHands.Sword;
        }

        if (id.EndsWith("_axe", StringComparison.Ordinal) || id.EndsWith(":axe", StringComparison.Ordinal))
        {
            return CompanionHands.Axe;
        }

        return id.EndsWith(":bow", StringComparison.Ordinal) || id.EndsWith("crossbow", StringComparison.Ordinal)
            ? CompanionHands.Bow
            : CompanionHands.Other;
    }

    // ------------------------------------------------------------------ interno

    private static SelfSense ReadSelf(EntityState state, InventoryState? inventory)
    {
        var self = new SelfSense
        {
            Id = state.Id,
            Name = state.Name ?? string.Empty,
            HealthPct = state.MaxHealth > 0 ? state.HealthFraction : 1,
            ShutDown = state.IsShutDown,
            Position = state.Position,
            Yaw = state.Rotation?.Yaw ?? 0,
            InWater = ExtraBool(state, "in_water") == true,
            InLava = ExtraBool(state, "in_lava"),
            WaterNear = ExtraBool(state, "water_near"),
            WaterPosition = state.Extra.TryGetValue("water_pos", out var water) ? water.AsVec3() : null,
            DropNear = ExtraBool(state, "drop_near"),
            LavaNear = ExtraBool(state, "lava_near"),
        };

        if (inventory is null)
        {
            var held = ExtraString(state, "held_item");
            var offhand = ExtraString(state, "offhand_item");
            var shieldInHand = offhand?.EndsWith("shield", StringComparison.OrdinalIgnoreCase) == true;
            var hand = HandOf(held);
            return self with
            {
                Hand = hand,
                HasShield = shieldInHand,
                ShieldInHand = shieldInHand,
                ShieldItem = shieldInHand ? offhand : null,
                HasBow = hand == CompanionHands.Bow,
                BowItem = hand == CompanionHands.Bow ? held : null,
                MeleeWeapon = hand is CompanionHands.Sword or CompanionHands.Axe ? held : null,
            };
        }

        var carried = Carried(inventory).ToList();
        var shield = inventory.OffHand is { } off && off.Is(ItemKinds.Shield)
            ? off
            : carried.FirstOrDefault(i => i.Is(ItemKinds.Shield));
        var bow = inventory.MainHand is { } main && main.Is(ItemKinds.Bow)
            ? main
            : carried.FirstOrDefault(i => i.Is(ItemKinds.Bow));
        var melee = carried.FirstOrDefault(i => i.Is(ItemKinds.Sword))
                    ?? carried.FirstOrDefault(i => i.Is(ItemKinds.Axe))
                    ?? carried.FirstOrDefault(i => i.Is(ItemKinds.Melee) && !i.Is(ItemKinds.Ranged));
        return self with
        {
            Hand = HandOf(inventory.MainHand),
            HasShield = shield is not null,
            ShieldInHand = inventory.OffHand is { } o && o.Is(ItemKinds.Shield),
            ShieldItem = shield?.Id,
            HasBow = bow is not null,
            BowItem = bow?.Id,
            Arrows = inventory.CountOf(ItemKinds.Arrow),
            MeleeWeapon = melee?.Id,
        };
    }

    private static (ThreatSense Threat, double Rank)? Candidate(
        EntityState e,
        EntityState self,
        OwnerSense? owner,
        bool? night,
        CombatMemory? combat,
        DateTimeOffset now,
        HashSet<string> attackers,
        double radius,
        bool isPlayer,
        IReadOnlySet<string>? perceived)
    {
        if (string.IsNullOrEmpty(e.Id) || e.Id == self.Id || !e.Alive || e.IsCompanion)
        {
            return null;
        }

        var isOwner = owner is not null && e.Id == owner.Id;
        if (isOwner && !isPlayer)
        {
            return null;
        }

        var distance = self.DistanceTo(e);
        if (!double.IsFinite(distance) || distance > radius)
        {
            return null;
        }

        var category = isPlayer ? MobKinds.Jogador : MobKinds.Category(e, night);
        var attackedUs = attackers.Contains(e.Id);

        // Alvo: o do estado (Mob.getTarget) e, se o estado não trouxer, o último entity.target_changed recente.
        var targetId = e.Target is { IsEmpty: false } t ? t.Id : null;
        if (targetId is null && combat is not null && combat.TryGetTarget(e.Id, now, CombatMemory.TargetMemory, out var evTarget))
        {
            targetId = evTarget;
        }

        var aim = targetId is null ? ThreatAims.Nobody
            : targetId == self.Id ? ThreatAims.Me
            : owner is not null && targetId == owner.Id ? ThreatAims.Owner
            : ThreatAims.Other;
        var targetsUs = aim is ThreatAims.Me or ThreatAims.Owner;
        var angry = ExtraBool(e, "angry") == true || targetsUs;
        var swelling = ExtraBool(e, "swelling") == true;

        switch (category)
        {
            case MobKinds.Hostil:
            case MobKinds.Jogador:
                break;
            case MobKinds.Provocavel:
                // Provocável calmo não é ameaça (o lobo do dono, o golem da vila): só bravo com a gente ou se bateu.
                if (!targetsUs && !attackedUs && !(angry && distance <= 8 && aim == ThreatAims.Nobody))
                {
                    return null;
                }

                break;
            default:
                if (!attackedUs)
                {
                    return null; // passivo, parceiro ou desconhecido: só se bateu na gente
                }

                category ??= MobKinds.Passivo;
                break;
        }

        // Atrás da parede não conta, a não ser que tenha batido em nós ou já esteja em cima do dono (ele grita por ajuda).
        var ownerDistance = owner is { Dead: false, Position: { } ownerAt } && e.Position is { } at ? ownerAt.DistanceTo(at) : distance;
        if (perceived is not null && !perceived.Contains(e.Id) && !attackedUs && !(aim == ThreatAims.Owner && ownerDistance <= OwnerCallRadius))
        {
            return null;
        }

        var threat = new ThreatSense
        {
            Id = e.Id,
            Type = string.IsNullOrEmpty(e.Type) ? (isPlayer ? MobKinds.PlayerType : "desconhecido") : e.Type,
            Name = e.Name ?? string.Empty,
            Category = category,
            Distance = distance,
            Behind = IsBehind(self.Position, self.Rotation?.Yaw ?? 0, e.Position),
            Position = e.Position,
            TargetId = targetId,
            Aim = aim,
            Swelling = swelling,
            Angry = angry,
            AttackedUs = attackedUs,
            IsOwner = isOwner,
            IsPlayer = isPlayer,
        };

        // Urgência: menor = primeiro. Quem bateu e o creeper chiando passam na frente; quem mira na gente também; o
        // dono (que bateu no parceiro) só se não houver mais nada. A distância que conta é a até quem está mais perto
        // dela, eu ou o dono: o monstro colado no dono vem antes do que está só perto de mim.
        var rank = Math.Min(distance, ownerDistance)
                   - (attackedUs ? 6 : 0)
                   - (swelling ? 6 : 0)
                   - (targetsUs ? 3 : 0)
                   + (category == MobKinds.Provocavel && !targetsUs && !attackedUs ? 4 : 0)
                   + (isOwner ? 100 : 0);
        return (threat, rank);
    }

    private static EntityState? PickSelf(
        IReadOnlyList<EntityState> companions,
        IReadOnlyList<EntityState> players,
        string? wantedCompanion,
        string? ownerId)
    {
        if (!string.IsNullOrEmpty(wantedCompanion))
        {
            return companions.FirstOrDefault(c => c.Id == wantedCompanion);
        }

        var mine = companions.Where(c => ownerId is null || OwnerOf(c) is not { } o || o == ownerId).ToList();
        if (mine.Count <= 1)
        {
            return mine.FirstOrDefault();
        }

        var owner = ownerId is null ? null : players.FirstOrDefault(p => p.Id == ownerId);
        return owner is null ? mine[0] : mine.MinBy(c => c.DistanceTo(owner));
    }

    private static string? OwnerOf(EntityState companion)
    {
        var owner = ExtraString(companion, "owner");
        return string.IsNullOrEmpty(owner) ? null : owner;
    }

    private static IEnumerable<InventoryItem> Carried(InventoryState inventory)
    {
        if (inventory.MainHand is { IsEmpty: false } main)
        {
            yield return main;
        }

        if (inventory.OffHand is { IsEmpty: false } off)
        {
            yield return off;
        }

        foreach (var item in inventory.Hotbar.Concat(inventory.Backpack))
        {
            if (!item.IsEmpty)
            {
                yield return item;
            }
        }
    }

    private static bool? ExtraBool(EntityState state, string key) =>
        state.Extra.TryGetValue(key, out var value) ? value.AsBool() : null;

    private static string? ExtraString(EntityState state, string key) =>
        state.Extra.TryGetValue(key, out var value) ? value.AsString() : null;

    private static async Task<T?> TryAsync<T>(Task<T> task, CancellationToken ct)
        where T : class
    {
        try
        {
            return await task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ModBridgeException)
        {
            return null; // sem permissão, desligado, lado fora: o tique segue sem esse dado
        }
    }
}
