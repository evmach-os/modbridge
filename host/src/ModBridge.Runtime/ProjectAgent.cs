using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;

namespace ModBridge.Runtime;

/// <summary>Estado do <see cref="ProjectAgent"/>.</summary>
public enum AgentState
{
    /// <summary>Parado.</summary>
    Idle,

    /// <summary>Esperando o bridge responder.</summary>
    WaitingForBridge,

    /// <summary>Bridge ok; esperando uma sessão de jogo (do jogo filtrado, se houver).</summary>
    WaitingForGame,

    /// <summary>Projeto rodando numa sessão.</summary>
    Running,

    /// <summary>Erro (projeto inválido, não compilou na partida, falha inesperada); tenta de novo sozinho.</summary>
    Error,
}

/// <summary>Opções do <see cref="ProjectAgent"/>.</summary>
public sealed class ProjectAgentOptions
{
    /// <summary>Pasta do projeto (com <c>modbridge.project.json</c>).</summary>
    public string ProjectDirectory { get; set; } = "";

    /// <summary>Endereço do Control API (nulo = <c>MODBRIDGE_CONTROL</c>, pipe padrão, TCP padrão).</summary>
    public string? ControlAddress { get; set; }

    /// <summary>Jogo aceito (ex.: <c>minecraft</c>); nulo = qualquer jogo.</summary>
    public string? Game { get; set; }

    /// <summary>O projeto roda neste jogo? Consultado a cada procura de sessão (nulo = qualquer jogo).</summary>
    public Func<string, bool>? AcceptsGame { get; set; }

    /// <summary>Log do agente e do projeto.</summary>
    public IScriptLog? Log { get; set; }

    /// <summary>Recompila ao salvar (hot reload do <see cref="ProjectHost"/>).</summary>
    public bool WatchForChanges { get; set; } = true;

    /// <summary>Intervalo da procura de sessões enquanto espera o jogo.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Espera máxima entre tentativas depois de erros (backoff exponencial até aqui).</summary>
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Com vários jogos abertos: qual está na frente (nulo = o mais antigo).</summary>
    public Func<IReadOnlyList<SessionInfo>, SessionInfo?>? Front { get; set; } = FrontGame.Of;

    /// <summary>Pasta dos projetos já compilados (nulo = compila sempre ao ligar).</summary>
    public string? CompileCacheDirectory { get; set; }

    /// <summary>Compila noutro processo (<see cref="ProjectHostOptions.CompileElsewhere"/>).</summary>
    public Func<string, CancellationToken, Task>? CompileElsewhere { get; set; }

    /// <summary>Quem toca o <c>ctx.Voice</c> dos scripts (nulo = ninguém).</summary>
    public IVoiceOutput? Voice { get; set; }
}

/// <summary>
/// Roda o projeto ativo sozinho: espera o bridge, espera uma sessão de jogo, inicia o <see cref="ProjectHost"/>
/// (tick no <c>tickMs</c> do manifesto + eventos); quando a sessão cai, para e volta a esperar. Erros nunca
/// escapam do laço: vão para o log, o estado vira <see cref="AgentState.Error"/> e o agente tenta de novo com
/// backoff. Eventos são disparados em threads do pool.
/// </summary>
public sealed class ProjectAgent : IAsyncDisposable
{
    private readonly ProjectAgentOptions _options;
    private readonly IScriptLog _log;
    private readonly object _gate = new();

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private int _state = (int)AgentState.Idle;
    private volatile string? _sessionId;
    private volatile bool _multiGame;

    /// <summary>Quanto tempo outro jogo fica na frente antes de o nativo mudar para ele (um alt+tab rápido não conta).</summary>
    private const int FollowAfterSeconds = 15;
    private volatile ProjectHost? _host;
    private int _disposed;

    /// <summary>Cria o agente (não faz nada até <see cref="StartAsync"/>).</summary>
    public ProjectAgent(ProjectAgentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _log = (options.Log ?? NullScriptLog.Instance).ForCategory("agente");
    }

    /// <summary>Estado atual.</summary>
    public AgentState State => (AgentState)Volatile.Read(ref _state);

    /// <summary>Sessão em que o projeto está rodando (nulo se nenhuma).</summary>
    public string? SessionId => _sessionId;

    /// <summary>Host do projeto em execução (nulo fora de uma sessão).</summary>
    public ProjectHost? Host => _host;

