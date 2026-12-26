using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModBridge.Scripting.Lang;

/// <summary>
/// O formato de uma decisão da IA, escrito no script:
/// <code>{ acao: ["atacar", "fugir"], alvo: "string?: id do alvo", forca: "number", passos: { list: "string" } }</code>
/// Texto = tipo (<c>string</c>, <c>number</c>, <c>integer</c>, <c>boolean</c>), <c>?</c> = opcional e <c>: …</c> = explicação
/// para a IA; lista = uma das opções; <c>{ list: … }</c> = lista; objeto = objeto. Um JSON Schema pronto também serve.
/// </summary>
internal static class LangSchema
{
    private static readonly string[] s_types = ["string", "number", "integer", "boolean"];

    public static string Build(JsonElement spec)
    {
        if (spec.ValueKind != JsonValueKind.Object || LangJson.IsEmpty(spec))
        {
            throw new ArgumentException("o formato da decisão é um objeto com os campos: { acao: [\"atacar\", \"fugir\"], alvo: \"string?\" }");
        }

        // JSON Schema pronto.
        if (spec.TryGetProperty("properties", out var ready) && ready.ValueKind == JsonValueKind.Object
            && spec.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "object")
        {
            return spec.GetRawText();
        }

        return Object(spec, "").ToJsonString();
    }

    /// <summary>Texto da IA → valor.</summary>
    public static JsonElement Parse(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static JsonObject Object(JsonElement spec, string path)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var p in spec.EnumerateObject())
        {
            var (node, optional) = Field(p.Value, path + p.Name);
            properties[p.Name] = node;
            if (!optional)
            {
                required.Add(p.Name);
            }
        }

        return new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = required, ["additionalProperties"] = false };
    }

    private static (JsonObject Node, bool Optional) Field(JsonElement spec, string path)
    {
        switch (spec.ValueKind)
        {
            case JsonValueKind.String:
                var text = spec.GetString()!;
                var colon = text.IndexOf(':', StringComparison.Ordinal);
                var name = (colon < 0 ? text : text[..colon]).Trim();
                var optional = name.EndsWith('?');
                name = name.TrimEnd('?').Trim();
                if (!s_types.Contains(name))
                {
                    throw new ArgumentException($"\"{path}\": o tipo \"{name}\" não existe; use {string.Join(", ", s_types)}, uma lista de opções ou um objeto");
                }

                var node = new JsonObject { ["type"] = name };
                if (colon >= 0 && text[(colon + 1)..].Trim() is { Length: > 0 } description)
                {
                    node["description"] = description;
                }

                return (node, optional);
            case JsonValueKind.Array when spec.GetArrayLength() > 0 && spec.EnumerateArray().All(o => o.ValueKind == JsonValueKind.String):
                return (new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. spec.EnumerateArray().Select(o => (JsonNode?)o.GetString())]) }, false);
            case JsonValueKind.Object when spec.EnumerateObject().Count() == 1 && spec.TryGetProperty("list", out var item):
                return (new JsonObject { ["type"] = "array", ["items"] = Field(item, path + ".list").Node }, false);
            case JsonValueKind.Object when !LangJson.IsEmpty(spec):
                return (Object(spec, path + "."), false);
            default:
                throw new ArgumentException($"\"{path}\": use um tipo (\"string\"), uma lista de opções ([\"a\", \"b\"]), {{ list: ... }} ou um objeto");
        }
    }
}
