using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModBridge.Scripting;

/// <summary>
/// Modelo do nível 1 (APRENDIZADO-3-NIVEIS §4.6): decide, aprende e se grava. Interface para trocar o modelo no futuro;
/// hoje: <see cref="LinearLearningModel"/>. Quem chama (o <see cref="ReflexLearning"/>) segura um lock: a implementação
/// não precisa ser thread-safe.
/// </summary>
internal interface ILearningModel
{
    /// <summary>Formato do estado gravado (outro formato ao carregar = começa do zero).</summary>
    string Format { get; }

    /// <summary>Bom senso, viés e travas em vigor (do código e do Studio).</summary>
    LearningConfig Config { get; set; }

    /// <summary>Nota de cada ação e a escolha (gulosa com exploração segura).</summary>
    LearningChoice Decide(LearningQuery query, Random random);

    /// <summary>Aprende com o retorno <paramref name="reward"/> (o <c>G</c> da decisão) da ação nas características.</summary>
    void Learn(IReadOnlyList<string> features, string action, double reward);

    /// <summary>Estado aprendido.</summary>
    JsonNode Serialize();

    /// <summary>Carrega o estado de <see cref="Serialize"/>.</summary>
    /// <exception cref="InvalidDataException">Estado inválido.</exception>
    void Load(JsonElement state);

    /// <summary>Esquece tudo (volta ao bom senso).</summary>
    void Reset();
}

/// <summary>Uma pergunta ao modelo.</summary>
/// <param name="Features">Características presentes (<c>caracteristica=valor</c>, inclusive combinações).</param>
/// <param name="Key">Chave da situação (exploração por chave).</param>
/// <param name="Actions">Ações permitidas agora (na ordem declarada; empate = a primeira).</param>
/// <param name="Critical">Perigo crítico: não explora.</param>
/// <param name="Training">Modo treino: explora mais.</param>
/// <param name="AllowExplore">É uma oportunidade de decisão nova (só então explora).</param>
/// <param name="PriorOnly">Modo seguro: só o bom senso (sem o aprendido, sem explorar).</param>
internal sealed record LearningQuery(
    IReadOnlyList<string> Features,
    string Key,
    IReadOnlyList<string> Actions,
    bool Critical,
    bool Training,
    bool AllowExplore,
    bool PriorOnly = false);

/// <summary>A escolha do modelo.</summary>
/// <param name="Action">A ação escolhida.</param>
/// <param name="Explored">Escolhida para explorar?</param>
/// <param name="Epsilon">Exploração que valia (0 = nenhuma).</param>
/// <param name="Scores">Nota de cada ação perguntada (−∞ = proibida por trava).</param>
/// <param name="Why">As características que mais pesaram na ação escolhida.</param>
internal sealed record LearningChoice(
    string Action,
    bool Explored,
    double Epsilon,
    IReadOnlyDictionary<string, double> Scores,
    IReadOnlyList<(string Feature, double Weight)> Why);

/// <summary>Bom senso (<c>Prior</c>), viés (<c>Bias</c>) e travas (Studio), já com as mudanças do manifesto.</summary>
internal sealed class LearningConfig
{
    public static LearningConfig Empty { get; } = new();

    /// <summary>Peso inicial por <c>caracteristica=valor|acao</c>.</summary>
    public IReadOnlyDictionary<string, double> Priors { get; init; } = new Dictionary<string, double>(StringComparer.Ordinal);

    /// <summary>Viés inicial por ação.</summary>
    public IReadOnlyDictionary<string, double> Biases { get; init; } = new Dictionary<string, double>(StringComparer.Ordinal);

    /// <summary>Trava por <c>caracteristica=valor|acao</c> (−∞ = proibida quando a característica está presente).</summary>
    public IReadOnlyDictionary<string, double> Locks { get; init; } = new Dictionary<string, double>(StringComparer.Ordinal);

    /// <summary>Chave de uma célula: <c>caracteristica=valor|acao</c>.</summary>
    public static string CellKey(string feature, string action) => feature + "|" + action;
}

