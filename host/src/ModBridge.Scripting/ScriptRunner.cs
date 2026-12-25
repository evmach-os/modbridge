using System.Diagnostics;
using System.Threading.Channels;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>
/// Executa uma instância de script: fila própria (ticks agrupados + eventos), um item de cada vez, erros
/// isolados. Não guarda nada do script depois de <see cref="StopAsync"/> (para o ALC poder ser descarregado).
/// </summary>
internal sealed class ScriptRunner
{
    private static readonly TimeSpan ErrorRepeatWindow = TimeSpan.FromSeconds(5);

    private readonly ScriptHost _host;
    private readonly IScriptLog _log;
    private readonly Channel<WorkItem> _queue;
    private readonly int _eventCapacity;
    private readonly object _errorLock = new();
    private IModScript? _script;
    private ScriptContext? _context;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private int _tickPending;
    private int _queuedEvents;
    private long _droppedEvents;
    private volatile bool _stopping;
    private volatile bool _started;
    private volatile bool _startFailed;
    private string? _lastErrorKey;
    private long _lastErrorAt;
    private int _suppressedErrors;

    public ScriptRunner(
        ScriptHost host,
        IModScript script,
        string key,
        string displayName,
        string filePath,
        int version,
        ScriptState state,
        IScriptLog log,
        int eventCapacity)
    {
        _host = host;
        _script = script;
        _log = log;
        Key = key;
        DisplayName = displayName;
        _eventCapacity = Math.Max(16, eventCapacity);
        _queue = Channel.CreateUnbounded<WorkItem>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        _cts = new CancellationTokenSource();
        _context = new ScriptContext(host, displayName, filePath, version, state, log, _cts.Token, ReportError);
    }

    /// <summary>Chave do estado (nome completo do tipo).</summary>
    public string Key { get; }

    /// <summary>Nome para logs.</summary>
    public string DisplayName { get; }

    /// <summary>Começa a rodar (OnStart é o primeiro item do laço).</summary>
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