    /// <summary>Mudou o estado.</summary>
    public event EventHandler<AgentState>? StateChanged;

    /// <summary>
    /// O <see cref="Host"/> mudou (novo <see cref="ProjectHost"/> criado, antes do StartAsync, ou
    /// descartado → null). Assine aqui para pegar <c>EventReceived</c> desde o primeiro evento.
    /// </summary>
    public event EventHandler<ProjectHost?>? HostChanged;

    /// <summary>Compilação do projeto (ok ou não), repassada do <see cref="ProjectHost"/>.</summary>
    public event EventHandler<ProjectBuildResult>? Built;

    /// <summary>Erro de execução de um script, repassado do <see cref="ProjectHost"/>.</summary>
    public event EventHandler<ScriptErrorEventArgs>? ScriptError;

    /// <summary>Começa a esperar bridge e jogo em segundo plano (volta logo). Chamar de novo com o agente ativo não faz nada.</summary>
    public Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(_options.ProjectDirectory))
        {
            throw new InvalidOperationException("ProjectAgentOptions.ProjectDirectory não foi informado.");
        }

        lock (_gate)
        {
            if (_loop is { IsCompleted: false })
            {
                return Task.CompletedTask;
            }

            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Volatile.Write(ref _state, (int)AgentState.Idle);
            _loop = Task.Run(() => RunLoopAsync(token), CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    /// <summary>Para o projeto (OnStop/OnDisconnected) e o laço; estado volta a <see cref="AgentState.Idle"/>.</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        Task? loop;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            loop = _loop;
            cts = _cts;
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (loop is not null)
        {
            await loop.WaitAsync(ct).ConfigureAwait(false);
        }

        SetState(AgentState.Idle);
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
        catch (Exception ex)
        {
            _log.Warn($"erro ao parar o agente: {ex.Message}");
        }

        lock (_gate)
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    // ------------------------------------------------------------------
    // Laço principal
    // ------------------------------------------------------------------

    private enum SessionOutcome
    {
        SessionEnded,
        BridgeLost,
        Failed,
    }

    private async Task RunLoopAsync(CancellationToken token)
    {
        var failures = 0;
        while (!token.IsCancellationRequested)
        {
            try
            {
                SetState(AgentState.WaitingForBridge);
                var client = await ConnectAsync(token).ConfigureAwait(false);
                await using (client.ConfigureAwait(false))
                {
                    _log.Info($"conectado ao bridge em {client.Address}.");
                    while (!token.IsCancellationRequested)
                    {
                        var project = ScriptProject.Load(_options.ProjectDirectory);
                        _multiGame = project.Native?.Info.Titles.Count > 1;
                        SetState(AgentState.WaitingForGame);
                        var info = await WaitForSessionAsync(client, project.Manifest, token).ConfigureAwait(false);
                        if (info is null)
                        {
                            break; // bridge sumiu: reconecta
                        }

                        var outcome = await RunSessionAsync(client, info, project.Manifest, token).ConfigureAwait(false);
                        if (outcome == SessionOutcome.BridgeLost)
                        {
                            break;
                        }

                        if (outcome == SessionOutcome.Failed)
                        {
                            failures++;
                            SetState(AgentState.Error);
                            await Task.Delay(Backoff(failures), token).ConfigureAwait(false);
                        }
                        else
                        {
                            failures = 0;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                failures++;
                if (ex is ModBridgeException or IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    // Erros esperados (projeto sem manifesto, bridge caiu no meio): sem pilha.
                    _log.Error($"erro no agente (tentativa {failures}): {ex.Message}");
                }
                else
                {
                    _log.Error($"erro no agente (tentativa {failures}): {ex.Message}", ex);
                }

                SetState(AgentState.Error);
                try
                {
                    await Task.Delay(Backoff(failures), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        _host = null;
        _sessionId = null;
    }

    /// <summary>Conecta no bridge, tentando de novo (com backoff até 5 s) até conseguir ou cancelar.</summary>
    private async Task<ModBridgeClient> ConnectAsync(CancellationToken token)
    {
        var attempt = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return await ModBridgeClient.ConnectAsync(
                    new ModBridgeClientOptions
                    {
                        Address = string.IsNullOrWhiteSpace(_options.ControlAddress) ? null : _options.ControlAddress,
                        ConnectTimeout = TimeSpan.FromSeconds(2),
                        PipeConnectTimeout = TimeSpan.FromMilliseconds(500),
                    },
                    token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                attempt++;
                if (attempt == 1 || attempt % 30 == 0)
                {
                    var level = ex is FormatException ? ScriptLogLevel.Warning : ScriptLogLevel.Debug;
                    _log.Write(level, $"bridge indisponível ({ex.Message}); tentando de novo.");
                }

                var delay = Backoff(attempt);
                await Task.Delay(delay > TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : delay, token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Espera uma sessão aceitável. Nulo = o bridge parou de responder.</summary>
    private async Task<SessionInfo?> WaitForSessionAsync(ModBridgeClient client, ProjectManifest manifest, CancellationToken token)
    {
        var failures = 0;
        var announced = false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var sessions = await client.ListSessionsAsync(token).ConfigureAwait(false);
                failures = 0;
                var pick = PickSession(Accepted(sessions), manifest.Session, _options.Game, _options.Front);
                if (pick is not null)
                {
                    if (sessions.Count > 1 && string.IsNullOrWhiteSpace(manifest.Session))
                    {
                        _log.Info($"{sessions.Count} jogos abertos: uso {pick.Game} ({pick.Id}), o que está na frente.");
                    }

                    return pick;
                }

                if (!announced)
                {
                    announced = true;
                    _log.Info(DescribeWait(manifest.Session, _options.Game));
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (++failures >= 3)
                {
                    _log.Info($"o bridge parou de responder ({ex.Message}).");
                    return null;
                }
            }

            await Task.Delay(PollInterval, token).ConfigureAwait(false);
        }
    }

    /// <summary>Roda o projeto numa sessão até ela cair (ou cancelar).</summary>
    private async Task<SessionOutcome> RunSessionAsync(
        ModBridgeClient client,
        SessionInfo info,
        ProjectManifest manifest,
        CancellationToken token)
    {
        GameSession session;
        try
        {
            session = await client.GetSessionAsync(info.Id, token).ConfigureAwait(false);
        }
        catch (ModBridgeNotFoundException)
        {
            return SessionOutcome.SessionEnded; // fechou entre a lista e a abertura
        }

        var tickMs = manifest.TickMs <= 0 ? 50 : Math.Clamp(manifest.TickMs, 1, 10_000);
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        ProjectHost? host = null;
        Task? tick = null;
        Task? pump = null;
        Task<(SessionOutcome Outcome, string Reason)>? watch = null;
        try
        {
            host = new ProjectHost(client, session, new ProjectHostOptions
            {
                ProjectDirectory = _options.ProjectDirectory,
                WatchForChanges = _options.WatchForChanges,
                CompileCacheDirectory = _options.CompileCacheDirectory,
                CompileElsewhere = _options.CompileElsewhere,
                Log = _options.Log,
                RunOwner = ProjectRunOwners.Background, // .state/execucao.json: o servidor MCP vê que está rodando
                Voice = _options.Voice,
            });
            host.Built += OnHostBuilt;
            host.ScriptError += OnHostScriptError;
            _sessionId = session.Id;
            _host = host;
            RaiseHostChanged(host);

            _log.Info($"sessão {session.Id} ({session.Game} {session.GameVersion}): iniciando o projeto.");
            var build = await host.StartAsync(sessionCts.Token).ConfigureAwait(false);
            if (build.Success)
            {
                SetState(AgentState.Running);
            }
            else
            {
                _log.Warn("o projeto não compilou; corrija e salve (o agente recompila sozinho).");
                SetState(AgentState.Error);
            }

            tick = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(tickMs), 0, sessionCts.Token);
            pump = PumpLoopAsync(host, sessionCts.Token);
            watch = WatchSessionAsync(client, info, manifest.Session, sessionCts.Token);

            var first = await Task.WhenAny(tick, watch).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (first == watch)
            {
                var (outcome, reason) = await watch.ConfigureAwait(false);
                _log.Info($"sessão {session.Id} encerrada: {reason}.");
                return outcome;
            }

            var error = tick.Exception?.GetBaseException();
            _log.Warn(error is null
                ? $"o laço de ticks terminou sozinho na sessão {session.Id}."
                : $"o laço de ticks falhou na sessão {session.Id}: {error.Message}");
            return SessionOutcome.Failed;
        }
        finally
        {
            try
            {
                sessionCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            await WaitQuietlyAsync(tick).ConfigureAwait(false);
            await WaitQuietlyAsync(pump).ConfigureAwait(false);
            await WaitQuietlyAsync(watch).ConfigureAwait(false);

            if (host is not null)
            {
                try
                {
                    using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await host.StopAsync(stopCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log.Warn($"erro ao parar o projeto: {ex.Message}");
                }

                host.Built -= OnHostBuilt;
                host.ScriptError -= OnHostScriptError;
                try
                {
                    await host.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log.Warn($"erro ao descartar o projeto: {ex.Message}");
                }
            }

            _host = null;
            _sessionId = null;
            RaiseHostChanged(null);
        }
    }

    private void RaiseHostChanged(ProjectHost? host)
    {
        try
        {
            HostChanged?.Invoke(this, host);
        }
        catch (Exception ex)
        {
            _log.Warn($"erro num assinante de HostChanged: {ex.Message}");
        }
    }

    /// <summary>Mantém a assinatura de eventos aberta (reabre se cair) até cancelar.</summary>
    private async Task PumpLoopAsync(ProjectHost host, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await host.PumpEventsAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.Debug($"assinatura de eventos caiu ({ex.Message}); reabrindo.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Vigia a sessão: evento <c>session.closed</c> (rápido) + <c>ListSessions</c> a cada segundo (garantia).
    /// Termina quando a sessão some, quando reaparece como outra instância com o mesmo id (ex.: o bridge
    /// reiniciou e recriou <c>mock-1</c>, ou o jogo reconectou) ou quando o bridge para de responder três vezes
    /// seguidas.
    /// </summary>
    private async Task<(SessionOutcome Outcome, string Reason)> WatchSessionAsync(
        ModBridgeClient client,
        SessionInfo original,
        string? wantedSession,
        CancellationToken ct)
    {
        var sessionId = original.Id;
        var closed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var local = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var events = WatchClosedEventsAsync(client, sessionId, closed, local.Token);
        try
        {
            var failures = 0;
            var away = 0;
            while (true)
            {
                var delay = Task.Delay(TimeSpan.FromSeconds(1), ct);
                if (await Task.WhenAny(delay, closed.Task).ConfigureAwait(false) == closed.Task)
                {
                    return (SessionOutcome.SessionEnded, await closed.Task.ConfigureAwait(false));
                }

                ct.ThrowIfCancellationRequested();
                try
                {
                    var sessions = await client.ListSessionsAsync(ct).ConfigureAwait(false);
                    failures = 0;
                    var now = sessions.FirstOrDefault(s => string.Equals(s.Id, sessionId, StringComparison.Ordinal));
                    if (now is null)
                    {
                        return (SessionOutcome.SessionEnded, "a sessão não está mais no bridge");
                    }

                    if (IsDifferentInstance(original, now))
                    {
                        return (SessionOutcome.SessionEnded, "a sessão foi recriada (o jogo ou o bridge reconectou)");
                    }

                    // O jogador passou para outro jogo aberto: um nativo (que serve em vários jogos) vai junto.
                    var other = sessions.Count > 1 && _multiGame && string.IsNullOrWhiteSpace(wantedSession) && string.IsNullOrWhiteSpace(_options.Game)
                        ? _options.Front?.Invoke(Accepted(sessions))
                        : null;
                    away = other is null || other.Id == sessionId ? 0 : away + 1;
                    if (away >= FollowAfterSeconds)
                    {
                        return (SessionOutcome.SessionEnded, $"você passou para {other!.Game}");
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (++failures >= 3)
                    {
                        return (SessionOutcome.BridgeLost, $"o bridge parou de responder ({ex.Message})");
                    }
                }
            }
        }
        finally
        {
            try
            {
                local.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            await WaitQuietlyAsync(events).ConfigureAwait(false);
        }
    }

    /// <summary>Mesmo id, mas outra abertura da sessão (horário de conexão ou instância diferentes)?</summary>
    internal static bool IsDifferentInstance(SessionInfo original, SessionInfo current)
    {
        if (original.ConnectedAtMs > 0 && current.ConnectedAtMs > 0 && original.ConnectedAtMs != current.ConnectedAtMs)
        {
            return true;
        }

        return !string.IsNullOrEmpty(original.InstanceId)
               && !string.IsNullOrEmpty(current.InstanceId)
               && !string.Equals(original.InstanceId, current.InstanceId, StringComparison.Ordinal);
    }

    private static async Task WatchClosedEventsAsync(
        ModBridgeClient client,
        string sessionId,
        TaskCompletionSource<string> closed,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var filter = new EventFilter { Types = ["session.closed"] };
                await foreach (var e in client.Events.SubscribeAsync(filter, ct).ConfigureAwait(false))
                {
                    if (e.Type == "session.closed" && string.Equals(e.Session, sessionId, StringComparison.Ordinal))
                    {
                        var reason = e.GetString("reason");
                        closed.TrySetResult(string.IsNullOrWhiteSpace(reason) ? "sessão fechada" : $"sessão fechada ({reason})");
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // A vigilância por ListSessions continua valendo; reabre a assinatura daqui a pouco.
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Escolhe a sessão: a do manifesto (<c>session</c>), se informada; senão, com várias, a que <paramref name="front"/>
    /// diz estar na frente, ou a mais antiga (do jogo filtrado ou de qualquer um).
    /// </summary>
    internal static SessionInfo? PickSession(
        IReadOnlyList<SessionInfo> sessions, string? wantedSession, string? game, Func<IReadOnlyList<SessionInfo>, SessionInfo?>? front = null)
    {
        IEnumerable<SessionInfo> candidates = sessions;
        if (!string.IsNullOrWhiteSpace(game))
        {
            candidates = candidates.Where(s => string.Equals(s.Game, game.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(wantedSession))
        {
            var id = wantedSession.Trim();
            return candidates.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
        }

        var open = candidates.ToList();
        if (open.Count > 1 && front?.Invoke(open) is { } first)
        {
            return first;
        }

        return open
            .OrderBy(s => s.ConnectedAtMs <= 0 ? long.MaxValue : s.ConnectedAtMs)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private IReadOnlyList<SessionInfo> Accepted(IReadOnlyList<SessionInfo> sessions) =>
        _options.AcceptsGame is { } accepts ? sessions.Where(s => accepts(s.Game)).ToList() : sessions;

    private static string DescribeWait(string? wantedSession, string? game)
    {
        if (!string.IsNullOrWhiteSpace(wantedSession))
        {
            return $"esperando a sessão '{wantedSession.Trim()}'.";
        }

        return string.IsNullOrWhiteSpace(game)
            ? "esperando um jogo conectar."
            : $"esperando o jogo '{game.Trim()}' conectar.";
    }

    // ------------------------------------------------------------------
    // Eventos e utilidades
    // ------------------------------------------------------------------

    private void OnHostBuilt(object? sender, ProjectBuildResult result)
    {
        try
        {
            Built?.Invoke(this, result);
        }
        catch (Exception ex)
        {
            _log.Warn($"erro num handler de Built: {ex.Message}");
        }

        // Projeto que não compilou na partida e agora compilou: volta a Running.
        if (result.Success && State == AgentState.Error && sender is not null && ReferenceEquals(sender, _host))
        {
            SetState(AgentState.Running);
        }
    }

    private void OnHostScriptError(object? sender, ScriptErrorEventArgs e)
    {
        try
        {
            ScriptError?.Invoke(this, e);
        }
        catch (Exception ex)
        {
            _log.Warn($"erro num handler de ScriptError: {ex.Message}");
        }
    }

    private void SetState(AgentState state)
    {
        var old = (AgentState)Interlocked.Exchange(ref _state, (int)state);
        if (old == state)
        {
            return;
        }

        try
        {
            StateChanged?.Invoke(this, state);
        }
        catch (Exception ex)
        {
            _log.Warn($"erro num handler de StateChanged: {ex.Message}");
        }
    }

    private TimeSpan PollInterval =>
        _options.PollInterval > TimeSpan.Zero ? _options.PollInterval : TimeSpan.FromMilliseconds(500);

    private TimeSpan Backoff(int failures)
    {
        var max = _options.MaxRetryDelay > TimeSpan.Zero ? _options.MaxRetryDelay : TimeSpan.FromSeconds(10);
        var exponent = Math.Clamp(failures - 1, 0, 10);
        var ms = 500d * Math.Pow(2, exponent);
        return TimeSpan.FromMilliseconds(Math.Min(ms, max.TotalMilliseconds));
    }

    private static async Task WaitQuietlyAsync(Task? task)
    {
        if (task is null)
        {
            return;
        }

        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Já cancelado/falho: só não deixa vazar (o motivo foi logado onde aconteceu).
        }
    }
}