/// <summary>
/// Modelo linear: <c>nota(ação) = viés(ação) + Σ peso(ação, característica=valor)</c> das características presentes
/// (inclusive combinações). Peso ainda não aprendido = o bom senso (ou 0); travado = o valor da trava (−∞ = proibida).
/// Atualização <c>w ← w + α·(G − nota)·x</c> com <c>x</c> normalizado (cada termo presente vale 1/k, para a nota andar
/// α do caminho até G sem oscilar), <c>α = 0,2/(1 + n/50)</c> (mínimo 0,02) por (ação, característica), <c>G</c> limitado
/// a ±20 e pesos a ±10. Exploração por chave da situação: <c>ε = max(0,02; 0,2/√(1+n))</c>; zero em perigo crítico;
/// só entre as plausíveis (nota ≥ melhor − 3); modo treino: <c>ε × 3</c>, mínimo 0,1.
/// </summary>
internal sealed class LinearLearningModel : ILearningModel
{
    /// <summary>Formato do estado.</summary>
    public const string FormatName = "linear/1";

    /// <summary>Limite de |G|.</summary>
    public const double MaxReward = 20;

    /// <summary>Limite de |peso|.</summary>
    public const double MaxWeight = 10;

    /// <summary>Distância da melhor nota para uma ação ainda ser plausível (exploração).</summary>
    public const double PlausibleGap = 3;

    private const int MaxKeys = 20_000;
    private const int MaxFeatures = 10_000;

    private readonly Dictionary<string, Cell> _bias = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, Cell>> _weights = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _keys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _features = new(StringComparer.Ordinal);

    public string Format => FormatName;

    public LearningConfig Config { get; set; } = LearningConfig.Empty;

    /// <summary>ε por chave (ver a classe).</summary>
    public static double Epsilon(long seen, bool training)
    {
        var epsilon = Math.Max(0.02, 0.2 / Math.Sqrt(1 + Math.Max(0, seen)));
        return training ? Math.Max(0.1, epsilon * 3) : epsilon;
    }

    /// <summary>α de uma célula que já aprendeu <paramref name="updates"/> vezes.</summary>
    public static double Alpha(long updates) => Math.Max(0.02, 0.2 / (1 + (Math.Max(0, updates) / 50.0)));

    public LearningChoice Decide(LearningQuery query, Random random)
    {
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        string? best = null;
        var bestScore = double.NegativeInfinity;
        foreach (var action in query.Actions)
        {
            var score = Score(action, query.Features, query.PriorOnly);
            scores[action] = score;
            if (double.IsFinite(score) && (best is null || score > bestScore))
            {
                best = action;
                bestScore = score;
            }
        }

        if (best is null)
        {
            var fallback = query.Actions.Contains(ReflexDefinition.Idle) ? ReflexDefinition.Idle : query.Actions.FirstOrDefault() ?? ReflexDefinition.Idle;
            return new LearningChoice(fallback, false, 0, scores, []);
        }

        var epsilon = query.Critical || query.PriorOnly ? 0 : Epsilon(KeyCount(query.Key), query.Training);
        var chosen = best;
        var explored = false;
        if (epsilon > 0 && query.AllowExplore)
        {
            var plausible = query.Actions
                .Where(a => a != best && scores.TryGetValue(a, out var s) && double.IsFinite(s) && s >= bestScore - PlausibleGap)
                .ToList();
            if (plausible.Count > 0 && random.NextDouble() < epsilon)
            {
                chosen = plausible[random.Next(plausible.Count)];
                explored = true;
            }
        }

        return new LearningChoice(chosen, explored, query.AllowExplore ? epsilon : 0, scores, Why(chosen, query.Features, query.PriorOnly));
    }

    public void Learn(IReadOnlyList<string> features, string action, double reward)
    {
        if (!double.IsFinite(reward))
        {
            return;
        }

        var g = Math.Clamp(reward, -MaxReward, MaxReward);
        var prediction = Score(action, features, priorOnly: false);
        if (!double.IsFinite(prediction))
        {
            return;
        }

        var terms = new List<Cell>(features.Count + 1)
        {
            GetOrCreate(_bias, action, BiasPrior(action)),
        };
        foreach (var feature in features)
        {
            if (Config.Locks.ContainsKey(LearningConfig.CellKey(feature, action)))
            {
                continue;
            }

            if (!_weights.TryGetValue(feature, out var row))
            {
                row = new Dictionary<string, Cell>(StringComparer.Ordinal);
                _weights[feature] = row;
            }

            terms.Add(GetOrCreate(row, action, Prior(feature, action) ?? 0));
        }

        var step = (g - prediction) / terms.Count;
        foreach (var cell in terms)
        {
            cell.W = Math.Clamp(cell.W + (Alpha(cell.N) * step), -MaxWeight, MaxWeight);
            cell.N++;
        }
    }

