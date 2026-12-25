// Hero — o ESTADO COMPARTILHADO do protagonista (o próprio jogador que a IA controla) e os números do jogo.
//
// Quem escreve aqui:
// - Principal/PlayerPilot.cs: a cada 1 s a vida, a posição, o inventário e a fome (Hero.RefreshAsync); a cada 5 s, o dia
//   e a noite;
// - Compartilhado/HeroSensing.cs (a percepção do reflexo, a cada 250 ms): a ameaça mais perto e quantas há;
// - Eventos/entity.damaged/OnHurt.cs: quando levou dano e de quem;
// - as habilidades (Compartilhado/PlayerWork.cs): o inventário de novo depois de cada passo, o abrigo e a mesa colocados.
// Cada componente roda na sua fila (e os planos na deles), por isso tudo usa lock. O que precisa sobreviver a uma recarga
// (hot reload) vai para ctx.State ou para a memória (Compartilhado/PlayerMemory.cs) — campos estáticos começam de novo.
//
// O REFLEXO TEM A VEZ: enquanto o reflexo de combate (Reflexos/HeroReflex.cs, "jogador-combate") age — e por mais 3 s de
// calma —, o piloto automático não manda nada (WaitReflexCalmAsync) e o que estava andando é interrompido (o passo do
// plano espera e retoma). É assim que o nível 1 tem prioridade no perigo sem o plano "brigar" pelas teclas.
//
// Números do Minecraft: um dia = 24 000 ticks = 20 min (0 = amanhecer); noite de ~13 000 a ~23 000 ticks; entardecer a
// partir de ~11 800; fome de 0 a 20; vida do jogador 20 pontos (10 corações).

public static class Hero
{
    /// <summary>O agente dos planos (ctx.Plans.Start(Agent, ...)) — o jogador.</summary>
    public const string Agent = "jogador";

    /// <summary>O reflexo de combate (Reflexos/HeroReflex.cs).</summary>
    public const string ReflexName = "jogador-combate";

    /// <summary>Calma depois do reflexo antes de o piloto automático voltar.</summary>
    public static readonly TimeSpan ReflexCalm = TimeSpan.FromSeconds(3);

    public const double NightStarts = 13000.0 / 24000;
    public const double NightEnds = 23000.0 / 24000;
    public const double DuskStarts = 11800.0 / 24000;
    public const long MinecraftDayMs = 1_200_000;

    /// <summary>Fome na escala do Minecraft (0 a 20).</summary>
    public const double FoodScale = 20;

    private static readonly object Sync = new();
    private static readonly HashSet<string> Warned = new(StringComparer.Ordinal);

    private static string? _playerId;
    private static string _name = "jogador";
    private static double _health = 1;
    private static bool _underwater;
    private static double _air = 1;
    private static bool _dead;
    private static Vec3? _position;
    private static double _yaw;
    private static InventoryState? _inventory;
    private static bool _night;
    private static bool _dusk;
    private static bool _nightKnown;
    private static long? _day;
    private static DateTimeOffset _hurtAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _attackedAt = DateTimeOffset.MinValue;
    private static string? _attackerId;
    private static double _nearestThreat = double.PositiveInfinity;
    private static int _threatCount;
    private static string? _threatType;
    private static DateTimeOffset _threatsSeenAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _reflexSeenAt = DateTimeOffset.MinValue;
    private static bool _sheltered;
    private static List<Vec3> _shelterBlocks = [];

    // ------------------------------------------------------------------ quem e onde

    public static string? PlayerId
    {
        get { lock (Sync) { return _playerId; } }
        set { lock (Sync) { _playerId = value; } }
    }

    public static string Name
    {
        get { lock (Sync) { return _name; } }
    }

    /// <summary>Vida de 0 a 1 (última leitura).</summary>
    public static double Health
    {
        get { lock (Sync) { return _health; } }
    }

    public static bool Dead
    {
        get { lock (Sync) { return _dead; } }
    }

    /// <summary>Onde estão os pés (última leitura).</summary>
    public static Vec3? Position
    {
        get { lock (Sync) { return _position; } }
    }

    /// <summary>Para onde olha (graus do Minecraft: 0 = sul/+Z, 90 = oeste/−X).</summary>
    public static double Yaw
    {
        get { lock (Sync) { return _yaw; } }
    }

