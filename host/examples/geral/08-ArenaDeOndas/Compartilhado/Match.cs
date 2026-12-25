// Match — o estado da partida, compartilhado por todos os componentes da arena.
//
// Fases: Waiting (sem partida) → Starting (logo após "iniciar-partida") → Fighting (onda em andamento) →
// Break (intervalo entre ondas) → ... → Over (fim). Quem muda a fase:
// - "iniciar-partida" (Acoes/Sincronas/StartMatch.cs): Waiting/Over → Starting;
// - "proxima-onda" (Acoes/Assincronas/NextWave.cs): → Fighting;
// - o juiz (Principal/Arena.cs): Fighting → Break quando a onda acaba;
// - "encerrar-partida" (Acoes/Sincronas/EndMatch.cs): → Over.
// Cada componente roda na sua fila (e as ações assíncronas em segundo plano), por isso tudo aqui usa lock.

/// <summary>Fase da partida.</summary>
public enum MatchPhase
{
    Waiting,
    Starting,
    Fighting,
    Break,
    Over,
}

public static class Match
{
    /// <summary>Quantas ondas tem uma partida.</summary>
    public const int TotalWaves = 3;

    /// <summary>Distância (m) do centro da arena onde os inimigos aparecem.</summary>
    public const double SpawnRadius = 8;

    /// <summary>Intervalo entre ondas.</summary>
    public static readonly TimeSpan BreakTime = TimeSpan.FromSeconds(5);

    private static readonly object Sync = new();
    private static readonly HashSet<string> AliveIds = new(StringComparer.Ordinal);
    private static readonly HashSet<string> SpawnedIds = new(StringComparer.Ordinal);
    private static readonly HashSet<string> CountedIds = new(StringComparer.Ordinal);
    private static MatchPhase _phase = MatchPhase.Waiting;
    private static DateTimeOffset _phaseSince = DateTimeOffset.UtcNow;
    private static int _wave;
    private static int _score;
    private static bool _spawning;

    /// <summary>ID do jogador (definido na conexão).</summary>
    public static string? PlayerId { get; set; }

    /// <summary>Centro da arena (onde o jogador estava ao conectar).</summary>
    public static Vec3? Center { get; set; }

    /// <summary>Tipo de entidade dos inimigos (descoberto na conexão).</summary>
    public static string EnemyType { get; set; } = "zombie";

    /// <summary>Eixo vertical do jogo ("y" ou "z", de world.query params["up_axis"]).</summary>
    public static string UpAxis { get; set; } = "y";

    public static MatchPhase Phase
    {
        get
        {
            lock (Sync)
            {
                return _phase;
            }
        }
    }

    public static TimeSpan TimeInPhase
    {
        get
        {
            lock (Sync)
            {
                return DateTimeOffset.UtcNow - _phaseSince;
            }
        }
    }

    public static int Wave
    {
        get
        {
            lock (Sync)
            {
                return _wave;
            }
        }
    }

    public static int Score
    {
        get
        {
            lock (Sync)
            {
                return _score;
            }
        }
    }

    /// <summary>A onda atual ainda está criando inimigos?</summary>
    public static bool Spawning
    {
        get
        {
            lock (Sync)
            {
                return _spawning;
            }
        }
    }

    public static int AliveCount
    {
        get
        {
            lock (Sync)
            {
                return AliveIds.Count;
            }
        }
    }

    /// <summary>Inimigos de pé (cópia).</summary>
    public static IReadOnlyList<string> AliveEnemies
    {
        get
        {
            lock (Sync)
            {
                return AliveIds.ToList();
            }
        }
    }

    /// <summary>A partida está rolando (começando, em onda ou no intervalo)?</summary>
    public static bool InProgress => Phase is MatchPhase.Starting or MatchPhase.Fighting or MatchPhase.Break;

    /// <summary>Inimigos por onda: 2, 3, 4...</summary>
    public static int EnemiesPerWave(int wave) => wave + 1;

    /// <summary>Zera tudo e entra em Starting.</summary>
    public static void Reset()
    {
        lock (Sync)
        {
            _phase = MatchPhase.Starting;
            _phaseSince = DateTimeOffset.UtcNow;
            _wave = 0;
            _score = 0;
            _spawning = false;
            AliveIds.Clear();
            CountedIds.Clear();
        }
    }

    public static void SetPhase(MatchPhase phase)
    {
        lock (Sync)
        {
            _phase = phase;
            _phaseSince = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Começa a próxima onda (Fighting, criando inimigos) e devolve o número dela.</summary>
    public static int BeginWave()
    {
        lock (Sync)
        {
            _wave++;
            _phase = MatchPhase.Fighting;
            _phaseSince = DateTimeOffset.UtcNow;
            _spawning = true;
            return _wave;
        }
    }

    public static void EndSpawning()
    {
        lock (Sync)
        {
            _spawning = false;
        }
    }

    public static void AddEnemy(string id)
    {
        lock (Sync)
        {
            AliveIds.Add(id);
            SpawnedIds.Add(id);
        }
    }

    /// <summary>Registra o abate de um inimigo da arena (uma vez por inimigo). Falso se não era da arena.</summary>
    public static bool RegisterKill(string id)
    {
        lock (Sync)
        {
            if (!SpawnedIds.Contains(id) || !CountedIds.Add(id))
            {
                return false;
            }

            AliveIds.Remove(id);
            return true;
        }
    }

    /// <summary>Um inimigo saiu do mundo (sem contar ponto). Falso se não estava de pé.</summary>
    public static bool RegisterGone(string id)
    {
        lock (Sync)
        {
            return AliveIds.Remove(id);
        }
    }

    public static int AddScore(int points)
    {
        lock (Sync)
        {
            _score += points;
            return _score;
        }
    }

    /// <summary>Tira da onda os inimigos de pé e devolve os IDs (para remover do mundo).</summary>
    public static IReadOnlyList<string> TakeAliveEnemies()
    {
        lock (Sync)
        {
            var ids = AliveIds.ToList();
            AliveIds.Clear();
            return ids;
        }
    }

    /// <summary>Todos os inimigos já criados por esta versão (para a limpeza final), e esquece todos.</summary>
    public static IReadOnlyList<string> TakeAllSpawned()
    {
        lock (Sync)
        {
            var ids = SpawnedIds.ToList();
            SpawnedIds.Clear();
            AliveIds.Clear();
            return ids;
        }
    }

    /// <summary>Ponto no chão a <paramref name="radius"/> m do centro, no ângulo dado (graus).</summary>
    public static Vec3 PointAround(Vec3 center, double radius, double angleDegrees)
    {
        var radians = angleDegrees * Math.PI / 180.0;
        var a = Math.Cos(radians) * radius;
        var b = Math.Sin(radians) * radius;
        return UpAxis == "z"
            ? new Vec3(center.X + a, center.Y + b, center.Z)
            : new Vec3(center.X + a, center.Y, center.Z + b);
    }

    /// <summary>Remove entidades do mundo ignorando as que já sumiram. Devolve quantas removeu.</summary>
    public static async Task<int> DespawnQuietlyAsync(ScriptContext ctx, IEnumerable<string> ids, CancellationToken ct = default)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.WorldDespawn))
        {
            return 0;
        }

        var removed = 0;
        foreach (var id in ids)
        {
            try
            {
                await ctx.Session.World.DespawnAsync(id, ct);
                removed++;
            }
            catch (ModBridgeException)
            {
                // Já morreu ou sumiu: tudo bem.
            }
        }

        return removed;
    }
}
