using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Dados de um <c>[Reflex]</c> copiados na carga (só texto e números: nada do script).</summary>
internal sealed class ReflexSpec
{
    /// <summary>Menor tique aceito (ms).</summary>
    public const int MinTickMs = 20;

    /// <summary>Maior tique aceito (ms).</summary>
    public const int MaxTickMs = 10_000;

    public required string Name { get; init; }

    public required string TypeName { get; init; }

    public required string File { get; init; }

    public int TickMs { get; init; } = 150;

    /// <summary>Tarefa no motor (nulo = a padrão do host).</summary>
    public string? Task { get; init; }
}

/// <summary>
/// Executa um reflexo (APRENDIZADO-3-NIVEIS §4.6/§4.7): um laço próprio, ligado à versão do projeto, com tique a cada
/// <c>TickMs</c>. A cada tique: fecha as decisões vencidas → percebe → características, chave, perigo crítico →
/// impactos contínuos → máscara (condição, intervalo, proibição; travas −∞ pelo modelo) → árbitro:
/// <list type="number">
/// <item><c>Force</c> casou → executa (emergência) e cancela a tática do nível 2;</item>
/// <item>tática do nível 2 em vigor (no prazo, mesma chave, ainda permitida) → mantém;</item>
/// <item>senão o nível 1 decide (com o corpo livre); ação ≠ "nada" → executa na hora;</item>
/// <item>a chave do nível 2 mudou, o motor está disponível e dentro do limite → pede Escolher (sem esperar); a resposta
/// no prazo vira a tática, atrasada é ignorada (<c>Resultado(executada=false)</c>).</item>
/// </list>
/// Entre os tiques, os eventos que casam com algum impacto viram ocorrências (crédito causal). Nunca segura o host;
/// erro no script vira log; 3 erros seguidos = modo seguro (só bom senso), 5 = intervalo dobra (até 5 s). Depois de
/// <see cref="CloseAsync"/> não referencia nada do script; o aprendizado fica no host.
/// </summary>
internal sealed class ReflexRunner
{
    private const int EventCapacity = 1024;
    private const int MaxEventsPerDrain = 256;
    private const int MaxEntities = 4096;
    private const int ErrorsBeforeSafeMode = 3;
    private const int ErrorsBeforeBackoff = 5;
    private static readonly TimeSpan Calm = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Renew = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ContinuousFlush = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReadyWaitCap = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SlowWarningInterval = TimeSpan.FromMinutes(1);

