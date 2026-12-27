using System.Diagnostics;
using System.Threading.Channels;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Padrão de <c>[OnEvent]</c> já copiado do atributo (só texto).</summary>
internal readonly record struct EventPattern(string Pattern, string? EntityId);

/// <summary>
/// Classe do projeto reconhecida como componente (antes de ganhar contexto). Vive só durante a carga.
/// </summary>
internal sealed class ComponentPlan
{
    public required Type Type { get; init; }

    public required string Key { get; init; }

    public required string DisplayName { get; init; }

    public required string File { get; init; }

    public required ScriptTypeLocation? Location { get; init; }

    public bool IsMain { get; set; }

    public bool IsHandler { get; set; }

    public bool IsConnection { get; set; }

    public bool IsSyncAction { get; set; }

    public bool IsAsyncAction { get; set; }

    public EventPattern[] Patterns { get; set; } = [];

    public string? ActionName { get; set; }

    public string? ActionDescription { get; set; }

    public ActionConcurrency Concurrency { get; set; }

    /// <summary>Cérebro (<c>[Brain]</c> + <see cref="Brain{TDecision}"/>): dados copiados do atributo.</summary>
    public BrainSpec? Brain { get; set; }

    /// <summary>Reflexo (<c>[Reflex]</c> + base dos reflexos): dados copiados do atributo.</summary>
    public ReflexSpec? Reflex { get; set; }

    public object? Instance { get; set; }
}

/// <summary>
/// Executa um componente do projeto (uma classe: principal, handler de evento, ação e/ou conexão): fila própria
/// (ticks agrupados + eventos + desconexão), um item de cada vez, erros isolados. Depois de
/// <see cref="StopAsync"/> não referencia mais nada do script (para o ALC poder ser descarregado).
/// </summary>
internal sealed class ProjectComponent
{
    private static readonly TimeSpan ErrorRepeatWindow = TimeSpan.FromSeconds(5);

    private readonly ProjectHost _host;
    private readonly IScriptLog _log;
    private readonly Channel<WorkItem> _queue;
    private readonly int _eventCapacity;
    private readonly object _errorLock = new();
    private readonly EventPattern[] _patterns;
    private readonly TaskCompletionSource _startCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private BrainRunner? _brain;
    private ReflexRunner? _reflex;
    private IModScript? _main;
    private IEventHandler? _handler;
    private IConnectionHandler? _connection;
    private ISyncAction? _sync;
    private IAsyncAction? _async;
    private ScriptContext? _context;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private int _tickPending;
    private int _queuedEvents;
    private long _droppedEvents;
    private volatile bool _stopping;
    private volatile bool _started;
    private volatile bool _startFailed;
    private volatile bool _connected;
    private string? _lastErrorKey;
    private long _lastErrorAt;
    private int _suppressedErrors;

    public ProjectComponent(
        ProjectHost host,
        ComponentPlan plan,
        int version,
        ScriptState state,
        IScriptLog log,
        int eventCapacity,
        ActionRunner actions,
        BrainController brains,
        ReflexController? reflexes = null,
        PlanController? plans = null)
    {
        _host = host;
        _log = log;
        _eventCapacity = Math.Max(16, eventCapacity);
        _patterns = plan.Patterns;
        Key = plan.Key;
        DisplayName = plan.DisplayName;
        FilePath = plan.File;
        IsMain = plan.IsMain;
        IsHandler = plan.IsHandler;
        IsConnection = plan.IsConnection;

        var instance = plan.Instance;
        _main = plan.IsMain ? instance as IModScript : null;
        _handler = plan.IsHandler ? instance as IEventHandler : null;
        _connection = plan.IsConnection ? instance as IConnectionHandler : null;
        _sync = plan.IsSyncAction ? instance as ISyncAction : null;
        _async = plan.IsAsyncAction ? instance as IAsyncAction : null;

        _queue = Channel.CreateUnbounded<WorkItem>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        _cts = new CancellationTokenSource();
        _context = new ScriptContext(host, DisplayName, FilePath, version, state, log, _cts.Token, ReportError, actions, brains, reflexes: reflexes, plans: plans);
        if (plan.Brain is { } spec && ((instance as Lang.LangComponent)?.Brain ?? instance as IBrainDriver) is { } driver)
        {
            _brain = new BrainRunner(host, this, spec, driver, log);
        }

        // Reflexo: o aprendizado (modelo) vem do host e continua o mesmo nas recargas.
        if (plan.Reflex is { } reflexSpec && instance is IReflexDriver reflexDriver && reflexes is not null)
        {
            _reflex = new ReflexRunner(host, this, reflexSpec, reflexDriver, log, reflexes.AcquireSlot(reflexSpec));
        }
    }

