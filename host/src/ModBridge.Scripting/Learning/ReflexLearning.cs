using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace ModBridge.Scripting;

/// <summary>
/// O aprendizado de UM reflexo no host (APRENDIZADO-3-NIVEIS §4.6–§4.8): o modelo, as decisões abertas e o crédito
/// causal e atrasado, o histórico (com os eventos brutos de recompensa), as estatísticas, o nível 2 (relatórios ao
/// motor), os pontos de restauração, exportar/importar, reprocessar e o que o Studio consulta. Vive no host
/// (<see cref="LearningMemory"/>): o mesmo objeto durante os hot reloads; não guarda nada do script (só dados).
/// Thread-safe (um lock); chamadas ao motor ficam fora do lock.
/// </summary>
internal sealed class ReflexLearning
{
    /// <summary>Decisões guardadas no histórico.</summary>
    public const int HistoryLimit = 5000;

    /// <summary>Impacto implícito das recompensas manuais (<c>ctx.Reflexes.Reward</c>).</summary>
    public const string ManualImpactId = "manual";

    /// <summary>Trava com peso igual ou abaixo disto = "proibido" (−∞) naquela característica (o Studio digita −1e6 ou menos).</summary>
    public const double ForbiddenThreshold = -1e6;

    /// <summary>Como uma trava "proibido" (−∞) volta para o Studio (o JSON não tem infinito).</summary>
    public const double ForbiddenValue = -1e9;

    private const int HistoryCompactAt = 6000;
    private const int MaxMinutes = 24 * 60;
    private static readonly TimeSpan MinDecisionWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Recent = TimeSpan.FromMinutes(10);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions s_indented = new(Json) { WriteIndented = true };

    private readonly object _gate = new();
    private readonly ILearningStore? _store;
    private readonly string? _manifestPath;
    private readonly LinearLearningModel _model = new();
    private readonly List<LearningDecisionRecord> _open = [];
    private readonly LinkedList<LearningDecisionRecord> _history = new();
    private readonly List<LearningDecisionRecord> _toAppend = [];
    private readonly SortedDictionary<long, MinuteStat> _minutes = new();
    private readonly Random _random = new();
    private LearningDefinitionInfo _definition = LearningDefinitionInfo.Empty;
    private LearningOverrides _overrides = new();
    private LearningNowInfo _now = LearningNowInfo.None;
    private IReflexChooser? _chooser;
    private string? _motorModel;
    private long _nextDecision = 1;
    private long _nextOccurrence = 1;
    private long _decisions;
    private long _observations;
    private long _credited;
    private long _unattributed;
    private long _level2Calls;
    private readonly Queue<long> _level2CallTimes = new();
    private double _level2LatencySum;
    private long _level2OnTime;
    private string? _level2LastError;
    private long _version;
    private long _savedVersion;
    private bool _historyRewrite;
    private long _historyLinesOnDisk;
    private bool _loadFailed;
    private DateTimeOffset? _savedAt;