    private readonly ProjectHost _host;
    private readonly ProjectComponent _component;
    private readonly ReflexSpec _spec;
    private readonly IScriptLog _log;
    private readonly ReflexLearning _learning;
    private readonly object _lock = new();
    private readonly ConcurrentDictionary<string, EntityInfo> _entities = new(StringComparer.Ordinal);
    private readonly Channel<PendingEvent> _events = Channel.CreateBounded<PendingEvent>(new BoundedChannelOptions(EventCapacity)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = false,
        AllowSynchronousContinuations = false,
    });

    private IReflexDriver? _driver;
    private ReflexDefinition? _definition;
    private IReflexChooser? _chooser;
    private Task _ready = System.Threading.Tasks.Task.CompletedTask;
    private CancellationTokenSource? _runCts;
    private Task? _loop;
    private bool _enabled;
    private bool _closed;
    private long _ticks;
    private long _activeUntil;
    private int _consecutiveErrors;
    private long _lastSlowWarning;

    // Estado do árbitro (só a thread do laço mexe).
    private Task? _stuck;
    private string? _currentAction;
    private ActionDefinition? _currentDefinition;
    private long _busyUntil;
    private CancellationTokenSource? _actionCts;
    private readonly Dictionary<string, long> _lastRun = new(StringComparer.Ordinal);
    private string? _lastKey;
    private long _lastDecisionAt;
    private Tactic? _tactic;
    private PendingChoice? _pending;
    private string? _lastRequestedKey;
    private long _lastCallAt;
    private long _lastTickAt;
    private long _lastContinuousFlush;
    private readonly Dictionary<string, double> _continuous = new(StringComparer.Ordinal);
    private string? _selfId;
    private string? _ownerId;
    private HashSet<string> _allies = new(StringComparer.Ordinal);

    public ReflexRunner(ProjectHost host, ProjectComponent component, ReflexSpec spec, IReflexDriver driver, IScriptLog log, ReflexLearning learning)
    {
        _host = host;
        _component = component;
        _spec = spec;
        _driver = driver;
        _log = log;
        _learning = learning;
    }

    /// <summary>Nome do reflexo.</summary>
    public string Name => _spec.Name;

    /// <summary>O aprendizado (do host).</summary>
    public ReflexLearning Learning => _learning;

    /// <summary>Ligado?</summary>
    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _enabled;
            }
        }
    }

    /// <summary>Agindo agora: uma ação ≠ "nada" em andamento, ou há menos de alguns segundos (calma).</summary>
    public bool IsActive => IsRunning && Volatile.Read(ref _activeUntil) > Stopwatch.GetTimestamp();

    /// <summary>Habilitado no código (<c>Enabled</c>)?</summary>
    public bool Enabled => _learning.Enabled;

    private TimeSpan CallTimeout => TimeSpan.FromMilliseconds(Math.Clamp(_spec.TickMs * 10, 1000, 10_000));

    /// <summary>Os tiques esperam <paramref name="ready"/> (início dos outros componentes).</summary>
    public void SetReady(Task ready)
    {
        lock (_lock)
        {
            _ready = ready;
        }
    }

    /// <summary>Liga o reflexo (nada se já está ligado ou fechado).</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_closed || _enabled || _driver is null)
            {
                return;
            }

            _enabled = true;
            var cts = new CancellationTokenSource();
            var previous = _loop;
            _runCts = cts;
            _consecutiveErrors = 0;
            _loop = System.Threading.Tasks.Task.Run(() => RunAsync(previous, cts));
        }

        _log.Debug($"reflexo '{Name}' iniciado.");
    }

    /// <summary>Desliga o reflexo (o aprendizado fica).</summary>
    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_lock)
        {
            if (!_enabled)
            {
                return;
            }

            _enabled = false;
            cts = _runCts;
            _runCts = null;
        }

        Volatile.Write(ref _activeUntil, 0);
        Cancel(cts);
        _log.Debug($"reflexo '{Name}' parado.");
    }

    /// <summary>Evento despachado (thread dos eventos): guarda o tipo das entidades e enfileira o que casa com um impacto.</summary>
    public void OnEvent(GameEvent e)
    {
        lock (_lock)
        {
            if (!_enabled)
            {
                return;
            }
        }

        Remember(e);
        var definition = Volatile.Read(ref _definition);
        if (definition is null || !definition.Impacts.Any(i => i.EventType is { } type && EventCatalog.Matches(type, e.Type)))
        {
            return;
        }

        _events.Writer.TryWrite(new PendingEvent(e, DateTimeOffset.UtcNow));
    }

    /// <summary>Recompensa manual (<c>ctx.Reflexes.Reward</c>): vai direto às decisões abertas.</summary>
    public void Reward(double value, string reason, string? entityId)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A recompensa precisa ser um número finito.");
        }

        _learning.Occur(
            ReflexLearning.ManualImpactId,
            value,
            string.IsNullOrEmpty(entityId) ? null : [entityId],
            string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            DateTimeOffset.UtcNow);
    }

    /// <summary>Para de vez (parada/recarga): cancela, espera o laço até o tempo dado e solta o script.</summary>
    public async Task CloseAsync(TimeSpan timeout)
    {
        CancellationTokenSource? cts;
        Task? loop;
        lock (_lock)
        {
            _closed = true;
            _enabled = false;
            cts = _runCts;
            _runCts = null;
            loop = _loop;
        }

        Volatile.Write(ref _activeUntil, 0);
        Cancel(cts);
        if (loop is not null)
        {
            var limit = timeout + timeout + TimeSpan.FromSeconds(1);
            if (!await ScriptRunner.CompletesWithinAsync(loop, limit).ConfigureAwait(false))
            {
                _log.Warn($"reflexo '{Name}' não parou em {limit.TotalSeconds:0.#} s (respeite o CancellationToken); a versão antiga pode demorar a ser descarregada.");
            }
        }

        while (_events.Reader.TryRead(out _))
        {
        }

        lock (_lock)
        {
            _driver = null;
            _loop = null;
            _ready = System.Threading.Tasks.Task.CompletedTask;
        }

        Volatile.Write(ref _definition, null);
        _chooser = null;
        _stuck = null;
    }

    // ------------------------------------------------------------------ laço

    private async Task RunAsync(Task? previous, CancellationTokenSource cts)
    {
        var token = cts.Token;
        ScriptContext? ctx = null;
        try
        {
            if (previous is not null)
            {
                await previous.ConfigureAwait(false);
            }

            await WaitReadyAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            ctx = _component.Context;
            IReflexDriver? driver;
            lock (_lock)
            {
                driver = _driver;
            }

            if (ctx is null || driver is null)
            {
                return;
            }

            ReflexDefinition definition;
            try
            {
                definition = driver.Build(ctx);
            }
            catch (Exception ex)
            {
                _component.ReportError($"reflexo '{Name}': Configure", ex);
                _log.Error($"reflexo '{Name}': Configure falhou; o reflexo fica parado (corrija e salve um arquivo).");
                Disable(cts);
                return;
            }

            var task = string.IsNullOrWhiteSpace(_spec.Task) ? _host.DefaultReflexTask(Name) : _spec.Task.Trim();
            _learning.ApplyDefinition(LearningDefinitionInfo.From(definition, task));
            _learning.Enabled = definition.Enabled;
            if (!definition.Enabled)
            {
                _log.Info($"reflexo '{Name}' está desligado no código (Enabled(false)).");
                Disable(cts);
                return;
            }

            _chooser = definition.Choose is null ? null : _host.ResolveReflexChooser(ctx);
            _learning.AttachMotor(_chooser, definition.Choose?.Model);
            Volatile.Write(ref _definition, definition);
            _learning.Running = true;
            while (_events.Reader.TryRead(out _))
            {
            }

            var nextTick = Stopwatch.GetTimestamp();
            while (!token.IsCancellationRequested)
            {
                DrainEvents(ctx, definition);
                var now = Stopwatch.GetTimestamp();
                if (now >= nextTick)
                {
                    await TickAsync(ctx, definition, token).ConfigureAwait(false);
                    nextTick = now + ToTicks(CurrentInterval());
                    continue;
                }

                await WaitForEventOrTickAsync(Stopwatch.GetElapsedTime(now, nextTick), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _log.Error($"laço do reflexo '{Name}' terminou com erro inesperado: {ex.Message}");
        }
        finally
        {
            _learning.Running = false;
            Volatile.Write(ref _activeUntil, 0);
            Cancel(_actionCts);
            _actionCts = null;
            if (_pending is { } pending)
            {
                Cancel(pending.Cts);
                _pending = null;
            }

            _tactic = null;
            _currentAction = null;
            _currentDefinition = null;
            lock (_lock)
            {
                if (ReferenceEquals(_runCts, cts))
                {
                    _enabled = false;
                    _runCts = null;
                }
            }
        }
    }

    private void Disable(CancellationTokenSource cts)
    {
        lock (_lock)
        {
            if (ReferenceEquals(_runCts, cts))
            {
                _enabled = false;
                _runCts = null;
            }
        }
    }

    private async Task WaitReadyAsync(CancellationToken token)
    {
        Task ready;
        lock (_lock)
        {
            ready = _ready;
        }

        if (ready.IsCompleted)
        {
            return;
        }

        try
        {
            await ready.WaitAsync(ReadyWaitCap, token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _log.Debug($"reflexo '{Name}': os outros componentes ainda não terminaram OnStart; começando assim mesmo.");
        }
    }

    private async Task WaitForEventOrTickAsync(TimeSpan delay, CancellationToken token)
    {
        if (delay <= TimeSpan.Zero)
        {
            return;
        }

        using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
        wait.CancelAfter(delay);
        try
        {
            await _events.Reader.WaitToReadAsync(wait.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
        }
    }

    // ------------------------------------------------------------------ tique

    private async Task TickAsync(ScriptContext ctx, ReflexDefinition definition, CancellationToken token)
    {
        if (_stuck is { } stuck)
        {
            if (!stuck.IsCompleted)
            {
                return;
            }

            _stuck = null;
        }

        Interlocked.Increment(ref _ticks);
        var nowTs = Stopwatch.GetTimestamp();
        var now = DateTimeOffset.UtcNow;
        var dt = _lastTickAt == 0 ? 0 : Stopwatch.GetElapsedTime(_lastTickAt, nowTs).TotalSeconds;
        _lastTickAt = nowTs;
        _learning.CloseDue(now);

        // 1) Percepção.
        object? sense;
        var timeout = CallTimeout;
        using (var call = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            call.CancelAfter(timeout);
            try
            {
                var task = definition.Sense(ctx, call.Token);
                if (!await ScriptRunner.CompletesWithinAsync(task, timeout + TimeSpan.FromSeconds(1)).ConfigureAwait(false))
                {
                    _stuck = task;
                    _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    Failure("percepção", new TimeoutException($"a percepção passou de {timeout.TotalSeconds:0.#} s e não respeitou o CancellationToken"));
                    return;
                }

                sense = await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (call.IsCancellationRequested)
            {
                Failure("percepção", new TimeoutException($"a percepção passou de {timeout.TotalSeconds:0.#} s (cancelada)"));
                return;
            }
            catch (Exception ex)
            {
                Failure("percepção", ex);
                return;
            }
        }

        var elapsed = Stopwatch.GetElapsedTime(nowTs);
        if (sense is null)
        {
            _learning.SetNow(new LearningNowInfo(now.ToUnixTimeMilliseconds(), LearningDecidedBy.None, CurrentAction(nowTs), TacticUntil(), false, null, [], []));
            Succeeded();
            WarnIfSlow(elapsed);
            return;
        }

        // 2) Características, chave, perigo crítico e quem é quem.
        var situation = Perceive(definition, sense);
        AccumulateContinuous(definition, sense, dt, now, nowTs);

        // 3) Máscara (condição, intervalo, proibição) e a nota de cada ação (travas −∞ = bloqueada).
        var mask = Mask(definition, sense, nowTs);
        var allowed = definition.Actions.Where(a => mask[a.Name] is null).Select(a => a.Name).ToList();
        var bodyFree = nowTs >= _busyUntil;
        var newOpportunity = _lastDecisionAt == 0 || situation.Key != _lastKey || Stopwatch.GetElapsedTime(_lastDecisionAt, nowTs) >= Renew;
        var priorOnly = Volatile.Read(ref _consecutiveErrors) >= ErrorsBeforeSafeMode;
        var choice = _learning.Decide(new LearningQuery(
            situation.FeatureKeys, situation.Key, allowed, situation.Critical, _learning.Training, bodyFree && newOpportunity, priorOnly));
        foreach (var (action, score) in choice.Scores)
        {
            if (double.IsNegativeInfinity(score) && mask[action] is null)
            {
                mask[action] = "trava";
            }
        }

        // 4) Árbitro.
        var forced = FindForced(definition, sense, mask);
        HandlePendingChoice(ctx, definition, sense, situation, mask, forced is not null, now, nowTs, token);
        string decidedBy;
        if (forced is not null)
        {
            _tactic = null;
            decidedBy = LearningDecidedBy.Emergency;
            if (_currentAction != forced.Name || nowTs >= _busyUntil)
            {
                Execute(ctx, forced, sense, nowTs, token);
                RecordDecision(definition, forced.Name, forced, sense, situation, level: 0, choice, explored: false, motorId: null, null, null, now, executed: true, note: null);
            }
        }
        else if (ValidTactic(situation, mask, nowTs) is { } tactic)
        {
            decidedBy = LearningDecidedBy.Motor;
            if (nowTs >= _busyUntil && tactic.Action != ReflexDefinition.Idle && Find(definition, tactic.Action) is { } action)
            {
                // A tática continua: repete a ação quando o corpo fica livre (a decisão já está aberta).
                Execute(ctx, action, sense, nowTs, token);
            }
        }
        else
        {
            _tactic = null;
            decidedBy = LearningDecidedBy.Reflex;
            if (bodyFree)
            {
                var action = Find(definition, choice.Action) ?? Find(definition, ReflexDefinition.Idle)!;
                if (action.Name != ReflexDefinition.Idle)
                {
                    Execute(ctx, action, sense, nowTs, token);
                    RecordDecision(definition, action.Name, action, sense, situation, level: 1, choice, choice.Explored, null, null, null, now, executed: true, note: null);
                }
                else
                {
                    _currentAction = ReflexDefinition.Idle;
                    _currentDefinition = action;
                    if (newOpportunity)
                    {
                        RecordDecision(definition, action.Name, action, sense, situation, level: 1, choice, choice.Explored, null, null, null, now, executed: true, note: null);
                    }
                }
            }
        }

        // 5) Nível 2: a situação mudou de verdade → pede a tática (sem esperar).
        RequestChoice(definition, situation, mask, nowTs, token);

        // 6) Ao vivo (Studio).
        _learning.SetNow(BuildNow(definition, situation, mask, choice, decidedBy, now, nowTs));
        Succeeded();
        WarnIfSlow(Stopwatch.GetElapsedTime(nowTs));
    }

    private Situation Perceive(ReflexDefinition definition, object sense)
    {
        var features = new List<(string Name, string Label, string Kind, string Value, string? Unit)>();
        foreach (var feature in definition.Features)
        {
            var value = Safe(() => feature.Evaluate(sense), $"característica {feature.Name}");
            if (!string.IsNullOrEmpty(value))
            {
                features.Add((feature.Name, feature.Label, feature.Kind, value, feature.Unit));
            }
        }

        var plain = features.ToList();
        foreach (var (a, b) in definition.Crosses)
        {
            var first = plain.FirstOrDefault(f => f.Name == a);
            var second = plain.FirstOrDefault(f => f.Name == b);
            if (first.Value is not null && second.Value is not null)
            {
                features.Add((a + LearningNames.CrossSeparator + b, first.Label + " × " + second.Label, LearningFeatureKinds.Cross,
                    first.Value + LearningNames.CrossSeparator + second.Value, null));
            }
        }

        var plainNames = definition.Features.Select(f => f.Name).ToArray();
        var key = BuildKey(definition.Key ?? plainNames, features);
        var key2 = BuildKey(definition.Choose?.OnChange ?? definition.Key ?? plainNames, features);
        var critical = definition.Critical is { } isCritical && Safe(() => isCritical(sense), "Critical");
        _selfId = definition.Subject is { } subject ? Safe(() => subject(sense), "Subject") : null;
        _ownerId = definition.Owner is { } owner ? Safe(() => owner(sense), "Owner") : null;
        _allies = definition.Allies is { } allies
            ? new HashSet<string>(Safe(() => allies(sense)?.Where(id => !string.IsNullOrEmpty(id)).ToList(), "Allies") ?? [], StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var entities = definition.Entities is { } involved
            ? Safe(() => involved(sense)?.Where(id => !string.IsNullOrEmpty(id)).Select(id => id!).Distinct(StringComparer.Ordinal).ToList(), "Entities") ?? []
            : [];
        return new Situation(
            features.Select(f => new SituationFeature(f.Name, f.Label, f.Kind, f.Value, f.Unit)).ToList(),
            key,
            key2,
            critical,
            entities,
            () => Phrase(definition, sense, plain));
    }

    /// <summary>
    /// Frase canônica (nível 2): as características presentes na ordem declarada, <c>rótulo: valor[ unidade]</c>,
    /// separadas por "; " (faixas com travessão: <c>2–4 blocos</c>); depois os trechos de <c>Describe</c>.
    /// </summary>
    private string Phrase(ReflexDefinition definition, object sense, List<(string Name, string Label, string Kind, string Value, string? Unit)> features) =>
        JoinPhrase(
            features.Select(f => (f.Label, f.Kind, f.Value, f.Unit)),
            definition.Describers.Select(describe => Safe(() => describe(sense), "Describe")));

    /// <summary>
    /// A frase canônica de uma situação, pela mesma regra do runner (para testes e ferramentas; exceções do script
    /// passam direto).
    /// </summary>
    internal static string CanonicalPhrase(ReflexDefinition definition, object sense) =>
        JoinPhrase(
            definition.Features
                .Select(f => (f.Label, f.Kind, Value: f.Evaluate(sense), f.Unit))
                .Where(f => !string.IsNullOrEmpty(f.Value))
                .Select(f => (f.Label, f.Kind, f.Value!, f.Unit)),
            definition.Describers.Select(describe => describe(sense)));

    private static string JoinPhrase(IEnumerable<(string Label, string Kind, string Value, string? Unit)> features, IEnumerable<string?> extras)
    {
        var parts = features.Select(f =>
        {
            var value = f.Kind == LearningFeatureKinds.Buckets ? BucketText(f.Value) : f.Value;
            return f.Unit is null ? $"{f.Label}: {value}" : $"{f.Label}: {value} {f.Unit}";
        }).ToList();
        parts.AddRange(extras.Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e!.Trim()));
        return string.Join("; ", parts);
    }

    /// <summary><c>2-4</c> → <c>2–4</c> (o hífen do sinal de um número negativo fica).</summary>
    private static string BucketText(string bucket)
    {
        var index = bucket.IndexOf('-', 1);
        return index > 0 && bucket[index - 1] != '<' ? string.Concat(bucket.AsSpan(0, index), "–", bucket.AsSpan(index + 1)) : bucket;
    }

    private static string BuildKey(IReadOnlyList<string> names, List<(string Name, string Label, string Kind, string Value, string? Unit)> features) =>
        string.Join("|", names.Select(n => n + "=" + (features.FirstOrDefault(f => f.Name == n).Value ?? "-")));

    private Dictionary<string, string?> Mask(ReflexDefinition definition, object sense, long nowTs)
    {
        var forbidden = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in definition.Forbids)
        {
            if (rule.When is null || Safe(() => rule.When(sense), $"Forbid({rule.Action})"))
            {
                forbidden.Add(rule.Action);
            }
        }

        var mask = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var action in definition.Actions)
        {
            string? blocked = null;
            if (action.Name != ReflexDefinition.Idle)
            {
                if (forbidden.Contains(action.Name))
                {
                    blocked = "proibido";
                }
                else if (action.When is { } when && !Safe(() => when(sense), $"ação {action.Name}: When"))
                {
                    blocked = "condição";
                }
                else if (action.Cooldown > TimeSpan.Zero && _lastRun.TryGetValue(action.Name, out var last)
                         && Stopwatch.GetElapsedTime(last, nowTs) < action.Cooldown)
                {
                    blocked = "intervalo";
                }
            }

            mask[action.Name] = blocked;
        }

        return mask;
    }

    private ActionDefinition? FindForced(ReflexDefinition definition, object sense, Dictionary<string, string?> mask)
    {
        foreach (var rule in definition.Forces)
        {
            if (mask.GetValueOrDefault(rule.Action) == "proibido" || Find(definition, rule.Action) is not { } action)
            {
                continue;
            }

            if (rule.When is null || Safe(() => rule.When(sense), $"Force({rule.Action})"))
            {
                return action;
            }
        }

        return null;
    }

    private Tactic? ValidTactic(Situation situation, Dictionary<string, string?> mask, long nowTs)
    {
        if (_tactic is { } tactic && nowTs < tactic.Until && tactic.Key == situation.Key2 && mask.GetValueOrDefault(tactic.Action) is null)
        {
            return tactic;
        }

        return null;
    }

    // ------------------------------------------------------------------ nível 2

    private void RequestChoice(ReflexDefinition definition, Situation situation, Dictionary<string, string?> mask, long nowTs, CancellationToken token)
    {
        if (definition.Choose is not { } choose || _chooser is not { } chooser || _pending is not null || situation.Key2 == _lastRequestedKey)
        {
            return;
        }

        if (_lastCallAt != 0 && Stopwatch.GetElapsedTime(_lastCallAt, nowTs).TotalSeconds < 1 / choose.MaxPerSecond)
        {
            return;
        }

        bool available;
        try
        {
            available = chooser.IsAvailable(choose.Model);
        }
        catch (Exception)
        {
            available = false;
        }

        if (!available)
        {
            return;
        }

        _lastRequestedKey = situation.Key2;
        _lastCallAt = nowTs;
        var options = definition.Actions
            .Where(a => mask.GetValueOrDefault(a.Name) is null)
            .Select(a => new ReflexOption(a.Name, a.Description))
            .ToList();
        var exploration = situation.Critical ? ReflexExploration.Off : _learning.Training ? ReflexExploration.Training : ReflexExploration.Auto;
        var request = new ReflexChoiceRequest(
            _learning.Task, situation.Phrase(), options, exploration, choose.Deadline, choose.Model, choose.SessionOfBrain, choose.Role);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(choose.Deadline + TimeSpan.FromSeconds(2));
        Task<ReflexChoice?> task;
        try
        {
            task = chooser.ChooseAsync(request, cts.Token) ?? System.Threading.Tasks.Task.FromResult<ReflexChoice?>(null);
        }
        catch (Exception ex)
        {
            cts.Dispose();
            _learning.NoteLevel2(0, onTime: false, ex.Message);
            return;
        }

        var pending = new PendingChoice(task, nowTs, situation.Key2, cts);
        _ = task.ContinueWith(_ => pending.CompletedAt = Stopwatch.GetTimestamp(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        _pending = pending;
    }

    private void HandlePendingChoice(
        ScriptContext ctx,
        ReflexDefinition definition,
        object sense,
        Situation situation,
        Dictionary<string, string?> mask,
        bool forced,
        DateTimeOffset now,
        long nowTs,
        CancellationToken token)
    {
        if (_pending is not { } pending || !pending.Task.IsCompleted || definition.Choose is not { } choose)
        {
            return;
        }

        _pending = null;
        var completedAt = pending.CompletedAt != 0 ? pending.CompletedAt : nowTs;
        var latency = Stopwatch.GetElapsedTime(pending.Started, completedAt).TotalMilliseconds;
        ReflexChoice? result = null;
        string? error = null;
        if (pending.Task.IsCompletedSuccessfully)
        {
            result = pending.Task.Result;
        }
        else
        {
            error = pending.Task.Exception?.GetBaseException().Message ?? "sem resposta no prazo";
        }

        pending.Cts.Dispose();
        if (result is null)
        {
            _learning.NoteLevel2(latency, onTime: false, error ?? "sem resposta");
            return;
        }

        var late = result.Late || latency > choose.Deadline.TotalMilliseconds;
        var action = Find(definition, result.Chosen);
        var reason = late ? "atrasou"
            : action is null ? "ação desconhecida"
            : situation.Key2 != pending.Key ? "a situação mudou"
            : forced ? "emergência"
            : mask.GetValueOrDefault(result.Chosen) is { } blocked ? $"ação bloqueada ({blocked})"
            : null;
        _learning.NoteLevel2(latency, onTime: !late, null);
        if (reason is not null)
        {
            RecordDecision(definition, result.Chosen, action, sense, situation, level: 2, null, result.Explored, result.DecisionId,
                result.Probabilities, result.LlmProbabilities, now, executed: false, note: reason);
            return;
        }

        _tactic = new Tactic(result.Chosen, nowTs + ToTicks(choose.Tactic), pending.Key, now + choose.Tactic, result.Probabilities, result.LlmProbabilities);
        var canSwitch = nowTs >= _busyUntil || _currentDefinition?.Interruptible != false;
        if (canSwitch && action!.Name != ReflexDefinition.Idle && (action.Name != _currentAction || nowTs >= _busyUntil))
        {
            Execute(ctx, action, sense, nowTs, token);
        }
        else if (action!.Name == ReflexDefinition.Idle)
        {
            _currentAction = ReflexDefinition.Idle;
            _currentDefinition = action;
        }

        RecordDecision(definition, result.Chosen, action, sense, situation, level: 2, null, result.Explored, result.DecisionId,
            result.Probabilities, result.LlmProbabilities, now, executed: true, note: null);
    }

    // ------------------------------------------------------------------ ações e decisões

    private void Execute(ScriptContext ctx, ActionDefinition action, object sense, long nowTs, CancellationToken token)
    {
        var previous = _actionCts;
        _actionCts = null;
        Cancel(previous);
        _currentAction = action.Name;
        _currentDefinition = action;
        _busyUntil = nowTs + ToTicks(action.Duration);
        _lastRun[action.Name] = nowTs;
        if (action.Name != ReflexDefinition.Idle)
        {
            var until = nowTs + ToTicks(action.Duration > Calm ? action.Duration : Calm);
            if (until > Volatile.Read(ref _activeUntil))
            {
                Volatile.Write(ref _activeUntil, until);
            }
        }

        if (action.Run is not { } run)
        {
            return;
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        _actionCts = cts;
        Task task;
        try
        {
            task = run(ctx, sense, cts.Token) ?? System.Threading.Tasks.Task.CompletedTask;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _component.ReportError($"reflexo '{Name}': ação {action.Name}", ex);
            return;
        }

        if (!task.IsCompleted)
        {
            _ = ObserveActionAsync(task, action.Name, cts);
        }
        else if (task.IsFaulted && task.Exception?.GetBaseException() is { } error)
        {
            _component.ReportError($"reflexo '{Name}': ação {action.Name}", error);
        }
    }

    private async Task ObserveActionAsync(Task task, string action, CancellationTokenSource cts)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _component.ReportError($"reflexo '{Name}': ação {action}", ex);
        }
    }

    private void RecordDecision(
        ReflexDefinition definition,
        string actionName,
        ActionDefinition? action,
        object sense,
        Situation situation,
        int level,
        LearningChoice? choice,
        bool explored,
        string? motorId,
        IReadOnlyDictionary<string, double>? probabilities,
        IReadOnlyDictionary<string, double>? llmProbabilities,
        DateTimeOffset now,
        bool executed,
        string? note)
    {
        var target = action?.Target is { } targetOf ? Safe(() => targetOf(sense), $"ação {actionName}: Target") : null;
        var why = choice is not null && choice.Action == actionName ? choice.Why : _learning.Why(actionName, situation.FeatureKeys);
        var names = definition.Actions.Select(a => a.Name).ToList();
        var record = new LearningDecisionRecord
        {
            At = now,
            Level = level,
            Action = actionName,
            Explored = explored,
            Epsilon = choice?.Epsilon ?? 0,
            Key = situation.Key,
            Features = situation.Features.Select(f => new LearningNamedValue(f.Name, f.Value)).ToList(),
            Alternatives = names.Select(a => new LearningAlternativeData(
                    a,
                    choice is not null && choice.Scores.TryGetValue(a, out var score) ? ReflexLearning.Finite(score) : null,
                    probabilities is not null && probabilities.TryGetValue(a, out var p) ? p : null,
                    llmProbabilities is not null && llmProbabilities.TryGetValue(a, out var pl) ? pl : null))
                .ToList(),
            Target = string.IsNullOrEmpty(target) ? null : target,
            Entities = [.. situation.Entities],
            Why = why.Select(w => new LearningWeightData(w.Feature, double.IsFinite(w.Weight) ? w.Weight : -LinearLearningModel.MaxWeight)).ToList(),
            MotorDecisionId = motorId,
            Executed = executed,
            Note = note,
        };
        if (executed)
        {
            _learning.Record(record);
        }
        else
        {
            _learning.RecordNotExecuted(record, note ?? "não executada");
        }

        _lastKey = situation.Key;
        _lastDecisionAt = Stopwatch.GetTimestamp();
    }

    private LearningNowInfo BuildNow(
        ReflexDefinition definition,
        Situation situation,
        Dictionary<string, string?> mask,
        LearningChoice choice,
        string decidedBy,
        DateTimeOffset now,
        long nowTs)
    {
        var tactic = ValidTactic(situation, mask, nowTs);
        var scores = definition.Actions.Select(a =>
        {
            var blocked = mask.GetValueOrDefault(a.Name);
            double? score = choice.Scores.TryGetValue(a.Name, out var s) ? ReflexLearning.Finite(s) : null;
            double? prob = tactic?.Probabilities is { } p && p.TryGetValue(a.Name, out var pv) ? pv : null;
            double? probLlm = tactic?.LlmProbabilities is { } pl && pl.TryGetValue(a.Name, out var plv) ? plv : null;
            return new LearningActionScore(a.Name, score, blocked is null, blocked, prob, probLlm);
        }).ToList();
        return new LearningNowInfo(
            now.ToUnixTimeMilliseconds(),
            decidedBy,
            CurrentAction(nowTs),
            TacticUntil(),
            situation.Critical,
            situation.Key,
            situation.Features.Select(f => new LearningFeatureValue(f.Name, f.Label, f.Value)).ToList(),
            scores);
    }

    private string? CurrentAction(long nowTs) =>
        _currentAction is null ? null : nowTs < _busyUntil || _tactic is not null ? _currentAction : ReflexDefinition.Idle;

    private long? TacticUntil() => _tactic?.UntilTime.ToUnixTimeMilliseconds();

    // ------------------------------------------------------------------ impactos

    private void AccumulateContinuous(ReflexDefinition definition, object sense, double dt, DateTimeOffset now, long nowTs)
    {
        if (dt > 0)
        {
            dt = Math.Min(dt, 1);
            foreach (var impact in definition.Impacts)
            {
                if (impact.While is { } condition && _learning.ImpactEnabled(impact.Id) && Safe(() => condition(sense), $"impacto {impact.Id}"))
                {
                    _continuous[impact.Id] = _continuous.GetValueOrDefault(impact.Id) + dt;
                }
            }
        }

        if (_lastContinuousFlush == 0)
        {
            _lastContinuousFlush = nowTs;
            return;
        }

        if (Stopwatch.GetElapsedTime(_lastContinuousFlush, nowTs) < ContinuousFlush)
        {
            return;
        }

        foreach (var (id, seconds) in _continuous)
        {
            if (seconds > 0)
            {
                _learning.Occur(id, seconds, null, null, now);
            }
        }

        _continuous.Clear();
        _lastContinuousFlush = nowTs;
    }

    private void DrainEvents(ScriptContext ctx, ReflexDefinition definition)
    {
        _ = ctx;
        for (var i = 0; i < MaxEventsPerDrain && _events.Reader.TryRead(out var pending); i++)
        {
            foreach (var impact in definition.Impacts)
            {
                if (impact.EventType is not { } type || !EventCatalog.Matches(type, pending.Event.Type) || !_learning.ImpactEnabled(impact.Id))
                {
                    continue;
                }

                string? other;
                double amount;
                try
                {
                    if (!Applies(definition, impact, pending.Event, out other, out amount))
                    {
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    _component.ReportError($"reflexo '{Name}': impacto {impact.Id}", ex);
                    continue;
                }

                // Crédito causal: as entidades do impacto são a Source e a Target do evento.
                var detail = other is null ? null : TypeOf(other) is { } t ? $"{t} {other}" : other;
                _learning.Occur(impact.Id, amount, [pending.Event.SourceId, pending.Event.TargetId], detail, pending.ReceivedAt);
            }
        }
    }

    /// <summary>
    /// O evento conta para o impacto (§9.1)? <c>Victim</c> testa a Source; <c>Attacker</c>, a Target. A OUTRA entidade
    /// (para <c>TargetCategory</c>/<c>TargetType</c>): com só <c>Attacker</c> declarado, a Source (tipo em
    /// <c>data["type"]</c>); senão, a Target (tipo em <c>data["attacker_type"]</c>, <c>["killer_type"]</c> ou
    /// <c>["target_type"]</c>, nessa ordem). Sem o tipo nos dados, o último visto no estado da entidade. Valor:
    /// <c>PerAmount × data[chave]</c> (teto <c>Max</c>) ou <c>Value</c>.
    /// </summary>
    private bool Applies(ReflexDefinition definition, ImpactDefinition impact, GameEvent e, out string? other, out double amount)
    {
        other = null;
        amount = 0;
        var source = e.SourceId;
        var target = e.TargetId;
        if (impact.Victim is { } v && !IsWho(v, source))
        {
            return false;
        }

        if (impact.Attacker is { } a && !IsWho(a, target))
        {
            return false;
        }

        var otherIsSource = impact.Attacker is not null && impact.Victim is null;
        var otherId = otherIsSource ? source : target;
        other = string.IsNullOrEmpty(otherId) ? null : otherId;
        var otherType = otherIsSource
            ? FirstText(e, "type") ?? (other is null ? null : TypeOf(other))
            : FirstText(e, "attacker_type", "killer_type", "target_type") ?? (other is null ? null : TypeOf(other));
        if (impact.TargetCategory is { } category)
        {
            var actual = otherType is null || definition.Categorize is null ? null : definition.Categorize(otherType);
            if (!string.Equals(actual, category, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (impact.TargetType is { } wanted)
        {
            if (otherType is null || !(string.Equals(otherType, wanted, StringComparison.OrdinalIgnoreCase)
                                       || otherType.EndsWith(":" + wanted, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        if (impact.Where is { } where && !where(e))
        {
            return false;
        }

        amount = impact.PerAmount is not null ? e.GetDouble(impact.AmountKey) ?? 0 : 1;
        return amount != 0 && double.IsFinite(amount);
    }

    private static string? FirstText(GameEvent e, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (e.GetString(key) is { Length: > 0 } text)
            {
                return text;
            }
        }

        return null;
    }

    /// <summary><c>Player</c> = qualquer jogador que não seja o dono; <c>Other</c> = nenhum dos anteriores.</summary>
    private bool IsWho(Who who, string id) => who == Who.Any || (RoleOf(id) is { } role && role == who);

    private Who? RoleOf(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }

        if (id == _selfId)
        {
            return Who.Self;
        }

        if (id == _ownerId)
        {
            return Who.Owner;
        }

        if (_allies.Contains(id))
        {
            return Who.Ally;
        }

        return _entities.TryGetValue(id, out var info) && info.IsPlayer ? Who.Player : Who.Other;
    }

    private string? TypeOf(string id) => _entities.TryGetValue(id, out var info) ? info.Type : null;

    /// <summary>
    /// Guarda o tipo das entidades: do estado da entidade no evento, ou dos dados (<c>type</c> = da Source;
    /// <c>attacker_type</c>/<c>killer_type</c>/<c>target_type</c> = da Target).
    /// </summary>
    private void Remember(GameEvent e)
    {
        if (e.Entity is { } state && state.Ref?.Id is { Length: > 0 } id && !string.IsNullOrEmpty(state.Type))
        {
            Put(id, state.Type, state.Tags.Contains("player"));
        }

        if (e.SourceId.Length > 0 && FirstText(e, "type", "source_type") is { } sourceType)
        {
            Put(e.SourceId, sourceType, null);
        }

        if (e.TargetId.Length > 0 && FirstText(e, "attacker_type", "killer_type", "target_type") is { } targetType)
        {
            Put(e.TargetId, targetType, null);
        }
    }

    private void Put(string id, string type, bool? player)
    {
        if (_entities.Count >= MaxEntities && !_entities.ContainsKey(id))
        {
            _entities.Clear();
        }

        var isPlayer = player ?? (type.Equals("player", StringComparison.OrdinalIgnoreCase) || type.EndsWith(":player", StringComparison.OrdinalIgnoreCase));
        _entities[id] = new EntityInfo(type, isPlayer);
    }

    // ------------------------------------------------------------------ ajudantes

    private static ActionDefinition? Find(ReflexDefinition definition, string name) =>
        definition.Actions.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.Ordinal));

    private T? Safe<T>(Func<T> call, string what)
    {
        try
        {
            return call();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _component.ReportError($"reflexo '{Name}': {what}", ex);
            return default;
        }
    }

    private bool Safe(Func<bool> call, string what) => Safe<bool>(call, what);

    private void Succeeded()
    {
        if (Interlocked.Exchange(ref _consecutiveErrors, 0) >= ErrorsBeforeSafeMode)
        {
            _log.Info($"reflexo '{Name}': tique bom de novo; volta a decidir com o aprendizado.");
        }
    }

    private void Failure(string phase, Exception exception)
    {
        _component.ReportError($"reflexo '{Name}': {phase}", exception);
        var errors = Interlocked.Increment(ref _consecutiveErrors);
        if (errors == ErrorsBeforeSafeMode)
        {
            _log.Warn($"reflexo '{Name}': {ErrorsBeforeSafeMode} erros seguidos; decide só pelo bom senso até um tique dar certo.");
        }
        else if (errors == ErrorsBeforeBackoff)
        {
            _log.Warn($"reflexo '{Name}': {ErrorsBeforeBackoff} erros seguidos; o intervalo dobra (até {MaxBackoff.TotalSeconds:0} s).");
        }
    }

    private TimeSpan CurrentInterval()
    {
        var interval = TimeSpan.FromMilliseconds(_spec.TickMs);
        var errors = Volatile.Read(ref _consecutiveErrors);
        if (errors < ErrorsBeforeBackoff)
        {
            return interval;
        }

        var factor = Math.Pow(2, Math.Min(errors - ErrorsBeforeBackoff + 1, 16));
        var cap = interval > MaxBackoff ? interval : MaxBackoff;
        return TimeSpan.FromMilliseconds(Math.Min(interval.TotalMilliseconds * factor, cap.TotalMilliseconds));
    }

    private void WarnIfSlow(TimeSpan elapsed)
    {
        if (elapsed.TotalMilliseconds <= Math.Max(_spec.TickMs * 2, 250))
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var last = Interlocked.Read(ref _lastSlowWarning);
        if (last != 0 && Stopwatch.GetElapsedTime(last, now) < SlowWarningInterval)
        {
            return;
        }

        Interlocked.Exchange(ref _lastSlowWarning, now);
        _log.Warn($"reflexo '{Name}': um tique levou {elapsed.TotalMilliseconds:0} ms (ritmo {_spec.TickMs} ms). Perceber deve ser rápido e as "
                  + "ações só disparam o comando (sem esperar terminar). (aviso no máximo 1 vez por minuto)");
    }

    private void Cancel(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException ex)
        {
            _log.Warn($"reflexo '{Name}': erro em callbacks de cancelamento: {ex.InnerException?.Message ?? ex.Message}");
        }
    }

    private static long ToTicks(TimeSpan span) => (long)(span.TotalSeconds * Stopwatch.Frequency);

    private readonly record struct PendingEvent(GameEvent Event, DateTimeOffset ReceivedAt);

    private readonly record struct EntityInfo(string Type, bool IsPlayer);

    private sealed record SituationFeature(string Name, string Label, string Kind, string Value, string? Unit);

    /// <summary>O que foi percebido num tique (só dados; a frase é montada só se o nível 2 for chamado).</summary>
    private sealed class Situation(
        IReadOnlyList<SituationFeature> features,
        string key,
        string key2,
        bool critical,
        IReadOnlyList<string> entities,
        Func<string> phrase)
    {
        public IReadOnlyList<SituationFeature> Features { get; } = features;

        public IReadOnlyList<string> FeatureKeys { get; } = features.Select(f => LearningNames.Key(f.Name, f.Value)).ToList();

        public string Key { get; } = key;

        public string Key2 { get; } = key2;

        public bool Critical { get; } = critical;

        public IReadOnlyList<string> Entities { get; } = entities;

        public string Phrase() => phrase();
    }

    /// <summary>A tática do nível 2 em vigor.</summary>
    private sealed record Tactic(
        string Action,
        long Until,
        string Key,
        DateTimeOffset UntilTime,
        IReadOnlyDictionary<string, double>? Probabilities,
        IReadOnlyDictionary<string, double>? LlmProbabilities);

    /// <summary>Um pedido ao nível 2 em andamento.</summary>
    private sealed class PendingChoice(Task<ReflexChoice?> task, long started, string key, CancellationTokenSource cts)
    {
        private long _completedAt;

        public Task<ReflexChoice?> Task { get; } = task;

        public long Started { get; } = started;

        public string Key { get; } = key;

        public CancellationTokenSource Cts { get; } = cts;

        public long CompletedAt
        {
            get => Volatile.Read(ref _completedAt);
            set => Volatile.Write(ref _completedAt, value);
        }
    }
}
