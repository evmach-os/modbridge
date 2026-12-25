using System.Collections.Concurrent;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Scripting.Minecraft;

/// <summary>
/// Cache das leituras do jogo da percepção do parceiro, por sessão: a percepção roda a cada ~150 ms por parceiro, então
/// cada consulta vale um pouco (listas: 120 ms; inventário: 1 s; mundo: 5 s) e consultas iguais no mesmo instante (dois
/// parceiros, dois reflexos) viram uma só. Cada consulta tem 2 s de prazo próprio (quem espera usa o seu
/// <c>CancellationToken</c> com <c>WaitAsync</c>); falha ou cancelamento não ficam guardados.
/// </summary>
internal sealed class SenseCache
{
    private static readonly TimeSpan ListTtl = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan PerceptionTtl = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan SeenMemory = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan InventoryTtl = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan WorldTtl = TimeSpan.FromSeconds(5);
    private static readonly ConcurrentDictionary<string, SenseCache> s_sessions = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, Cached<IReadOnlyList<EntityState>>> _nearby = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Cached<PerceptionReport>> _perception = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Dictionary<string, DateTimeOffset>> _seen = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Cached<InventoryState>> _inventory = new(StringComparer.Ordinal);

    private SenseCache(GameSession session)
    {
        Session = session;
    }

    public GameSession Session { get; }

    public Cached<IReadOnlyList<EntityState>> Companions { get; } = new(ListTtl);

    public Cached<IReadOnlyList<EntityState>> Players { get; } = new(ListTtl);

    public Cached<WorldState> World { get; } = new(WorldTtl);

    /// <summary>O cache da sessão (um novo se a sessão com esse id é outro objeto: o jogo reconectou).</summary>
    public static SenseCache For(GameSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var cache = s_sessions.GetOrAdd(session.Id, _ => new SenseCache(session));
        if (!ReferenceEquals(cache.Session, session))
        {
            cache = new SenseCache(session);
            s_sessions[session.Id] = cache;
        }

        return cache;
    }

    public Cached<IReadOnlyList<EntityState>> NearbyOf(string companionId) =>
        _nearby.GetOrAdd(companionId, _ => new Cached<IReadOnlyList<EntityState>>(ListTtl));

    /// <summary>Quem o parceiro vê ou ouve (nulo no jogo sem percepção).</summary>
    public Cached<PerceptionReport> PerceptionOf(string companionId) =>
        _perception.GetOrAdd(companionId, _ => new Cached<PerceptionReport>(PerceptionTtl));

    /// <summary>Junta quem ele percebe agora a quem percebeu há até 5 s (virar as costas não faz esquecer).</summary>
    public IReadOnlySet<string> Remember(string companionId, IEnumerable<string> now, DateTimeOffset at)
    {
        var seen = _seen.GetOrAdd(companionId, _ => new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal));
        lock (seen)
        {
            foreach (var id in now)
            {
                seen[id] = at;
            }

            foreach (var old in seen.Where(s => at - s.Value > SeenMemory).Select(s => s.Key).ToList())
            {
                seen.Remove(old);
            }

            return seen.Keys.ToHashSet(StringComparer.Ordinal);
        }
    }

    public Cached<InventoryState> InventoryOf(string companionId) =>
        _inventory.GetOrAdd(companionId, _ => new Cached<InventoryState>(InventoryTtl));
}

/// <summary>Um valor do jogo guardado por um tempo (com a consulta em andamento compartilhada).</summary>
/// <typeparam name="T">O valor.</typeparam>
internal sealed class Cached<T>(TimeSpan ttl)
{
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(2);
    private readonly object _sync = new();
    private Task<T>? _task;
    private DateTimeOffset _at = DateTimeOffset.MinValue;

    /// <summary>O valor guardado (se ainda vale), a consulta em andamento, ou uma consulta nova.</summary>
    public Task<T> GetAsync(Func<CancellationToken, Task<T>> fetch)
    {
        lock (_sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (_task is { } task
                && (!task.IsCompleted || (task.IsCompletedSuccessfully && now - _at < ttl)))
            {
                return task;
            }

            _at = now;
            _task = FetchAsync(fetch);
            return _task;
        }
    }

    /// <summary>Esquece o valor (a próxima leitura consulta o jogo).</summary>
    public void Invalidate()
    {
        lock (_sync)
        {
            if (_task is { IsCompleted: true })
            {
                _task = null;
            }
        }
    }

    private static async Task<T> FetchAsync(Func<CancellationToken, Task<T>> fetch)
    {
        using var timeout = new CancellationTokenSource(FetchTimeout);
        return await fetch(timeout.Token).ConfigureAwait(false);
    }
}
