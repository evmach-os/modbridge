using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using ModBridge.Ai;
using ModBridge.Llm;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Dados de um <c>[Brain]</c> copiados na carga (só texto e números: nada do script).</summary>
internal sealed class BrainSpec
{
    public required string Name { get; init; }

    public required string TypeName { get; init; }

    public required string File { get; init; }

    public string? Profile { get; init; }

    public int EveryMs { get; init; }

    public string[] WakeOn { get; init; } = [];

    public int MaxCallsPerMinute { get; init; }

    public bool StartEnabled { get; init; }

    public bool DryRun { get; init; }

    public string? Description { get; init; }
}

/// <summary>
/// Executa um cérebro (§4.2 do IA-CONTRACTS): um laço próprio por cérebro, ligado à versão do projeto. Gatilhos
/// <c>start</c>, <c>timer</c> (<c>EveryMs</c>), <c>event</c> (<c>WakeOn</c>) e <c>manual</c> (<c>Wake</c>), sem
/// fila: o que chega durante um ciclo vira "pendente" (o mais recente; evento/manual &gt; timer) e roda logo depois.
/// Um evento de <c>WakeOn</c> enquanto a IA pensa cancela a chamada e começa o ciclo novo; <c>ActAsync</c> só é
/// cancelado pela parada. Com o nível 4 ligado, o evento de <c>WakeOn</c> também avisa o motor de reflexão de que há
/// conversa (<see cref="ReflectionEngine.Conversation"/>: a reflexão em curso larga o motor-llm) até o fim do ciclo.
/// Depois de <see cref="CloseAsync"/> não referencia mais nada do script.
/// </summary>
internal sealed class BrainRunner
{
    private const int ErrorsBeforeBackoff = 5;
    private const int MaxDecisionLength = 4000;
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BackoffBase = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan WarningInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ReadyWaitCap = TimeSpan.FromSeconds(10);

    private readonly ProjectHost _host;
    private readonly ProjectComponent _component;
    private readonly BrainSpec _spec;
    private readonly IScriptLog _log;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly Queue<long> _calls = new();
    private readonly EventPattern[] _wakeOn;

