namespace ModBridge.Scripting;

/// <summary>Ação conhecida pelo projeto.</summary>
/// <param name="Name">Nome (de <c>[Action("nome")]</c>).</param>
/// <param name="Kind"><c>"sync"</c> ou <c>"async"</c>.</param>
/// <param name="Description">Descrição (de <see cref="ActionAttribute.Description"/>).</param>
/// <param name="Concurrency">Política de concorrência.</param>
/// <param name="File">Arquivo onde a classe foi declarada (caminho absoluto).</param>
public sealed record ActionInfo(string Name, string Kind, string? Description, ActionConcurrency Concurrency, string File);

/// <summary>
/// Executa as ações nomeadas do projeto (<c>ctx.Actions</c>). Uma instância por versão carregada do projeto,
/// compartilhada por todos os componentes dela.
/// <list type="bullet">
/// <item><see cref="Run"/>: ação síncrona roda na hora, na thread de quem chamou; assíncrona começa em segundo
/// plano (não espera).</item>
/// <item><see cref="RunAsync"/>: assíncrona devolve o <see cref="Task"/> da execução; síncrona roda na hora e
/// devolve uma tarefa já concluída.</item>
/// </list>
/// Erros dentro da ação vão para o log e para o evento de erro do host (com arquivo e linha) — não são relançados
/// para quem chamou. O <see cref="Task"/> de <see cref="RunAsync"/> termina quando a execução termina (com sucesso,
/// erro ou cancelamento). Ações assíncronas são canceladas ao parar ou recarregar o projeto.
/// </summary>
public sealed class ActionRunner
{
    private readonly object _lock = new();
    private readonly Dictionary<string, ActionSlot> _slots = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly IScriptLog? _log;
    private readonly bool _projectMode;
    private volatile bool _closed;

    internal ActionRunner(IScriptLog? log, bool projectMode)
    {
        _log = log;
        _projectMode = projectMode;
    }

    /// <summary>Runner sem ações (modo antigo e contextos avulsos).</summary>
    internal static ActionRunner Empty { get; } = new(null, projectMode: false);