    /// <summary>Uma decisão foi tomada nesta situação (conta para a exploração e para o Studio).</summary>
    public void NoteDecision(string key, IReadOnlyList<string> features)
    {
        _keys[key] = KeyCount(key) + 1;
        foreach (var feature in features)
        {
            _features[feature] = (_features.TryGetValue(feature, out var n) ? n : 0) + 1;
        }

        Trim(_keys, MaxKeys);
        Trim(_features, MaxFeatures);
    }

    /// <summary>Quantas decisões nesta chave.</summary>
    public long KeyCount(string key) => _keys.TryGetValue(key, out var n) ? n : 0;

    /// <summary>Nota da ação (−∞ = proibida por trava). <paramref name="priorOnly"/>: só o bom senso.</summary>
    public double Score(string action, IReadOnlyList<string> features, bool priorOnly)
    {
        var total = priorOnly ? BiasPrior(action) : BiasOf(action);
        foreach (var feature in features)
        {
            var w = WeightOf(feature, action, priorOnly);
            if (double.IsNegativeInfinity(w))
            {
                return double.NegativeInfinity;
            }

            total += w;
        }

        return total;
    }

    /// <summary>Peso em vigor (trava, aprendido ou bom senso).</summary>
    public double WeightOf(string feature, string action, bool priorOnly = false)
    {
        if (Config.Locks.TryGetValue(LearningConfig.CellKey(feature, action), out var locked))
        {
            return locked;
        }

        if (!priorOnly && _weights.TryGetValue(feature, out var row) && row.TryGetValue(action, out var cell))
        {
            return cell.W;
        }

        return Prior(feature, action) ?? 0;
    }

    /// <summary>Viés em vigor.</summary>
    public double BiasOf(string action) => _bias.TryGetValue(action, out var cell) ? cell.W : BiasPrior(action);

    /// <summary>Quantas vezes o viés da ação aprendeu.</summary>
    public long BiasCount(string action) => _bias.TryGetValue(action, out var cell) ? cell.N : 0;

    /// <summary>Quantas vezes o peso (característica, ação) aprendeu.</summary>
    public long WeightCount(string feature, string action) =>
        _weights.TryGetValue(feature, out var row) && row.TryGetValue(action, out var cell) ? cell.N : 0;

    /// <summary>Quantas decisões viram a característica.</summary>
    public long FeatureCount(string feature) => _features.TryGetValue(feature, out var n) ? n : 0;

    /// <summary>Características conhecidas (vistas, aprendidas, com bom senso ou trava).</summary>
    public IReadOnlyList<string> KnownFeatures()
    {
        var all = new HashSet<string>(_features.Keys, StringComparer.Ordinal);
        all.UnionWith(_weights.Keys);
        foreach (var key in Config.Priors.Keys.Concat(Config.Locks.Keys))
        {
            var bar = key.LastIndexOf('|');
            if (bar > 0)
            {
                all.Add(key[..bar]);
            }
        }

        return all.OrderBy(f => f, StringComparer.Ordinal).ToList();
    }

    /// <summary>Muda um peso aprendido à mão (Studio): vale como se já tivesse aprendido isso.</summary>
    public void SetWeight(string feature, string action, double weight)
    {
        if (!_weights.TryGetValue(feature, out var row))
        {
            row = new Dictionary<string, Cell>(StringComparer.Ordinal);
            _weights[feature] = row;
        }

        var cell = GetOrCreate(row, action, weight);
        cell.W = Math.Clamp(weight, -MaxWeight, MaxWeight);
    }

    /// <summary>As características que mais pesaram na nota da ação (até 5; <c>(viés)</c> conta).</summary>
    public IReadOnlyList<(string Feature, double Weight)> Why(string action, IReadOnlyList<string> features, bool priorOnly = false)
    {
        var parts = new List<(string Feature, double Weight)> { ("(viés)", priorOnly ? BiasPrior(action) : BiasOf(action)) };
        parts.AddRange(features.Select(f => (f, WeightOf(f, action, priorOnly))));
        return parts
            .Where(p => p.Weight != 0)
            .OrderByDescending(p => double.IsInfinity(p.Weight) ? double.MaxValue : Math.Abs(p.Weight))
            .Take(5)
            .ToList();
    }

