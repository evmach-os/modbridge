using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Memory;
using ModBridge.ScriptEngine;
using ModBridge.Scripting.Lang;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Opções do <see cref="ProjectHost"/>.</summary>
public sealed class ProjectHostOptions
{
    /// <summary>Pasta do projeto (com <c>modbridge.project.json</c>).</summary>
    public string ProjectDirectory { get; set; } = string.Empty;

    /// <summary>Hot reload ao salvar (FileSystemWatcher na pasta do projeto).</summary>
    public bool WatchForChanges { get; set; } = true;

    /// <summary>Espera após o último evento de arquivo antes de recompilar (editores salvam em rajadas).</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(120);

    /// <summary>
    /// Pasta onde o estado é salvo ao parar e lido ao iniciar (nulo = <see cref="ScriptProject.StateDirectory"/>:
    /// <c>&lt;projeto&gt;/.state</c>, ou <c>&lt;dados&gt;/nativos/&lt;id&gt;/.state</c> num projeto vinculado). A memória de
    /// personagem fica em <c>&lt;estado&gt;/memoria</c> (ou <c>&lt;estado&gt;/memoria.db</c> no SQLite).
    /// </summary>
    public string? StateDirectory { get; set; }

    /// <summary>Salva/restaura o estado em disco (<see cref="StateDirectory"/>). Padrão: sim.</summary>
    public bool PersistState { get; set; } = true;

    /// <summary>
    /// Pasta dos nativos (projetos prontos do app) onde o <c>"nativeRef"</c> do manifesto é procurado (nulo =
    /// <see cref="NativeProjects.DefaultDirectory"/>). Projeto vinculado: compila os <c>.cs</c> do nativo e, sem
    /// <see cref="StateDirectory"/>, guarda o estado em <c>&lt;dados&gt;/nativos/&lt;id&gt;/.state</c>.
    /// </summary>
    public string? NativesDirectory { get; set; }

    /// <summary>Pasta de dados dos projetos vinculados a nativos (nulo = <see cref="NativeProjects.DefaultDataDirectory"/>).</summary>
    public string? NativesDataDirectory { get; set; }

    /// <summary>Log (nulo = console).</summary>
    public IScriptLog? Log { get; set; }

    /// <summary>Tempo máximo para o item atual, as ações, OnDisconnectedAsync e OnStop ao descarregar.</summary>
    public TimeSpan StopTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Eventos pendentes por componente antes de descartar.</summary>
    public int EventQueueCapacity { get; set; } = 1024;

    /// <summary>DLLs extras referenciadas pelo projeto.</summary>
    public IReadOnlyList<string>? AdditionalReferences { get; set; }

    /// <summary>Pasta dos projetos já compilados: sem mudança no código, liga sem compilar (nulo = compila sempre).</summary>
    public string? CompileCacheDirectory { get; set; }

    /// <summary>
    /// Compila o projeto noutro processo (<see cref="ProjectHost.CompileAheadAsync"/>) e deixa o resultado em
    /// <see cref="CompileCacheDirectory"/>: quem roda não fica com o compilador na memória. Só é chamado quando falta; se não deixar
    /// nada pronto (código com erro, processo que não abriu), compila aqui mesmo.
    /// </summary>
    public Func<string, CancellationToken, Task>? CompileElsewhere { get; set; }

    /// <summary>
    /// Quem roda o projeto (<see cref="ProjectRunOwners"/>; nulo = <c>host</c>). Enquanto roda, o marcador
    /// <c>&lt;projeto&gt;/.state/execucao.json</c> avisa outros processos (o servidor MCP não roda o mesmo projeto de novo)
    /// e o log vai também para <c>.state/execucao.log</c> (<see cref="ProjectRunMarker"/>).
    /// </summary>
    public string? RunOwner { get; set; }

    /// <summary>
    /// Nível 2 dos reflexos fixo (testes, ferramentas). Nulo = o do ambiente de IA (<see cref="ReflexChoosers"/>), o
    /// mesmo caminho dos cérebros.
    /// </summary>
    public IReflexChooser? ReflexChooser { get; set; }

    /// <summary>Quem toca o <c>ctx.Voice</c> dos scripts (nulo = ninguém).</summary>
    public IVoiceOutput? Voice { get; set; }
}

/// <summary>Resultado de uma compilação do projeto (com ou sem sucesso).</summary>
/// <param name="Success">Compilou e carregou? Falso = a versão anterior (se houver) continua rodando.</param>
/// <param name="Version">Versão que ficou rodando: a nova, se deu certo; a anterior (0 = nenhuma), se não.</param>
/// <param name="Diagnostics">Erros, avisos e informações (compilador <c>CSxxxx</c> e carga <c>MBxxxx</c>).</param>
/// <param name="Duration">Tempo total (ler, compilar, carregar e trocar).</param>
/// <param name="Components">Componentes da versão que ficou rodando.</param>
public sealed record ProjectBuildResult(
    bool Success,
    int Version,
    IReadOnlyList<ScriptDiagnostic> Diagnostics,
    TimeSpan Duration,
    IReadOnlyList<ProjectComponentInfo> Components);

/// <summary>Componente encontrado no projeto.</summary>
/// <param name="Kind"><c>main</c> | <c>event</c> | <c>sync-action</c> | <c>async-action</c> | <c>brain</c> | <c>connection</c> (ver <see cref="ProjectComponentKinds"/>).</param>
/// <param name="Name">Nome: da ação (<c>[Action]</c>), do cérebro (<c>[Brain]</c>) ou da classe.</param>
/// <param name="TypeName">Nome completo da classe.</param>
/// <param name="File">Arquivo da classe (caminho absoluto).</param>
/// <param name="EventType">Para <c>event</c>: o tipo/curinga de um <c>[OnEvent]</c> (uma entrada por atributo).</param>
public sealed record ProjectComponentInfo(string Kind, string Name, string TypeName, string File, string? EventType);

/// <summary>Valores de <see cref="ProjectComponentInfo.Kind"/>.</summary>
public static class ProjectComponentKinds
{
    /// <summary>Ação principal (<see cref="IModScript"/>).</summary>
    public const string Main = "main";

    /// <summary>Ação de evento (<see cref="IEventHandler"/> + <see cref="OnEventAttribute"/>).</summary>
    public const string Event = "event";

    /// <summary>Ação síncrona (<see cref="ISyncAction"/> + <see cref="ActionAttribute"/>).</summary>
    public const string SyncAction = "sync-action";

    /// <summary>Ação assíncrona (<see cref="IAsyncAction"/> + <see cref="ActionAttribute"/>).</summary>
    public const string AsyncAction = "async-action";

    /// <summary>Cérebro de IA (<see cref="Brain{TDecision}"/> + <see cref="BrainAttribute"/>).</summary>
    public const string Brain = "brain";

    /// <summary>Conexão (<see cref="IConnectionHandler"/>).</summary>
    public const string Connection = "connection";

    /// <summary>Reflexo (cérebro reativo, <see cref="ReflexAttribute"/>; pasta <c>Reflexos/</c>).</summary>
    public const string Reflex = "reflex";
}

/// <summary>
/// Executa um projeto (<see cref="ScriptProject"/>): compila todos os <c>*.cs</c> num só assembly por versão
/// (<see cref="AssemblyLoadContext"/> coletável), descobre os componentes pelos tipos/atributos, entrega ticks e
/// eventos, executa ações e recarrega ao salvar. Erro de compilação mantém a versão anterior rodando; erros de
/// execução vão para o log e para <see cref="ScriptError"/> e nunca derrubam o host. Cada componente tem seu
/// <see cref="ScriptContext"/> e seu <see cref="ScriptState"/>, preservado entre recargas pelo nome completo da
/// classe. Cérebros (<c>[Brain]</c>) rodam num laço próprio cada, ligados à versão (ver <see cref="ListBrains"/>).
/// </summary>
public sealed partial class ProjectHost : IAsyncDisposable, IScriptEnvironment
{
    private static readonly JsonSerializerOptions s_indented = new() { WriteIndented = true };
    private static readonly byte[] s_separator = [0];