    /// <summary>Chave do estado (nome completo do tipo).</summary>
    public string Key { get; }

    /// <summary>Nome para logs (nome curto do tipo).</summary>
    public string DisplayName { get; }

    /// <summary>Arquivo da classe.</summary>
    public string FilePath { get; }

    public bool IsMain { get; }

    public bool IsHandler { get; }

    public bool IsConnection { get; }

    /// <summary>Contexto (nulo depois de parar).</summary>
    internal ScriptContext? Context => Volatile.Read(ref _context);

    internal ISyncAction? SyncAction => Volatile.Read(ref _sync);

    internal IAsyncAction? AsyncAction => Volatile.Read(ref _async);

    /// <summary>Runner do cérebro, se a classe é um cérebro (nulo depois de parar).</summary>
    internal BrainRunner? Brain => Volatile.Read(ref _brain);

    /// <summary>Runner do reflexo, se a classe é um reflexo (nulo depois de parar).</summary>
    internal ReflexRunner? Reflex => Volatile.Read(ref _reflex);

    /// <summary>Termina quando OnStart/OnConnectedAsync deste componente terminam (ou ele para antes).</summary>
    internal Task StartCompleted => _startCompleted.Task;

    /// <summary><c>OnStart</c> falhou: o componente não recebe mais nada.</summary>
    internal bool StartFailed => _startFailed;

    /// <summary>Começa a rodar (OnStart/OnConnectedAsync são os primeiros itens do laço).</summary>
    public void Start()
    {
        _loop = Task.Run(LoopAsync);
    }

    /// <summary>Agenda um tick (no máximo um pendente).</summary>
    public void EnqueueTick()
    {
        if (_stopping || Interlocked.CompareExchange(ref _tickPending, 1, 0) != 0)
        {
            return;
        }

        if (!_queue.Writer.TryWrite(new WorkItem(WorkKind.Tick, null, null)))
        {
            Volatile.Write(ref _tickPending, 0);
        }
    }

    /// <summary>Agenda um evento, se interessar a este componente (descarta se a fila estiver cheia).</summary>
    public void EnqueueEvent(GameEvent e)
    {
        if (_stopping)
        {
            return;
        }

        // Cérebro: WakeOn é visto na hora (fora da fila), para poder interromper a IA que está pensando.
        Volatile.Read(ref _brain)?.OnEvent(e);

        // Reflexo: os eventos que ele observa vão para a fila dele (aprende entre os tiques).
        Volatile.Read(ref _reflex)?.OnEvent(e);
        if (!ShouldReceive(e))
        {
            return;
        }

        if (Interlocked.Increment(ref _queuedEvents) > _eventCapacity)
        {
            Interlocked.Decrement(ref _queuedEvents);
            var dropped = Interlocked.Increment(ref _droppedEvents);
            if (dropped == 1 || dropped % 1000 == 0)
            {
                _log.Warn($"fila de eventos cheia ({_eventCapacity}); {dropped} evento(s) descartado(s). O tratamento está lento?");
            }

            return;
        }

        if (!_queue.Writer.TryWrite(new WorkItem(WorkKind.Event, e, null)))
        {
            Interlocked.Decrement(ref _queuedEvents);
        }
    }

    /// <summary>Agenda <see cref="IConnectionHandler.OnDisconnectedAsync"/> (sessão caiu).</summary>
    public void EnqueueDisconnected(string reason)
    {
        if (_stopping || !IsConnection)
        {
            return;
        }

        _queue.Writer.TryWrite(new WorkItem(WorkKind.Disconnected, null, reason));
    }

