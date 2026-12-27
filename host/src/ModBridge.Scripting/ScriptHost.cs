using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Memory;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Opções do <see cref="ScriptHost"/>.</summary>
public sealed class ScriptHostOptions
{
    /// <summary>Pasta dos scripts (<c>*.cs</c> no primeiro nível; <c>_shared/*.cs</c> é compilado junto de todos).</summary>
    public string ScriptsDirectory { get; set; } = "scripts";

    /// <summary>Nome da subpasta de arquivos compartilhados.</summary>
    public string SharedDirectoryName { get; set; } = "_shared";

    /// <summary>Recarregar ao salvar (FileSystemWatcher).</summary>
    public bool WatchForChanges { get; set; } = true;

    /// <summary>Espera após o último evento do arquivo antes de recarregar (editores salvam em rajadas).</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(120);

    /// <summary>Tempo máximo para o item atual, para os comandos e para OnStop ao descarregar.</summary>
    public TimeSpan StopTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Pasta onde o estado é salvo ao encerrar e lido ao iniciar (nulo = não persiste). A memória de personagem
    /// (<c>ctx.Memory</c>) sempre persiste: em <c>&lt;estado&gt;/memoria</c>, ou <c>&lt;pasta dos scripts&gt;/.state/memoria</c>
    /// sem esta pasta.
    /// </summary>
    public string? StateDirectory { get; set; }

    /// <summary>Eventos pendentes por script antes de descartar.</summary>
    public int EventQueueCapacity { get; set; } = 1024;

    /// <summary>Log (nulo = console).</summary>
    public IScriptLog? Log { get; set; }

    /// <summary>DLLs extras referenciadas pelos scripts.</summary>
    public IReadOnlyList<string>? AdditionalReferences { get; set; }
}

/// <summary>Script carregado.</summary>
/// <param name="Name">Nome (arquivo sem extensão).</param>
/// <param name="FilePath">Caminho do arquivo.</param>
/// <param name="Version">Versão (1 na primeira carga, +1 por recarga).</param>
/// <param name="Types">Classes <see cref="IModScript"/> do arquivo.</param>
/// <param name="LoadedAt">Momento da carga.</param>
public sealed record LoadedScriptInfo(
    string Name,
    string FilePath,
    int Version,
    IReadOnlyList<string> Types,
    DateTimeOffset LoadedAt);

/// <summary>Uma versão de script entrou no ar.</summary>
/// <param name="Name">Nome do script.</param>
/// <param name="FilePath">Arquivo.</param>
/// <param name="Version">Versão carregada.</param>
/// <param name="IsReload">Substituiu uma versão anterior?</param>
/// <param name="CompileTime">Tempo de compilação.</param>
/// <param name="TotalTime">Tempo total da troca (ler, compilar, parar a antiga, carregar a nova).</param>
/// <param name="SinceChange">Do primeiro evento do arquivo até a troca (inclui o debounce), quando veio do watcher.</param>
public sealed record ScriptLoadedEventArgs(
    string Name,
    string FilePath,
    int Version,
    bool IsReload,
    TimeSpan CompileTime,
    TimeSpan TotalTime,
    TimeSpan? SinceChange);

/// <summary>Erro de execução de um script (só texto: nada que segure tipos do script).</summary>
/// <param name="Script">Nome do script.</param>
/// <param name="Phase">Onde aconteceu (OnTick, OnEvent(x), OnStart, comportamento...).</param>
/// <param name="ExceptionType">Tipo da exceção.</param>
/// <param name="Message">Mensagem.</param>
/// <param name="Details">Exceção completa (com pilha).</param>
public sealed record ScriptErrorEventArgs(
    string Script,
    string Phase,
    string ExceptionType,
    string Message,
    string Details);

/// <summary>Compilação falhou (a versão anterior, se houver, continua ativa).</summary>
/// <param name="Name">Nome do script.</param>
/// <param name="FilePath">Arquivo.</param>
/// <param name="Diagnostics">Erros e avisos.</param>
public sealed record ScriptCompileFailedEventArgs(
    string Name,
    string FilePath,
    IReadOnlyList<ScriptDiagnostic> Diagnostics);

