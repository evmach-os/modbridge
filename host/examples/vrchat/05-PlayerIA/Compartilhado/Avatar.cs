// Avatar — o que o Player IA sente do próprio avatar: parâmetros, AFK, sentado, velocidade, e os outros jogadores que o
// adaptador listar.
//
// Duas entradas:
// - a sondagem de 1 s (PollAsync, no principal): player.query → o jogador local (ID, parâmetros graváveis, AFK/Seated
//   em parameters ou em extra, velocidade em extra["VelocityMagnitude"] ou velocity) e, se o jogo listar, os OUTROS
//   jogadores, com distância (Social.SeenInGame). O VRChat só lista o local;
// - o evento entity.parameters_changed (Eventos/AvatarSense.cs): AFK, Seated e VelocityMagnitude assim que mudam.
//
// A velocidade é o único "tato" de quem anda às cegas: Body.StepAsync aperta "para a frente" e olha aqui se o avatar
// saiu do lugar. Se a velocidade ficou perto de 0 durante o passo, ele bateu em algo (parede, mesa, gente).
// O VRChat só manda o que MUDA: sem amostra nova durante o passo, vale a última (andando continua andando; parado
// continua parado). Se o avatar nunca mandou velocidade, a resposta é "não sei" (nulo).

public static class Avatar
{
    public const string AfkParameter = "AFK";
    public const string SeatedParameter = "Seated";
    public const string SpeedParameter = "VelocityMagnitude";
    public const string EmoteParameter = "VRCEmote";

    private static readonly TimeSpan SpeedHistory = TimeSpan.FromSeconds(30);

    private static readonly object Sync = new();
    private static readonly List<(DateTimeOffset At, double Speed)> Speeds = [];
    private static Dictionary<string, object?> _parameters = new(StringComparer.Ordinal);
    private static string _localId = string.Empty;
    private static bool _afk;
    private static bool _seated;
    private static bool _polledOnce;

    public static string LocalId
    {
        get
        {
            lock (Sync)
            {
                return _localId;
            }
        }
    }

    public static bool IsAfk
    {
        get
        {
            lock (Sync)
            {
                return _afk;
            }
        }
    }

    public static bool IsSeated
    {
        get
        {
            lock (Sync)
            {
                return _seated;
            }
        }
    }

    /// <summary>O avatar tem este parâmetro gravável (Expression Parameters)?</summary>
    public static bool HasParameter(string name)
    {
        lock (Sync)
        {
            return _parameters.ContainsKey(name);
        }
    }

    /// <summary>O último valor conhecido de um parâmetro gravável (nulo se não sabe).</summary>
    public static object? ParameterValue(string name)
    {
        lock (Sync)
        {
            return _parameters.GetValueOrDefault(name);
        }
    }