    public ReflexLearning(string name, ILearningStore? store, string? manifestPath, IScriptLog log)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
        _store = store;
        _manifestPath = manifestPath;
        Log = log;
        _overrides = SafeReadOverrides();
        RebuildConfig();
    }

    /// <summary>Nome do reflexo.</summary>
    public string Name { get; }

    /// <summary>Log da categoria do aprendizado.</summary>
    public IScriptLog Log { get; }

    /// <summary>Onde é gravado (nulo = não grava).</summary>
    public string? Storage => _store?.Location;

    /// <summary>Mudou (importante = aprendeu/ajuste/zerar; senão = só contadores). Chamado fora do lock.</summary>
    public Action<ReflexLearning, bool>? Changed { get; set; }

    /// <summary>Rodando agora (o runner liga/desliga).</summary>
    public bool Running { get; set; }

    /// <summary>Habilitado no código (<c>Enabled</c>).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Tarefa no motor.</summary>
    public string Task
    {
        get
        {
            lock (_gate)
            {
                return string.IsNullOrEmpty(_definition.Task) ? Name : _definition.Task;
            }
        }
    }

    /// <summary>Modo treino em vigor (Studio, senão o código).</summary>
    public bool Training
    {
        get
        {
            lock (_gate)
            {
                return _overrides.Training ?? _definition.Training;
            }
        }
    }

    /// <summary>Personagem que recebe as frases do aprendizado (ponte com a IA).</summary>
    public string Character
    {
        get
        {
            lock (_gate)
            {
                return _definition.Character ?? Name;
            }
        }
    }

    /// <summary>Janela em que uma decisão fica aberta (a maior janela entre os impactos declarados; sem impactos, 10 s).</summary>
    public TimeSpan DecisionWindow
    {
        get
        {
            lock (_gate)
            {
                return DecisionWindowLocked();
            }
        }
    }

    // ------------------------------------------------------------------ runner

    /// <summary>A declaração do código (dados) e os ajustes do manifesto passam a valer.</summary>
    public void ApplyDefinition(LearningDefinitionInfo definition)
    {
        var overrides = SafeReadOverrides();
        lock (_gate)
        {
            _definition = definition;
            _overrides = overrides;
            RebuildConfig();
            _version++;
        }

        Changed?.Invoke(this, true);
    }

    /// <summary>O nível 2 em uso (para relatórios, reprocessar e pontos de restauração).</summary>
    public void AttachMotor(IReflexChooser? chooser, string? model)
    {
        lock (_gate)
        {
            _chooser = chooser;
            _motorModel = model;
        }
    }

    /// <summary>Nota de cada ação e a escolha do nível 1.</summary>
    public LearningChoice Decide(LearningQuery query)
    {
        lock (_gate)
        {
            return _model.Decide(query, _random);
        }
    }

    /// <summary>Peso de uma característica na ação (para o "por quê").</summary>
    public IReadOnlyList<(string Feature, double Weight)> Why(string action, IReadOnlyList<string> features)
    {
        lock (_gate)
        {
            return _model.Why(action, features);
        }
    }

    /// <summary>Abre uma decisão executada (crédito até fechar). Devolve o id.</summary>
    public long Record(LearningDecisionRecord decision)
    {
        lock (_gate)
        {
            decision.Id = _nextDecision++;
            decision.Closed = false;
            decision.CloseAt = decision.At + DecisionWindowLocked();
            _decisions++;
            if (decision.Executed)
            {
                _model.NoteDecision(decision.Key, decision.FeatureKeys);
                _open.Add(decision);
            }
            else
            {
                decision.Closed = true;
                AddToHistory(decision);
            }

            _version++;
        }

        Changed?.Invoke(this, false);
        return decision.Id;
    }

    /// <summary>
    /// Uma ocorrência de impacto (<paramref name="amount"/> = dado do evento, segundos de um contínuo ou o valor manual):
    /// divide a recompensa entre as decisões abertas por <c>2^(−idade/meia-vida) × (1 se o alvo da decisão está entre as
    /// <paramref name="entities"/> do impacto — Source e Target do evento —, senão 0,25)</c>, normalizado. Sem entidades
    /// (contínuos) ou impacto não causal: só o tempo pesa.
    /// </summary>
    public bool Occur(string impactId, double amount, IReadOnlyList<string>? entities, string? detail, DateTimeOffset at)
    {
        var involved = entities?.Where(e => !string.IsNullOrEmpty(e)).Distinct(StringComparer.Ordinal).ToList();
        bool credited;
        lock (_gate)
        {
            var impact = GetImpact(impactId);
            if (impact is null || !impact.Enabled || !double.IsFinite(amount))
            {
                return false;
            }

            var value = impact.ValueFor(amount);
            if (value == 0 || !double.IsFinite(value))
            {
                return false;
            }

            _observations++;
            credited = Distribute(_open, _nextOccurrence++, impact, amount, value, involved is { Count: > 0 } ? involved : null, detail, at);
            if (credited)
            {
                _credited++;
            }
            else
            {
                _unattributed++;
            }

            _version++;
        }

        Changed?.Invoke(this, false);
        return credited;
    }

    /// <summary>O impacto existe e está ligado?</summary>
    public bool ImpactEnabled(string impactId)
    {
        lock (_gate)
        {
            return GetImpact(impactId)?.Enabled ?? false;
        }
    }

    /// <summary>
    /// Fecha as decisões vencidas: <c>G</c> = soma das partes (limitado a ±20 no aprendizado), o modelo aprende (inclusive
    /// com as do nível 2: aprende observando), vão para o histórico e para a curva; as do nível 2 mandam o
    /// <c>Resultado</c> final ao motor.
    /// </summary>
    public void CloseDue(DateTimeOffset now)
    {
        List<(string Id, double Reward, IReadOnlyList<ReflexRewardPart> Parts)>? reports = null;
        IReflexChooser? chooser;
        lock (_gate)
        {
            if (_open.Count == 0 || _open.TrueForAll(d => now < d.CloseAt))
            {
                return;
            }

            chooser = _chooser;
            for (var i = 0; i < _open.Count; i++)
            {
                var d = _open[i];
                if (now < d.CloseAt)
                {
                    continue;
                }

                d.Closed = true;
                _model.Learn(d.FeatureKeys, d.Action, d.Total);
                AddToStats(d);
                AddToHistory(d);
                if (d.MotorDecisionId is { } motorId)
                {
                    (reports ??= []).Add((motorId, Math.Clamp(d.Total, -LinearLearningModel.MaxReward, LinearLearningModel.MaxReward), Parts(d)));
                }
            }

            _open.RemoveAll(d => d.Closed);
            _version++;
        }

        if (reports is not null && chooser is not null)
        {
            foreach (var (id, reward, parts) in reports)
            {
                Report(chooser, id, reward, final: true, executed: true, parts, null);
            }
        }

        Changed?.Invoke(this, true);
    }

    /// <summary>Uma escolha do nível 2 que não foi executada (atrasou, a situação mudou): avisa o motor e registra.</summary>
    public void RecordNotExecuted(LearningDecisionRecord decision, string note)
    {
        decision.Executed = false;
        decision.Note = note;
        Record(decision);
        IReflexChooser? chooser;
        lock (_gate)
        {
            chooser = _chooser;
        }

        if (chooser is not null && decision.MotorDecisionId is { } id)
        {
            Report(chooser, id, 0, final: true, executed: false, [], note);
        }
    }

    /// <summary>Um pedido ao nível 2 terminou (estatística).</summary>
    public void NoteLevel2(double latencyMs, bool onTime, string? error)
    {
        lock (_gate)
        {
            _level2Calls++;
            _level2CallTimes.Enqueue(Environment.TickCount64);
            CallsLastMinute();
            if (double.IsFinite(latencyMs) && latencyMs >= 0)
            {
                _level2LatencySum += latencyMs;
            }

            if (onTime)
            {
                _level2OnTime++;
            }

            if (error is not null)
            {
                _level2LastError = error;
            }
        }
    }

    /// <summary>A situação ao vivo (Studio).</summary>
    public void SetNow(LearningNowInfo now)
    {
        lock (_gate)
        {
            _now = now;
        }
    }

    // ------------------------------------------------------------------ Studio: leitura

    public LearningReflexSummary Summary(bool running, bool enabled)
    {
        lock (_gate)
        {
            var since = DateTimeOffset.UtcNow - Recent;
            var recent = _minutes.Where(m => DateTimeOffset.FromUnixTimeMilliseconds(m.Key) >= since).Select(m => m.Value).ToList();
            var decisions = recent.Sum(m => m.Decisions);
            var chooser = _chooser;
            bool available;
            try
            {
                available = chooser is not null && _definition.Level2 && chooser.IsAvailable(_motorModel);
            }
            catch (Exception)
            {
                available = false;
            }

            return new LearningReflexSummary(
                Name,
                string.IsNullOrEmpty(_definition.Task) ? Name : _definition.Task,
                running,
                enabled,
                _overrides.Training ?? _definition.Training,
                _decisions,
                decisions == 0 ? null : recent.Sum(m => m.Sum) / decisions,
                decisions == 0 ? null : (double)recent.Sum(m => m.Explored) / decisions,
                // Sem o nível 2 no código: nulo. "calls" = chamadas ao motor no último minuto.
                _definition.Level2
                    ? new LearningLevel2Info(
                        available,
                        _motorModel,
                        CallsLastMinute(),
                        _level2Calls == 0 ? null : _level2LatencySum / _level2Calls,
                        _level2Calls == 0 ? null : 100.0 * _level2OnTime / _level2Calls,
                        _level2LastError)
                    : null);
        }
    }

    public LearningNowInfo Now(bool running)
    {
        lock (_gate)
        {
            return running ? _now : LearningNowInfo.None;
        }
    }

    public IReadOnlyList<LearningDecisionInfo> Decisions(int limit, long? beforeId)
    {
        lock (_gate)
        {
            var labels = FeatureLabels();
            return _open.AsEnumerable().Reverse()
                .Concat(_history.Reverse())
                .Where(d => beforeId is null || d.Id < beforeId)
                .Take(Math.Clamp(limit, 1, HistoryLimit))
                .Select(d => d.ToInfo(labels))
                .ToList();
        }
    }

    public LearningWeightsInfo Weights()
    {
        lock (_gate)
        {
            var actions = Actions();
            var labels = FeatureLabels();
            var rows = new List<LearningWeightRow>();
            foreach (var feature in _model.KnownFeatures())
            {
                var (name, value) = SplitKey(feature);
                var cells = actions.Select(a =>
                {
                    var key = LearningConfig.CellKey(feature, a);
                    var locked = _model.Config.Locks.TryGetValue(key, out var lockValue);
                    var forbidden = locked && double.IsNegativeInfinity(lockValue);
                    var weight = _model.WeightOf(feature, a);
                    return new LearningWeightCell(
                        a,
                        forbidden ? ForbiddenValue : Finite(weight),
                        _model.WeightCount(feature, a),
                        locked,
                        forbidden ? ForbiddenValue : locked ? Finite(lockValue) : null,
                        forbidden);
                }).ToList();
                rows.Add(new LearningWeightRow(name, value, labels.GetValueOrDefault(name), _model.FeatureCount(feature), cells));
            }

            return new LearningWeightsInfo(
                actions,
                actions.Select(a => new LearningBias(a, _model.BiasOf(a))).ToList(),
                rows.OrderByDescending(r => r.Count).ThenBy(r => r.Feature, StringComparer.Ordinal).ThenBy(r => r.Value, StringComparer.Ordinal).ToList());
        }
    }

    public IReadOnlyList<LearningImpactInfo> Impacts()
    {
        lock (_gate)
        {
            return AllImpactData().Select(data =>
            {
                var effective = GetImpact(data.Id)!;
                var overridden = _overrides.Impacts.TryGetValue(data.Id, out var o) && !o.IsEmpty;
                return new LearningImpactInfo(
                    data.Id,
                    data.Label,
                    data.Kind,
                    data.Description,
                    effective.BaseValue,
                    data.PerAmount,
                    effective.Window.TotalSeconds,
                    effective.HalfLife.TotalSeconds,
                    data.Causal,
                    effective.Enabled,
                    data.BaseValue,
                    overridden);
            }).ToList();
        }
    }

    public LearningPriorsInfo Priors()
    {
        lock (_gate)
        {
            var list = new List<LearningPriorInfo>();
            var defaults = _definition.Priors.ToDictionary(p => LearningConfig.CellKey(LearningNames.Key(p.Feature, p.Value), p.Action), p => p.Weight, StringComparer.Ordinal);
            foreach (var key in defaults.Keys.Union(_overrides.Priors.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
            {
                var (featureKey, action) = SplitCell(key);
                var (feature, value) = SplitKey(featureKey);
                var hasDefault = defaults.TryGetValue(key, out var defaultWeight);
                var overridden = _overrides.Priors.TryGetValue(key, out var weight);
                list.Add(new LearningPriorInfo(feature, value, action, overridden ? weight : defaultWeight, hasDefault ? defaultWeight : null, overridden));
            }

            return new LearningPriorsInfo(list, _definition.Rules.Select(r => new LearningRuleInfo(r.Kind, r.Action, r.Description)).ToList());
        }
    }

    public IReadOnlyList<LearningCurvePoint> Curve(int minutes)
    {
        lock (_gate)
        {
            var since = DateTimeOffset.UtcNow.AddMinutes(-Math.Clamp(minutes, 1, MaxMinutes)).ToUnixTimeMilliseconds();
            return _minutes
                .Where(m => m.Key >= since)
                .Select(m => new LearningCurvePoint(
                    m.Key,
                    m.Value.Decisions == 0 ? null : m.Value.Sum / m.Value.Decisions,
                    m.Value.Decisions,
                    m.Value.Decisions == 0 ? null : (double)m.Value.Explored / m.Value.Decisions))
                .ToList();
        }
    }

    public IReadOnlyList<LearningSnapshotInfo> Snapshots()
    {
        if (_store is null)
        {
            return [];
        }

        return _store.ListSnapshots()
            .Select(s => new LearningSnapshotInfo(s.Id, s.Label, s.At.ToUnixTimeMilliseconds(), s.Decisions, s.IncludesMotor))
            .ToList();
    }

    /// <summary>Até <paramref name="max"/> frases dos aprendizados mais fortes com evidência (ponte com a IA).</summary>
    public IReadOnlyList<string> LearnedPhrases(int max = 5, int minEvidence = 8)
    {
        lock (_gate)
        {
            var labels = FeatureLabels();
            var candidates = new List<(string Feature, string Action, double Weight, long Count)>();
            foreach (var feature in _model.KnownFeatures())
            {
                foreach (var action in Actions())
                {
                    var n = _model.WeightCount(feature, action);
                    if (n < minEvidence || action == ReflexDefinition.Idle)
                    {
                        continue;
                    }

                    var w = _model.WeightOf(feature, action);
                    if (double.IsFinite(w) && Math.Abs(w) >= 0.5)
                    {
                        candidates.Add((feature, action, w, n));
                    }
                }
            }

            return candidates
                .OrderByDescending(c => Math.Abs(c.Weight))
                .ThenByDescending(c => c.Count)
                .Take(max)
                .Select(c =>
                {
                    var (name, value) = SplitKey(c.Feature);
                    var label = labels.GetValueOrDefault(name) ?? name;
                    return $"Aprendi: com {label} = {value}, \"{c.Action}\" costuma dar {(c.Weight > 0 ? "certo" : "ruim")} ({c.Count} vezes).";
                })
                .ToList();
        }
    }

    // ------------------------------------------------------------------ Studio: ajustes

    /// <summary>
    /// Muda um peso (valor aprendido) ou a trava dele (manifesto). Travar com peso ≤ <see cref="ForbiddenThreshold"/> (ou
    /// <paramref name="forbid"/>) = "proibido" (−∞): a ação sai da lista quando a característica está presente.
    /// </summary>
    public void SetWeight(string feature, string value, string action, double? weight, bool lockIt, bool unlock, bool forbid)
    {
        var key = LearningConfig.CellKey(LearningNames.Key(feature.Trim(), value.Trim()), LearningNames.Action(action));
        if (weight is { } typed && (double.IsNegativeInfinity(typed) || typed <= ForbiddenThreshold))
        {
            forbid = forbid || lockIt;
            weight = lockIt || forbid ? double.NegativeInfinity : -LinearLearningModel.MaxWeight;
        }

        if (unlock || lockIt || forbid)
        {
            var lockValue = forbid ? double.NegativeInfinity : weight;
            if ((lockIt || forbid) && lockValue is null)
            {
                lock (_gate)
                {
                    lockValue = _model.WeightOf(SplitCell(key).Feature, SplitCell(key).Action);
                }
            }

            UpdateOverrides(o =>
            {
                if (unlock)
                {
                    o.Locks.Remove(key);
                }
                else if (lockValue is { } v)
                {
                    o.Locks[key] = double.IsNegativeInfinity(v) ? v : Math.Clamp(v, -LinearLearningModel.MaxWeight, LinearLearningModel.MaxWeight);
                }
            });
        }

        if (weight is { } w && !lockIt && !forbid && double.IsFinite(w))
        {
            lock (_gate)
            {
                var (featureKey, cleanAction) = SplitCell(key);
                _model.SetWeight(featureKey, cleanAction, w);
                _version++;
            }

            Changed?.Invoke(this, true);
        }
    }

    public void SetImpact(string id, double? value, double? windowS, double? halfLifeS, bool? enabled, bool reset)
    {
        lock (_gate)
        {
            if (AllImpactData().All(i => i.Id != id))
            {
                throw new KeyNotFoundException($"Impacto '{id}' não existe no reflexo '{Name}'.");
            }
        }

        UpdateOverrides(o =>
        {
            if (reset)
            {
                o.Impacts.Remove(id);
                return;
            }

            o.Impacts.TryGetValue(id, out var current);
            var updated = new ImpactOverride(
                Finite(value) ?? current?.Value,
                Positive(windowS) ?? current?.WindowS,
                Positive(halfLifeS) ?? current?.HalfLifeS,
                enabled ?? current?.Enabled);
            if (updated.IsEmpty)
            {
                o.Impacts.Remove(id);
            }
            else
            {
                o.Impacts[id] = updated;
            }
        });
    }

    public void SetPrior(string feature, string value, string action, double? weight, bool reset)
    {
        var key = LearningConfig.CellKey(LearningNames.Key(LearningNames.Feature(feature), value.Trim()), LearningNames.Action(action));
        UpdateOverrides(o =>
        {
            if (reset || weight is null)
            {
                o.Priors.Remove(key);
            }
            else if (double.IsFinite(weight.Value))
            {
                o.Priors[key] = Math.Clamp(weight.Value, -LinearLearningModel.MaxWeight, LinearLearningModel.MaxWeight);
            }
        });
    }

    public void SetTraining(bool on) => UpdateOverrides(o => o.Training = on);

    // ------------------------------------------------------------------ pontos de restauração, exportar, importar

    public async Task<string> CreateSnapshotAsync(string label, CancellationToken ct)
    {
        var store = _store ?? throw new InvalidOperationException("Este reflexo não grava o aprendizado (sem pasta de estado).");
        string model, stats, task;
        long decisions;
        IReflexChooser? chooser;
        string? motorModel;
        bool level2;
        lock (_gate)
        {
            model = BuildModelDocument();
            stats = BuildStatsDocument();
            decisions = _decisions;
            chooser = _chooser;
            motorModel = _motorModel;
            level2 = _definition.Level2;
            task = string.IsNullOrEmpty(_definition.Task) ? Name : _definition.Task;
        }

        var motor = level2 ? await SafeExportAsync(chooser, motorModel, task, ct).ConfigureAwait(false) : null;
        var meta = new LearningSnapshotRecord(
            LearningStores.NewSnapshotId(),
            string.IsNullOrWhiteSpace(label) ? "ponto" : label.Trim(),
            DateTimeOffset.UtcNow,
            decisions,
            motor is { Length: > 0 });
        var document = new JsonObject
        {
            ["id"] = meta.Id,
            ["label"] = meta.Label,
            ["at"] = meta.At.ToString("O", CultureInfo.InvariantCulture),
            ["decisions"] = meta.Decisions,
            ["includesMotor"] = meta.IncludesMotor,
            ["reflex"] = Name,
            ["task"] = task,
            ["motorModel"] = motorModel,
            ["model"] = JsonNode.Parse(model),
            ["stats"] = JsonNode.Parse(stats),
        };
        await System.Threading.Tasks.Task.Run(() => store.WriteSnapshot(meta, document.ToJsonString(s_indented), motor), ct).ConfigureAwait(false);
        return meta.Id;
    }

    public async Task RestoreSnapshotAsync(string id, CancellationToken ct)
    {
        var store = _store ?? throw new InvalidOperationException("Este reflexo não grava o aprendizado.");
        var snapshot = await System.Threading.Tasks.Task.Run(() => store.ReadSnapshot(id), ct).ConfigureAwait(false)
                       ?? throw new KeyNotFoundException($"Ponto de restauração '{id}' não encontrado.");
        using (var doc = JsonDocument.Parse(snapshot.Json))
        {
            lock (_gate)
            {
                if (doc.RootElement.TryGetProperty("model", out var model))
                {
                    LoadModelDocument(model);
                }

                if (doc.RootElement.TryGetProperty("stats", out var stats))
                {
                    LoadStatsDocument(stats);
                }

                _open.Clear();
                _version++;
            }
        }

        await ImportMotorAsync(snapshot.Motor, ct).ConfigureAwait(false);
        Changed?.Invoke(this, true);
    }

    public bool DeleteSnapshot(string id) => _store?.DeleteSnapshot(id) ?? false;

    public async Task ExportAsync(string path, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string model, stats, task;
        List<string> history;
        IReflexChooser? chooser;
        string? motorModel;
        bool level2;
        lock (_gate)
        {
            model = BuildModelDocument();
            stats = BuildStatsDocument();
            history = _history.Select(d => JsonSerializer.Serialize(d, Json)).ToList();
            chooser = _chooser;
            motorModel = _motorModel;
            level2 = _definition.Level2;
            task = string.IsNullOrEmpty(_definition.Task) ? Name : _definition.Task;
        }

        var motor = level2 ? await SafeExportAsync(chooser, motorModel, task, ct).ConfigureAwait(false) : null;
        var historyArray = new JsonArray();
        foreach (var line in history)
        {
            historyArray.Add(JsonNode.Parse(line));
        }

        var document = new JsonObject
        {
            ["format"] = "modbridge-aprendizado/1",
            ["reflex"] = Name,
            ["task"] = task,
            ["exportedAt"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            ["model"] = JsonNode.Parse(model),
            ["stats"] = JsonNode.Parse(stats),
            ["history"] = historyArray,
        };
        if (motor is { Length: > 0 })
        {
            document["motor"] = new JsonObject { ["model"] = motorModel, ["task"] = task, ["data"] = Convert.ToBase64String(motor) };
        }

        var full = Path.GetFullPath(path);
        await System.Threading.Tasks.Task.Run(() => LearningStores.WriteAtomic(full, LearningStores.Utf8(document.ToJsonString(s_indented))), ct)
            .ConfigureAwait(false);
    }

    public async Task ImportAsync(string path, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var text = await File.ReadAllTextAsync(Path.GetFullPath(path), ct).ConfigureAwait(false);
        byte[]? motor = null;
        using (var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true }))
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("model", out var model))
            {
                throw new InvalidDataException("O arquivo não é um aprendizado exportado pelo ModBridge (falta \"model\").");
            }

            var history = new List<LearningDecisionRecord>();
            if (root.TryGetProperty("history", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    if (item.Deserialize<LearningDecisionRecord>(Json) is { } record)
                    {
                        record.Closed = true;
                        history.Add(record);
                    }
                }
            }

            if (root.TryGetProperty("motor", out var motorElement) && motorElement.ValueKind == JsonValueKind.Object
                && motorElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String)
            {
                motor = Convert.FromBase64String(data.GetString() ?? string.Empty);
            }

            lock (_gate)
            {
                LoadModelDocument(model);
                if (root.TryGetProperty("stats", out var stats))
                {
                    LoadStatsDocument(stats);
                }

                _open.Clear();
                _history.Clear();
                foreach (var record in history.TakeLast(HistoryLimit))
                {
                    _history.AddLast(record);
                }

                _nextDecision = Math.Max(_nextDecision, (_history.Last?.Value.Id ?? 0) + 1);
                _toAppend.Clear();
                _historyRewrite = true;
                _version++;
            }
        }

        await ImportMotorAsync(motor, ct).ConfigureAwait(false);
        Changed?.Invoke(this, true);
    }

    // ------------------------------------------------------------------ reprocessar e zerar

    /// <summary>
    /// Recalcula <c>G</c> de cada decisão do histórico com a tabela de impactos atual (a partir das ocorrências brutas),
    /// reaprende os pesos do zero a partir do bom senso e manda ao motor as recompensas novas das decisões do nível 2.
    /// </summary>
    public async Task<LearningReprocessResult> ReprocessAsync(CancellationToken ct)
    {
        List<ReflexReprocessItem> items;
        int count;
        IReflexChooser? chooser;
        string? motorModel;
        string task;
        lock (_gate)
        {
            var decisions = _history.Where(d => d.Executed).OrderBy(d => d.At).ToList();
            var occurrences = new Dictionary<long, LearningRewardPartData>();
            foreach (var part in decisions.SelectMany(d => d.Parts))
            {
                occurrences.TryAdd(part.Occurrence, part);
            }

            foreach (var d in decisions)
            {
                d.Parts.Clear();
                d.Total = 0;
            }

            foreach (var occurrence in occurrences.Values.OrderBy(o => o.At))
            {
                var impact = GetImpact(occurrence.Impact);
                if (impact is null || !impact.Enabled)
                {
                    continue;
                }

                var value = impact.ValueFor(occurrence.Amount);
                if (value != 0 && double.IsFinite(value))
                {
                    Distribute(decisions, occurrence.Occurrence, impact, occurrence.Amount, value, occurrence.Entities, occurrence.Detail, occurrence.At);
                }
            }

            _model.Reset();
            _minutes.Clear();
            foreach (var d in decisions)
            {
                _model.NoteDecision(d.Key, d.FeatureKeys);
                _model.Learn(d.FeatureKeys, d.Action, d.Total);
                AddToStats(d);
            }

            items = decisions
                .Where(d => d.MotorDecisionId is not null)
                .Select(d => new ReflexReprocessItem(d.MotorDecisionId!, Math.Clamp(d.Total, -LinearLearningModel.MaxReward, LinearLearningModel.MaxReward), Parts(d)))
                .ToList();
            count = decisions.Count;
            chooser = _chooser;
            motorModel = _motorModel;
            task = string.IsNullOrEmpty(_definition.Task) ? Name : _definition.Task;
            _historyRewrite = true;
            _version++;
        }

        var sent = 0;
        if (chooser is not null && items.Count > 0)
        {
            try
            {
                await chooser.ReprocessAsync(motorModel, task, items, ct).ConfigureAwait(false);
                sent = items.Count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warn($"reflexo '{Name}': o motor não reprocessou ({ex.Message}).");
            }
        }

        Changed?.Invoke(this, true);
        return new LearningReprocessResult(count, sent);
    }

    /// <summary>Zera pesos, histórico e estatísticas (os pontos de restauração ficam); com <paramref name="includeMotor"/>, a tarefa no motor também.</summary>
    public async Task ResetAsync(bool includeMotor, CancellationToken ct)
    {
        IReflexChooser? chooser;
        string? motorModel;
        string task;
        lock (_gate)
        {
            _model.Reset();
            _open.Clear();
            _history.Clear();
            _toAppend.Clear();
            _minutes.Clear();
            _decisions = 0;
            _observations = 0;
            _credited = 0;
            _unattributed = 0;
            _level2Calls = 0;
            _level2LatencySum = 0;
            _level2OnTime = 0;
            _level2LastError = null;
            _historyRewrite = true;
            _version++;
            chooser = _chooser;
            motorModel = _motorModel;
            task = string.IsNullOrEmpty(_definition.Task) ? Name : _definition.Task;
        }

        if (includeMotor && chooser is not null)
        {
            try
            {
                await chooser.ResetAsync(motorModel, task, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warn($"reflexo '{Name}': não deu para zerar a tarefa no motor ({ex.Message}).");
            }
        }

        Changed?.Invoke(this, true);
    }

    // ------------------------------------------------------------------ gravação

    /// <summary>Lê o que está gravado (modelo, estatísticas, definição, histórico). Erros: log e começa do zero.</summary>
    public void Load()
    {
        if (_store is null)
        {
            return;
        }

        try
        {
            var definition = _store.ReadDocument(LearningDocuments.Definition);
            var model = _store.ReadDocument(LearningDocuments.Model);
            var stats = _store.ReadDocument(LearningDocuments.Stats);
            var history = _store.ReadHistory();
            lock (_gate)
            {
                if (definition is not null)
                {
                    TryLoad(LearningDocuments.Definition, definition, e => _definition = LearningDefinitionInfo.FromJson(e));
                    RebuildConfig();
                }

                if (model is not null)
                {
                    TryLoad(LearningDocuments.Model, model, LoadModelDocument);
                }

                if (stats is not null)
                {
                    TryLoad(LearningDocuments.Stats, stats, LoadStatsDocument);
                }

                foreach (var line in history.Skip(Math.Max(0, history.Count - HistoryLimit)))
                {
                    try
                    {
                        if (JsonSerializer.Deserialize<LearningDecisionRecord>(line, Json) is { } record)
                        {
                            record.Closed = true;
                            _history.AddLast(record);
                        }
                    }
                    catch (JsonException)
                    {
                        // Linha estragada: ignora (o resto do histórico serve).
                    }
                }

                _historyLinesOnDisk = history.Count;
                _nextDecision = Math.Max(_nextDecision, (_history.Last?.Value.Id ?? 0) + 1);
                _savedVersion = _version;
            }
        }
        catch (IOException ex)
        {
            _loadFailed = true;
            Log.Warn($"reflexo '{Name}': não foi possível ler o aprendizado gravado ({ex.Message}); começa do bom senso e não grava nesta execução.");
        }
    }

    /// <summary>Grava o que mudou (modelo, estatísticas, definição e o histórico novo). Erros vão para o log.</summary>
    public void Save()
    {
        if (_store is null || _loadFailed)
        {
            return;
        }

        string model, stats, definition;
        List<string>? append = null;
        List<string>? rewrite = null;
        long version;
        lock (_gate)
        {
            if (_version == _savedVersion && _toAppend.Count == 0 && !_historyRewrite)
            {
                return;
            }

            version = _version;
            model = BuildModelDocument();
            stats = BuildStatsDocument();
            definition = _definition.ToJson().ToJsonString(s_indented);
            if (_historyRewrite)
            {
                rewrite = _history.Select(d => JsonSerializer.Serialize(d, Json)).ToList();
            }
            else if (_toAppend.Count > 0)
            {
                append = _toAppend.Select(d => JsonSerializer.Serialize(d, Json)).ToList();
            }

            _toAppend.Clear();
            _historyRewrite = false;
        }

        try
        {
            _store.WriteDocument(LearningDocuments.Definition, definition);
            _store.WriteDocument(LearningDocuments.Model, model);
            _store.WriteDocument(LearningDocuments.Stats, stats);
            if (rewrite is not null)
            {
                _store.ReplaceHistory(rewrite);
                _historyLinesOnDisk = rewrite.Count;
            }
            else if (append is not null)
            {
                _store.AppendHistory(append);
                _historyLinesOnDisk += append.Count;
                if (_historyLinesOnDisk > HistoryCompactAt)
                {
                    _store.TrimHistory(HistoryLimit);
                    _historyLinesOnDisk = HistoryLimit;
                }
            }

            lock (_gate)
            {
                if (version > _savedVersion)
                {
                    _savedVersion = version;
                }

                _savedAt = DateTimeOffset.UtcNow;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (_gate)
            {
                // Tenta de novo na próxima gravação (o histórico volta inteiro).
                _historyRewrite = true;
            }

            Log.Warn($"reflexo '{Name}': não foi possível gravar o aprendizado ({ex.Message}).");
        }
    }

    /// <summary>Última gravação nesta execução.</summary>
    public DateTimeOffset? SavedAt
    {
        get
        {
            lock (_gate)
            {
                return _savedAt;
            }
        }
    }

    // ------------------------------------------------------------------ privado

    private static void Report(IReflexChooser chooser, string id, double reward, bool final, bool executed, IReadOnlyList<ReflexRewardPart> parts, string? note)
    {
        try
        {
            chooser.Report(id, reward, final, executed, parts, note);
        }
        catch (Exception)
        {
            // O motor pode ter caído: o nível 1 já aprendeu; nada a fazer.
        }
    }

    private async Task<byte[]?> SafeExportAsync(IReflexChooser? chooser, string? model, string task, CancellationToken ct)
    {
        if (chooser is null)
        {
            return null;
        }

        try
        {
            return await chooser.ExportAsync(model, task, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"reflexo '{Name}': o motor não exportou a tarefa ({ex.Message}); o ponto fica só com o nível 1.");
            return null;
        }
    }

    private async Task ImportMotorAsync(byte[]? motor, CancellationToken ct)
    {
        IReflexChooser? chooser;
        string? motorModel;
        string task;
        lock (_gate)
        {
            chooser = _chooser;
            motorModel = _motorModel;
            task = string.IsNullOrEmpty(_definition.Task) ? Name : _definition.Task;
        }

        if (motor is not { Length: > 0 } || chooser is null)
        {
            return;
        }

        try
        {
            await chooser.ImportAsync(motorModel, task, motor, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"reflexo '{Name}': o motor não importou a tarefa ({ex.Message}).");
        }
    }

    private void UpdateOverrides(Action<LearningOverrides> change)
    {
        LearningOverrides updated;
        if (_manifestPath is { } path)
        {
            updated = LearningSettings.Update(path, Name, change);
        }
        else
        {
            lock (_gate)
            {
                updated = _overrides.Clone();
            }

            change(updated);
        }

        lock (_gate)
        {
            _overrides = updated;
            RebuildConfig();
            _version++;
        }

        Changed?.Invoke(this, true);
    }

    private LearningOverrides SafeReadOverrides()
    {
        try
        {
            return LearningSettings.ReadFor(_manifestPath, Name);
        }
        catch (Exception)
        {
            return new LearningOverrides();
        }
    }

    /// <summary>Bom senso (código + Studio), viés e travas → modelo. Precisa do lock.</summary>
    private void RebuildConfig()
    {
        var priors = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var p in _definition.Priors)
        {
            priors[LearningConfig.CellKey(LearningNames.Key(p.Feature, p.Value), p.Action)] = p.Weight;
        }

        foreach (var (key, weight) in _overrides.Priors)
        {
            priors[key] = weight;
        }

        _model.Config = new LearningConfig
        {
            Priors = priors,
            Biases = new Dictionary<string, double>(_definition.Biases, StringComparer.Ordinal),
            Locks = new Dictionary<string, double>(_overrides.Locks, StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// Quanto uma decisão fica aberta: a maior janela entre os impactos declarados (padrão 10 s; sem impactos, 10 s).
    /// Precisa do lock.
    /// </summary>
    private TimeSpan DecisionWindowLocked()
    {
        TimeSpan? window = null;
        foreach (var data in _definition.Impacts)
        {
            if (GetImpact(data.Id) is { Enabled: true } effective && (window is null || effective.Window > window))
            {
                window = effective.Window;
            }
        }

        return window is { } w && w > TimeSpan.Zero ? w : MinDecisionWindow;
    }

    private IEnumerable<LearningImpactData> AllImpactData() =>
        _definition.Impacts.Any(i => i.Id == ManualImpactId) ? _definition.Impacts : _definition.Impacts.Append(LearningImpactData.Manual);

    private EffectiveImpact? GetImpact(string id)
    {
        var data = AllImpactData().FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.Ordinal));
        if (data is null)
        {
            return null;
        }

        _overrides.Impacts.TryGetValue(id, out var o);
        return new EffectiveImpact(
            data.Id,
            data.Label,
            data.Kind,
            o?.Value ?? data.BaseValue,
            data.PerAmount,
            data.Max,
            TimeSpan.FromSeconds(o?.WindowS ?? data.WindowS),
            TimeSpan.FromSeconds(o?.HalfLifeS ?? data.HalfLifeS),
            data.Causal,
            o?.Enabled ?? true);
    }

    private static bool Distribute(
        IReadOnlyList<LearningDecisionRecord> decisions,
        long occurrence,
        EffectiveImpact impact,
        double amount,
        double value,
        IReadOnlyList<string>? entities,
        string? detail,
        DateTimeOffset at)
    {
        var halfLife = Math.Max(0.001, impact.HalfLife.TotalSeconds);
        var weights = new List<(LearningDecisionRecord Decision, double Weight)>();
        foreach (var d in decisions)
        {
            if (!d.Executed)
            {
                continue;
            }

            var age = at - d.At;
            if (age < TimeSpan.FromMilliseconds(-50) || age > impact.Window)
            {
                continue;
            }

            var weight = Math.Pow(2, -Math.Max(0, age.TotalSeconds) / halfLife);
            if (impact.Causal && entities is { Count: > 0 })
            {
                weight *= d.TargetIn(entities) ? 1 : 0.25;
            }

            weights.Add((d, weight));
        }

        var sum = weights.Sum(w => w.Weight);
        if (weights.Count == 0 || sum <= 0)
        {
            return false;
        }

        foreach (var (d, weight) in weights)
        {
            var share = weight / sum;
            var credited = value * share;
            d.Parts.Add(new LearningRewardPartData(occurrence, impact.Id, impact.Label, impact.Kind, amount, share, credited, entities, detail, at));
            d.Total += credited;
        }

        return true;
    }

    private static IReadOnlyList<ReflexRewardPart> Parts(LearningDecisionRecord d) =>
        d.Parts
            .GroupBy(p => p.Impact, StringComparer.Ordinal)
            .Select(g => new ReflexRewardPart(
                g.Key,
                g.Sum(p => p.Value),
                string.Join("; ", g.Select(p => p.Detail).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.Ordinal).Take(2)) is { Length: > 0 } text ? text : null))
            .ToList();

    private void AddToHistory(LearningDecisionRecord d)
    {
        _history.AddLast(d);
        _toAppend.Add(d);
        while (_history.Count > HistoryLimit)
        {
            _history.RemoveFirst();
        }
    }

    private void AddToStats(LearningDecisionRecord d)
    {
        if (!d.Executed)
        {
            return;
        }

        var at = d.CloseAt == default ? d.At : d.CloseAt;
        var minute = new DateTimeOffset(at.UtcDateTime.Year, at.UtcDateTime.Month, at.UtcDateTime.Day, at.UtcDateTime.Hour, at.UtcDateTime.Minute, 0, TimeSpan.Zero)
            .ToUnixTimeMilliseconds();
        if (!_minutes.TryGetValue(minute, out var stat))
        {
            stat = new MinuteStat();
            _minutes[minute] = stat;
        }

        stat.Sum += Math.Clamp(d.Total, -LinearLearningModel.MaxReward, LinearLearningModel.MaxReward);
        stat.Decisions++;
        if (d.Explored)
        {
            stat.Explored++;
        }

        while (_minutes.Count > MaxMinutes)
        {
            _minutes.Remove(_minutes.Keys.First());
        }
    }

    private List<string> Actions()
    {
        var actions = _definition.Actions.Select(a => a.Name).ToList();
        if (!actions.Contains(ReflexDefinition.Idle))
        {
            actions.Add(ReflexDefinition.Idle);
        }

        return actions;
    }

    private Dictionary<string, string> FeatureLabels() =>
        _definition.Features
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Label, StringComparer.Ordinal);

    private string BuildModelDocument() => new JsonObject
    {
        ["formatVersion"] = 1,
        ["reflex"] = Name,
        ["task"] = string.IsNullOrEmpty(_definition.Task) ? Name : _definition.Task,
        ["savedAt"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
        ["model"] = _model.Serialize(),
        ["counters"] = new JsonObject
        {
            ["nextDecision"] = _nextDecision,
            ["nextOccurrence"] = _nextOccurrence,
            ["decisions"] = _decisions,
            ["observations"] = _observations,
            ["credited"] = _credited,
            ["unattributed"] = _unattributed,
        },
    }.ToJsonString(s_indented);

    private void LoadModelDocument(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("o modelo não é um objeto JSON");
        }

        if (root.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.Object)
        {
            var format = model.TryGetProperty("format", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
            if (string.Equals(format, _model.Format, StringComparison.Ordinal))
            {
                _model.Load(model);
            }
            else
            {
                _model.Reset();
                Log.Info($"reflexo '{Name}': o modelo gravado é de outro formato ({format ?? "?"}); começa do bom senso.");
            }
        }

        if (root.TryGetProperty("counters", out var counters) && counters.ValueKind == JsonValueKind.Object)
        {
            _nextDecision = Math.Max(_nextDecision, Long(counters, "nextDecision"));
            _nextOccurrence = Math.Max(_nextOccurrence, Long(counters, "nextOccurrence"));
            _decisions = Long(counters, "decisions");
            _observations = Long(counters, "observations");
            _credited = Long(counters, "credited");
            _unattributed = Long(counters, "unattributed");
        }
    }

    private string BuildStatsDocument()
    {
        var minutes = new JsonArray();
        foreach (var (at, stat) in _minutes)
        {
            minutes.Add(new JsonObject
            {
                ["at"] = at,
                ["sum"] = Math.Round(stat.Sum, 6),
                ["decisions"] = stat.Decisions,
                ["explored"] = stat.Explored,
            });
        }

        return new JsonObject
        {
            ["minutes"] = minutes,
            ["level2"] = new JsonObject
            {
                ["calls"] = _level2Calls,
                ["latencySum"] = Math.Round(_level2LatencySum, 3),
                ["onTime"] = _level2OnTime,
                ["lastError"] = _level2LastError,
            },
        }.ToJsonString(s_indented);
    }

    private void LoadStatsDocument(JsonElement root)
    {
        _minutes.Clear();
        if (root.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (root.TryGetProperty("minutes", out var minutes) && minutes.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in minutes.EnumerateArray())
            {
                if (m.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var at = Long(m, "at");
                var sum = m.TryGetProperty("sum", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetDouble(out var sd) && double.IsFinite(sd) ? sd : 0;
                _minutes[at] = new MinuteStat { Sum = sum, Decisions = (int)Long(m, "decisions"), Explored = (int)Long(m, "explored") };
            }
        }

        if (root.TryGetProperty("level2", out var level2) && level2.ValueKind == JsonValueKind.Object)
        {
            _level2Calls = Long(level2, "calls");
            _level2LatencySum = level2.TryGetProperty("latencySum", out var l) && l.ValueKind == JsonValueKind.Number && l.TryGetDouble(out var ld) ? ld : 0;
            _level2OnTime = Long(level2, "onTime");
            _level2LastError = level2.TryGetProperty("lastError", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
        }
    }

    private void TryLoad(string document, string json, Action<JsonElement> load)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            load(doc.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            if (document == LearningDocuments.Model)
            {
                _model.Reset();
            }

            var aside = _store?.SetAsideDocument(document);
            Log.Warn($"reflexo '{Name}': {document} gravado inválido ({ex.Message}); volta ao bom senso"
                     + (aside is null ? "." : $" (o arquivo ficou em {aside})."));
        }
    }

    private static long Long(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? Math.Max(0, n) : 0;

    private static (string Feature, string Value) SplitKey(string featureKey)
    {
        var index = featureKey.IndexOf('=', StringComparison.Ordinal);
        return index < 0 ? (featureKey, string.Empty) : (featureKey[..index], featureKey[(index + 1)..]);
    }

    private static (string Feature, string Action) SplitCell(string cellKey)
    {
        var index = cellKey.LastIndexOf('|');
        return index < 0 ? (cellKey, string.Empty) : (cellKey[..index], cellKey[(index + 1)..]);
    }

    internal static double? Finite(double? value) => value is { } v && double.IsFinite(v) ? v : null;

    /// <summary>Chamadas ao motor no último minuto. Precisa do lock.</summary>
    private long CallsLastMinute()
    {
        var since = Environment.TickCount64 - 60_000;
        while (_level2CallTimes.Count > 0 && _level2CallTimes.Peek() < since)
        {
            _level2CallTimes.Dequeue();
        }

        return _level2CallTimes.Count;
    }

    private static double? Positive(double? value) => value is { } v && double.IsFinite(v) && v > 0 ? v : null;

    private sealed class MinuteStat
    {
        public double Sum { get; set; }

        public int Decisions { get; set; }

        public int Explored { get; set; }
    }
}

/// <summary>Um impacto com os ajustes do Studio aplicados.</summary>
internal sealed record EffectiveImpact(
    string Id,
    string Label,
    string Kind,
    double BaseValue,
    bool PerAmount,
    double? Max,
    TimeSpan Window,
    TimeSpan HalfLife,
    bool Causal,
    bool Enabled)
{
    /// <summary>Valor de uma ocorrência: por unidade (dado do evento, segundos, valor manual) ou fixo; com teto.</summary>
    public double ValueFor(double amount)
    {
        var value = Kind == LearningImpactKinds.Manual || Kind == LearningImpactKinds.Continuous || PerAmount ? BaseValue * amount : BaseValue;
        if (Max is { } max && Math.Abs(value) > max)
        {
            value = Math.Sign(value) * max;
        }

        return value;
    }
}

/// <summary>Um impacto declarado (só dados).</summary>
internal sealed record LearningImpactData(
    string Id,
    string Label,
    string Kind,
    string Description,
    double BaseValue,
    bool PerAmount,
    double? Max,
    double WindowS,
    double HalfLifeS,
    bool Causal)
{
    /// <summary>O impacto implícito das recompensas manuais (valor = multiplicador).</summary>
    public static LearningImpactData Manual { get; } = new(
        ReflexLearning.ManualImpactId,
        "Recompensa manual (ctx.Reflexes.Reward)",
        LearningImpactKinds.Manual,
        "o valor passado em ctx.Reflexes.Reward(...), multiplicado por este valor",
        1,
        true,
        null,
        10,
        3,
        true);
}

internal sealed record LearningActionData(string Name, string Description);

internal sealed record LearningFeatureData(string Name, string Label, string Kind);

internal sealed record LearningRuleData(string Kind, string Action, string Description);

/// <summary>A declaração de um reflexo, só dados (gravada em <c>definicao</c>, para o Studio com o projeto parado).</summary>
internal sealed class LearningDefinitionInfo
{
    public static LearningDefinitionInfo Empty { get; } = new();

    public string Task { get; init; } = string.Empty;

    public List<LearningActionData> Actions { get; init; } = [];

    public List<LearningFeatureData> Features { get; init; } = [];

    public List<LearningImpactData> Impacts { get; init; } = [];

    public List<PriorDefinition> Priors { get; init; } = [];

    public Dictionary<string, double> Biases { get; init; } = new(StringComparer.Ordinal);

    public List<LearningRuleData> Rules { get; init; } = [];

    public bool Training { get; init; }

    public bool Level2 { get; init; }

    public string? Model { get; init; }

    public string? Character { get; init; }

    /// <summary>Copia os dados da declaração.</summary>
    public static LearningDefinitionInfo From(ReflexDefinition definition, string task)
    {
        var features = definition.Features.Select(f => new LearningFeatureData(f.Name, f.Label, f.Kind)).ToList();
        foreach (var (a, b) in definition.Crosses)
        {
            var labelA = definition.Features.FirstOrDefault(f => f.Name == a)?.Label ?? a;
            var labelB = definition.Features.FirstOrDefault(f => f.Name == b)?.Label ?? b;
            features.Add(new LearningFeatureData(a + LearningNames.CrossSeparator + b, labelA + " × " + labelB, LearningFeatureKinds.Cross));
        }

        return new LearningDefinitionInfo
        {
            Task = task,
            Actions = definition.Actions.Select(a => new LearningActionData(a.Name, a.Description)).ToList(),
            Features = features,
            Impacts = definition.Impacts.Select(Describe).ToList(),
            Priors = [.. definition.Priors],
            Biases = new Dictionary<string, double>(definition.Biases, StringComparer.Ordinal),
            Rules = definition.Forbids.Concat(definition.Forces).Select(r => new LearningRuleData(r.Kind, r.Action, r.Description)).ToList(),
            Training = definition.Training ?? false,
            Level2 = definition.Choose is not null,
            Model = definition.Choose?.Model,
            Character = definition.Character,
        };
    }

    public JsonObject ToJson() => (JsonObject)JsonSerializer.SerializeToNode(this, ReflexLearning.Json)!;

    public static LearningDefinitionInfo FromJson(JsonElement element) =>
        element.Deserialize<LearningDefinitionInfo>(ReflexLearning.Json) ?? Empty;

    private static LearningImpactData Describe(ImpactDefinition i)
    {
        string description;
        var value = LearningSettings.Format(i.BaseValue);
        if (i.Kind == LearningImpactKinds.Continuous)
        {
            description = $"enquanto a condição do código valer: {value} por segundo";
        }
        else if (i.Kind == LearningImpactKinds.Event)
        {
            var parts = new List<string> { $"quando {i.EventType}" };
            if (i.Victim is { } victim)
            {
                parts.Add($"quem sofre: {WhoText(victim)}");
            }

            if (i.Attacker is { } attacker)
            {
                parts.Add($"quem causa: {WhoText(attacker)}");
            }

            if (i.TargetCategory is { } category)
            {
                parts.Add($"a outra entidade é {category}");
            }

            if (i.TargetType is { } type)
            {
                parts.Add($"a outra entidade é {type}");
            }

            if (i.Where is not null)
            {
                parts.Add("com o filtro do código");
            }

            parts.Add(i.PerAmount is not null ? $"{value} por unidade de \"{i.AmountKey}\"" : $"{value} por vez");
            if (i.Max is { } max)
            {
                parts.Add($"teto {LearningSettings.Format(max)}");
            }

            description = string.Join("; ", parts);
        }
        else
        {
            description = $"manual: {value}";
        }

        return new LearningImpactData(
            i.Id,
            i.Label,
            i.Kind,
            description,
            i.BaseValue,
            i.Kind == LearningImpactKinds.Event && i.PerAmount is not null,
            i.Max,
            i.Window.TotalSeconds,
            i.HalfLife.TotalSeconds,
            i.Causal);
    }

    private static string WhoText(Who who) => who switch
    {
        Who.Self => "eu",
        Who.Owner => "o dono",
        Who.Ally => "um aliado",
        Who.Player => "um jogador",
        Who.Other => "outra entidade",
        _ => "qualquer um",
    };
}

/// <summary>Uma decisão (aberta ou no histórico), com as recompensas que chegaram (ocorrências brutas, para reprocessar).</summary>
internal sealed class LearningDecisionRecord
{
    public long Id { get; set; }

    public DateTimeOffset At { get; set; }

    public DateTimeOffset CloseAt { get; set; }

    /// <summary>0 = emergência, 1 = reflexo, 2 = motor.</summary>
    public int Level { get; set; }

    public string Action { get; set; } = string.Empty;

    public bool Explored { get; set; }

    public double Epsilon { get; set; }

    public string Key { get; set; } = string.Empty;

    public List<LearningNamedValue> Features { get; set; } = [];

    public List<LearningAlternativeData> Alternatives { get; set; } = [];

    public string? Target { get; set; }

    public List<string> Entities { get; set; } = [];

    public List<LearningRewardPartData> Parts { get; set; } = [];

    public double Total { get; set; }

    public bool Closed { get; set; }

    public bool Executed { get; set; } = true;

    public List<LearningWeightData> Why { get; set; } = [];

    public string? MotorDecisionId { get; set; }

    public string? Note { get; set; }

    /// <summary><c>caracteristica=valor</c> das características presentes.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> FeatureKeys => Features.Select(f => LearningNames.Key(f.Name, f.Value)).ToList();

    /// <summary>A entidade é o alvo da decisão (ou, sem alvo, uma das envolvidas)?</summary>
    public bool TargetIn(IReadOnlyList<string> entities) =>
        Target is { Length: > 0 } target && entities.Contains(target, StringComparer.Ordinal);

    public LearningDecisionInfo ToInfo(IReadOnlyDictionary<string, string> labels) => new(
        Id,
        At.ToUnixTimeMilliseconds(),
        Level,
        Action,
        Explored,
        Key,
        Features.Select(f => new LearningFeatureValue(f.Name, labels.TryGetValue(f.Name, out var label) ? label : null, f.Value)).ToList(),
        Alternatives.Select(a => new LearningAlternative(a.Action, ReflexLearning.Finite(a.Score), ReflexLearning.Finite(a.Prob), ReflexLearning.Finite(a.ProbLlm))).ToList(),
        Parts.Select(p => new LearningRewardInfo(p.Impact, p.Value, p.Detail ?? p.Label, p.At.ToUnixTimeMilliseconds())).ToList(),
        Total,
        Closed,
        Executed,
        Why.Select(w => new LearningWhy(w.Feature, ReflexLearning.Finite(w.Weight))).ToList());
}

internal sealed record LearningNamedValue(string Name, string Value);

internal sealed record LearningAlternativeData(string Action, double? Score, double? Prob, double? ProbLlm);

/// <summary>Uma ocorrência de impacto creditada a uma decisão (com o valor bruto, para reprocessar).</summary>
/// <param name="Occurrence">Id da ocorrência (a mesma em todas as decisões que dividiram o crédito).</param>
/// <param name="Amount">Dado bruto (pontos de dano, segundos, valor manual).</param>
/// <param name="Share">Fração do crédito desta decisão.</param>
/// <param name="Value">Valor creditado (já com a fração).</param>
/// <param name="Impact">O impacto (id).</param>
/// <param name="Label">Rótulo para mostrar.</param>
/// <param name="Kind">Tipo (evento, contínuo, manual).</param>
/// <param name="Entities">Entidades envolvidas.</param>
/// <param name="Detail">Detalhe curto.</param>
/// <param name="At">Quando (ms Unix).</param>
internal sealed record LearningRewardPartData(
    long Occurrence,
    string Impact,
    string Label,
    string Kind,
    double Amount,
    double Share,
    double Value,
    IReadOnlyList<string>? Entities,
    string? Detail,
    DateTimeOffset At);

internal sealed record LearningWeightData(string Feature, double Weight);
