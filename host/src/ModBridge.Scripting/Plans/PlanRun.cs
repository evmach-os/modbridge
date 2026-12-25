using System.Diagnostics;
using System.Text.Json;

namespace ModBridge.Scripting;

/// <summary>
/// Uma execução de plano (NIVEL-4-E-PLANOS §9.1): roda os passos em ordem — <see cref="PlanStep.SkipIf"/> pula; a
/// habilidade roda com prazo; <see cref="PlanStep.DoneWhen"/> confere; falhou → as alternativas, em ordem; todas falharam
/// → o nível 4 (<see cref="IPlanReflector"/>, se ligado) decide antes de desistir. Pensando enquanto age (o padrão), o
/// runner não espera a decisão parado: tenta o passo de novo enquanto a IA pensa e troca quando a decisão chega (se ela
/// mudar algo e ainda valer). Sem andamento por 15 s = <see cref="PlanEventKind.Stalled"/> (não cancela).
/// <see cref="Revise"/>, <see cref="Adjust"/>, <see cref="Ask"/> e <see cref="Cancel"/> valem de qualquer thread. Criada
/// por <see cref="IPlans.Start"/>.
/// </summary>
public sealed class PlanRun
{
    /// <summary>Prazo de um passo sem <see cref="PlanStep.Timeout"/>.</summary>
    public static readonly TimeSpan DefaultStepTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Sem andamento nem fim por este tempo = "parado" (<see cref="PlanEventKind.Stalled"/>).</summary>
    public static readonly TimeSpan DefaultStallAfter = TimeSpan.FromSeconds(15);

    private readonly object _lock = new();
    private readonly PlanController _controller;
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<PlanStatus> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<PlanStepRecord> _history = [];
    private readonly List<PlanRevision> _revisions = [];
    private Plan _plan;
    private int _index;
    private PlanStatus _status = PlanStatus.Running;
    private bool _finished;
    private string? _endReason;
    private string? _cancelReason;
    private DateTimeOffset? _endedAt;
    private CancellationTokenSource? _stepCts;
    private int _epoch;
    private string? _lastInterruption;
    private PendingQuestion? _question;
    private PlanStep? _currentStep;
    private DateTimeOffset? _stepStartedAt;
    private long _lastReport;
    private bool _stallRaised;
    private string? _detail;
    private double? _progress;
    private DateTimeOffset? _progressAt;
    private LateReflection? _late;
    private string? _forcedEnd;

