using System.Text;
using System.Text.Json;

namespace ModBridge.Scripting;

/// <summary>
/// Uma sugestão de peso pendente (nível 4, NIVEL-4-E-PLANOS §9.3; RPC <c>learning/suggestions</c>). A IA revisa as
/// decisões dos reflexos depois de cada luta e sugere; <b>nada é aplicado sozinho</b>: aceitar aplica pelo mesmo caminho
/// de <c>learning/impacts/set</c> e <c>learning/priors/set</c>.
/// </summary>
/// <param name="Id">Identificador (para aceitar/recusar).</param>
/// <param name="At">Quando foi sugerida (ms Unix).</param>
/// <param name="Kind"><c>impacto</c> | <c>bom_senso</c> (<see cref="LearningSuggestionKinds"/>).</param>
/// <param name="Target">Impacto: o id; bom senso: <c>caracteristica=valor|acao</c> (a chave do manifesto).</param>
/// <param name="Current">O valor de agora (nulo = bom senso ainda não declarado).</param>
/// <param name="Suggested">O valor sugerido.</param>
/// <param name="Reason">O porquê (pt-BR, curto).</param>
public sealed record LearningSuggestionInfo(string Id, long At, string Kind, string Target, double? Current, double Suggested, string Reason);

/// <summary>Valores de <see cref="LearningSuggestionInfo.Kind"/>.</summary>
public static class LearningSuggestionKinds
{
    /// <summary>Mudar o valor de um impacto (recompensa).</summary>
    public const string Impact = "impacto";

    /// <summary>Mudar o peso de bom senso de uma ação numa característica=valor.</summary>
    public const string Prior = "bom_senso";
}

/// <summary>Uma sugestão guardada em <c>sugestoes.json</c> (com os campos para aplicar).</summary>
internal sealed class LearningSuggestionData
{
    public string Id { get; set; } = string.Empty;

    public long At { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string Target { get; set; } = string.Empty;

    public double? Current { get; set; }

    public double Suggested { get; set; }

    public string Reason { get; set; } = string.Empty;

    /// <summary>Impacto (tipo <c>impacto</c>).</summary>
    public string? Impact { get; set; }

    /// <summary>Característica (tipo <c>bom_senso</c>).</summary>
    public string? Feature { get; set; }

    /// <summary>Valor da característica (tipo <c>bom_senso</c>).</summary>
    public string? Value { get; set; }

    /// <summary>Ação (tipo <c>bom_senso</c>).</summary>
    public string? Action { get; set; }

    public LearningSuggestionInfo ToInfo(double? current) => new(Id, At, Kind, Target, current, Suggested, Reason);
}

/// <summary>
/// As sugestões pendentes de cada reflexo: <c>&lt;estado&gt;/aprendizado/&lt;reflexo&gt;/sugestoes.json</c> (lista JSON;
/// no máximo <see cref="MaxPending"/>, as mais velhas saem; a mesma mudança sugerida de novo troca a anterior).
/// </summary>
internal static class LearningSuggestions
{
    /// <summary>Arquivo das sugestões dentro da pasta do reflexo.</summary>
    public const string FileName = "sugestoes.json";

    /// <summary>Quantas ficam pendentes por reflexo.</summary>
    public const int MaxPending = 30;

    /// <summary>Quantas a revisão de uma luta gera, no máximo (somando os reflexos).</summary>
    public const int MaxPerFight = 3;

    private static readonly object s_lock = new();

    /// <summary>O arquivo de um reflexo.</summary>
    public static string PathFor(string root, string reflex) => Path.Combine(LearningStores.FolderFor(root, reflex), FileName);

    /// <summary>A chave de bom senso (<c>caracteristica=valor|acao</c>), a mesma do manifesto.</summary>
    public static string PriorTarget(string feature, string value, string action) =>
        LearningConfig.CellKey(LearningNames.Key(feature, value), action);

    /// <summary>
    /// <c>learning/suggestions</c>: as pendentes, mais novas primeiro, com o valor de agora (o impacto ou o bom senso pode
    /// ter mudado depois da sugestão). Sem pasta de estado = vazio.
    /// </summary>
    public static IReadOnlyList<LearningSuggestionInfo> List(string? root, ReflexLearning learning)
    {
        if (root is null)
        {
            return [];
        }

        var list = Read(root, learning.Name);
        if (list.Count == 0)
        {
            return [];
        }

        var impacts = learning.Impacts().ToDictionary(i => i.Id, i => i.Value, StringComparer.Ordinal);
        var priors = learning.Priors().Priors.ToDictionary(p => PriorTarget(p.Feature, p.Value, p.Action), p => p.Weight, StringComparer.Ordinal);
        return list
            .OrderByDescending(s => s.At)
            .Select(s => s.ToInfo(s.Kind == LearningSuggestionKinds.Impact
                ? impacts.TryGetValue(s.Impact ?? s.Target, out var value) ? value : s.Current
                : priors.TryGetValue(s.Target, out var weight) ? weight : s.Current))
            .ToList();
    }

