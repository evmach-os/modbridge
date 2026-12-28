using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModBridge.Scripting;

/// <summary>Mudança de um impacto feita no Studio.</summary>
internal sealed record ImpactOverride(double? Value, double? WindowS, double? HalfLifeS, bool? Enabled)
{
    public bool IsEmpty => Value is null && WindowS is null && HalfLifeS is null && Enabled is null;
}

/// <summary>Ajustes de um reflexo feitos no Studio (impactos, bom senso, travas, modo treino).</summary>
internal sealed class LearningOverrides
{
    public Dictionary<string, ImpactOverride> Impacts { get; } = new(StringComparer.Ordinal);

    /// <summary>Peso por <c>caracteristica=valor|acao</c>.</summary>
    public Dictionary<string, double> Priors { get; } = new(StringComparer.Ordinal);

    /// <summary>Trava por <c>caracteristica=valor|acao</c> (−∞ = proibida).</summary>
    public Dictionary<string, double> Locks { get; } = new(StringComparer.Ordinal);

    public bool? Training { get; set; }

    public LearningOverrides Clone()
    {
        var copy = new LearningOverrides { Training = Training };
        foreach (var (k, v) in Impacts)
        {
            copy.Impacts[k] = v;
        }

        foreach (var (k, v) in Priors)
        {
            copy.Priors[k] = v;
        }

        foreach (var (k, v) in Locks)
        {
            copy.Locks[k] = v;
        }

        return copy;
    }
}

/// <summary>
/// Seção <c>"learning"</c> do manifesto do projeto (APRENDIZADO-3-NIVEIS §9.3):
/// <c>{ "&lt;reflexo&gt;": { "impacts": { "&lt;id&gt;": { "value", "windowS", "halfLifeS", "enabled" } },
/// "priors": { "caracteristica=valor|acao": peso }, "locks": { "caracteristica=valor|acao": peso ou "-inf" },
/// "training": bool } }</c>. Vale para projeto próprio e para nativo vinculado (fica no manifesto do usuário). Gravar
/// relê o arquivo e troca só esta seção: as outras chaves (inclusive as que o host não conhece) ficam como estão.
/// </summary>
internal static class LearningSettings
{
    /// <summary>Nome da seção.</summary>
    public const string SectionName = "learning";

    /// <summary>Texto de −∞ no JSON.</summary>
    public const string NegativeInfinity = "-inf";

    private static readonly object s_writeLock = new();

    private static readonly JsonDocumentOptions s_read = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    private static readonly JsonSerializerOptions s_write = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>A propriedade é a seção <c>"learning"</c>?</summary>
    public static bool IsSection(string propertyName) => string.Equals(propertyName, SectionName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Ajustes de todos os reflexos (manifesto ausente ou inválido = nenhum).</summary>
    public static Dictionary<string, LearningOverrides> Read(string? manifestPath)
    {
        var result = new Dictionary<string, LearningOverrides>(StringComparer.OrdinalIgnoreCase);
        if (TryReadSection(manifestPath, out var section))
        {
            foreach (var reflex in section.EnumerateObject())
            {
                if (reflex.Value.ValueKind == JsonValueKind.Object)
                {
                    result[reflex.Name] = Parse(reflex.Value);
                }
            }
        }

        return result;
    }

    /// <summary>Ajustes de um reflexo (sem ajustes = vazio).</summary>
    public static LearningOverrides ReadFor(string? manifestPath, string reflex) =>
        Read(manifestPath).TryGetValue(reflex, out var overrides) ? overrides : new LearningOverrides();

    /// <summary>Muda os ajustes de um reflexo e grava só a seção <c>"learning"</c> do manifesto. Devolve os ajustes novos.</summary>
    /// <exception cref="IOException">Não deu para ler/gravar o manifesto.</exception>
    public static LearningOverrides Update(string manifestPath, string reflex, Action<LearningOverrides> change)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        ArgumentNullException.ThrowIfNull(change);
        lock (s_writeLock)
        {
            var root = ReadManifest(manifestPath);
            var sectionKey = root.Select(p => p.Key).FirstOrDefault(IsSection) ?? SectionName;
            if (root[sectionKey] is not JsonObject section)
            {
                section = new JsonObject();
                root[sectionKey] = section;
            }

            var reflexKey = section.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, reflex, StringComparison.OrdinalIgnoreCase)) ?? reflex;
            LearningOverrides current;
            if (section[reflexKey] is JsonObject existing)
            {
                using var doc = JsonDocument.Parse(existing.ToJsonString());
                current = Parse(doc.RootElement);
            }
            else
            {
                current = new LearningOverrides();
            }

            change(current);
            section[reflexKey] = ToJson(current);

