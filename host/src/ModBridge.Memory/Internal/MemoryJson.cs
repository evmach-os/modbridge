using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace ModBridge.Memory;

/// <summary>
/// Valores dos fatos ↔ <see cref="JsonElement"/>. A memória vive no host e sobrevive ao hot reload; o script roda num
/// <c>AssemblyLoadContext</c> coletável. Por isso o valor vira JSON na hora e nada do script fica guardado: tipos do script
/// (ou que podem levar tipos do script, como <c>object</c>) usam opções novas a cada chamada, para o cache de metadados do
/// System.Text.Json não segurar o assembly antigo.
/// </summary>
internal static class MemoryJson
{
    private static readonly JsonSerializerOptions s_shared = CreateOptions();

    private static readonly JsonElement s_null = CreateNull();

    /// <summary>Opções de (des)serialização dos fatos (iguais às do <c>ScriptState</c> do Scripting).</summary>
    public static JsonSerializerOptions CreateOptions() => new()
    {
        IncludeFields = true,
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals | JsonNumberHandling.AllowReadingFromString,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    /// <summary>JSON <c>null</c>.</summary>
    public static JsonElement Null => s_null;

    /// <summary>Converte um valor qualquer em JSON (cópia independente).</summary>
    /// <exception cref="ArgumentException">O valor não é serializável em JSON.</exception>
    public static JsonElement ToElement(object? value, string paramName)
    {
        switch (value)
        {
            case null:
                return s_null;
            case JsonElement element:
                return element.ValueKind == JsonValueKind.Undefined ? s_null : element.Clone();
            case JsonDocument document:
                return document.RootElement.Clone();
            case JsonNode node:
                return JsonSerializer.SerializeToElement(node, s_shared);
        }

        var type = value.GetType();
        try
        {
            var options = IsSafeToCache(type, serializing: true) ? s_shared : CreateOptions();
            return JsonSerializer.SerializeToElement(value, type, options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            throw new ArgumentException($"O valor ({type.Name}) não é serializável em JSON: {ex.Message}", paramName, ex);
        }
    }

    /// <summary>Lê o JSON como <typeparamref name="T"/>; falso se não der (tipo diferente, JSON incompatível).</summary>
    public static bool TryConvert<T>(JsonElement element, [MaybeNullWhen(false)] out T value)
    {
        if (typeof(T) == typeof(JsonElement))
        {
            value = (T)(object)element;
            return true;
        }

        if (typeof(T) == typeof(object))
        {
            value = element.ValueKind == JsonValueKind.Null ? default! : (T)(object)element;
            return true;
        }

        try
        {
            var options = IsSafeToCache(typeof(T), serializing: false) ? s_shared : CreateOptions();
            value = element.Deserialize<T>(options)!;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or FormatException
                                       or ArgumentException or OverflowException)
        {
            value = default;
            return false;
        }
    }

    /// <summary>
    /// O tipo pode ficar no cache das opções compartilhadas? Não, se for de um assembly coletável (script) ou se puder
    /// carregar tipos em tempo de execução (<c>object</c> ao serializar).
    /// </summary>
    internal static bool IsSafeToCache(Type type, bool serializing)
    {
        if (type.Assembly.IsCollectible)
        {
            return false;
        }

        if (type == typeof(object))
        {
            return !serializing;
        }

        if (type.HasElementType && type.GetElementType() is { } element && !IsSafeToCache(element, serializing))
        {
            return false;
        }

        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
            {
                if (!IsSafeToCache(argument, serializing))
                {
                    return false;
                }
            }
        }

        // Tipos do próprio .NET e do host: seguros. Interfaces e classes abstratas serializam o tipo real (polimorfismo).
        return !(serializing && (type.IsInterface || type.IsAbstract) && !type.IsGenericType);
    }

    private static JsonElement CreateNull()
    {
        using var document = JsonDocument.Parse("null");
        return document.RootElement.Clone();
    }
}