    /// <summary>Última leitura do inventário (barra, mãos, mochila, fome); nulo sem player.inventory.</summary>
    public static InventoryState? Inventory
    {
        get { lock (Sync) { return _inventory; } }
        set { lock (Sync) { _inventory = value; } }
    }

    /// <summary>Fome de 0 a 20 (20 = satisfeito; sem fome no jogo = 20).</summary>
    public static double FoodPoints
    {
        get
        {
            var inv = Inventory;
            return inv is { HasHunger: true } ? inv.Food * FoodScale / inv.MaxFood : FoodScale;
        }
    }

    public static bool IsNight
    {
        get { lock (Sync) { return _night; } }
    }

    /// <summary>Entardecer (perto da noite) ou noite.</summary>
    public static bool IsDusk
    {
        get { lock (Sync) { return _dusk; } }
    }

    /// <summary>O jogo já disse a hora (world.query)?</summary>
    public static bool NightKnown
    {
        get { lock (Sync) { return _nightKnown; } }
    }

    /// <summary>Dia do jogo (1 = o primeiro), se o jogo informou.</summary>
    public static long? Day
    {
        get { lock (Sync) { return _day; } }
    }

    /// <summary>Distância (m) da ameaça mais perto (infinito = nenhuma) e quantas há, pela percepção do reflexo.</summary>
    public static (double Nearest, int Count, string? Type) Threats
    {
        get { lock (Sync) { return (_nearestThreat, _threatCount, _threatType); } }
    }

    /// <summary>Fechado num abrigo (colocar "cercar") até quebrar (minerar "abrigo").</summary>
    public static bool Sheltered
    {
        get { lock (Sync) { return _sheltered; } }
    }

    /// <summary>Os blocos do abrigo colocados (para quebrar de manhã).</summary>
    public static IReadOnlyList<Vec3> ShelterBlocks
    {
        get { lock (Sync) { return _shelterBlocks.ToList(); } }
    }

    public static void SetShelter(IReadOnlyList<Vec3> blocks)
    {
        lock (Sync)
        {
            _shelterBlocks = blocks.ToList();
            _sheltered = blocks.Count > 0;
        }
    }

    /// <summary>Um retrato do estado para o sistema de utilidade.</summary>
    public static HeroSnapshot Snapshot()
    {
        lock (Sync)
        {
            var food = _inventory is { HasHunger: true } inv ? inv.Food * FoodScale / inv.MaxFood : FoodScale;
            return new HeroSnapshot(_playerId, _health, food, _inventory is { HasHunger: true }, _position, _night, _dusk,
                _nightKnown, _threatCount, _nearestThreat, _inventory, _sheltered, _dead, DateTimeOffset.UtcNow - _hurtAt);
        }
    }

    // ------------------------------------------------------------------ leituras do jogo

    /// <summary>Guarda o que veio de uma leitura do jogador (player.query).</summary>
    public static void Observe(EntityState me)
    {
        lock (Sync)
        {
            _playerId = me.Id;
            _name = string.IsNullOrWhiteSpace(me.Name) ? _name : me.Name;
            _health = me.MaxHealth > 0 ? me.HealthFraction : 1;
            _dead = !me.Alive;
            _position = me.Position ?? _position;
            _yaw = me.Rotation?.Yaw ?? _yaw;
            _underwater = me.Extra.TryGetValue("underwater", out var under) && under.AsBool() == true;
            var air = me.Extra.TryGetValue("air", out var a) ? a.AsDouble() : null;
            var maxAir = me.Extra.TryGetValue("max_air", out var m) ? m.AsDouble() : null;
            _air = air is { } now && maxAir is > 0 ? System.Math.Clamp(now / maxAir.Value, 0, 1) : 1;
        }

        PlayerIdle.See(me.Position); // andou = não está à toa
    }

    /// <summary>Com a cabeça debaixo d'água (última leitura; mod 0.3.7+).</summary>
    public static bool Underwater
    {
        get { lock (Sync) { return _underwater; } }
    }

    /// <summary>Fôlego de 0 a 1 (1 = cheio; sem a informação do jogo = 1).</summary>
    public static double Air
    {
        get { lock (Sync) { return _air; } }
    }

    /// <summary>Lê o jogador de novo (player.query) e guarda; nulo sem jogador.</summary>
    public static async Task<EntityState?> ReadSelfAsync(ScriptContext ctx, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            return null;
        }