    /// <summary>
    /// Para: termina o item atual, chama OnDisconnectedAsync (se conectado), para os comandos, chama OnStop e
    /// devolve o estado em JSON. Depois disso não referencia mais nada do script.
    /// </summary>
    public async Task<string> StopAsync(ScriptStopReason reason, string disconnectReason, TimeSpan timeout)
    {
        var ctx = _context;
        var cts = _cts;
        if (ctx is null || cts is null)
        {
            return "{}";
        }

        ctx.StopReason = reason;
        _stopping = true;
        _queue.Writer.TryComplete();
        _startCompleted.TrySetResult();

        // O reflexo e o cérebro param primeiro (cancelam o tique/ciclo, OnStopAsync), antes de OnDisconnectedAsync/OnStop.
        var reflex = Volatile.Read(ref _reflex);
        if (reflex is not null)
        {
            await reflex.CloseAsync(timeout).ConfigureAwait(false);
        }

        var brain = Volatile.Read(ref _brain);
        if (brain is not null)
        {
            await brain.CloseAsync(timeout).ConfigureAwait(false);
        }

        var loop = _loop;
        if (loop is not null && !await ScriptRunner.CompletesWithinAsync(loop, timeout).ConfigureAwait(false))
        {
            _log.Warn($"o item atual não terminou em {timeout.TotalSeconds:0.#} s; cancelando o token do componente.");
            cts.Cancel();
            if (!await ScriptRunner.CompletesWithinAsync(loop, TimeSpan.FromSeconds(1)).ConfigureAwait(false))
            {
                _log.Warn("o componente ignorou o cancelamento; a versão antiga pode demorar a ser descarregada.");
            }
        }

        var connection = _connection;
        if (connection is not null && _connected && !_startFailed)
        {
            _connected = false;
            await RunWithTimeoutAsync(() => connection.OnDisconnectedAsync(ctx, disconnectReason), "OnDisconnectedAsync", ctx, cts, timeout)
                .ConfigureAwait(false);
        }

        try
        {
            var stopCommands = ctx.Commands.StopAllAsync();
            if (!await ScriptRunner.CompletesWithinAsync(stopCommands, timeout).ConfigureAwait(false))
            {
                cts.Cancel();
            }
            else
            {
                await stopCommands.ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            ReportError("parar comandos", ex);
        }

        var main = _main;
        if (main is not null && _started && !_startFailed)
        {
            await RunWithTimeoutAsync(() => main.OnStop(ctx), "OnStop", ctx, cts, timeout).ConfigureAwait(false);
        }

        if (!await ctx.WaitForFiredAsync(timeout).ConfigureAwait(false))
        {
            _log.Warn($"chamadas disparadas com ctx.Fire não terminaram em {timeout.TotalSeconds:0.#} s; cancelando.");
        }

        try
        {
            cts.Cancel();
        }
        catch (AggregateException ex)
        {
            ReportError("callbacks de cancelamento", ex);
        }

        var stateErrors = new List<string>();
        var json = ctx.State.ToJson(stateErrors);
        foreach (var err in stateErrors)
        {
            _log.Warn($"estado descartado (não serializável): {err}");
        }

        // Solta tudo o que aponta para tipos do script.
        Volatile.Write(ref _brain, null);
        Volatile.Write(ref _reflex, null);
        Volatile.Write(ref _main, null);
        Volatile.Write(ref _handler, null);
        Volatile.Write(ref _connection, null);
        Volatile.Write(ref _sync, null);
        Volatile.Write(ref _async, null);
        Volatile.Write(ref _context, null);
        _loop = null;
        _cts = null;
        cts.Dispose();
        return json;
    }

    /// <summary>Conta o erro no host e escreve no log (repetições idênticas em 5 s são agrupadas).</summary>
    internal void ReportError(string phase, Exception exception)
    {
        bool write;
        int suppressed;
        lock (_errorLock)
        {
            var key = $"{phase}|{exception.GetType().FullName}|{exception.Message}";
            var now = Stopwatch.GetTimestamp();
            if (key == _lastErrorKey && Stopwatch.GetElapsedTime(_lastErrorAt, now) < ErrorRepeatWindow)
            {
                _suppressedErrors++;
                write = false;
                suppressed = 0;
            }
            else
            {
                suppressed = _suppressedErrors;
                _suppressedErrors = 0;
                _lastErrorKey = key;
                _lastErrorAt = now;
                write = true;
            }
        }

        if (write && suppressed > 0)
        {
            _log.Warn($"(o erro anterior se repetiu mais {suppressed} vez(es))");
        }

        _host.RecordScriptError(DisplayName, phase, exception, _log, write);
    }

    private bool ShouldReceive(GameEvent e)
    {
        if (IsMain || (IsHandler && MatchesPatterns(e)))
        {
            return true;
        }

        return Volatile.Read(ref _context)?.Commands.HasRunning ?? false;
    }

    /// <summary>Tem um tratador para este tipo exato de evento?</summary>
    internal bool Handles(string eventType) => IsHandler && _patterns.Any(p => p.Pattern == eventType);

    private bool MatchesPatterns(GameEvent e)
    {
        foreach (var p in _patterns)
        {
            if (!EventCatalog.Matches(p.Pattern, e.Type))
            {
                continue;
            }

            if (string.IsNullOrEmpty(p.EntityId)
                || string.Equals(p.EntityId, e.SourceId, StringComparison.Ordinal)
                || string.Equals(p.EntityId, e.TargetId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private async Task LoopAsync()
    {
        try
        {
            try
            {
                await RunStartAsync().ConfigureAwait(false);
            }
            finally
            {
                _startCompleted.TrySetResult();
            }

            var reader = _queue.Reader;
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out var item))
                {
                    if (item.Kind == WorkKind.Tick)
                    {
                        Volatile.Write(ref _tickPending, 0);
                    }
                    else if (item.Kind == WorkKind.Event)
                    {
                        Interlocked.Decrement(ref _queuedEvents);
                    }

                    if (_stopping || _startFailed)
                    {
                        continue;
                    }

                    switch (item.Kind)
                    {
                        case WorkKind.Tick:
                            await RunTickAsync().ConfigureAwait(false);
                            break;
                        case WorkKind.Event when item.Event is not null:
                            await RunEventAsync(item.Event).ConfigureAwait(false);
                            break;
                        case WorkKind.Disconnected:
                            await RunDisconnectedAsync(item.Reason ?? DisconnectReasons.SessionClosed).ConfigureAwait(false);
                            break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error($"laço do componente terminou com erro inesperado: {ex.Message}");
        }
    }

    private async Task RunStartAsync()
    {
        var ctx = _context;
        if (_stopping || ctx is null)
        {
            return;
        }

        _started = true;
        var main = _main;
        if (main is not null)
        {
            try
            {
                await main.OnStart(ctx).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _startFailed = true;
                ReportError("OnStart", ex);
                _log.Error("OnStart falhou: este componente fica parado até a próxima recarga (salve um arquivo de novo).");
                return;
            }
        }

        var connection = _connection;
        if (connection is not null && _host.IsConnected && !_stopping)
        {
            _connected = true;
            try
            {
                await connection.OnConnectedAsync(ctx).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                ReportError("OnConnectedAsync", ex);
            }
        }
    }

    private async Task RunTickAsync()
    {
        var ctx = _context;
        if (ctx is null)
        {
            return;
        }

        ctx.Time.Advance();
        var main = _main;
        if (main is not null)
        {
            try
            {
                await main.OnTick(ctx).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                ReportError("OnTick", ex);
            }
        }

        if (!ctx.Commands.HasRunning)
        {
            return;
        }

        try
        {
            await ctx.Commands.TickAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ReportError("comandos", ex);
        }
    }

    private async Task RunEventAsync(GameEvent e)
    {
        var ctx = _context;
        if (ctx is null)
        {
            return;
        }

        var main = _main;
        if (main is not null)
        {
            try
            {
                await main.OnEvent(ctx, e).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                ReportError($"OnEvent({e.Type})", ex);
            }
        }

        var handler = _handler;
        if (handler is not null && MatchesPatterns(e))
        {
            try
            {
                await handler.HandleAsync(ctx, e).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                ReportError($"HandleAsync({e.Type})", ex);
            }
        }

        if (!ctx.Commands.HasRunning)
        {
            return;
        }

        try
        {
            await ctx.Commands.DispatchEventAsync(e).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ReportError("comandos (evento)", ex);
        }
    }

    private async Task RunDisconnectedAsync(string reason)
    {
        var ctx = _context;
        var connection = _connection;
        if (ctx is null || connection is null || !_connected)
        {
            return;
        }

        _connected = false;
        try
        {
            await connection.OnDisconnectedAsync(ctx, reason).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ReportError("OnDisconnectedAsync", ex);
        }
    }

    private async Task RunWithTimeoutAsync(
        Func<Task> call,
        string phase,
        ScriptContext ctx,
        CancellationTokenSource cts,
        TimeSpan timeout)
    {
        try
        {
            var task = call();
            if (!await ScriptRunner.CompletesWithinAsync(task, timeout).ConfigureAwait(false))
            {
                _log.Warn($"{phase} passou de {timeout.TotalSeconds:0.#} s; cancelando.");
                cts.Cancel();
            }
            else
            {
                await task.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested || ctx.CancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ReportError(phase, ex);
        }
    }

    private enum WorkKind
    {
        Tick,
        Event,
        Disconnected,
    }

    private readonly record struct WorkItem(WorkKind Kind, GameEvent? Event, string? Reason);
}