        if (!_queue.Writer.TryWrite(new WorkItem(null)))
        {
            Volatile.Write(ref _tickPending, 0);
        }
    }

    /// <summary>Agenda um evento (descarta se a fila estiver cheia).</summary>
    public void EnqueueEvent(GameEvent e)
    {
        if (_stopping)
        {
            return;
        }

        if (Interlocked.Increment(ref _queuedEvents) > _eventCapacity)
        {
            Interlocked.Decrement(ref _queuedEvents);
            var dropped = Interlocked.Increment(ref _droppedEvents);
            if (dropped == 1 || dropped % 1000 == 0)
            {
                _log.Warn($"fila de eventos cheia ({_eventCapacity}); {dropped} evento(s) descartado(s). OnEvent está lento?");
            }

            return;
        }

        if (!_queue.Writer.TryWrite(new WorkItem(e)))
        {
            Interlocked.Decrement(ref _queuedEvents);
        }
    }

    /// <summary>
    /// Para: termina o item atual, para os comandos, chama OnStop e devolve o estado em JSON. Depois disso o
    /// runner não referencia mais nada do script.
    /// </summary>
    public async Task<string> StopAsync(ScriptStopReason reason, TimeSpan timeout)
    {
        var ctx = _context;
        var script = _script;
        var cts = _cts;
        if (ctx is null || script is null || cts is null)
        {
            return "{}";
        }

        ctx.StopReason = reason;
        _stopping = true;
        _queue.Writer.TryComplete();

        var loop = _loop;
        if (loop is not null && !await CompletesWithinAsync(loop, timeout).ConfigureAwait(false))
        {
            _log.Warn($"o item atual não terminou em {timeout.TotalSeconds:0.#} s; cancelando o token do script.");
            cts.Cancel();
            if (!await CompletesWithinAsync(loop, TimeSpan.FromSeconds(1)).ConfigureAwait(false))
            {
                _log.Warn("o script ignorou o cancelamento; a versão antiga pode demorar a ser descarregada.");
            }
        }

        try
        {
            var stopCommands = ctx.Commands.StopAllAsync();
            if (!await CompletesWithinAsync(stopCommands, timeout).ConfigureAwait(false))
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

        if (_started && !_startFailed)
        {
            try
            {
                var onStop = script.OnStop(ctx);
                if (!await CompletesWithinAsync(onStop, timeout).ConfigureAwait(false))
                {
                    _log.Warn($"OnStop passou de {timeout.TotalSeconds:0.#} s; cancelando.");
                    cts.Cancel();
                }
                else
                {
                    await onStop.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                ReportError("OnStop", ex);
            }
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
        _script = null;
        _context = null;
        _loop = null;
        _cts = null;
        cts.Dispose();
        return json;
    }

    internal static async Task<bool> CompletesWithinAsync(Task task, TimeSpan timeout)
    {
        if (task.IsCompleted)
        {
            return true;
        }

        using var delayCts = new CancellationTokenSource();
        var delay = Task.Delay(timeout, delayCts.Token);
        var winner = await Task.WhenAny(task, delay).ConfigureAwait(false);
        delayCts.Cancel();
        return ReferenceEquals(winner, task);
    }

    private async Task LoopAsync()
    {
        try
        {
            await RunStartAsync().ConfigureAwait(false);
            var reader = _queue.Reader;
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out var item))
                {
                    if (item.Event is null)
                    {
                        Volatile.Write(ref _tickPending, 0);
                    }
                    else
                    {
                        Interlocked.Decrement(ref _queuedEvents);
                    }

                    if (_stopping || _startFailed)
                    {
                        continue;
                    }

                    if (item.Event is null)
                    {
                        await RunTickAsync().ConfigureAwait(false);
                    }
                    else
                    {
                        await RunEventAsync(item.Event).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error($"laço do script terminou com erro inesperado: {ex.Message}");
        }
    }

    private async Task RunStartAsync()
    {
        var ctx = _context;
        var script = _script;
        if (_stopping || ctx is null || script is null)
        {
            return;
        }

        _started = true;
        try
        {
            await script.OnStart(ctx).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _startFailed = true;
            ReportError("OnStart", ex);
            _log.Error("OnStart falhou: o script fica parado até a próxima recarga (salve o arquivo de novo).");
        }
    }

    private async Task RunTickAsync()
    {
        var ctx = _context;
        var script = _script;
        if (ctx is null || script is null)
        {
            return;
        }

        ctx.Time.Advance();
        try
        {
            await script.OnTick(ctx).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ReportError("OnTick", ex);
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
        var script = _script;
        if (ctx is null || script is null)
        {
            return;
        }

        try
        {
            await script.OnEvent(ctx, e).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ReportError($"OnEvent({e.Type})", ex);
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

    /// <summary>Conta o erro no host e escreve no log (repetições idênticas em 5 s são agrupadas).</summary>
    private void ReportError(string phase, Exception exception)
    {
        bool log;
        int suppressed;
        lock (_errorLock)
        {
            var key = $"{phase}|{exception.GetType().FullName}|{exception.Message}";
            var now = Stopwatch.GetTimestamp();
            if (key == _lastErrorKey && Stopwatch.GetElapsedTime(_lastErrorAt, now) < ErrorRepeatWindow)
            {
                _suppressedErrors++;
                log = false;
                suppressed = 0;
            }
            else
            {
                suppressed = _suppressedErrors;
                _suppressedErrors = 0;
                _lastErrorKey = key;
                _lastErrorAt = now;
                log = true;
            }
        }

        if (log && suppressed > 0)
        {
            _log.Warn($"(o erro anterior se repetiu mais {suppressed} vez(es))");
        }

        _host.RecordScriptError(DisplayName, phase, exception, _log, log);
    }

    private readonly record struct WorkItem(GameEvent? Event);
}