    // Opções próprias (resolver próprio) por cérebro e versão: o cache de metadados do System.Text.Json morre com a
    // versão e não segura os tipos do script (mesma regra do ScriptState). Mesmo formato do LlmJson.Options.
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        Converters = { new JsonStringEnumConverter() },
    };

    private IBrainDriver? _driver;
    private Task _ready = Task.CompletedTask;
    private CancellationTokenSource? _runCts;
    private CancellationTokenSource? _thinkCts;
    private Task? _loop;
    private ReflectionEngine? _reflection;
    private BrainTrigger? _pending;
    private bool _enabled;
    private bool _dryRun;
    private bool _closed;
    private long _cycles;
    private DateTimeOffset? _lastCycleAt;
    private string? _lastOutcome;
    private string? _lastDecision;
    private long _lastCycleStart;
    private long _nextTimerAt = long.MaxValue;
    private long _earliestNextCycle;
    private int _consecutiveErrors;
    private long _lastAiWarning;

    public BrainRunner(ProjectHost host, ProjectComponent component, BrainSpec spec, IBrainDriver driver, IScriptLog log)
    {
        _host = host;
        _component = component;
        _spec = spec;
        _driver = driver;
        _log = log;
        _dryRun = spec.DryRun;
        _wakeOn = spec.WakeOn
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .Select(w => new EventPattern(w.Trim(), null))
            .ToArray();
    }

    /// <summary>Nome do cérebro.</summary>
    public string Name => _spec.Name;

    /// <summary>Começa sozinho com o projeto?</summary>
    public bool StartEnabled => _spec.StartEnabled;

    /// <summary>Origem e tag no rastro de IA.</summary>
    private string Source => "cérebro:" + _spec.Name;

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

    /// <summary>Retrato para listas (Studio, <c>ctx.Brains.List()</c>).</summary>
    public BrainInfo GetInfo()
    {
        lock (_lock)
        {
            return new BrainInfo(
                _spec.Name,
                _spec.TypeName,
                _spec.File,
                _spec.Profile,
                _spec.EveryMs,
                _spec.WakeOn,
                _enabled,
                _dryRun,
                _cycles,
                _lastCycleAt,
                _lastOutcome,
                _lastDecision,
                _spec.Description);
        }
    }

    /// <summary>Os ciclos esperam <paramref name="ready"/> (início dos outros componentes) antes de começar.</summary>
    public void SetReady(Task ready)
    {
        lock (_lock)
        {
            _ready = ready;
        }
    }

    /// <summary>Liga o cérebro (nada se já está ligado ou fechado).</summary>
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
            _pending = new BrainTrigger(BrainTriggerKinds.Start, null, null);

            // Começo limpo: sem recuo por erros antigos; o timer volta a contar do primeiro ciclo.
            _consecutiveErrors = 0;
            _earliestNextCycle = 0;
            _nextTimerAt = long.MaxValue;
            _loop = Task.Run(() => RunAsync(previous, cts));
        }

        _log.Debug($"cérebro '{Name}' iniciado.");
    }

    /// <summary>Desliga o cérebro: cancela o ciclo em andamento; o laço chama OnStopAsync ao sair.</summary>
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
            _pending = null;
            cts = _runCts;
            _runCts = null;
        }

        Cancel(cts);
        _log.Debug($"cérebro '{Name}' parado.");
    }

    /// <summary>Dispara um ciclo <c>manual</c> (pendente se houver um ciclo rodando).</summary>
    public void Wake(string? reason)
    {
        lock (_lock)
        {
            if (!_enabled)
            {
                _log.Debug($"cérebro '{Name}' está parado: Wake ignorado.");
                return;
            }

            Offer(new BrainTrigger(BrainTriggerKinds.Manual, null, reason));
        }

        Signal();
    }

    /// <summary>Liga/desliga o "só registrar".</summary>
    public void SetDryRun(bool on)
    {
        lock (_lock)
        {
            _dryRun = on;
        }
    }

    /// <summary>Evento despachado: se casa com <c>WakeOn</c>, vira gatilho (e interrompe a IA que está pensando).</summary>
    public void OnEvent(GameEvent e)
    {
        if (_wakeOn.Length == 0 || !Matches(e))
        {
            return;
        }

        IBrainDriver? driver;
        lock (_lock)
        {
            driver = _driver;
        }

        if (driver is not null && _component.Context is { } ctx)
        {
            try
            {
                if (!driver.ShouldWake(ctx, e))
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                _component.ReportError($"cérebro '{Name}': ShouldWake", ex);
                return;
            }
        }

        CancellationTokenSource? thinking;
        lock (_lock)
        {
            if (!_enabled)
            {
                return;
            }

            Offer(new BrainTrigger(BrainTriggerKinds.Event, e, null));
            thinking = _thinkCts;
        }

        // A conversa vem antes da reflexão (ReflectionOptions.YieldToConversation): a do nível 4 em curso larga o motor.
        Volatile.Read(ref _reflection)?.Conversation(true);
        Cancel(thinking);
        Signal();
    }

    /// <summary>
    /// Para de vez (parada/recarga do projeto): cancela, espera o laço (com OnStopAsync) até o tempo dado e solta o
    /// cérebro do script.
    /// </summary>
    public async Task CloseAsync(TimeSpan timeout)
    {
        CancellationTokenSource? cts;
        Task? loop;
        lock (_lock)
        {
            _closed = true;
            _enabled = false;
            _pending = null;
            cts = _runCts;
            _runCts = null;
            loop = _loop;
        }

        Cancel(cts);
        if (loop is not null)
        {
            // O laço ainda chama OnStopAsync (com o mesmo teto): espera os dois.
            var limit = timeout + timeout + TimeSpan.FromSeconds(1);
            if (!await ScriptRunner.CompletesWithinAsync(loop, limit).ConfigureAwait(false))
            {
                _log.Warn(
                    $"cérebro '{Name}' não parou em {limit.TotalSeconds:0.#} s (respeite o CancellationToken em ActAsync); "
                    + "a versão antiga pode demorar a ser descarregada.");
            }
        }

        lock (_lock)
        {
            _driver = null;
            _loop = null;
            _ready = Task.CompletedTask;
        }
    }

    // ------------------------------------------------------------------ laço

    private async Task RunAsync(Task? previous, CancellationTokenSource cts)
    {
        var token = cts.Token;
        ScriptContext? ctx = null;
        IBrainDriver? driver = null;
        ReflectionEngine? reflection = null;
        var started = false;
        try
        {
            if (previous is not null)
            {
                // Um Stop seguido de Start: o laço anterior termina (OnStopAsync) antes do novo começar.
                await previous.ConfigureAwait(false);
            }

            await WaitReadyAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            ctx = _component.Context;
            lock (_lock)
            {
                driver = _driver;
            }

            if (ctx is null || driver is null)
            {
                return;
            }

            driver.Attach(ctx);
            try
            {
                await driver.StartAsync(ctx, token).ConfigureAwait(false);
                started = true;

                // Nível 4 (NIVEL-4-E-PLANOS §9.2): com Reflection não nulo, o motor de reflexão acompanha os planos.
                reflection = ReflectionSetup.Start(_host, _component, ctx, driver, _spec.Name, _spec.Profile, _log);
                Volatile.Write(ref _reflection, reflection);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _component.ReportError($"cérebro '{Name}': OnStartAsync", ex);
                _log.Error($"cérebro '{Name}': OnStartAsync falhou; o cérebro fica parado (salve um arquivo ou inicie de novo).");
                lock (_lock)
                {
                    if (ReferenceEquals(_runCts, cts))
                    {
                        _enabled = false;
                        _runCts = null;
                        _pending = null;
                    }
                }

                return;
            }

            while (!token.IsCancellationRequested)
            {
                var trigger = await WaitForTriggerAsync(token).ConfigureAwait(false);
                await RunCycleAsync(ctx, driver, trigger, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _log.Error($"laço do cérebro '{Name}' terminou com erro inesperado: {ex.Message}");
        }
        finally
        {
            if (reflection is not null)
            {
                // Antes do OnStopAsync: o motor segura delegates do cérebro (fala, descrição).
                Interlocked.CompareExchange(ref _reflection, null, reflection);
                await ReflectionSetup.StopAsync(reflection).ConfigureAwait(false);
            }

            if (started && ctx is not null && driver is not null)
            {
                await RunOnStopAsync(ctx, driver).ConfigureAwait(false);
            }

            lock (_lock)
            {
                if (ReferenceEquals(_runCts, cts))
                {
                    // Saiu sozinho (erro inesperado): fica desligado.
                    _enabled = false;
                    _runCts = null;
                }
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
            _log.Debug($"cérebro '{Name}': os outros componentes ainda não terminaram OnStart; começando assim mesmo.");
        }
    }

    private async Task RunOnStopAsync(ScriptContext ctx, IBrainDriver driver)
    {
        var timeout = _host.StopTimeout;
        try
        {
            var task = driver.StopAsync(ctx);
            if (!await ScriptRunner.CompletesWithinAsync(task, timeout).ConfigureAwait(false))
            {
                _log.Warn($"cérebro '{Name}': OnStopAsync passou de {timeout.TotalSeconds:0.#} s; seguindo sem esperar.");
            }
            else
            {
                await task.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _component.ReportError($"cérebro '{Name}': OnStopAsync", ex);
        }
        finally
        {
            driver.Attach(null);
        }
    }

    /// <summary>Espera o próximo gatilho: pendente (evento/manual/start) ou o timer, respeitando o recuo por erros.</summary>
    private async Task<BrainTrigger> WaitForTriggerAsync(CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            TimeSpan delay;
            lock (_lock)
            {
                var now = Stopwatch.GetTimestamp();
                if (now >= _earliestNextCycle)
                {
                    if (_pending is { } pending)
                    {
                        _pending = null;
                        return pending;
                    }

                    if (_nextTimerAt != long.MaxValue && now >= _nextTimerAt)
                    {
                        return new BrainTrigger(BrainTriggerKinds.Timer, null, null);
                    }
                }

                var target = _pending is not null ? _earliestNextCycle : Math.Max(_earliestNextCycle, _nextTimerAt);
                delay = target == long.MaxValue
                    ? Timeout.InfiniteTimeSpan
                    : Max(Stopwatch.GetElapsedTime(now, target), TimeSpan.FromMilliseconds(1));
            }

            await _signal.WaitAsync(delay, token).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------ ciclo

    private async Task RunCycleAsync(ScriptContext ctx, IBrainDriver driver, BrainTrigger trigger, CancellationToken token)
    {
        // Um reflexo agindo (perigo imediato) tem prioridade: o cérebro espera ele soltar a vez antes de pensar.
        await ctx.Reflexes.WaitForBrainAsync(Name, token).ConfigureAwait(false);
        var startedAt = Stopwatch.GetTimestamp();
        long number;
        lock (_lock)
        {
            number = ++_cycles;
            _lastCycleStart = startedAt;
        }

        var cycle = new BrainCycle(number, trigger, DateTimeOffset.Now, Name);
        var result = new CycleResult();
        try
        {
            await RunStepsAsync(ctx, driver, cycle, result, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            result.Outcome = BrainOutcomes.Cancelled;
            result.Error ??= "o cérebro parou";
        }

        EndCycle(cycle, result, Stopwatch.GetElapsedTime(startedAt));
        if (trigger.Kind == BrainTriggerKinds.Event)
        {
            // Fim da conversa (a não ser que já haja outra mensagem esperando): a reflexão do nível 4 pode voltar.
            bool more;
            lock (_lock)
            {
                more = _pending is { Kind: BrainTriggerKinds.Event };
            }

            if (!more)
            {
                Volatile.Read(ref _reflection)?.Conversation(false);
            }
        }
    }

    private async Task RunStepsAsync(ScriptContext ctx, IBrainDriver driver, BrainCycle cycle, CycleResult result, CancellationToken token)
    {
        // 1) Pensar agora?
        try
        {
            if (!driver.ShouldThink(ctx, cycle))
            {
                result.Outcome = BrainOutcomes.Skipped;
                return;
            }
        }
        catch (Exception ex) when (!IsStopping(ex, token))
        {
            ScriptFailure("ShouldThink", ex, result);
            return;
        }

        // 2) Percepção (código do script: system, Perceive e ferramentas).
        var perception = new Perception(ctx, cycle);
        string systemPrompt;
        GameToolset? tools = null;
        try
        {
            systemPrompt = driver.GetSystemPrompt();
            driver.Perceive(perception, cycle);
            if (!perception.IsSkipped && driver.UsesTools)
            {
                tools = driver.GetTools(ctx);
            }
        }
        catch (Exception ex) when (!IsStopping(ex, token))
        {
            ScriptFailure("Perceive", ex, result);
            return;
        }

        if (perception.IsSkipped)
        {
            result.Outcome = BrainOutcomes.Skipped;
            return;
        }

        // 3) Limite de chamadas.
        if (!TryTakeCallSlot())
        {
            result.Outcome = BrainOutcomes.RateLimited;
            result.Error = $"limite de {_spec.MaxCallsPerMinute} chamada(s) à IA por minuto";
            return;
        }

        // 4) Decisão (cancelável por um evento de WakeOn).
        var dryRun = IsDryRun;
        object? decision = null;
        var hasDecision = false;
        Exception? aiError = null;
        var thinkStart = Stopwatch.GetTimestamp();
        var thinkCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (_lock)
        {
            _thinkCts = thinkCts;
        }

        try
        {
            var request = BuildRequest(ctx, perception, systemPrompt, tools, dryRun);
            var thought = await driver.ThinkAsync(request, perception.VoteProfiles, thinkCts.Token).ConfigureAwait(false);
            decision = thought.Decision;
            result.TraceId = thought.TraceId ?? FindTraceId(cycle.Time);
            hasDecision = decision is not null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (thinkCts.IsCancellationRequested)
        {
            result.Outcome = BrainOutcomes.Cancelled;
            result.Error = "interrompido por um evento novo";
            return;
        }
        catch (AiRateLimitedException ex)
        {
            result.Outcome = BrainOutcomes.RateLimited;
            result.Error = ex.Message;
            return;
        }
        catch (Exception ex)
        {
            aiError = ex;
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_thinkCts, thinkCts))
                {
                    _thinkCts = null;
                }
            }

            thinkCts.Dispose();
            result.ThinkTime = Stopwatch.GetElapsedTime(thinkStart);
        }

        // 5) Sem resposta da IA: Fallback.
        var usedFallback = false;
        if (aiError is not null)
        {
            result.Error = aiError.Message;
            result.TraceId ??= FindTraceId(cycle.Time);
            try
            {
                decision = driver.GetFallback(ctx, cycle, aiError, out hasDecision);
            }
            catch (Exception ex) when (!IsStopping(ex, token))
            {
                WarnAi(aiError, fallback: false);
                ScriptFailure("Fallback", ex, result);
                return;
            }

            WarnAi(aiError, hasDecision);
            if (!hasDecision)
            {
                result.Outcome = BrainOutcomes.NoAction;
                return;
            }

            usedFallback = true;
        }
        else if (!hasDecision)
        {
            result.Outcome = BrainOutcomes.NoAction;
            return;
        }

        result.Decision = Describe(decision);
        if (IsDryRun)
        {
            result.Outcome = BrainOutcomes.DryRun;
            return;
        }

        // 6) Agir (só a parada cancela). Um reflexo que assumiu a vez enquanto a IA pensava age primeiro.
        await ctx.Reflexes.WaitForBrainAsync(Name, token).ConfigureAwait(false);
        var actStart = Stopwatch.GetTimestamp();
        try
        {
            await driver.ActAsync(decision, ctx, cycle, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsStopping(ex, token))
        {
            result.ActTime = Stopwatch.GetElapsedTime(actStart);
            ScriptFailure("ActAsync", ex, result);
            return;
        }

        result.ActTime = Stopwatch.GetElapsedTime(actStart);
        result.Outcome = usedFallback ? BrainOutcomes.Fallback : BrainOutcomes.Acted;
    }

    private AiRequest BuildRequest(ScriptContext ctx, Perception perception, string systemPrompt, GameToolset? tools, bool dryRun)
    {
        var source = Source;
        var request = ctx.AiEnvironment.For(perception.ProfileName ?? _spec.Profile, source).Request();
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            request = request.AppendSystem(systemPrompt);
        }

        request = request.Tag(source);
        request = perception.ApplyTo(request);
        if (tools is not null)
        {
            if (dryRun)
            {
                tools.DryRun = true;
            }

            request = request.WithGameTools(tools);
        }

        return request;
    }

    private void EndCycle(BrainCycle cycle, CycleResult result, TimeSpan total)
    {
        bool startedBackoff;
        lock (_lock)
        {
            _lastCycleAt = cycle.Time;
            _lastOutcome = result.Outcome;
            if (result.Decision is not null)
            {
                _lastDecision = result.Decision;
            }

            var before = _consecutiveErrors;
            if (result.ScriptError)
            {
                _consecutiveErrors++;
            }
            else if (result.Outcome is BrainOutcomes.Acted or BrainOutcomes.DryRun or BrainOutcomes.Skipped
                     or BrainOutcomes.Fallback or BrainOutcomes.NoAction)
            {
                _consecutiveErrors = 0;
            }

            startedBackoff = before < ErrorsBeforeBackoff && _consecutiveErrors >= ErrorsBeforeBackoff;
            Schedule();
        }

        if (startedBackoff)
        {
            _log.Warn(
                $"cérebro '{Name}': {ErrorsBeforeBackoff} erros seguidos; o intervalo dobra (até {MaxBackoff.TotalSeconds:0} s) "
                + "até um ciclo dar certo.");
        }

        var trigger = cycle.Trigger;
        var info = new BrainCycleInfo(
            Name,
            cycle.Number,
            trigger.Kind,
            trigger.Event?.Type,
            result.Outcome,
            result.Decision,
            result.ThinkTime,
            result.ActTime,
            result.Error,
            result.TraceId);
        _log.Debug(
            $"cérebro '{Name}' ciclo #{cycle.Number} ({trigger.Kind}{(trigger.Event is { } e ? " " + e.Type : string.Empty)}) → "
            + $"{result.Outcome} em {total.TotalMilliseconds:0} ms (IA {result.ThinkTime.TotalMilliseconds:0} ms)"
            + (result.Decision is { } d ? $": {Shorten(d, 200)}" : string.Empty)
            + (result.Error is { } err ? $" [{err}]" : string.Empty));
        _host.RaiseBrainCycleCompleted(info);
    }

    /// <summary>Próximo timer e recuo por erros, a partir do início do último ciclo. Precisa de <see cref="_lock"/>.</summary>
    private void Schedule()
    {
        var gap = TimeSpan.Zero;
        if (_consecutiveErrors >= ErrorsBeforeBackoff)
        {
            var baseInterval = _spec.EveryMs > 0 ? TimeSpan.FromMilliseconds(_spec.EveryMs) : BackoffBase;
            var factor = Math.Pow(2, Math.Min(_consecutiveErrors - ErrorsBeforeBackoff + 1, 16));
            var cap = Max(MaxBackoff, baseInterval);
            gap = TimeSpan.FromMilliseconds(Math.Min(baseInterval.TotalMilliseconds * factor, cap.TotalMilliseconds));
        }

        _earliestNextCycle = gap > TimeSpan.Zero ? _lastCycleStart + ToTicks(gap) : 0;
        if (_spec.EveryMs > 0)
        {
            var interval = Max(TimeSpan.FromMilliseconds(_spec.EveryMs), gap);
            _nextTimerAt = _lastCycleStart + ToTicks(interval);
        }
        else
        {
            _nextTimerAt = long.MaxValue;
        }
    }

    // ------------------------------------------------------------------ ajudantes

    private bool IsDryRun
    {
        get
        {
            lock (_lock)
            {
                return _dryRun;
            }
        }
    }

    /// <summary>Guarda o gatilho como pendente (sem fila). Precisa de <see cref="_lock"/>.</summary>
    /// <summary>
    /// Sem fila: fica um gatilho pendente só. Um estímulo do jogo (evento) vale mais que um acordar manual, que vale mais
    /// que o timer; entre iguais, o mais recente. Assim um <c>Wake</c> logo depois de um chat não apaga o chat — o ciclo
    /// roda já de qualquer jeito, mas com o evento (visto no CI: o evento pendente sumia e o Fallback não respondia).
    /// </summary>
    private void Offer(BrainTrigger trigger)
    {
        if (_pending is { } current && Rank(trigger) < Rank(current))
        {
            return;
        }

        _pending = trigger;
    }

    private static int Rank(BrainTrigger trigger) => trigger.Kind switch
    {
        BrainTriggerKinds.Event => 3,
        BrainTriggerKinds.Manual or BrainTriggerKinds.Start => 2,
        _ => 1,
    };

    private void Signal()
    {
        try
        {
            if (_signal.CurrentCount == 0)
            {
                _signal.Release();
            }
        }
        catch (SemaphoreFullException)
        {
            // Já sinalizado.
        }
    }

    private bool Matches(GameEvent e)
    {
        foreach (var pattern in _wakeOn)
        {
            if (EventCatalog.Matches(pattern.Pattern, e.Type))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Janela deslizante de 1 minuto (<see cref="BrainAttribute.MaxCallsPerMinute"/>; 0 = sem limite).</summary>
    private bool TryTakeCallSlot()
    {
        var limit = _spec.MaxCallsPerMinute;
        if (limit <= 0)
        {
            return true;
        }

        var now = Stopwatch.GetTimestamp();
        lock (_calls)
        {
            while (_calls.Count > 0 && Stopwatch.GetElapsedTime(_calls.Peek(), now) >= RateWindow)
            {
                _calls.Dequeue();
            }

            if (_calls.Count >= limit)
            {
                return false;
            }

            _calls.Enqueue(now);
            return true;
        }
    }

    private void ScriptFailure(string phase, Exception exception, CycleResult result)
    {
        _component.ReportError($"cérebro '{Name}': {phase}", exception);
        result.Outcome = BrainOutcomes.Error;
        result.Error = $"{phase}: {exception.GetType().Name}: {exception.Message}";
        result.ScriptError = true;
    }

    /// <summary>Aviso de IA indisponível/com erro, no máximo um por minuto.</summary>
    private void WarnAi(Exception error, bool fallback)
    {
        var now = Stopwatch.GetTimestamp();
        lock (_lock)
        {
            if (_lastAiWarning != 0 && Stopwatch.GetElapsedTime(_lastAiWarning, now) < WarningInterval)
            {
                return;
            }

            _lastAiWarning = now;
        }

        var what = error is AiException or LlmException ? error.Message : $"{error.GetType().Name}: {error.Message}";
        _log.Warn(
            $"cérebro '{Name}': a IA não respondeu ({what}); "
            + (fallback ? "agindo com o Fallback." : "sem Fallback, o ciclo não age.")
            + " (aviso no máximo 1 vez por minuto)");
    }

    /// <summary>Id do rastro da chamada deste ciclo (a mais recente desta origem desde o início do ciclo).</summary>
    private long? FindTraceId(DateTimeOffset since)
    {
        try
        {
            var source = Source;
            var from = since.AddMilliseconds(-50);
            var record = AiTrace.Recent(20)
                .Where(r => string.Equals(r.Source, source, StringComparison.Ordinal) && r.Time >= from)
                .OrderByDescending(r => r.Id)
                .FirstOrDefault();
            return record?.Id;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Decisão em texto (string) ou JSON (tipada), cortada em <see cref="MaxDecisionLength"/>.</summary>
    private string? Describe(object? decision)
    {
        if (decision is null)
        {
            return null;
        }

        string text;
        if (decision is string s)
        {
            text = s;
        }
        else
        {
            try
            {
                text = JsonSerializer.Serialize(decision, decision.GetType(), _json);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                text = decision.ToString() ?? string.Empty;
            }
        }

        return Shorten(text, MaxDecisionLength);
    }

    private static string Shorten(string text, int max) =>
        text.Length <= max ? text : string.Concat(text.AsSpan(0, max), "…");

    private static bool IsStopping(Exception ex, CancellationToken token) =>
        ex is OperationCanceledException && token.IsCancellationRequested;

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
            _log.Warn($"cérebro '{Name}': erro em callbacks de cancelamento: {ex.InnerException?.Message ?? ex.Message}");
        }
    }

    private static long ToTicks(TimeSpan span) => (long)(span.TotalSeconds * Stopwatch.Frequency);

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a >= b ? a : b;

    /// <summary>O que aconteceu num ciclo (para o evento e o log).</summary>
    private sealed class CycleResult
    {
        public string Outcome { get; set; } = BrainOutcomes.NoAction;

        public string? Decision { get; set; }

        public string? Error { get; set; }

        public long? TraceId { get; set; }

        public TimeSpan ThinkTime { get; set; }

        public TimeSpan ActTime { get; set; }

        public bool ScriptError { get; set; }
    }
}
