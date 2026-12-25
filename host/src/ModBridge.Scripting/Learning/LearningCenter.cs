namespace ModBridge.Scripting;

/// <summary>
/// O painel "Aprendizado" (APRENDIZADO-3-NIVEIS §9.3) visto do .NET: a mesma API com o projeto rodando
/// (<see cref="ProjectHost.Learning"/>: ao vivo, ajustes valem na hora) ou parado (<see cref="OpenOffline"/>: lê o que está
/// gravado — modelo, histórico, ajustes; <see cref="Now"/> devolve "nenhum"). Ajustes (impactos, bom senso, travas,
/// modo treino) vão para a seção <c>"learning"</c> do manifesto. Nome de reflexo desconhecido →
/// <see cref="KeyNotFoundException"/>.
/// </summary>
public sealed class LearningCenter : IAsyncDisposable
{
    private readonly LearningMemory _memory;
    private readonly Func<ReflexController?> _controller;
    private readonly bool _owned;

    internal LearningCenter(LearningMemory memory, Func<ReflexController?> controller, bool owned)
    {
        _memory = memory;
        _controller = controller;
        _owned = owned;
    }

    /// <summary>Ao vivo (projeto rodando)?</summary>
    public bool IsLive => !_owned;

    /// <summary>Pasta do aprendizado (<c>.state/aprendizado</c>).</summary>
    public string? Location => _memory.Root;

    /// <summary>Abre o aprendizado gravado de um projeto parado (feche com <see cref="DisposeAsync"/>, que grava os ajustes).</summary>
    /// <exception cref="FileNotFoundException">A pasta não é um projeto.</exception>
    public static LearningCenter OpenOffline(string projectDirectory)
    {
        var project = ScriptProject.Load(projectDirectory);
        var memory = new LearningMemory(
            LearningStores.Root(project.StateDirectory),
            project.Manifest.Memory.Storage,
            TimeSpan.Zero,
            project.ManifestPath,
            QuietLog.Instance,
            characterMemory: null);
        return new LearningCenter(memory, () => null, owned: true);
    }

    /// <summary><c>learning/list</c>.</summary>
    public IReadOnlyList<LearningReflexSummary> List()
    {
        var names = new HashSet<string>(_memory.KnownNames(), StringComparer.OrdinalIgnoreCase);
        if (_controller() is { } controller)
        {
            names.UnionWith(controller.Names);
        }

        return names
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Select(n =>
            {
                var (learning, running, enabled) = Resolve(n);
                return learning.Summary(running, enabled);
            })
            .ToList();
    }

    /// <summary><c>learning/now</c>.</summary>
    public LearningNowInfo Now(string name)
    {
        var (learning, running, _) = Resolve(name);
        return learning.Now(running);
    }

    /// <summary><c>learning/decisions</c> (mais novas primeiro).</summary>
    public IReadOnlyList<LearningDecisionInfo> Decisions(string name, int limit = 100, long? beforeId = null) =>
        Resolve(name).Learning.Decisions(limit, beforeId);

    /// <summary><c>learning/weights</c>.</summary>
    public LearningWeightsInfo Weights(string name) => Resolve(name).Learning.Weights();

    /// <summary>
    /// <c>learning/weights/set</c>: muda o peso aprendido (<paramref name="weight"/>), trava no valor (<paramref name="lockIt"/>;
    /// ≤ −1e6 = "proibido") ou destrava (<paramref name="unlock"/>).
    /// </summary>
    public async Task<LearningOk> SetWeightAsync(string name, string feature, string value, string action, double? weight, bool lockIt, bool unlock)
    {
        Resolve(name).Learning.SetWeight(Required(feature, "característica"), value ?? string.Empty, Required(action, "ação"), weight, lockIt, unlock, forbid: false);
        await FlushIfOfflineAsync().ConfigureAwait(false);
        return new LearningOk(true);
    }

    /// <summary><c>learning/impacts</c>.</summary>
    public IReadOnlyList<LearningImpactInfo> Impacts(string name) => Resolve(name).Learning.Impacts();

    /// <summary><c>learning/impacts/set</c>.</summary>
    public async Task<LearningOk> SetImpactAsync(string name, string id, double? value, double? windowS, double? halfLifeS, bool? enabled, bool reset)
    {
        Resolve(name).Learning.SetImpact(Required(id, "impacto"), value, windowS, halfLifeS, enabled, reset);
        await FlushIfOfflineAsync().ConfigureAwait(false);
        return new LearningOk(true);
    }

    /// <summary><c>learning/priors</c>.</summary>
    public LearningPriorsInfo Priors(string name) => Resolve(name).Learning.Priors();

    /// <summary><c>learning/priors/set</c>.</summary>
    public async Task<LearningOk> SetPriorAsync(string name, string feature, string value, string action, double? weight, bool reset)
    {
        Resolve(name).Learning.SetPrior(Required(feature, "característica"), value ?? string.Empty, Required(action, "ação"), weight, reset);
        await FlushIfOfflineAsync().ConfigureAwait(false);
        return new LearningOk(true);
    }

    /// <summary><c>learning/suggestions</c>: sugestões de peso pendentes do nível 4 (NIVEL-4-E-PLANOS §9.3), mais novas primeiro.</summary>
    public IReadOnlyList<LearningSuggestionInfo> Suggestions(string name) => LearningSuggestions.List(_memory.Root, Resolve(name).Learning);

