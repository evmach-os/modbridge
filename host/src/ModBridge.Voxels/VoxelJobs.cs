using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Voxels;

/// <summary>Um trabalho do host que terminou (ou foi cancelado).</summary>
/// <param name="BodyId">Quem fez (id do companheiro; vazio = o jogador).</param>
/// <param name="Action">O nome do trabalho (<c>obtain</c>, <c>gather</c>, <c>tunnel</c>, <c>staircase</c>, <c>goto</c>, <c>come</c>, <c>find</c>...).</param>
/// <param name="Result">O resultado.</param>
/// <param name="Elapsed">Quanto durou.</param>
/// <param name="Cancelled">Foi parado (por outro trabalho, por <see cref="VoxelJobs.Stop"/> ou pelo token).</param>
public sealed record VoxelJobInfo(string BodyId, string Action, WorkResult Result, TimeSpan Elapsed, bool Cancelled);

/// <summary>Andamento de um trabalho do host.</summary>
/// <param name="BodyId">Quem está fazendo.</param>
/// <param name="Action">O nome do trabalho.</param>
/// <param name="Message">A frase (pt-BR).</param>
/// <param name="Fraction">0..1, quando sabe.</param>
public sealed record VoxelJobProgress(string BodyId, string Action, string Message, double? Fraction)
{
    /// <summary><c>"step"</c> (andamento comum) ou <c>"thought"</c> (ele pensou alto: mudou de plano, vai insistir).</summary>
    public string Kind { get; init; } = "step";
}

/// <summary>
/// Trabalhos longos do host (juntar, obter, túnel...) rodando em segundo plano, UM por corpo: começar outro para o
/// mesmo corpo cancela o anterior. É o que as ferramentas da IA e os comandos de chat usam para "começar e avisar no
/// fim" — o mesmo jeito das ações do jogo, só que a decisão é do host. Assine <see cref="Finished"/> (ex.: para guardar
/// na memória de eventos) e <see cref="Progressed"/>.
/// </summary>
public static class VoxelJobs
{
    private static readonly ConditionalWeakTable<GameSession, ConcurrentDictionary<string, Job>> Running = new();

    /// <summary>Um trabalho terminou (sucesso, falha ou cancelado).</summary>
    public static event Action<GameSession, VoxelJobInfo>? Finished;

    /// <summary>Andamento de um trabalho.</summary>
    public static event Action<GameSession, VoxelJobProgress>? Progressed;

    /// <summary>
    /// Começa <paramref name="work"/> para o corpo (companheiro <paramref name="bodyId"/>; vazio = o jogador), cancelando
    /// o trabalho anterior dele. Volta a tarefa do resultado (pode esperar ou não; erro vira <see cref="WorkResult"/> de
    /// falha, nunca exceção).
    /// </summary>
    public static Task<WorkResult> Start(
        GameSession session,
        string bodyId,
        string action,
        Func<VoxelWorker, CancellationToken, Task<WorkResult>> work,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrEmpty(action);
        ArgumentNullException.ThrowIfNull(work);
        bodyId ??= string.Empty;
        var jobs = Running.GetOrCreateValue(session);
        var job = new Job(action, CancellationTokenSource.CreateLinkedTokenSource(ct));
        if (jobs.TryRemove(bodyId, out var previous))
        {
            previous.Cts.Cancel();
        }

        jobs[bodyId] = job;
        job.Task = Task.Run(() => RunAsync(session, bodyId, job, work), CancellationToken.None);
        return job.Task;
    }

    /// <summary>Para o trabalho do corpo (se houver). Verdadeiro se tinha um.</summary>
    public static bool Stop(GameSession session, string bodyId)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (Running.TryGetValue(session, out var jobs) && jobs.TryRemove(bodyId ?? string.Empty, out var job))
        {
            job.Cts.Cancel();
            return true;
        }

