using System.Globalization;
using System.Diagnostics;
using System.IO;
using ModBridge.Installers;
using ModBridge.Runtime;
using ModBridge.Runtime.Diagnostics;
using ModBridge.Runtime.Listening;
using ModBridge.Scripting;
using ModBridge.Sdk;
using ModBridge.Studio.Rpc;
using ModBridge.Studio.Settings;

namespace ModBridge.Studio.Services;

/// <summary>
/// Execução em segundo plano (CONTRACTS §8): o bridge como processo filho (<see cref="BridgeSupervisor"/>), o status
/// por jogo (<see cref="GameStatusMonitor"/>), o projeto ativo rodando sozinho (<see cref="ProjectAgent"/>), a
/// instalação do mod (<see cref="GameInstallers"/>), o driver do controle virtual (<see cref="GamepadDriver"/>) e o
/// iniciar com o Windows (<see cref="AutoStart"/>). Vive enquanto o app vive (janela aberta ou só na bandeja).
/// <para>
/// <b>Um executor por vez</b>: o agente nunca roda junto com a execução manual do Studio (F5). A execução manual
/// chama <see cref="BeginManualRunAsync"/> (para o agente) e, ao terminar, <see cref="EndManualRunAsync"/> (o agente
/// volta se o projeto ativo estiver para rodar automaticamente, ou se o usuário pediu Executar na bandeja).
/// </para>
/// Eventos saem de threads do pool: quem mexe em UI deve levar para o Dispatcher.
/// </summary>
internal sealed partial class RuntimeService : IAsyncDisposable
{
    private const int MaxRecentLog = 400;
    private const string SupervisorPrefix = "[supervisor] ";

    /// <summary>
    /// <c>MODBRIDGE_TEST_INSTANCE=&lt;nome&gt;</c>: este processo convive com o ModBridge da pessoa sem encostar nele — instância
    /// própria e um bridge só dele, em endereços próprios (os jogos abertos não o enxergam). Use com <c>MODBRIDGE_HOME</c>.
    /// <c>MODBRIDGE_TEST_MOCK=1</c> abre junto um jogo simulado; <c>MODBRIDGE_TEST_GAMELINK</c> fixa o endereço para um jogo de teste.
    /// </summary>
    internal static string? TestInstance { get; } =
        Environment.GetEnvironmentVariable("MODBRIDGE_TEST_INSTANCE") is { } name && !string.IsNullOrWhiteSpace(name) ? "teste-" + name.Trim() : null;

    private readonly SettingsStore _settings;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _agentGate = new(1, 1);
    private readonly Queue<ConsoleLineDto> _recentLog = new();
    private readonly GameStatusMonitorOptions _monitorOptions = new();

    private readonly BridgeLogFile _bridgeLog = new(BridgeLogFile.DefaultPath);

    private BridgeSupervisor? _supervisor;
    private GameStatusMonitor? _monitor;
    private volatile bool _quiet;
    private volatile ProjectAgent? _agent;
    private ProjectAgentOptions? _agentOptions;
    private string? _agentProject;
    private ProjectHost? _hookedHost;
    private volatile NameCache? _nameCache;
    private volatile IReadOnlySet<string> _comingSoon = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private volatile string? _lastBridgeError;
    private volatile string? _lastControlAddress;

    // Protegidos por _lock.
    private bool? _userOverride;
    private bool _manualRunActive;
    private string? _manualRunProject;
    private string? _manualRunSession;
    private bool _gamepadBusy;
    private bool _started;
    private bool _ready;
    private bool _disposed;

    private volatile bool _suppressGameNotifications;

    public RuntimeService(SettingsStore settings)
    {
        _settings = settings;
        _monitorOptions.IsScriptsRunning = IsScriptsRunning;
        Cyberpunk.ChosenDirectory = settings.Current.CyberpunkDirectory;
        foreach (var game in GameInstallers.All.OfType<DllGameInstaller>())
        {
            game.ChosenDirectory = settings.Current.GetGameDirectory(game.GameId);
        }
    }

    /// <summary>Algo do status mudou (bridge, agente, projeto ativo, preferências).</summary>
    public event Action? StatusChanged;

    /// <summary>Status dos jogos mudou (lista completa).</summary>
    public event Action<IReadOnlyList<GameStatus>>? GamesChanged;

    /// <summary>Um jogo conectou (já filtrado: não dispara para o que já estava conectado ao abrir o app).</summary>
    public event Action<GameStatus>? GameConnected;

    /// <summary>Um jogo desconectou.</summary>
    public event Action<GameStatus>? GameDisconnected;

    /// <summary>O bridge ficou pronto (iniciado, reiniciado ou anexado): o endereço pode ter mudado.</summary>
    public event Action? BridgeReady;

    /// <summary>Linha de log (bridge, agente, projeto ativo, instalação): nível, categoria, mensagem.</summary>
    public event Action<ScriptLogLevel, string, string>? LogWritten;

    /// <summary>Compilação do projeto ativo (agente) e a pasta do projeto.</summary>
    public event Action<ProjectBuildResult, string>? AgentBuilt;

    /// <summary>Erro de execução de um script do projeto ativo (agente) e a pasta do projeto.</summary>
    public event Action<ScriptErrorEventArgs, string>? AgentScriptError;

    /// <summary>Evento do jogo recebido pelo projeto ativo (agente).</summary>
    public event Action<GameEvent>? AgentEventReceived;

    /// <summary>
    /// O <see cref="ProjectHost"/> do agente mudou (sessão nova, fim, agente parado): nulo = nenhum. Para o painel IA
    /// (cérebros do projeto ativo).
    /// </summary>
    public event Action<ProjectHost?>? AgentHostChanged;

