// Guard — estado compartilhado do guarda e ajudantes de navegação.
//
// Tudo no projeto compila junto, então a conexão, a patrulha, o alarme e o handler de percepção enxergam esta
// classe. Campos estáticos valem para a versão carregada: a cada hot reload, a conexão (Conexoes/GuardPost.cs)
// escolhe o guarda de novo — o mesmo NPC, porque o ID dele fica no ctx.State da conexão.
//
// Os componentes rodam em filas diferentes (e a patrulha em segundo plano), por isso tudo aqui usa lock.

public static class Guard
{
    private static readonly object Sync = new();
    private static string? _id;
    private static string? _playerId;
    private static Vec3? _home;
    private static Vec3[] _route = [];
    private static bool _alarm;

    /// <summary>ID do NPC guarda (nulo = nenhum).</summary>
    public static string? Id
    {
        get
        {
            lock (Sync)
            {
                return _id;
            }
        }
    }

    /// <summary>ID do jogador que o guarda vigia.</summary>
    public static string? PlayerId
    {
        get
        {
            lock (Sync)
            {
                return _playerId;
            }
        }
    }

    /// <summary>Centro da ronda.</summary>
    public static Vec3? Home
    {
        get
        {
            lock (Sync)
            {
                return _home;
            }
        }
    }

    /// <summary>Pontos da ronda, em ordem.</summary>
    public static Vec3[] Route
    {
        get
        {
            lock (Sync)
            {
                return _route;
            }
        }
    }

    /// <summary>O alarme está ligado?</summary>
    public static bool AlarmOn
    {
        get
        {
            lock (Sync)
            {
                return _alarm;
            }
        }
    }

    public static void Assign(string guardId, string? playerId, Vec3 home, Vec3[] route)
    {
        lock (Sync)
        {
            _id = guardId;
            _playerId = playerId;
            _home = home;
            _route = route;
            _alarm = false;
        }
    }

    public static void Clear()
    {
        lock (Sync)
        {
            _id = null;
            _playerId = null;
            _home = null;
            _route = [];
            _alarm = false;
        }
    }

    /// <summary>Liga/desliga o alarme. Devolve falso se já estava assim (nada a fazer).</summary>
    public static bool SetAlarm(bool on)
    {
        lock (Sync)
        {
            if (_alarm == on)
            {
                return false;
            }

            _alarm = on;
            return true;
        }
    }

    /// <summary>
    /// Eixo vertical do jogo ("y" ou "z"), declarado pelo jogo em world.query (params["up_axis"]). Assim as
    /// contas de "andar no chão" funcionam em qualquer jogo.
    /// </summary>
    public static string UpAxis(ScriptContext ctx) =>
        ctx.Session.Capabilities.GetParam(CapabilityNames.WorldQuery, "up_axis")?.AsString() ?? "y";

    /// <summary>Quatro pontos num losango ao redor de <paramref name="center"/>, na mesma altura.</summary>
    public static Vec3[] DiamondAround(Vec3 center, double radius, string upAxis) =>
    [
        Horizontal(center, radius, 0, upAxis),
        Horizontal(center, 0, radius, upAxis),
        Horizontal(center, -radius, 0, upAxis),
        Horizontal(center, 0, -radius, upAxis),
    ];

    /// <summary>Desloca um ponto no plano do chão.</summary>
    public static Vec3 Horizontal(Vec3 point, double a, double b, string upAxis) =>
        upAxis == "z"
            ? new Vec3(point.X + a, point.Y + b, point.Z)
            : new Vec3(point.X + a, point.Y, point.Z + b);

    /// <summary>
    /// Espera o NPC chegar perto do destino (consultando a posição a cada 250 ms). Falso se o tempo acabar.
    /// </summary>
    /// <exception cref="ModBridgeNotFoundException">O NPC não existe mais.</exception>
    public static async Task<bool> WaitUntilNearAsync(
        ScriptContext ctx,
        string npcId,
        Vec3 target,
        double tolerance,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var npc = await ctx.Session.Npcs.GetAsync(npcId, ct);
            if (npc.DistanceTo(target) <= tolerance)
            {
                return true;
            }

            await Task.Delay(250, ct);
        }

        return false;
    }
}
