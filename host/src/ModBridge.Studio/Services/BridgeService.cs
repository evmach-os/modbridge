using System.Globalization;
using ModBridge.Runtime;
using ModBridge.Sdk;
using ModBridge.Studio.Rpc;
using ModBridge.Studio.Settings;

namespace ModBridge.Studio.Services;

/// <summary>
/// Conexão com o bridge (Control API) pelo SDK: conecta (endereço das configurações; vazio = pipe → TCP), acompanha as
/// sessões, escolhe a sessão, lê as capacidades e mantém a assinatura de eventos do painel Eventos. Bridge fora do ar
/// = estado "disconnected" e nova tentativa a cada poucos segundos (enquanto a reconexão automática estiver ligada).
/// Nada aqui roda na thread da UI.
/// </summary>
internal sealed class BridgeService : IAsyncDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    private readonly JsonRpcHost _rpc;
    private readonly SettingsStore _settings;
    private readonly ConsoleSink _console;
    private readonly Func<string?>? _runtimeAddress;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly object _lock = new();
    private readonly NotificationBatcher<EventDto> _events;

    private ModBridgeClient? _client;
    private string? _clientConfiguredAddress;
    private GameSession? _session;
    private string _state = "disconnected";
    private string? _error;
    private string? _address;
    private List<SessionDto> _sessions = [];
    private string? _preferredSessionId;
    private bool _autoRetry;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private CancellationTokenSource _wakeup = new();
    private CancellationTokenSource? _eventsCts;
    private volatile bool _includeEntityUpdates;
    private string? _lastStatusJson;

    /// <param name="runtimeAddress">
    /// Endereço do bridge supervisionado pelo app (<c>BridgeSupervisor.ControlAddress</c>); usado quando o endereço
    /// das configurações está vazio (nulo = descoberta automática: pipe → TCP).
    /// </param>
    public BridgeService(JsonRpcHost rpc, SettingsStore settings, ConsoleSink console, Func<string?>? runtimeAddress = null)
    {
        _rpc = rpc;
        _settings = settings;
        _console = console;
        _runtimeAddress = runtimeAddress;
        _events = new NotificationBatcher<EventDto>(
            rpc,
            "events/batch",
            intervalMs: 100,
            maxQueued: 2000,
            maxPerBatch: 400,
            (events, dropped) => new EventBatchDto(events, dropped));
    }

    /// <summary>O cliente foi descartado (bridge caiu ou o usuário desconectou). Argumento: motivo.</summary>
    public event Action<string>? ClientDropped;

    /// <summary>A ligação com o bridge ficou pronta ou caiu.</summary>
    public event Action? StateChanged;

    /// <summary>A sessão escolhida mudou (nula = nenhuma).</summary>
    public event Action<GameSession?>? SessionChanged;

    public ModBridgeClient? Client
    {
        get
        {
            lock (_lock)
            {
                return _client;
            }
        }
    }

    public GameSession? Session
    {
        get
        {
            lock (_lock)
            {
                return _session;
            }
        }
    }

    // ------------------------------------------------------------------ API (RPC)

    public BridgeStatusDto GetStatus()
    {
        lock (_lock)
        {
            return new BridgeStatusDto(_state, _address, _error, _sessions.ToList(), _session?.Id, _autoRetry);
        }
    }

    public SessionDetailsDto? GetSessionDetails()
    {
        var session = Session;
        return session is null ? null : Describe(session);
    }

    /// <summary>Liga a conexão automática (ao abrir o Studio, se configurado).</summary>
    public void StartAutoConnect()
    {
        lock (_lock)
        {
            _autoRetry = true;
        }

        EnsureLoop();
    }

    /// <summary>Conecta agora (botão Conectar/Tentar de novo). <paramref name="address"/> não nulo = grava nas configurações.</summary>
    public async Task<BridgeStatusDto> ConnectAsync(string? address, CancellationToken ct)
    {
        if (address is not null)
        {
            var trimmed = address.Trim();
            if (trimmed.Length > 0 && !ControlAddress.TryParse(trimmed, out _))
            {
                throw new StudioException("Endereço inválido. Use pipe://nome ou tcp://host:porta (vazio = automático).");
            }

            _settings.Update(s => s.ControlAddress = trimmed);
        }

        lock (_lock)
        {
            _autoRetry = true;
        }

        var desired = ConfiguredAddress();
        string? connectedWith;
        string? actual;
        lock (_lock)
        {
            connectedWith = _client is null ? null : _clientConfiguredAddress ?? string.Empty;
            actual = _client?.Address.ToString();
        }

        // Já conectado exatamente onde se quer (ex.: conectou no automático e o bridge supervisionado está no mesmo
        // pipe): não derruba a conexão (nem a execução em andamento).
        var sameEndpoint = desired is not null && actual is not null
                           && ControlAddress.TryParse(desired, out var desiredParsed)
                           && string.Equals(desiredParsed.ToString(), actual, StringComparison.OrdinalIgnoreCase);
        if (connectedWith is not null && !sameEndpoint
            && !string.Equals(connectedWith, desired ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            await DropClientAsync("endereço do Control API alterado", lost: false);
        }

        if (Client is null)
        {
            await TryConnectAsync(userInitiated: true, ct);
        }

        EnsureLoop();
        return GetStatus();
    }

    public async Task<BridgeStatusDto> DisconnectAsync()
    {
        CancellationTokenSource? loop;
        lock (_lock)
        {
            _autoRetry = false;
            loop = _loopCts;
            _loopCts = null;
            _loopTask = null;
        }

        CancelQuietly(loop);
        await DropClientAsync("desconectado pelo usuário", lost: false);
        SetState("disconnected", null, _address);
        return GetStatus();
    }

    public async Task<SessionDetailsDto?> SelectSessionAsync(string? id, CancellationToken ct)
    {
        lock (_lock)
        {
            _preferredSessionId = string.IsNullOrWhiteSpace(id) ? null : id;
        }

        if (string.IsNullOrWhiteSpace(id))
        {
            SetSession(null);
            return null;
        }

        var session = await SelectSessionCoreAsync(id, ct);
        return Describe(session);
    }

    /// <summary>
    /// Sessão para executar o projeto: a escolhida no painel; senão a do manifesto; senão a única conectada.
    /// </summary>
    public async Task<GameSession> EnsureSessionAsync(string? manifestSession, CancellationToken ct)
    {
        var client = Client ?? throw new StudioException(
            "Sem conexão com o bridge. Abra o jogo com o mod ModBridge e clique em Conectar no painel Execução (Avançado).");
        var current = Session;
        if (current is not null)
        {
            return current;
        }

        if (!string.IsNullOrWhiteSpace(manifestSession))
        {
            return await SelectSessionCoreAsync(manifestSession, ct);
        }

        var sessions = await client.ListSessionsAsync(ct);
        if (sessions.Count == 0)
        {
            throw new StudioException("Nenhuma sessão de jogo conectada ao bridge. Abra um mundo no jogo e tente de novo.");
        }

        if (sessions.Count > 1)
        {
            var front = FrontGame.Of(sessions)
                        ?? throw new StudioException("Há vários jogos conectados e nenhum com janela aberta: escolha um no painel Execução.");
            _console.Info("bridge", $"{sessions.Count} jogos conectados: uso {front.Game} ({front.Id}), o que está na frente. Para outro, escolha no painel Execução.");
            return await SelectSessionCoreAsync(front.Id, ct);
        }

        return await SelectSessionCoreAsync(sessions[0].Id, ct);
    }

    /// <summary>Inclui (ou não) <c>entity.updated</c> na assinatura do painel Eventos.</summary>
    public void ConfigureEvents(bool includeEntityUpdates)
    {
        if (_includeEntityUpdates == includeEntityUpdates)
        {
            return;
        }

        _includeEntityUpdates = includeEntityUpdates;
        RestartEventStream();
    }

    /// <summary>
    /// O bridge supervisionado ficou pronto (iniciou, reiniciou ou se anexou). Com o endereço das configurações vazio:
    /// se o cliente atual aponta para outro endereço, reconecta; senão só acorda o laço (reconexão imediata em vez de
    /// esperar os 5 s). Com a reconexão automática desligada (usuário desconectou), não faz nada.
    /// </summary>
    public void OnRuntimeBridgeReady()
    {
        if (!string.IsNullOrWhiteSpace(_settings.Current.ControlAddress))
        {
            EnsureLoop();
            return;
        }

        var desired = _runtimeAddress?.Invoke();
        ModBridgeClient? client;
        bool autoRetry;
        lock (_lock)
        {
            client = _client;
            autoRetry = _autoRetry;
        }

        if (client is not null && autoRetry && !string.IsNullOrWhiteSpace(desired)
            && ControlAddress.TryParse(desired, out var parsed)
            && !string.Equals(parsed.ToString(), client.Address.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            _ = ReconnectAsync("o bridge do ModBridge mudou de endereço");
            return;
        }

        EnsureLoop();
    }

    private async Task ReconnectAsync(string reason)
    {
        try
        {
            await DropClientAsync(reason, lost: false);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("reconectar ao bridge", ex);
        }

        EnsureLoop();
    }

    /// <summary>
    /// Evento recebido pelo projeto ativo (agente em segundo plano) → painel Eventos, a não ser que a assinatura do
    /// próprio painel já cubra essa sessão (evita duplicar).
    /// </summary>
    public void PublishExternalEvent(GameEvent e)
    {
        if (!_includeEntityUpdates && string.Equals(e.Type, "entity.updated", StringComparison.Ordinal))
        {
            return;
        }

        lock (_lock)
        {
            if (_eventsCts is not null && string.Equals(_session?.Id, e.Session, StringComparison.Ordinal))
            {
                return;
            }
        }

        try
        {
            _events.Add(ToDto(e));
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("evento do agente", ex);
        }
    }

    // ------------------------------------------------------------------ laço de conexão

    private void EnsureLoop()
    {
        lock (_lock)
        {
            if (!_autoRetry)
            {
                return;
            }

            if (_loopTask is { IsCompleted: false })
            {
                CancelQuietly(_wakeup);
                return;
            }

            var cts = new CancellationTokenSource();
            _loopCts = cts;
            _loopTask = Task.Run(() => LoopAsync(cts.Token));
        }
    }

    private volatile bool _quiet;

    /// <summary>Janela fechada: consulta as sessões bem menos; ao voltar, atualiza na hora.</summary>
    public void SetQuiet(bool quiet)
    {
        var woke = _quiet && !quiet;
        _quiet = quiet;
        if (woke)
        {
            lock (_lock)
            {
                CancelQuietly(_wakeup);
            }
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (Client is null)
                {
                    await TryConnectAsync(userInitiated: false, ct);
                    if (Client is null)
                    {
                        await DelayOrWakeAsync(RetryInterval, ct);
                        continue;
                    }
                }

                await RefreshSessionsAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                await DropClientAsync(JsonRpcHost.Describe(ex), lost: true);
                await DelayOrWakeAsync(RetryInterval, ct);
                continue;
            }

            await DelayOrWakeAsync(_quiet ? PollInterval * 10 : PollInterval, ct);
        }
    }

    private async Task DelayOrWakeAsync(TimeSpan delay, CancellationToken ct)
    {
        CancellationTokenSource wake;
        lock (_lock)
        {
            wake = _wakeup;
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, wake.Token);
            await Task.Delay(delay, linked.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            lock (_lock)
            {
                if (ReferenceEquals(_wakeup, wake))
                {
                    _wakeup = new CancellationTokenSource();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Laço encerrado.
        }
    }

    private async Task TryConnectAsync(bool userInitiated, CancellationToken ct)
    {
        await _connectGate.WaitAsync(ct);
        ModBridgeClient? connected = null;
        try
        {
            if (Client is not null)
            {
                return;
            }

            var configured = ConfiguredAddress();
            var shown = configured ?? "automático (pipe → TCP)";
            if (userInitiated)
            {
                SetState("connecting", null, shown);
            }

            try
            {
                connected = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions { Address = configured }, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                SetState("disconnected", null, shown);
                throw;
            }
            catch (Exception ex)
            {
                SetState("disconnected", JsonRpcHost.Describe(ex), shown);
                if (userInitiated)
                {
                    _console.Warn("bridge", "Não foi possível conectar ao bridge: " + JsonRpcHost.Describe(ex));
                }

                return;
            }

            lock (_lock)
            {
                _client = connected;
                _clientConfiguredAddress = configured ?? string.Empty;
            }

            SetState("connected", null, connected.Address.ToString());
            _console.Info("bridge", $"Conectado ao bridge ({connected.Address}).");
        }
        finally
        {
            _connectGate.Release();
        }

        if (connected is not null)
        {
            try
            {
                await RefreshSessionsAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await DropClientAsync(JsonRpcHost.Describe(ex), lost: true);
            }
        }
    }

    private async Task RefreshSessionsAsync(CancellationToken ct)
    {
        var client = Client;
        if (client is null)
        {
            return;
        }

        var list = await client.ListSessionsAsync(ct);
        var dtos = list
            .Select(s => new SessionDto(s.Id, s.Game, s.GameVersion, s.ConnectedAtMs))
            .OrderBy(s => s.Id, StringComparer.Ordinal)
            .ToList();

        bool changed;
        lock (_lock)
        {
            changed = !_sessions.SequenceEqual(dtos);
            _sessions = dtos;
        }

        if (changed)
        {
            NotifyStatus();
        }

        var current = Session;
        if (current is not null && !dtos.Any(d => d.Id == current.Id))
        {
            _console.Warn("bridge", $"A sessão {current.Id} foi encerrada.");
            SetSession(null);
        }

        if (Session is null && dtos.Count > 0)
        {
            string? preferred;
            lock (_lock)
            {
                preferred = _preferredSessionId;
            }

            string? pick = null;
            if (preferred is not null && dtos.Any(d => d.Id == preferred))
            {
                pick = preferred;
            }
            else if (dtos.Count == 1)
            {
                pick = dtos[0].Id;
            }
            else if (preferred is null && FrontGame.Of(list) is { } front)
            {
                pick = front.Id;
                _console.Info("bridge", $"{dtos.Count} jogos conectados: o painel mostra {front.Game} ({front.Id}), o que está na frente.");
            }

            if (pick is not null)
            {
                try
                {
                    await SelectSessionCoreAsync(pick, ct);
                }
                catch (StudioException)
                {
                    // A sessão sumiu entre a listagem e a abertura: a próxima volta do laço resolve.
                }
            }
        }
    }

    private async Task<GameSession> SelectSessionCoreAsync(string id, CancellationToken ct)
    {
        var client = Client ?? throw new StudioException("Sem conexão com o bridge.");
        GameSession session;
        try
        {
            session = await client.GetSessionAsync(id, ct);
        }
        catch (ModBridgeNotFoundException ex)
        {
            throw new StudioException(ex.Message);
        }

        SetSession(session);
        return session;
    }

    private void SetSession(GameSession? session)
    {
        bool changed;
        lock (_lock)
        {
            changed = !string.Equals(_session?.Id, session?.Id, StringComparison.Ordinal) || !ReferenceEquals(_session, session);
            _session = session;
        }

        if (!changed)
        {
            return;
        }

        RestartEventStream();
        NotifyStatus();
        _rpc.Notify("session/changed", session is null ? null : Describe(session));
        if (session is not null)
        {
            _console.Info("bridge", $"Sessão: {session.Id} ({session.Game} {session.GameVersion}), {session.Capabilities.Count} capacidade(s).");
        }

        try
        {
            SessionChanged?.Invoke(session);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("SessionChanged", ex);
        }
    }

    private async Task DropClientAsync(string reason, bool lost)
    {
        ModBridgeClient? client;
        lock (_lock)
        {
            client = _client;
            _client = null;
            _clientConfiguredAddress = null;
            _sessions = [];
        }

        if (client is null)
        {
            return;
        }

        if (lost)
        {
            _console.Warn("bridge", $"Conexão com o bridge perdida: {reason}");
        }

        try
        {
            ClientDropped?.Invoke(reason);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("ClientDropped", ex);
        }

        SetSession(null);
        SetState("disconnected", lost ? reason : null, _address);
        try
        {
            await client.DisposeAsync();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("descartar cliente", ex);
        }
    }

    // ------------------------------------------------------------------ eventos (painel Eventos)

    private void RestartEventStream()
    {
        CancellationTokenSource? previous;
        CancellationTokenSource? next = null;
        ModBridgeClient? client;
        string? sessionId;
        lock (_lock)
        {
            previous = _eventsCts;
            _eventsCts = null;
            client = _client;
            sessionId = _session?.Id;
            if (client is not null && sessionId is not null)
            {
                next = new CancellationTokenSource();
                _eventsCts = next;
            }
        }

        CancelQuietly(previous);
        if (next is not null && client is not null && sessionId is not null)
        {
            var token = next.Token;
            _ = Task.Run(() => PumpEventsAsync(client, sessionId, token));
        }
    }

    private async Task PumpEventsAsync(ModBridgeClient client, string sessionId, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var filter = new EventFilter { Session = sessionId, IncludeEntityUpdates = _includeEntityUpdates };
                await foreach (var e in client.Events.SubscribeAsync(filter, ct))
                {
                    _events.Add(ToDto(e));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                _console.Debug("bridge", "Assinatura de eventos do painel caiu: " + JsonRpcHost.Describe(ex));
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static EventDto ToDto(GameEvent e)
    {
        var data = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in e.Data)
        {
            data[kv.Key] = kv.Value?.Describe() ?? string.Empty;
        }

        if (e.Entity is { } entity)
        {
            data["entity"] = entity.Describe();
        }

        if (e.Perception is { } perception)
        {
            data["perception"] = string.Create(
                CultureInfo.InvariantCulture,
                $"vistos={perception.Seen.Count} ouvidos={perception.Heard.Count}");
        }

        return new EventDto(
            e.TimestampMs,
            e.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
            e.Type,
            e.Session,
            string.IsNullOrEmpty(e.SourceId) ? null : e.SourceId,
            string.IsNullOrEmpty(e.TargetId) ? null : e.TargetId,
            data,
            e.ToString());
    }

    // ------------------------------------------------------------------ util

    private static SessionDetailsDto Describe(GameSession session)
    {
        var capabilities = session.Capabilities
            .Select(c => new CapabilityDto(
                c.Name,
                (int)c.Version,
                c.Params.Count == 0 ? null : string.Join(", ", c.Params.Select(kv => kv.Key + "=" + (kv.Value?.Describe() ?? string.Empty)))))
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .ToList();
        return new SessionDetailsDto(session.Id, session.Game, session.GameVersion, capabilities);
    }

    /// <summary>Endereço das configurações; vazio = o do bridge supervisionado; sem ele = nulo (automático).</summary>
    private string? ConfiguredAddress()
    {
        var address = _settings.Current.ControlAddress;
        if (!string.IsNullOrWhiteSpace(address))
        {
            return address.Trim();
        }

        string? runtime = null;
        try
        {
            runtime = _runtimeAddress?.Invoke();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("endereço do bridge supervisionado", ex);
        }

        return string.IsNullOrWhiteSpace(runtime) ? null : runtime.Trim();
    }

    private void SetState(string state, string? error, string? address)
    {
        lock (_lock)
        {
            _state = state;
            _error = error;
            _address = address;
        }

        NotifyStatus();
        StateChanged?.Invoke();
    }

    private void NotifyStatus()
    {
        var status = GetStatus();
        var json = System.Text.Json.JsonSerializer.Serialize(status, JsonRpcHost.JsonOptions);
        lock (_lock)
        {
            if (json == _lastStatusJson)
            {
                return;
            }

            _lastStatusJson = json;
        }

        _rpc.Notify("bridge/status", status);
    }

    private static void CancelQuietly(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? loop;
        CancellationTokenSource? events;
        lock (_lock)
        {
            _autoRetry = false;
            loop = _loopCts;
            events = _eventsCts;
            _loopCts = null;
            _eventsCts = null;
        }

        CancelQuietly(loop);
        CancelQuietly(events);
        ModBridgeClient? client;
        lock (_lock)
        {
            client = _client;
            _client = null;
            _session = null;
        }

        if (client is not null)
        {
            try
            {
                await client.DisposeAsync();
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("descartar cliente", ex);
            }
        }

        _events.Dispose();
    }
}
