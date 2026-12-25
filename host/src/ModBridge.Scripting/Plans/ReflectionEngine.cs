using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Memory;

namespace ModBridge.Scripting;

/// <summary>
/// Dependências do nível 4 (montadas pelo <see cref="BrainRunner"/> a partir do contexto e do cérebro; os testes montam à
/// mão). Nada aqui pode segurar o cérebro depois que ele para: o motor é descartado no fim do laço do cérebro.
/// </summary>
internal sealed class ReflectionHost
{
    /// <summary>Os planos do projeto (<c>ctx.Plans</c>).</summary>
    public required IPlans Plans { get; init; }

    /// <summary>O controlador da versão (onde o motor se registra como <see cref="PlanController.Reflector"/>); nulo nos testes.</summary>
    public PlanController? Controller { get; init; }

    /// <summary>O ambiente de IA atual (acompanha a sessão).</summary>
    public required Func<AiEnvironment> Ai { get; init; }

    /// <summary>Log.</summary>
    public required IScriptLog Log { get; init; }

    /// <summary>Nome do cérebro dono da reflexão (log e rastro).</summary>
    public string Brain { get; init; } = string.Empty;

    /// <summary>Perfil de IA (o de <see cref="ReflectionOptions.Profile"/>, senão o do cérebro; nulo = o padrão do projeto).</summary>
    public string? Profile { get; init; }

    /// <summary>O <c>SystemPrompt</c> do cérebro (a personalidade, para a fala).</summary>
    public Func<string> SystemPrompt { get; init; } = static () => string.Empty;

    /// <summary><c>DescribeForReflection</c> do cérebro.</summary>
    public Func<string> Describe { get; init; } = static () => string.Empty;

    /// <summary><c>OnReflectionSaidAsync</c> do cérebro (nulo = a fala só vai para o log).</summary>
    public Func<ReflectionSpeech, CancellationToken, Task>? SayAsync { get; init; }

    /// <summary>A memória <b>global</b> de um personagem (lições); nulo = sem memória.</summary>
    public Func<string, CharacterMemory?> Memory { get; init; } = static _ => null;

    /// <summary>Algum reflexo agindo agora (<c>ctx.Reflexes.IsActive()</c>)?</summary>
    public Func<bool> ReflexActive { get; init; } = static () => false;

    /// <summary>Os reflexos do projeto (<c>ctx.Reflexes.Names</c>).</summary>
    public Func<IReadOnlyList<string>> ReflexNames { get; init; } = static () => [];

    /// <summary>O painel do aprendizado ao vivo (<c>ProjectHost.Learning</c>); nulo = sem revisão dos reflexos.</summary>
    public Func<LearningCenter?> Learning { get; init; } = static () => null;

    /// <summary>Pasta de estado (<c>.state</c>) para <c>planos/reflexoes.jsonl</c>; nula = não grava.</summary>
    public string? StateDirectory { get; init; }