        var me = PlayerId is { } id
            ? await ctx.Session.Player.GetAsync(id, ct)
            : await ctx.Session.Player.GetLocalAsync(ct);
        Observe(me);
        return me;
    }

    /// <summary>Onde estão os pés agora (leitura nova); nulo sem player.query ou sem posição.</summary>
    public static async Task<Vec3?> PositionAsync(ScriptContext ctx, CancellationToken ct) =>
        (await ReadSelfAsync(ctx, ct))?.Position;

    /// <summary>Lê o inventário de novo (player.inventory); nulo sem a capacidade.</summary>
    public static async Task<InventoryState?> RefreshInventoryAsync(ScriptContext ctx, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerInventory))
        {
            return Inventory;
        }

        var inv = await ctx.Session.Player.GetInventoryAsync(ct: ct);
        Inventory = inv;
        return inv;
    }

    /// <summary>A leitura de 1 s do Principal: o jogador, o inventário e — se o reflexo não estiver olhando — as ameaças.</summary>
    public static async Task RefreshAsync(ScriptContext ctx, CancellationToken ct)
    {
        var me = await ReadSelfAsync(ctx, ct);
        await RefreshInventoryAsync(ctx, ct);
        bool stale;
        lock (Sync)
        {
            stale = DateTimeOffset.UtcNow - _threatsSeenAt > TimeSpan.FromSeconds(2);
        }

        if (stale && me?.Position is { } here && ctx.Session.Capabilities.Has(CapabilityNames.NpcQuery))
        {
            var npcs = await ctx.Session.Npcs.ListAsync(near: here, radius: 20, ct: ct);
            var hostiles = npcs.Where(n => n.Alive && (n.IsHostile || MobKinds.IsHostile(n.Type, IsNight))).OrderBy(n => n.DistanceTo(here)).ToList();
            SeeThreats(hostiles.FirstOrDefault()?.DistanceTo(here) ?? double.PositiveInfinity, hostiles.Count, hostiles.FirstOrDefault()?.Type);
        }
    }

    /// <summary>A percepção viu as ameaças (a mais perto, quantas e o tipo).</summary>
    public static void SeeThreats(double nearest, int count, string? type)
    {
        lock (Sync)
        {
            _nearestThreat = nearest;
            _threatCount = count;
            _threatType = type;
            _threatsSeenAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Lê a hora (world.query) e guarda noite, entardecer e o dia do jogo.</summary>
    public static async Task CheckTimeAsync(ScriptContext ctx, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.WorldQuery))
        {
            return;
        }

        var world = await ctx.Session.World.GetAsync(ct: ct);
        var length = world.DayLengthMs > 0 ? world.DayLengthMs : MinecraftDayMs;
        var fraction = (double)(((world.TimeOfDayMs % length) + length) % length) / length;
        lock (Sync)
        {
            _night = fraction >= NightStarts && fraction < NightEnds;
            _dusk = fraction >= DuskStarts && fraction < NightEnds;
            _nightKnown = true;
            _day = world.DayLengthMs > 0 ? (world.GameTimeMs / world.DayLengthMs) + 1 : null;
        }
    }

    // ------------------------------------------------------------------ dano

    /// <summary>Levou dano agora (de <paramref name="attackerId"/>, se veio).</summary>
    public static void MarkHurt(string? attackerId)
    {
        lock (Sync)
        {
            _hurtAt = DateTimeOffset.UtcNow;
            if (!string.IsNullOrEmpty(attackerId))
            {
                _attackerId = attackerId;
                _attackedAt = _hurtAt;
            }
        }
    }

    /// <summary>Quem bateu nos últimos <paramref name="window"/>, ou nulo.</summary>
    public static string? RecentAttacker(TimeSpan window)
    {
        lock (Sync)
        {
            return DateTimeOffset.UtcNow - _attackedAt <= window ? _attackerId : null;
        }
    }

    /// <summary>Levou dano nos últimos <paramref name="window"/>?</summary>
    public static bool HurtWithin(TimeSpan window)
    {
        lock (Sync)
        {
            return DateTimeOffset.UtcNow - _hurtAt <= window;
        }
    }

    // ------------------------------------------------------------------ o reflexo tem a vez

    /// <summary>Quando o reflexo foi visto agindo pela última vez.</summary>
    public static DateTimeOffset ReflexSeenAt
    {
        get { lock (Sync) { return _reflexSeenAt; } }
    }

    /// <summary>O reflexo de combate está com o corpo — agindo agora ou há menos de <see cref="ReflexCalm"/>?</summary>
    public static bool ReflexHolds(ScriptContext ctx)
    {
        var active = ctx.Reflexes.IsActive(ReflexName);
        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (active)
            {
                _reflexSeenAt = now;
                return true;
            }

            return now - _reflexSeenAt < ReflexCalm;
        }
    }

    /// <summary>Espera o reflexo soltar o corpo (no máximo <paramref name="max"/>; padrão 30 s). Verdadeiro = livre.</summary>
    public static async Task<bool> WaitReflexCalmAsync(ScriptContext ctx, CancellationToken ct, TimeSpan? max = null)
    {
        var deadline = DateTimeOffset.UtcNow + (max ?? TimeSpan.FromSeconds(30));
        while (ReflexHolds(ctx))
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                return false;
            }

            await Task.Delay(250, ct);
        }

        return true;
    }

    // ------------------------------------------------------------------ texto

    /// <summary>
    /// O estado em uma linha, para a IA (níveis 3 e 4) e o "status": vida, fome, altura, hora, mão, picareta, mochila,
    /// ameaças e abrigo.
    /// </summary>
    public static string Describe()
    {
        var s = Snapshot();
        var inv = s.Inventory;
        var parts = new List<string>
        {
            s.Dead ? "MORTO (esperando renascer)" : $"vida {s.Health:P0}",
            s.HasHunger ? $"fome {s.Food:0}/20" : "sem fome no jogo",
            s.Position is { } p ? $"posição ({p.X:0}, {p.Y:0}, {p.Z:0}){(p.Y < 50 ? " no subsolo" : string.Empty)}" : "posição desconhecida",
            !s.NightKnown ? "hora desconhecida" : s.IsNight ? "noite" : s.IsDusk ? "entardecer" : "dia",
        };
        if (inv is not null)
        {
            parts.Add($"na mão: {(inv.MainHand is { IsEmpty: false } main ? PlayerItems.Label(main.Id) : "nada")}");
            parts.Add($"melhor picareta: {PlayerItems.TierLabel(PlayerItems.PickaxeTier(inv))}");
            var bag = PlayerItems.Carried(inv)
                .GroupBy(i => PlayerItems.FullId(i.Id))
                .Select(g => new ItemAmount(g.Key, g.Sum(i => i.Count)))
                .OrderByDescending(i => i.Count)
                .Take(14)
                .ToList();
            parts.Add($"mochila: {PlayerItems.Describe(bag)}");
        }

        var (nearest, count, type) = Threats;
        parts.Add(count > 0 && double.IsFinite(nearest)
            ? $"ameaças: {count} (a mais perto: {MobKinds.ShortName(type)} a {nearest:0} m)"
            : "nenhuma ameaça à vista");
        if (s.Sheltered)
        {
            parts.Add("fechado no abrigo");
        }

        return string.Join("; ", parts);
    }

    // ------------------------------------------------------------------ apoio

    /// <summary>"O jogo não deixa agora" (sem capacidade/permissão, lado desconectado) — não é bug do script.</summary>
    public static bool IsDegraded(ModBridgeException ex) =>
        ex is CapabilityMissingException or ModBridgeUnavailableException;

    /// <summary>Escreve o aviso só na primeira vez (por versão carregada).</summary>
    public static void WarnOnce(ScriptContext ctx, string key, string message)
    {
        lock (Sync)
        {
            if (!Warned.Add(key))
            {
                return;
            }
        }

        ctx.Log.Warn(message);
    }

    /// <summary>A sessão caiu: esquece o jogador e o que se sabia dele.</summary>
    public static void Forget()
    {
        lock (Sync)
        {
            _playerId = null;
            _inventory = null;
            _position = null;
            _nightKnown = false;
            _nearestThreat = double.PositiveInfinity;
            _threatCount = 0;
            _sheltered = false;
            _shelterBlocks = [];
        }
    }
}

/// <summary>Um retrato do protagonista (Hero.Snapshot) para o sistema de utilidade.</summary>
public sealed record HeroSnapshot(
    string? Id,
    double Health,
    double Food,
    bool HasHunger,
    Vec3? Position,
    bool IsNight,
    bool IsDusk,
    bool NightKnown,
    int ThreatCount,
    double NearestThreat,
    InventoryState? Inventory,
    bool Sheltered,
    bool Dead,
    TimeSpan SinceHurt);