    /// <summary>Os parâmetros graváveis do avatar (nomes), para o log e a IA.</summary>
    public static IReadOnlyList<string> ParameterNames()
    {
        lock (Sync)
        {
            return _parameters.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>AFK mudou (evento ou sondagem). Devolve verdadeiro se mudou mesmo.</summary>
    public static bool SetAfk(bool afk)
    {
        lock (Sync)
        {
            var changed = _afk != afk;
            _afk = afk;
            return changed;
        }
    }

    public static bool SetSeated(bool seated)
    {
        lock (Sync)
        {
            var changed = _seated != seated;
            _seated = seated;
            return changed;
        }
    }

    /// <summary>Uma amostra de velocidade (m/s).</summary>
    public static void RecordSpeed(double speed)
    {
        if (!double.IsFinite(speed))
        {
            return;
        }

        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow;
            Speeds.Add((now, Math.Abs(speed)));
            Speeds.RemoveAll(s => now - s.At > SpeedHistory); // a amostra nova fica sempre
        }
    }

    /// <summary>
    /// A maior velocidade desde <paramref name="since"/> (sem amostra nova: a última conhecida). Nulo = o avatar nunca
    /// mandou velocidade (não dá para saber se andou).
    /// </summary>
    public static double? SpeedSince(DateTimeOffset since)
    {
        lock (Sync)
        {
            if (Speeds.Count == 0)
            {
                return null;
            }

            var inWindow = Speeds.Where(s => s.At >= since).Select(s => s.Speed).ToList();
            return inWindow.Count > 0 ? inWindow.Max() : Speeds[^1].Speed;
        }
    }

    /// <summary>Atualiza com o jogador local (sondagem).</summary>
    public static void Update(EntityState me)
    {
        var parameters = new Dictionary<string, object?>(me.GetParameters(), StringComparer.Ordinal);
        var afk = ReadFlag(me, AfkParameter);
        var seated = ReadFlag(me, SeatedParameter);
        var speed = me.Extra.TryGetValue(SpeedParameter, out var raw) && raw.AsDouble() is { } magnitude
            ? magnitude
            : me.Velocity is { } velocity ? velocity.Length : (double?)null;
        lock (Sync)
        {
            _localId = me.Id;
            _parameters = parameters;
            _polledOnce = true;
            if (afk is { } a)
            {
                _afk = a;
            }

            if (seated is { } s)
            {
                _seated = s;
            }
        }

        if (speed is { } value)
        {
            RecordSpeed(value);
        }
    }

    /// <summary>
    /// A sondagem de 1 s: o jogador local e, se o jogo listar, os outros jogadores (Social). Sem player.query, nada.
    /// </summary>
    public static async Task PollAsync(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            return;
        }

        IReadOnlyList<EntityState> players;
        try
        {
            players = await ctx.Session.Player.GetPlayersAsync(ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para ler os jogadores: {ex.Message}");
            return;
        }

        var me = players.FirstOrDefault(p => p.IsLocal) ?? players.FirstOrDefault();
        if (me is null)
        {
            return;
        }

        Update(me);
        var others = players
            .Where(p => !ReferenceEquals(p, me) && !p.IsLocal && p.Id != me.Id)
            .Select(p => (p.Id, Name: string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name, Distance: Finite(me.DistanceTo(p))))
            .ToList();
        if (others.Count > 0 || Social.GameListsPlayers)
        {
            Social.SeenInGame(others, DateTimeOffset.UtcNow);
        }
    }

    /// <summary>"AFK: não; sentado: não; velocidade 1,2 m/s; parâmetros: MB_Sorriso, VRCEmote" — para a IA.</summary>
    public static string Describe()
    {
        bool afk;
        bool seated;
        bool polled;
        int count;
        lock (Sync)
        {
            afk = _afk;
            seated = _seated;
            polled = _polledOnce;
            count = _parameters.Count;
        }

        var speed = SpeedSince(DateTimeOffset.UtcNow.AddSeconds(-2));
        var text = $"AFK (pelo VRChat): {(afk ? "sim" : "não")}; sentado: {(seated ? "sim" : "não")}; "
            + (speed is { } s ? $"velocidade {s:0.0} m/s" : "velocidade desconhecida");
        if (!polled)
        {
            return text + "; sem leitura do jogador (player.query).";
        }

        var names = ParameterNames().Where(n => n.StartsWith("MB_", StringComparison.Ordinal)).Take(8).ToList();
        return text + $"; {count} parâmetro(s) gravável(is) no avatar" + (names.Count > 0 ? $" (seus: {string.Join(", ", names)})" : string.Empty) + ".";
    }

    /// <summary>AFK, Seated e outros só de leitura podem vir em parameters ou em extra (no VRChat, em extra).</summary>
    public static bool? ReadFlag(EntityState entity, string name)
    {
        if (entity.TryGetParameter<bool>(name, out var value))
        {
            return value;
        }

        return entity.Extra.TryGetValue(name, out var raw) ? raw.AsBool() : null;
    }

    private static double? Finite(double value) => double.IsFinite(value) ? value : null;
}
