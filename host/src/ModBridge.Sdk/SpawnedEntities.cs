using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Guarda o que foi criado com <see cref="WorldApi.SpawnEntityAsync"/> por uma sessão acompanhada, para remover depois.
/// O host usa um por projeto: ao parar ou recarregar, o que o projeto criou sai do jogo. O mesmo com as regras de gestos do
/// VR (<see cref="VrApi.SetRulesAsync"/>).
/// </summary>
/// <remarks>Não vê companheiros nem o que for criado por <see cref="ModBridgeClient.Raw"/>.</remarks>
public sealed class SpawnedEntities
{
    /// <summary>Quanto esperar um pedido de criação que ainda está no jogo.</summary>
    private static readonly TimeSpan s_pendingLimit = TimeSpan.FromSeconds(1);

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly HashSet<Task> _pending = [];
    private int _round;
    private VrApi? _rules;
    private uint _rulesOwner;

    /// <summary>O nome de quem cria, para mostrar aos outros projetos.</summary>
    public string Owner { get; init; } = string.Empty;

    /// <summary>Acabou de vez: não aceita mais regras de gestos.</summary>
    internal bool Closed { get; private set; }

    /// <summary>IDs criados e ainda não removidos.</summary>
    public IReadOnlyList<string> Ids
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries.Keys];
            }
        }
    }

    /// <summary>A mesma sessão, com o que ela criar anotado aqui.</summary>
    public GameSession Watch(GameSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return ReferenceEquals(session.Spawned, this) ? session : new GameSession(session, this);
    }

    /// <summary>
    /// Este evento é deste projeto? Só o <see cref="EventTypes.VrRule"/> tem dono (protocolo 1.14, §27.6); os outros são de todos.
    /// </summary>
    public bool Accepts(GameEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!e.Is(EventTypes.VrRule))
        {
            return true;
        }

        lock (_gate)
        {
            return _rules is not null && e.GetLong("owner") == _rulesOwner;
        }
    }

    /// <summary>
    /// Tira as regras de gestos do VR: voltam os padrões do jogo. Nunca lança. Com <paramref name="close"/>, as que um código
    /// esquecido ainda mandar são recusadas.
    /// </summary>
    public async Task ClearVrRulesAsync(TimeSpan limit, bool close = false)
    {
        VrApi? rules;
        lock (_gate)
        {
            Closed |= close;
            (rules, _rules) = (_rules, null);
        }

        if (rules is not null)
        {
            using var stop = new CancellationTokenSource(limit);
            await QuietlyAsync(rules.ClearRulesAsync(stop.Token), limit).ConfigureAwait(false);
        }
    }

    internal void HoldRules(VrApi rules, uint owner)
    {
        lock (_gate)
        {
            (_rules, _rulesOwner) = (rules, owner);
        }
    }

    /// <summary>
    /// Remove tudo o que foi criado, menos o que <paramref name="keep"/> mandar ficar. Espera no máximo
    /// <paramref name="limit"/> (os pedidos já foram ao jogo) e nunca lança. O que o jogo levou embora sozinho (outro save,
    /// sessão fechada) é só esquecido.
    /// </summary>
    /// <returns>Quantos saíram e quantos não foram confirmados a tempo.</returns>
    public async Task<(int Removed, int Left)> DespawnAsync(TimeSpan limit, Func<string, bool>? keep = null)
    {
        Task[] pending;
        lock (_gate)
        {
            pending = [.. _pending];
        }

        await QuietlyAsync(Task.WhenAll(pending), limit < s_pendingLimit ? limit : s_pendingLimit).ConfigureAwait(false);
        List<Entry> all;
        lock (_gate)
        {
            // Daqui em diante, o que ainda estiver sendo criado é removido assim que aparecer.
            _round++;
            all = [.. _entries.Values.Where(e => keep?.Invoke(e.Id) != true)];
            all.ForEach(e => _entries.Remove(e.Id));
        }

        if (all.Count == 0)
        {
            return (0, 0);
        }

        // Todos juntos: um jogo lento não faz a fila passar do prazo.
        var calls = all.Select(DespawnAsync).ToArray();
        await QuietlyAsync(Task.WhenAll(calls), limit).ConfigureAwait(false);
        return (calls.Count(c => c.IsCompletedSuccessfully && c.Result == true),
            calls.Count(c => !c.IsCompletedSuccessfully || c.Result == false));
    }

    internal async Task<EntityState> AddAsync(GameSession session, Func<Task<EntityState>> spawn, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int round;
        lock (_gate)
        {
            round = _round;
        }

        // Sem o token: cancelar aqui não impede o jogo de criar, e o ID se perderia.
        var made = TrackAsync(session, spawn, round);
        lock (_gate)
        {
            _pending.Add(made);
        }

        _ = made.ContinueWith(
            t =>
            {
                _ = t.Exception; // quem cancelou não vai olhar
                lock (_gate)
                {
                    _pending.Remove(t);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return await made.WaitAsync(ct).ConfigureAwait(false);
    }

    internal void Forget(string id)
    {
        lock (_gate)
        {
            _entries.Remove(id);
        }
    }

    private async Task<EntityState> TrackAsync(GameSession session, Func<Task<EntityState>> spawn, int round)
    {
        var entity = await spawn().ConfigureAwait(false);
        if (string.IsNullOrEmpty(entity.Id))
        {
            return entity;
        }

        var entry = new Entry(entity.Id, entity.Type, session, WorldAsync(session));
        bool late;
        lock (_gate)
        {
            late = round != _round;
            if (!late)
            {
                _entries[entry.Id] = entry;
            }
        }

        if (late)
        {
            _ = DespawnAsync(entry);
        }

        return entity;
    }

    /// <summary>Verdadeiro = removido; nulo = já não era nosso; falso = o jogo não removeu.</summary>
    private static async Task<bool?> DespawnAsync(Entry entry)
    {
        try
        {
            if (!entry.Session.Capabilities.Has(CapabilityNames.WorldDespawn))
            {
                return false;
            }

            // Há jogos que reaproveitam os IDs: depois de carregar outro save, o mesmo ID pode ser de outra coisa.
            var before = await entry.World.ConfigureAwait(false);
            var now = before is null ? null : await WorldAsync(entry.Session).ConfigureAwait(false);
            if (before is not null && now is not null && (now.SaveId != before.SaveId || now.GameTimeMs < before.GameTimeMs))
            {
                return null;
            }

            if (entry.Session.Capabilities.Has(CapabilityNames.NpcQuery)
                && await entry.Session.Npcs.TryGetAsync(entry.Id).ConfigureAwait(false) is { } npc
                && npc.Type != entry.Type)
            {
                return null;
            }

            await entry.Session.World.DespawnAsync(entry.Id).ConfigureAwait(false);
            return true;
        }
        catch (ModBridgeNotFoundException)
        {
            return null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static async Task<WorldState?> WorldAsync(GameSession session)
    {
        try
        {
            return session.Capabilities.Has(CapabilityNames.WorldQuery) ? await session.World.GetAsync().ConfigureAwait(false) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task QuietlyAsync(Task task, TimeSpan limit)
    {
        try
        {
            await task.WaitAsync(limit).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Prazo ou falha de um pedido: quem chamou conta o resultado de cada um.
        }
    }

    private sealed record Entry(string Id, string Type, GameSession Session, Task<WorldState?> World);
}
