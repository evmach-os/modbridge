using ModBridge.Installers;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Runtime;

/// <summary>Situação do mod de um jogo, do pior para o melhor.</summary>
public enum GameLinkState
{
    /// <summary>Jogo não detectado ou mod não encontrado nas pastas do jogo.</summary>
    ModNotInstalled,

    /// <summary>
    /// Mod encontrado no disco (<see cref="IGameModInstaller.Detect"/>) ou jogo que não precisa de mod
    /// (<see cref="InstallState.NotRequired"/>, ex.: VRChat via OSC); jogo não conectado.
    /// </summary>
    ModInstalled,

    /// <summary>Há sessão desse jogo no bridge (o mod está executando).</summary>
    Connected,

    /// <summary>Conectado e o projeto ativo está rodando nessa sessão.</summary>
    ScriptsRunning,
}

/// <summary>Status de um jogo (bandeja e Studio).</summary>
/// <param name="GameId">Id do jogo (<c>minecraft</c>, <c>mock</c>...).</param>
/// <param name="DisplayName">Nome para mostrar.</param>
/// <param name="State">Melhor estado atingido.</param>
/// <param name="ModInstalled">Mod encontrado no disco (falso para jogos sem mod, <see cref="InstallState.NotRequired"/>).</param>
/// <param name="ModVersion">Versão do mod instalado (se conhecida).</param>
/// <param name="InstalledPath">Arquivo do mod instalado (se houver).</param>
/// <param name="Connected">Há sessão desse jogo no bridge.</param>
/// <param name="SessionId">Sessão (se conectado).</param>
/// <param name="GameVersion">Versão do jogo informada pela sessão.</param>
/// <param name="Sides">Lados conectados: <c>client</c>, <c>server</c> e/ou <c>both</c>.</param>
/// <param name="ConnectedSince">Quando a sessão abriu.</param>
/// <param name="ScriptsRunning">O projeto ativo está rodando nessa sessão.</param>
/// <param name="Summary">Texto curto em pt-BR (uma linha da dica da bandeja).</param>
public sealed record GameStatus(
    string GameId,
    string DisplayName,
    GameLinkState State,
    bool ModInstalled,
    string? ModVersion,
    string? InstalledPath,
    bool Connected,
    string? SessionId,
    string? GameVersion,
    IReadOnlyList<string> Sides,
    DateTimeOffset? ConnectedSince,
    bool ScriptsRunning,
    string Summary);

/// <summary>Opções do <see cref="GameStatusMonitor"/>.</summary>
public sealed class GameStatusMonitorOptions
{
    /// <summary>Endereço do Control API (nulo = <c>MODBRIDGE_CONTROL</c>, pipe padrão, TCP padrão).</summary>
    public string? ControlAddress { get; set; }

    /// <summary>Intervalo da consulta de sessões (barato: <c>ListSessions</c>).</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Intervalo da checagem do disco (<see cref="IGameModInstaller.Detect"/>).</summary>
    public TimeSpan InstallCheckInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>sessionId → o agente está rodando nela?</summary>
    public Func<string, bool>? IsScriptsRunning { get; set; }

    /// <summary>gameId → pasta do jogo escolhida pelo usuário (nulo = a padrão do instalador).</summary>
    public Func<string, string?>? GameDirectory { get; set; }
}

/// <summary>Resultado da detecção de um instalador (entrada da junção).</summary>
internal sealed record InstallSnapshot(string GameId, string DisplayName, GameInstallStatus? Status);

/// <summary>Sessão do bridge reduzida ao que o status usa (entrada da junção).</summary>
internal sealed record SessionSnapshot(
    string Id,
    string Game,
    string? GameVersion,
    IReadOnlyList<string> Sides,
    DateTimeOffset? ConnectedSince)
{
    public static SessionSnapshot From(SessionInfo info) => new(
        info.Id,
        info.Game,
        string.IsNullOrWhiteSpace(info.GameVersion) ? null : info.GameVersion,
        GameStatusMonitor.SidesOf(info.Sides),
        info.ConnectedAtMs > 0 ? (DateTimeOffset?)DateTimeOffset.FromUnixTimeMilliseconds(info.ConnectedAtMs) : null);
}