    /// <summary>Ritmo do laço (gatilhos por tempo e luta).</summary>
    public TimeSpan Tick { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Sem nenhum reflexo agindo por tanto tempo = a luta acabou (§9.2: 10 s).</summary>
    public TimeSpan FightCalm { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>O resultado de uma reflexão (para o registro e os testes).</summary>
/// <param name="Verdict">A decisão validada.</param>
/// <param name="Record">
/// O que foi gravado em <c>reflexoes.jsonl</c> (com <paramref name="Settle"/>: o rascunho; o registro de verdade só é
/// gravado quando o runner disser se aplicou).
/// </param>
/// <param name="Settle">Pensar enquanto age, falha de passo: o runner chama depois de aplicar (ou descartar); nulo nos outros casos.</param>
internal sealed record ReflectionOutcome(ReflectionVerdict Verdict, ReflectionRecord Record, Action<bool, string?>? Settle = null);

/// <summary>Como uma reflexão termina: quem aplica a decisão e quando ela é dita e gravada.</summary>
internal enum ReflectionApply
{
    /// <summary>O motor aplica agora (gatilhos por tempo e luta), se o plano ainda estiver onde estava.</summary>
    Now,

    /// <summary>Falha no modo antigo: o runner aplica em seguida; fala e grava já.</summary>
    Runner,

    /// <summary>Falha pensando enquanto age: o runner aplica quando puder; fala e grava só quando ele avisar.</summary>
    Deferred,
}

/// <summary>
/// O nível 4 "Refletir" (NIVEL-4-E-PLANOS §9.2) de um cérebro com <c>Reflection</c>: assina <c>ctx.Plans.Changed</c> e
/// reflete <see cref="ReflectionOptions.AfterOrder"/> depois de um plano com pedido, com um passo parado
/// (<see cref="ReflectionOptions.StallAfter"/>), a cada <see cref="ReflectionOptions.LongTaskEvery"/> numa tarefa longa e
/// depois de cada luta (que também revisa os reflexos: sugestões de pesos, §9.3); um passo que falhou chega por
/// <see cref="IPlanReflector.OnFailedAsync"/> (a decisão volta para o runner aplicar). Nenhum gatilho para o passo: a IA
/// pensa em segundo plano e a decisão só é aplicada se o plano ainda estiver onde estava quando ela começou (decisão
/// velha = descartada, sem fala). Nunca duas reflexões ao mesmo tempo por agente; respeita
/// <see cref="ReflectionOptions.MinInterval"/>; sem IA (motor fechado, modelo carregando) não reflete. Cada reflexão vai
/// para <c>.state/planos/reflexoes.jsonl</c>; a <c>licao</c> vira memória global do personagem; a <c>fala</c> chega ao
/// projeto por <c>OnReflectionSaidAsync</c> do cérebro. A CONVERSA vem antes (<see cref="ReflectionOptions.YieldToConversation"/>):
/// com o cérebro conversando (<see cref="Conversation"/>, avisado pelo <see cref="BrainRunner"/>), a reflexão em curso
/// larga o motor e é refeita depois, e nenhuma nova começa.
/// </summary>
internal sealed class ReflectionEngine : IPlanReflector, IAsyncDisposable
{
    /// <summary>Linhas de andamento guardadas por agente (vão para o pedido).</summary>
    public const int MaxRecent = 20;

    /// <summary>Quanto um passo que falhou espera outra reflexão do mesmo agente terminar.</summary>
    private static readonly TimeSpan FailedWaitLimit = TimeSpan.FromSeconds(30);

    /// <summary>Teto da fala no jogo (o projeto fala; passou, segue sem esperar).</summary>
    private static readonly TimeSpan SpeechLimit = TimeSpan.FromSeconds(15);

    /// <summary>Uma conversa sem aviso de fim vence sozinha depois disto (a reflexão nunca fica presa).</summary>
    private static readonly TimeSpan ConversationCap = TimeSpan.FromMinutes(2);

    /// <summary>Quantas vezes uma reflexão cede a vez à conversa antes de desistir (a da falha e a forçada).</summary>
    private const int MaxYields = 5;

    private readonly ReflectionOptions _options;
    private readonly ReflectionHost _host;
    private readonly object _lock = new();
    private readonly Dictionary<string, AgentState> _agents = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Task> _background = [];
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private bool _started;
    private bool _closed;
    private bool _inFight;
    private DateTimeOffset _fightStart;
    private long _lastActive;
    private int _reviewing;
    private bool _conversing;
    private long _conversingSince;
    private TaskCompletionSource _calm = NewCalm(done: true);

    public ReflectionEngine(ReflectionOptions options, ReflectionHost host)
    {
        _options = options;
        _host = host;
    }

    /// <summary>Os planos acompanhados.</summary>
    internal IPlans Plans => _host.Plans;

    /// <summary>O controlador da versão (para soltar o <see cref="PlanController.Reflector"/>).</summary>
    internal PlanController? Controller => _host.Controller;

    /// <inheritdoc />
    public bool ThinkWhileActing => _options.ThinkWhileActing;

    /// <summary>
    /// O cérebro começou (<paramref name="active"/>) ou terminou uma conversa — um ciclo disparado por evento de
    /// <c>WakeOn</c>, como o chat. Com <see cref="ReflectionOptions.YieldToConversation"/>: ao começar, a reflexão em
    /// curso de cada agente é cancelada (o pedido no motor também) e volta depois; até o fim, nenhuma nova começa. Sem
    /// aviso de fim, a conversa vence sozinha em 2 min.
    /// </summary>
    internal void Conversation(bool active)
    {
        if (!_options.YieldToConversation)
        {
            return;
        }

        List<CancellationTokenSource> thinking = [];
        TaskCompletionSource? calm = null;
        lock (_lock)
        {
            if (active)
            {
                if (!_conversing)
                {
                    _conversing = true;
                    _calm = NewCalm(done: false);
                }

                _conversingSince = Stopwatch.GetTimestamp();
                thinking.AddRange(_agents.Values.Select(a => a.Thinking).OfType<CancellationTokenSource>());
            }
            else if (_conversing)
            {
                _conversing = false;
                calm = _calm;
            }
        }

        calm?.TrySetResult();
        foreach (var cts in thinking)
        {
            TryCancel(cts);
        }

        if (thinking.Count > 0)
        {
            _host.Log.Debug("refletir: a conversa chegou; a reflexão em curso larga o motor e volta depois dela.");
        }
    }

    /// <summary>Assina os eventos dos planos e começa o laço dos gatilhos por tempo.</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_started || _closed)
            {
                return;
            }

            _started = true;
        }

        _host.Plans.Changed += OnPlanChanged;
        foreach (var run in SafeActiveRuns())
        {
            Track(run, Stopwatch.GetTimestamp());
        }

        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Task[] pending;
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            pending = [.. _background];
        }

        _host.Plans.Changed -= OnPlanChanged;
        try
        {
            _cts.Cancel();
        }
        catch (AggregateException)
        {
        }

        Task[] all = _loop is null ? pending : [.. pending, _loop];
        if (all.Length > 0)
        {
            try
            {
                await Task.WhenAll(all).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                // A reflexão em curso larga sozinha (token cancelado); não segura a parada.
            }
            catch (Exception ex)
            {
                _host.Log.Debug($"refletir: erro ao parar ({ex.Message}).");
            }
        }
    }

    // ------------------------------------------------------------------ falha (IPlanReflector)