            WriteManifest(manifestPath, root);
            return current;
        }
    }

    /// <summary>Troca (ou tira, com nulo) a seção inteira.</summary>
    /// <exception cref="IOException">Não deu para ler/gravar o manifesto.</exception>
    public static void ReplaceSection(string manifestPath, JsonElement? section)
    {
        lock (s_writeLock)
        {
            var root = ReadManifest(manifestPath);
            var had = root.Select(p => p.Key).Where(IsSection).ToList();
            if (had.Count == 0 && section is null)
            {
                return;
            }

            had.ForEach(k => root.Remove(k));
            if (section is { ValueKind: JsonValueKind.Object } value)
            {
                root[SectionName] = JsonObject.Create(value);
            }

            WriteManifest(manifestPath, root);
        }
    }

    private static JsonObject ReadManifest(string manifestPath)
    {
        try
        {
            var text = File.Exists(manifestPath) ? File.ReadAllText(manifestPath, Encoding.UTF8) : "{}";
            return JsonNode.Parse(text, documentOptions: s_read) as JsonObject ?? throw new InvalidDataException("o manifesto não é um objeto JSON");
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new IOException($"não foi possível ler o manifesto ({manifestPath}): {ex.Message}", ex);
        }
    }

    private static void WriteManifest(string manifestPath, JsonObject root)
    {
        try
        {
            LearningStores.WriteAtomic(manifestPath, LearningStores.Utf8(root.ToJsonString(s_write) + Environment.NewLine));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException)
        {
            throw new IOException($"não foi possível gravar o manifesto ({manifestPath}): {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Para o <c>ScriptProject.SaveManifest</c>: escreve a seção <c>"learning"</c> como está no disco agora (é gravada à
    /// parte pelo Studio); sem ela no disco, a que veio na leitura (<paramref name="extras"/>), se havia.
    /// </summary>
    internal static void WriteSection(Utf8JsonWriter writer, string manifestPath, IEnumerable<KeyValuePair<string, JsonElement>> extras)
    {
        if (TryReadSection(manifestPath, out var fresh))
        {
            writer.WritePropertyName(SectionName);
            fresh.WriteTo(writer);
            return;
        }

        foreach (var (name, value) in extras)
        {
            if (IsSection(name))
            {
                writer.WritePropertyName(name);
                value.WriteTo(writer);
                return;
            }
        }
    }

    // ------------------------------------------------------------------ privado

    private static bool TryReadSection(string? manifestPath, out JsonElement section)
    {
        section = default;
        if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath, Encoding.UTF8), s_read);
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (IsSection(property.Name) && property.Value.ValueKind == JsonValueKind.Object)
                {
                    section = property.Value.Clone();
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
        }

        return false;
    }

    private static LearningOverrides Parse(JsonElement obj)
    {
        var result = new LearningOverrides();
        if (obj.TryGetProperty("impacts", out var impacts) && impacts.ValueKind == JsonValueKind.Object)
        {
            foreach (var impact in impacts.EnumerateObject())
            {
                if (impact.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var value = new ImpactOverride(
                    Number(impact.Value, "value"),
                    Number(impact.Value, "windowS"),
                    Number(impact.Value, "halfLifeS"),
                    impact.Value.TryGetProperty("enabled", out var e) && e.ValueKind is JsonValueKind.True or JsonValueKind.False ? e.GetBoolean() : null);
                if (!value.IsEmpty)
                {
                    result.Impacts[impact.Name] = value;
                }
            }
        }

        ReadWeights(obj, "priors", result.Priors, allowNegativeInfinity: false);
        ReadWeights(obj, "locks", result.Locks, allowNegativeInfinity: true);
        if (obj.TryGetProperty("training", out var training) && training.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            result.Training = training.GetBoolean();
        }

        return result;
    }

    private static void ReadWeights(JsonElement obj, string name, Dictionary<string, double> target, bool allowNegativeInfinity)
    {
        if (!obj.TryGetProperty(name, out var section) || section.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var p in section.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDouble(out var w) && double.IsFinite(w))
            {
                // Trava ≤ −1e6 = "proibido" (−∞), como o Studio escreve.
                target[p.Name] = allowNegativeInfinity && w <= ReflexLearning.ForbiddenThreshold ? double.NegativeInfinity : w;
            }
            else if (allowNegativeInfinity && p.Value.ValueKind == JsonValueKind.String && IsNegativeInfinity(p.Value.GetString()))
            {
                target[p.Name] = double.NegativeInfinity;
            }
        }
    }

    private static bool IsNegativeInfinity(string? text) =>
        text is not null && (text.Trim() is "-inf" or "-∞" or "−∞" or "-Infinity" || string.Equals(text.Trim(), "proibido", StringComparison.OrdinalIgnoreCase));

    private static JsonObject ToJson(LearningOverrides o)
    {
        var impacts = new JsonObject();
        foreach (var (id, v) in o.Impacts.OrderBy(i => i.Key, StringComparer.Ordinal))
        {
            if (v.IsEmpty)
            {
                continue;
            }

            var item = new JsonObject();
            if (v.Value is { } value)
            {
                item["value"] = value;
            }

            if (v.WindowS is { } window)
            {
                item["windowS"] = window;
            }

            if (v.HalfLifeS is { } halfLife)
            {
                item["halfLifeS"] = halfLife;
            }

            if (v.Enabled is { } enabled)
            {
                item["enabled"] = enabled;
            }

            impacts[id] = item;
        }

        var priors = new JsonObject();
        foreach (var (k, w) in o.Priors.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            priors[k] = w;
        }

        var locks = new JsonObject();
        foreach (var (k, w) in o.Locks.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            locks[k] = double.IsNegativeInfinity(w) ? JsonValue.Create(NegativeInfinity) : JsonValue.Create(w);
        }

        var result = new JsonObject
        {
            ["impacts"] = impacts,
            ["priors"] = priors,
            ["locks"] = locks,
        };
        if (o.Training is { } training)
        {
            result["training"] = training;
        }

        return result;
    }

    private static double? Number(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d)
            ? d
            : null;

    /// <summary>Número para mensagens.</summary>
    internal static string Format(double value) =>
        double.IsNegativeInfinity(value) ? "−∞" : value.ToString("0.###", CultureInfo.InvariantCulture);
}
