using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MotorLlm.Protocolo.V1;

namespace ModBridge.Llm;

/// <summary>
/// Ferramentas que o modelo pode pedir durante uma resposta: nome, descrição para o modelo e o que fazer. Os
/// argumentos chegam tipados (o esquema sai do tipo) ou como JSON cru (com o esquema pronto). Monte a caixa a cada
/// chamada — a biblioteca não guarda os delegates (o script pode ser recarregado a quente).
/// </summary>
public sealed class LlmToolbox
{
    private const string EmptyObjectSchema = "{\"type\":\"object\",\"properties\":{}}";

    private readonly Dictionary<string, Tool> _tools = new(StringComparer.Ordinal);

    /// <summary>Uma ferramenta: o esquema dos argumentos e quem executa a partir do JSON cru.</summary>
    private sealed record Tool(string Name, string Description, string Schema, Func<string, CancellationToken, Task<string>> Run);

    /// <summary>Uma ferramenta com argumentos <typeparamref name="TArgs"/> (um <c>record</c>).</summary>
    public LlmToolbox Add<TArgs>(string name, string description, Func<TArgs, CancellationToken, Task<string>> run)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(run);
        _tools[name] = new Tool(name, description ?? "", LlmJson.SchemaFor(typeof(TArgs)), async (json, ct) =>
        {
            TArgs args;
            try
            {
                args = (TArgs)(JsonSerializer.Deserialize(json, typeof(TArgs), LlmJson.OptionsFor(typeof(TArgs)))
                               ?? throw new JsonException("argumentos nulos"));
            }
            catch (JsonException e)
            {
                return $"erro: argumentos inválidos para {name} ({e.Message})";
            }
            return await run(args, ct).ConfigureAwait(false);
        });
        return this;
    }

    /// <summary>Versão síncrona.</summary>
    public LlmToolbox Add<TArgs>(string name, string description, Func<TArgs, string> run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return Add<TArgs>(name, description, (a, _) => Task.FromResult(run(a)));
    }

    /// <summary>
    /// Uma ferramenta sem tipo: o esquema dos argumentos vem pronto (JSON Schema) e <paramref name="run"/> recebe os
    /// argumentos como JSON cru (<c>"{}"</c> quando o modelo não mandou nenhum).
    /// </summary>
    /// <param name="name">Nome da ferramenta (único na caixa; repetir substitui).</param>
    /// <param name="description">O que ela faz, para o modelo.</param>
    /// <param name="parametersJsonSchema">JSON Schema dos argumentos; vazio = objeto sem campos.</param>
    /// <param name="run">Executa e devolve o resultado (texto ou JSON) para o modelo.</param>
    /// <exception cref="ArgumentException">O esquema não é JSON válido.</exception>
    public LlmToolbox Add(string name, string description, string parametersJsonSchema, Func<string, CancellationToken, Task<string>> run)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(run);
        var schema = string.IsNullOrWhiteSpace(parametersJsonSchema) ? EmptyObjectSchema : parametersJsonSchema.Trim();
        try
        {
            JsonDocument.Parse(schema).Dispose();
        }
        catch (JsonException e)
        {
            throw new ArgumentException($"O esquema dos parâmetros de \"{name}\" não é JSON válido: {e.Message}", nameof(parametersJsonSchema), e);
        }
        _tools[name] = new Tool(name, description ?? "", schema, (json, ct) => run(json, ct));
        return this;
    }

    /// <summary>
    /// Conferido depois de cada rodada de ferramentas: verdadeiro = a resposta acaba ali, sem o modelo gerar de novo com
    /// os resultados (que entram no histórico da sessão). Para ferramentas que só ENCOMENDAM uma ação: quem fala o
    /// resultado é o programa, quando ela terminar — e a resposta sai uma geração mais cedo. Nulo = nunca.
    /// </summary>
    public Func<bool>? StopWhen { get; set; }

    /// <summary>Quantas ferramentas a caixa tem.</summary>
    public int Count => _tools.Count;

    /// <summary>Os nomes das ferramentas, na ordem em que foram acrescentadas.</summary>
    public IReadOnlyList<string> Names => _tools.Keys.ToList();

    /// <summary>As declarações que vão para o motor (só dados).</summary>
    internal IEnumerable<Ferramenta> Declarations() => _tools.Values.Select(t =>
        new Ferramenta { Nome = t.Name, Descricao = t.Description, ParametrosJson = t.Schema });

    /// <summary>Identidade das declarações (a sessão só reabre se mudar).</summary>
    internal string Signature() => string.Join("|", Declarations().OrderBy(d => d.Nome, StringComparer.Ordinal).Select(d => $"{d.Nome}:{d.Descricao}:{d.ParametrosJson}"));

    private static readonly Regex TextCall = new(
        @"^(?:call:)?\s*(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*(?<args>\{.*\}|\(.*\))?\s*$",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static readonly Regex BareKey = new(
        @"(?<=[{,]\s*)(?<key>[A-Za-z_][A-Za-z0-9_]*)\s*:",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Reconhece uma chamada de ferramenta que o modelo escreveu como <b>texto</b>, sem os marcadores de chamada do
    /// formato dele (o motor só entrega como chamada o que vem entre eles). Modelos pequenos fazem isso às vezes, e a
    /// chamada viraria fala. Vale só quando a resposta inteira é <c>nome{argumentos}</c> de uma ferramenta desta caixa —
    /// com ou sem <c>call:</c>, crases, travessão ou os marcadores. Os argumentos são corrigidos pelo esquema da
    /// ferramenta: chaves sem aspas, <c>&lt;|"|&gt;</c> no lugar de aspas, números e booleanos escritos como texto.
    /// </summary>
    /// <param name="text">A resposta final do modelo.</param>
    /// <param name="call">A chamada reconhecida (id <c>texto-…</c>).</param>
    public bool TryParseTextCall(string? text, [NotNullWhen(true)] out LlmToolCall? call)
    {
        call = null;
        if (string.IsNullOrWhiteSpace(text) || _tools.Count == 0)
        {
            return false;
        }

        var t = Clean(text);
        var m = TextCall.Match(t);
        if (!m.Success)
        {
            return TryParseSpacedCall(t, out call);
        }

        if (!_tools.TryGetValue(m.Groups["name"].Value, out var tool))
        {
            return false;
        }

        var args = m.Groups["args"].Value;
        JsonObject parsed;
        if (args.Length == 0)
        {
            // só o nome: vale como chamada apenas para ferramenta sem argumentos obrigatórios (ex.: "parar")
            if (RequiredOf(tool.Schema).Count > 0)
            {
                return false;
            }

            parsed = [];
        }
        else if (args.StartsWith('('))
        {
            var inner = args[1..^1].Trim();
            if (inner.Length == 0)
            {
                parsed = [];
            }
            else if (QuotedOnly.Match(inner) is { Success: true } quoted)
            {
                // falar("Oi!"): um texto posicional vai para o único campo de texto (obrigatório) da ferramenta
                if (SingleStringProperty(tool.Schema) is not { } prop)
                {
                    return false;
                }

                parsed = new JsonObject { [prop] = quoted.Groups["text"].Value };
            }
            else if (inner.Contains('=', StringComparison.Ordinal) || inner.Contains(':', StringComparison.Ordinal))
            {
                // andar_ate(x=1, y=2, z=3) / andar_ate(x: 1, ...)
                var asObject = "{" + KwArg.Replace(inner, "${key}:") + "}";
                if (!TryParseLooseObject(asObject, out parsed))
                {
                    return false;
                }
            }
            else
            {
                return false;
            }
        }
        else
        {
            if (!TryParseLooseObject(args, out parsed))
            {
                return false;
            }
        }

        NormalizeBySchema(parsed, tool.Schema);
        call = new LlmToolCall($"texto-{Guid.NewGuid():N}", tool.Name, parsed.ToJsonString());
        return true;
    }

    private static readonly Regex SpacedCall = new(@"^(?<name>[A-Za-z_][A-Za-z0-9_]*)\s+(?<rest>[^\r\n]{1,200})$", RegexOptions.CultureInvariant);

    /// <summary>
    /// <c>falar Oi pessoal</c> / <c>seguir Lia 1.5</c>: o nome e os argumentos separados por espaço (outra forma vista
    /// no Gemma 4 E2B). Ferramenta com um único campo de texto recebe o resto inteiro; nas outras, cada palavra vai para um
    /// campo, na ordem do esquema — e número que não converte invalida a chamada (assim "seguir em frente" continua fala).
    /// </summary>
    private bool TryParseSpacedCall(string t, [NotNullWhen(true)] out LlmToolCall? call)
    {
        call = null;
        var m = SpacedCall.Match(t);
        if (!m.Success || !_tools.TryGetValue(m.Groups["name"].Value, out var tool))
        {
            return false;
        }

        var rest = m.Groups["rest"].Value.Trim();
        List<string> order;
        try
        {
            order = JsonNode.Parse(tool.Schema)?["properties"] is JsonObject props ? props.Select(p => p.Key).ToList() : [];
        }
        catch (JsonException)
        {
            return false;
        }

        if (order.Count == 0)
        {
            return false;
        }

        JsonObject parsed;
        if (SingleStringProperty(tool.Schema) is { } textProp && (order.Count == 1 || RequiredOf(tool.Schema) is [var only] && only == textProp))
        {
            parsed = new JsonObject { [textProp] = rest.Trim('"', '\'') };
        }
        else
        {
            var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Length > order.Count)
            {
                return false;
            }

            parsed = [];
            for (var i = 0; i < words.Length; i++)
            {
                parsed[order[i]] = words[i].Trim('"', '\'', ',');
            }
        }

        NormalizeBySchema(parsed, tool.Schema);
        if (HasUnconvertedNumber(parsed, tool.Schema))
        {
            return false;
        }

        call = new LlmToolCall($"texto-{Guid.NewGuid():N}", tool.Name, parsed.ToJsonString());
        return true;
    }

    /// <summary>Sobrou texto que não é número num campo numérico (ou que não é booleano num campo booleano)?</summary>
    private static bool HasUnconvertedNumber(JsonObject args, string schema)
    {
        JsonObject? props;
        try
        {
            props = JsonNode.Parse(schema)?["properties"] as JsonObject;
        }
        catch (JsonException)
        {
            return true;
        }

        foreach (var (key, value) in args)
        {
            if (value is JsonValue v && v.GetValueKind() == JsonValueKind.String && props?[key] is JsonObject prop)
            {
                var types = prop["type"] switch
                {
                    JsonValue one when one.TryGetValue<string>(out var s1) => [s1],
                    JsonArray many => many.Select(x => x?.GetValue<string>() ?? "").ToArray(),
                    _ => Array.Empty<string>(),
                };
                // com JsonSerializerDefaults.Web o esquema de um número também aceita texto (["string","number"]):
                // o que conta é o campo ser numérico/booleano e o valor não converter
                var text = v.GetValue<string>();
                if ((types.Contains("number") || types.Contains("integer"))
                    && !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                {
                    return true;
                }

                if (types.Length > 0 && types.All(x => x is "boolean" or "null") && !bool.TryParse(text, out _))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// A resposta inteira é só o nome de uma ferramenta desta caixa (sem argumentos que deem para executar)? Quem chama
    /// não deve tratá-la como fala.
    /// </summary>
    public bool IsBareToolName(string? text) =>
        !string.IsNullOrWhiteSpace(text) && Clean(text) is var t && _tools.ContainsKey(t.TrimEnd('(', ')', '{', '}', ' '));

    private static readonly Regex QuotedOnly = new(@"^(?<q>[""'])(?<text>.*)\k<q>$", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static readonly Regex KwArg = new(@"(?<=^|,)\s*(?<key>[A-Za-z_][A-Za-z0-9_]*)\s*[=:]", RegexOptions.CultureInvariant);

    private static string Clean(string text)
    {
        var t = text.Trim();
        foreach (var marker in (string[])["<|tool_call>", "<tool_call|>", "<tool_call>", "</tool_call>", "```json", "```"])
        {
            t = t.Replace(marker, string.Empty, StringComparison.Ordinal);
        }

        t = t.Trim().Trim('`').Trim();
        if (t.StartsWith("- ", StringComparison.Ordinal) || t.StartsWith("* ", StringComparison.Ordinal))
        {
            t = t[2..].Trim();
        }

        return t;
    }

    private static bool TryParseLooseObject(string text, out JsonObject parsed)
    {
        parsed = [];
        var json = BareKey.Replace(text.Replace("<|\"|>", "\"", StringComparison.Ordinal).Replace('\'', '"'), "\"${key}\":");
        try
        {
            if (JsonNode.Parse(json) is JsonObject obj)
            {
                parsed = obj;
                return true;
            }
        }
        catch (JsonException)
        {
            // valores sem aspas ({modo:ficar}): tenta a leitura tolerante abaixo
        }

        return TryParseBareValues(text.Replace("<|\"|>", "\"", StringComparison.Ordinal), out parsed);
    }

    /// <summary>
    /// <c>{modo:ficar}</c>, <c>{lugar: casa da praia, rapido: true}</c>: objeto de um nível com chaves e valores sem
    /// aspas (forma vista no Gemma 4 E2B). Cada valor é texto entre aspas, número, booleano, nulo, objeto/lista JSON ou,
    /// sem nada disso, o texto até a próxima vírgula de nível zero. O esquema da ferramenta converte os tipos depois.
    /// </summary>
    private static bool TryParseBareValues(string text, out JsonObject parsed)
    {
        parsed = [];
        var t = text.Trim();
        if (t.Length < 2 || t[0] != '{' || t[^1] != '}')
        {
            return false;
        }

        foreach (var part in SplitTopLevel(t[1..^1], ','))
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                continue;
            }

            var colon = IndexOfTopLevel(part, ':');
            var equals = IndexOfTopLevel(part, '=');
            var sep = colon < 0 ? equals : equals < 0 ? colon : Math.Min(colon, equals);
            if (sep <= 0)
            {
                return false;
            }

            var key = part[..sep].Trim().Trim('"', '\'');
            if (key.Length == 0 || !(char.IsLetter(key[0]) || key[0] == '_') || !key.All(c => char.IsLetterOrDigit(c) || c == '_'))
            {
                return false;
            }

            parsed[key] = ParseBareValue(part[(sep + 1)..].Trim());
        }

        return parsed.Count > 0;
    }

    private static JsonNode? ParseBareValue(string raw)
    {
        if (raw.Length >= 2 && (raw[0] == '"' || raw[0] == '\'') && raw[^1] == raw[0])
        {
            return JsonValue.Create(raw[1..^1]);
        }

        if (raw is "true" or "false")
        {
            return JsonValue.Create(raw == "true");
        }

        if (raw is "null" or "")
        {
            return null;
        }

        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole))
        {
            return JsonValue.Create(whole);
        }

        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return JsonValue.Create(number);
        }

        if (raw[0] is '{' or '[')
        {
            try
            {
                return JsonNode.Parse(BareKey.Replace(raw.Replace('\'', '"'), "\"${key}\":"));
            }
            catch (JsonException)
            {
                // não é JSON: vale como texto
            }
        }

        return JsonValue.Create(raw);
    }

    /// <summary>Divide por <paramref name="separator"/> fora de aspas, chaves, colchetes e parênteses.</summary>
    private static List<string> SplitTopLevel(string text, char separator)
    {
        var parts = new List<string>();
        var start = 0;
        var depth = 0;
        char quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == quote && (i == 0 || text[i - 1] != '\\'))
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c is '{' or '[' or '(')
            {
                depth++;
            }
            else if (c is '}' or ']' or ')')
            {
                depth--;
            }
            else if (c == separator && depth == 0)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }

        parts.Add(text[start..]);
        return parts;
    }

    private static int IndexOfTopLevel(string text, char target)
    {
        var depth = 0;
        char quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c is '{' or '[' or '(')
            {
                depth++;
            }
            else if (c is '}' or ']' or ')')
            {
                depth--;
            }
            else if (c == target && depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    private static readonly Regex EmbeddedCallStart = new(
        @"(?<![A-Za-z0-9_])(?:call:)?(?<name>[A-Za-z_][A-Za-z0-9_]*)(?=[\(\{])",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Chamadas de ferramenta escritas DENTRO da fala (visto no Gemma 4 E2B: <c>mudar_modo(modo: coletar) Beleza,
    /// vamos coletar!</c> ou a fala antes e a chamada no fim): cada <c>nome(…)</c> / <c>nome{…}</c> de uma ferramenta
    /// desta caixa, com os parênteses/chaves balanceados, vira chamada; o resto do texto é a fala.
    /// </summary>
    /// <param name="text">A resposta final do modelo.</param>
    /// <param name="calls">As chamadas reconhecidas, na ordem.</param>
    /// <param name="speech">O texto sem as chamadas (pode ficar vazio).</param>
    public bool TryExtractTextCalls(string? text, out IReadOnlyList<LlmToolCall> calls, out string speech)
    {
        calls = [];
        speech = text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text) || _tools.Count == 0)
        {
            return false;
        }

        var t = text.Replace("<|tool_call>", " ", StringComparison.Ordinal).Replace("<tool_call|>", " ", StringComparison.Ordinal)
            .Replace("<tool_call>", " ", StringComparison.Ordinal).Replace("</tool_call>", " ", StringComparison.Ordinal);
        var found = new List<LlmToolCall>();
        var rest = new StringBuilder();
        var position = 0;
        foreach (Match m in EmbeddedCallStart.Matches(t))
        {
            if (m.Index < position || !_tools.ContainsKey(m.Groups["name"].Value))
            {
                continue;
            }

            var open = m.Index + m.Length;
            var close = MatchingBracket(t, open);
            if (close < 0)
            {
                continue;
            }

            if (!TryParseTextCall(t[m.Index..(close + 1)], out var call))
            {
                continue;
            }

            found.Add(call);
            rest.Append(t, position, m.Index - position).Append(' ');
            position = close + 1;
        }

        if (found.Count == 0)
        {
            return false;
        }

        rest.Append(t, position, t.Length - position);
        calls = found;
        speech = CleanSpeech(rest.ToString());
        return true;
    }

    /// <summary>Índice do fechamento do <c>(</c>/<c>{</c> em <paramref name="open"/> (fora de aspas), ou -1.</summary>
    private static int MatchingBracket(string text, int open)
    {
        var opening = text[open];
        var closing = opening == '(' ? ')' : '}';
        var depth = 0;
        char quote = '\0';
        for (var i = open; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == quote && text[i - 1] != '\\')
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'' && i > open && (char.IsWhiteSpace(text[i - 1]) || text[i - 1] is ':' or '=' or '(' or '{' or ','))
            {
                // aspas só abrem depois de separador (o apóstrofo de "d'água" no meio da palavra não conta)
                quote = c;
            }
            else if (c == opening)
            {
                depth++;
            }
            else if (c == closing && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Fala que sobrou: espaços normalizados, sem pontuação solta nas pontas (ex.: "- " ou ": ").</summary>
    private static string CleanSpeech(string text)
    {
        var collapsed = Regex.Replace(text, @"\s+", " ").Trim();
        collapsed = collapsed.Trim('-', '–', '—', ':', ';', ',', '*', '`', ' ');
        return collapsed.Any(char.IsLetterOrDigit) ? collapsed : string.Empty;
    }

    private static readonly Regex CallShape = new(
        @"^(?:call:)?\s*(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*[\{\(]",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// A resposta tem a forma de uma chamada a uma ferramenta desta caixa (<c>nome{…}</c> / <c>nome(…)</c>), mesmo que
    /// os argumentos não deem para ler? Quem chama não deve tratá-la como fala (o personagem falaria o código).
    /// </summary>
    public bool LooksLikeToolCall(string? text) =>
        !string.IsNullOrWhiteSpace(text) && CallShape.Match(Clean(text)) is { Success: true } m && _tools.ContainsKey(m.Groups["name"].Value);

    private static List<string> RequiredOf(string schema)
    {
        try
        {
            return JsonNode.Parse(schema)?["required"] is JsonArray req
                ? req.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList()
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string? SingleStringProperty(string schema)
    {
        try
        {
            if (JsonNode.Parse(schema)?["properties"] is not JsonObject props)
            {
                return null;
            }

            bool IsString(JsonNode? p) => p?["type"] switch
            {
                JsonValue v when v.TryGetValue<string>(out var s1) => s1 == "string",
                JsonArray a => a.Any(x => x?.GetValue<string>() == "string"),
                _ => false,
            };
            var required = RequiredOf(schema);
            var candidates = props.Where(p => IsString(p.Value)).Select(p => p.Key).ToList();
            var requiredStrings = candidates.Where(required.Contains).ToList();
            return requiredStrings.Count == 1 ? requiredStrings[0] : candidates.Count == 1 ? candidates[0] : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Converte valores escritos como texto para o tipo que o esquema pede (número, inteiro, booleano, texto).</summary>
    private static void NormalizeBySchema(JsonObject args, string schema)
    {
        JsonObject? props;
        try
        {
            props = JsonNode.Parse(schema)?["properties"] as JsonObject;
        }
        catch (JsonException)
        {
            return;
        }

        if (props is null)
        {
            return;
        }

        foreach (var (key, value) in args.ToList())
        {
            if (value is not JsonValue v || props[key] is not JsonObject prop)
            {
                continue;
            }

            var types = prop["type"] switch
            {
                JsonValue one when one.TryGetValue<string>(out var s1) => [s1],
                JsonArray many => many.Select(x => x?.GetValue<string>() ?? "").ToArray(),
                _ => Array.Empty<string>(),
            };
            if (v.TryGetValue<string>(out var str))
            {
                if ((types.Contains("number") || types.Contains("integer")) && !types.Contains("string")
                    && double.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                {
                    args[key] = types.Contains("integer") && !types.Contains("number") ? JsonValue.Create((long)Math.Round(d)) : JsonValue.Create(d);
                }
                else if (types.Contains("boolean") && !types.Contains("string") && bool.TryParse(str, out var b))
                {
                    args[key] = JsonValue.Create(b);
                }
            }
            else if (types.Contains("string") && !types.Contains("number") && v.GetValueKind() is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
            {
                args[key] = JsonValue.Create(v.ToJsonString());
            }
        }
    }

    /// <summary>Executa uma chamada (do motor ou de <see cref="TryParseTextCall"/>); erro vira texto para o modelo (ele decide o que dizer).</summary>
    public async Task<string> InvokeAsync(LlmToolCall call, CancellationToken ct = default)
    {
        if (!_tools.TryGetValue(call.Name, out var t)) return $"erro: a ferramenta \"{call.Name}\" não existe";
        var json = string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson;
        try
        {
            return await t.Run(json, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return $"erro ao executar {call.Name}: {e.Message}";
        }
    }
}