    /// <inheritdoc />
    public async Task<ReflectionDecision?> OnFailedAsync(PlanRun run, PlanStepRecord failed, CancellationToken ct)
    {
        if (IsClosed || !Reflectable(run))
        {
            return null;
        }

        var state = Agent(run.Agent);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        var token = linked.Token;
        try
        {
            if (!await state.Gate.WaitAsync(FailedWaitLimit, token).ConfigureAwait(false))
            {
                _host.Log.Debug($"refletir: '{run.Agent}' ainda refletindo; a falha de '{failed.StepId}' segue sem o nível 4.");
                return null;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }

        try
        {
            var detail = $"{failed.StepId} ({failed.Skill}) falhou" + (string.IsNullOrWhiteSpace(failed.Reason) ? string.Empty : ": " + failed.Reason);
            var mode = _options.ThinkWhileActing ? ReflectionApply.Deferred : ReflectionApply.Runner;
            if (mode == ReflectionApply.Deferred)
            {
                detail += "; enquanto você pensa, ele já está tentando esse passo de novo (seguir ou reforcar = deixar tentando)";
            }

            for (var attempt = 0; ; attempt++)
            {
                var wait = RemainingInterval(state);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, token).ConfigureAwait(false);
                }

                await WaitCalmAsync(token).ConfigureAwait(false); // a conversa vem antes
                try
                {
                    var outcome = await ReflectAsync(state, run, ReflectionTriggers.Failed, detail, mode, token).ConfigureAwait(false);
                    return outcome is null ? null : ToDecision(outcome.Verdict, run) with { Settle = outcome.Settle };
                }
                catch (ConversationYieldException) when (attempt < MaxYields)
                {
                    _host.Log.Debug($"refletir: '{run.Agent}': a conversa veio primeiro; a reflexão sobre '{failed.StepId}' volta depois dela.");
                }
            }
        }
        catch (ConversationYieldException)
        {
            return null; // cedeu a vez vezes demais: o runner segue sozinho
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            // Nunca derruba o runner: sem decisão = o padrão dele (o plano falha).
            _host.Log.Warn($"refletir: a reflexão sobre a falha de '{failed.StepId}' falhou: {ex.Message}");
            return null;
        }
        finally
        {
            Touch(state);
            state.Gate.Release();
        }
    }

    // ------------------------------------------------------------------ eventos dos planos

    private void OnPlanChanged(PlanEvent e)
    {
        try
        {
            var now = Stopwatch.GetTimestamp();
            var state = Agent(e.Agent);
            lock (_lock)
            {
                if (e.Kind == PlanEventKind.Started || !ReferenceEquals(state.Run, e.Run))
                {
                    // Evento atrasado de um plano que já acabou (o novo cancelou o velho): ignora.
                    if (e.Kind == PlanEventKind.Finished
                        || (e.Kind != PlanEventKind.Started && e.Run.Status is not (PlanStatus.Running or PlanStatus.WaitingAnswer)))
                    {
                        return;
                    }

                    Reset(state, e.Run, now, started: e.Kind == PlanEventKind.Started);
                }

                switch (e.Kind)
                {
                    case PlanEventKind.StepStarted:
                    case PlanEventKind.StepProgress:
                    case PlanEventKind.StepSkipped:
                    case PlanEventKind.StepSucceeded:
                    case PlanEventKind.Revised:
                    case PlanEventKind.Adjusted:
                    case PlanEventKind.WaitingAnswer:
                    case PlanEventKind.Answered:
                        state.LastActivity = now;
                        state.StallReported = false;
                        state.StallSignal = false;
                        break;
                    case PlanEventKind.Stalled:
                        state.StallSignal = true;
                        break;
                    case PlanEventKind.Finished:
                        state.Run = null;
                        state.AfterOrderDue = 0;
                        state.FightPending = false;
                        break;
                }

                if (Describe(e) is { } line)
                {
                    state.Recent.Enqueue(DateTimeOffset.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + line);
                    while (state.Recent.Count > MaxRecent)
                    {
                        state.Recent.Dequeue();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // Roda na thread do plano: nunca derruba o runner.
            _host.Log.Debug($"refletir: evento de plano ignorado ({ex.Message}).");
        }
    }

    private void Track(PlanRun run, long now)
    {
        var state = Agent(run.Agent);
        lock (_lock)
        {
            if (!ReferenceEquals(state.Run, run))
            {
                Reset(state, run, now, started: false);
            }
        }
    }

    /// <summary>Um plano novo para o agente. Precisa de <see cref="_lock"/>.</summary>
    private void Reset(AgentState state, PlanRun run, long now, bool started)
    {
        state.Run = run;
        state.RunStarted = now;
        state.LastActivity = now;
        state.StallReported = false;
        state.StallSignal = false;
        state.FightPending = false;
        state.Recent.Clear();
        state.AfterOrderDue = started && !string.IsNullOrWhiteSpace(run.Order)
            ? now + Ticks(_options.AfterOrder)
            : 0;
    }

    private static string? Describe(PlanEvent e)
    {
        var step = e.Step?.Id ?? e.Record?.StepId;
        return e.Kind switch
        {
            PlanEventKind.Started => $"plano começou: {e.Run.Plan.Goal}",
            PlanEventKind.StepStarted => $"passo começou: {step} ({e.Step?.Skill})",
            PlanEventKind.StepProgress => $"andamento de {step}: {e.Detail}" + (e.Progress is { } p ? $" ({p:P0})" : string.Empty),
            PlanEventKind.StepSkipped => $"passo pulado: {step}",
            PlanEventKind.StepSucceeded => $"passo deu certo: {step}" + (e.Record?.Alternative is { } alt ? $" (alternativa {alt})" : string.Empty),
            PlanEventKind.StepFailed => $"passo falhou: {step}" + (string.IsNullOrWhiteSpace(e.Record?.Reason ?? e.Detail) ? string.Empty : " — " + (e.Record?.Reason ?? e.Detail)),
            PlanEventKind.Stalled => $"parado: {step}" + (string.IsNullOrWhiteSpace(e.Detail) ? string.Empty : " — " + e.Detail),
            PlanEventKind.Revised => "plano revisado" + (string.IsNullOrWhiteSpace(e.Detail) ? string.Empty : ": " + e.Detail),
            PlanEventKind.Adjusted => $"passo ajustado: {step}" + (string.IsNullOrWhiteSpace(e.Detail) ? string.Empty : " — " + e.Detail),
            PlanEventKind.WaitingAnswer => $"perguntou ao dono: {e.Detail}",
            PlanEventKind.Answered => $"o dono respondeu: {e.Detail}",
            _ => null,
        };
    }

    // ------------------------------------------------------------------ laço (tempo e luta)

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_host.Tick, ct).ConfigureAwait(false);
                CheckFight();
                CheckAgents();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _host.Log.Debug($"refletir: erro no laço ({ex.Message}).");
            }
        }
    }

    private void CheckAgents()
    {
        var now = Stopwatch.GetTimestamp();
        List<(AgentState State, PlanRun Run, string Trigger, string? Detail)> due = [];
        lock (_lock)
        {
            foreach (var state in _agents.Values)
            {
                if (Due(state, now) is { } trigger)
                {
                    due.Add((state, state.Run!, trigger.Trigger, trigger.Detail));
                }
            }
        }

        foreach (var (state, run, trigger, detail) in due)
        {
            if (!state.Gate.Wait(0))
            {
                continue;
            }

            lock (_lock)
            {
                // Consome o gatilho (o próximo só depois de outra mudança ou de outro intervalo).
                switch (trigger)
                {
                    case ReflectionTriggers.Stalled:
                        state.StallReported = true;
                        break;
                    case ReflectionTriggers.AfterFight:
                        state.FightPending = false;
                        break;
                    case ReflectionTriggers.AfterOrder:
                        state.AfterOrderDue = 0;
                        break;
                }
            }

            Background(RunTriggerAsync(state, run, trigger, detail));
        }
    }

    /// <summary>O gatilho vencido do agente (o mais importante), ou nulo. Precisa de <see cref="_lock"/>.</summary>
    private (string Trigger, string? Detail)? Due(AgentState state, long now)
    {
        var run = state.Run;
        if (run is null || run.Status != PlanStatus.Running || !Reflectable(run) || state.Gate.CurrentCount == 0 || ConversingLocked())
        {
            return null; // ... e com o cérebro conversando, nenhuma reflexão nova (YieldToConversation)
        }

        if (state.LastReflection != 0 && Stopwatch.GetElapsedTime(state.LastReflection, now) < _options.MinInterval)
        {
            return null;
        }

        var idle = Stopwatch.GetElapsedTime(state.LastActivity, now);
        if (!state.StallReported && _options.StallAfter > TimeSpan.Zero && idle >= _options.StallAfter && run.CurrentStep is { } step)
        {
            return (ReflectionTriggers.Stalled,
                $"o passo {step.Id} está sem andamento há {(int)idle.TotalSeconds} s"
                + (state.StallSignal ? " (o runner avisou \"parado\")" : string.Empty)
                + (run.LastDetail is { Length: > 0 } last ? $"; último andamento: {last}" : string.Empty));
        }

        if (state.FightPending)
        {
            return (ReflectionTriggers.AfterFight, "o personagem acabou de lutar");
        }

        if (state.AfterOrderDue != 0 && now >= state.AfterOrderDue)
        {
            return (ReflectionTriggers.AfterOrder, $"o pedido foi aceito há {(int)_options.AfterOrder.TotalSeconds} s");
        }

        if (_options.LongTaskEvery > TimeSpan.Zero)
        {
            var since = Math.Max(state.RunStarted, state.LastReflection);
            if (Stopwatch.GetElapsedTime(since, now) >= _options.LongTaskEvery)
            {
                return (ReflectionTriggers.Periodic, $"o plano roda há {(int)Stopwatch.GetElapsedTime(state.RunStarted, now).TotalSeconds} s");
            }
        }

        return null;
    }

    private async Task RunTriggerAsync(AgentState state, PlanRun run, string trigger, string? detail)
    {
        var yielded = false;
        try
        {
            await ReflectAsync(state, run, trigger, detail, ReflectionApply.Now, _cts.Token).ConfigureAwait(false);
        }
        catch (ConversationYieldException)
        {
            yielded = true;
            Requeue(state, run, trigger);
            _host.Log.Debug($"refletir: '{run.Agent}': a conversa veio primeiro; a reflexão ({trigger}) volta depois dela.");
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"refletir: a reflexão de '{run.Agent}' ({trigger}) falhou: {ex.Message}");
        }
        finally
        {
            if (!yielded)
            {
                Touch(state); // a que cedeu a vez não conta para o intervalo mínimo
            }

            state.Gate.Release();
        }
    }

    /// <summary>A reflexão cedeu a vez à conversa: o gatilho volta a valer e vence de novo quando a conversa terminar.</summary>
    private void Requeue(AgentState state, PlanRun run, string trigger)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(state.Run, run))
            {
                return;
            }

            switch (trigger)
            {
                case ReflectionTriggers.Stalled:
                    state.StallReported = false;
                    break;
                case ReflectionTriggers.AfterFight:
                    state.FightPending = true;
                    break;
                case ReflectionTriggers.AfterOrder:
                    state.AfterOrderDue = Stopwatch.GetTimestamp();
                    break;
                // periódico: a última reflexão não mudou, então ele já está vencido de novo
            }
        }
    }

    /// <summary>Luta: um reflexo agiu e já são <see cref="ReflectionHost.FightCalm"/> sem nenhum agindo.</summary>
    private void CheckFight()
    {
        if (!_options.AfterFight)
        {
            return;
        }

        bool active;
        try
        {
            active = _host.ReflexActive();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        DateTimeOffset since;
        lock (_lock)
        {
            if (active)
            {
                if (!_inFight)
                {
                    _inFight = true;
                    // As decisões são gravadas um pouco antes de o reflexo "agir": uma folga.
                    _fightStart = DateTimeOffset.UtcNow.AddSeconds(-3);
                }

                _lastActive = now;
                return;
            }

            if (!_inFight || Stopwatch.GetElapsedTime(_lastActive, now) < _host.FightCalm)
            {
                return;
            }

            _inFight = false;
            since = _fightStart;
            foreach (var state in _agents.Values)
            {
                if (state.Run is { Status: PlanStatus.Running } run && Reflectable(run))
                {
                    state.FightPending = true;
                }
            }
        }

        _host.Log.Debug("refletir: a luta acabou; revisando os reflexos.");
        if (Interlocked.CompareExchange(ref _reviewing, 1, 0) == 0)
        {
            Background(ReviewReflexesAsync(since));
        }
    }

    /// <summary>§9.3: revisão das decisões da luta → até 3 sugestões pendentes (nada é aplicado).</summary>
    internal async Task<IReadOnlyList<LearningSuggestionInfo>> ReviewReflexesAsync(DateTimeOffset since)
    {
        try
        {
            if (_host.Learning() is not { } center)
            {
                return [];
            }

            var reviewer = new LearningSuggestionReviewer(_host.Ai, _host.Profile, _host.Log);
            return await reviewer.ReviewAsync(center, _host.ReflexNames(), since, _cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            return [];
        }
        catch (Exception ex)
        {
            _host.Log.Debug($"refletir: a revisão dos reflexos falhou ({ex.Message}).");
            return [];
        }
        finally
        {
            Volatile.Write(ref _reviewing, 0);
        }
    }

    // ------------------------------------------------------------------ uma reflexão

    /// <summary>
    /// Reflete agora sobre o plano do agente (sem esperar gatilho; respeita "uma por vez por agente"). Para os testes e
    /// para quem quiser forçar. Nulo = não refletiu (sem IA, plano parado ou outra reflexão em curso).
    /// </summary>
    internal async Task<ReflectionOutcome?> ReflectNowAsync(PlanRun run, string trigger = ReflectionTriggers.Periodic, string? detail = null, CancellationToken ct = default)
    {
        var state = Agent(run.Agent);
        if (!await state.Gate.WaitAsync(FailedWaitLimit, ct).ConfigureAwait(false))
        {
            return null;
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
            for (var attempt = 0; ; attempt++)
            {
                await WaitCalmAsync(linked.Token).ConfigureAwait(false); // a conversa vem antes
                try
                {
                    return await ReflectAsync(state, run, trigger, detail, ReflectionApply.Now, linked.Token).ConfigureAwait(false);
                }
                catch (ConversationYieldException) when (attempt < MaxYields)
                {
                    _host.Log.Debug($"refletir: '{run.Agent}': a conversa veio primeiro; a reflexão ({trigger}) volta depois dela.");
                }
            }
        }
        catch (ConversationYieldException)
        {
            return null;
        }
        finally
        {
            Touch(state);
            state.Gate.Release();
        }
    }

    /// <summary>
    /// Pergunta à IA, valida, aplica (<see cref="ReflectionApply.Now"/>; na falha quem aplica é o runner), grava a lição e
    /// o registro e fala. Nulo = não refletiu (sem IA ou o plano já não está rodando). Chame com o portão do agente.
    /// </summary>
    private async Task<ReflectionOutcome?> ReflectAsync(AgentState state, PlanRun run, string trigger, string? detail, ReflectionApply mode, CancellationToken ct)
    {
        if (!Reflectable(run) || run.Status is not (PlanStatus.Running or PlanStatus.WaitingAnswer) && trigger != ReflectionTriggers.Failed)
        {
            return null;
        }

        var env = _host.Ai();
        if (await ReflectionAi.NotReadyAsync(env, _host.Profile, ct).ConfigureAwait(false) is { } why)
        {
            _host.Log.Debug($"refletir: '{run.Agent}' não refletiu ({trigger}): {why}.");
            return null;
        }

        var character = string.IsNullOrWhiteSpace(_options.Character) ? run.Agent : _options.Character.Trim();
        var memory = SafeMemory(character);

        // Onde o plano está agora: a decisão só vale se ele ainda estiver aqui quando ela chegar (a IA pode demorar).
        var at = run.Cursor;
        var snapshot = Snapshot(state, run, at, trigger, detail, memory);
        var started = Stopwatch.GetTimestamp();
        AiResult? result = null;
        ReflectionVerdict verdict;

        // O pedido ao motor pode ser cancelado por uma conversa (YieldToConversation): aí a reflexão é refeita depois.
        using var yieldCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_lock)
        {
            state.Thinking = yieldCts;
            if (ConversingLocked())
            {
                yieldCts.Cancel(); // a conversa chegou antes de o pedido sair: nem manda
            }
        }

        try
        {
            var request = env.For(_host.Profile, "refletir:" + run.Agent).Request();
            var brainSystem = SafeText(_host.SystemPrompt, "SystemPrompt");
            if (!string.IsNullOrWhiteSpace(brainSystem))
            {
                request = request.AppendSystem(brainSystem);
            }

            request = request.AppendSystem(ReflectionPrompt.SystemText);
            foreach (var (label, text) in ReflectionPrompt.Blocks(snapshot))
            {
                request = request.WithContext(label, text);
            }

            result = await request
                .Prompt(ReflectionPrompt.Question)
                .InConversation("refletir:" + run.Agent)
                .Tag("refletir")
                .SendJsonAsync(ReflectionPrompt.Schema(snapshot.Skills), yieldCts.Token)
                .ConfigureAwait(false);
            verdict = ReflectionPrompt.Parse(result.Text, snapshot);
        }
        catch (Exception ex) when (yieldCts.IsCancellationRequested && !ct.IsCancellationRequested && ex is OperationCanceledException or AiException)
        {
            throw new ConversationYieldException();
        }
        catch (AiException ex) when (ex.InnerException is JsonException)
        {
            verdict = ReflectionVerdict.Follow(string.Empty, "resposta inválida: " + ex.Message);
        }
        catch (AiException ex)
        {
            _host.Log.Debug($"refletir: '{run.Agent}' não refletiu ({trigger}): {ex.Message}");
            return null;
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(state.Thinking, yieldCts))
                {
                    state.Thinking = null;
                }
            }
        }

        var ms = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (verdict.Note is { } note)
        {
            _host.Log.Debug($"refletir: '{run.Agent}': {note}.");
        }

        // A lição vale de qualquer jeito (mesmo que a decisão chegue velha).
        string? lesson = null;
        if (verdict.Lesson is { Length: > 0 } candidate && memory is not null)
        {
            try
            {
                lesson = ReflectionLessons.Add(memory, candidate)?.Text;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException)
            {
                _host.Log.Debug($"refletir: não deu para gravar a lição ({ex.Message}).");
            }
        }

        var metrics = result?.Metrics;

        // Fala (só o que foi aplicado), grava e conta no log.
        ReflectionRecord Finish(bool applied, string? error)
        {
            var said = applied && verdict.Said is { Length: > 0 } text ? text : null;
            if (said is not null && verdict.Verdict != ReflectionVerdicts.Ask && !IsClosed)
            {
                // A pergunta não passa por aqui: o plano entra em WaitingAnswer e o projeto fala no evento (vale também
                // para a pergunta que o runner aplica depois de uma falha). Assim nada é dito duas vezes.
                Speak(new ReflectionSpeech(run.Agent, said, verdict.Verdict, verdict.Reason, run.RunId, run.Plan.Goal, trigger));
            }

            var record = new ReflectionRecord(
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                run.Agent,
                run.RunId,
                run.Plan.Goal,
                trigger,
                verdict.Verdict,
                verdict.Reason,
                said,
                lesson,
                applied,
                !verdict.Invalid,
                verdict.Note,
                error,
                ms,
                result is null ? null : ReflectionAi.Tokens(result),
                metrics?.PromptTokens,
                metrics?.GeneratedTokens,
                result?.Profile,
                result?.Model,
                result is { TraceId: > 0 } traced ? traced.TraceId : null,
                verdict.Original);
            Save(record);
            _host.Log.Info(
                $"refletir: {run.Agent} ({trigger}) → {verdict.Verdict}"
                + (string.IsNullOrWhiteSpace(verdict.Reason) ? string.Empty : ": " + ReflectionAi.Shorten(verdict.Reason, 160))
                + (error is null ? string.Empty : $" [não aplicado: {error}]"));
            return record;
        }

        switch (mode)
        {
            case ReflectionApply.Now:
                var (applied, error) = Apply(run, verdict, at);
                return new ReflectionOutcome(verdict, Finish(applied, error));

            case ReflectionApply.Runner:
                // Falha no modo antigo: o runner aplica logo em seguida (seguir = o plano falha; o resto muda algo).
                return new ReflectionOutcome(verdict, Finish(verdict.Verdict != ReflectionVerdicts.Continue, null));

            default:
                // Pensando enquanto age: o runner aplica quando a decisão chegar, se ainda valer; só então fala e grava.
                var settled = 0;
                void Settle(bool ok, string? why)
                {
                    if (Interlocked.Exchange(ref settled, 1) == 0)
                    {
                        Finish(ok, why);
                    }
                }

                var draft = new ReflectionRecord(
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), run.Agent, run.RunId, run.Plan.Goal, trigger, verdict.Verdict,
                    verdict.Reason, null, lesson, false, !verdict.Invalid, verdict.Note, null, ms, null, null, null, result?.Profile,
                    result?.Model, null, verdict.Original);
                return new ReflectionOutcome(verdict, draft, Settle);
        }
    }

    // ------------------------------------------------------------------ PlanRun: ler e aplicar

    /// <summary>O plano como vai para a IA (o de <paramref name="at"/>: o mesmo que a decisão vai conferir).</summary>
    private ReflectionSnapshot Snapshot(AgentState state, PlanRun run, PlanCursor at, string trigger, string? detail, CharacterMemory? memory)
    {
        var plan = at.Plan;
        var current = at.Index;
        var history = run.History;
        var steps = new List<ReflectionStepView>();
        var open = new List<string>();
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            var step = plan.Steps[i];
            var record = history.LastOrDefault(r => r.Index == i && string.Equals(r.StepId, step.Id, StringComparison.Ordinal));
            string status;
            string? info = null;
            if (i < current)
            {
                status = record?.Status switch
                {
                    PlanStepStatus.Skipped => "pulado",
                    PlanStepStatus.Failed => "falhou",
                    PlanStepStatus.Cancelled => "interrompido",
                    _ => "feito",
                };
                info = record is null ? null : StepInfo(record);
            }
            else if (i == current)
            {
                status = run.Status == PlanStatus.WaitingAnswer ? "esperando resposta" : trigger == ReflectionTriggers.Failed ? "falhou agora" : "agora";
                open.Add(step.Id);
                info = record is null ? null : StepInfo(record);
            }
            else
            {
                status = "falta";
                open.Add(step.Id);
            }

            steps.Add(new ReflectionStepView(step.Id, step.Skill, step.Description, status, ArgsText(step.Args), info));
        }

        string[] recent;
        lock (_lock)
        {
            recent = [.. state.Recent];
        }

        return new ReflectionSnapshot
        {
            Agent = run.Agent,
            RunId = run.RunId,
            Goal = plan.Goal,
            Recipe = plan.Recipe,
            Order = run.Order,
            OrderFrom = run.OrderFrom,
            Said = run.Said,
            Status = PlanJson.StatusName(run.Status),
            Elapsed = DateTimeOffset.UtcNow - run.StartedAt,
            Steps = steps,
            OpenSteps = open,
            History = history.Select(r => $"{r.StepId} ({r.Skill}): {StepInfo(r)}").ToList(),
            Revisions = run.Revisions
                .Select(r => r.Verdict + (string.IsNullOrWhiteSpace(r.Reason) ? string.Empty : ": " + r.Reason)
                             + (string.IsNullOrWhiteSpace(r.Said) ? string.Empty : $" (disse \"{r.Said}\")"))
                .ToList(),
            Recent = recent,
            Description = SafeText(_host.Describe, "DescribeForReflection"),
            Skills = SafeSkills(),
            Lessons = memory is null ? [] : SafeLessons(memory),
            Trigger = trigger,
            TriggerDetail = detail,
        };
    }

    /// <summary>
    /// Aplica a decisão no plano (fora da falha), só se ele ainda estiver em <paramref name="at"/> (onde estava quando a IA
    /// começou a pensar): replanejar, desistir e perguntar exigem o mesmo plano e o mesmo passo; ajustar, o mesmo plano
    /// com o passo ajustado ainda por fazer. Senão a decisão é velha e fica de fora (sem fala). Devolve se mudou algo e o
    /// erro, se houve.
    /// </summary>
    private (bool Applied, string? Error) Apply(PlanRun run, ReflectionVerdict v, PlanCursor at)
    {
        try
        {
            string? error;
            switch (v.Verdict)
            {
                case ReflectionVerdicts.Adjust when v.AdjustStep is { } step && v.AdjustArgs is { } args:
                    error = run.AdjustAt(step, args, v.Reason, v.Said, at, sameStep: false);
                    break;
                case ReflectionVerdicts.Replan when v.PlanSteps is { Count: > 0 }:
                    error = run.ReviseAt(NewPlan(run, v), v.Reason, v.Said, at);
                    break;
                case ReflectionVerdicts.GiveUp:
                    error = run.CancelAt("desistiu: " + (string.IsNullOrWhiteSpace(v.Reason) ? "nível 4" : v.Reason), at);
                    break;
                case ReflectionVerdicts.Ask:
                    // WaitingAnswer: quem fala a pergunta no jogo é o projeto, no evento PlanEventKind.WaitingAnswer.
                    var question = v.Said ?? ReflectionPrompt.DefaultSpeech(v.Verdict, v.Reason, run.Plan.Goal);
                    error = run.AskAt(question, v.Reason, v.PlanSteps is { Count: > 0 } ? NewPlan(run, v) : null, at);
                    break;
                default:
                    // seguir e reforçar (fora da falha): nada muda.
                    return (false, null);
            }

            return (error is null, error);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            // O plano terminou ou mudou enquanto a IA pensava.
            return (false, ex.Message);
        }
    }

    /// <summary>A decisão para o runner aplicar (passo que falhou).</summary>
    private static ReflectionDecision ToDecision(ReflectionVerdict v, PlanRun run) => v.Verdict switch
    {
        ReflectionVerdicts.Adjust => new ReflectionDecision(v.Verdict, v.Reason, v.Said, v.AdjustStep, v.AdjustArgs),
        ReflectionVerdicts.Replan => new ReflectionDecision(v.Verdict, v.Reason, v.Said, Plan: NewPlan(run, v)),
        ReflectionVerdicts.Ask => new ReflectionDecision(v.Verdict, v.Reason, v.Said, Plan: v.PlanSteps is { Count: > 0 } ? NewPlan(run, v) : null),
        ReflectionVerdicts.GiveUp => new ReflectionDecision(v.Verdict, v.Reason, v.Said),
        ReflectionVerdicts.Reinforce => new ReflectionDecision(v.Verdict, v.Reason),
        _ => new ReflectionDecision(ReflectionVerdicts.Continue, v.Reason),
    };

    /// <summary>Os passos propostos como plano (origem <c>reflexao</c>; o objetivo é o do plano, salvo na pergunta).</summary>
    private static Plan NewPlan(PlanRun run, ReflectionVerdict v) => new(
        run.Plan.Id,
        v.Verdict == ReflectionVerdicts.Ask && !string.IsNullOrWhiteSpace(v.PlanGoal) ? v.PlanGoal : run.Plan.Goal,
        (v.PlanSteps ?? []).Select(s => new PlanStep(s.Id, s.Skill, s.Args, s.Description, s.SkipIf, s.DoneWhen)).ToList(),
        PlanOrigins.Reflection,
        run.Plan.Recipe);

    private static bool Reflectable(PlanRun run) => run.Options.Reflect;

    private static string StepInfo(PlanStepRecord r)
    {
        var status = r.Status switch
        {
            PlanStepStatus.Succeeded => "feito",
            PlanStepStatus.Skipped => "pulado",
            PlanStepStatus.Failed => "falhou",
            _ => "interrompido",
        };
        return status + $" em {Math.Max(0, (int)r.Duration.TotalSeconds)} s"
               + (r.Alternative is { } alt ? $", alternativa {alt}" : string.Empty)
               + (string.IsNullOrWhiteSpace(r.Reason) ? string.Empty : " — " + ReflectionAi.Shorten(r.Reason, 200))
               + (string.IsNullOrWhiteSpace(r.Detail) ? string.Empty : $" (último andamento: {ReflectionAi.Shorten(r.Detail, 120)})");
    }

    private static string ArgsText(IReadOnlyDictionary<string, object?>? args)
    {
        if (args is null || args.Count == 0)
        {
            return "{}";
        }

        try
        {
            return JsonSerializer.Serialize(PlanJson.Args(args), PlanJson.Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return "{" + string.Join(", ", args.Select(kv => kv.Key + ": " + PlanJson.Text(kv.Value))) + "}";
        }
    }

    // ------------------------------------------------------------------ fala, registro, ajudantes

    /// <summary>A fala vai ao projeto (<c>OnReflectionSaidAsync</c>) em segundo plano; sem ele, só o log.</summary>
    private void Speak(ReflectionSpeech speech)
    {
        if (_host.SayAsync is not { } say)
        {
            _host.Log.Info($"refletir: {speech.Agent} diria: \"{speech.Text}\" (sobrescreva OnReflectionSaidAsync no cérebro para falar no jogo).");
            return;
        }

        Background(SpeakAsync(say, speech));
    }

    private async Task SpeakAsync(Func<ReflectionSpeech, CancellationToken, Task> say, ReflectionSpeech speech)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        timeout.CancelAfter(SpeechLimit);
        try
        {
            await (say(speech, timeout.Token) ?? Task.CompletedTask).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"refletir: OnReflectionSaidAsync falhou: {ex.Message}");
        }
    }

    private void Save(ReflectionRecord record)
    {
        if (_host.StateDirectory is not { } dir)
        {
            return;
        }

        try
        {
            ReflectionLog.Append(dir, record);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _host.Log.Debug($"refletir: não deu para gravar {ReflectionLog.FileName} ({ex.Message}).");
        }
    }

    private void Background(Task task)
    {
        if (task.IsCompleted)
        {
            return;
        }

        lock (_lock)
        {
            _background.Add(task);
        }

        _ = task.ContinueWith(
            t =>
            {
                lock (_lock)
                {
                    _background.Remove(t);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private AgentState Agent(string agent)
    {
        var key = string.IsNullOrWhiteSpace(agent) ? "?" : agent.Trim();
        lock (_lock)
        {
            if (!_agents.TryGetValue(key, out var state))
            {
                state = new AgentState();
                _agents[key] = state;
            }

            return state;
        }
    }

    private void Touch(AgentState state)
    {
        lock (_lock)
        {
            state.LastReflection = Stopwatch.GetTimestamp();
        }
    }

    private TimeSpan RemainingInterval(AgentState state)
    {
        lock (_lock)
        {
            if (state.LastReflection == 0)
            {
                return TimeSpan.Zero;
            }

            var left = _options.MinInterval - Stopwatch.GetElapsedTime(state.LastReflection);
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    private bool IsClosed
    {
        get
        {
            lock (_lock)
            {
                return _closed;
            }
        }
    }

    private IReadOnlyList<PlanRun> SafeActiveRuns()
    {
        try
        {
            return _host.Plans.ActiveRuns;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return [];
        }
    }

    private IReadOnlyList<ReflectionSkill> SafeSkills()
    {
        try
        {
            return _host.Plans.Skills.Select(s => new ReflectionSkill(s.Name, s.Description)).ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return [];
        }
    }

    private CharacterMemory? SafeMemory(string character)
    {
        try
        {
            return _host.Memory(character);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _host.Log.Debug($"refletir: sem a memória de '{character}' ({ex.Message}).");
            return null;
        }
    }

    private IReadOnlyList<string> SafeLessons(CharacterMemory memory)
    {
        try
        {
            return ReflectionLessons.List(memory, 10);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return [];
        }
    }

    /// <summary>Código do cérebro (SystemPrompt, DescribeForReflection): erro vira texto vazio + log.</summary>
    private string SafeText(Func<string> read, string what)
    {
        try
        {
            return read() ?? string.Empty;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _host.Log.Warn($"refletir: {what} do cérebro '{_host.Brain}' falhou: {ex.Message}");
            return string.Empty;
        }
    }

    private static long Ticks(TimeSpan span) => (long)(Math.Max(0, span.TotalSeconds) * Stopwatch.Frequency);

    /// <summary>O cérebro está conversando (e o aviso não venceu)? Precisa de <see cref="_lock"/>.</summary>
    private bool ConversingLocked()
    {
        if (!_conversing)
        {
            return false;
        }

        if (Stopwatch.GetElapsedTime(_conversingSince) < ConversationCap)
        {
            return true;
        }

        _conversing = false; // sem aviso de fim: vence sozinha
        _calm.TrySetResult();
        return false;
    }

    /// <summary>Espera a conversa do cérebro terminar (na hora, se não há conversa).</summary>
    private async Task WaitCalmAsync(CancellationToken ct)
    {
        while (true)
        {
            Task calm;
            TimeSpan left;
            lock (_lock)
            {
                if (!ConversingLocked())
                {
                    return;
                }

                calm = _calm.Task;
                left = ConversationCap - Stopwatch.GetElapsedTime(_conversingSince);
            }

            try
            {
                await calm.WaitAsync(left > TimeSpan.FromMilliseconds(1) ? left : TimeSpan.FromMilliseconds(1), ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // A conversa passou do teto: o laço confere de novo (e ela vence).
            }
        }
    }

    private static TaskCompletionSource NewCalm(bool done)
    {
        var calm = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (done)
        {
            calm.TrySetResult();
        }

        return calm;
    }

    private static void TryCancel(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>A reflexão largou o motor porque o cérebro começou a conversar (é refeita depois).</summary>
    private sealed class ConversationYieldException : Exception
    {
        public ConversationYieldException()
            : base("a reflexão cedeu a vez à conversa")
        {
        }
    }

    /// <summary>O que o motor sabe de um agente (mutável só sob <see cref="_lock"/>, salvo o portão).</summary>
    private sealed class AgentState
    {
        /// <summary>Uma reflexão por vez por agente.</summary>
        public SemaphoreSlim Gate { get; } = new(1, 1);

        /// <summary>O pedido ao motor em curso (cancelado quando o cérebro começa a conversar); nulo = nenhum.</summary>
        public CancellationTokenSource? Thinking { get; set; }

        public PlanRun? Run { get; set; }

        public long RunStarted { get; set; }

        public long LastActivity { get; set; }

        /// <summary>Fim da última reflexão (0 = nunca).</summary>
        public long LastReflection { get; set; }

        /// <summary>Quando conferir o pedido (0 = não há).</summary>
        public long AfterOrderDue { get; set; }

        /// <summary>Já refletiu sobre este "parado" (volta a falso com andamento).</summary>
        public bool StallReported { get; set; }

        /// <summary>O runner avisou "parado".</summary>
        public bool StallSignal { get; set; }

        /// <summary>Uma luta acabou com o plano rodando.</summary>
        public bool FightPending { get; set; }

        public Queue<string> Recent { get; } = new();
    }
}
