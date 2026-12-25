using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Espera um tempo.</summary>
public sealed class WaitBehavior : Behavior
{
    private readonly TimeSpan _duration;

    /// <summary>Cria a espera.</summary>
    public WaitBehavior(TimeSpan duration)
        : base($"Wait({duration.TotalMilliseconds:0} ms)")
    {
        _duration = duration;
    }

    /// <inheritdoc />
    protected override Task<BehaviorStatus> OnTickAsync(ScriptContext ctx) =>
        Task.FromResult(Elapsed >= _duration ? BehaviorStatus.Succeeded : BehaviorStatus.Running);
}

/// <summary>Executa uma ação uma vez (um passo de sequência).</summary>
public sealed class ActionBehavior : Behavior
{
    private readonly Func<ScriptContext, Task> _action;

    /// <summary>Cria a ação.</summary>
    public ActionBehavior(Func<ScriptContext, Task> action, string? name = null)
        : base(name ?? "Do")
    {
        _action = action ?? throw new ArgumentNullException(nameof(action));
    }

    /// <inheritdoc />
    protected override async Task<BehaviorStatus> OnTickAsync(ScriptContext ctx)
    {
        await _action(ctx).ConfigureAwait(false);
        return BehaviorStatus.Succeeded;
    }
}

/// <summary>Espera uma condição ficar verdadeira (checada a cada tick).</summary>
public sealed class WaitUntilBehavior : Behavior
{
    private readonly Func<ScriptContext, Task<bool>> _condition;

    /// <summary>Cria a espera.</summary>
    public WaitUntilBehavior(Func<ScriptContext, Task<bool>> condition, TimeSpan? timeout = null, string? name = null)
        : base(name ?? "WaitUntil")
    {
        _condition = condition ?? throw new ArgumentNullException(nameof(condition));
        Timeout = timeout;
    }

    /// <inheritdoc />
    protected override async Task<BehaviorStatus> OnTickAsync(ScriptContext ctx) =>
        await _condition(ctx).ConfigureAwait(false) ? BehaviorStatus.Succeeded : BehaviorStatus.Running;
}

/// <summary>
/// Roda passos em ordem. Falha no primeiro passo que falhar (a menos que <c>continueOnFailure</c>).
/// Passos que terminam na hora emendam no mesmo tick.
/// </summary>
public sealed class SequenceBehavior : Behavior
{
    private readonly IReadOnlyList<Behavior> _steps;
    private readonly bool _continueOnFailure;
    private int _index;

    /// <summary>Cria a sequência.</summary>
    public SequenceBehavior(IEnumerable<Behavior> steps, bool continueOnFailure = false, string? name = null)
        : base(name ?? "Sequence")
    {
        ArgumentNullException.ThrowIfNull(steps);
        _steps = steps.ToList();
        _continueOnFailure = continueOnFailure;
    }

    /// <summary>Índice do passo atual.</summary>
    public int CurrentIndex => _index;

    /// <summary>Passo atual (nulo se terminou).</summary>
    public Behavior? Current => _index < _steps.Count ? _steps[_index] : null;

    /// <inheritdoc />
    protected override async Task<BehaviorStatus> OnTickAsync(ScriptContext ctx)
    {
        // Limite de passos instantâneos por tick, para nunca prender o tick.
        for (var guard = 0; guard < 32 && _index < _steps.Count; guard++)
        {
            var step = _steps[_index];
            var status = await step.StepAsync(ctx).ConfigureAwait(false);
            switch (status)
            {
                case BehaviorStatus.Running:
                case BehaviorStatus.Pending:
                    return BehaviorStatus.Running;
                case BehaviorStatus.Failed when !_continueOnFailure:
                    return Fail($"passo {_index} ({step.Name}) falhou: {step.FailureReason}");
                case BehaviorStatus.Cancelled when !_continueOnFailure:
                    return Fail($"passo {_index} ({step.Name}) foi cancelado");
                default:
                    _index++;
                    break;
            }
        }

        return _index >= _steps.Count ? BehaviorStatus.Succeeded : BehaviorStatus.Running;
    }

    /// <inheritdoc />
    protected override Task OnEventAsync(ScriptContext ctx, GameEvent e) =>
        Current?.DeliverEventAsync(ctx, e) ?? Task.CompletedTask;