    internal PlanRun(PlanController controller, string agent, Plan plan, PlanStartOptions options)
    {
        _controller = controller;
        _plan = plan;
        Agent = agent;
        Options = options;
        RunId = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        StartedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>Id da execução (único; chave do <c>plans/cancel</c>).</summary>
    public string RunId { get; }

    /// <summary>Agente (ex.: <c>parceiro</c>, <c>jogador</c>).</summary>
    public string Agent { get; }

    /// <summary>O plano atual (muda na revisão: os passos já feitos ficam, os que faltavam são trocados).</summary>
    public Plan Plan
    {
        get
        {
            lock (_lock)
            {
                return _plan;
            }
        }
    }

    /// <summary>Índice do passo atual em <see cref="Plan"/> (o número de passos, no fim).</summary>
    public int CurrentIndex
    {
        get
        {
            lock (_lock)
            {
                return _index;
            }
        }
    }

    /// <summary>Estado: rodando, esperando resposta, deu certo, falhou ou cancelado.</summary>
    public PlanStatus Status
    {
        get
        {
            lock (_lock)
            {
                return _status;
            }
        }
    }

    /// <summary>Terminou (deu certo, falhou ou cancelado)?</summary>
    public bool IsFinished
    {
        get
        {
            lock (_lock)
            {
                return _finished;
            }
        }
    }

    /// <summary>As opções do início (pedido, de quem, o que foi dito, nível 4 ligado).</summary>
    public PlanStartOptions Options { get; }

    /// <summary>O pedido original (texto), se veio.</summary>
    public string? Order => Options.Order;

    /// <summary>De quem veio o pedido.</summary>
    public string? OrderFrom => Options.OrderFrom;

    /// <summary>O que foi respondido ao aceitar o pedido.</summary>
    public string? Said => Options.Said;

    /// <summary>Quando começou (UTC).</summary>
    public DateTimeOffset StartedAt { get; }

    /// <summary>Quando terminou (UTC; nulo rodando).</summary>
    public DateTimeOffset? EndedAt
    {
        get
        {
            lock (_lock)
            {
                return _endedAt;
            }
        }
    }

    /// <summary>Motivo do fim (falha ou cancelamento); nulo rodando ou quando deu certo.</summary>
    public string? EndReason
    {
        get
        {
            lock (_lock)
            {
                return _endReason;
            }
        }
    }

    /// <summary>Pergunta pendente (em <see cref="PlanStatus.WaitingAnswer"/>), ou nulo.</summary>
    public string? Question
    {
        get
        {
            lock (_lock)
            {
                return _question?.Question;
            }
        }
    }

    /// <summary>O passo (ou a alternativa) rodando agora, ou nulo.</summary>
    public PlanStep? CurrentStep
    {
        get
        {
            lock (_lock)
            {
                return _currentStep;
            }
        }
    }

    /// <summary>Último andamento informado pela habilidade do passo atual (<see cref="ISkillContext.Report"/>).</summary>
    public string? LastDetail
    {
        get
        {
            lock (_lock)
            {
                return _detail;
            }
        }
    }

    /// <summary>Último andamento de 0 a 1 do passo atual, se veio.</summary>
    public double? LastProgress
    {
        get
        {
            lock (_lock)
            {
                return _progress;
            }
        }
    }

    /// <summary>Quando veio o último andamento (UTC).</summary>
    public DateTimeOffset? LastProgressAt
    {
        get
        {
            lock (_lock)
            {
                return _progressAt;
            }
        }
    }

    /// <summary>Passos feitos: estado, tempo, motivo, alternativa usada (cópia).</summary>
    public IReadOnlyList<PlanStepRecord> History
    {
        get
        {
            lock (_lock)
            {
                return _history.ToArray();
            }
        }
    }

    /// <summary>O que mudou no plano e por quê (nível 4, respostas) (cópia).</summary>
    public IReadOnlyList<PlanRevision> Revisions
    {
        get
        {
            lock (_lock)
            {
                return _revisions.ToArray();
            }
        }
    }

    /// <summary>Termina com o estado final (nunca falha nem é cancelada).</summary>
    public Task<PlanStatus> Completion => _completion.Task;

    /// <summary>
    /// Troca os passos que faltam (a partir do atual, inclusive) pelos de <paramref name="newPlan"/>; os feitos e o
    /// histórico ficam. Um passo rodando é interrompido (o token dele é cancelado) e o plano segue pelos passos novos.
    /// Objetivo vazio no plano novo = mantém o atual. Plano já terminado = nada.
    /// </summary>
    /// <param name="newPlan">Os passos novos (e o objetivo).</param>
    /// <param name="reason">Por quê (vai para <see cref="Revisions"/>).</param>
    /// <param name="said">O que foi dito ao jogador, se algo.</param>
    public void Revise(Plan newPlan, string reason, string? said) => ReviseCore(newPlan, reason, said, null);

    /// <summary>
    /// <see cref="Revise"/> só se o plano ainda estiver em <paramref name="at"/> (o mesmo plano e o mesmo passo atual):
    /// para uma decisão do nível 4 que pode ter ficado velha enquanto a IA pensava. Nulo = revisou; senão, por que não.
    /// </summary>
    internal string? ReviseAt(Plan newPlan, string reason, string? said, PlanCursor at) =>
        ReviseCore(newPlan, reason, said, () => StaleLocked(at, sameStep: true));

    /// <summary>
    /// Onde o plano está agora (para descartar depois uma decisão velha: <see cref="ReviseAt"/>, <see cref="AdjustAt"/>,
    /// <see cref="AskAt"/>, <see cref="CancelAt"/>).
    /// </summary>
    internal PlanCursor Cursor
    {
        get
        {
            lock (_lock)
            {
                return new PlanCursor(_plan, _index);
            }
        }
    }

    private string? ReviseCore(Plan newPlan, string reason, string? said, Func<string?>? stale)
    {
        ArgumentNullException.ThrowIfNull(newPlan);
        var why = Clean(reason, "revisão");
        CancellationTokenSource? running;
        Plan current;
        lock (_lock)
        {
            if (_finished)
            {
                _controller.Log.Debug($"plano '{_plan.Goal}' ({Agent}): revisão ignorada (já terminou).");
                return "o plano já terminou";
            }

            if (stale?.Invoke() is { } old)
            {
                return old;
            }

            var kept = _plan.Steps.Take(_index).ToList();
            var normalized = _controller.Normalize(newPlan, PlanOrigins.Reflection, kept.SelectMany(AllIds), _plan.Goal);
            current = normalized with
            {
                Id = string.IsNullOrWhiteSpace(newPlan.Id) ? _plan.Id : normalized.Id,
                Steps = [.. kept, .. normalized.Steps],
            };
            _plan = current;
            _epoch++;
            _lastInterruption = $"{PlanRevisionKinds.Replan}: {why}";
            _revisions.Add(new PlanRevision(DateTimeOffset.UtcNow, PlanRevisionKinds.Replan, why, CleanOptional(said), Plan: current));
            running = _stepCts;
        }

        TryCancel(running);
        _controller.Log.Info($"plano '{current.Goal}' ({Agent}) revisado: {why} ({current.Steps.Count} passo(s)).");
        Raise(PlanEventKind.Revised, detail: why);
        return null;
    }

    /// <summary>
    /// Muda os argumentos de um passo que ainda falta (ou de uma alternativa dele): os novos são juntados aos atuais (mesmo
    /// nome = troca). Se for o passo rodando agora, ele é interrompido e roda de novo com os argumentos novos — salvo se o
    /// ajuste não mudar nada (os mesmos argumentos): aí o passo segue como está.
    /// </summary>
    /// <exception cref="ArgumentException">O passo não está entre os que faltam.</exception>
    public void Adjust(string stepId, IReadOnlyDictionary<string, object?> args, string reason, string? said) =>
        AdjustCore(stepId, args, reason, said, null);

    /// <summary>
    /// <see cref="Adjust"/> só se o plano não mudou desde <paramref name="at"/> (com <paramref name="sameStep"/>, também
    /// o passo atual tem de ser o mesmo). Nulo = ajustou; senão, por que não.
    /// </summary>
    /// <exception cref="ArgumentException">O passo não está entre os que faltam.</exception>
    internal string? AdjustAt(string stepId, IReadOnlyDictionary<string, object?> args, string reason, string? said, PlanCursor at, bool sameStep) =>
        AdjustCore(stepId, args, reason, said, () => StaleLocked(at, sameStep));

    private string? AdjustCore(string stepId, IReadOnlyDictionary<string, object?> args, string reason, string? said, Func<string?>? stale)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stepId);
        ArgumentNullException.ThrowIfNull(args);
        var id = stepId.Trim();
        var why = Clean(reason, "ajuste");
        CancellationTokenSource? running = null;
        string goal;
        var same = false;
        lock (_lock)
        {
            if (_finished)
            {
                _controller.Log.Debug($"plano '{_plan.Goal}' ({Agent}): ajuste ignorado (já terminou).");
                return "o plano já terminou";
            }

            if (stale?.Invoke() is { } old)
            {
                return old;
            }

            var steps = _plan.Steps.ToList();
            var found = -1;
            for (var i = _index; i < steps.Count && found < 0; i++)
            {
                if (TryAdjust(steps[i], id, args, out var adjusted))
                {
                    same = SameStep(steps[i], adjusted);
                    steps[i] = adjusted;
                    found = i;
                }
            }

            if (found < 0)
            {
                throw new ArgumentException($"Passo '{id}' não está entre os que faltam no plano '{_plan.Goal}'.", nameof(stepId));
            }

            // Os mesmos argumentos = nada muda: o plano (e o passo rodando) fica como está.
            if (!same)
            {
                _plan = _plan with { Steps = steps };
                if (found == _index)
                {
                    _epoch++;
                    _lastInterruption = $"{PlanRevisionKinds.Adjust}: {why}";
                    running = _stepCts;
                }
            }

            _revisions.Add(new PlanRevision(DateTimeOffset.UtcNow, PlanRevisionKinds.Adjust, why, CleanOptional(said), id, Copy(args)));
            goal = _plan.Goal;
        }