    private readonly ProjectHostOptions _options;
    private readonly IScriptLog _log;
    private readonly ScriptCompiler _compiler;
    private readonly string _stateDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, string> _stateStore = new(StringComparer.Ordinal);
    private readonly List<WeakReference> _unloaded = [];
    private readonly object _pendingLock = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly IDisposable _hostWork;
    private readonly ScriptAi _ai;
    private readonly ScriptMemoryHost _memory;
    private readonly ProjectRunMarker _run;
    private ProjectVersion? _current;
    private ProjectComponent[] _components = [];
    private ProjectBuildResult? _lastBuild;
    private PendingChange? _pending;
    private FileSystemWatcher? _watcher;
    /// <summary>Prazo para tirar do jogo o que o projeto criou; os pedidos já enviados continuam no jogo.</summary>
    private static readonly TimeSpan s_despawnLimit = TimeSpan.FromSeconds(3);
    private readonly SpawnedEntities _spawned;
    private GameSession _session;
    private string? _lastAttemptHash;
    private int _versionCounter;
    private int _errorCount;
    private int _reloadCount;
    private int _connected = 1;
    private int _reconnecting;
    private int _started;
    private int _stopped;
    private int _disposed;

    /// <summary>Cria o host e lê o manifesto (nada é compilado até <see cref="StartAsync"/>).</summary>
    /// <exception cref="FileNotFoundException">A pasta não é um projeto (falta <c>modbridge.project.json</c>).</exception>
    public ProjectHost(ModBridgeClient client, GameSession session, ProjectHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.ProjectDirectory))
        {
            throw new ArgumentException("ProjectHostOptions.ProjectDirectory é obrigatório.", nameof(options));
        }

        Client = client;
        _options = options;
        _run = new ProjectRunMarker(options.ProjectDirectory, options.RunOwner);
        _log = _run.Wrap(options.Log ?? new ConsoleLog("projeto"));
        Project = ScriptProject.Load(options.ProjectDirectory, options.NativesDirectory, options.NativesDataDirectory);
        _spawned = new SpawnedEntities { Owner = Project.Manifest.Name };
        _session = _spawned.Watch(session);
        Coop = new ScriptCoop(client.Coop, Project.NativeRef ?? Project.Manifest.Name, options.Log?.ForCategory("co-op"), DispatchEvent, () => Session.Id);
        _compiler = new ScriptCompiler(options.AdditionalReferences, options.CompileCacheDirectory);
        _ai = new ScriptAi(client, Project.Manifest.Ai, _log.ForCategory("ia"));
        _hostWork = ModBridge.Voxels.VoxelJobs.Subscribe(() => Session, DispatchEvent);
        _stateDirectory = string.IsNullOrWhiteSpace(options.StateDirectory)
            ? Project.StateDirectory // <projeto>/.state; vinculado a um nativo: <dados>/nativos/<id>/.state
            : Path.GetFullPath(options.StateDirectory);
        _memory = new ScriptMemoryHost(MemoryOptions.DefaultDirectory(_stateDirectory), _log.ForCategory("memória"), () => Ai)
        {
            // Aprendizado dos reflexos: ajustes do Studio na seção "learning" do manifesto do projeto.
            ManifestPath = Project.ManifestPath,
        };
    }

    /// <summary>Cliente do bridge.</summary>
    public ModBridgeClient Client { get; }

    /// <summary>Sessão atual (o host troca sozinho quando o jogo reconecta; os componentes passam a ver a nova).</summary>
    public GameSession Session
    {
        get => Volatile.Read(ref _session);
        set => Volatile.Write(ref _session, _spawned.Watch(value));
    }

    /// <summary>O projeto (manifesto relido a cada compilação).</summary>
    public ScriptProject Project { get; }

    /// <summary>
    /// Ambiente de IA do projeto (perfis da seção <c>ai</c> do manifesto, memória de eventos). Acompanha a sessão
    /// atual; as configurações são trocadas quando o manifesto muda (hot reload).
    /// </summary>
    public AiEnvironment Ai => _ai.Get(Session);

    /// <summary>
    /// Memórias de personagem do projeto (<c>ctx.Memory(...)</c>; painel "Memória" do Studio). Criado em
    /// <see cref="StartAsync"/> no formato da seção <c>"memory"</c> do manifesto, gravado a cada recarga e ao parar,
    /// descartado em <see cref="DisposeAsync"/>; o mesmo store (e as mesmas memórias) durante os hot reloads. Nulo antes
    /// de iniciar e depois de descartar.
    /// </summary>
    public MemoryStore? Memory => _memory.Store;

    /// <summary>
    /// Mundo das memórias "por mundo" agora: o <c>WorldState.SaveId</c> da sessão (relido quando a sessão muda) ou,
    /// se o jogo não informa, <c>&lt;jogo&gt;-padrao</c> (ex.: <c>vrchat-padrao</c>).
    /// </summary>
    public string MemoryWorld => _memory.CurrentWorld(Session);

    /// <summary>Versão rodando agora (1 na primeira carga, +1 a cada recarga; 0 = nenhuma).</summary>
    public int Version => Volatile.Read(ref _current)?.Number ?? 0;

    /// <summary>Resultado da última compilação (nulo antes de <see cref="StartAsync"/>).</summary>
    public ProjectBuildResult? LastBuild => Volatile.Read(ref _lastBuild);

    /// <summary>Componentes da versão rodando agora.</summary>
    public IReadOnlyList<ProjectComponentInfo> Components => Volatile.Read(ref _current)?.Infos ?? [];

    /// <summary>Log do host.</summary>
    public IScriptLog Log => _log;

    /// <summary>Erros de script até agora (compilações que falharam e erros de execução).</summary>
    public int ErrorCount => Volatile.Read(ref _errorCount);

    /// <summary>Recargas feitas (trocas de versão, sem contar a primeira carga).</summary>
    public int ReloadCount => Volatile.Read(ref _reloadCount);

    /// <summary>A sessão está conectada (não recebemos <c>session.closed</c> dela)?</summary>
    public bool IsConnected => Volatile.Read(ref _connected) == 1;

    /// <summary>Iniciado e ainda não parado?</summary>
    public bool IsRunning => Volatile.Read(ref _started) == 1 && Volatile.Read(ref _stopped) == 0;

    /// <summary>
    /// O projeto pede ESTE evento pelo nome, numa ação de evento ou num cérebro? Curinga não conta: um registro de
    /// <c>"*"</c> não é motivo para abrir o microfone.
    /// </summary>
    public bool ListensTo(string eventType) =>
        Components.Any(c => string.Equals(c.EventType, eventType, StringComparison.Ordinal))
        || ListBrains().Any(b => b.WakeOn.Contains(eventType, StringComparer.Ordinal));

    /// <summary>A cada compilação (com ou sem sucesso).</summary>
    public event EventHandler<ProjectBuildResult>? Built;

    /// <summary>A cada erro de execução de um componente (com a pilha, que tem arquivo e linha).</summary>
    public event EventHandler<ScriptErrorEventArgs>? ScriptError;

    /// <summary>Cada evento recebido por <see cref="PumpEventsAsync"/>, antes de ser entregue (ex.: painel de eventos).</summary>
    public event EventHandler<GameEvent>? EventReceived;

    /// <summary>A cada ciclo de um cérebro (resultado, decisão, tempos). Roda na thread do cérebro: seja rápido.</summary>
    public event EventHandler<BrainCycleInfo>? BrainCycleCompleted;

    /// <summary>Tempo máximo de parada (<see cref="ProjectHostOptions.StopTimeout"/>).</summary>
    internal TimeSpan StopTimeout => _options.StopTimeout;

    /// <summary>
    /// Compila, carrega e começa (OnStart dos principais, OnConnectedAsync das conexões) e, se configurado, passa a
    /// observar a pasta. Se a compilação falhar, nada roda até a próxima compilação que der certo (o watcher segue
    /// ativo).
    /// </summary>
    public async Task<ProjectBuildResult> StartAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("O ProjectHost já foi iniciado.");
        }

        _run.TryStart(Session.Id); // marcador "rodando" + log em .state/execucao.log (melhor esforço)

        ProjectBuildResult result;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            LoadPersistedState();
            await _memory.ConfigureAsync(Project.Manifest.Memory).ConfigureAwait(false);
            result = await BuildAndSwapAsync(force: true, changeTimestamp: 0, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        if (_options.WatchForChanges)
        {
            StartWatcher();
        }

        PreloadAi();
        if (Volatile.Read(ref _components).Any(c => c.Handles(EventTypes.CoopMessage)))
        {
            Coop.Watch();
        }

        _log.Info(
            $"projeto '{Project.Manifest.Name}' em {Project.Directory}"
            + (result.Success ? $": v{result.Version} ativa" : ": sem versão ativa (corrija os erros)")
            + (_options.WatchForChanges ? " — salve um arquivo para recarregar." : "."));
        return result;
    }

    /// <summary>
    /// Recompila agora (sem esperar o watcher). Erro de compilação mantém a versão anterior rodando.
    /// </summary>
    /// <exception cref="InvalidOperationException">O host não foi iniciado ou já parou.</exception>
    public async Task<ProjectBuildResult> ReloadAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _started) == 0)
        {
            throw new InvalidOperationException("Chame StartAsync antes de ReloadAsync.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _stopped) != 0)
            {
                throw new InvalidOperationException("O ProjectHost já foi parado.");
            }

            return await BuildAndSwapAsync(force: true, changeTimestamp: 0, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Agenda um tick em todos os componentes (não bloqueia; ticks pendentes são agrupados).</summary>
    public void Tick()
    {
        foreach (var component in Volatile.Read(ref _components))
        {
            component.EnqueueTick();
        }
    }

    /// <summary>
    /// Entrega um evento: principais recebem todos; handlers, os que casam com algum <c>[OnEvent]</c>. Eventos de
    /// outra sessão, e gestos de outro projeto, são ignorados (exceto <c>session.*</c>). <c>session.closed</c> da sessão atual chama
    /// OnDisconnectedAsync das conexões; <c>session.opened</c> depois disso troca a sessão e reinicia o projeto.
    /// </summary>
    public void DispatchEvent(GameEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var current = Session.Id;
        var isSessionEvent = e.Is("session.*");
        if ((string.IsNullOrEmpty(e.Session) || e.Session == current || isSessionEvent) && _spawned.Accepts(e))
        {
            // Memória de eventos da IA primeiro: um cérebro acordado por este evento já o vê no contexto.
            _ai.Record(e);
            foreach (var component in Volatile.Read(ref _components))
            {
                component.EnqueueEvent(e);
            }
        }

        if (e.Is(EventTypes.SessionClosed))
        {
            OnSessionClosed(e);
        }
        else if (e.Is(EventTypes.SessionOpened))
        {
            OnSessionOpened(e);
        }
        else if (e.Is(EventTypes.SessionCapabilitiesChanged) && e.Session == current)
        {
            // Ex.: o cliente do Minecraft entrou num servidor: o mundo (save_id) pode ter mudado.
            RefreshMemoryWorld();
        }
    }

    /// <summary>
    /// Laço de ticks com <see cref="PeriodicTimer"/>. Termina quando <paramref name="ct"/> cancela ou após
    /// <paramref name="maxTicks"/> ticks (0 = sem limite). Devolve quantos ticks foram dados.
    /// </summary>
    public async Task<long> RunTickLoopAsync(TimeSpan interval, long maxTicks = 0, CancellationToken ct = default)
    {
        using var timer = new PeriodicTimer(interval);
        long ticks = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                Tick();
                ticks++;
                if (maxTicks > 0 && ticks >= maxTicks)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }

        return ticks;
    }

    /// <summary>
    /// Assina os eventos (todas as sessões, para ver o jogo reconectar) e entrega com <see cref="DispatchEvent"/>,
    /// assinando de novo com backoff se a stream cair. Termina quando <paramref name="ct"/> cancela.
    /// </summary>
    public async Task PumpEventsAsync(CancellationToken ct = default)
    {
        var backoff = TimeSpan.FromMilliseconds(500);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await foreach (var e in Client.Events.SubscribeAsync(new EventFilter(), ct).ConfigureAwait(false))
                {
                    backoff = TimeSpan.FromMilliseconds(500);
                    var handler = EventReceived;
                    if (handler is not null)
                    {
                        try
                        {
                            handler(this, e);
                        }
                        catch (Exception ex)
                        {
                            _log.Warn($"handler de EventReceived falhou: {ex.Message}");
                        }
                    }

                    DispatchEvent(e);
                }

                if (!ct.IsCancellationRequested)
                {
                    _log.Warn("a stream de eventos terminou; assinando de novo...");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Warn($"assinatura de eventos caiu ({ex.Message}); nova tentativa em {backoff.TotalSeconds:0.#} s.");
            }

            try
            {
                await Task.Delay(backoff, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, TimeSpan.FromSeconds(5).Ticks));
        }
    }

    /// <summary>
    /// Executa uma ação do projeto (botão "Executar ação" do Studio). Devolve quando a execução termina (síncrona:
    /// na hora). Erros dentro da ação vão para <see cref="ScriptError"/> e para o log, não para quem chamou.
    /// </summary>
    /// <exception cref="InvalidOperationException">Nenhuma versão rodando.</exception>
    /// <exception cref="KeyNotFoundException">A ação não existe.</exception>
    public Task RunActionAsync(string name, ActionArgs? args = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        var version = Volatile.Read(ref _current)
                      ?? throw new InvalidOperationException("O projeto não está rodando (nenhuma versão carregada; veja os erros de compilação).");
        if (!version.Actions.Contains(name))
        {
            var known = version.Actions.List().Select(a => a.Name).ToList();
            throw new KeyNotFoundException(
                $"Ação '{name}' não encontrada no projeto. Ações: {(known.Count == 0 ? "nenhuma" : string.Join(", ", known))}.");
        }

        return version.Actions.RunAsync(name, args, ct);
    }

    /// <summary>Ações da versão rodando agora (vazio se nenhuma).</summary>
    public IReadOnlyList<ActionInfo> ListActions() => Volatile.Read(ref _current)?.Actions.List() ?? [];

    /// <summary>Cérebros (<c>[Brain]</c>) da versão rodando agora (vazio se nenhuma).</summary>
    public IReadOnlyList<BrainInfo> ListBrains() => Volatile.Read(ref _current)?.Brains.List() ?? [];

    /// <summary>
    /// Controla um cérebro da versão rodando (painel "Cérebros" do Studio): <c>start</c> | <c>stop</c> | <c>wake</c> |
    /// <c>dryRunOn</c> | <c>dryRunOff</c> (ver <see cref="BrainControlActions"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">Nenhuma versão rodando.</exception>
    /// <exception cref="KeyNotFoundException">O cérebro não existe.</exception>
    /// <exception cref="ArgumentException">Ação desconhecida.</exception>
    public void ControlBrain(string name, string action)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(action);
        var version = Volatile.Read(ref _current)
                      ?? throw new InvalidOperationException("O projeto não está rodando (nenhuma versão carregada; veja os erros de compilação).");
        var brains = version.Brains;
        var verb = action.Trim();
        if (verb.Equals(BrainControlActions.Start, StringComparison.OrdinalIgnoreCase))
        {
            brains.Start(name);
        }
        else if (verb.Equals(BrainControlActions.Stop, StringComparison.OrdinalIgnoreCase))
        {
            brains.Stop(name);
        }
        else if (verb.Equals(BrainControlActions.Wake, StringComparison.OrdinalIgnoreCase))
        {
            brains.Wake(name);
        }
        else if (verb.Equals(BrainControlActions.DryRunOn, StringComparison.OrdinalIgnoreCase))
        {
            brains.SetDryRun(name, true);
        }
        else if (verb.Equals(BrainControlActions.DryRunOff, StringComparison.OrdinalIgnoreCase))
        {
            brains.SetDryRun(name, false);
        }
        else
        {
            throw new ArgumentException(
                $"Ação de cérebro desconhecida: '{action}'. Use: {BrainControlActions.Start}, {BrainControlActions.Stop}, "
                + $"{BrainControlActions.Wake}, {BrainControlActions.DryRunOn} ou {BrainControlActions.DryRunOff}.",
                nameof(action));
        }
    }

    /// <summary>
    /// Referências fracas aos <see cref="AssemblyLoadContext"/>s já descarregados (para verificar vazamento com
    /// <see cref="UnloadVerifier"/>).
    /// </summary>
    public IReadOnlyList<WeakReference> GetUnloadedContexts()
    {
        lock (_unloaded)
        {
            return _unloaded.ToList();
        }
    }

    /// <summary>
    /// Para o projeto: cancela as ações, chama OnDisconnectedAsync e OnStop, salva o estado (se configurado) e
    /// descarrega o assembly. Pode ser chamado mais de uma vez.
    /// </summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        StopWatcher();
        CancelPendingChange();

        // Parar sempre vai até o fim: o token não interrompe a parada (OnStop/OnDisconnectedAsync têm StopTimeout).
        _ = ct;
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            var current = Volatile.Read(ref _current);
            if (current is not null)
            {
                await StopVersionAsync(current, ScriptStopReason.Shutdown, DisconnectReasons.Shutdown).ConfigureAwait(false);
                _log.Info($"projeto parado (v{current.Number}).");
            }

            PersistState();
            await _memory.FlushAsync("ao parar").ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            _run.Stop();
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
        finally
        {
            await Coop.DisposeAsync().ConfigureAwait(false);
            await _memory.DisposeAsync().ConfigureAwait(false);
            _hostWork.Dispose();
            _run.Dispose();
            _lifetime.Cancel();
            _lifetime.Dispose();
        }
    }

    // ------------------------------------------------------------------ interno

    /// <inheritdoc />
    IVoiceOutput? IScriptEnvironment.Voice => _options.Voice;

    /// <summary>Mensagens de co-op deste projeto (<c>ctx.Coop</c>); continua o mesmo nas recargas.</summary>
    internal ScriptCoop Coop { get; }

    CharacterMemory IScriptEnvironment.GetCharacterMemory(string name, bool global) => _memory.Get(name, global, Session);

    /// <summary>Relê o mundo da sessão em segundo plano (capacidades mudaram). Nunca lança.</summary>
    private void RefreshMemoryWorld()
    {
        CancellationToken token;
        try
        {
            token = _lifetime.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        var session = Session;
        _ = Task.Run(
            async () =>
            {
                try
                {
                    // Dá tempo de a sessão aplicar as capacidades novas (atualização automática do SDK).
                    await Task.Delay(300, token).ConfigureAwait(false);
                    await _memory.EnsureWorldAsync(session, force: true, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    _log.Debug($"memória: não foi possível reler o mundo ({ex.Message}).");
                }
            },
            CancellationToken.None);
    }

    /// <summary>Repassa o fim de um ciclo de cérebro a <see cref="BrainCycleCompleted"/> (erros do handler só no log).</summary>
    internal void RaiseBrainCycleCompleted(BrainCycleInfo info)
    {
        var handler = BrainCycleCompleted;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, info);
        }
        catch (Exception ex)
        {
            _log.Warn($"handler de BrainCycleCompleted falhou: {ex.Message}");
        }
    }

    /// <summary>Pré-carga dos perfis de IA com <c>preload</c> em segundo plano (não bloqueia; nunca lança).</summary>
    private void PreloadAi()
    {
        CancellationToken token;
        try
        {
            token = _lifetime.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        _ai.Preload(Session, token);
    }

    internal void RecordScriptError(string component, string phase, Exception exception, IScriptLog log, bool write)
    {
        Interlocked.Increment(ref _errorCount);
        if (write)
        {
            if (exception is EngineException or LangReportedException)
            {
                log.Error($"erro em {phase}: {exception.Message}");
            }
            else if (exception is ModBridgeException mb)
            {
                log.Error($"erro em {phase}: {mb.GetType().Name}: {mb.Message}");
            }
            else
            {
                log.Error($"erro em {phase}: {exception.GetType().Name}: {exception.Message}{Environment.NewLine}{exception.StackTrace}");
            }
        }

        var handler = ScriptError;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, new ScriptErrorEventArgs(
                component,
                phase,
                exception.GetType().FullName ?? exception.GetType().Name,
                exception.Message,
                exception.ToString()));
        }
        catch (Exception ex)
        {
            _log.Warn($"handler de ScriptError falhou: {ex.Message}");
        }
    }

    /// <summary>Compila um projeto C# e só guarda o resultado, sem rodar nada. Devolve se compilou.</summary>
    public static async Task<bool> CompileAheadAsync(string projectDirectory, string cacheDirectory, CancellationToken ct = default)
    {
        var project = ScriptProject.Load(projectDirectory);
        return project.NativeError is null && project.Language == ProjectLanguages.CSharp
            && new ScriptCompiler(cacheDirectory: cacheDirectory).CompileFiles(await ReadSourcesAsync(project, ct).ConfigureAwait(false)).Success;
    }

    private static async Task<List<ScriptSourceFile>> ReadSourcesAsync(ScriptProject project, CancellationToken ct)
    {
        var files = project.GetSourceFiles();
        var sources = new List<ScriptSourceFile>(files.Count);
        foreach (var file in files)
        {
            var text = await ReadTextAsync(file, ct).ConfigureAwait(false);
            if (text is not null)
            {
                sources.Add(new ScriptSourceFile(file, text));
            }
        }

        return sources;
    }

    /// <summary>Lê, compila e troca a versão. Precisa de <see cref="_gate"/>.</summary>
    private async Task<ProjectBuildResult> BuildAndSwapAsync(bool force, long changeTimestamp, CancellationToken ct)
    {
        var total = Stopwatch.StartNew();
        if (!Project.TryReloadManifest(out var manifestError))
        {
            _log.Warn($"manifesto não relido ({manifestError}); usando o anterior.");
        }
        else if (_ai.UpdateSettings(Project.Manifest.Ai))
        {
            _log.Info("configuração de IA (seção \"ai\" do manifesto) atualizada.");
            PreloadAi();
        }

        if (Project.NativeError is { } nativeError)
        {
            // "nativeRef" sem o nativo (app sem ele, id errado): nada a compilar; a versão atual (se houver) continua.
            total.Stop();
            return Fail(
                [new ScriptDiagnostic(ScriptDiagnosticSeverity.Error, "MB0020", nativeError, Project.ManifestPath, 1, 1)],
                total.Elapsed,
                Volatile.Read(ref _current),
                "nativo do projeto não encontrado");
        }

        if (ProjectLanguages.Problem(Project) is { } languageError)
        {
            total.Stop();
            return Fail(
                [new ScriptDiagnostic(ScriptDiagnosticSeverity.Error, "MB0021", languageError, Project.ManifestPath, 1, 1)],
                total.Elapsed,
                Volatile.Read(ref _current),
                "linguagem do projeto");
        }

        var language = Project.Language;
        var sources = await ReadSourcesAsync(Project, ct).ConfigureAwait(false);

        // Opções sem código (ctx.Options) entram no hash: mudou no painel "Opções" = recarrega mesmo sem mudar o código.
        var hash = Hash(sources) + "|" + Project.OptionsFingerprint;
        var lastBuild = Volatile.Read(ref _lastBuild);
        if (!force && lastBuild is not null && string.Equals(hash, _lastAttemptHash, StringComparison.Ordinal))
        {
            // Nada mudou desde a última tentativa (evento de arquivo sem mudança de conteúdo).
            return lastBuild;
        }

        _lastAttemptHash = hash;
        var current = Volatile.Read(ref _current);
        var number = _versionCounter + 1;
        List<ScriptDiagnostic> diagnostics;
        LoadedProject? loaded;
        TimeSpan compileTime;
        if (language == ProjectLanguages.CSharp)
        {
            var assemblyName = $"ModBridge.Project.{SanitizeName(Project.Manifest.Name)}.v{number}.{Guid.NewGuid():N}";
            if (_options is { CompileElsewhere: { } elsewhere, CompileCacheDirectory: not null } && !_compiler.IsReady(sources))
            {
                await elsewhere(Project.Directory, ct).ConfigureAwait(false);
            }

            var compile = await Task.Run(() => _compiler.CompileFiles(sources, assemblyName), ct).ConfigureAwait(false);
            if (!compile.Success)
            {
                total.Stop();
                return Fail(compile.Diagnostics, total.Elapsed, current, "compilação falhou");
            }

            compileTime = compile.Duration;
            diagnostics = [.. compile.Diagnostics];
            loaded = LoadAndDiscover(number, compile, diagnostics);
        }
        else
        {
            var watch = Stopwatch.StartNew();
            diagnostics = [];
            loaded = await Task.Run(() => LoadScripts(language, number, sources, diagnostics), ct).ConfigureAwait(false);
            compileTime = watch.Elapsed;
        }

        if (loaded is null)
        {
            total.Stop();
            return Fail(diagnostics, total.Elapsed, current, "carga falhou");
        }

        _versionCounter = number;
        if (current is not null)
        {
            await StopVersionAsync(current, ScriptStopReason.Reload, DisconnectReasons.Reload).ConfigureAwait(false);
            await _memory.FlushAsync("na recarga").ConfigureAwait(false);
        }

        // Nenhum componente rodando aqui: troca o store se a seção "memory" mudou e descobre o mundo da sessão (nova
        // sessão = novo mundo) antes do OnStart da versão nova.
        await _memory.ConfigureAsync(Project.Manifest.Memory).ConfigureAwait(false);
        // Sem o token: a versão anterior já parou, a nova precisa subir (a pergunta ao jogo tem tempo máximo próprio).
        await _memory.EnsureWorldAsync(Session, force: false, CancellationToken.None).ConfigureAwait(false);
        var version = StartVersion(number, hash, loaded);
        if (current is not null && version.Components.Any(c => c.Handles(EventTypes.CoopMessage)))
        {
            Coop.Watch();
        }

        total.Stop();
        var result = new ProjectBuildResult(true, number, diagnostics, total.Elapsed, version.Infos);

        PrintDiagnostics(diagnostics);
        TimeSpan? sinceChange = changeTimestamp == 0 ? null : Stopwatch.GetElapsedTime(changeTimestamp);
        if (current is not null)
        {
            Interlocked.Increment(ref _reloadCount);
            _log.Info(
                $"recarregado → v{number} em {total.Elapsed.TotalMilliseconds:0} ms "
                + $"(compilação {compileTime.TotalMilliseconds:0} ms"
                + (sinceChange is { } s ? $"; salvar→ativo {s.TotalMilliseconds:0} ms" : string.Empty) + ").");
            PersistState();
        }
        else
        {
            _log.Info(
                $"v{number} carregada em {total.Elapsed.TotalMilliseconds:0} ms (compilação {compileTime.TotalMilliseconds:0} ms; "
                + $"{sources.Count} arquivo(s)): {DescribeComponents(version.Infos)}.");
        }

        return Publish(result);
    }

    private ProjectBuildResult Fail(
        IReadOnlyList<ScriptDiagnostic> diagnostics,
        TimeSpan duration,
        ProjectVersion? current,
        string what)
    {
        Interlocked.Increment(ref _errorCount);
        PrintDiagnostics(diagnostics);
        var errors = diagnostics.Count(d => d.Severity == ScriptDiagnosticSeverity.Error);
        _log.Error(
            $"{what} ({errors} erro(s)); "
            + (current is null ? "nada rodando até corrigir." : $"a versão {current.Number} continua ativa."));
        return Publish(new ProjectBuildResult(false, current?.Number ?? 0, diagnostics, duration, current?.Infos ?? []));
    }

    private ProjectBuildResult Publish(ProjectBuildResult result)
    {
        Volatile.Write(ref _lastBuild, result);
        var handler = Built;
        if (handler is not null)
        {
            try
            {
                handler(this, result);
            }
            catch (Exception ex)
            {
                _log.Warn($"handler de Built falhou: {ex.Message}");
            }
        }

        return result;
    }

    private void PrintDiagnostics(IReadOnlyList<ScriptDiagnostic> diagnostics, int maxWarnings = 10)
    {
        var warnings = 0;
        foreach (var d in diagnostics)
        {
            switch (d.Severity)
            {
                case ScriptDiagnosticSeverity.Error:
                    _log.Error(d.ToString());
                    break;
                case ScriptDiagnosticSeverity.Warning:
                    if (warnings++ < maxWarnings)
                    {
                        _log.Warn(d.ToString());
                    }

                    break;
                default:
                    _log.Debug(d.ToString());
                    break;
            }
        }

        if (warnings > maxWarnings)
        {
            _log.Warn($"(+{warnings - maxWarnings} avisos omitidos)");
        }
    }

    private static string DescribeComponents(IReadOnlyList<ProjectComponentInfo> infos)
    {
        if (infos.Count == 0)
        {
            return "nenhum componente (crie uma ação principal, de evento, síncrona, assíncrona, um cérebro ou uma conexão)";
        }

        var parts = new List<string>();
        void Add(string kind, string label)
        {
            var names = infos.Where(i => i.Kind == kind)
                .Select(i => i.Kind == ProjectComponentKinds.Event ? $"{i.Name}[{i.EventType}]" : i.Name)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (names.Count > 0)
            {
                parts.Add($"{label}: {string.Join(", ", names)}");
            }
        }

        Add(ProjectComponentKinds.Main, "principal");
        Add(ProjectComponentKinds.Event, "eventos");
        Add(ProjectComponentKinds.SyncAction, "ações síncronas");
        Add(ProjectComponentKinds.AsyncAction, "ações assíncronas");
        Add(ProjectComponentKinds.Brain, "cérebros");
        Add(ProjectComponentKinds.Reflex, "reflexos");
        Add(ProjectComponentKinds.Connection, "conexão");
        return string.Join("; ", parts);
    }

    // ------------------------------------------------------------------ carga e descoberta

    [MethodImpl(MethodImplOptions.NoInlining)]
    private LoadedProject? LoadAndDiscover(int number, ScriptCompileResult compile, List<ScriptDiagnostic> diagnostics)
    {
        var alc = new AssemblyLoadContext($"ModBridge.Project/{SanitizeName(Project.Manifest.Name)}/v{number}", isCollectible: true);
        try
        {
            Assembly assembly;
            using (var pe = new MemoryStream(compile.PeImage!, writable: false))
            using (var pdb = compile.PdbImage is null ? null : new MemoryStream(compile.PdbImage, writable: false))
            {
                assembly = alc.LoadFromStream(pe, pdb);
            }

            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                var messages = ex.LoaderExceptions.Where(e => e is not null).Select(e => e!.Message);
                diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Error, "MB0101", $"não foi possível carregar os tipos: {string.Join("; ", messages)}", null));
                Discard(alc);
                return null;
            }

            // 1) Classifica sem instanciar (erros aqui não rodam nenhum construtor).
            var errors = 0;
            var plans = new List<ComponentPlan>();
            foreach (var type in types.OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                var plan = Classify(type, compile.TypeLocations, diagnostics, ref errors);
                plan = ClassifyReflex(type, plan, compile.TypeLocations, diagnostics, ref errors);
                if (plan is not null)
                {
                    plans.Add(plan);
                }
            }

            CheckDuplicates(plans, diagnostics, ref errors);

            if (errors > 0)
            {
                Discard(alc);
                return null;
            }

            // 2) Instancia.
            foreach (var plan in plans)
            {
                try
                {
                    plan.Instance = Activator.CreateInstance(plan.Type);
                }
                catch (Exception ex)
                {
                    var inner = ex is TargetInvocationException { InnerException: { } ie } ? ie : ex;
                    diagnostics.Add(Diagnostic(
                        ScriptDiagnosticSeverity.Error,
                        "MB0100",
                        $"o construtor de {plan.Key} lançou {inner.GetType().Name}: {inner.Message}",
                        plan.Location));
                    errors++;
                }
            }

            if (errors > 0)
            {
                foreach (var plan in plans)
                {
                    plan.Instance = null;
                }

                Discard(alc);
                return null;
            }

            return new LoadedProject(alc, plans, BuildInfos(plans));
        }
        catch (Exception ex)
        {
            diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Error, "MB0101", $"não foi possível carregar o assembly: {ex.GetType().Name}: {ex.Message}", null));
            Discard(alc);
            return null;
        }
    }

    internal static void CheckDuplicates(List<ComponentPlan> plans, List<ScriptDiagnostic> diagnostics, ref int errors)
    {
        foreach (var group in plans
                     .Where(p => p.ActionName is not null)
                     .GroupBy(p => p.ActionName!, StringComparer.Ordinal)
                     .Where(g => g.Count() > 1))
        {
            foreach (var duplicate in group.Skip(1))
            {
                diagnostics.Add(Diagnostic(
                    ScriptDiagnosticSeverity.Error,
                    "MB0005",
                    $"duas ações com o nome '{group.Key}': {string.Join(", ", group.Select(p => p.Key))}",
                    duplicate.Location));
                errors++;
            }
        }

        foreach (var group in plans
                     .Where(p => p.Brain is not null)
                     .GroupBy(p => p.Brain!.Name, StringComparer.Ordinal)
                     .Where(g => g.Count() > 1))
        {
            foreach (var duplicate in group.Skip(1))
            {
                diagnostics.Add(Diagnostic(
                    ScriptDiagnosticSeverity.Error,
                    "MB0005",
                    $"dois cérebros com o nome '{group.Key}': {string.Join(", ", group.Select(p => p.Key))}",
                    duplicate.Location));
                errors++;
            }
        }

        CheckDuplicateReflexes(plans, diagnostics, ref errors);
    }

    /// <summary>Carrega um projeto em Lua ou TypeScript. O contexto vazio mantém a mesma descarga dos projetos em C#.</summary>
    private LoadedProject? LoadScripts(string language, int number, List<ScriptSourceFile> sources, List<ScriptDiagnostic> diagnostics)
    {
        var scripts = LangProject.Load(language, Project.SourceDirectory, sources, _log.ForCategory("script"), () => Session, diagnostics);
        if (scripts is null)
        {
            return null;
        }

        var errors = 0;
        CheckDuplicates(scripts.Plans, diagnostics, ref errors);
        if (errors > 0)
        {
            scripts.Dispose();
            return null;
        }

        var context = new AssemblyLoadContext($"ModBridge.Project/{SanitizeName(Project.Manifest.Name)}/v{number}", isCollectible: true);
        return new LoadedProject(context, scripts.Plans, BuildInfos(scripts.Plans)) { Scripts = scripts };
    }

    private static ComponentPlan? Classify(
        Type type,
        IReadOnlyDictionary<string, ScriptTypeLocation> locations,
        List<ScriptDiagnostic> diagnostics,
        ref int errors)
    {
        if (!type.IsClass)
        {
            return null;
        }

        var key = type.FullName ?? type.Name;
        locations.TryGetValue(key, out var location);
        var isMain = typeof(IModScript).IsAssignableFrom(type);
        var isHandler = typeof(IEventHandler).IsAssignableFrom(type);
        var isSync = typeof(ISyncAction).IsAssignableFrom(type);
        var isAsync = typeof(IAsyncAction).IsAssignableFrom(type);
        var isConnection = typeof(IConnectionHandler).IsAssignableFrom(type);
        var isBrain = typeof(IBrainDriver).IsAssignableFrom(type);
        var onEvents = type.GetCustomAttributes<OnEventAttribute>(inherit: false).ToArray();
        var action = type.GetCustomAttribute<ActionAttribute>(inherit: false);
        var brainAttribute = type.GetCustomAttribute<BrainAttribute>(inherit: false);

        if (!isMain && !isHandler && !isSync && !isAsync && !isConnection && !isBrain)
        {
            if (brainAttribute is not null)
            {
                diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0006",
                    $"{type.Name} tem [Brain] mas não deriva de Brain<T> (ou Brain): ignorada", location));
            }

            if (onEvents.Length > 0)
            {
                diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0006",
                    $"{type.Name} tem [OnEvent] mas não implementa IEventHandler: ignorada", location));
            }

            if (action is not null)
            {
                diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0006",
                    $"{type.Name} tem [Action] mas não implementa ISyncAction nem IAsyncAction: ignorada", location));
            }

            return null;
        }

        if (type.IsAbstract || type.ContainsGenericParameters)
        {
            diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Info, "MB0006",
                $"{type.Name} é abstrata ou genérica: o runtime ignora (use como base de outras classes)", location));
            return null;
        }

        if (!type.IsVisible)
        {
            diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0006",
                $"{type.Name} não é pública: o runtime ignora (declare como public)", location));
            return null;
        }

        if (isHandler && onEvents.Length == 0)
        {
            diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0006",
                $"{type.Name} implementa IEventHandler mas não tem [OnEvent(\"tipo\")]: não recebe eventos", location));
            isHandler = false;
        }

        if ((isSync || isAsync) && action is null)
        {
            diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0006",
                $"{type.Name} implementa {(isAsync ? "IAsyncAction" : "ISyncAction")} mas não tem [Action(\"nome\")]: ignorada como ação", location));
            isSync = false;
            isAsync = false;
        }

        if (isSync && isAsync)
        {
            diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0006",
                $"{type.Name} implementa ISyncAction e IAsyncAction: usada como ação assíncrona", location));
            isSync = false;
        }

        if (isBrain && brainAttribute is null)
        {
            diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0006",
                $"{type.Name} deriva de Brain<T> mas não tem [Brain(\"nome\")]: ignorada como cérebro", location));
            isBrain = false;
        }

        if (!isMain && !isHandler && !isSync && !isAsync && !isConnection && !isBrain)
        {
            return null;
        }

        if (isBrain && string.IsNullOrWhiteSpace(brainAttribute!.Name))
        {
            diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Error, "MB0102", $"{type.Name}: [Brain] com nome vazio", location));
            errors++;
            return null;
        }

        if ((isSync || isAsync) && string.IsNullOrWhiteSpace(action!.Name))
        {
            diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Error, "MB0102", $"{type.Name}: [Action] com nome vazio", location));
            errors++;
            return null;
        }

        var patterns = new List<EventPattern>();
        if (isHandler)
        {
            foreach (var attribute in onEvents)
            {
                var pattern = attribute.EventType.Trim();
                if (pattern.Length == 0)
                {
                    diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0002",
                        $"{type.Name}: [OnEvent] com tipo vazio nunca dispara", location));
                    continue;
                }

                if (!EventCatalog.IsKnown(pattern))
                {
                    diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0002",
                        $"{type.Name}: tipo de evento desconhecido '{pattern}' (fora do catálogo; confira o nome)", location));
                }

                patterns.Add(new EventPattern(pattern, string.IsNullOrWhiteSpace(attribute.EntityId) ? null : attribute.EntityId));
            }
        }

        if (type.GetConstructor(Type.EmptyTypes) is null)
        {
            diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Error, "MB0100",
                $"{type.Name} precisa de um construtor público sem parâmetros", location));
            errors++;
            return null;
        }

        var brain = isBrain ? ClassifyBrain(type, key, brainAttribute!, location, diagnostics) : null;

        return new ComponentPlan
        {
            Type = type,
            Key = key,
            DisplayName = type.Name,
            File = location?.FilePath ?? string.Empty,
            Location = location,
            IsMain = isMain,
            IsHandler = isHandler,
            IsConnection = isConnection,
            IsSyncAction = isSync,
            IsAsyncAction = isAsync,
            Patterns = [.. patterns],
            ActionName = isSync || isAsync ? action!.Name.Trim() : null,
            ActionDescription = isSync || isAsync ? action!.Description : null,
            Concurrency = isSync || isAsync ? action!.Concurrency : ActionConcurrency.Replace,
            Brain = brain,
        };
    }

    /// <summary>Copia o <c>[Brain]</c> (só texto e números) e avisa: WakeOn desconhecido (MB0009), Tools ignorado (MB0010).</summary>
    private static BrainSpec ClassifyBrain(
        Type type,
        string key,
        BrainAttribute attribute,
        ScriptTypeLocation? location,
        List<ScriptDiagnostic> diagnostics)
    {
        var wakeOn = new List<string>();
        foreach (var raw in attribute.WakeOn ?? [])
        {
            var pattern = raw?.Trim() ?? string.Empty;
            if (pattern.Length == 0)
            {
                continue;
            }

            if (!EventCatalog.IsKnown(pattern))
            {
                diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0009",
                    $"{type.Name}: WakeOn com tipo de evento desconhecido '{pattern}' (fora do catálogo; confira o nome)", location));
            }

            wakeOn.Add(pattern);
        }

        if (FindBrainBase(type) is { } brainBase)
        {
            var decision = brainBase.GetGenericArguments()[0];
            if (decision != typeof(string) && OverridesTools(type, brainBase))
            {
                diagnostics.Add(Diagnostic(ScriptDiagnosticSeverity.Warning, "MB0010",
                    $"{type.Name}: Tools é ignorado com decisão tipada ({decision.Name}); ferramentas só valem em Brain (texto)", location));
            }
        }

        return new BrainSpec
        {
            Name = attribute.Name.Trim(),
            TypeName = key,
            File = location?.FilePath ?? string.Empty,
            Profile = string.IsNullOrWhiteSpace(attribute.Profile) ? null : attribute.Profile.Trim(),
            EveryMs = Math.Max(0, attribute.EveryMs),
            WakeOn = [.. wakeOn],
            MaxCallsPerMinute = Math.Max(0, attribute.MaxCallsPerMinute),
            StartEnabled = attribute.StartEnabled,
            DryRun = attribute.DryRun,
            Description = string.IsNullOrWhiteSpace(attribute.Description) ? null : attribute.Description,
        };
    }

    /// <summary>O <c>Brain&lt;T&gt;</c> fechado na cadeia de bases do tipo (ou nulo).</summary>
    private static Type? FindBrainBase(Type type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(Brain<>))
            {
                return current;
            }
        }

        return null;
    }

    private static bool OverridesTools(Type type, Type brainBase)
    {
        try
        {
            var method = type.GetMethod(
                "Tools",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                [typeof(ScriptContext)],
                modifiers: null);
            return method is not null && method.DeclaringType != brainBase;
        }
        catch (AmbiguousMatchException)
        {
            return true;
        }
    }

    private static IReadOnlyList<ProjectComponentInfo> BuildInfos(List<ComponentPlan> plans)
    {
        var infos = new List<ProjectComponentInfo>();
        foreach (var plan in plans)
        {
            if (plan.IsMain)
            {
                infos.Add(new ProjectComponentInfo(ProjectComponentKinds.Main, plan.DisplayName, plan.Key, plan.File, null));
            }

            if (plan.IsHandler)
            {
                foreach (var pattern in plan.Patterns)
                {
                    infos.Add(new ProjectComponentInfo(ProjectComponentKinds.Event, plan.DisplayName, plan.Key, plan.File, pattern.Pattern));
                }
            }

            if (plan.ActionName is not null)
            {
                infos.Add(new ProjectComponentInfo(
                    plan.IsAsyncAction ? ProjectComponentKinds.AsyncAction : ProjectComponentKinds.SyncAction,
                    plan.ActionName,
                    plan.Key,
                    plan.File,
                    null));
            }

            if (plan.Brain is { } brain)
            {
                infos.Add(new ProjectComponentInfo(ProjectComponentKinds.Brain, brain.Name, plan.Key, plan.File, null));
            }

            AddReflexInfo(plan, infos);

            if (plan.IsConnection)
            {
                infos.Add(new ProjectComponentInfo(ProjectComponentKinds.Connection, plan.DisplayName, plan.Key, plan.File, null));
            }
        }

        string[] order = [ProjectComponentKinds.Main, ProjectComponentKinds.Event, ProjectComponentKinds.SyncAction,
            ProjectComponentKinds.AsyncAction, ProjectComponentKinds.Brain, ProjectComponentKinds.Reflex, ProjectComponentKinds.Connection];
        return infos
            .OrderBy(i => Array.IndexOf(order, i.Kind))
            .ThenBy(i => i.Name, StringComparer.Ordinal)
            .ThenBy(i => i.EventType, StringComparer.Ordinal)
            .ToList();
    }

    private static ScriptDiagnostic Diagnostic(ScriptDiagnosticSeverity severity, string id, string message, ScriptTypeLocation? location) =>
        new(severity, id, message, location?.FilePath, location?.Line ?? 0, location?.Column ?? 0);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private ProjectVersion StartVersion(int number, string hash, LoadedProject loaded)
    {
        var actions = new ActionRunner(_log.ForCategory("ações"), projectMode: true);
        var brains = new BrainController(_log.ForCategory("cérebros"), projectMode: true);
        var reflexes = NewReflexController();
        var planController = NewPlanController(); // ctx.Plans (Plans/ProjectHost.Plans.cs)
        var components = new List<ProjectComponent>(loaded.Plans.Count);
        foreach (var plan in loaded.Plans)
        {
            ScriptState state;
            try
            {
                state = ScriptState.FromJson(_stateStore.GetValueOrDefault(plan.Key));
            }
            catch (JsonException ex)
            {
                _log.Warn($"estado de {plan.Key} ignorado (JSON inválido): {ex.Message}");
                state = new ScriptState();
            }

            var component = new ProjectComponent(
                this,
                plan,
                number,
                state,
                _log.ForCategory(plan.DisplayName),
                _options.EventQueueCapacity,
                actions,
                brains,
                reflexes,
                planController);
            components.Add(component);
            if (plan.ActionName is not null)
            {
                actions.Register(plan.ActionName, plan.IsAsyncAction, plan.ActionDescription, plan.Concurrency, plan.File, component);
            }

            if (component.Brain is { } brain)
            {
                brains.Register(brain);
            }

            if (component.Reflex is { } reflex)
            {
                reflexes.Register(reflex);
            }

            // O componente já guardou o que precisa; o plano não segura mais a instância.
            plan.Instance = null;
        }

        var version = new ProjectVersion(number, hash, loaded.Context, components, actions, brains, loaded.Infos)
        {
            Reflexes = reflexes,
            Plans = planController,
            Scripts = loaded.Scripts,
        };
        Volatile.Write(ref _current, version);
        Volatile.Write(ref _components, components.ToArray());
        foreach (var component in components)
        {
            component.Start();
        }

        _ = DespawnIfAllFailedAsync([.. components]);

        // Cérebros começam depois de OnStart/OnConnectedAsync dos outros componentes.
        if (brains.Count > 0)
        {
            brains.StartAll(Task.WhenAll(components.Select(c => c.StartCompleted)));
        }

        // Reflexos também (tique próprio; o aprendizado vem do host).
        if (reflexes.Count > 0)
        {
            reflexes.StartAll(Task.WhenAll(components.Select(c => c.StartCompleted)));
        }

        return version;
    }

    private async Task StopVersionAsync(ProjectVersion version, ScriptStopReason reason, string disconnectReason)
    {
        if (ReferenceEquals(Volatile.Read(ref _current), version))
        {
            Volatile.Write(ref _current, null);
            Volatile.Write(ref _components, Array.Empty<ProjectComponent>());
        }

        // Planos primeiro (cancelam os passos, vão para o histórico), depois os cérebros (cancelam o ciclo e chamam
        // OnStopAsync), as ações e os componentes.
        if (version.Plans is { } plans)
        {
            await plans.CloseAsync(_options.StopTimeout).ConfigureAwait(false);
        }

        await version.Reflexes.CloseAsync(_options.StopTimeout).ConfigureAwait(false);
        await version.Brains.CloseAsync(_options.StopTimeout).ConfigureAwait(false);
        await version.Actions.CloseAsync(_options.StopTimeout).ConfigureAwait(false);
        var stops = version.Components.Select(c => StopComponentAsync(c, reason, disconnectReason)).ToArray();
        var states = await Task.WhenAll(stops).ConfigureAwait(false);
        foreach (var (key, json) in states)
        {
            if (json is not null)
            {
                _stateStore[key] = json;
            }
        }

        // A versão nova manda as dela em OnStart.
        await _spawned.ClearVrRulesAsync(s_despawnLimit, close: reason == ScriptStopReason.Shutdown).ConfigureAwait(false);
        // Numa recarga fica o que o projeto guardou em ctx.State: a versão nova vai procurar.
        await DespawnCreatedAsync(reason == ScriptStopReason.Reload
            ? id => states.Any(s => s.Json?.Contains($"\"{id}\"", StringComparison.Ordinal) == true)
            : null).ConfigureAwait(false);
        UnloadVersion(version);
    }

    /// <summary>Tira do jogo o que o projeto criou com <c>world.spawn</c>. Nunca lança.</summary>
    private async Task DespawnCreatedAsync(Func<string, bool>? keep)
    {
        var (removed, left) = await _spawned.DespawnAsync(s_despawnLimit, keep).ConfigureAwait(false);
        if (removed > 0)
        {
            _log.Info($"{removed} criação(ões) do projeto removida(s) do jogo.");
        }

        if (left > 0)
        {
            _log.Warn($"o jogo não confirmou a remoção de {left} criação(ões) do projeto.");
        }
    }

    /// <summary>Se nada do projeto começou, ninguém cuida do que ele chegou a criar.</summary>
    private async Task DespawnIfAllFailedAsync(ProjectComponent[] components)
    {
        await Task.WhenAll(components.Select(c => c.StartCompleted)).ConfigureAwait(false);
        if (components.All(c => c.StartFailed))
        {
            await DespawnCreatedAsync(null).ConfigureAwait(false);
        }
    }

    private async Task<(string Key, string? Json)> StopComponentAsync(ProjectComponent component, ScriptStopReason reason, string disconnectReason)
    {
        try
        {
            var json = await component.StopAsync(reason, disconnectReason, _options.StopTimeout).ConfigureAwait(false);
            return (component.Key, json);
        }
        catch (Exception ex)
        {
            _log.Warn($"falha ao parar {component.DisplayName}: {ex.Message}");
            return (component.Key, null);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void UnloadVersion(ProjectVersion version)
    {
        var alc = version.Context;
        version.Components.Clear();
        version.Scripts?.Dispose();
        version.Scripts = null;
        version.Context = null;
        if (alc is not null)
        {
            Discard(alc);
        }
    }

    private void Discard(AssemblyLoadContext alc)
    {
        lock (_unloaded)
        {
            _unloaded.Add(new WeakReference(alc, trackResurrection: true));
        }

        try
        {
            alc.Unload();
        }
        catch (InvalidOperationException)
        {
        }

        FrameworkCaches.ReleaseScriptTypes();
    }

    // ------------------------------------------------------------------ sessão

    private void OnSessionClosed(GameEvent e)
    {
        if (e.Session != Session.Id || Interlocked.Exchange(ref _connected, 0) == 0)
        {
            return;
        }

        _log.Warn($"a sessão {e.Session} fechou; esperando o jogo voltar...");
        foreach (var component in Volatile.Read(ref _components))
        {
            component.EnqueueDisconnected(DisconnectReasons.SessionClosed);
        }
    }

    private void OnSessionOpened(GameEvent e)
    {
        if (IsConnected || !IsRunning || string.IsNullOrEmpty(e.Session))
        {
            return;
        }

        var wanted = Project.Manifest.Session;
        if (!string.IsNullOrEmpty(wanted) && !string.Equals(wanted, e.Session, StringComparison.Ordinal))
        {
            return;
        }

        if (Interlocked.Exchange(ref _reconnecting, 1) != 0)
        {
            return;
        }

        _ = ReconnectAsync(e.Session);
    }

    private async Task ReconnectAsync(string sessionId)
    {
        CancellationToken token;
        try
        {
            token = _lifetime.Token;
        }
        catch (ObjectDisposedException)
        {
            Volatile.Write(ref _reconnecting, 0);
            return;
        }

        try
        {
            var session = await Client.GetSessionAsync(sessionId, token).ConfigureAwait(false);
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _stopped) != 0 || IsConnected)
                {
                    return;
                }

                Session = session;
                Volatile.Write(ref _connected, 1);
                _log.Info($"sessão {session.Id} conectada ({session.Game} {session.GameVersion}); reiniciando o projeto.");
                await BuildAndSwapAsync(force: true, changeTimestamp: 0, token).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _log.Warn($"não foi possível trocar para a sessão {sessionId}: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref _reconnecting, 0);
        }
    }

    // ------------------------------------------------------------------ arquivos e estado

    private string StateFilePath => Path.Combine(_stateDirectory, "state.json");

    private void LoadPersistedState()
    {
        if (!_options.PersistState)
        {
            return;
        }

        var file = StateFilePath;
        if (!File.Exists(file))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    _stateStore[prop.Name] = prop.Value.GetRawText();
                }
            }

            _log.Debug($"estado restaurado de {file} ({_stateStore.Count} componente(s)).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _log.Warn($"estado salvo ignorado ({file}): {ex.Message}");
        }
    }

    private void PersistState()
    {
        if (!_options.PersistState || _stateStore.Count == 0)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_stateDirectory);
            var root = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var (key, json) in _stateStore.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
                root[key] = doc.RootElement.Clone();
            }

            var target = StateFilePath;
            var temp = target + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(root, s_indented));
            File.Move(temp, target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _log.Warn($"não foi possível salvar o estado do projeto: {ex.Message}");
        }
    }

    private static async Task<string?> ReadTextAsync(string path, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 4096,
                    useAsync: true);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 10)
            {
                // O editor ainda está escrevendo o arquivo.
                await Task.Delay(30, ct).ConfigureAwait(false);
            }
        }
    }

    private static string Hash(IReadOnlyList<ScriptSourceFile> sources)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in sources)
        {
            sha.AppendData(Encoding.UTF8.GetBytes(file.Path));
            sha.AppendData(s_separator);
            sha.AppendData(Encoding.UTF8.GetBytes(file.Text));
            sha.AppendData(s_separator);
        }

        return Convert.ToHexString(sha.GetHashAndReset());
    }

    private static string SanitizeName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            sb.Append(char.IsAsciiLetterOrDigit(ch) ? ch : '_');
        }

        return sb.Length == 0 ? "projeto" : sb.ToString();
    }

    // ------------------------------------------------------------------ watcher

    private void StartWatcher()
    {
        try
        {
            var watcher = new FileSystemWatcher(Project.Directory)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                               | NotifyFilters.Size | NotifyFilters.CreationTime,
                InternalBufferSize = 64 * 1024,
            };
            watcher.Changed += OnFileChanged;
            watcher.Created += OnFileChanged;
            watcher.Deleted += OnFileChanged;
            watcher.Renamed += OnFileRenamed;
            watcher.Error += OnWatcherError;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException)
        {
            _log.Warn($"não foi possível observar {Project.Directory} ({ex.Message}); hot reload desativado.");
        }
    }

    private void StopWatcher()
    {
        var watcher = Interlocked.Exchange(ref _watcher, null);
        if (watcher is null)
        {
            return;
        }

        watcher.EnableRaisingEvents = false;
        watcher.Changed -= OnFileChanged;
        watcher.Created -= OnFileChanged;
        watcher.Deleted -= OnFileChanged;
        watcher.Renamed -= OnFileRenamed;
        watcher.Error -= OnWatcherError;
        watcher.Dispose();
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e) => ScheduleChange(e.FullPath);

    private void OnFileRenamed(object sender, RenamedEventArgs e)
    {
        ScheduleChange(e.OldFullPath);
        ScheduleChange(e.FullPath);
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        _log.Warn($"watcher perdeu eventos ({e.GetException().Message}); recompilando o projeto.");
        ScheduleChange(Path.Combine(Project.Directory, "__todos__.cs"));
    }

    private bool IsRelevantPath(string path)
    {
        if (ScriptProject.IsExcludedPath(Project.Directory, path))
        {
            return false;
        }

        var name = Path.GetFileName(path);
        if (string.Equals(name, ScriptProject.ManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var extension = Path.GetExtension(path);

        // Sem extensão: provavelmente uma pasta (renomeada ou apagada com arquivos dentro).
        return extension.Length == 0 || ProjectLanguages.OfFile(path) is not null;
    }

    private void ScheduleChange(string fullPath)
    {
        if (Volatile.Read(ref _stopped) != 0)
        {
            return;
        }

        try
        {
            if (!IsRelevantPath(fullPath))
            {
                return;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }

        PendingChange change;
        lock (_pendingLock)
        {
            var first = Stopwatch.GetTimestamp();
            if (_pending is not null)
            {
                first = _pending.FirstTimestamp;
                _pending.Cancellation.Cancel();
            }

            change = new PendingChange(first, new CancellationTokenSource());
            _pending = change;
        }

        _ = DebounceAsync(change);
    }

    private async Task DebounceAsync(PendingChange change)
    {
        try
        {
            await Task.Delay(_options.Debounce, change.Cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        lock (_pendingLock)
        {
            if (!ReferenceEquals(_pending, change))
            {
                return;
            }

            _pending = null;
        }

        CancellationToken token;
        try
        {
            token = _lifetime.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _stopped) != 0)
                {
                    return;
                }

                await BuildAndSwapAsync(force: false, change.FirstTimestamp, token).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _errorCount);
            _log.Error($"falha ao recarregar o projeto: {ex.Message}");
        }
    }

    private void CancelPendingChange()
    {
        lock (_pendingLock)
        {
            _pending?.Cancellation.Cancel();
            _pending = null;
        }
    }

    private sealed record PendingChange(long FirstTimestamp, CancellationTokenSource Cancellation);

    private sealed class LoadedProject(AssemblyLoadContext context, List<ComponentPlan> plans, IReadOnlyList<ProjectComponentInfo> infos)
    {
        public AssemblyLoadContext Context { get; } = context;

        public List<ComponentPlan> Plans { get; } = plans;

        public IReadOnlyList<ProjectComponentInfo> Infos { get; } = infos;

        /// <summary>O motor, nos projetos em Lua e TypeScript.</summary>
        public LangProject? Scripts { get; init; }
    }

    private sealed class ProjectVersion(
        int number,
        string sourceHash,
        AssemblyLoadContext context,
        List<ProjectComponent> components,
        ActionRunner actions,
        BrainController brains,
        IReadOnlyList<ProjectComponentInfo> infos)
    {
        public int Number { get; } = number;

        public string SourceHash { get; } = sourceHash;

        public AssemblyLoadContext? Context { get; set; } = context;

        public List<ProjectComponent> Components { get; } = components;

        public ActionRunner Actions { get; } = actions;

        public BrainController Brains { get; } = brains;

        public ReflexController Reflexes { get; init; } = ReflexController.Empty;

        /// <summary>Planos da versão (<c>ctx.Plans</c>); nulo só em versões criadas sem eles.</summary>
        public PlanController? Plans { get; init; }

        public IReadOnlyList<ProjectComponentInfo> Infos { get; } = infos;

        /// <summary>O motor, nos projetos em Lua e TypeScript.</summary>
        public LangProject? Scripts { get; set; }
    }
}