    /// <inheritdoc />
    protected override async Task OnFinishAsync(ScriptContext ctx, BehaviorStatus status)
    {
        if (Current is { IsFinished: false } current)
        {
            await current.StopAsync(ctx).ConfigureAwait(false);
        }
    }
}

/// <summary>Roda vários comportamentos juntos; termina quando todos terminam (falha se algum falhar).</summary>
public sealed class ParallelBehavior : Behavior
{
    private readonly IReadOnlyList<Behavior> _children;

    /// <summary>Cria o grupo.</summary>
    public ParallelBehavior(IEnumerable<Behavior> children, string? name = null)
        : base(name ?? "All")
    {
        ArgumentNullException.ThrowIfNull(children);
        _children = children.ToList();
    }

    /// <inheritdoc />
    protected override async Task<BehaviorStatus> OnTickAsync(ScriptContext ctx)
    {
        var anyRunning = false;
        foreach (var child in _children)
        {
            var status = await child.StepAsync(ctx).ConfigureAwait(false);
            if (status == BehaviorStatus.Failed)
            {
                return Fail($"{child.Name} falhou: {child.FailureReason}");
            }

            anyRunning |= status is BehaviorStatus.Running or BehaviorStatus.Pending;
        }

        return anyRunning ? BehaviorStatus.Running : BehaviorStatus.Succeeded;
    }

    /// <inheritdoc />
    protected override async Task OnEventAsync(ScriptContext ctx, GameEvent e)
    {
        foreach (var child in _children)
        {
            await child.DeliverEventAsync(ctx, e).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    protected override async Task OnFinishAsync(ScriptContext ctx, BehaviorStatus status)
    {
        foreach (var child in _children)
        {
            if (!child.IsFinished)
            {
                await child.StopAsync(ctx).ConfigureAwait(false);
            }
        }
    }
}

/// <summary>Repete um comportamento criado por uma fábrica (para sempre ou N vezes).</summary>
public sealed class RepeatBehavior : Behavior
{
    private readonly Func<Behavior> _factory;
    private readonly int _times;
    private readonly bool _stopOnFailure;
    private Behavior? _current;
    private int _consecutiveFailures;

    /// <summary>Cria a repetição.</summary>
    /// <param name="factory">Cria uma instância nova a cada volta.</param>
    /// <param name="times">Voltas (negativo = para sempre).</param>
    /// <param name="stopOnFailure">Para na primeira falha.</param>
    /// <param name="name">Nome para logs.</param>
    public RepeatBehavior(Func<Behavior> factory, int times = -1, bool stopOnFailure = false, string? name = null)
        : base(name ?? "Repeat")
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _times = times;
        _stopOnFailure = stopOnFailure;
    }

    /// <summary>Voltas completas.</summary>
    public int Iterations { get; private set; }

    /// <inheritdoc />
    protected override async Task<BehaviorStatus> OnTickAsync(ScriptContext ctx)
    {
        if (_times >= 0 && Iterations >= _times)
        {
            return BehaviorStatus.Succeeded;
        }

        _current ??= _factory();
        var status = await _current.StepAsync(ctx).ConfigureAwait(false);
        if (status is BehaviorStatus.Running or BehaviorStatus.Pending)
        {
            return BehaviorStatus.Running;
        }

        var failed = status != BehaviorStatus.Succeeded;
        _current = null;
        Iterations++;
        if (failed)
        {
            _consecutiveFailures++;
            if (_stopOnFailure)
            {
                return Fail($"volta {Iterations} falhou");
            }

            if (_consecutiveFailures >= 10)
            {
                return Fail("10 voltas seguidas falharam");
            }
        }
        else
        {
            _consecutiveFailures = 0;
        }

        return _times >= 0 && Iterations >= _times ? BehaviorStatus.Succeeded : BehaviorStatus.Running;
    }

    /// <inheritdoc />
    protected override Task OnEventAsync(ScriptContext ctx, GameEvent e) =>
        _current?.DeliverEventAsync(ctx, e) ?? Task.CompletedTask;

    /// <inheritdoc />
    protected override async Task OnFinishAsync(ScriptContext ctx, BehaviorStatus status)
    {
        if (_current is { IsFinished: false } current)
        {
            await current.StopAsync(ctx).ConfigureAwait(false);
        }
    }
}