    /// <summary>
    /// <c>learning/suggestions/accept</c>: aplica pelo mesmo caminho de <c>impacts/set</c>/<c>priors/set</c> (grava o ajuste
    /// no manifesto; vale na hora com o projeto rodando) e tira da lista.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Sugestão (ou impacto) que não existe.</exception>
    public static async Task<LearningOk> AcceptAsync(LearningCenter center, string? root, string reflex, string id)
    {
        var clean = Required(id);
        var item = Find(root, reflex, clean)
                   ?? throw new KeyNotFoundException($"Sugestão '{clean}' não encontrada no reflexo '{reflex}' (já aceita ou recusada?).");
        if (item.Kind == LearningSuggestionKinds.Impact)
        {
            await center.SetImpactAsync(reflex, item.Impact ?? item.Target, item.Suggested, null, null, null, reset: false).ConfigureAwait(false);
        }
        else if (item.Kind == LearningSuggestionKinds.Prior && item.Feature is { } feature && item.Action is { } action)
        {
            await center.SetPriorAsync(reflex, feature, item.Value ?? string.Empty, action, item.Suggested, reset: false).ConfigureAwait(false);
        }
        else
        {
            throw new InvalidOperationException($"Sugestão '{clean}' com tipo desconhecido ('{item.Kind}').");
        }

        Remove(root!, reflex, clean);
        return new LearningOk(true, clean);
    }

    /// <summary><c>learning/suggestions/reject</c>: tira da lista sem aplicar.</summary>
    /// <exception cref="KeyNotFoundException">Sugestão que não existe.</exception>
    public static LearningOk Reject(string? root, string reflex, string id)
    {
        var clean = Required(id);
        if (root is null || !Remove(root, reflex, clean))
        {
            throw new KeyNotFoundException($"Sugestão '{clean}' não encontrada no reflexo '{reflex}' (já aceita ou recusada?).");
        }

        return new LearningOk(true, clean);
    }

    /// <summary>Guarda sugestões novas (a mesma mudança pendente é trocada; corta para <see cref="MaxPending"/>).</summary>
    public static void Add(string root, string reflex, IReadOnlyList<LearningSuggestionData> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        lock (s_lock)
        {
            var list = Read(root, reflex);
            foreach (var item in items)
            {
                list.RemoveAll(s => s.Kind == item.Kind && string.Equals(s.Target, item.Target, StringComparison.Ordinal));
                list.Add(item);
            }

            list = [.. list.OrderBy(s => s.At)];
            if (list.Count > MaxPending)
            {
                list.RemoveRange(0, list.Count - MaxPending);
            }

            Write(root, reflex, list);
        }
    }

    /// <summary>Um id novo, curto.</summary>
    public static string NewId() => "s" + Guid.NewGuid().ToString("N")[..10];

    // ------------------------------------------------------------------ arquivo

    private static LearningSuggestionData? Find(string? root, string reflex, string id) =>
        root is null ? null : Read(root, reflex).FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));

    private static bool Remove(string root, string reflex, string id)
    {
        lock (s_lock)
        {
            var list = Read(root, reflex);
            if (list.RemoveAll(s => string.Equals(s.Id, id, StringComparison.Ordinal)) == 0)
            {
                return false;
            }

            Write(root, reflex, list);
            return true;
        }
    }

    private static List<LearningSuggestionData> Read(string root, string reflex)
    {
        var path = PathFor(root, reflex);
        lock (s_lock)
        {
            if (!File.Exists(path))
            {
                return [];
            }

            try
            {
                var list = JsonSerializer.Deserialize<List<LearningSuggestionData>>(File.ReadAllText(path, Encoding.UTF8), ReflexLearning.Json);
                return list?.Where(s => s is not null && s.Id.Length > 0).ToList() ?? [];
            }
            catch (JsonException)
            {
                // Arquivo estragado: começa de novo (as sugestões são descartáveis).
                return [];
            }
        }
    }

    private static void Write(string root, string reflex, List<LearningSuggestionData> list)
    {
        var path = PathFor(root, reflex);
        if (list.Count == 0)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return;
        }

        LearningStores.WriteAtomic(path, LearningStores.Utf8(JsonSerializer.Serialize(list, ReflexLearning.Json)));
    }

    private static string Required(string? id)
    {
        var clean = id?.Trim() ?? string.Empty;
        return clean.Length == 0 ? throw new ArgumentException("Informe o(a) sugestão (id).") : clean;
    }
}