    /// <summary><c>learning/suggestions/accept</c>: aplica pelo mesmo caminho de <c>impacts/set</c>/<c>priors/set</c> e tira da lista.</summary>
    public Task<LearningOk> AcceptSuggestionAsync(string name, string id) =>
        LearningSuggestions.AcceptAsync(this, _memory.Root, Resolve(name).Learning.Name, id);

    /// <summary><c>learning/suggestions/reject</c>: tira da lista sem aplicar.</summary>
    public LearningOk RejectSuggestion(string name, string id) => LearningSuggestions.Reject(_memory.Root, Resolve(name).Learning.Name, id);

    /// <summary><c>learning/curve</c>.</summary>
    public IReadOnlyList<LearningCurvePoint> Curve(string name, int minutes = 60) => Resolve(name).Learning.Curve(minutes);

    /// <summary><c>learning/training/set</c>.</summary>
    public async Task<LearningOk> SetTrainingAsync(string name, bool on)
    {
        Resolve(name).Learning.SetTraining(on);
        await FlushIfOfflineAsync().ConfigureAwait(false);
        return new LearningOk(true);
    }

    /// <summary><c>learning/snapshots</c>.</summary>
    public IReadOnlyList<LearningSnapshotInfo> Snapshots(string name) => Resolve(name).Learning.Snapshots();

    /// <summary><c>learning/snapshots/create</c>.</summary>
    public async Task<LearningOk> CreateSnapshotAsync(string name, string? label, CancellationToken ct = default)
    {
        var id = await Resolve(name).Learning.CreateSnapshotAsync(label ?? string.Empty, ct).ConfigureAwait(false);
        return new LearningOk(true, id);
    }

    /// <summary><c>learning/snapshots/restore</c>.</summary>
    public async Task<LearningOk> RestoreSnapshotAsync(string name, string id, CancellationToken ct = default)
    {
        await Resolve(name).Learning.RestoreSnapshotAsync(Required(id, "ponto"), ct).ConfigureAwait(false);
        await FlushAsync().ConfigureAwait(false);
        return new LearningOk(true, id);
    }

    /// <summary><c>learning/snapshots/delete</c>.</summary>
    public LearningOk DeleteSnapshot(string name, string id) => new(Resolve(name).Learning.DeleteSnapshot(Required(id, "ponto")), id);

    /// <summary><c>learning/export</c>: um arquivo com o modelo, as estatísticas, o histórico e (com o nível 2) a tarefa do motor.</summary>
    public async Task<LearningOk> ExportAsync(string name, string path, CancellationToken ct = default)
    {
        await Resolve(name).Learning.ExportAsync(Required(path, "arquivo"), ct).ConfigureAwait(false);
        return new LearningOk(true);
    }

    /// <summary><c>learning/import</c>.</summary>
    public async Task<LearningOk> ImportAsync(string name, string path, CancellationToken ct = default)
    {
        await Resolve(name).Learning.ImportAsync(Required(path, "arquivo"), ct).ConfigureAwait(false);
        await FlushAsync().ConfigureAwait(false);
        return new LearningOk(true);
    }

    /// <summary><c>learning/reprocess</c>.</summary>
    public async Task<LearningReprocessResult> ReprocessAsync(string name, CancellationToken ct = default)
    {
        var result = await Resolve(name).Learning.ReprocessAsync(ct).ConfigureAwait(false);
        await FlushAsync().ConfigureAwait(false);
        return result;
    }

    /// <summary><c>learning/reset</c>.</summary>
    public async Task<LearningOk> ResetAsync(string name, bool includeMotor, CancellationToken ct = default)
    {
        await Resolve(name).Learning.ResetAsync(includeMotor, ct).ConfigureAwait(false);
        await FlushAsync().ConfigureAwait(false);
        return new LearningOk(true);
    }

    /// <summary>Grava o que mudou.</summary>
    public Task FlushAsync() => _memory.FlushAsync();

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_owned)
        {
            await _memory.DisposeAsync().ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------ privado

    private (ReflexLearning Learning, bool Running, bool Enabled) Resolve(string name)
    {
        var clean = Required(name, "reflexo");
        if (_controller()?.TryGet(clean) is { } runner)
        {
            return (runner.Learning, runner.IsRunning, runner.Enabled);
        }

        if (_memory.Find(clean) is { } open)
        {
            return (open, open.Running, open.Enabled);
        }

        if (_memory.KnownNames().FirstOrDefault(n => string.Equals(n, clean, StringComparison.OrdinalIgnoreCase)) is { } known)
        {
            var learning = _memory.Acquire(known);
            return (learning, false, learning.Enabled);
        }

        throw new KeyNotFoundException($"Reflexo '{clean}' não encontrado (nem rodando, nem com aprendizado gravado).");
    }

    private Task FlushIfOfflineAsync() => _owned ? _memory.FlushAsync() : Task.CompletedTask;

    private static string Required(string? value, string what)
    {
        var clean = value?.Trim() ?? string.Empty;
        return clean.Length == 0 ? throw new ArgumentException($"Informe o(a) {what}.") : clean;
    }

    /// <summary>Log que não escreve nada (leitura do disco pelo Studio).</summary>
    private sealed class QuietLog : IScriptLog
    {
        public static QuietLog Instance { get; } = new();

        public void Write(ScriptLogLevel level, string message)
        {
        }

        public IScriptLog ForCategory(string category) => this;
    }
}
