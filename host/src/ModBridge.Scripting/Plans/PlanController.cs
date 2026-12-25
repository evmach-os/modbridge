namespace ModBridge.Scripting;

/// <summary>Tempos do runner dos planos (testes e o nível 4 podem trocar: <see cref="PlanController.Options"/>).</summary>
internal sealed record PlanRunnerOptions
{
    /// <summary>Padrão.</summary>
    public static PlanRunnerOptions Default { get; } = new();

    /// <summary>Prazo de um passo sem <see cref="PlanStep.Timeout"/>.</summary>
    public TimeSpan DefaultStepTimeout { get; init; } = PlanRun.DefaultStepTimeout;

    /// <summary>Sem andamento por este tempo = <see cref="PlanEventKind.Stalled"/>.</summary>
    public TimeSpan StallAfter { get; init; } = PlanRun.DefaultStallAfter;

    /// <summary>De quanto em quanto o runner confere prazo e "parado" enquanto a habilidade roda.</summary>
    public TimeSpan CheckInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Quanto a habilidade tem para parar depois de cancelada (passou = abandonada).</summary>
    public TimeSpan AbandonGrace { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Quanto um plano novo espera o anterior do mesmo agente parar.</summary>
    public TimeSpan ReplaceWait { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Prazo do nível 4 (<see cref="IPlanReflector.OnFailedAsync"/>; pensando enquanto age, o passo não espera por ele).</summary>
    public TimeSpan ReflectorTimeout { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>Quantas vezes o nível 4 é chamado para o mesmo passo que falhou.</summary>
    public int MaxReflectionsPerStep { get; init; } = 3;
}

/// <summary>
/// Os planos de uma versão do projeto (<c>ctx.Plans</c> de todos os componentes dela): habilidades, condições, receitas
/// em código, execuções ativas (uma por agente) e o evento <see cref="Changed"/>. Fechado na recarga/parada (cancela os
/// planos e solta os delegates do código da versão). Receitas JSON e histórico vêm do host (sobrevivem à recarga).
/// </summary>
internal sealed class PlanController
{
    private static readonly IReadOnlyDictionary<string, object?> s_noArgs = new Dictionary<string, object?>(StringComparer.Ordinal);

    private readonly object _lock = new();
    private readonly Dictionary<string, SkillEntry> _skills = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ConditionEntry> _conditions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RecipeEntry> _recipes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PlanRun> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);
    private readonly PlanHistoryStore? _history;
    private readonly PlanRecipeFolder? _folder;
    private PlanRunnerOptions _options;
    private IPlanReflector? _reflector;
    private int _planCounter;
    private bool _closed;

    /// <param name="log">Log (categoria <c>planos</c>).</param>
    /// <param name="history">Histórico em disco (nulo = não grava).</param>
    /// <param name="recipes">Pasta das receitas JSON (nula = só as em código).</param>
    /// <param name="options">Tempos (nulo = <see cref="PlanRunnerOptions.Default"/>).</param>
    internal PlanController(IScriptLog log, PlanHistoryStore? history = null, PlanRecipeFolder? recipes = null, PlanRunnerOptions? options = null)
    {
        Log = log;
        _history = history;
        _folder = recipes;
        _options = options ?? PlanRunnerOptions.Default;
    }

    /// <summary>Passo começou/progrediu/terminou/falhou/parado, revisão, pergunta, fim (de todos os agentes).</summary>
    public event Action<PlanEvent>? Changed;

    /// <summary>Log dos planos.</summary>
    internal IScriptLog Log { get; }

    /// <summary>Tempos do runner (valem para os passos que começarem depois da troca).</summary>
    internal PlanRunnerOptions Options
    {
        get => Volatile.Read(ref _options);
        set => Volatile.Write(ref _options, value ?? PlanRunnerOptions.Default);
    }

    /// <summary>
    /// O nível 4 (NIVEL-4-E-PLANOS §9.2): chamado antes de o runner desistir de um passo que falhou (em segundo plano, com
    /// o passo sendo tentado de novo, se <see cref="IPlanReflector.ThinkWhileActing"/>). Nulo = o runner segue sozinho. Um
    /// por versão (recebe a execução, com o agente); solto no fechamento.
    /// </summary>
    internal IPlanReflector? Reflector
    {
        get => Volatile.Read(ref _reflector);
        set => Volatile.Write(ref _reflector, value);
    }

    /// <summary>Fechado (a versão parou)?</summary>
    internal bool IsClosed
    {
        get
        {
            lock (_lock)
            {
                return _closed;
            }
        }
    }

    /// <summary>Histórico em disco (nulo = não grava).</summary>
    internal PlanHistoryStore? HistoryStore => _history;

    /// <summary>
    /// Controlador de um contexto sem projeto (modo antigo, <see cref="ScriptContext.CreateStandalone"/>): sem receitas JSON
    /// nem histórico; os planos são cancelados quando <paramref name="stop"/> cancelar.
    /// </summary>
    internal static PlanController Standalone(IScriptLog log, CancellationToken stop)
    {
        var controller = new PlanController(log);
        if (stop.CanBeCanceled)
        {
            stop.Register(static state => ((PlanController)state!).CancelAll("o script parou"), controller);
        }

        return controller;
    }

    // ------------------------------------------------------------------ registro

    internal void RegisterSkill(ScriptContext owner, string name, string description, Func<ISkillContext, ActionArgs, CancellationToken, Task<SkillResult>> run)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(run);
        var clean = name.Trim();
        lock (_lock)
        {
            if (_closed)
            {
                Log.Debug($"habilidade '{clean}' ignorada: esta versão do projeto está parando.");
                return;
            }

            _skills[clean] = new SkillEntry(clean, description?.Trim() ?? string.Empty, run, owner);
        }
    }

    internal void RegisterCondition(ScriptContext owner, string name, Func<ScriptContext, string?, bool> test)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(test);
        var clean = name.Trim();
        var parsed = PlanConditions.Parse(clean);
        if (parsed is null || parsed.Value.Arg is not null || parsed.Value.Negated
            || !string.Equals(parsed.Value.Name, clean, StringComparison.Ordinal))
        {
            throw new ArgumentException($"Nome de condição inválido: '{name}' (use letras, dígitos e _).", nameof(name));
        }

        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _conditions[clean] = new ConditionEntry(clean, test, owner);
        }
    }

    internal void RegisterRecipe(ScriptContext owner, string name, string description, Func<ScriptContext, ActionArgs, Plan> build)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(build);
        var clean = name.Trim();
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _recipes[clean] = new RecipeEntry(clean, description?.Trim() ?? string.Empty, build, owner);
        }
    }

    /// <summary>Habilidades (por nome).</summary>
    internal IReadOnlyList<SkillInfo> Skills
    {
        get
        {
            lock (_lock)
            {
                return _skills.Values
                    .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(s => new SkillInfo(s.Name, s.Description))
                    .ToList();
            }
        }
    }

    /// <summary>
    /// Receitas por nome. Para os scripts (<paramref name="forStudio"/> falso): só as válidas, uma por nome (a JSON vence a
    /// em código). Para o Studio: todas — as em código (mesmo a que uma JSON substitui) e as JSON, inclusive as inválidas
    /// (com <see cref="RecipeInfo.Error"/>); por nome, a JSON antes.
    /// </summary>
    internal IReadOnlyList<RecipeInfo> ListRecipes(bool forStudio)
    {
        var code = new List<RecipeInfo>();
        lock (_lock)
        {
            foreach (var recipe in _recipes.Values)
            {
                var file = recipe.Owner.FilePath;
                code.Add(new RecipeInfo(
                    recipe.Name,
                    recipe.Description,
                    PlanRecipeSources.Code,
                    string.IsNullOrWhiteSpace(file) ? null : file,
                    ReadOnly: true));
            }
        }

        var json = (_folder?.All() ?? []).Select(r => r.ToInfo()).ToList();
        if (forStudio)
        {
            return json.Concat(code)
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Source == PlanRecipeSources.Json ? 0 : 1)
                .ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var byName = new Dictionary<string, RecipeInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var recipe in code)
        {
            byName[recipe.Name] = recipe;
        }

        var validJson = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var recipe in json)
        {
            if (recipe.Error is null && validJson.Add(recipe.Name))
            {
                byName[recipe.Name] = recipe; // a JSON vence a em código
            }
        }

        return byName.Values.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Monta o plano de uma receita (JSON primeiro; inválida → a em código, se houver).</summary>
    internal Plan BuildRecipe(string name, ActionArgs? args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var key = name.Trim();
        var values = args ?? ActionArgs.Empty;
        RecipeEntry? code;
        lock (_lock)
        {
            _recipes.TryGetValue(key, out code);
        }

        if (_folder?.Find(key) is { } json)
        {
            string? problem = json.Error;
            if (problem is null)
            {
                try
                {
                    return Normalize(json.Build(values, NextPlanId(json.Name)), PlanOrigins.Recipe);
                }
                catch (Exception ex) when (ex is InvalidDataException or FormatException or ArgumentException or System.Text.Json.JsonException)
                {
                    problem = ex.Message;
                }
            }

            if (code is null)
            {
                throw new InvalidOperationException($"Receita '{json.Name}' ({json.Path}) inválida: {problem}");
            }

            Log.Warn($"receita '{json.Name}' ({json.Path}) inválida ({problem}); usando a receita em código com o mesmo nome.");
        }

        if (code is null)
        {
            var known = ListRecipes(forStudio: false).Select(r => r.Name).ToList();
            throw new KeyNotFoundException(
                $"Receita '{key}' não encontrada. Receitas: {(known.Count == 0 ? "nenhuma" : string.Join(", ", known))}.");
        }

        Plan? plan;
        try
        {
            plan = code.Build(code.Owner, values);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException($"Receita '{code.Name}' falhou ao montar o plano: {ex.Message}", ex);
        }

        if (plan is null)
        {
            throw new InvalidOperationException($"Receita '{code.Name}' não devolveu um plano.");
        }

        return Normalize(string.IsNullOrWhiteSpace(plan.Recipe) ? plan with { Recipe = code.Name } : plan, PlanOrigins.Recipe);
    }

    // ------------------------------------------------------------------ execuções

    internal PlanRun Start(string agent, Plan plan, PlanStartOptions? options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agent);
        ArgumentNullException.ThrowIfNull(plan);
        var name = agent.Trim();
        var normalized = Normalize(plan, PlanOrigins.Ai);
        var startOptions = options ?? new PlanStartOptions();
        PlanRun run;
        PlanRun? previous;
        lock (_lock)
        {
            if (_closed)
            {
                throw new InvalidOperationException("Esta versão do projeto está parando: o plano não foi iniciado.");
            }

            _active.TryGetValue(name, out previous);
            run = new PlanRun(this, name, normalized, startOptions);
            _active[name] = run;
        }

        previous?.Cancel($"substituído pelo plano '{normalized.Goal}'");
        Log.Info(
            $"plano '{normalized.Goal}' ({name}): {normalized.Steps.Count} passo(s)"
            + (string.IsNullOrWhiteSpace(startOptions.Order) ? string.Empty : $"; pedido: \"{startOptions.Order.Trim()}\"")
            + (normalized.Recipe is { } recipe ? $"; receita {recipe}" : string.Empty) + ".");
        run.Begin(previous);
        return run;
    }

    internal PlanRun? Active(string agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        lock (_lock)
        {
            return _active.TryGetValue(agent.Trim(), out var run) ? run : null;
        }
    }

    internal IReadOnlyList<PlanRun> ActiveRuns
    {
        get
        {
            lock (_lock)
            {
                return _active.Values.OrderBy(r => r.Agent, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }
    }

    /// <summary>Uma execução ativa pelo id (nula se terminou ou não existe).</summary>
    internal PlanRun? FindRun(string runId)
    {
        ArgumentNullException.ThrowIfNull(runId);
        lock (_lock)
        {
            return _active.Values.FirstOrDefault(r => string.Equals(r.RunId, runId.Trim(), StringComparison.Ordinal));
        }
    }

    /// <summary>Cancela todos os planos ativos.</summary>
    internal void CancelAll(string reason)
    {
        PlanRun[] runs;
        lock (_lock)
        {
            runs = [.. _active.Values];
        }

        foreach (var run in runs)
        {
            run.Cancel(reason);
        }
    }

    /// <summary>
    /// Fecha (a versão parou): cancela os planos, espera eles terminarem (até <paramref name="timeout"/>), grava o histórico e
    /// solta habilidades, condições, receitas em código, o evento e o nível 4 (delegates do código da versão).
    /// </summary>
    internal async Task CloseAsync(TimeSpan timeout)
    {
        PlanRun[] runs;
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            runs = [.. _active.Values];
        }

        foreach (var run in runs)
        {
            run.Cancel("o projeto parou ou foi recarregado");
        }

        if (runs.Length > 0)
        {
            try
            {
                await Task.WhenAll(runs.Select(r => (Task)r.Completion)).WaitAsync(timeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Log.Warn($"planos: {runs.Count(r => !r.IsFinished)} plano(s) não pararam em {timeout.TotalSeconds:0.#} s.");
            }
        }

        if (_history is not null)
        {
            try
            {
                await _history.FlushAsync().WaitAsync(timeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Log.Warn("planos: o histórico ainda estava sendo gravado.");
            }
        }

        lock (_lock)
        {
            _skills.Clear();
            _conditions.Clear();
            _recipes.Clear();
        }

        Changed = null;
        Reflector = null;
    }

    // ------------------------------------------------------------------ usado pelo PlanRun

    internal SkillEntry? FindSkill(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        lock (_lock)
        {
            return _skills.TryGetValue(name.Trim(), out var skill) ? skill : null;
        }
    }

    /// <summary>A primeira condição falsa da lista (nula = todas verdadeiras).</summary>
    internal string? FirstFalse(IReadOnlyList<string> conditions)
    {
        foreach (var condition in conditions)
        {
            if (!Evaluate(condition))
            {
                return condition;
            }
        }

        return null;
    }

    /// <summary>Avalia uma condição (<c>nome:arg</c>, <c>nome</c>, <c>!nome</c>). Vazia = verdadeira; desconhecida ou com erro = falsa.</summary>
    internal bool Evaluate(string? condition)
    {
        if (PlanConditions.Parse(condition) is not { } parsed)
        {
            return true;
        }

        ConditionEntry? entry;
        lock (_lock)
        {
            _conditions.TryGetValue(parsed.Name, out entry);
        }

        if (entry is null)
        {
            WarnOnce($"condição desconhecida: '{parsed.Name}' (em \"{condition}\"); vale como falsa.", "cond:" + parsed.Name);
            return false;
        }

        bool value;
        try
        {
            value = entry.Test(entry.Owner, parsed.Arg);
        }
        catch (Exception ex)
        {
            Log.Warn($"condição \"{condition}\" falhou ({ex.GetType().Name}: {ex.Message}); vale como falsa.");
            return false;
        }

        return parsed.Negated ? !value : value;
    }

    /// <summary>
    /// Arruma um plano: ids únicos (vazios = <c>passoN</c>; repetidos ganham <c>_2</c>, <c>_3</c>...), argumentos nunca nulos,
    /// descrição vazia = a habilidade, prazo ≤ 0 = padrão, id/objetivo/origem vazios preenchidos.
    /// </summary>
    internal Plan Normalize(Plan plan, string defaultOrigin, IEnumerable<string>? takenIds = null, string? fallbackGoal = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var used = new HashSet<string>(takenIds ?? [], StringComparer.OrdinalIgnoreCase);
        var counter = 0;
        var steps = new List<PlanStep>();
        foreach (var step in plan.Steps ?? [])
        {
            if (step is not null)
            {
                steps.Add(NormalizeStep(step, used, ref counter));
            }
        }

        var recipe = string.IsNullOrWhiteSpace(plan.Recipe) ? null : plan.Recipe.Trim();
        var id = string.IsNullOrWhiteSpace(plan.Id) ? NextPlanId(recipe ?? "plano") : plan.Id.Trim();
        string goal;
        if (!string.IsNullOrWhiteSpace(plan.Goal))
        {
            goal = plan.Goal.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(fallbackGoal))
        {
            goal = fallbackGoal.Trim();
        }
        else
        {
            goal = recipe ?? steps.FirstOrDefault()?.Description ?? "plano";
        }

        var origin = !string.IsNullOrWhiteSpace(plan.Origin)
            ? plan.Origin.Trim()
            : recipe is not null && defaultOrigin == PlanOrigins.Ai ? PlanOrigins.Recipe : defaultOrigin;
        return new Plan(id, goal, steps, origin, recipe);
    }

    /// <summary>Repassa um evento a <see cref="Changed"/> (erros dos handlers só no log).</summary>
    internal void Raise(PlanEvent e)
    {
        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action<PlanEvent>)handler)(e);
            }
            catch (Exception ex)
            {
                Log.Warn($"handler de ctx.Plans.Changed falhou ({e.Kind}): {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    /// <summary>Um plano terminou: sai dos ativos e vai para o histórico em disco.</summary>
    internal void OnFinished(PlanRun run)
    {
        lock (_lock)
        {
            if (_active.TryGetValue(run.Agent, out var current) && ReferenceEquals(current, run))
            {
                _active.Remove(run.Agent);
            }
        }

        if (_history is not null)
        {
            try
            {
                _history.Append(run.Snapshot());
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Warn($"planos: não deu para guardar o histórico ({ex.Message}).");
            }
        }
    }

    // ------------------------------------------------------------------ ajudantes

    private string NextPlanId(string prefix) => $"{prefix}#{Interlocked.Increment(ref _planCounter)}";

    private void WarnOnce(string message, string key)
    {
        bool first;
        lock (_lock)
        {
            first = _warned.Add(key);
        }

        if (first)
        {
            Log.Warn(message);
        }
    }

    private static PlanStep NormalizeStep(PlanStep step, HashSet<string> used, ref int counter)
    {
        counter++;
        var id = string.IsNullOrWhiteSpace(step.Id) ? $"passo{counter}" : step.Id.Trim();
        if (!used.Add(id))
        {
            var n = 2;
            while (!used.Add($"{id}_{n}"))
            {
                n++;
            }

            id = $"{id}_{n}";
        }

        var skill = step.Skill?.Trim() ?? string.Empty;
        List<PlanStep>? alternatives = null;
        if (step.Alternatives is { Count: > 0 } list)
        {
            alternatives = [];
            foreach (var alternative in list)
            {
                if (alternative is not null)
                {
                    alternatives.Add(NormalizeStep(alternative, used, ref counter));
                }
            }
        }

        TimeSpan? timeout = step.Timeout is { } t && t > TimeSpan.Zero ? t : null;
        return new PlanStep(
            id,
            skill,
            step.Args ?? s_noArgs,
            string.IsNullOrWhiteSpace(step.Description) ? skill : step.Description.Trim(),
            CleanConditions(step.SkipIf),
            CleanConditions(step.DoneWhen),
            timeout,
            alternatives is { Count: > 0 } ? alternatives : null);
    }

    private static List<string>? CleanConditions(IReadOnlyList<string>? conditions)
    {
        if (conditions is null)
        {
            return null;
        }

        var clean = conditions.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).ToList();
        return clean.Count == 0 ? null : clean;
    }

    /// <summary>Uma habilidade: o contexto de quem registrou vai em <see cref="ISkillContext.Ctx"/>.</summary>
    internal sealed record SkillEntry(
        string Name,
        string Description,
        Func<ISkillContext, ActionArgs, CancellationToken, Task<SkillResult>> Run,
        ScriptContext Owner);

    private sealed record ConditionEntry(string Name, Func<ScriptContext, string?, bool> Test, ScriptContext Owner);

    private sealed record RecipeEntry(string Name, string Description, Func<ScriptContext, ActionArgs, Plan> Build, ScriptContext Owner);
}

/// <summary><c>ctx.Plans</c>: o <see cref="PlanController"/> da versão, com o contexto de quem chama (dono das habilidades).</summary>
internal sealed class ContextPlans(PlanController controller, ScriptContext ctx) : IPlans
{
    /// <inheritdoc />
    public event Action<PlanEvent>? Changed
    {
        add => controller.Changed += value;
        remove => controller.Changed -= value;
    }

    /// <inheritdoc />
    public IReadOnlyList<SkillInfo> Skills => controller.Skills;

    /// <inheritdoc />
    public IReadOnlyList<RecipeInfo> Recipes => controller.ListRecipes(forStudio: false);

    /// <inheritdoc />
    public IReadOnlyList<PlanRun> ActiveRuns => controller.ActiveRuns;

    /// <inheritdoc />
    public void RegisterSkill(string name, string description, Func<ISkillContext, ActionArgs, CancellationToken, Task<SkillResult>> run) =>
        controller.RegisterSkill(ctx, name, description, run);

    /// <inheritdoc />
    public void RegisterCondition(string name, Func<ScriptContext, string?, bool> test) =>
        controller.RegisterCondition(ctx, name, test);

    /// <inheritdoc />
    public void RegisterRecipe(string name, string description, Func<ScriptContext, ActionArgs, Plan> build) =>
        controller.RegisterRecipe(ctx, name, description, build);

    /// <inheritdoc />
    public PlanRun Start(string agent, Plan plan, PlanStartOptions? options = null) => controller.Start(agent, plan, options);

    /// <inheritdoc />
    public PlanRun? Active(string agent) => controller.Active(agent);

    /// <inheritdoc />
    public Plan BuildRecipe(string name, ActionArgs? args = null) => controller.BuildRecipe(name, args);

    /// <inheritdoc />
    public PlanRun StartRecipe(string agent, string recipe, ActionArgs? args = null, PlanStartOptions? options = null) =>
        controller.Start(agent, controller.BuildRecipe(recipe, args), options);
}