/// <summary>
/// Carrega, executa e recarrega scripts C#. Cada versão de cada arquivo roda num
/// <see cref="AssemblyLoadContext"/> coletável próprio; ao salvar, o arquivo é recompilado e, se compilar,
/// a versão antiga para (<c>OnStop</c>), o estado é serializado, o ALC é descarregado e a nova versão começa
/// (<c>OnStart</c>) com o estado. Erros de compilação ou de execução vão para o log e nunca derrubam o host.
/// </summary>
public sealed class ScriptHost : IAsyncDisposable, IScriptEnvironment
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly ScriptHostOptions _options;
    private readonly IScriptLog _log;
    private readonly ScriptCompiler _compiler;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, ScriptUnit> _units = new(PathComparer);
    private readonly Dictionary<string, int> _versions = new(PathComparer);
    private readonly List<WeakReference> _unloaded = [];
    private readonly object _pendingLock = new();
    private readonly Dictionary<string, PendingChange> _pending = new(PathComparer);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly IDisposable _hostWork;
    private readonly ScriptAi _ai;
    private readonly ScriptMemoryHost _memory;
    private FileSystemWatcher? _watcher;
    private ScriptRunner[] _runners = [];
    private LoadedScriptInfo[] _infos = [];
    private readonly SpawnedEntities _spawned = new() { Owner = "scripts" };
    private GameSession _session;
    private int _errorCount;
    private int _reloadCount;
    private int _started;
    private int _stopped;
    private int _disposed;

    /// <summary>Cria o host (nada é carregado até <see cref="StartAsync"/>).</summary>
    public ScriptHost(ModBridgeClient client, GameSession session, ScriptHostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(session);
        Client = client;
        _session = _spawned.Watch(session);
        _options = options ?? new ScriptHostOptions();
        _log = _options.Log ?? new ConsoleLog("scripts");
        _compiler = new ScriptCompiler(_options.AdditionalReferences);
        _ai = new ScriptAi(client, AiSettings.Default, _log.ForCategory("ia"));
        _hostWork = ModBridge.Voxels.VoxelJobs.Subscribe(() => Session, DispatchEvent);
        ScriptsDirectory = Path.GetFullPath(_options.ScriptsDirectory);
        SharedDirectory = Path.Combine(ScriptsDirectory, _options.SharedDirectoryName);
        var stateDirectory = string.IsNullOrWhiteSpace(_options.StateDirectory)
            ? Path.Combine(ScriptsDirectory, ".state")
            : Path.GetFullPath(_options.StateDirectory);
        _memory = new ScriptMemoryHost(MemoryOptions.DefaultDirectory(stateDirectory), _log.ForCategory("memória"), () => Ai);
    }

    /// <summary>Cliente do bridge.</summary>
    public ModBridgeClient Client { get; }

    /// <summary>Sessão atual (pode ser trocada se o jogo reconectar; os scripts passam a ver a nova).</summary>
    public GameSession Session
    {
        get => Volatile.Read(ref _session);
        set => Volatile.Write(ref _session, _spawned.Watch(value));
    }

    /// <summary>
    /// Ambiente de IA dos scripts (modo antigo: configurações padrão, sem perfis do projeto). Acompanha a sessão
    /// atual; a memória de eventos recebe cada evento despachado.
    /// </summary>
    public AiEnvironment Ai => _ai.Get(Session);

    /// <summary>
    /// Memórias de personagem dos scripts (<c>ctx.Memory(...)</c>), em JSON. Criado em <see cref="StartAsync"/>, gravado
    /// a cada recarga e ao parar, descartado em <see cref="DisposeAsync"/>. Nulo antes de iniciar e depois de descartar.
    /// </summary>
    public MemoryStore? Memory => _memory.Store;

    /// <summary>Mundo das memórias "por mundo" agora (<c>WorldState.SaveId</c> da sessão ou <c>&lt;jogo&gt;-padrao</c>).</summary>
    public string MemoryWorld => _memory.CurrentWorld(Session);

    /// <summary>Pasta dos scripts (absoluta).</summary>
    public string ScriptsDirectory { get; }

    /// <summary>Pasta dos arquivos compartilhados (absoluta).</summary>
    public string SharedDirectory { get; }

    /// <summary>Log do host.</summary>
    public IScriptLog Log => _log;

    /// <summary>Erros de script até agora (compilação, carga e execução).</summary>
    public int ErrorCount => Volatile.Read(ref _errorCount);

    /// <summary>Recargas feitas (trocas de versão, sem contar a primeira carga).</summary>
    public int ReloadCount => Volatile.Read(ref _reloadCount);

    /// <summary>Scripts carregados agora.</summary>
    public IReadOnlyList<LoadedScriptInfo> LoadedScripts => Volatile.Read(ref _infos);

    /// <summary>Disparado quando uma versão entra no ar.</summary>
    public event EventHandler<ScriptLoadedEventArgs>? ScriptLoaded;

    /// <summary>Disparado a cada erro de execução de script.</summary>
    public event EventHandler<ScriptErrorEventArgs>? ScriptError;

    /// <summary>Disparado quando uma compilação falha.</summary>
    public event EventHandler<ScriptCompileFailedEventArgs>? CompileFailed;

    /// <summary>Compila e carrega todos os scripts da pasta e (se configurado) passa a observar mudanças.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("O ScriptHost já foi iniciado.");
        }

        Directory.CreateDirectory(ScriptsDirectory);
        var files = EnumerateScriptFiles().ToList();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _memory.ConfigureAsync(ProjectMemorySettings.Default).ConfigureAwait(false);
            await _memory.EnsureWorldAsync(Session, force: false, ct).ConfigureAwait(false);
            foreach (var file in files)
            {
                try
                {
                    await ReloadCoreAsync(file, force: true, changeTimestamp: 0, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Interlocked.Increment(ref _errorCount);
                    _log.Error($"falha ao carregar {file}: {ex.Message}");
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        if (files.Count == 0)
        {
            // Sem scripts ainda: aquece o Roslyn em segundo plano para o primeiro "salvar" ser rápido.
            _ = Task.Run(() =>
            {
                try
                {
                    _compiler.WarmUp();
                }
                catch (Exception ex)
                {
                    _log.Debug($"aquecimento do compilador falhou: {ex.Message}");
                }
            });
        }

        if (_options.WatchForChanges)
        {
            StartWatcher();
        }

        PreloadAi();
        _log.Info(
            $"{LoadedScripts.Count} script(s) ativo(s) em {ScriptsDirectory}"
            + (_options.WatchForChanges ? " — salve um .cs para recarregar." : "."));
    }

    /// <summary>Agenda um tick em todos os scripts (não bloqueia; ticks pendentes são agrupados).</summary>
    public void Tick()
    {
        foreach (var runner in Volatile.Read(ref _runners))
        {
            runner.EnqueueTick();
        }
    }

    /// <summary>Entrega um evento a todos os scripts (eventos de outra sessão são ignorados).</summary>
    public void DispatchEvent(GameEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var current = Session.Id;
        if (!string.IsNullOrEmpty(e.Session) && e.Session != current && !e.Is("session.*") || !_spawned.Accepts(e))
        {
            return;
        }

        _ai.Record(e);
        foreach (var runner in Volatile.Read(ref _runners))
        {
            runner.EnqueueEvent(e);
        }
    }

    /// <summary>
    /// Recarrega um arquivo agora (sem esperar o watcher). Arquivo removido = descarrega. Sem
    /// <paramref name="force"/>, não faz nada se o conteúdo não mudou. Devolve verdadeiro se uma versão nova
    /// entrou no ar.
    /// </summary>
    public async Task<bool> ReloadAsync(string path, bool force = false, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var full = Path.GetFullPath(path);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ReloadCoreAsync(full, force, 0, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Recarrega todos os scripts (os carregados e os novos da pasta).</summary>
    public async Task ReloadAllAsync(bool force = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ReloadAllCoreAsync(force, 0, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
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
    /// Assina os eventos e entrega aos scripts, reconectando com backoff se a stream cair. Termina quando
    /// <paramref name="ct"/> cancela. <paramref name="onEvent"/> vê cada evento antes (ex.: imprimir).
    /// </summary>
    public async Task PumpEventsAsync(
        EventFilter? filter = null,
        Action<GameEvent>? onEvent = null,
        CancellationToken ct = default)
    {
        var backoff = TimeSpan.FromMilliseconds(500);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await foreach (var e in Client.Events.SubscribeAsync(filter, ct).ConfigureAwait(false))
                {
                    backoff = TimeSpan.FromMilliseconds(500);
                    if (onEvent is not null)
                    {
                        try
                        {
                            onEvent(e);
                        }
                        catch (Exception ex)
                        {
                            _log.Warn($"callback de evento falhou: {ex.Message}");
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
    /// Para todos os scripts (<see cref="ScriptStopReason.Shutdown"/>: OnStop e, se configurado, estado salvo
    /// em disco) e descarrega os ALCs.
    /// </summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        StopWatcher();
        CancelPendingChanges();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var units = _units.Values.ToList();
            foreach (var unit in units)
            {
                var states = await StopUnitAsync(unit, ScriptStopReason.Shutdown).ConfigureAwait(false);
                PersistState(unit.Name, states);
            }

            // Só ao parar tudo: aqui não se sabe qual script criou o quê.
            await _spawned.ClearVrRulesAsync(TimeSpan.FromSeconds(3), close: true).ConfigureAwait(false);
            await _spawned.DespawnAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            if (units.Count > 0)
            {
                _log.Info($"{units.Count} script(s) parado(s).");
            }

            await _memory.FlushAsync("ao parar").ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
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
            _hostWork.Dispose();
            await _memory.DisposeAsync().ConfigureAwait(false);
            _lifetime.Cancel();
            _lifetime.Dispose();
        }
    }

    // ------------------------------------------------------------------ interno

    /// <inheritdoc />
    CharacterMemory IScriptEnvironment.GetCharacterMemory(string name, bool global) => _memory.Get(name, global, Session);

    /// <summary>Pré-carga dos perfis de IA em segundo plano (não bloqueia; nunca lança).</summary>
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

    internal void RecordScriptError(string script, string phase, Exception exception, IScriptLog log, bool write)
    {
        Interlocked.Increment(ref _errorCount);
        if (write)
        {
            if (exception is ModBridgeException mb)
            {
                log.Error($"erro em {phase}: {mb.GetType().Name}: {mb.Message}");
            }
            else
            {
                log.Error($"erro em {phase}: {exception.GetType().Name}: {exception.Message}{Environment.NewLine}{exception.StackTrace}");
            }
        }

        var handler = ScriptError;
        if (handler is not null)
        {
            try
            {
                handler(this, new ScriptErrorEventArgs(
                    script,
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
    }

    private async Task ReloadAllCoreAsync(bool force, long changeTimestamp, CancellationToken ct)
    {
        var paths = new HashSet<string>(_units.Keys, PathComparer);
        foreach (var file in EnumerateScriptFiles())
        {
            paths.Add(file);
        }

        foreach (var path in paths.OrderBy(p => p, PathComparer))
        {
            try
            {
                await ReloadCoreAsync(path, force, changeTimestamp, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Interlocked.Increment(ref _errorCount);
                _log.Error($"falha ao recarregar {path}: {ex.Message}");
            }
        }
    }

    private async Task<bool> ReloadCoreAsync(string path, bool force, long changeTimestamp, CancellationToken ct)
    {
        var total = Stopwatch.StartNew();
        var name = Path.GetFileNameWithoutExtension(path);
        var log = _log.ForCategory(name);
        _units.TryGetValue(path, out var old);

        var source = await ReadTextAsync(path, ct).ConfigureAwait(false);
        if (source is null)
        {
            if (old is not null)
            {
                await StopUnitAsync(old, ScriptStopReason.Removed).ConfigureAwait(false);
                log.Info("arquivo removido; script descarregado.");
            }

            return false;
        }

        var shared = await ReadSharedAsync(ct).ConfigureAwait(false);
        var hash = Hash(source, shared);
        if (!force && old is not null && old.SourceHash == hash)
        {
            return false;
        }

        var version = _versions.GetValueOrDefault(path) + 1;
        var result = await Task.Run(
                () => _compiler.Compile(new ScriptSourceFile(path, source), shared),
                ct)
            .ConfigureAwait(false);
        if (!result.Success)
        {
            ScriptCompiler.PrintDiagnostics(result, log);
            log.Error(
                $"compilação falhou ({result.ErrorCount} erro(s)); "
                + (old is null ? "script não carregado." : $"a versão {old.Version} continua ativa."));
            Interlocked.Increment(ref _errorCount);
            RaiseCompileFailed(new ScriptCompileFailedEventArgs(name, path, result.Diagnostics));
            return false;
        }

        if (result.WarningCount > 0)
        {
            ScriptCompiler.PrintDiagnostics(result, log);
        }

        var loaded = LoadAssembly(name, version, result, out var loadError);
        if (loaded is null)
        {
            log.Error(
                $"não foi possível carregar: {loadError}; "
                + (old is null ? "script não carregado." : $"a versão {old.Version} continua ativa."));
            Interlocked.Increment(ref _errorCount);
            return false;
        }

        Dictionary<string, string>? carried;
        if (old is not null)
        {
            carried = await StopUnitAsync(old, ScriptStopReason.Reload).ConfigureAwait(false);
            await _memory.FlushAsync("na recarga").ConfigureAwait(false);
        }
        else
        {
            carried = LoadPersistedState(name);
        }

        // Sessão nova (o jogo reconectou) = mundo novo, antes do OnStart da versão nova.
        await _memory.EnsureWorldAsync(Session, force: false, CancellationToken.None).ConfigureAwait(false);
        var unit = CreateUnit(path, name, version, hash, loaded, carried);
        _units[path] = unit;
        _versions[path] = version;
        RebuildSnapshots();
        foreach (var runner in unit.Runners)
        {
            runner.Start();
        }

        total.Stop();
        TimeSpan? sinceChange = changeTimestamp == 0 ? null : Stopwatch.GetElapsedTime(changeTimestamp);
        var isReload = old is not null;
        if (isReload)
        {
            Interlocked.Increment(ref _reloadCount);
            log.Info(
                $"recarregado → v{version} em {total.Elapsed.TotalMilliseconds:0} ms "
                + $"(compilação {result.Duration.TotalMilliseconds:0} ms"
                + (sinceChange is { } s ? $"; salvar→ativo {s.TotalMilliseconds:0} ms" : string.Empty) + ").");
        }
        else
        {
            log.Info(
                $"v{version} carregado ({string.Join(", ", unit.TypeNames)}) em {total.Elapsed.TotalMilliseconds:0} ms "
                + $"(compilação {result.Duration.TotalMilliseconds:0} ms).");
        }

        var handler = ScriptLoaded;
        if (handler is not null)
        {
            try
            {
                handler(this, new ScriptLoadedEventArgs(name, path, version, isReload, result.Duration, total.Elapsed, sinceChange));
            }
            catch (Exception ex)
            {
                _log.Warn($"handler de ScriptLoaded falhou: {ex.Message}");
            }
        }

        return true;
    }

    private ScriptUnit CreateUnit(
        string path,
        string name,
        int version,
        string hash,
        LoadedAssembly loaded,
        Dictionary<string, string>? carried)
    {
        var unit = new ScriptUnit(path, name, version, hash, loaded.Context);
        var single = loaded.Instances.Count == 1;
        foreach (var (key, script) in loaded.Instances)
        {
            string? stateJson = null;
            if (carried is not null)
            {
                if (!carried.TryGetValue(key, out stateJson) && single && carried.Count == 1)
                {
                    stateJson = carried.Values.First();
                }
            }

            var shortName = key.Contains('.') ? key[(key.LastIndexOf('.') + 1)..] : key;
            var display = single ? name : $"{name}/{shortName}";
            var runner = new ScriptRunner(
                this,
                script,
                key,
                display,
                path,
                version,
                ScriptState.FromJson(stateJson),
                _log.ForCategory(display),
                _options.EventQueueCapacity);
            unit.Runners.Add(runner);
            unit.TypeNames.Add(shortName);
        }

        return unit;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private LoadedAssembly? LoadAssembly(string name, int version, ScriptCompileResult result, out string? error)
    {
        error = null;
        var alc = new AssemblyLoadContext($"ModBridge.Script/{name}/v{version}", isCollectible: true);
        try
        {
            Assembly assembly;
            using (var pe = new MemoryStream(result.PeImage!, writable: false))
            using (var pdb = result.PdbImage is null ? null : new MemoryStream(result.PdbImage, writable: false))
            {
                assembly = alc.LoadFromStream(pe, pdb);
            }

            var types = assembly.GetTypes()
                .Where(t => t.IsClass && !t.IsAbstract && !t.ContainsGenericParameters
                            && typeof(IModScript).IsAssignableFrom(t))
                .OrderBy(t => t.FullName, StringComparer.Ordinal)
                .ToList();
            if (types.Count == 0)
            {
                error = "nenhuma classe concreta implementa IModScript";
                Discard(alc);
                return null;
            }

            var instances = new List<(string Key, IModScript Script)>(types.Count);
            foreach (var type in types)
            {
                if (type.GetConstructor(Type.EmptyTypes) is null)
                {
                    error = $"{type.FullName} precisa de um construtor público sem parâmetros";
                    Discard(alc);
                    return null;
                }

                instances.Add((type.FullName ?? type.Name, (IModScript)Activator.CreateInstance(type)!));
            }

            return new LoadedAssembly(alc, instances);
        }
        catch (Exception ex)
        {
            error = ex switch
            {
                ReflectionTypeLoadException rtle =>
                    string.Join("; ", rtle.LoaderExceptions.Where(e => e is not null).Select(e => e!.Message)),
                TargetInvocationException { InnerException: { } inner } => $"construtor lançou {inner.GetType().Name}: {inner.Message}",
                _ => $"{ex.GetType().Name}: {ex.Message}",
            };
            Discard(alc);
            return null;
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

    private async Task<Dictionary<string, string>> StopUnitAsync(ScriptUnit unit, ScriptStopReason reason)
    {
        _units.Remove(unit.FilePath);
        RebuildSnapshots();
        var states = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var runner in unit.Runners)
        {
            states[runner.Key] = await runner.StopAsync(reason, _options.StopTimeout).ConfigureAwait(false);
        }

        UnloadUnit(unit);
        return states;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void UnloadUnit(ScriptUnit unit)
    {
        var alc = unit.Context;
        unit.Runners.Clear();
        unit.Context = null;
        if (alc is not null)
        {
            Discard(alc);
        }
    }

    private void RebuildSnapshots()
    {
        Volatile.Write(ref _runners, _units.Values.SelectMany(u => u.Runners).ToArray());
        Volatile.Write(
            ref _infos,
            _units.Values
                .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
                .Select(u => new LoadedScriptInfo(u.Name, u.FilePath, u.Version, u.TypeNames.ToList(), u.LoadedAt))
                .ToArray());
    }

    private void RaiseCompileFailed(ScriptCompileFailedEventArgs args)
    {
        var handler = CompileFailed;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, args);
        }
        catch (Exception ex)
        {
            _log.Warn($"handler de CompileFailed falhou: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ arquivos

    private IEnumerable<string> EnumerateScriptFiles()
    {
        if (!Directory.Exists(ScriptsDirectory))
        {
            return [];
        }

        return Directory.EnumerateFiles(ScriptsDirectory, "*.cs", SearchOption.TopDirectoryOnly)
            .Where(p => IsScriptFileName(Path.GetFileName(p)))
            .Select(p => Path.GetFullPath(p))
            .OrderBy(p => p, PathComparer)
            .ToList();
    }

    private static bool IsScriptFileName(string fileName) =>
        fileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && !fileName.StartsWith('.')
        && !fileName.StartsWith('_');

    private async Task<IReadOnlyList<ScriptSourceFile>> ReadSharedAsync(CancellationToken ct)
    {
        if (!Directory.Exists(SharedDirectory))
        {
            return [];
        }

        var list = new List<ScriptSourceFile>();
        var files = Directory.EnumerateFiles(SharedDirectory, "*.cs", SearchOption.AllDirectories)
            .OrderBy(p => p, PathComparer);
        foreach (var file in files)
        {
            var text = await ReadTextAsync(file, ct).ConfigureAwait(false);
            if (text is not null)
            {
                list.Add(new ScriptSourceFile(Path.GetFullPath(file), text));
            }
        }

        return list;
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

    private static string Hash(string source, IReadOnlyList<ScriptSourceFile> shared)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(Encoding.UTF8.GetBytes(source));
        foreach (var file in shared)
        {
            sha.AppendData(Encoding.UTF8.GetBytes(file.Path));
            sha.AppendData(Encoding.UTF8.GetBytes(file.Text));
        }

        return Convert.ToHexString(sha.GetHashAndReset());
    }

    // ------------------------------------------------------------------ estado em disco

    private void PersistState(string name, Dictionary<string, string> states)
    {
        if (string.IsNullOrEmpty(_options.StateDirectory) || states.Count == 0)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_options.StateDirectory);
            var root = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var (key, json) in states)
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
                root[key] = doc.RootElement.Clone();
            }

            var target = Path.Combine(_options.StateDirectory, name + ".json");
            var temp = target + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(root, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _log.Warn($"não foi possível salvar o estado de {name}: {ex.Message}");
        }
    }

    private Dictionary<string, string>? LoadPersistedState(string name)
    {
        if (string.IsNullOrEmpty(_options.StateDirectory))
        {
            return null;
        }

        var file = Path.Combine(_options.StateDirectory, name + ".json");
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                result[prop.Name] = prop.Value.GetRawText();
            }

            _log.ForCategory(name).Debug($"estado restaurado de {file}.");
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _log.Warn($"estado salvo de {name} ignorado: {ex.Message}");
            return null;
        }
    }

    // ------------------------------------------------------------------ watcher

    private void StartWatcher()
    {
        try
        {
            var watcher = new FileSystemWatcher(ScriptsDirectory)
            {
                IncludeSubdirectories = true,
                Filter = "*.cs",
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
                               | NotifyFilters.CreationTime,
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
            _log.Warn($"não foi possível observar {ScriptsDirectory} ({ex.Message}); hot reload desativado.");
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
        _log.Warn($"watcher perdeu eventos ({e.GetException().Message}); recarregando tudo o que mudou.");
        ScheduleChange(Path.Combine(SharedDirectory, "__all__.cs"));
    }

    private void ScheduleChange(string fullPath)
    {
        if (Volatile.Read(ref _stopped) != 0 || !fullPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string full;
        try
        {
            full = Path.GetFullPath(fullPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }

        var dir = Path.GetDirectoryName(full) ?? string.Empty;
        string key;
        bool shared;
        if (PathComparer.Equals(dir.TrimEnd(Path.DirectorySeparatorChar), ScriptsDirectory.TrimEnd(Path.DirectorySeparatorChar)))
        {
            if (!IsScriptFileName(Path.GetFileName(full)))
            {
                return;
            }

            key = full;
            shared = false;
        }
        else if (IsUnder(dir, SharedDirectory))
        {
            key = "<shared>";
            shared = true;
        }
        else
        {
            return;
        }

        PendingChange change;
        lock (_pendingLock)
        {
            var first = Stopwatch.GetTimestamp();
            if (_pending.TryGetValue(key, out var previous))
            {
                first = previous.FirstTimestamp;
                previous.Cancellation.Cancel();
            }

            change = new PendingChange(first, new CancellationTokenSource());
            _pending[key] = change;
        }

        _ = DebounceAsync(key, shared, change);
    }

    private async Task DebounceAsync(string key, bool shared, PendingChange change)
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
            if (!_pending.TryGetValue(key, out var current) || !ReferenceEquals(current, change))
            {
                return;
            }

            _pending.Remove(key);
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

                if (shared)
                {
                    _log.Info("arquivos compartilhados mudaram; recarregando os scripts.");
                    await ReloadAllCoreAsync(force: false, change.FirstTimestamp, token).ConfigureAwait(false);
                }
                else
                {
                    await ReloadCoreAsync(key, force: false, change.FirstTimestamp, token).ConfigureAwait(false);
                }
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
            _log.Error($"falha ao recarregar {key}: {ex.Message}");
        }
    }

    private void CancelPendingChanges()
    {
        lock (_pendingLock)
        {
            foreach (var change in _pending.Values)
            {
                change.Cancellation.Cancel();
            }

            _pending.Clear();
        }
    }

    private static bool IsUnder(string dir, string root)
    {
        var d = dir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var r = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return d.StartsWith(r, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private sealed record PendingChange(long FirstTimestamp, CancellationTokenSource Cancellation);

    private sealed class LoadedAssembly(AssemblyLoadContext context, List<(string Key, IModScript Script)> instances)
    {
        public AssemblyLoadContext Context { get; } = context;

        public List<(string Key, IModScript Script)> Instances { get; } = instances;
    }

    private sealed class ScriptUnit(string filePath, string name, int version, string sourceHash, AssemblyLoadContext context)
    {
        public string FilePath { get; } = filePath;

        public string Name { get; } = name;

        public int Version { get; } = version;

        public string SourceHash { get; } = sourceHash;

        public AssemblyLoadContext? Context { get; set; } = context;

        public List<ScriptRunner> Runners { get; } = [];

        public List<string> TypeNames { get; } = [];

        public DateTimeOffset LoadedAt { get; } = DateTimeOffset.UtcNow;
    }
}
