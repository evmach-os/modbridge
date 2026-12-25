using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace ModBridge.Llm;

/// <summary>
/// JSON tipado: o esquema sai do tipo C# (um <c>record</c>), o motor só deixa o modelo escrever JSON válido
/// nele e a resposta volta já desserializada. Todos os campos são obrigatórios; nomes em camelCase.
/// </summary>
public static class LlmJson
{
    /// <summary>As opções de (des)serialização usadas com o modelo.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly ConcurrentDictionary<Type, string> Cache = new();

    /// <summary>
    /// As opções para <paramref name="type"/>: as compartilhadas (<see cref="Options"/>), ou uma cópia nova quando o tipo
    /// vem de um assembly coletável (script com hot reload). O cache de metadados das opções guarda o tipo; com a
    /// cópia, nada no contexto padrão segura o script depois da chamada.
    /// </summary>
    public static JsonSerializerOptions OptionsFor(Type type) =>
        IsCollectible(type) ? new JsonSerializerOptions(Options) : Options;

    /// <summary>O tipo (ou um argumento genérico/elemento dele) vem de um assembly coletável?</summary>
    public static bool IsCollectible(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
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

    /// <summary>O JSON Schema do tipo (objetos fechados, todos os campos obrigatórios).</summary>
    /// <remarks>Tipos de assemblies coletáveis não entram no cache (não seguram o script no hot reload).</remarks>
    public static string SchemaFor(Type type) =>
        IsCollectible(type) ? BuildSchema(type) : Cache.GetOrAdd(type, static t => BuildSchema(t));

    private static string BuildSchema(Type t)
    {
        var no = OptionsFor(t).GetJsonSchemaAsNode(t, new JsonSchemaExporterOptions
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
        return no.ToJsonString();
    }

    /// <summary>O JSON Schema de <typeparamref name="T"/> (veja <see cref="SchemaFor(Type)"/>).</summary>
    public static string SchemaFor<T>() => SchemaFor(typeof(T));

    /// <summary>
    /// Desserializa a resposta do modelo como <typeparamref name="T"/> (com <see cref="Options"/>). JSON inválido ou
    /// nulo vira <see cref="LlmException"/> com a resposta na mensagem.
    /// </summary>
    public static T Parse<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, OptionsFor(typeof(T))) ?? throw new LlmException("O modelo respondeu JSON nulo.");
        }
        catch (JsonException e)
        {
            throw new LlmException($"A resposta não virou {typeof(T).Name}: {e.Message} — resposta: {json}");
        }
    }
}
