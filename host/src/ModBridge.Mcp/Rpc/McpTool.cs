using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModBridge.Mcp.Rpc;

/// <summary>
/// Uma ferramenta MCP: nome, descrição, esquema dos parâmetros (JSON Schema), tempo limite e o que ela faz. O resultado
/// é um objeto JSON curto, devolvido ao cliente como texto (bloco <c>text</c> do <c>tools/call</c>).
/// </summary>
public sealed class McpTool
{
    /// <summary>Nome exato (o que a IA chama).</summary>
    public required string Name { get; init; }

    /// <summary>Título curto para humanos.</summary>
    public string? Title { get; init; }

    /// <summary>O que faz, quando usar e o que devolve (pt-BR).</summary>
    public required string Description { get; init; }

    /// <summary>Esquema dos parâmetros (<c>{"type":"object","properties":{...}}</c>).</summary>
    public required JsonObject InputSchema { get; init; }

    /// <summary>Tempo máximo da chamada; passou disso, a ferramenta é cancelada e devolve erro.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Só lê (dica <c>readOnlyHint</c> para o cliente).</summary>
    public bool ReadOnly { get; init; } = true;

    /// <summary>Executa a ferramenta. Erros esperados: <see cref="McpToolException"/> (viram <c>isError</c>).</summary>
    public required Func<ToolArguments, CancellationToken, Task<JsonNode>> Handler { get; init; }
}

/// <summary>Erro esperado de uma ferramenta: vira um resultado com <c>isError: true</c> e a mensagem para a IA.</summary>
public sealed class McpToolException : Exception
{
    /// <summary>Cria o erro.</summary>
    /// <param name="message">O que aconteceu e o que fazer (pt-BR).</param>
    /// <param name="details">Campos extras do resultado (ex.: <c>motivo</c>, <c>sugestao</c>).</param>
    public McpToolException(string message, JsonObject? details = null)
        : base(message)
    {
        Details = details;
    }

    /// <summary>Campos extras do resultado.</summary>
    public JsonObject? Details { get; }
}

/// <summary>Parâmetros de uma chamada (<c>arguments</c>), com leitura tolerante (números como texto também valem).</summary>
public sealed class ToolArguments
{
    private readonly JsonObject _args;

    /// <summary>Envolve os argumentos (nulo = nenhum).</summary>
    public ToolArguments(JsonObject? args)
    {
        _args = args ?? new JsonObject();
    }

    /// <summary>Os argumentos crus.</summary>
    public JsonObject Raw => _args;

    /// <summary>Texto (nulo se ausente ou vazio). Números e booleanos viram texto.</summary>
    public string? GetString(string name)
    {
        if (!_args.TryGetPropertyValue(name, out var node) || node is null)
        {
            return null;
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var s))
            {
                return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            }

            return value.ToJsonString().Trim('"');
        }

        throw new McpToolException($"O parâmetro '{name}' precisa ser um texto.");
    }

    /// <summary>Texto obrigatório.</summary>
    public string RequireString(string name) =>
        GetString(name) ?? throw new McpToolException($"Falta o parâmetro '{name}'.");

    /// <summary>
    /// Número de um nó JSON. Vale tanto para o JSON lido do texto (o que chega do cliente) quanto para valores criados
    /// em código (<c>JsonValue&lt;int&gt;</c>), em que <c>TryGetValue&lt;double&gt;</c> não converte.
    /// </summary>
    internal static bool TryGetNumber(JsonNode? node, out double number)
    {
        number = 0;
        return node is JsonValue value && value.GetValueKind() == JsonValueKind.Number
            && double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    /// <summary>Inteiro com padrão e limites (fora dos limites: erro com a faixa aceita).</summary>
    public int GetInt(string name, int defaultValue, int min, int max)
    {
        if (!_args.TryGetPropertyValue(name, out var node) || node is null)
        {
            return defaultValue;
        }

        double number;
        if (TryGetNumber(node, out var d))
        {
            number = d;
        }
        else if (node is JsonValue text && text.TryGetValue<string>(out var s)
                 && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            number = parsed;
        }
        else
        {
            throw new McpToolException($"O parâmetro '{name}' precisa ser um número inteiro (de {min} a {max}).");
        }

        if (double.IsNaN(number) || number < min || number > max)
        {
            throw new McpToolException($"O parâmetro '{name}' precisa estar entre {min} e {max} (veio {number.ToString(CultureInfo.InvariantCulture)}).");
        }

        return (int)Math.Round(number);
    }

    /// <summary>Booleano com padrão (aceita <c>true</c>/<c>false</c>, <c>"sim"</c>/<c>"não"</c>, 1/0).</summary>
    public bool GetBool(string name, bool defaultValue)
    {
        if (!_args.TryGetPropertyValue(name, out var node) || node is null)
        {
            return defaultValue;
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue<bool>(out var b))
            {
                return b;
            }

            if (TryGetNumber(value, out var d))
            {
                return d != 0;
            }

            if (value.TryGetValue<string>(out var s))
            {
                switch (s.Trim().ToLowerInvariant())
                {
                    case "true" or "sim" or "s" or "yes" or "1":
                        return true;
                    case "false" or "nao" or "não" or "n" or "no" or "0" or "":
                        return false;
                }
            }
        }

        throw new McpToolException($"O parâmetro '{name}' precisa ser true ou false.");
    }
}

/// <summary>Opções de JSON do servidor (acentos sem escape; uma linha por mensagem).</summary>
public static class McpJson
{
    /// <summary>Compacto, UTF-8 legível (sem <c>\u00e7</c>): o que vai no fio e no texto das ferramentas.</summary>
    public static JsonSerializerOptions Compact { get; } = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Serializa um nó em uma linha.</summary>
    public static string ToText(JsonNode? node) => node is null ? "null" : node.ToJsonString(Compact);
}
