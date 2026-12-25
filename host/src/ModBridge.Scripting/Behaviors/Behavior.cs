using System.Diagnostics;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Situação de um comportamento.</summary>
public enum BehaviorStatus
{
    /// <summary>Criado, ainda não começou.</summary>
    Pending = 0,

    /// <summary>Rodando (ticks em andamento).</summary>
    Running = 1,

    /// <summary>Terminou com sucesso.</summary>
    Succeeded = 2,

    /// <summary>Terminou com falha (ver <see cref="Behavior.FailureReason"/>).</summary>
    Failed = 3,

    /// <summary>Cancelado.</summary>
    Cancelled = 4,
}

/// <summary>
/// Comportamento reutilizável executado por ticks (ir até, patrulhar, seguir, reagir a som, esperar,
/// sequência...). Rode com <c>ctx.Commands.Run(...)</c>. Cada instância roda uma vez só.
/// Para criar o seu, herde e implemente <see cref="OnTickAsync"/>.
/// </summary>
public abstract class Behavior
{
    private readonly TaskCompletionSource<BehaviorStatus> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private volatile bool _cancelRequested;
    private long _startedAt;
    private int _consecutiveErrors;

    /// <summary>Cria o comportamento.</summary>
    protected Behavior(string name)
    {
        Name = string.IsNullOrWhiteSpace(name) ? GetType().Name : name;
    }

    /// <summary>Nome para logs.</summary>
    public string Name { get; }

    /// <summary>Situação atual.</summary>
    public BehaviorStatus Status { get; private set; } = BehaviorStatus.Pending;

    /// <summary>Terminou (sucesso, falha ou cancelado)?</summary>
    public bool IsFinished => Status is BehaviorStatus.Succeeded or BehaviorStatus.Failed or BehaviorStatus.Cancelled;

    /// <summary>Cancelamento pedido e ainda não processado?</summary>
    public bool IsCancelRequested => _cancelRequested;

    /// <summary>Motivo da falha, quando houver.</summary>
    public string? FailureReason { get; protected set; }

    /// <summary>Tempo máximo (nulo = sem limite). Estourou: termina com <see cref="BehaviorStatus.Failed"/>.</summary>
    public TimeSpan? Timeout { get; set; }

    /// <summary>
    /// Erros transitórios do bridge (timeout, indisponível...) seguidos tolerados antes de falhar.
    /// </summary>
    public int MaxConsecutiveErrors { get; set; } = 20;

    /// <summary>Tempo desde o início (zero se não começou).</summary>
    public TimeSpan Elapsed => _startedAt == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(_startedAt);

    /// <summary>Completa quando o comportamento termina.</summary>
    public Task<BehaviorStatus> Completion => _completion.Task;

    /// <summary>Pede o cancelamento (processado no próximo tick; a limpeza roda em <see cref="OnFinishAsync"/>).</summary>
    public void Cancel() => _cancelRequested = true;

    /// <summary>
    /// Avança um tick: começa se ainda não começou, roda <see cref="OnTickAsync"/> e termina se for o caso.
    /// Chamado pelo agendador (<see cref="CommandLibrary"/>) e por comportamentos compostos.
    /// </summary>
    public async Task<BehaviorStatus> StepAsync(ScriptContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (IsFinished)
        {
            return Status;
        }

        if (_cancelRequested || ctx.CancellationToken.IsCancellationRequested)
        {
            await FinishAsync(ctx, BehaviorStatus.Cancelled).ConfigureAwait(false);
            return Status;
        }

        BehaviorStatus result;
        try
        {
            if (Status == BehaviorStatus.Pending)
            {
                Status = BehaviorStatus.Running;
                _startedAt = Stopwatch.GetTimestamp();
                await OnStartAsync(ctx).ConfigureAwait(false);
            }

            if (Timeout is { } limit && Elapsed > limit)
            {
                FailureReason = $"tempo esgotado ({limit.TotalSeconds:0.#} s)";
                result = BehaviorStatus.Failed;
            }
            else
            {
                result = await OnTickAsync(ctx).ConfigureAwait(false);
                _consecutiveErrors = 0;
            }
        }
        catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
        {
            result = BehaviorStatus.Cancelled;
        }
        catch (CapabilityMissingException ex)
        {
            FailureReason = ex.Message;
            ctx.Log.Warn($"{Name}: {ex.Message}");
            result = BehaviorStatus.Failed;
        }
        catch (ModBridgeNotFoundException ex)
        {
            FailureReason = ex.Message;
            ctx.Log.Warn($"{Name}: {ex.Message}");
            result = BehaviorStatus.Failed;
        }
        catch (ModBridgeInvalidArgumentException ex)
        {
            FailureReason = ex.Message;
            ctx.Log.Warn($"{Name}: argumento inválido: {ex.Message}");
            result = BehaviorStatus.Failed;
        }
        catch (ModBridgeException ex)
        {
            _consecutiveErrors++;
            if (_consecutiveErrors >= MaxConsecutiveErrors)
            {
                FailureReason = $"{_consecutiveErrors} erros seguidos; último: {ex.Message}";
                ctx.Log.Warn($"{Name}: {FailureReason}");
                result = BehaviorStatus.Failed;
            }
            else
            {
                ctx.Log.Debug($"{Name}: erro transitório ({ex.GetType().Name}): {ex.Message}");
                result = BehaviorStatus.Running;
            }
        }
        catch (Exception ex)
        {
            FailureReason = ex.Message;
            ctx.ReportError($"comportamento {Name}", ex);
            result = BehaviorStatus.Failed;
        }

        if (result is not BehaviorStatus.Running and not BehaviorStatus.Pending)
        {
            await FinishAsync(ctx, result).ConfigureAwait(false);
        }

        return Status;
    }