    /// <summary>Quantidade de ações.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _slots.Count;
            }
        }
    }

    /// <summary>
    /// Executa uma ação sem esperar: síncrona roda agora (na thread de quem chamou); assíncrona começa em segundo
    /// plano.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Não existe ação com esse nome.</exception>
    public void Run(string name, ActionArgs? args = null)
    {
        var slot = Find(name);
        if (slot is null)
        {
            return;
        }

        if (slot.IsAsync)
        {
            _ = StartAsync(slot, args ?? ActionArgs.Empty, CancellationToken.None);
            return;
        }

        RunSync(slot, args ?? ActionArgs.Empty);
    }

    /// <summary>
    /// Executa uma ação e devolve a tarefa da execução (assíncrona) ou uma tarefa já concluída (síncrona, que roda
    /// na hora). <paramref name="ct"/> cancela esta execução.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Não existe ação com esse nome.</exception>
    public Task RunAsync(string name, ActionArgs? args = null, CancellationToken ct = default)
    {
        var slot = Find(name);
        if (slot is null)
        {
            return Task.CompletedTask;
        }

        if (slot.IsAsync)
        {
            return StartAsync(slot, args ?? ActionArgs.Empty, ct);
        }

        RunSync(slot, args ?? ActionArgs.Empty);
        return Task.CompletedTask;
    }

    /// <summary>A ação existe?</summary>
    public bool Contains(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            return _slots.ContainsKey(name);
        }
    }

    /// <summary>Há alguma execução da ação em andamento (ou na fila)?</summary>
    public bool IsRunning(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        ActionSlot? slot;
        lock (_lock)
        {
            if (!_slots.TryGetValue(name, out slot))
            {
                return false;
            }
        }

        lock (slot.Running)
        {
            return slot.Running.Count > 0 || Volatile.Read(ref slot.SyncActive) > 0;
        }
    }

    /// <summary>
    /// Cancela as execuções em andamento (e as da fila) da ação assíncrona. Síncronas não podem ser canceladas.
    /// Nome desconhecido: não faz nada.
    /// </summary>
    public void Cancel(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        ActionSlot? slot;
        lock (_lock)
        {
            if (!_slots.TryGetValue(name, out slot))
            {
                return;
            }
        }

        RunningAction[] running;
        lock (slot.Running)
        {
            running = [.. slot.Running];
        }

        CancelAll(running);
    }

    /// <summary>Ações do projeto, por nome.</summary>
    public IReadOnlyList<ActionInfo> List()
    {
        lock (_lock)
        {
            return _slots.Values
                .OrderBy(s => s.Name, StringComparer.Ordinal)
                .Select(s => new ActionInfo(s.Name, s.IsAsync ? "async" : "sync", s.Description, s.Concurrency, s.File))
                .ToList();
        }
    }

    // ------------------------------------------------------------------ interno (ProjectHost)

    internal void Register(string name, bool isAsync, string? description, ActionConcurrency concurrency, string file, ProjectComponent component)
    {
        lock (_lock)
        {
            _slots[name] = new ActionSlot(name, isAsync, description, concurrency, file, component);
        }
    }

    /// <summary>
    /// Fecha o runner: novas chamadas são ignoradas, as execuções assíncronas são canceladas e esperadas até
    /// <paramref name="timeout"/>. Depois disso não referencia mais nada do script.
    /// </summary>
    internal async Task CloseAsync(TimeSpan timeout)
    {
        RunningAction[] running;
        lock (_lock)
        {
            _closed = true;
            var all = new List<RunningAction>();
            foreach (var slot in _slots.Values)
            {
                lock (slot.Running)
                {
                    all.AddRange(slot.Running);
                }
            }

            running = [.. all];
        }

        try
        {
            _lifetime.Cancel();
        }
        catch (AggregateException ex)
        {
            _log?.Warn($"erro em callbacks de cancelamento das ações: {ex.InnerException?.Message ?? ex.Message}");
        }

        if (running.Length > 0)
        {
            var completion = Task.WhenAll(running.Select(r => r.Completion.Task));
            if (!await ScriptRunner.CompletesWithinAsync(completion, timeout).ConfigureAwait(false))
            {
                _log?.Warn(
                    $"ações assíncronas não terminaram em {timeout.TotalSeconds:0.#} s depois de canceladas "
                    + "(respeite o CancellationToken); a versão antiga pode demorar a ser descarregada.");
            }
        }

        lock (_lock)
        {
            _slots.Clear();
        }
    }

    // ------------------------------------------------------------------ execução

    private ActionSlot? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            if (_closed)
            {
                _log?.Debug($"ação '{name}' ignorada: esta versão do projeto está parando.");
                return null;
            }

            if (_slots.TryGetValue(name, out var slot))
            {
                return slot;
            }

            if (!_projectMode)
            {
                throw new KeyNotFoundException(
                    $"Ação '{name}' não encontrada: ações nomeadas só existem no modo projeto (pasta com {ScriptProject.ManifestFileName}).");
            }

            var known = _slots.Count == 0 ? "nenhuma" : string.Join(", ", _slots.Keys.OrderBy(k => k, StringComparer.Ordinal));
            throw new KeyNotFoundException($"Ação '{name}' não encontrada no projeto. Ações: {known}.");
        }
    }

    private void RunSync(ActionSlot slot, ActionArgs args)
    {
        switch (slot.Concurrency)
        {
            case ActionConcurrency.Skip:
                if (!Monitor.TryEnter(slot.SyncGate))
                {
                    _log?.Debug($"ação '{slot.Name}' ignorada (já está rodando; Concurrency = Skip).");
                    return;
                }

                try
                {
                    InvokeSync(slot, args);
                }
                finally
                {
                    Monitor.Exit(slot.SyncGate);
                }

                break;

            case ActionConcurrency.Parallel:
                InvokeSync(slot, args);
                break;

            default:
                lock (slot.SyncGate)
                {
                    InvokeSync(slot, args);
                }

                break;
        }
    }

    private static void InvokeSync(ActionSlot slot, ActionArgs args)
    {
        var component = slot.Component;
        var action = component.SyncAction;
        var ctx = component.Context;
        if (action is null || ctx is null)
        {
            return;
        }

        Interlocked.Increment(ref slot.SyncActive);
        try
        {
            action.Run(ctx, args);
        }
        catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            component.ReportError($"ação '{slot.Name}'", ex);
        }
        finally
        {
            Interlocked.Decrement(ref slot.SyncActive);
        }
    }

    private Task StartAsync(ActionSlot slot, ActionArgs args, CancellationToken callerToken)
    {
        RunningAction run;
        Task? waitFor = null;
        RunningAction[] replaced = [];
        lock (slot.Running)
        {
            if (_closed)
            {
                return Task.CompletedTask;
            }

            if (slot.Concurrency == ActionConcurrency.Skip && slot.Running.Count > 0)
            {
                _log?.Debug($"ação '{slot.Name}' ignorada (já está rodando; Concurrency = Skip).");
                return Task.CompletedTask;
            }

            if (slot.Concurrency == ActionConcurrency.Replace && slot.Running.Count > 0)
            {
                replaced = [.. slot.Running];
            }

            CancellationTokenSource cts;
            try
            {
                cts = callerToken.CanBeCanceled
                    ? CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, callerToken)
                    : CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            }
            catch (ObjectDisposedException)
            {
                return Task.CompletedTask;
            }

            run = new RunningAction(cts);
            slot.Running.Add(run);
            if (slot.Concurrency == ActionConcurrency.Queue)
            {
                // Fila estritamente em ordem: cada execução espera a vez da anterior.
                waitFor = slot.QueueTail;
                slot.QueueTail = run.Turn.Task;
            }
        }

        CancelAll(replaced);
        _ = Task.Run(() => ExecuteAsync(slot, run, args, waitFor));
        return run.Completion.Task;
    }

    private static async Task ExecuteAsync(ActionSlot slot, RunningAction run, ActionArgs args, Task? waitFor)
    {
        var component = slot.Component;
        var token = run.Token;
        try
        {
            if (waitFor is not null)
            {
                await waitFor.WaitAsync(token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();
            var action = component.AsyncAction;
            var ctx = component.Context;
            if (action is not null && ctx is not null)
            {
                await action.RunAsync(ctx, args, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Cancelada (parada, recarga, Cancel ou Replace): não é erro.
        }
        catch (Exception ex)
        {
            component.ReportError($"ação '{slot.Name}'", ex);
        }
        finally
        {
            lock (slot.Running)
            {
                slot.Running.Remove(run);
            }

            run.Dispose();
            run.Completion.TrySetResult();

            // A vez do próximo da fila só chega quando esta execução E a anterior terminaram (uma execução
            // cancelada enquanto esperava não fura a fila).
            if (waitFor is null || waitFor.IsCompleted)
            {
                run.Turn.TrySetResult();
            }
            else
            {
                _ = waitFor.ContinueWith(
                    static (_, state) => ((RunningAction)state!).Turn.TrySetResult(),
                    run,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    private void CancelAll(RunningAction[] running)
    {
        foreach (var r in running)
        {
            try
            {
                r.Cancel();
            }
            catch (AggregateException ex)
            {
                _log?.Warn($"erro em callbacks de cancelamento de ação: {ex.InnerException?.Message ?? ex.Message}");
            }
        }
    }

    private sealed class ActionSlot(
        string name,
        bool isAsync,
        string? description,
        ActionConcurrency concurrency,
        string file,
        ProjectComponent component)
    {
        public int SyncActive;

        public string Name { get; } = name;

        public bool IsAsync { get; } = isAsync;

        public string? Description { get; } = description;

        public ActionConcurrency Concurrency { get; } = concurrency;

        public string File { get; } = file;

        public ProjectComponent Component { get; } = component;

        public object SyncGate { get; } = new();

        /// <summary>Vez da última execução enfileirada (Concurrency = Queue); protegido por <see cref="Running"/>.</summary>
        public Task? QueueTail { get; set; }

        public List<RunningAction> Running { get; } = [];
    }

    private sealed class RunningAction(CancellationTokenSource cts)
    {
        private readonly CancellationTokenSource _cts = cts;
        private int _disposed;

        public CancellationToken Token { get; } = cts.Token;

        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Libera o próximo da fila (Queue).</summary>
        public TaskCompletionSource Turn { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Cancel()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _cts.Dispose();
            }
        }
    }
}
