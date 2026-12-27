using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Uma sessão de jogo conectada ao bridge. Todas as chamadas das fachadas passam o ID desta sessão.
/// Scripts escritos só contra esta API rodam em qualquer jogo que declare as capacidades usadas.
/// </summary>
/// <remarks>
/// Protocolo 1.1: as capacidades podem mudar com a sessão aberta (ex.: o lado cliente do Minecraft entrou num
/// servidor com ModBridge e ganhou operações por permissão). Com
/// <see cref="ModBridgeClientOptions.AutoRefreshCapabilities"/> ligado (padrão), <see cref="Capabilities"/> e
/// <see cref="Info"/> se atualizam sozinhos ao chegar <c>session.capabilities_changed</c>, e
/// <see cref="CapabilitiesChanged"/> é disparado; sem ele, use <see cref="RefreshAsync"/>.
/// </remarks>
public sealed class GameSession
{
    private readonly object _gate = new();
    private readonly GameSession? _source;
    private EventHandler<SessionCapabilitiesChangedEventArgs>? _capabilitiesChanged;
    private SessionInfo _info;
    private CapabilitySet _capabilities;
    private long _refreshSeq;
    private long _appliedSeq;

    internal GameSession(ModBridgeClient client, SessionInfo info, CapabilitySet capabilities)
    {
        Client = client;
        _info = info;
        _capabilities = capabilities;
        Player = new PlayerApi(this);
        World = new WorldApi(this);
        Npcs = new NpcApi(this);
        Companions = new CompanionApi(this);
        Perception = new PerceptionApi(this);
        Coop = new CoopGameApi(this);
        Live = new LiveApi(this);
        Vr = new VrApi(this);
    }

    /// <summary>A mesma sessão, vista por quem anota o que ela cria: dados e capacidades vêm da original.</summary>
    internal GameSession(GameSession source, SpawnedEntities spawned)
        : this(source.Client, source.Info, source.Capabilities)
    {
        _source = source._source ?? source;
        Spawned = spawned;
    }

    /// <summary>Quem anota o que esta sessão cria (nulo = ninguém).</summary>
    internal SpawnedEntities? Spawned { get; }

    /// <summary>
    /// As capacidades desta sessão mudaram (<see cref="Capabilities"/> já tem o conjunto novo). Disparado pela
    /// atualização automática (numa thread do pool; exceções do assinante são ignoradas) ou por
    /// <see cref="RefreshAsync"/> (na continuação de quem chamou; exceções propagam). Não é disparado quando o
    /// conjunto não mudou.
    /// </summary>
    public event EventHandler<SessionCapabilitiesChangedEventArgs>? CapabilitiesChanged
    {
        add
        {
            if (_source is not null)
            {
                _source.CapabilitiesChanged += value;
            }
            else
            {
                _capabilitiesChanged += value;
            }
        }

        remove
        {
            if (_source is not null)
            {
                _source.CapabilitiesChanged -= value;
            }
            else
            {
                _capabilitiesChanged -= value;
            }
        }
    }

    /// <summary>Cliente dono da sessão.</summary>
    public ModBridgeClient Client { get; }

    /// <summary>
    /// Dados da sessão no momento em que foi aberta (ou da última atualização: <see cref="RefreshAsync"/> ou
    /// automática, ver <see cref="ModBridgeClientOptions.AutoRefreshCapabilities"/>).
    /// </summary>
    public SessionInfo Info => _source?.Info ?? Volatile.Read(ref _info);

    /// <summary>ID da sessão (ex.: <c>mock-1</c>).</summary>
    public string Id => Info.Id;

    /// <summary>Identificador do jogo informado pelo shim.</summary>
    public string Game => Info.Game;

    /// <summary>Versão do jogo informada pelo shim.</summary>
    public string GameVersion => Info.GameVersion;

    /// <summary>
    /// Capacidades (shim + bridge). Instantâneo imutável: guarde a referência para uma leitura consistente; a
    /// propriedade passa a apontar para um conjunto novo quando as capacidades mudam (ver
    /// <see cref="CapabilitiesChanged"/>).
    /// </summary>
    public CapabilitySet Capabilities => _source?.Capabilities ?? Volatile.Read(ref _capabilities);

    /// <summary>Protagonista: movimento, câmera, ações, chat.</summary>
    public PlayerApi Player { get; }

    /// <summary>Ambiente: tempo, clima, blocos, spawn.</summary>
    public WorldApi World { get; }

    /// <summary>O último estado do jogo, lido da memória deste PC (protocolo 1.12).</summary>
    public LiveApi Live { get; }

    /// <summary>Realidade virtual: cabeça, mãos, botões e vibração (protocolo 1.13, §27).</summary>
    public VrApi Vr { get; }

    /// <summary>NPCs: leitura, navegação, ataque, animação, fala.</summary>
    public NpcApi Npcs { get; }

    /// <summary>Companheiro ("player 2").</summary>
    public CompanionApi Companions { get; }

    /// <summary>Percepção (visão e audição) dos NPCs.</summary>
    public PerceptionApi Perception { get; }

    /// <summary>As primitivas de co-op no jogo (protocolo 1.11, §26).</summary>
    public CoopGameApi Coop { get; }

    /// <summary>Ping até o jogo (LinkPing na thread de rede do jogo).</summary>
    public Task<PingResult> PingAsync(CancellationToken ct = default) => Client.PingAsync(Id, ct);

    /// <summary>
    /// Recarrega <see cref="Info"/> e <see cref="Capabilities"/>; dispara <see cref="CapabilitiesChanged"/> se as
    /// capacidades mudaram.
    /// </summary>
    /// <exception cref="ModBridgeNotFoundException">A sessão não existe mais.</exception>
    public Task RefreshAsync(CancellationToken ct = default) => RefreshCoreAsync(null, ct);