    /// <summary>Entrega um evento ao comportamento (só enquanto roda).</summary>
    public async Task DeliverEventAsync(ScriptContext ctx, GameEvent e)
    {
        if (Status != BehaviorStatus.Running || _cancelRequested)
        {
            return;
        }

        try
        {
            await OnEventAsync(ctx, e).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
        {
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"{Name}: erro ao tratar {e.Type}: {ex.Message}");
        }
        catch (Exception ex)
        {
            ctx.ReportError($"comportamento {Name} (evento {e.Type})", ex);
        }
    }

    /// <summary>Para já: se estiver rodando, termina como cancelado (rodando a limpeza).</summary>
    public async Task StopAsync(ScriptContext ctx)
    {
        _cancelRequested = true;
        if (!IsFinished)
        {
            await FinishAsync(ctx, BehaviorStatus.Cancelled).ConfigureAwait(false);
        }
    }

    /// <summary>Chamado no primeiro tick.</summary>
    protected virtual Task OnStartAsync(ScriptContext ctx) => Task.CompletedTask;

    /// <summary>
    /// Um tick. Devolva <see cref="BehaviorStatus.Running"/> para continuar, ou
    /// <see cref="BehaviorStatus.Succeeded"/>/<see cref="BehaviorStatus.Failed"/> para terminar.
    /// </summary>
    protected abstract Task<BehaviorStatus> OnTickAsync(ScriptContext ctx);

    /// <summary>Evento da sessão enquanto o comportamento roda.</summary>
    protected virtual Task OnEventAsync(ScriptContext ctx, GameEvent e) => Task.CompletedTask;

    /// <summary>Limpeza ao terminar (só se tiver começado). Ex.: parar o movimento.</summary>
    protected virtual Task OnFinishAsync(ScriptContext ctx, BehaviorStatus status) => Task.CompletedTask;

    /// <summary>Atalho para falhar com motivo: <c>return Fail("alvo sumiu");</c>.</summary>
    protected BehaviorStatus Fail(string reason)
    {
        FailureReason = reason;
        return BehaviorStatus.Failed;
    }

    /// <summary>
    /// Token para limpeza: não herda o cancelamento do script (a limpeza precisa rodar mesmo parando),
    /// mas expira em poucos segundos.
    /// </summary>
    protected static CancellationTokenSource CleanupTokenSource() => new(TimeSpan.FromSeconds(2));

    /// <inheritdoc />
    public override string ToString() => $"{Name} ({Status})";

    private async Task FinishAsync(ScriptContext ctx, BehaviorStatus status)
    {
        var started = Status != BehaviorStatus.Pending;
        Status = status;
        if (started)
        {
            try
            {
                await OnFinishAsync(ctx, status).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException)
            {
                ctx.Log.Debug($"{Name}: limpeza falhou: {ex.Message}");
            }
            catch (Exception ex)
            {
                ctx.ReportError($"comportamento {Name} (limpeza)", ex);
            }
        }

        if (status == BehaviorStatus.Failed && FailureReason is not null)
        {
            ctx.Log.Debug($"{Name} falhou: {FailureReason}");
        }

        _completion.TrySetResult(status);
    }
}