/// <summary>
/// Junta instalação (<see cref="GameInstallers"/>) + sessões do bridge (<c>ListSessions</c> e eventos
/// <c>session.opened/closed</c>) num status por jogo. Também reporta sessões de jogos sem instalador conhecido
/// (ex.: <c>mock</c>). Bridge fora do ar = nenhuma sessão (nunca lança). Eventos são disparados em threads do pool.
/// </summary>
public sealed class GameStatusMonitor : IAsyncDisposable
{
    private static readonly Dictionary<string, string> s_knownNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["minecraft"] = "Minecraft",
        ["vrchat"] = "VRChat",
        ["skyrim"] = "Skyrim Special Edition",
        ["bg3"] = "Baldur's Gate 3",
        ["witcher3"] = "The Witcher 3",
        ["cyberpunk"] = "Cyberpunk 2077",
        ["darksouls3"] = "Dark Souls III",
        ["re4-2005"] = "Resident Evil 4 (2005)",
        ["re4"] = "Resident Evil 4 (remake)",
        ["mock"] = "Mock (simulado)",
    };

    private readonly GameStatusMonitorOptions _options;
    private readonly IReadOnlyList<IGameModInstaller> _installers;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);
    private readonly object _gate = new();

    private IReadOnlyList<GameStatus> _current = Array.Empty<GameStatus>();
    private IReadOnlyList<InstallSnapshot> _installs = Array.Empty<InstallSnapshot>();
    private DateTime _lastInstallCheck = DateTime.MinValue;
    private ModBridgeClient? _client;
    private CancellationTokenSource? _cts;
    private Task? _pollLoop;
    private Task? _eventLoop;
    private int _disposed;

    /// <summary>Monitor com os instaladores de <see cref="GameInstallers.All"/>.</summary>
    public GameStatusMonitor(GameStatusMonitorOptions? options = null)
        : this(options, GameInstallers.All)
    {
    }

    /// <summary>Monitor com instaladores próprios (testes).</summary>
    internal GameStatusMonitor(GameStatusMonitorOptions? options, IReadOnlyList<IGameModInstaller> installers)
    {
        _options = options ?? new GameStatusMonitorOptions();
        _installers = installers ?? throw new ArgumentNullException(nameof(installers));
    }

    private volatile bool _quiet;

    /// <summary>
    /// Ninguém olhando (janela fechada, só a bandeja): consulta bem menos (jogo que abre ou fecha chega por evento do bridge). Ao voltar, atualiza na hora.
    /// </summary>
    public bool Quiet
    {
        get => _quiet;
        set
        {
            var woke = _quiet && !value;
            _quiet = value;
            if (woke)
            {
                Wake();
            }
        }
    }

    /// <summary>Último status calculado (um item por jogo).</summary>
    public IReadOnlyList<GameStatus> Current => Volatile.Read(ref _current);

    /// <summary>Algum status mudou (lista completa nova).</summary>
    public event EventHandler<IReadOnlyList<GameStatus>>? Changed;

    /// <summary>Um jogo conectou (status novo).</summary>
    public event EventHandler<GameStatus>? GameConnected;

    /// <summary>Um jogo desconectou (status de antes, com a sessão que caiu).</summary>
    public event EventHandler<GameStatus>? GameDisconnected;

    /// <summary>Faz a primeira checagem (disco + sessões) e começa a vigiar em segundo plano.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        CancellationToken token;
        lock (_gate)
        {
            if (_cts is not null)
            {
                return;
            }

            _cts = new CancellationTokenSource();
            token = _cts.Token;
        }

        await RefreshCoreAsync(forceInstallCheck: true, ct).ConfigureAwait(false);

        lock (_gate)
        {
            if (_cts is null || _cts.IsCancellationRequested)
            {
                return; // parado enquanto a primeira checagem rodava
            }

            _pollLoop = Task.Run(() => PollLoopAsync(token), CancellationToken.None);
            _eventLoop = Task.Run(() => EventLoopAsync(token), CancellationToken.None);
        }
    }

    /// <summary>Força a checagem do disco e das sessões agora (ex.: depois de instalar o mod).</summary>
    public Task RefreshAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return RefreshCoreAsync(forceInstallCheck: true, ct);
    }

    /// <summary>Para de vigiar (o último <see cref="Current"/> continua disponível).</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        CancellationTokenSource? cts;
        Task? poll;
        Task? events;
        lock (_gate)
        {
            cts = _cts;
            poll = _pollLoop;
            events = _eventLoop;
            _cts = null;
            _pollLoop = null;
            _eventLoop = null;
        }

        if (cts is null)
        {
            return;
        }

        cts.Cancel();
        await Task.WhenAll(poll ?? Task.CompletedTask, events ?? Task.CompletedTask).WaitAsync(ct).ConfigureAwait(false);
        cts.Dispose();

        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_client is not null)
            {
                await _client.DisposeAsync().ConfigureAwait(false);
                _client = null;
            }
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Descartando: nada a fazer.
        }
    }

    // ------------------------------------------------------------------
    // Laços
    // ------------------------------------------------------------------

    private async Task PollLoopAsync(CancellationToken token)
    {
        var interval = _options.PollInterval > TimeSpan.Zero ? _options.PollInterval : TimeSpan.FromSeconds(2);
        while (!token.IsCancellationRequested)
        {
            try
            {
                await _wake.WaitAsync(_quiet ? interval * 10 : interval, token).ConfigureAwait(false);
                await RefreshCoreAsync(forceInstallCheck: false, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // O laço nunca para por erro: a próxima volta tenta de novo.
            }
        }
    }

    /// <summary>Assina <c>session.opened/closed</c> só para acordar a consulta na hora (o polling é a garantia).</summary>
    private async Task EventLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            ModBridgeClient? client = null;
            try
            {
                client = await ConnectAsync(token).ConfigureAwait(false);
                Wake();
                var filter = new EventFilter { Types = ["session.opened", "session.closed"] };
                await foreach (var e in client.Events.SubscribeAsync(filter, token).ConfigureAwait(false))
                {
                    Wake();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // Bridge fora do ar ou stream caiu: tenta de novo daqui a pouco.
            }
            finally
            {
                if (client is not null)
                {
                    await client.DisposeAsync().ConfigureAwait(false);
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void Wake()
    {
        if (_wake.CurrentCount == 0)
        {
            _wake.Release();
        }
    }

    private async Task RefreshCoreAsync(bool forceInstallCheck, CancellationToken ct)
    {
        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTime.UtcNow;
            var installInterval = _options.InstallCheckInterval > TimeSpan.Zero
                ? _options.InstallCheckInterval
                : TimeSpan.FromSeconds(30);
            if (_quiet)
            {
                installInterval *= 20;
            }

            if (forceInstallCheck || now - _lastInstallCheck >= installInterval)
            {
                _installs = await Task.Run(() => DetectAll(), ct).ConfigureAwait(false);
                _lastInstallCheck = now;
            }

            var sessions = await ListSessionsSafeAsync(ct).ConfigureAwait(false);
            Publish(Compute(_installs, sessions, _options.IsScriptsRunning));
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private IReadOnlyList<InstallSnapshot> DetectAll()
    {
        var list = new List<InstallSnapshot>(_installers.Count);
        foreach (var installer in _installers)
        {
            GameInstallStatus status;
            try
            {
                status = installer.Detect(_options.GameDirectory?.Invoke(installer.GameId));
            }
            catch (Exception ex)
            {
                status = new GameInstallStatus(
                    InstallState.NotDetected,
                    $"Erro ao procurar {installer.DisplayName}: {ex.Message}",
                    Array.Empty<GameInstallTarget>(),
                    null);
            }

            list.Add(new InstallSnapshot(installer.GameId, installer.DisplayName, status));
        }

        return list;
    }

    /// <summary>Sessões do bridge; bridge fora do ar = lista vazia (e o cliente é refeito na próxima).</summary>
    private async Task<IReadOnlyList<SessionSnapshot>> ListSessionsSafeAsync(CancellationToken ct)
    {
        try
        {
            _client ??= await ConnectAsync(ct).ConfigureAwait(false);
            var sessions = await _client.ListSessionsAsync(ct).ConfigureAwait(false);
            return sessions.Select(SessionSnapshot.From).ToList();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            if (_client is not null)
            {
                await _client.DisposeAsync().ConfigureAwait(false);
                _client = null;
            }

            return Array.Empty<SessionSnapshot>();
        }
    }

    private Task<ModBridgeClient> ConnectAsync(CancellationToken ct) =>
        ModBridgeClient.ConnectAsync(
            new ModBridgeClientOptions
            {
                Address = string.IsNullOrWhiteSpace(_options.ControlAddress) ? null : _options.ControlAddress,
                ConnectTimeout = TimeSpan.FromMilliseconds(1500),
                PipeConnectTimeout = TimeSpan.FromMilliseconds(400),
                DefaultCallTimeout = TimeSpan.FromSeconds(3),
            },
            ct);

    private void Publish(IReadOnlyList<GameStatus> next)
    {
        var previous = Interlocked.Exchange(ref _current, next);
        if (SameList(previous, next))
        {
            return;
        }

        Raise(Changed, next);
        var (connected, disconnected) = Diff(previous, next);
        foreach (var d in disconnected)
        {
            Raise(GameDisconnected, d);
        }

        foreach (var c in connected)
        {
            Raise(GameConnected, c);
        }
    }

    private void Raise<T>(EventHandler<T>? handler, T args)
    {
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, args);
        }
        catch (Exception)
        {
            // Handler do app com erro não pode parar o monitor.
        }
    }

    // ------------------------------------------------------------------
    // Lógica pura (testável sem bridge)
    // ------------------------------------------------------------------

    /// <summary>
    /// Junta detecções e sessões: um item por instalador (na ordem dada) e depois um por jogo sem instalador
    /// que tenha sessão (ordem alfabética do id).
    /// </summary>
    internal static IReadOnlyList<GameStatus> Compute(
        IReadOnlyList<InstallSnapshot> installs,
        IReadOnlyList<SessionSnapshot> sessions,
        Func<string, bool>? isScriptsRunning)
    {
        var result = new List<GameStatus>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var install in installs)
        {
            if (!known.Add(install.GameId))
            {
                continue;
            }

            var mine = sessions.Where(s => string.Equals(s.Game, install.GameId, StringComparison.OrdinalIgnoreCase)).ToList();
            result.Add(Build(install.GameId, install.DisplayName, install.Status, PickSession(mine, isScriptsRunning), isScriptsRunning));
        }

        foreach (var group in sessions
                     .Where(s => !known.Contains(s.Game ?? string.Empty))
                     .GroupBy(s => s.Game ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var gameId = group.Key;
            result.Add(Build(gameId, DisplayNameFor(gameId), null, PickSession(group.ToList(), isScriptsRunning), isScriptsRunning));
        }

        return result;
    }

    /// <summary>Quem conectou e quem desconectou entre dois cálculos (troca de sessão conta como os dois).</summary>
    internal static (IReadOnlyList<GameStatus> Connected, IReadOnlyList<GameStatus> Disconnected) Diff(
        IReadOnlyList<GameStatus> previous,
        IReadOnlyList<GameStatus> next)
    {
        var connected = new List<GameStatus>();
        var disconnected = new List<GameStatus>();
        var before = new Dictionary<string, GameStatus>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in previous)
        {
            before.TryAdd(p.GameId, p);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in next)
        {
            seen.Add(n.GameId);
            before.TryGetValue(n.GameId, out var p);
            if (n.Connected)
            {
                if (p is null || !p.Connected)
                {
                    connected.Add(n);
                }
                else if (!string.Equals(p.SessionId, n.SessionId, StringComparison.Ordinal))
                {
                    disconnected.Add(p);
                    connected.Add(n);
                }
            }
            else if (p is { Connected: true })
            {
                disconnected.Add(p);
            }
        }

        foreach (var p in previous)
        {
            if (p.Connected && !seen.Contains(p.GameId))
            {
                disconnected.Add(p);
            }
        }

        return (connected, disconnected);
    }

    /// <summary>Mesmos status (comparando <see cref="GameStatus.Sides"/> pelo conteúdo)?</summary>
    internal static bool SameStatus(GameStatus a, GameStatus b) =>
        (a with { Sides = b.Sides }).Equals(b) && a.Sides.SequenceEqual(b.Sides, StringComparer.Ordinal);

    internal static bool SameList(IReadOnlyList<GameStatus> a, IReadOnlyList<GameStatus> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (!SameStatus(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Lados do protocolo → <c>client</c>, <c>server</c>, <c>both</c> (sem repetição, nessa ordem).</summary>
    internal static IReadOnlyList<string> SidesOf(IEnumerable<Side> sides)
    {
        bool client = false, server = false, both = false;
        foreach (var side in sides)
        {
            switch (side)
            {
                case Side.Client:
                    client = true;
                    break;
                case Side.Server:
                    server = true;
                    break;
                case Side.Both:
                    both = true;
                    break;
            }
        }

        var list = new List<string>(3);
        if (client)
        {
            list.Add("client");
        }

        if (server)
        {
            list.Add("server");
        }

        if (both)
        {
            list.Add("both");
        }

        return list;
    }

    /// <summary>Nome para mostrar de um jogo pelo id (desconhecido = o próprio id).</summary>
    internal static string DisplayNameFor(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
        {
            return "Jogo desconhecido";
        }

        return s_knownNames.TryGetValue(gameId, out var name) ? name : gameId;
    }

    private static SessionSnapshot? PickSession(IReadOnlyList<SessionSnapshot> sessions, Func<string, bool>? isScriptsRunning)
    {
        if (sessions.Count == 0)
        {
            return null;
        }

        return sessions
            .OrderByDescending(s => IsRunning(isScriptsRunning, s.Id))
            .ThenBy(s => s.ConnectedSince ?? DateTimeOffset.MaxValue)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .First();
    }

    private static bool IsRunning(Func<string, bool>? isScriptsRunning, string sessionId)
    {
        if (isScriptsRunning is null)
        {
            return false;
        }

        try
        {
            return isScriptsRunning(sessionId);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static GameStatus Build(
        string gameId,
        string displayName,
        GameInstallStatus? install,
        SessionSnapshot? session,
        Func<string, bool>? isScriptsRunning)
    {
        var modInstalled = install?.IsModInstalled ?? false;
        // Jogo sem mod (InstallState.NotRequired) conta como "pronto", igual a mod instalado.
        var ready = install?.IsReady ?? false;
        var connected = session is not null;
        var scripts = session is not null && IsRunning(isScriptsRunning, session.Id);
        var state = scripts
            ? GameLinkState.ScriptsRunning
            : connected
                ? GameLinkState.Connected
                : ready ? GameLinkState.ModInstalled : GameLinkState.ModNotInstalled;
        var sides = session?.Sides ?? Array.Empty<string>();

        return new GameStatus(
            gameId,
            displayName,
            state,
            modInstalled,
            install?.InstalledVersion,
            install?.InstalledPath,
            connected,
            session?.Id,
            session?.GameVersion,
            sides,
            session?.ConnectedSince,
            scripts,
            BuildSummary(gameId, displayName, state, install, session, sides));
    }

    /// <summary>
    /// Ex.: "Minecraft 26.4.1: conectado (cliente + servidor) — scripts rodando", "Minecraft: mod instalado, jogo
    /// fechado", "Minecraft: mod não instalado".
    /// </summary>
    internal static string BuildSummary(
        string gameId,
        string displayName,
        GameLinkState state,
        GameInstallStatus? install,
        SessionSnapshot? session,
        IReadOnlyList<string> sides)
    {
        var title = string.IsNullOrWhiteSpace(session?.GameVersion) ? displayName : $"{displayName} {session.GameVersion}";
        var channel = ConnectionChannel(gameId);
        var link = channel is null ? SidesText(sides) : $" via {channel}";
        switch (state)
        {
            case GameLinkState.ScriptsRunning:
                return $"{title}: conectado{link} — scripts rodando";
            case GameLinkState.Connected:
                return $"{title}: conectado{link}";
            case GameLinkState.ModInstalled:
                if (install?.State == InstallState.NotRequired)
                {
                    return channel is null
                        ? $"{displayName}: sem mod — jogo fechado"
                        : $"{displayName}: sem mod ({channel}) — jogo fechado";
                }

                if (install?.State == InstallState.Outdated)
                {
                    var version = string.IsNullOrWhiteSpace(install.InstalledVersion) ? string.Empty : $" {install.InstalledVersion}";
                    return $"{displayName}: mod instalado{version} (desatualizado), jogo fechado";
                }

                return $"{displayName}: mod instalado, jogo fechado";
            default:
                return install?.State switch
                {
                    InstallState.NotSupportedYet => $"{displayName}: ainda não suportado (em breve)",
                    InstallState.NotDetected => $"{displayName}: jogo não encontrado",
                    InstallState.UnsupportedVersion => $"{displayName}: versão não suportada",
                    InstallState.LoaderMissing => gameId.ToLowerInvariant() switch
                    {
                        "minecraft" => $"{displayName}: mod não instalado (falta o Fabric Loader)",
                        "skyrim" => $"{displayName}: mod não instalado (falta o SKSE64)",
                        _ => $"{displayName}: mod não instalado (falta o loader de mods)",
                    },
                    _ => $"{displayName}: mod não instalado",
                };
        }
    }

    /// <summary>Por onde o ModBridge fala com jogos que não usam mod (VRChat: OSC); nulo = mod/Game Link normal.</summary>
    private static string? ConnectionChannel(string gameId) =>
        string.Equals(gameId, "vrchat", StringComparison.OrdinalIgnoreCase) ? "OSC" : null;

    private static string SidesText(IReadOnlyList<string> sides)
    {
        var client = sides.Contains("client", StringComparer.OrdinalIgnoreCase);
        var server = sides.Contains("server", StringComparer.OrdinalIgnoreCase);
        var both = sides.Contains("both", StringComparer.OrdinalIgnoreCase);
        if (both || (client && server))
        {
            return " (cliente + servidor)";
        }

        if (client)
        {
            return " (cliente)";
        }

        return server ? " (servidor)" : string.Empty;
    }
}