    /// <summary>Host do projeto ativo rodando em segundo plano (nulo = o agente não está rodando scripts).</summary>
    public ProjectHost? AgentHost
    {
        get
        {
            lock (_lock)
            {
                return _hookedHost;
            }
        }
    }

    /// <summary>
    /// A chave que deixa ouvir o microfone e o jogo (CONTRACTS §23): só este processo e o bridge que ele abriu a conhecem.
    /// Nova a cada execução, nunca gravada nem entregue aos scripts.
    /// </summary>
    internal string AudioKey { get; } = AudioListening.NewKey();

    /// <summary>Quem toca o <c>ctx.Voice</c> dos projetos (só fala com a função ligada na tela Áudio).</summary>
    internal IVoiceOutput? Voice { get; set; }

    /// <summary>Estado do bridge supervisionado.</summary>
    public BridgeState BridgeState => _supervisor?.State ?? BridgeState.Stopped;

    /// <summary>Endereço do Control API do bridge supervisionado (nulo = nenhum ainda: descoberta automática).</summary>
    public string? ControlAddress => _supervisor?.ControlAddress;

    /// <summary>Janela fechada: os monitores consultam bem menos; ao voltar, atualizam na hora.</summary>
    public void SetQuiet(bool quiet)
    {
        _quiet = quiet;
        if (_monitor is { } monitor)
        {
            monitor.Quiet = quiet;
        }
    }