        return false;
    }

    /// <summary>O nome do trabalho que o corpo está fazendo (nulo = nenhum).</summary>
    public static string? Current(GameSession session, string bodyId)
    {
        ArgumentNullException.ThrowIfNull(session);
        return Running.TryGetValue(session, out var jobs) && jobs.TryGetValue(bodyId ?? string.Empty, out var job) ? job.Action : null;
    }

    /// <summary>Tipo do evento sintético do fim de um trabalho do host (dado: action, success, reason, message, count, elapsed_ms, cancelled).</summary>
    public const string FinishedEvent = "host.work_finished";

    /// <summary>Tipo do evento sintético de andamento (dado: action, detail, progress).</summary>
    public const string ProgressEvent = "host.work_progress";

    /// <summary>
    /// Assina o fim e o andamento dos trabalhos da sessão como eventos (<see cref="FinishedEvent"/>,
    /// <see cref="ProgressEvent"/>; a origem é o corpo), para entregar aos scripts e à memória da IA como se viessem do
    /// jogo. <paramref name="session"/> devolve a sessão atual (muda quando o jogo reconecta). Descarte para parar.
    /// </summary>
    public static IDisposable Subscribe(Func<GameSession> session, Action<GameEvent> dispatch)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(dispatch);
        Action<GameSession, VoxelJobInfo> onFinished = (s, info) =>
        {
            if (ReferenceEquals(s, session()))
            {
                dispatch(ToEvent(s, info));
            }
        };
        Action<GameSession, VoxelJobProgress> onProgress = (s, p) =>
        {
            if (ReferenceEquals(s, session()))
            {
                dispatch(ToEvent(s, p));
            }
        };
        Finished += onFinished;
        Progressed += onProgress;
        return new Unsubscriber(() =>
        {
            Finished -= onFinished;
            Progressed -= onProgress;
        });
    }

    /// <summary>O fim de um trabalho como evento <see cref="FinishedEvent"/>.</summary>
    public static GameEvent ToEvent(GameSession session, VoxelJobInfo info)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(info);
        var e = NewEvent(session, FinishedEvent, info.BodyId);
        e.Data["action"] = Value.From(info.Action);
        e.Data["success"] = Value.From(info.Result.Success);
        e.Data["message"] = Value.From(info.Result.Message);
        e.Data["count"] = Value.From((long)info.Result.Count);
        e.Data["elapsed_ms"] = Value.From((long)info.Elapsed.TotalMilliseconds);
        e.Data["cancelled"] = Value.From(info.Cancelled);
        if (!string.IsNullOrEmpty(info.Result.Reason))
        {
            e.Data["reason"] = Value.From(info.Result.Reason);
        }

        return new GameEvent(e);
    }

    /// <summary>O andamento como evento <see cref="ProgressEvent"/>.</summary>
    public static GameEvent ToEvent(GameSession session, VoxelJobProgress progress)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(progress);
        var e = NewEvent(session, ProgressEvent, progress.BodyId);
        e.Data["action"] = Value.From(progress.Action);
        e.Data["detail"] = Value.From(progress.Message);
        e.Data["kind"] = Value.From(progress.Kind);
        if (progress.Fraction is { } f && double.IsFinite(f))
        {
            e.Data["progress"] = Value.From(Math.Clamp(f, 0, 1));
        }

        return new GameEvent(e);
    }

    private static Event NewEvent(GameSession session, string type, string bodyId)
    {
        var e = new Event { Type = type, Session = session.Id, TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        if (!string.IsNullOrEmpty(bodyId))
        {
            e.Source = new EntityRef { Game = session.Game, Session = session.Id, Id = bodyId };
        }

        return e;
    }

    /// <summary>
    /// O dono do companheiro (para "volta para mim"): o <c>extra.owner</c> da entidade, senão o jogador local. Nulo se
    /// não achar.
    /// </summary>
    public static async Task<string?> OwnerOfAsync(GameSession session, string companionId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        try
        {
            var me = string.IsNullOrEmpty(companionId) ? null : await session.Companions.TryGetAsync(companionId, ct).ConfigureAwait(false);
            if (me?.Extra is { } extra && extra.TryGetValue("owner", out var owner) && owner.KindCase == Value.KindOneofCase.StringValue
                && owner.StringValue.Length > 0)
            {
                return owner.StringValue;
            }

            if (session.Capabilities.Has(CapabilityNames.PlayerQuery))
            {
                var players = await session.Player.GetPlayersAsync(ct).ConfigureAwait(false);
                return (players.FirstOrDefault(p => p.IsLocal) ?? players.FirstOrDefault())?.Id;
            }
        }
        catch (ModBridgeException)
        {
            // sem dono conhecido
        }

        return null;
    }

    private static async Task<WorkResult> RunAsync(
        GameSession session,
        string bodyId,
        Job job,
        Func<VoxelWorker, CancellationToken, Task<WorkResult>> work)
    {
        var started = Stopwatch.GetTimestamp();
        var ct = job.Cts.Token;
        WorkResult result;
        var cancelled = false;
        var body = string.IsNullOrEmpty(bodyId) ? VoxelBodies.Player(session) : VoxelBodies.Companion(session, bodyId);
        await using (var worker = new VoxelWorker(body))
        {
            worker.Progress = (message, fraction) => Raise(() => Progressed?.Invoke(session, new VoxelJobProgress(bodyId, job.Action, message, fraction)));
            worker.Thought = message => Raise(() => Progressed?.Invoke(session, new VoxelJobProgress(bodyId, job.Action, message, null) { Kind = "thought" }));
            try
            {
                result = await work(worker, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                cancelled = true;
                result = WorkResult.Fail("parei (cancelado)", "interrupted");
                try
                {
                    await body.StopAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // parar é melhor esforço
                }
            }
            catch (ModBridgeException ex)
            {
                result = WorkResult.Fail($"o jogo recusou: {ex.Message}", "error");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = WorkResult.Fail($"erro: {ex.Message}", "error");
            }
        }

        if (Running.TryGetValue(session, out var jobs))
        {
            jobs.TryRemove(new KeyValuePair<string, Job>(bodyId, job));
        }

        job.Cts.Dispose();
        var info = new VoxelJobInfo(bodyId, job.Action, result, Stopwatch.GetElapsedTime(started), cancelled);
        Raise(() => Finished?.Invoke(session, info));
        return result;
    }

    private static void Raise(Action raise)
    {
        try
        {
            raise();
        }
        catch (Exception)
        {
            // assinante com erro não derruba o trabalho
        }
    }

    private sealed class Unsubscriber(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }

    private sealed class Job(string action, CancellationTokenSource cts)
    {
        public string Action { get; } = action;

        public CancellationTokenSource Cts { get; } = cts;

        public Task<WorkResult> Task { get; set; } = System.Threading.Tasks.Task.FromResult(WorkResult.Ok(string.Empty));
    }
}