        TryCancel(running);
        _controller.Log.Info(same
            ? $"plano '{goal}' ({Agent}): ajuste de '{id}' igual ao que já está ({why}); o passo segue como está."
            : $"plano '{goal}' ({Agent}): passo '{id}' ajustado: {why}.");
        Raise(PlanEventKind.Adjusted, detail: why);
        return null;
    }

    /// <summary>Cancela o plano (o passo rodando recebe o cancelamento; a habilidade manda o jogo parar).</summary>
    public void Cancel(string reason)
    {
        lock (_lock)
        {
            if (_finished)
            {
                return;
            }

            _cancelReason ??= Clean(reason, "cancelado");
        }

        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary><see cref="Cancel"/> só se o plano ainda estiver em <paramref name="at"/>. Nulo = cancelou; senão, por que não.</summary>
    internal string? CancelAt(string reason, PlanCursor at)
    {
        lock (_lock)
        {
            if (StaleLocked(at, sameStep: true) is { } old)
            {
                return old;
            }

            _cancelReason ??= Clean(reason, "cancelado");
        }

        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        return null;
    }

    /// <summary>
    /// Responde a pergunta pendente (<see cref="PlanStatus.WaitingAnswer"/>). Sim = aplica a proposta (se veio) e segue;
    /// não = depois de uma falha, o plano falha; numa pergunta feita com o passo andando, segue como estava. Uma pergunta
    /// sobre uma falha feita enquanto ele tentava o passo de novo (pensar enquanto age) só muda algo se ainda for o mesmo
    /// passo: se a nova tentativa já deu certo, a resposta não mexe no plano.
    /// </summary>
    /// <returns>Falso se não havia pergunta.</returns>
    public bool Answer(bool yes)
    {
        PendingQuestion? question;
        lock (_lock)
        {
            question = _question;
            if (question is null || _finished)
            {
                return false;
            }

            _question = null;
            if (_status == PlanStatus.WaitingAnswer)
            {
                _status = PlanStatus.Running;
            }

            _revisions.Add(new PlanRevision(DateTimeOffset.UtcNow, PlanRevisionKinds.Answer, yes ? "sim" : "não", Said: question.Question));
        }

        if (yes && question.Proposal is { } proposal)
        {
            if (question.At is { } at)
            {
                if (ReviseCore(proposal, $"resposta sim: {question.Reason}", null, () => StaleLocked(at, sameStep: true)) is { } old)
                {
                    _controller.Log.Info($"plano '{Plan.Goal}' ({Agent}): a proposta da pergunta ficou velha ({old}); segue como está.");
                }
            }
            else
            {
                Revise(proposal, $"resposta sim: {question.Reason}", null);
            }
        }
        else if (!yes && question.EndOnNo is { } end && question.At is { } failedAt)
        {
            // Pergunta sobre uma falha feita com a nova tentativa rodando: "não" = o plano falha, se ainda é o mesmo passo.
            if (EndWhileActing(end, null, () => StaleLocked(failedAt, sameStep: true)) is { } old)
            {
                _controller.Log.Info($"plano '{Plan.Goal}' ({Agent}): a pergunta ficou velha ({old}); segue como está.");
            }
        }

        _controller.Log.Info($"plano '{Plan.Goal}' ({Agent}): resposta {(yes ? "sim" : "não")} para \"{question.Question}\".");
        Raise(PlanEventKind.Answered, detail: yes ? "sim" : "não");
        question.Answer.TrySetResult(yes);
        return true;
    }

    /// <summary>
    /// Pergunta ao dono (o plano fica em <see cref="PlanStatus.WaitingAnswer"/>; quem fala a pergunta no jogo é o projeto, no
    /// evento <see cref="PlanEventKind.WaitingAnswer"/>). O passo rodando continua; o próximo só começa depois da
    /// resposta (<see cref="Answer"/>). Sim com <paramref name="proposal"/> = <see cref="Revise"/> com ela.
    /// </summary>
    /// <returns>Falso se o plano terminou ou já há uma pergunta pendente.</returns>
    public bool Ask(string question, string reason, Plan? proposal = null) =>
        TrySetQuestion(new PendingQuestion(Clean(question, "posso continuar?"), Clean(reason, "pergunta"), proposal, FromFailure: false)) is null;

    /// <summary><see cref="Ask"/> só se o plano ainda estiver em <paramref name="at"/>. Nulo = perguntou; senão, por que não.</summary>
    internal string? AskAt(string question, string reason, Plan? proposal, PlanCursor at) =>
        TrySetQuestion(
            new PendingQuestion(Clean(question, "posso continuar?"), Clean(reason, "pergunta"), proposal, FromFailure: false),
            () => StaleLocked(at, sameStep: true));

    /// <inheritdoc />
    public override string ToString() => $"{Agent}: {Plan.Goal} ({Status}, passo {CurrentIndex + 1}/{Plan.Steps.Count})";

    // ------------------------------------------------------------------ interno (PlanController, Studio)

    /// <summary>Começa o laço (depois que o plano anterior do agente parar, até <see cref="PlanRunnerOptions.ReplaceWait"/>).</summary>
    internal void Begin(PlanRun? previous) => _ = Task.Run(() => RunAsync(previous));

    /// <summary>Foto para o Studio e para o histórico em disco.</summary>
    internal PlanRunInfo Snapshot()
    {
        lock (_lock)
        {
            var history = _history.Select(r => PlanJson.ToInfo(r)).ToList();
            if (!_finished && _stepStartedAt is { } started && _index < _plan.Steps.Count)
            {
                var step = _plan.Steps[_index];
                var alternative = _currentStep is { } running && !ReferenceEquals(running, step) ? running.Id : null;
                history.Add(new PlanStepRecordInfo(
                    _index,
                    step.Id,
                    step.Skill,
                    step.Description,
                    "running",
                    PlanJson.Ms(started),
                    null,
                    (long)Math.Max(0, (DateTimeOffset.UtcNow - started).TotalMilliseconds),
                    null,
                    alternative,
                    _detail,
                    _progress));
            }

            return new PlanRunInfo(
                Agent,
                RunId,
                PlanJson.ToInfo(_plan),
                _index,
                PlanJson.StatusName(_status),
                Order,
                OrderFrom,
                Said,
                history,
                _revisions.Select(r => PlanJson.ToInfo(r)).ToList(),
                PlanJson.Ms(StartedAt),
                _endedAt?.ToUnixTimeMilliseconds(),
                _endReason,
                _question?.Question,
                Options.Reflect);
        }
    }

    /// <summary>Andamento vindo de <see cref="ISkillContext.Report"/>.</summary>
    private void OnReport(PlanStep step, string? detail, double? progress)
    {
        var clean = detail?.Trim() ?? string.Empty;
        double? value = progress is { } p && double.IsFinite(p) ? p : null;
        lock (_lock)
        {
            if (_finished)
            {
                return;
            }

            _lastReport = Stopwatch.GetTimestamp();
            _stallRaised = false;
            _detail = clean;
            _progress = value;
            _progressAt = DateTimeOffset.UtcNow;
        }

        Raise(PlanEventKind.StepProgress, step, detail: clean, progress: value);
    }

    // ------------------------------------------------------------------ o laço

    private async Task RunAsync(PlanRun? previous)
    {
        PlanStatus status;
        string? reason;
        try
        {
            if (previous is not null)
            {
                await WaitQuietlyAsync(previous.Completion, _controller.Options.ReplaceWait).ConfigureAwait(false);
                previous = null;
            }

            Raise(PlanEventKind.Started, detail: Plan.Goal);
            (status, reason) = await LoopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (_cts.IsCancellationRequested)
            {
                status = PlanStatus.Cancelled;
                reason = null;
            }
            else
            {
                _controller.Log.Error($"plano '{Plan.Goal}' ({Agent}): erro interno do runner: {ex.Message}", ex);
                status = PlanStatus.Failed;
                reason = "erro interno: " + ex.Message;
            }
        }

        Finish(status, reason);
    }

    private async Task<(PlanStatus Status, string? Reason)> LoopAsync()
    {
        lock (_lock)
        {
            if (_plan.Steps.Count == 0)
            {
                return (PlanStatus.Failed, "plano sem passos");
            }
        }

        string? reflectedKey = null;
        var reflections = 0;
        while (true)
        {
            if (_cts.IsCancellationRequested)
            {
                return (PlanStatus.Cancelled, null);
            }

            // O nível 4 desistiu (ou a resposta foi "não") com a tentativa provisória rodando: o plano falha agora.
            if (ForcedEnd() is { } forced)
            {
                return (PlanStatus.Failed, forced);
            }

            // Pergunta feita de fora (Ask) com o passo anterior andando: a resposta vem antes do próximo passo.
            if (Pending() is { } question)
            {
                if (await WaitAnswerAsync(question).ConfigureAwait(false) is null)
                {
                    return (PlanStatus.Cancelled, null);
                }

                continue;
            }

            PlanStep step;
            int index;
            int epoch;
            lock (_lock)
            {
                if (_index >= _plan.Steps.Count)
                {
                    return (PlanStatus.Succeeded, null);
                }

                index = _index;
                step = _plan.Steps[index];
                epoch = _epoch;
            }

            var outcome = await RunStepAsync(step, index, epoch).ConfigureAwait(false);
            bool changed;
            lock (_lock)
            {
                _history.Add(outcome.Record);
                changed = _epoch != epoch;
                if (!changed && outcome.Kind == AttemptKind.Done)
                {
                    _index = index + 1;
                }
            }

            if (outcome.Kind == AttemptKind.Cancelled || _cts.IsCancellationRequested)
            {
                return (PlanStatus.Cancelled, null);
            }

            if (changed)
            {
                continue; // revisão ou ajuste no meio do passo: recomeça do passo atual (o novo)
            }

            if (outcome.Kind == AttemptKind.Done)
            {
                var kind = outcome.Record.Status == PlanStepStatus.Skipped ? PlanEventKind.StepSkipped : PlanEventKind.StepSucceeded;
                Raise(kind, step, outcome.Record, outcome.Record.Reason);
                continue;
            }

            // Falhou (com as alternativas).
            Raise(PlanEventKind.StepFailed, step, outcome.Record, outcome.Record.Reason);
            _controller.Log.Info($"plano '{Plan.Goal}' ({Agent}): passo '{step.Id}' falhou: {outcome.Record.Reason}.");

            if (Pending() is { } pending)
            {
                // Pergunta feita durante o passo: decide primeiro (sim com proposta já trocou os passos).
                if (await WaitAnswerAsync(pending).ConfigureAwait(false) is null)
                {
                    return (PlanStatus.Cancelled, null);
                }

                if (EpochChanged(epoch))
                {
                    continue;
                }
            }

            var key = $"{index}:{step.Id}";
            if (!string.Equals(key, reflectedKey, StringComparison.Ordinal))
            {
                reflectedKey = key;
                reflections = 0;
            }

            ReflectionDecision? decision = null;
            if (Options.Reflect && _controller.Reflector is { } reflector && reflections < _controller.Options.MaxReflectionsPerStep)
            {
                if (reflector.ThinkWhileActing)
                {
                    // Pensar enquanto age: a IA pensa em segundo plano e ele tenta o passo de novo na hora (a ação provisória).
                    switch (TryBeginLate(key, epoch, outcome.Record, out var late))
                    {
                        case LateStart.Changed:
                            continue; // o plano já mudou (uma decisão chegou junto com a falha)

                        case LateStart.Started:
                            reflections++;
                            StartLate(reflector, late!);
                            continue; // o mesmo passo de novo (ou o que a decisão, se já chegou, trocou)

                        case LateStart.Busy:
                            _controller.Log.Info(
                                $"plano '{Plan.Goal}' ({Agent}): '{step.Id}' falhou de novo com o nível 4 ainda pensando; sem esperar, o plano falha (o padrão sem IA).");
                            break;

                        default:
                            _controller.Log.Info($"plano '{Plan.Goal}' ({Agent}): o nível 4 não mudou nada e '{step.Id}' falhou de novo; o plano falha.");
                            break;
                    }
                }
                else
                {
                    // O modo antigo: espera a decisão sem rodar nada.
                    reflections++;
                    decision = await ReflectAsync(reflector, outcome.Record).ConfigureAwait(false);
                    if (_cts.IsCancellationRequested)
                    {
                        return (PlanStatus.Cancelled, null);
                    }

                    if (EpochChanged(epoch))
                    {
                        continue; // o nível 4 já revisou/ajustou o plano sozinho
                    }
                }
            }

            var end = await ApplyDecisionAsync(decision, outcome.Record).ConfigureAwait(false);
            if (end is { } final)
            {
                return final;
            }
        }
    }

    /// <summary>Aplica a decisão do nível 4 sobre o passo que falhou. Nulo = segue o laço; senão, o fim do plano.</summary>
    private async Task<(PlanStatus, string?)?> ApplyDecisionAsync(ReflectionDecision? decision, PlanStepRecord failed)
    {
        var failure = (PlanStatus.Failed, failed.Reason);
        if (decision is null)
        {
            return failure;
        }

        var verdict = decision.Verdict?.Trim().ToLowerInvariant() ?? string.Empty;
        var reason = Clean(decision.Reason, "nível 4");
        var said = CleanOptional(decision.Said);
        switch (verdict)
        {
            case ReflectionVerdicts.Reinforce:
                AddRevision(new PlanRevision(DateTimeOffset.UtcNow, PlanRevisionKinds.Reinforce, reason, said, failed.StepId));
                _controller.Log.Info($"plano '{Plan.Goal}' ({Agent}): tentando '{failed.StepId}' de novo ({reason}).");
                Raise(PlanEventKind.Revised, detail: reason);
                return null;

            case ReflectionVerdicts.Adjust:
                if (decision.AdjustArgs is not { } args)
                {
                    _controller.Log.Warn($"plano '{Plan.Goal}' ({Agent}): nível 4 mandou ajustar sem argumentos; o plano falha.");
                    return failure;
                }

                try
                {
                    Adjust(string.IsNullOrWhiteSpace(decision.AdjustStep) ? failed.StepId : decision.AdjustStep.Trim(), args, reason, said);
                }
                catch (ArgumentException ex)
                {
                    _controller.Log.Warn($"plano '{Plan.Goal}' ({Agent}): ajuste do nível 4 inválido ({ex.Message}); o plano falha.");
                    return failure;
                }

                return null;

            case ReflectionVerdicts.Replan:
                if (decision.Plan is not { } plan)
                {
                    _controller.Log.Warn($"plano '{Plan.Goal}' ({Agent}): nível 4 mandou replanejar sem plano; o plano falha.");
                    return failure;
                }

                Revise(plan, reason, said);
                return null;

            case ReflectionVerdicts.GiveUp:
                AddRevision(new PlanRevision(DateTimeOffset.UtcNow, PlanRevisionKinds.GiveUp, reason, said, failed.StepId));
                return (PlanStatus.Failed, $"desistiu: {reason}");

            case ReflectionVerdicts.Ask:
                var question = new PendingQuestion(said ?? reason, reason, decision.Plan, FromFailure: true);
                if (TrySetQuestion(question) is not null)
                {
                    question = Pending() ?? question;
                }

                var answer = await WaitAnswerAsync(question).ConfigureAwait(false);
                if (answer is null)
                {
                    return (PlanStatus.Cancelled, null);
                }

                // Sim: a proposta (se veio) já trocou os passos em Answer; sem proposta, o passo é tentado de novo.
                if (answer.Value)
                {
                    return null;
                }

                return (PlanStatus.Failed, $"a resposta foi não ({failed.Reason})");

            default:
                if (verdict != ReflectionVerdicts.Continue)
                {
                    _controller.Log.Warn($"plano '{Plan.Goal}' ({Agent}): veredito desconhecido do nível 4: '{decision.Verdict}' (vale \"seguir\").");
                }

                return failure;
        }
    }

    private async Task<ReflectionDecision?> ReflectAsync(IPlanReflector reflector, PlanStepRecord failed)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        cts.CancelAfter(_controller.Options.ReflectorTimeout);
        try
        {
            return await reflector.OnFailedAsync(this, failed, cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!_cts.IsCancellationRequested)
        {
            _controller.Log.Warn($"plano '{Plan.Goal}' ({Agent}): o nível 4 passou do prazo ({_controller.Options.ReflectorTimeout.TotalSeconds:0} s); o runner segue sozinho.");
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            _controller.Log.Warn($"plano '{Plan.Goal}' ({Agent}): o nível 4 falhou ({ex.GetType().Name}: {ex.Message}); o runner segue sozinho.");
            return null;
        }
    }

    // ------------------------------------------------------------------ pensar enquanto age

    /// <summary>
    /// Um passo falhou: começa uma reflexão em segundo plano sobre ele? <see cref="LateStart.Busy"/> = a da falha
    /// anterior do mesmo passo ainda não chegou (ela é largada: o plano vai falhar); <see cref="LateStart.Settled"/> = a
    /// última decisão sobre este passo não mudou nada (seguir, ou sem decisão).
    /// </summary>
    private LateStart TryBeginLate(string key, int epoch, PlanStepRecord failed, out LateReflection? late)
    {
        late = null;
        lock (_lock)
        {
            if (_epoch != epoch)
            {
                return LateStart.Changed;
            }

            if (_late is { } previous && previous.Key == key && ReferenceEquals(previous.At.Plan, _plan))
            {
                if (!previous.Done)
                {
                    _late = null; // a decisão que ainda vem fica velha
                    return LateStart.Busy;
                }

                if (previous.Verdict is null or ReflectionVerdicts.Continue)
                {
                    return LateStart.Settled;
                }
            }

            late = new LateReflection(key, new PlanCursor(_plan, _index), failed);
            _late = late;
            return LateStart.Started;
        }
    }

    /// <summary>Chama o nível 4 sem esperar: a decisão é aplicada quando chegar (na hora, se o reflector já respondeu).</summary>
    private void StartLate(IPlanReflector reflector, LateReflection late)
    {
        var pending = ReflectAsync(reflector, late.Failed);
        if (pending.IsCompleted)
        {
            // Respondeu na hora: aplica antes da tentativa provisória (nada a interromper).
            OnLateDecision(late, pending.IsCompletedSuccessfully ? pending.Result : null);
            return;
        }

        _controller.Log.Info($"plano '{Plan.Goal}' ({Agent}): o nível 4 pensa sobre '{late.Failed.StepId}' enquanto ele tenta de novo.");
        _ = pending.ContinueWith(
            t => OnLateDecision(late, t.IsCompletedSuccessfully ? t.Result : null),
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
    }

    /// <summary>
    /// A decisão sobre uma falha chegou (com a tentativa provisória rodando, ou já terminada). Igual ao que ele já faz
    /// (seguir, reforçar, sem decisão) = não mexe; diferente = troca (o passo rodando é interrompido do jeito de sempre);
    /// velha (o plano andou, mudou ou terminou) = descartada. O nível 4 é avisado (<see cref="ReflectionDecision.Settle"/>).
    /// </summary>
    private void OnLateDecision(LateReflection late, ReflectionDecision? decision)
    {
        var verdict = decision?.Verdict?.Trim().ToLowerInvariant() ?? string.Empty;
        if (decision is not null && !ReflectionVerdicts.All.Contains(verdict))
        {
            _controller.Log.Warn($"plano '{Plan.Goal}' ({Agent}): veredito desconhecido do nível 4: '{decision.Verdict}' (vale \"seguir\").");
            verdict = ReflectionVerdicts.Continue;
        }

        var changes = verdict is ReflectionVerdicts.Adjust or ReflectionVerdicts.Replan or ReflectionVerdicts.GiveUp or ReflectionVerdicts.Ask;
        string? stale;
        lock (_lock)
        {
            stale = LateStaleLocked(late);
            if (!changes)
            {
                late.Verdict = decision is null ? null : verdict;
                late.Done = true;
            }
        }

        if (decision is null)
        {
            _controller.Log.Debug($"plano '{Plan.Goal}' ({Agent}): sem decisão do nível 4 sobre '{late.Failed.StepId}'; a nova tentativa segue.");
            return;
        }

        bool applied;
        string? error;
        if (stale is not null)
        {
            (applied, error) = (false, stale);
        }
        else
        {
            try
            {
                (applied, error) = ApplyLate(decision, verdict, late);
            }
            catch (ArgumentException ex)
            {
                (applied, error) = (false, ex.Message);
            }
        }

        if (changes)
        {
            lock (_lock)
            {
                late.Verdict = verdict;
                late.Done = true;
            }
        }

        if (error is not null)
        {
            _controller.Log.Info($"plano '{Plan.Goal}' ({Agent}): decisão do nível 4 ({verdict}) sobre '{late.Failed.StepId}' descartada: {error}.");
        }

        try
        {
            decision.Settle?.Invoke(applied, error);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _controller.Log.Debug($"plano '{Plan.Goal}' ({Agent}): aviso ao nível 4 falhou ({ex.Message}).");
        }
    }

    /// <summary>Aplica uma decisão que chegou com a tentativa provisória rodando. (aplicada?, por que não).</summary>
    private (bool Applied, string? Error) ApplyLate(ReflectionDecision decision, string verdict, LateReflection late)
    {
        var reason = Clean(decision.Reason, "nível 4");
        var said = CleanOptional(decision.Said);
        var failed = late.Failed;
        string? Stale() => LateStaleLocked(late);
        switch (verdict)
        {
            case ReflectionVerdicts.Reinforce:
                AddRevision(new PlanRevision(DateTimeOffset.UtcNow, PlanRevisionKinds.Reinforce, reason, said, failed.StepId));
                _controller.Log.Info($"plano '{Plan.Goal}' ({Agent}): o nível 4 mandou insistir em '{failed.StepId}' — ele já está tentando de novo ({reason}).");
                Raise(PlanEventKind.Revised, detail: reason);
                return (true, null);

            case ReflectionVerdicts.Adjust:
                if (decision.AdjustArgs is not { } args)
                {
                    return (false, "ajustar sem argumentos");
                }

                var adjusted = AdjustCore(string.IsNullOrWhiteSpace(decision.AdjustStep) ? failed.StepId : decision.AdjustStep.Trim(), args, reason, said, Stale);
                return (adjusted is null, adjusted);

            case ReflectionVerdicts.Replan:
                if (decision.Plan is not { } plan)
                {
                    return (false, "replanejar sem plano");
                }

                var revised = ReviseCore(plan, reason, said, Stale);
                return (revised is null, revised);

            case ReflectionVerdicts.GiveUp:
                var ended = EndWhileActing(
                    $"desistiu: {reason}",
                    new PlanRevision(DateTimeOffset.UtcNow, PlanRevisionKinds.GiveUp, reason, said, failed.StepId),
                    Stale);
                if (ended is null)
                {
                    _controller.Log.Info($"plano '{Plan.Goal}' ({Agent}): o nível 4 desistiu ({reason}); a nova tentativa para.");
                }

                return (ended is null, ended);

            case ReflectionVerdicts.Ask:
                // A nova tentativa segue enquanto ele espera a resposta; o próximo passo só depois dela.
                var asked = TrySetQuestion(
                    new PendingQuestion(said ?? reason, reason, decision.Plan, FromFailure: true, at: late.At, endOnNo: $"a resposta foi não ({failed.Reason})"),
                    Stale);
                return (asked is null, asked);

            default:
                // seguir: nada muda — a nova tentativa segue; se falhar também, o plano falha.
                return (false, null);
        }
    }

    /// <summary>
    /// Termina o plano (falhou) com o passo rodando — o nível 4 desistiu ou a resposta foi "não" — se ainda vale: o passo
    /// é interrompido e o laço sai com <paramref name="reason"/>. Nulo = vai terminar; senão, por que não.
    /// </summary>
    private string? EndWhileActing(string reason, PlanRevision? revision, Func<string?> stale)
    {
        CancellationTokenSource? running;
        lock (_lock)
        {
            if (stale() is { } old)
            {
                return old;
            }

            _forcedEnd ??= reason;
            if (revision is not null)
            {
                _revisions.Add(revision);
            }

            _epoch++;
            _lastInterruption = reason;
            running = _stepCts;
        }

        TryCancel(running);
        return null;
    }

    /// <summary>Nulo = o plano ainda está em <paramref name="at"/>; senão, por que a decisão ficou velha. Precisa de <see cref="_lock"/>.</summary>
    private string? StaleLocked(PlanCursor at, bool sameStep)
    {
        if (_finished)
        {
            return "o plano já terminou";
        }

        if (!ReferenceEquals(_plan, at.Plan))
        {
            return "o plano mudou enquanto a IA pensava";
        }

        return sameStep && _index != at.Index ? "o plano já passou daquele passo enquanto a IA pensava" : null;
    }

    /// <summary>Nulo = a decisão de <paramref name="late"/> ainda vale; senão, por que é velha. Precisa de <see cref="_lock"/>.</summary>
    private string? LateStaleLocked(LateReflection late) =>
        StaleLocked(late.At, sameStep: true) ?? (ReferenceEquals(_late, late) ? null : "o plano seguiu sem esperar esta reflexão");

    private string? ForcedEnd()
    {
        lock (_lock)
        {
            return _forcedEnd;
        }
    }

    // ------------------------------------------------------------------ um passo

    private async Task<StepOutcome> RunStepAsync(PlanStep step, int index, int epoch)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var start = Stopwatch.GetTimestamp();
        lock (_lock)
        {
            _stepStartedAt = startedAt;
            _detail = null;
            _progress = null;
            _progressAt = null;
        }

        var attempt = await AttemptWithAlternativesAsync(step, epoch, isAlternative: false).ConfigureAwait(false);
        string? detail;
        double? progress;
        string? interruption;
        lock (_lock)
        {
            detail = _detail;
            progress = _progress;
            interruption = _lastInterruption;
            _stepStartedAt = null;
            _currentStep = null;
        }

        var status = attempt.Kind switch
        {
            AttemptKind.Done => attempt.Skipped ? PlanStepStatus.Skipped : PlanStepStatus.Succeeded,
            AttemptKind.Failed => PlanStepStatus.Failed,
            _ => PlanStepStatus.Cancelled,
        };
        var reason = attempt.Kind switch
        {
            AttemptKind.Interrupted => $"interrompido ({interruption ?? "revisão"})",
            AttemptKind.Cancelled => $"cancelado ({CancelReason})",
            _ => attempt.Reason,
        };
        var record = new PlanStepRecord(
            index,
            step.Id,
            step.Skill,
            step.Description,
            status,
            startedAt,
            Stopwatch.GetElapsedTime(start),
            reason,
            attempt.Alternative,
            attempt.Data,
            detail,
            progress);
        return new StepOutcome(attempt.Kind, record);
    }

    private async Task<Attempt> AttemptWithAlternativesAsync(PlanStep step, int epoch, bool isAlternative)
    {
        var first = await AttemptAsync(step, epoch, isAlternative).ConfigureAwait(false);
        if (first.Kind != AttemptKind.Failed || step.Alternatives is not { Count: > 0 } alternatives)
        {
            return first;
        }

        var reasons = new List<string> { first.Reason ?? "falhou" };
        foreach (var alternative in alternatives)
        {
            if (alternative is null)
            {
                continue;
            }

            if (Stopped(epoch) is { } stop)
            {
                return stop;
            }

            var result = await AttemptWithAlternativesAsync(alternative, epoch, isAlternative: true).ConfigureAwait(false);
            if (result.Kind == AttemptKind.Done)
            {
                return result with { Alternative = result.Alternative ?? alternative.Id };
            }

            if (result.Kind != AttemptKind.Failed)
            {
                return result;
            }

            reasons.Add($"alternativa '{alternative.Id}': {result.Reason ?? "falhou"}");
        }

        return new Attempt(AttemptKind.Failed, string.Join("; ", reasons));
    }

    private async Task<Attempt> AttemptAsync(PlanStep step, int epoch, bool isAlternative)
    {
        if (Stopped(epoch) is { } stop)
        {
            return stop;
        }

        lock (_lock)
        {
            _currentStep = step;
        }

        Raise(PlanEventKind.StepStarted, step, detail: isAlternative ? "alternativa" : null);
        if (step.SkipIf is { Count: > 0 } skipIf && _controller.FirstFalse(skipIf) is null)
        {
            return new Attempt(AttemptKind.Done, "pular_se: " + string.Join(", ", skipIf), Skipped: true);
        }

        var skill = _controller.FindSkill(step.Skill);
        if (skill is null)
        {
            return CheckDone(step, new Attempt(AttemptKind.Failed, $"habilidade desconhecida: '{step.Skill}'"));
        }

        var options = _controller.Options;
        var timeout = step.Timeout is { } t && t > TimeSpan.Zero ? t : options.DefaultStepTimeout;
        var stepCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var context = new SkillContext(this, step, skill.Owner);
        bool changedMeanwhile;
        lock (_lock)
        {
            _stepCts = stepCts;
            _lastReport = Stopwatch.GetTimestamp();
            _stallRaised = false;
            changedMeanwhile = _epoch != epoch;
        }

        if (changedMeanwhile)
        {
            TryCancel(stepCts);
        }

        var args = ToArgs(step.Args);
        var token = stepCts.Token;
        // Task.Run: uma habilidade que bloqueia antes do primeiro await não trava o runner (nula = falha).
        Task<SkillResult> task = Task.Run(() => skill.Run(context, args, token));
        var started = Stopwatch.GetTimestamp();
        var timedOut = false;
        while (!task.IsCompleted)
        {
            var elapsed = Stopwatch.GetElapsedTime(started);
            if (elapsed >= timeout)
            {
                timedOut = true;
                break;
            }

            if (token.IsCancellationRequested)
            {
                break;
            }

            var wait = timeout - elapsed;
            if (StallCheck(step, options.StallAfter) is { } untilStall && untilStall < wait)
            {
                wait = untilStall;
            }

            if (wait > options.CheckInterval)
            {
                wait = options.CheckInterval;
            }

            if (wait < TimeSpan.FromMilliseconds(1))
            {
                wait = TimeSpan.FromMilliseconds(1);
            }

            try
            {
                await task.WaitAsync(wait, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Fim, espera curta acabou, cancelamento ou erro da habilidade: decidido abaixo.
            }
        }

        if (!task.IsCompleted)
        {
            // Prazo, cancelamento ou revisão: a habilidade recebe o cancelamento e tem um tempo para parar.
            TryCancel(stepCts);
            try
            {
                await task.WaitAsync(options.AbandonGrace).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
        }

        context.Close();
        lock (_lock)
        {
            if (ReferenceEquals(_stepCts, stepCts))
            {
                _stepCts = null;
            }
        }

        if (task.IsCompleted)
        {
            stepCts.Dispose();
        }
        else
        {
            _controller.Log.Warn(
                $"plano '{Plan.Goal}' ({Agent}): a habilidade '{skill.Name}' não parou {options.AbandonGrace.TotalSeconds:0.#} s depois de cancelada; seguindo sem ela.");
            _ = task.ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        if (task.IsCompletedSuccessfully)
        {
            var result = task.Result;
            if (result is null)
            {
                return CheckDone(step, new Attempt(AttemptKind.Failed, "a habilidade não devolveu resultado"));
            }

            return CheckDone(step, result.Success
                ? new Attempt(AttemptKind.Done, CleanOptional(result.Reason), Data: result.Data)
                : new Attempt(AttemptKind.Failed, Clean(result.Reason, "a habilidade falhou"), Data: result.Data));
        }

        if (Stopped(epoch) is { } stopped)
        {
            return stopped;
        }

        if (timedOut)
        {
            return CheckDone(step, new Attempt(AttemptKind.Failed, $"prazo esgotado ({timeout.TotalSeconds:0.#} s)"));
        }

        if (task.IsFaulted && task.Exception?.InnerException is { } error and not OperationCanceledException)
        {
            skill.Owner.ReportError($"habilidade '{skill.Name}'", error);
            return CheckDone(step, new Attempt(AttemptKind.Failed, $"erro: {error.Message}"));
        }

        return CheckDone(step, new Attempt(AttemptKind.Failed, "a habilidade foi cancelada"));
    }

    /// <summary><see cref="PlanStep.DoneWhen"/>: confere o sucesso; numa falha, se já confere, vale como feito.</summary>
    private Attempt CheckDone(PlanStep step, Attempt raw)
    {
        if (step.DoneWhen is not { Count: > 0 } doneWhen || raw.Skipped)
        {
            return raw;
        }

        if (raw.Kind == AttemptKind.Done)
        {
            return _controller.FirstFalse(doneWhen) is { } failing
                ? raw with { Kind = AttemptKind.Failed, Reason = $"pronto_quando não confere: {failing}" }
                : raw;
        }

        if (raw.Kind == AttemptKind.Failed && _controller.FirstFalse(doneWhen) is null)
        {
            return raw with { Kind = AttemptKind.Done, Reason = $"pronto_quando já confere ({raw.Reason})" };
        }

        return raw;
    }

    /// <summary>Dispara <see cref="PlanEventKind.Stalled"/> se for a hora; devolve quanto falta (nulo = já disparado).</summary>
    private TimeSpan? StallCheck(PlanStep step, TimeSpan stallAfter)
    {
        TimeSpan since;
        lock (_lock)
        {
            if (_stallRaised)
            {
                return null;
            }

            since = Stopwatch.GetElapsedTime(_lastReport);
            if (since < stallAfter)
            {
                return stallAfter - since;
            }

            _stallRaised = true;
        }

        var current = CurrentStep ?? step;
        _controller.Log.Debug($"plano '{Plan.Goal}' ({Agent}): passo '{current.Id}' parado ({since.TotalSeconds:0} s sem andamento).");
        Raise(PlanEventKind.Stalled, current, detail: $"sem andamento há {since.TotalSeconds:0} s");
        return null;
    }

    // ------------------------------------------------------------------ perguntas e fim

    private PendingQuestion? Pending()
    {
        lock (_lock)
        {
            return _question;
        }
    }

    /// <summary>Põe a pergunta (o plano vai para <see cref="PlanStatus.WaitingAnswer"/>). Nulo = perguntou; senão, por que não.</summary>
    private string? TrySetQuestion(PendingQuestion question, Func<string?>? stale = null)
    {
        Plan? proposal = null;
        if (question.Proposal is { } raw)
        {
            try
            {
                proposal = _controller.Normalize(raw, PlanOrigins.Reflection, fallbackGoal: Plan.Goal);
            }
            catch (ArgumentException)
            {
                proposal = null;
            }
        }

        var normalized = proposal is null ? question : question.WithProposal(proposal);
        lock (_lock)
        {
            if (_finished)
            {
                return "o plano já terminou";
            }

            if (stale?.Invoke() is { } old)
            {
                return old;
            }

            if (_question is not null)
            {
                return "o plano já espera outra resposta";
            }

            _question = normalized;
            _status = PlanStatus.WaitingAnswer;
            _revisions.Add(new PlanRevision(DateTimeOffset.UtcNow, PlanRevisionKinds.Ask, normalized.Reason, normalized.Question, Plan: normalized.Proposal));
        }

        _controller.Log.Info($"plano '{Plan.Goal}' ({Agent}): esperando resposta: \"{normalized.Question}\".");
        Raise(PlanEventKind.WaitingAnswer, detail: normalized.Question);
        return null;
    }

    private async Task<bool?> WaitAnswerAsync(PendingQuestion question)
    {
        // A versão normalizada (TrySetQuestion) divide a mesma resposta com a original.
        try
        {
            return await question.Answer.Task.WaitAsync(_cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private void Finish(PlanStatus status, string? reason)
    {
        PendingQuestion? question;
        string goal;
        lock (_lock)
        {
            if (_finished)
            {
                return;
            }

            _finished = true;
            _status = status;
            _endReason = status == PlanStatus.Cancelled ? _cancelReason ?? reason ?? "cancelado" : reason;
            _endedAt = DateTimeOffset.UtcNow;
            question = _question;
            _question = null;
            _currentStep = null;
            _stepStartedAt = null;
            goal = _plan.Goal;
        }

        question?.Answer.TrySetCanceled();
        var text = status switch
        {
            PlanStatus.Succeeded => "concluído",
            PlanStatus.Cancelled => $"cancelado ({EndReason})",
            _ => $"falhou ({EndReason})",
        };
        _controller.Log.Info($"plano '{goal}' ({Agent}): {text}.");
        _controller.OnFinished(this);
        Raise(PlanEventKind.Finished, detail: EndReason);
        _completion.TrySetResult(status);
    }

    // ------------------------------------------------------------------ ajudantes

    private string CancelReason
    {
        get
        {
            lock (_lock)
            {
                return _cancelReason ?? "cancelado";
            }
        }
    }

    private bool EpochChanged(int epoch)
    {
        lock (_lock)
        {
            return _epoch != epoch;
        }
    }

    /// <summary>Cancelado (o plano) ou interrompido (revisão/ajuste do passo atual)? Nulo = segue.</summary>
    private Attempt? Stopped(int epoch)
    {
        if (_cts.IsCancellationRequested)
        {
            return new Attempt(AttemptKind.Cancelled, null);
        }

        return EpochChanged(epoch) ? new Attempt(AttemptKind.Interrupted, null) : null;
    }

    private void AddRevision(PlanRevision revision)
    {
        lock (_lock)
        {
            _revisions.Add(revision);
        }
    }

    private void Raise(PlanEventKind kind, PlanStep? step = null, PlanStepRecord? record = null, string? detail = null, double? progress = null) =>
        _controller.Raise(new PlanEvent(kind, this, DateTimeOffset.UtcNow, step, record, detail, progress));

    private static async Task WaitQuietlyAsync(Task task, TimeSpan max)
    {
        try
        {
            await task.WaitAsync(max).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Passou do tempo (ou falhou): segue assim mesmo.
        }
    }

    private static void TryCancel(CancellationTokenSource? cts)
    {
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static ActionArgs ToArgs(IReadOnlyDictionary<string, object?>? args) => args switch
    {
        null => ActionArgs.Empty,
        ActionArgs ready => ready,
        { Count: 0 } => ActionArgs.Empty,
        _ => ActionArgs.From(args),
    };

    private static IReadOnlyDictionary<string, object?> Copy(IReadOnlyDictionary<string, object?> args) =>
        new Dictionary<string, object?>(args, StringComparer.Ordinal);

    private static bool TryAdjust(PlanStep step, string id, IReadOnlyDictionary<string, object?> args, out PlanStep adjusted)
    {
        if (string.Equals(step.Id, id, StringComparison.OrdinalIgnoreCase))
        {
            adjusted = step with { Args = Merge(step.Args, args) };
            return true;
        }

        if (step.Alternatives is { Count: > 0 } alternatives)
        {
            for (var i = 0; i < alternatives.Count; i++)
            {
                if (alternatives[i] is { } alternative && TryAdjust(alternative, id, args, out var inner))
                {
                    var list = alternatives.ToList();
                    list[i] = inner;
                    adjusted = step with { Alternatives = list };
                    return true;
                }
            }
        }

        adjusted = step;
        return false;
    }

    /// <summary>Os dois passos são iguais (argumentos, condições, alternativas)? Na dúvida, não.</summary>
    private static bool SameStep(PlanStep a, PlanStep b)
    {
        try
        {
            return string.Equals(
                JsonSerializer.Serialize(PlanJson.ToInfo(a), PlanJson.Options),
                JsonSerializer.Serialize(PlanJson.ToInfo(b), PlanJson.Options),
                StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Junta os argumentos novos aos atuais (mesmo nome, sem diferenciar maiúsculas = troca).</summary>
    private static IReadOnlyDictionary<string, object?> Merge(IReadOnlyDictionary<string, object?>? current, IReadOnlyDictionary<string, object?> changes)
    {
        var merged = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (current is not null)
        {
            foreach (var (key, value) in current)
            {
                merged[key] = value;
            }
        }

        foreach (var (key, value) in changes)
        {
            var existing = merged.Keys.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
            merged[existing ?? key] = value;
        }

        return merged;
    }

    private static IEnumerable<string> AllIds(PlanStep step)
    {
        yield return step.Id;
        foreach (var alternative in step.Alternatives ?? [])
        {
            if (alternative is null)
            {
                continue;
            }

            foreach (var id in AllIds(alternative))
            {
                yield return id;
            }
        }
    }

    private static string Clean(string? text, string fallback) =>
        string.IsNullOrWhiteSpace(text) ? fallback : text.Trim();

    private static string? CleanOptional(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private enum AttemptKind
    {
        Done,
        Failed,
        Cancelled,
        Interrupted,
    }

    private readonly record struct Attempt(
        AttemptKind Kind,
        string? Reason,
        bool Skipped = false,
        string? Alternative = null,
        IReadOnlyDictionary<string, object?>? Data = null);

    private readonly record struct StepOutcome(AttemptKind Kind, PlanStepRecord Record);

    private enum LateStart
    {
        /// <summary>A reflexão começou em segundo plano; o passo roda de novo.</summary>
        Started,

        /// <summary>O plano mudou junto com a falha: recomeça do passo atual.</summary>
        Changed,

        /// <summary>A reflexão da falha anterior deste passo ainda não chegou: o plano falha.</summary>
        Busy,

        /// <summary>A última decisão sobre este passo não mudou nada: o plano falha.</summary>
        Settled,
    }

    /// <summary>Uma reflexão sobre um passo que falhou, rodando em segundo plano (pensar enquanto age). Mutável só sob o lock.</summary>
    private sealed class LateReflection(string key, PlanCursor at, PlanStepRecord failed)
    {
        /// <summary>"índice:id" do passo.</summary>
        public string Key { get; } = key;

        /// <summary>Onde o plano estava na falha (a decisão só vale aí).</summary>
        public PlanCursor At { get; } = at;

        public PlanStepRecord Failed { get; } = failed;

        /// <summary>A decisão já chegou (ou não vem mais).</summary>
        public bool Done { get; set; }

        /// <summary>O veredito que chegou (nulo = sem decisão).</summary>
        public string? Verdict { get; set; }
    }

    /// <summary>Uma pergunta ao dono (<see cref="PlanStatus.WaitingAnswer"/>).</summary>
    private sealed class PendingQuestion
    {
        public PendingQuestion(string question, string reason, Plan? proposal, bool FromFailure, PlanCursor? at = null, string? endOnNo = null)
        {
            Question = question;
            Reason = reason;
            Proposal = proposal;
            this.FromFailure = FromFailure;
            At = at;
            EndOnNo = endOnNo;
            Source = this;
            Answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private PendingQuestion(PendingQuestion source, Plan proposal)
        {
            Question = source.Question;
            Reason = source.Reason;
            Proposal = proposal;
            FromFailure = source.FromFailure;
            At = source.At;
            EndOnNo = source.EndOnNo;
            Source = source.Source;
            Answer = source.Answer;
        }

        public string Question { get; }

        public string Reason { get; }

        public Plan? Proposal { get; }

        public bool FromFailure { get; }

        /// <summary>Pergunta sobre uma falha feita com a nova tentativa rodando: o passo dela (a resposta só muda algo nele).</summary>
        public PlanCursor? At { get; }

        /// <summary>Com <see cref="At"/>: o motivo do fim se a resposta for "não" (o plano falha).</summary>
        public string? EndOnNo { get; }

        /// <summary>A pergunta original (a normalizada aponta para ela; as duas dividem a mesma resposta).</summary>
        public PendingQuestion Source { get; }

        public TaskCompletionSource<bool> Answer { get; }

        public PendingQuestion WithProposal(Plan proposal) => new(this, proposal);
    }

    /// <summary>O que a habilidade recebe (<see cref="ISkillContext"/>); depois do passo, <see cref="Report"/> é ignorado.</summary>
    private sealed class SkillContext(PlanRun run, PlanStep step, ScriptContext ctx) : ISkillContext
    {
        private volatile bool _closed;

        public ScriptContext Ctx => ctx;

        public PlanRun Run => run;

        public PlanStep Step => step;

        public void Report(string detail, double? progress = null)
        {
            if (!_closed)
            {
                run.OnReport(step, detail, progress);
            }
        }

        public void Close() => _closed = true;
    }
}