    /// <summary>
    /// Modo jogar: mod ainda não compilado é compilado num processo à parte, que fecha em seguida (o compilador ocupa uns 200 MB e não
    /// os devolve). No Studio compila aqui, que é mais rápido a cada vez que se salva.
    /// </summary>
    private async Task CompileElsewhereAsync(string project, CancellationToken ct)
    {
        if (StudioMode.Normalize(_settings.Current.Mode) != StudioMode.Play || Environment.ProcessPath is not { } exe)
        {
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        try
        {
            using var process = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { App.CompileCommand, project } });
            if (process is null)
            {
                return;
            }

            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill();
                ct.ThrowIfCancellationRequested();
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StudioDiagnostics.Write("compilar o mod à parte", ex); // compila aqui mesmo
        }
    }

    /// <summary>Onde ficam os mods já compilados.</summary>
    internal static string CompiledDirectory => Path.Combine(ModBridgeHome.Directory, "compilados");

    /// <summary>Último status por jogo.</summary>
    public IReadOnlyList<GameStatus> Games => _monitor?.Current ?? Array.Empty<GameStatus>();

    /// <summary>Jogo "em breve" (instalador sem suporte ainda)? Usado para enxugar a dica da bandeja.</summary>
    public bool IsComingSoon(string gameId) => _comingSoon.Contains(gameId);

    // ------------------------------------------------------------------ início / fim

    /// <summary>
    /// Ordem recomendada pelo Runtime: supervisor (espera a primeira tentativa; nunca lança) → monitor → agente do
    /// projeto ativo (se for para rodar automaticamente).
    /// </summary>
    public async Task StartAsync()
    {
        lock (_lock)
        {
            if (_started || _disposed)
            {
                return;
            }

            _started = true;
        }

        SyncStartWithWindows();

        var bridgeOptions = new BridgeSupervisorOptions();
        bridgeOptions.EnvironmentVariables[AudioListening.KeyVariable] = AudioKey;
        if (TestInstance is { } test)
        {
            bridgeOptions.AttachToExisting = false;
            bridgeOptions.Arguments = ["--no-prompt", "--control-pipe", "modbridge-" + test, "--control-tcp", "127.0.0.1:0",
                "--gamelink", Environment.GetEnvironmentVariable("MODBRIDGE_TEST_GAMELINK") ?? "127.0.0.1:0", "--no-vrchat",
                .. Environment.GetEnvironmentVariable("MODBRIDGE_TEST_MOCK") == "1" ? new[] { "--mock" } : []];
        }

        var supervisor = new BridgeSupervisor(bridgeOptions);
        supervisor.StateChanged += OnBridgeStateChanged;
        supervisor.Log += OnBridgeLog;
        _supervisor = supervisor;
        RaiseStatus();
        try
        {
            await supervisor.StartAsync();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("iniciar o bridge", ex);
            WriteLog(ScriptLogLevel.Error, "bridge", "Falha ao iniciar o bridge: " + JsonRpcHost.Describe(ex));
        }

        UpdateAddresses();
        lock (_lock)
        {
            if (_disposed)
            {
                return; // o app fechou enquanto o bridge iniciava
            }
        }

        var monitor = new GameStatusMonitor(_monitorOptions);
        monitor.Changed += OnGamesChanged;
        monitor.GameConnected += OnGameConnected;
        monitor.GameDisconnected += OnGameDisconnected;
        monitor.Quiet = _quiet;
        _monitor = monitor;

        // A primeira checagem acontece dentro do StartAsync: o que já estava conectado não vira notificação.
        _suppressGameNotifications = true;
        try
        {
            await monitor.StartAsync();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("iniciar o monitor de jogos", ex);
            WriteLog(ScriptLogLevel.Warning, "jogos", "Falha ao iniciar o monitor de jogos: " + JsonRpcHost.Describe(ex));
        }
        finally
        {
            _suppressGameNotifications = false;
        }

        _ = Task.Run(DetectComingSoon);

        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _ready = true;
        }

        await EnsureAgentAsync();
        RaiseGames(monitor.Current);
        RaiseStatus();
    }

    public async ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _ready = false;
        }

        await _agentGate.WaitAsync();
        try
        {
            await StopAgentCoreAsync();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("parar o agente", ex);
        }
        finally
        {
            _agentGate.Release();
        }

        var monitor = _monitor;
        if (monitor is not null)
        {
            monitor.Changed -= OnGamesChanged;
            monitor.GameConnected -= OnGameConnected;
            monitor.GameDisconnected -= OnGameDisconnected;
            try
            {
                await monitor.DisposeAsync();
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("parar o monitor de jogos", ex);
            }
        }

        var supervisor = _supervisor;
        if (supervisor is not null)
        {
            try
            {
                // Encerra o bridge só se for nosso (no modo anexado só se desliga).
                await supervisor.DisposeAsync();
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("parar o bridge", ex);
            }

            supervisor.StateChanged -= OnBridgeStateChanged;
            supervisor.Log -= OnBridgeLog;
        }

        _bridgeLog.Dispose();
    }

    // ------------------------------------------------------------------ status

    public RuntimeStatusDto GetStatus()
    {
        var settings = _settings.Current;
        var supervisor = _supervisor;
        var agent = _agent;
        var active = NormalizeDirectory(settings.ActiveProject);
        bool manual;
        string? manualProject;
        string? manualSession;
        bool? userOverride;
        bool gamepadBusy;
        lock (_lock)
        {
            manual = _manualRunActive;
            manualProject = _manualRunProject;
            manualSession = _manualRunSession;
            userOverride = _userOverride;
            gamepadBusy = _gamepadBusy;
        }

        var agentProject = _agentProject;
        var wantsAgent = WantedProject(settings) is not null && (userOverride ?? settings.AutoRunActiveProject);
        var agentState = agent is not null
            ? Camel(agent.State.ToString())
            : wantsAgent && manual ? "paused" : "off";

        return new RuntimeStatusDto(
            Camel((supervisor?.State ?? BridgeState.Stopped).ToString()),
            supervisor?.OwnsProcess ?? false,
            supervisor?.ControlAddress,
            supervisor?.GameLinkAddress,
            _lastBridgeError,
            agentState,
            agent?.SessionId,
            active,
            active is null ? null : ProjectName(active),
            settings.AutoRunActiveProject,
            manual,
            manualProject,
            manualSession,
            settings.StartWithWindows,
            settings.CloseToTray,
            settings.GameNotifications,
            gamepadBusy,
            agentProject,
            agentProject is null ? null : ProjectName(agentProject),
            settings.GameMods);
    }

    /// <summary>Últimas linhas de log do segundo plano (para o Console ao abrir o Studio pela bandeja).</summary>
    public IReadOnlyList<ConsoleLineDto> GetRecentLog()
    {
        lock (_recentLog)
        {
            return _recentLog.ToList();
        }
    }

    public static IReadOnlyList<GameStatusDto> ToDtos(IReadOnlyList<GameStatus> games) => games.Select(g => ToDto(g)).ToList();

    public static GameStatusDto ToDto(GameStatus s) => new(
        s.GameId,
        s.DisplayName,
        Camel(s.State.ToString()),
        s.ModInstalled,
        s.ModVersion,
        s.InstalledPath,
        s.Connected,
        s.SessionId,
        s.GameVersion,
        s.Sides.ToList(),
        s.ConnectedSince?.ToUnixTimeMilliseconds(),
        s.ScriptsRunning,
        s.Summary);

    // ------------------------------------------------------------------ projeto ativo / agente

    /// <summary>Define o projeto ativo (nulo/vazio = nenhum) e (re)inicia o agente conforme a configuração.</summary>
    public async Task<RuntimeStatusDto> SetActiveProjectAsync(string? directory)
    {
        string? full = null;
        if (!string.IsNullOrWhiteSpace(directory))
        {
            full = NormalizeDirectory(directory) ?? throw new StudioException("Pasta inválida.");
            if (!Directory.Exists(full))
            {
                throw new StudioException($"A pasta não existe: {full}");
            }

            if (!ScriptProject.IsProject(full))
            {
                throw new StudioException(
                    $"A pasta não é um projeto ModBridge (falta o {ScriptProject.ManifestFileName}): {full}");
            }
        }

        var previous = NormalizeDirectory(_settings.Current.ActiveProject);
        _settings.Update(s => s.ActiveProject = full ?? string.Empty);
        lock (_lock)
        {
            _userOverride = null;
        }

        if (!PathUtil.SamePath(previous, full) || (previous is null) != (full is null))
        {
            WriteLog(
                ScriptLogLevel.Info,
                "agente",
                full is null ? "Nenhum projeto ativo." : $"Projeto ativo: {ProjectName(full)} ({full}).");
        }

        await EnsureAgentAsync();
        return GetStatus();
    }

    /// <summary>A opção "rodar o projeto ativo automaticamente" mudou: volta a seguir a opção.</summary>
    public async Task OnAutoRunChangedAsync()
    {
        lock (_lock)
        {
            _userOverride = null;
        }

        await EnsureAgentAsync();
    }

    /// <summary>Executar o projeto ativo agora (bandeja/Studio), mesmo com "rodar automaticamente" desligado.</summary>
    public async Task<RuntimeStatusDto> StartAgentByUserAsync()
    {
        if (WantedProject(_settings.Current) is null)
        {
            throw new StudioException("Nenhum projeto ativo. Abra um projeto no Studio e defina-o como o projeto ativo.");
        }

        lock (_lock)
        {
            if (_manualRunActive)
            {
                throw new StudioException(
                    "Há uma execução pelo Studio em andamento (F5). Pare-a (Shift+F5) para o projeto ativo rodar em segundo plano.");
            }

            _userOverride = true;
        }

        await EnsureAgentAsync();
        return GetStatus();
    }

    /// <summary>Parar o projeto ativo (bandeja/Studio) até o usuário pedir Executar (ou o app reiniciar).</summary>
    public async Task<RuntimeStatusDto> StopAgentByUserAsync()
    {
        bool hadAgent;
        lock (_lock)
        {
            _userOverride = false;
            hadAgent = _agent is not null;
        }

        await EnsureAgentAsync();
        if (hadAgent)
        {
            WriteLog(ScriptLogLevel.Info, "agente", "Projeto ativo parado (volta com Executar ou ao abrir o ModBridge de novo).");
        }

        return GetStatus();
    }

    /// <summary>
    /// Execução manual (F5) vai começar: o agente para (um executor por vez). Devolve se havia agente rodando/esperando.
    /// </summary>
    public async Task<bool> BeginManualRunAsync(string projectDirectory)
    {
        bool hadAgent;
        lock (_lock)
        {
            _manualRunActive = true;
            _manualRunProject = NormalizeDirectory(projectDirectory);
            _manualRunSession = null;
            hadAgent = _agent is not null;
        }

        await EnsureAgentAsync();
        return hadAgent;
    }

    /// <summary>A execução manual está rodando nesta sessão (para o "scripts rodando" do status do jogo).</summary>
    public void SetManualRunSession(string? sessionId)
    {
        lock (_lock)
        {
            if (!_manualRunActive)
            {
                return;
            }

            _manualRunSession = sessionId;
        }

        _ = RefreshMonitorQuietlyAsync();
        RaiseStatus();
    }

    /// <summary>
    /// A execução manual terminou (Shift+F5, sessão caiu, outro projeto...). <paramref name="resumeAgent"/>: o agente
    /// volta se o projeto ativo estiver para rodar (falso só ao fechar o app).
    /// </summary>
    public async Task EndManualRunAsync(bool resumeAgent = true)
    {
        lock (_lock)
        {
            if (!_manualRunActive)
            {
                return;
            }

            _manualRunActive = false;
            _manualRunProject = null;
            _manualRunSession = null;
        }

        if (resumeAgent)
        {
            await EnsureAgentAsync();
        }

        _ = RefreshMonitorQuietlyAsync();
        RaiseStatus();
    }

    /// <summary>
    /// Para o agente se ele está rodando o projeto <paramref name="directory"/>, executa <paramref name="action"/> e depois
    /// deixa o agente voltar conforme a configuração. Usado quando a pasta do código/estado do projeto muda (vincular a um
    /// nativo ou torná-lo seu): o estado do agente é gravado antes e ele recomeça lendo o lugar novo.
    /// </summary>
    public async Task<T> WithAgentStoppedForAsync<T>(string directory, Func<Task<T>> action)
    {
        var full = NormalizeDirectory(directory);
        await _agentGate.WaitAsync();
        try
        {
            if (_agent is not null && full is not null && PathUtil.SamePath(_agentProject, full))
            {
                await StopAgentCoreAsync();
            }
        }
        finally
        {
            _agentGate.Release();
        }

        try
        {
            return await action();
        }
        finally
        {
            await EnsureAgentAsync();
        }
    }

    /// <summary>Concilia o agente com o desejado: projeto ativo + (opção ou pedido do usuário) + sem execução manual.</summary>
    private async Task EnsureAgentAsync()
    {
        await _agentGate.WaitAsync();
        try
        {
            var settings = _settings.Current;
            var project = WantedProject(settings);
            bool wanted;
            lock (_lock)
            {
                wanted = _ready && !_disposed && project is not null && !_manualRunActive
                         && (_userOverride ?? settings.AutoRunActiveProject);
            }

            if (wanted && !ScriptProject.IsProject(project!))
            {
                WriteLog(
                    ScriptLogLevel.Warning,
                    "agente",
                    $"O projeto ativo não foi encontrado ({project}): nada vai rodar em segundo plano. Defina outro projeto ativo no Studio.");
                wanted = false;
            }

            if (_agent is not null && (!wanted || !PathUtil.SamePath(_agentProject, project) || !RunsWhereItShould(settings)))
            {
                await StopAgentCoreAsync();
            }

            if (wanted && _agent is null)
            {
                await StartAgentCoreAsync(project!);
            }
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("agente do projeto ativo", ex);
            WriteLog(ScriptLogLevel.Error, "agente", "Falha no agente do projeto ativo: " + JsonRpcHost.Describe(ex));
        }
        finally
        {
            _agentGate.Release();
        }

        _ = RefreshMonitorQuietlyAsync();
        RaiseStatus();
    }

    private async Task StartAgentCoreAsync(string project)
    {
        var options = new ProjectAgentOptions
        {
            ProjectDirectory = project,
            PollInterval = TimeSpan.FromSeconds(1),
            CompileCacheDirectory = CompiledDirectory,
            CompileElsewhere = CompileElsewhereAsync,
            ControlAddress = _supervisor?.ControlAddress ?? _lastControlAddress,
            Log = new RuntimeLog(this, "agente"),
            AcceptsGame = game => PathUtil.SamePath(GameMods.For(_settings.Current, game), project),
            Voice = Voice,
        };
        var agent = new ProjectAgent(options);
        agent.StateChanged += OnAgentStateChanged;
        agent.HostChanged += OnAgentHostChanged;
        agent.Built += OnAgentBuilt;
        agent.ScriptError += OnAgentScriptError;
        _agentOptions = options;
        _agentProject = project;
        _agent = agent;
        try
        {
            await agent.StartAsync();
        }
        catch (Exception ex)
        {
            agent.StateChanged -= OnAgentStateChanged;
            agent.HostChanged -= OnAgentHostChanged;
            agent.Built -= OnAgentBuilt;
            agent.ScriptError -= OnAgentScriptError;
            _agent = null;
            _agentOptions = null;
            _agentProject = null;
            await agent.DisposeAsync();
            throw new StudioException("Não foi possível iniciar o projeto ativo: " + JsonRpcHost.Describe(ex));
        }

        WriteLog(
            ScriptLogLevel.Info,
            "agente",
            $"Projeto ativo \"{ProjectName(project)}\" em segundo plano: roda sozinho quando um jogo conectar.");
    }

    private async Task StopAgentCoreAsync()
    {
        var agent = _agent;
        if (agent is null)
        {
            return;
        }

        _agent = null;
        _agentOptions = null;
        _agentProject = null;
        HookHost(null);
        try
        {
            // Para o projeto (OnStop/OnDisconnected) e o laço; não deixa travar o app por um script preso.
            await agent.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception ex)
        {
            WriteLog(ScriptLogLevel.Warning, "agente", "O projeto ativo demorou para parar: " + JsonRpcHost.Describe(ex));
        }
        finally
        {
            agent.StateChanged -= OnAgentStateChanged;
            agent.HostChanged -= OnAgentHostChanged;
            agent.Built -= OnAgentBuilt;
            agent.ScriptError -= OnAgentScriptError;
        }
    }

    /// <summary>O agente criou/descartou o ProjectHost: assina os eventos desde o primeiro.</summary>
    private void OnAgentHostChanged(object? sender, ProjectHost? host)
    {
        if (ReferenceEquals(sender, _agent))
        {
            HookHost(host);
        }
    }

    private void OnAgentStateChanged(object? sender, AgentState state)
    {
        var agent = _agent;
        if (agent is null || !ReferenceEquals(sender, agent))
        {
            return;
        }

        HookHost(agent.Host);
        _ = RefreshMonitorQuietlyAsync();
        RaiseStatus();
    }

    private void OnAgentBuilt(object? sender, ProjectBuildResult result)
    {
        var project = (sender as ProjectAgent) is { } agent && ReferenceEquals(agent, _agent) ? _agentProject : null;
        project ??= NormalizeDirectory(_settings.Current.ActiveProject);
        if (project is null)
        {
            return;
        }

        try
        {
            AgentBuilt?.Invoke(result, project);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("AgentBuilt", ex);
        }
    }

    private void OnAgentScriptError(object? sender, ScriptErrorEventArgs e)
    {
        var project = _agentProject ?? NormalizeDirectory(_settings.Current.ActiveProject);
        if (project is null)
        {
            return;
        }

        try
        {
            AgentScriptError?.Invoke(e, project);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("AgentScriptError", ex);
        }
    }

    /// <summary>Assina os eventos do host do agente (painel Eventos) quando ele muda (sessão nova ou fim).</summary>
    private void HookHost(ProjectHost? host)
    {
        ProjectHost? previous;
        lock (_lock)
        {
            previous = _hookedHost;
            if (ReferenceEquals(previous, host))
            {
                return;
            }

            _hookedHost = host;
        }

        if (previous is not null)
        {
            previous.EventReceived -= OnAgentHostEvent;
        }

        if (host is not null)
        {
            host.EventReceived += OnAgentHostEvent;
        }

        try
        {
            AgentHostChanged?.Invoke(host);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("AgentHostChanged", ex);
        }
    }

    private void OnAgentHostEvent(object? sender, GameEvent e)
    {
        try
        {
            AgentEventReceived?.Invoke(e);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("AgentEventReceived", ex);
        }
    }

    /// <summary>Para o monitor: a sessão tem scripts rodando (agente ou execução manual do Studio)?</summary>
    private bool IsScriptsRunning(string sessionId)
    {
        var agent = _agent;
        if (agent is not null && agent.State == AgentState.Running
            && string.Equals(agent.SessionId, sessionId, StringComparison.Ordinal))
        {
            return true;
        }

        lock (_lock)
        {
            return _manualRunActive && string.Equals(_manualRunSession, sessionId, StringComparison.Ordinal);
        }
    }

    // ------------------------------------------------------------------ bridge

    /// <summary>Reinicia o bridge (botão "Tentar de novo" quando falhou). Anexado: reanexa.</summary>
    public async Task<RuntimeStatusDto> RestartBridgeAsync()
    {
        var supervisor = _supervisor ?? throw new StudioException("O bridge ainda está iniciando; tente de novo em instantes.");
        WriteLog(ScriptLogLevel.Info, "bridge", "Reiniciando o bridge...");
        await supervisor.StopAsync(CancellationToken.None);
        await supervisor.StartAsync(CancellationToken.None);
        return GetStatus();
    }

    private void OnBridgeStateChanged(object? sender, BridgeState state)
    {
        if (state is BridgeState.Running or BridgeState.Attached)
        {
            _lastBridgeError = null;
            UpdateAddresses();
            try
            {
                BridgeReady?.Invoke();
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("BridgeReady", ex);
            }

            _ = RefreshMonitorQuietlyAsync();
        }

        RaiseStatus();
    }

    private void OnBridgeLog(object? sender, BridgeLogLine line)
    {
        _bridgeLog.Write(line);
        var text = line.Text ?? string.Empty;
        ScriptLogLevel level;
        if (text.StartsWith(SupervisorPrefix, StringComparison.Ordinal))
        {
            level = line.IsError ? ScriptLogLevel.Warning : ScriptLogLevel.Info;
            if (line.IsError)
            {
                _lastBridgeError = text[SupervisorPrefix.Length..];
            }
        }
        else
        {
            // Saída do próprio bridge: detalhe (o Console mostra com o nível "Tudo"); erros aparecem como aviso.
            level = line.IsError && text.Contains("error", StringComparison.OrdinalIgnoreCase)
                ? ScriptLogLevel.Warning
                : ScriptLogLevel.Debug;
        }

        WriteLog(level, "bridge", text);
    }

    /// <summary>Repassa o endereço do bridge supervisionado para o monitor e o agente (eles leem a cada conexão).</summary>
    private void UpdateAddresses()
    {
        var address = _supervisor?.ControlAddress;
        if (string.IsNullOrWhiteSpace(address))
        {
            return;
        }

        _lastControlAddress = address;
        _monitorOptions.ControlAddress = address;
        var agentOptions = _agentOptions;
        if (agentOptions is not null)
        {
            agentOptions.ControlAddress = address;
        }
    }

    // ------------------------------------------------------------------ jogos

    private void OnGamesChanged(object? sender, IReadOnlyList<GameStatus> games)
    {
        RaiseGames(games);
        RaiseStatus();
        FollowGames();
    }

    private void OnGameConnected(object? sender, GameStatus status)
    {
        if (_suppressGameNotifications)
        {
            return;
        }

        WriteLog(ScriptLogLevel.Info, "jogos", status.Summary);
        try
        {
            GameConnected?.Invoke(status);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("GameConnected", ex);
        }
    }

    private void OnGameDisconnected(object? sender, GameStatus status)
    {
        if (_suppressGameNotifications)
        {
            return;
        }

        WriteLog(ScriptLogLevel.Info, "jogos", $"{status.DisplayName}: desconectado (sessão {status.SessionId}).");
        try
        {
            GameDisconnected?.Invoke(status);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("GameDisconnected", ex);
        }
    }

    /// <summary>Painel "Jogos e mods": um cartão por instalador (+ jogos sem instalador com sessão, ex.: mock).</summary>
    public async Task<GamesStatusDto> GetGamesAsync(bool refresh, CancellationToken ct)
    {
        var monitor = _monitor;
        if (refresh && monitor is not null)
        {
            try
            {
                await monitor.RefreshAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                WriteLog(ScriptLogLevel.Warning, "jogos", "Falha ao atualizar o status dos jogos: " + JsonRpcHost.Describe(ex));
            }
        }

        var installs = await Task.Run(
            () => GameInstallers.All
                .Select(installer => (Installer: installer, Status: SafeDetect(installer), Bundled: SafeFindBundledMod(installer.GameId)))
                .ToList(),
            ct);

        var live = (_monitor?.Current ?? Array.Empty<GameStatus>()).ToList();
        var cards = new List<GameCardDto>();
        foreach (var (installer, status, bundled) in installs)
        {
            var current = live.FirstOrDefault(s => string.Equals(s.GameId, installer.GameId, StringComparison.OrdinalIgnoreCase));
            cards.Add(new GameCardDto(
                installer.GameId,
                installer.DisplayName,
                current is null ? null : ToDto(current),
                ToDto(status, bundled),
                installer is SkyrimInstaller skyrim ? SafeSkyrimCard(skyrim) : null,
                installer is CyberpunkInstaller cyberpunk ? SafeCyberpunkCard(cyberpunk) : null,
                installer is DllGameInstaller dll ? SafeDllGameCard(dll) : null));
        }

        foreach (var extra in live.Where(s => !installs.Any(i => string.Equals(i.Installer.GameId, s.GameId, StringComparison.OrdinalIgnoreCase))))
        {
            cards.Add(new GameCardDto(extra.GameId, extra.DisplayName, ToDto(extra), null));
        }

        _comingSoon = installs
            .Where(i => i.Status.State == InstallState.NotSupportedYet)
            .Select(i => i.Installer.GameId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return new GamesStatusDto(cards, Camel(this.BridgeState.ToString()));
    }

    /// <summary>Instala (ou atualiza) o mod do pacote no alvo escolhido.</summary>
    public async Task<InstallResultDto> InstallModAsync(string gameId, string targetId, CancellationToken ct)
    {
        var installer = FindInstaller(gameId);
        var (target, mod) = await Task.Run(() => (FindTarget(installer, targetId), GameInstallers.FindBundledMod(installer.GameId)), ct);
        if (target is null)
        {
            throw new StudioException("Esse destino não foi encontrado (o perfil mudou?). Atualize a lista e tente de novo.");
        }

        if (mod is null)
        {
            throw new StudioException(
                $"O mod do {installer.DisplayName} não veio neste pacote. Em desenvolvimento, compile o mod (games/{installer.GameId}) " +
                "ou use o ModBridge.exe publicado (tools/publish.ps1).");
        }

        WriteLog(ScriptLogLevel.Info, "jogos", $"Instalando {Path.GetFileName(mod)} em {target.DisplayName} ({target.ModsDirectory})...");
        InstallResult result;
        try
        {
            result = await installer.InstallAsync(target, mod, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new StudioException("Falha ao instalar o mod: " + JsonRpcHost.Describe(ex));
        }

        WriteLog(result.Success ? ScriptLogLevel.Info : ScriptLogLevel.Error, "jogos", result.Message);
        if (result.Success && installer.GameId == SkyrimInstaller.Id)
        {
            await ReapplyAvatarsQuietlyAsync(ct);
            await ReapplyRemoteDesktopQuietlyAsync(ct);
        }

        await RefreshMonitorQuietlyAsync();
        return new InstallResultDto(result.Success, result.Message, result.InstalledPath);
    }

    /// <summary>Remove o mod do alvo escolhido.</summary>
    public async Task<InstallResultDto> UninstallModAsync(string gameId, string targetId, CancellationToken ct)
    {
        var installer = FindInstaller(gameId);
        var target = await Task.Run(() => FindTarget(installer, targetId), ct)
                     ?? throw new StudioException("Esse destino não foi encontrado (o perfil mudou?). Atualize a lista e tente de novo.");

        WriteLog(ScriptLogLevel.Info, "jogos", $"Removendo o mod do {installer.DisplayName} de {target.DisplayName} ({target.ModsDirectory})...");
        InstallResult result;
        try
        {
            result = await installer.UninstallAsync(target, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new StudioException("Falha ao remover o mod: " + JsonRpcHost.Describe(ex));
        }

        WriteLog(result.Success ? ScriptLogLevel.Info : ScriptLogLevel.Error, "jogos", result.Message);
        await RefreshMonitorQuietlyAsync();
        return new InstallResultDto(result.Success, result.Message, result.InstalledPath);
    }

    private static IGameModInstaller FindInstaller(string gameId) =>
        GameInstallers.Find(gameId ?? string.Empty) ?? throw new StudioException($"Jogo desconhecido: {gameId}.");

    private static GameInstallTarget? FindTarget(IGameModInstaller installer, string targetId) =>
        installer.Detect().Targets.FirstOrDefault(t => string.Equals(t.Id, targetId, StringComparison.Ordinal));

    private static GameInstallStatus SafeDetect(IGameModInstaller installer)
    {
        try
        {
            return installer.Detect();
        }
        catch (Exception ex)
        {
            return new GameInstallStatus(
                InstallState.NotDetected,
                $"Erro ao procurar {installer.DisplayName}: {ex.Message}",
                Array.Empty<GameInstallTarget>(),
                null);
        }
    }

    private static string? SafeFindBundledMod(string gameId)
    {
        try
        {
            return GameInstallers.FindBundledMod(gameId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return null;
        }
    }

    private static GameInstallDto ToDto(GameInstallStatus status, string? bundledFile) => new(
        Camel(status.State.ToString()),
        status.Message,
        status.HelpUrl,
        status.InstalledVersion,
        status.InstalledPath,
        status.BundledVersion,
        bundledFile,
        status.Targets
            .Select(t => new GameTargetDto(
                t.Id,
                t.DisplayName,
                t.ModsDirectory,
                t.LoaderVersion,
                t.InstalledModFile,
                t.InstalledModVersion,
                t.GameVersion))
            .ToList());

    private void DetectComingSoon()
    {
        try
        {
            _comingSoon = GameInstallers.All
                .Where(i => SafeDetect(i).State == InstallState.NotSupportedYet)
                .Select(i => i.GameId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            RaiseStatus();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("detectar jogos", ex);
        }
    }

    private async Task RefreshMonitorQuietlyAsync()
    {
        var monitor = _monitor;
        if (monitor is null)
        {
            return;
        }

        try
        {
            await monitor.RefreshAsync();
        }
        catch (Exception)
        {
            // Monitor parado/descartado ou bridge fora do ar: a próxima volta do laço resolve.
        }
    }

    // ------------------------------------------------------------------ controle virtual

    /// <summary>Status do ViGEmBus pelo bridge (<c>Input.GetInputStatus</c>), com uma conexão curta só para isso.</summary>
    public async Task<GamepadStatusDto> GetGamepadStatusAsync(CancellationToken ct)
    {
        bool busy;
        lock (_lock)
        {
            busy = _gamepadBusy;
        }

        var cli = FindCliQuietly() is not null;
        try
        {
            var options = new ModBridgeClientOptions
            {
                Address = string.IsNullOrWhiteSpace(ControlAddress) ? null : ControlAddress,
                ConnectTimeout = TimeSpan.FromSeconds(2),
                PipeConnectTimeout = TimeSpan.FromMilliseconds(500),
                DefaultCallTimeout = TimeSpan.FromSeconds(4),
            };
            await using var client = await ModBridgeClient.ConnectAsync(options, ct);
            var status = await client.Input.GetStatusAsync(ct);
            return new GamepadStatusDto(
                true,
                status.Gamepad,
                status.Keyboard,
                status.Mouse,
                string.IsNullOrWhiteSpace(status.GamepadReason) ? null : status.GamepadReason,
                string.IsNullOrWhiteSpace(status.GamepadDriverVersion) ? null : status.GamepadDriverVersion,
                null,
                cli,
                busy);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new GamepadStatusDto(false, false, false, false, null, null,
                "Sem resposta do bridge: " + JsonRpcHost.Describe(ex), cli, busy);
        }
    }

    /// <summary>
    /// Instala o ViGEmBus (<c>modbridge.exe setup gamepad --yes</c>; o Windows mostra o UAC). O consentimento é pedido
    /// antes, no front-end. Depois reinicia o bridge (se for nosso) para ele detectar o driver.
    /// </summary>
    public async Task<GamepadInstallResultDto> InstallGamepadDriverAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (_gamepadBusy)
            {
                throw new StudioException("A instalação do driver já está em andamento.");
            }

            _gamepadBusy = true;
        }

        RaiseStatus();
        try
        {
            WriteLog(ScriptLogLevel.Info, "gamepad",
                "Instalando o ViGEmBus (modbridge setup gamepad --yes). O Windows vai pedir permissão de administrador (UAC)...");
            int code;
            try
            {
                code = await GamepadDriver.RunSetupAsync(null, line => WriteLog(ScriptLogLevel.Info, "gamepad", line), ct);
            }
            catch (FileNotFoundException ex)
            {
                throw new StudioException(ex.Message);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                throw new StudioException("Não foi possível rodar o instalador do driver: " + ex.Message);
            }

            if (code != 0)
            {
                var failed = $"A instalação do driver não terminou (código {code.ToString(CultureInfo.InvariantCulture)}). Veja o Console (categoria gamepad).";
                WriteLog(ScriptLogLevel.Error, "gamepad", failed);
                return new GamepadInstallResultDto(false, code, failed, false);
            }

            var supervisor = _supervisor;
            if (supervisor is not null && supervisor.OwnsProcess)
            {
                WriteLog(ScriptLogLevel.Info, "gamepad", "Driver instalado; reiniciando o bridge para detectar o controle virtual...");
                await supervisor.StopAsync(CancellationToken.None);
                await supervisor.StartAsync(CancellationToken.None);
                const string restarted = "Driver instalado e bridge reiniciado.";
                WriteLog(ScriptLogLevel.Info, "gamepad", restarted);
                return new GamepadInstallResultDto(true, 0, restarted, true);
            }

            var message = supervisor?.State == BridgeState.Attached
                ? "Driver instalado. Reinicie o bridge que já estava rodando para ele detectar o controle virtual."
                : "Driver instalado.";
            WriteLog(ScriptLogLevel.Info, "gamepad", message);
            return new GamepadInstallResultDto(true, 0, message, false);
        }
        finally
        {
            lock (_lock)
            {
                _gamepadBusy = false;
            }

            RaiseStatus();
        }
    }

    private static string? FindCliQuietly()
    {
        try
        {
            return BridgeLocator.FindCliExe();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ iniciar com o Windows

    /// <summary>Liga/desliga o início com o Windows (<c>"ModBridge.exe" --tray</c> em HKCU\...\Run).</summary>
    public void SetStartWithWindows(bool enabled)
    {
        try
        {
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe))
                {
                    throw new StudioException("Não foi possível descobrir o caminho do executável do ModBridge.");
                }

                AutoStart.Enable(exe, "--tray");
            }
            else
            {
                AutoStart.Disable();
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException
                                       or InvalidOperationException or PlatformNotSupportedException or ArgumentException)
        {
            throw new StudioException("Não foi possível alterar o início com o Windows: " + ex.Message);
        }

        _settings.Update(s => s.StartWithWindows = enabled);
        WriteLog(ScriptLogLevel.Info, "studio", enabled
            ? "O ModBridge vai iniciar com o Windows (na bandeja)."
            : "O ModBridge não inicia mais com o Windows.");
        RaiseStatus();
    }

    /// <summary>O registro é a fonte da verdade: a configuração só espelha.</summary>
    private void SyncStartWithWindows()
    {
        try
        {
            var enabled = AutoStart.IsEnabled();
            if (_settings.Current.StartWithWindows != enabled)
            {
                _settings.Update(s => s.StartWithWindows = enabled);
            }
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("ler o início com o Windows", ex);
        }
    }

    // ------------------------------------------------------------------ util

    private void RaiseStatus()
    {
        try
        {
            StatusChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("StatusChanged", ex);
        }
    }

    private void RaiseGames(IReadOnlyList<GameStatus> games)
    {
        try
        {
            GamesChanged?.Invoke(games);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("GamesChanged", ex);
        }
    }

    /// <summary>Uma linha no Console (só em memória), com ou sem projeto rodando.</summary>
    internal void WriteLog(ScriptLogLevel level, string category, string message)
    {
        var line = new ConsoleLineDto(
            DateTimeOffset.Now.ToUnixTimeMilliseconds(),
            level switch
            {
                ScriptLogLevel.Debug => "debug",
                ScriptLogLevel.Info => "info",
                ScriptLogLevel.Warning => "warning",
                _ => "error",
            },
            category,
            message);
        lock (_recentLog)
        {
            _recentLog.Enqueue(line);
            while (_recentLog.Count > MaxRecentLog)
            {
                _recentLog.Dequeue();
            }
        }

        try
        {
            LogWritten?.Invoke(level, category, message);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("LogWritten", ex);
        }
    }

    private string ProjectName(string directory)
    {
        var cache = _nameCache;
        if (cache is not null && string.Equals(cache.Directory, directory, StringComparison.OrdinalIgnoreCase))
        {
            return cache.Name;
        }

        string? name = null;
        try
        {
            name = ScriptProject.Load(directory).Manifest.Name;
        }
        catch (Exception)
        {
            // Manifesto ausente/inválido: usa o nome da pasta.
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            name = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
        }

        _nameCache = new NameCache(directory, name);
        return name;
    }

    private static string? NormalizeDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory.Trim().Trim('"')));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary><c>ModNotInstalled</c> → <c>modNotInstalled</c> (valores de enum no JSON).</summary>
    internal static string Camel(string value) =>
        string.IsNullOrEmpty(value) ? value : char.ToLowerInvariant(value[0]) + value[1..];

    private sealed record NameCache(string Directory, string Name);

    /// <summary><see cref="IScriptLog"/> do agente e do projeto ativo → <see cref="LogWritten"/>.</summary>
    private sealed class RuntimeLog : IScriptLog
    {
        private readonly RuntimeService _owner;
        private readonly string _category;

        public RuntimeLog(RuntimeService owner, string category)
        {
            _owner = owner;
            _category = category;
        }

        public void Write(ScriptLogLevel level, string message) => _owner.WriteLog(level, _category, message);

        public IScriptLog ForCategory(string category) =>
            new RuntimeLog(_owner, string.IsNullOrWhiteSpace(category) || category == "agente" ? "agente" : "agente/" + category);
    }
}
