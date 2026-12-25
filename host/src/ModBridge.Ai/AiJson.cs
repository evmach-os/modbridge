using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using ModBridge.Llm;

namespace ModBridge.Ai;

/// <summary>
/// JSON com o modelo, nas mesmas regras de <see cref="LlmJson"/> (camelCase, enums por nome, campos obrigatórios,
/// objetos fechados). Para tipos de script (assembly coletável) não usa os caches estáticos — eles guardariam o tipo e
/// impediriam a recarga a quente de descarregar o script.
/// </summary>
internal static class AiJson
{
    /// <summary>Opções de escrita para texto que vai ao modelo (sem escapar acentos: menos tokens).</summary>
    private static readonly JsonSerializerOptions Writing = Create(relaxed: true);

    /// <summary>O JSON Schema de <paramref name="type"/> (o de <see cref="LlmJson.SchemaFor(Type)"/>).</summary>
    public static string SchemaFor(Type type)
    {
        if (!IsCollectible(type))
        {
            return LlmJson.SchemaFor(type);
        }

        var node = Create(relaxed: false).GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = static (_, n) =>
            {
                if (n is JsonObject o && o["properties"] is JsonObject props)
                {
                    o["required"] = new JsonArray(props.Select(p => (JsonNode)JsonValue.Create(p.Key)!).ToArray());
                    o["additionalProperties"] = false;
                }

                return n;
            },
        });
        return node.ToJsonString();
    }

    /// <summary>Lê a resposta do modelo como <typeparamref name="T"/>.</summary>
    /// <exception cref="JsonException">JSON inválido ou fora do tipo.</exception>
    public static T Deserialize<T>(string json)
    {
        var options = IsCollectible(typeof(T)) ? Create(relaxed: false) : LlmJson.Options;
        var value = JsonSerializer.Deserialize<T>(json, options);
        return value is null ? throw new JsonException("o modelo respondeu null") : value;
    }

    /// <summary>JSON compacto de um valor (para o texto do pedido, o rastro e a contagem de votos).</summary>
    public static string Serialize(object? value, Type? type = null)
    {
        if (value is null)
        {
            return "null";
        }

        type ??= value.GetType();
        var options = IsCollectible(type) ? Create(relaxed: true) : Writing;
        return JsonSerializer.Serialize(value, type, options);
    }

    /// <summary>O tipo (ou um argumento genérico/elemento dele) vem de um assembly coletável (script)?</summary>
    public static bool IsCollectible(Type type)
    {
        if (type.Assembly.IsCollectible)
        {
            return true;
        }

        if (type.HasElementType && type.GetElementType() is { } element && IsCollectible(element))
        {
            return true;
        }

        return type.IsGenericType && type.GetGenericArguments().Any(IsCollectible);
    }

    /// <summary>Opções novas com as regras de <see cref="LlmJson.Options"/> (cache próprio, descartável).</summary>
    private static JsonSerializerOptions Create(bool relaxed)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        if (relaxed)
        {
            options.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        }

        return options;
    }
}