    public JsonNode Serialize()
    {
        var bias = new JsonObject();
        foreach (var (action, cell) in _bias.OrderBy(b => b.Key, StringComparer.Ordinal))
        {
            bias[action] = cell.ToJson();
        }

        var weights = new JsonObject();
        foreach (var (feature, row) in _weights.OrderBy(w => w.Key, StringComparer.Ordinal))
        {
            var cells = new JsonObject();
            foreach (var (action, cell) in row.OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                cells[action] = cell.ToJson();
            }

            weights[feature] = cells;
        }

        var keys = new JsonObject();
        foreach (var (key, n) in _keys.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            keys[key] = n;
        }

        var features = new JsonObject();
        foreach (var (feature, n) in _features.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            features[feature] = n;
        }

        return new JsonObject
        {
            ["format"] = FormatName,
            ["bias"] = bias,
            ["weights"] = weights,
            ["keys"] = keys,
            ["features"] = features,
        };
    }

    public void Load(JsonElement state)
    {
        if (state.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("o estado do modelo não é um objeto JSON");
        }

        Reset();
        if (state.TryGetProperty("bias", out var bias) && bias.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in bias.EnumerateObject())
            {
                _bias[p.Name] = Cell.FromJson(p.Value);
            }
        }

        if (state.TryGetProperty("weights", out var weights) && weights.ValueKind == JsonValueKind.Object)
        {
            foreach (var feature in weights.EnumerateObject())
            {
                if (feature.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var row = new Dictionary<string, Cell>(StringComparer.Ordinal);
                foreach (var cell in feature.Value.EnumerateObject())
                {
                    row[cell.Name] = Cell.FromJson(cell.Value);
                }

                _weights[feature.Name] = row;
            }
        }

        ReadCounts(state, "keys", _keys);
        ReadCounts(state, "features", _features);
    }

    public void Reset()
    {
        _bias.Clear();
        _weights.Clear();
        _keys.Clear();
        _features.Clear();
    }

    // ------------------------------------------------------------------ privado

    private double? Prior(string feature, string action) =>
        Config.Priors.TryGetValue(LearningConfig.CellKey(feature, action), out var w) ? w : null;

    private double BiasPrior(string action) => Config.Biases.TryGetValue(action, out var w) ? w : 0;

    private static Cell GetOrCreate(Dictionary<string, Cell> map, string key, double initial)
    {
        if (!map.TryGetValue(key, out var cell))
        {
            cell = new Cell { W = Math.Clamp(initial, -MaxWeight, MaxWeight) };
            map[key] = cell;
        }

        return cell;
    }

    private static void ReadCounts(JsonElement state, string name, Dictionary<string, long> target)
    {
        if (!state.TryGetProperty(name, out var counts) || counts.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var p in counts.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt64(out var n) && n > 0)
            {
                target[p.Name] = n;
            }
        }
    }

    /// <summary>Esquecimento dos menos vistos quando passa do limite (não acontece no uso normal).</summary>
    private static void Trim(Dictionary<string, long> counts, int max)
    {
        if (counts.Count <= max)
        {
            return;
        }

        foreach (var key in counts.OrderBy(c => c.Value).Take(counts.Count - (max * 9 / 10)).Select(c => c.Key).ToList())
        {
            counts.Remove(key);
        }
    }

    /// <summary>Um peso aprendido e quantas vezes aprendeu.</summary>
    private sealed class Cell
    {
        public double W { get; set; }

        public long N { get; set; }

        public JsonObject ToJson() => new() { ["w"] = Math.Round(W, 6), ["n"] = N };

        public static Cell FromJson(JsonElement e)
        {
            var w = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("w", out var wv) && wv.ValueKind == JsonValueKind.Number
                    && wv.TryGetDouble(out var wd) && double.IsFinite(wd) ? wd : 0;
            var n = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("n", out var nv) && nv.ValueKind == JsonValueKind.Number
                    && nv.TryGetInt64(out var nl) ? nl : 0;
            return new Cell { W = Math.Clamp(w, -MaxWeight, MaxWeight), N = Math.Max(0, n) };
        }
    }
}
