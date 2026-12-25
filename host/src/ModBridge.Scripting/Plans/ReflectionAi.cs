using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Llm;

namespace ModBridge.Scripting;

/// <summary>Ajudantes de IA do nível 4 (reflexão e revisão dos reflexos).</summary>
internal static class ReflectionAi
{
    /// <summary>
    /// A IA pode responder agora? Nulo = sim; senão o motivo (motor fechado, perfil desconhecido, modelo carregando,
    /// ausente ou com erro). Sem IA o nível 4 não reflete: o plano segue sozinho. Só lança o cancelamento de
    /// <paramref name="ct"/>.
    /// </summary>
    public static async Task<string?> NotReadyAsync(AiEnvironment env, string? profileName, CancellationToken ct)
    {
        AiClient client;
        AiProfile profile;
        try
        {
            client = env.For(profileName, "refletir");
            profile = client.Profile;
        }
        catch (AiException e)
        {
            return e.Message;
        }

        if (!await client.IsAvailableAsync(ct).ConfigureAwait(false))
        {
            return "o motor-llm está fechado";
        }

        IReadOnlyList<LlmModel> models;
        try
        {
            models = await env.GetModelsAsync(refresh: false, ct).ConfigureAwait(false);
            if (models.Any(m => m.IsLoading))
            {
                // Pode ter ficado pronto há pouco (a lista fica guardada uns segundos).
                models = await env.GetModelsAsync(refresh: true, ct).ConfigureAwait(false);
            }
        }
        catch (AiException e)
        {
            return e.Message;
        }

        var named = !string.IsNullOrWhiteSpace(profile.Model);
        var model = named
            ? models.FirstOrDefault(m => string.Equals(m.Name, profile.Model.Trim(), StringComparison.OrdinalIgnoreCase))
            : models.FirstOrDefault(m => m.IsDefault) ?? models.FirstOrDefault();
        if (model is null)
        {
            return named ? $"o modelo \"{profile.Model.Trim()}\" não existe no motor-llm" : "o motor-llm não tem modelos";
        }

        if (model.IsLoading)
        {
            return $"o modelo {model.Name} está carregando";
        }

        return model.State switch
        {
            "Ausente" => $"o modelo {model.Name} não foi baixado",
            "Erro" => $"o modelo {model.Name} está com erro",
            _ => null,
        };
    }

    /// <summary>Tokens do pedido + da resposta (nulo = o motor não informou).</summary>
    public static int? Tokens(AiResult result) =>
        result.Metrics is { } m ? m.PromptTokens + m.GeneratedTokens : null;

    /// <summary>Texto de uma propriedade (aceita nomes alternativos); nulo se ausente, nula ou vazia.</summary>
    public static string? Text(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in names)
        {
            if (obj.TryGetProperty(name, out var value))
            {
                var text = value.ValueKind switch
                {
                    JsonValueKind.String => value.GetString(),
                    JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
                    _ => null,
                };
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text.Trim();
                }
            }
        }

        return null;
    }

    /// <summary>Número de uma propriedade (aceita texto com número); nulo se ausente ou não finito.</summary>
    public static double? Number(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var value))
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d))
            {
                return d;
            }

            if (value.ValueKind == JsonValueKind.String
                && double.TryParse(value.GetString()?.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                && double.IsFinite(parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    /// <summary>Uma propriedade objeto/lista (nulo se ausente ou de outro tipo).</summary>
    public static JsonElement? Child(JsonElement obj, JsonValueKind kind, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in names)
        {
            if (obj.TryGetProperty(name, out var value) && value.ValueKind == kind)
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>Lista de textos (ignora o que não é texto).</summary>
    public static IReadOnlyList<string>? Strings(JsonElement obj, params string[] names)
    {
        if (Child(obj, JsonValueKind.Array, names) is not { } array)
        {
            return null;
        }

        var list = array.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.String)
            .Select(e => e.GetString()!.Trim())
            .Where(s => s.Length > 0)
            .ToList();
        return list.Count == 0 ? null : list;
    }

    /// <summary>Corta um texto (para o pedido e o log).</summary>
    public static string Shorten(string? text, int max)
    {
        var clean = (text ?? string.Empty).ReplaceLineEndings(" ").Trim();
        return clean.Length <= max ? clean : string.Concat(clean.AsSpan(0, max), "…");
    }
}
