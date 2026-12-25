// GuardDuty — estado compartilhado do guarda, nomes das ações e ajudantes.
//
// A conexão (Conexoes/GuardSpawner.cs) cria ou reencontra o guarda e preenche este estado; a ronda
// (Acoes/Assincronas/GuardRound.cs), o vigia (Principal/GuardWatch.cs) e a saudação (Acoes/Sincronas/GreetPlayer.cs)
// leem daqui. Cada componente roda na sua fila (e a ronda em segundo plano), por isso tudo usa lock.
//
// Campos estáticos zeram a cada hot reload: o ID do guarda e o posto ficam também no ctx.State da conexão, que
// reencontra o MESMO guarda na versão nova.

public static class GuardDuty
{
    /// <summary>Tipo da entidade do guarda. Troque por "minecraft:iron_golem" para um golem de ferro.</summary>
    public const string EntityType = "minecraft:villager";

    /// <summary>Nome mostrado acima da cabeça do guarda.</summary>
    public const string GuardName = "Guarda";

    /// <summary>Ação assíncrona da ronda.</summary>
    public const string PatrolAction = "patrulhar";

    /// <summary>Ação síncrona da saudação.</summary>
    public const string GreetAction = "saudar";

    /// <summary>Distância (m) em que o guarda nota o jogador.</summary>
    public const double NoticeDistance = 5;

    /// <summary>Distância (m) a partir da qual ele deixa de notar (maior que a de notar: evita liga-desliga na borda).</summary>
    public const double LeaveDistance = 7;

    /// <summary>Meio lado do quadrado da ronda, ao redor do posto (m).</summary>
    public const double PatrolRadius = 4;

    private static readonly object Sync = new();
    private static readonly HashSet<string> Warned = new(StringComparer.Ordinal);
    private static string? _guardId;
    private static Vec3? _post;
    private static Vec3[] _route = [];
    private static bool _playerClose;

    /// <summary>ID do guarda de serviço (nulo = nenhum).</summary>
    public static string? GuardId
    {
        get
        {
            lock (Sync)
            {
                return _guardId;
            }
        }
    }

    /// <summary>Centro da ronda.</summary>
    public static Vec3? Post
    {
        get
        {
            lock (Sync)
            {
                return _post;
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

    /// <summary>O jogador está perto e o guarda está atendendo (a ronda espera).</summary>
    public static bool PlayerClose
    {
        get
        {
            lock (Sync)
            {
                return _playerClose;
            }
        }

        set
        {
            lock (Sync)
            {
                _playerClose = value;
            }
        }
    }

    public static void Assign(string guardId, Vec3 post, Vec3[] route)
    {
        lock (Sync)
        {
            _guardId = guardId;
            _post = post;
            _route = route;
            _playerClose = false;
        }
    }

    public static void Clear()
    {
        lock (Sync)
        {
            _guardId = null;
            _post = null;
            _route = [];
            _playerClose = false;
        }
    }

    /// <summary>Escreve o aviso só na primeira vez (por versão carregada) — nada de repetir a cada tick.</summary>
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

    /// <summary>
    /// Erros que significam "o jogo não deixa agora", não "bug do script": capacidade ausente ou sem permissão
    /// (UNIMPLEMENTED — num servidor, "sem permissão: npc.own") e lado do jogo desconectado ou limite atingido
    /// (UNAVAILABLE — ex.: "maxNpcsPerPlayer").
    /// </summary>
    public static bool IsDegraded(ModBridgeException ex) =>
        ex is CapabilityMissingException or ModBridgeUnavailableException;

    /// <summary>Eixo vertical do jogo ("y" no Minecraft); sem world.query, assume "y".</summary>
    public static string UpAxis(ScriptContext ctx) =>
        ctx.Session.Capabilities.GetParam(CapabilityNames.WorldQuery, "up_axis")?.AsString() ?? "y";

    /// <summary>Desloca um ponto no plano do chão.</summary>
    public static Vec3 Offset(Vec3 point, double deltaX, double deltaZ, string up) =>
        up == "z"
            ? new Vec3(point.X + deltaX, point.Y + deltaZ, point.Z)
            : new Vec3(point.X + deltaX, point.Y, point.Z + deltaZ);

    /// <summary>Os quatro cantos de um quadrado ao redor de <paramref name="center"/>, na mesma altura.</summary>
    public static Vec3[] SquareAround(Vec3 center, double radius, string up) =>
    [
        Offset(center, radius, radius, up),
        Offset(center, -radius, radius, up),
        Offset(center, -radius, -radius, up),
        Offset(center, radius, -radius, up),
    ];

    /// <summary>
    /// Espera o guarda chegar perto do destino (consulta a posição a cada 300 ms). Falso se o tempo acabar ou se o
    /// jogador chegar perto (a ronda para para atender).
    /// </summary>
    /// <exception cref="ModBridgeNotFoundException">O guarda não existe mais.</exception>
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
            if (PlayerClose)
            {
                return false;
            }

            var npc = await ctx.Session.Npcs.GetAsync(npcId, ct);
            if (npc.DistanceTo(target) <= tolerance)
            {
                return true;
            }

            await Task.Delay(300, ct);
        }

        return false;
    }

    /// <summary>Fala sem derrubar nada se o jogo recusar (para usar com ctx.Fire).</summary>
    public static async Task TrySayAsync(ScriptContext ctx, string npcId, string text, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(npcId))
        {
            return;
        }

        try
        {
            await ctx.Session.Npcs.SayAsync(npcId, text, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"o guarda não conseguiu falar: {ex.Message}");
        }
    }

    /// <summary>Toca uma animação sem derrubar nada se o jogo recusar (para usar com ctx.Fire).</summary>
    public static async Task TryAnimateAsync(ScriptContext ctx, string npcId, string animation, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(npcId))
        {
            return;
        }

        try
        {
            await ctx.Session.Npcs.PlayAnimationAsync(npcId, animation, duration: TimeSpan.FromSeconds(2), ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"animação \"{animation}\" recusada: {ex.Message}");
        }
    }
}