    /// <summary>
    /// Recarrega e aplica (o resultado de uma atualização mais antiga que outra já aplicada é descartado).
    /// <paramref name="reason"/> vai para <see cref="SessionCapabilitiesChangedEventArgs.Reason"/>.
    /// </summary>
    internal async Task RefreshCoreAsync(string? reason, CancellationToken ct)
    {
        if (_source is not null)
        {
            await _source.RefreshCoreAsync(reason, ct).ConfigureAwait(false);
            return;
        }

        var seq = Interlocked.Increment(ref _refreshSeq);
        var id = Id;
        var sessions = await Client.ListSessionsAsync(ct).ConfigureAwait(false);
        var info = sessions.FirstOrDefault(s => s.Id == id)
                   ?? throw new ModBridgeNotFoundException($"Sessão '{id}' não existe mais.");
        var caps = await Client.GetCapabilitiesAsync(id, ct).ConfigureAwait(false);
        Apply(seq, info, caps, reason);
    }

    private void Apply(long seq, SessionInfo info, CapabilitySet caps, string? reason)
    {
        SessionCapabilitiesChangedEventArgs? args = null;
        lock (_gate)
        {
            if (seq <= _appliedSeq)
            {
                return;
            }

            _appliedSeq = seq;
            var previous = _capabilities;
            Volatile.Write(ref _info, info);
            Volatile.Write(ref _capabilities, caps);
            if (!caps.ContentEquals(previous))
            {
                var (added, removed) = caps.DiffFrom(previous);
                args = new SessionCapabilitiesChangedEventArgs(
                    info.Id,
                    added,
                    removed,
                    string.IsNullOrWhiteSpace(reason) ? "RefreshAsync" : reason,
                    previous,
                    caps);
            }
        }

        if (args is not null)
        {
            _capabilitiesChanged?.Invoke(this, args);
        }
    }

    /// <summary>A sessão ainda está conectada?</summary>
    public async Task<bool> IsAliveAsync(CancellationToken ct = default)
    {
        var sessions = await Client.ListSessionsAsync(ct).ConfigureAwait(false);
        return sessions.Any(s => s.Id == Id);
    }

    /// <summary>Assina os eventos desta sessão.</summary>
    public IAsyncEnumerable<GameEvent> SubscribeAsync(EventFilter? filter = null, CancellationToken ct = default)
    {
        var f = (filter ?? new EventFilter()).Clone();
        f.Session = Id;
        return Client.Events.SubscribeAsync(f, ct);
    }

    /// <summary>
    /// Procura uma entidade pelo ID entre jogadores, companheiros e NPCs (só nas fontes cujas capacidades a
    /// sessão declarou). Nulo se não encontrar.
    /// </summary>
    public async Task<EntityState?> FindEntityAsync(string entityId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(entityId);
        if (Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            var players = await Player.GetPlayersAsync(ct).ConfigureAwait(false);
            var p = players.FirstOrDefault(x => x.Id == entityId);
            if (p is not null)
            {
                return p;
            }
        }

        if (Capabilities.Has(CapabilityNames.CompanionSpawn))
        {
            var companions = await Companions.ListAsync(ct).ConfigureAwait(false);
            var c = companions.FirstOrDefault(x => x.Id == entityId);
            if (c is not null)
            {
                return c;
            }
        }

        if (Capabilities.Has(CapabilityNames.NpcQuery))
        {
            return await Npcs.TryGetAsync(entityId, ct).ConfigureAwait(false);
        }

        return null;
    }

    /// <inheritdoc />
    public override string ToString() => $"{Id} ({Game} {GameVersion})";
}

/// <summary>Dados de <see cref="GameSession.CapabilitiesChanged"/>.</summary>
public sealed class SessionCapabilitiesChangedEventArgs : EventArgs
{
    /// <summary>Cria os dados do evento.</summary>
    public SessionCapabilitiesChangedEventArgs(
        string sessionId,
        IReadOnlyList<string> added,
        IReadOnlyList<string> removed,
        string reason,
        CapabilitySet previous,
        CapabilitySet current)
    {
        SessionId = sessionId ?? throw new ArgumentNullException(nameof(sessionId));
        Added = added ?? throw new ArgumentNullException(nameof(added));
        Removed = removed ?? throw new ArgumentNullException(nameof(removed));
        Reason = reason ?? string.Empty;
        Previous = previous ?? throw new ArgumentNullException(nameof(previous));
        Current = current ?? throw new ArgumentNullException(nameof(current));
    }

    /// <summary>ID da sessão.</summary>
    public string SessionId { get; }

    /// <summary>Capacidades que a sessão ganhou (ordem alfabética).</summary>
    public IReadOnlyList<string> Added { get; }

    /// <summary>Capacidades que a sessão perdeu (ordem alfabética).</summary>
    public IReadOnlyList<string> Removed { get; }

    /// <summary>
    /// Motivo: o <c>reason</c> do evento <c>session.capabilities_changed</c> (ex.: "entrou no servidor X"), ou
    /// <c>RefreshAsync</c> para uma atualização pedida pelo código.
    /// </summary>
    public string Reason { get; }

    /// <summary>Conjunto anterior.</summary>
    public CapabilitySet Previous { get; }

    /// <summary>Conjunto atual (o mesmo de <see cref="GameSession.Capabilities"/> logo após a mudança).</summary>
    public CapabilitySet Current { get; }

    /// <inheritdoc />
    public override string ToString() =>
        $"{SessionId}: +[{string.Join(", ", Added)}] -[{string.Join(", ", Removed)}] ({Reason})";
}
