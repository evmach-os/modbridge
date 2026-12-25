using System.Globalization;
using System.Text;
using System.Text.Json;
using ModBridge.Ai;

namespace ModBridge.Scripting;

/// <summary>Tipos de uma opção sem código (<see cref="ProjectOption.Type"/>).</summary>
public static class ProjectOptionTypes
{
    /// <summary>Texto livre.</summary>
    public const string String = "string";

    /// <summary>Número inteiro (32 bits).</summary>
    public const string Int = "int";

    /// <summary>Número com casas decimais.</summary>
    public const string Double = "double";

    /// <summary>Liga/desliga.</summary>
    public const string Bool = "bool";

    /// <summary>Um valor de uma lista (<see cref="ProjectOption.Choices"/>).</summary>
    public const string Choice = "choice";

    /// <summary>
    /// Um modelo de IA do motor-llm (texto): <c>""</c> = o modelo de IA padrão do ModBridge (o do diálogo "IA e modelos");
    /// qualquer outro valor = o nome de um modelo. Sem <c>"default"</c>, o padrão é <c>""</c>; <c>"choices"</c>, se houver,
    /// são só sugestões (qualquer nome vale). No Studio, a lista dos modelos do motor. Nos scripts:
    /// <c>ctx.Ai().ProfileForModel(ctx.Options.Get("chave", ""))</c> dá o perfil de IA.
    /// </summary>
    public const string AiModel = "ai-model";

    /// <summary>
    /// Uma voz do motor-llm: <c>""</c> = a padrão; o nome de uma; ou <c>masculino</c>, <c>feminino</c>, <c>outros</c>. Sem
    /// <c>"default"</c>, o padrão é <c>""</c>. No Studio, a lista das vozes do motor. Nos scripts:
    /// <c>ctx.Voice.Speak(texto, voice: ctx.Options.Get("chave", ""))</c>.
    /// </summary>
    public const string AiVoice = "ai-voice";

    /// <summary>Todos os tipos, na ordem do contrato.</summary>
    public static IReadOnlyList<string> All { get; } = [String, Int, Double, Bool, Choice, AiModel, AiVoice];
}

/// <summary>Um valor permitido de uma opção <c>choice</c> (numa <c>ai-model</c>, uma sugestão).</summary>
/// <param name="Value">O valor gravado e lido pelos scripts.</param>
/// <param name="Label">O texto mostrado no painel (sem rótulo = o próprio valor).</param>
public sealed record ProjectOptionChoice(string Value, string Label);

/// <summary>
/// Uma opção sem código declarada no manifesto (<c>"options": [ { "key", "label", "type", "default", "choices", "help" } ]</c>):
/// o Studio mostra um formulário ("Opções") e grava os valores em <c>"optionValues"</c> do manifesto do projeto; os scripts
/// leem com <c>ctx.Options</c>.
/// </summary>
/// <param name="Key">Chave (sem diferença de maiúsculas na leitura).</param>
/// <param name="Label">Rótulo no painel (sem rótulo = a chave).</param>
/// <param name="Type">Um de <see cref="ProjectOptionTypes"/> (desconhecido = <c>string</c>).</param>
/// <param name="Default">Valor padrão já normalizado para o tipo (nulo = sem padrão; <c>ai-model</c> sem padrão = <c>""</c>).</param>
/// <param name="Choices">Valores permitidos (<c>choice</c>) ou sugestões (<c>ai-model</c>).</param>
/// <param name="Help">Texto de ajuda (pode ser vazio).</param>
/// <param name="Min">Mínimo (opcional; <c>int</c>/<c>double</c>).</param>
/// <param name="Max">Máximo (opcional; <c>int</c>/<c>double</c>).</param>
public sealed record ProjectOption(
    string Key,
    string Label,
    string Type,
    JsonElement? Default,
    IReadOnlyList<ProjectOptionChoice> Choices,
    string Help,
    double? Min = null,
    double? Max = null)
{
    /// <summary>
    /// Confere e normaliza um valor para o tipo da opção (aceita também texto, ex.: <c>"3"</c> num <c>int</c>,
    /// <c>"1,5"</c> num <c>double</c>, <c>"sim"</c> num <c>bool</c>). Em <c>choice</c>, o valor vira o da lista (sem
    /// diferença de maiúsculas). Em <c>ai-model</c>, um texto sem espaços nas pontas (<c>""</c> = o modelo padrão do
    /// ModBridge; qualquer nome de modelo vale, mesmo fora das sugestões).
    /// </summary>
    /// <param name="value">O valor (JSON).</param>
    /// <param name="normalized">O valor no formato do tipo (texto, número ou booleano JSON).</param>
    /// <param name="error">Motivo em pt-BR, se inválido.</param>
    public bool TryNormalize(JsonElement value, out JsonElement normalized, out string? error)
    {
        normalized = default;
        error = null;
        switch (Type)
        {
            case ProjectOptionTypes.Int:
            {
                if (!ProjectOptionValues.TryReadDouble(value, out var number) || Math.Abs(number - Math.Round(number)) > 1e-9
                    || number < int.MinValue || number > int.MaxValue)
                {
                    error = "precisa ser um número inteiro.";
                    return false;
                }

                var integer = (int)Math.Round(number);
                if (!InRange(integer, out error))
                {
                    return false;
                }

                normalized = JsonSerializer.SerializeToElement(integer);
                return true;
            }

            case ProjectOptionTypes.Double:
            {
                if (!ProjectOptionValues.TryReadDouble(value, out var number))
                {
                    error = "precisa ser um número.";
                    return false;
                }

                if (!InRange(number, out error))
                {
                    return false;
                }

                normalized = JsonSerializer.SerializeToElement(number);
                return true;
            }

            case ProjectOptionTypes.Bool:
            {
                if (!ProjectOptionValues.TryReadBool(value, out var flag))
                {
                    error = "precisa ser verdadeiro ou falso.";
                    return false;
                }

                normalized = JsonSerializer.SerializeToElement(flag);
                return true;
            }

            case ProjectOptionTypes.Choice:
            {
                var text = ProjectOptionValues.ReadText(value);
                var match = text is null
                    ? null
                    : Choices.FirstOrDefault(c => string.Equals(c.Value, text, StringComparison.OrdinalIgnoreCase));
                if (match is null)
                {
                    error = Choices.Count == 0
                        ? "a opção não tem valores (\"choices\") declarados."
                        : "precisa ser um destes: " + string.Join(", ", Choices.Select(c => c.Value)) + ".";
                    return false;
                }

                normalized = JsonSerializer.SerializeToElement(match.Value);
                return true;
            }

            case ProjectOptionTypes.AiModel:
            {
                if (value.ValueKind != JsonValueKind.String)
                {
                    error = "precisa ser o nome de um modelo de IA (texto; vazio = o modelo padrão do ModBridge).";
                    return false;
                }

                if (!AiMotors.TryNormalizeModelName(value.GetString(), out var model, out error))
                {
                    return false;
                }

                normalized = JsonSerializer.SerializeToElement(model);
                return true;
            }

            case ProjectOptionTypes.AiVoice:
            {
                if (value.ValueKind != JsonValueKind.String || value.GetString()!.Trim() is not { Length: <= 80 } voice)
                {
                    error = "precisa ser o nome de uma voz (texto de até 80 letras; vazio = a voz padrão do motor-llm).";
                    return false;
                }

                normalized = JsonSerializer.SerializeToElement(voice);
                return true;
            }

            default:
            {
                var text = ProjectOptionValues.ReadText(value);
                if (text is null)
                {
                    error = "precisa ser um texto.";
                    return false;
                }

                normalized = JsonSerializer.SerializeToElement(text);
                return true;
            }
        }
    }

    private bool InRange(double number, out string? error)
    {
        if (Min is { } min && number < min)
        {
            error = $"o mínimo é {min.ToString(CultureInfo.InvariantCulture)}.";
            return false;
        }

        if (Max is { } max && number > max)
        {
            error = $"o máximo é {max.ToString(CultureInfo.InvariantCulture)}.";
            return false;
        }

        error = null;
        return true;
    }
}

/// <summary>
/// Opções sem código de um projeto, como os scripts as veem (<c>ctx.Options</c>): o valor salvo no projeto
/// (<c>"optionValues"</c>), senão o padrão declarado (<c>"options"</c> do manifesto do nativo vinculado ou do próprio
/// projeto). Chaves sem diferença de maiúsculas. Uma foto: o painel "Opções" do Studio grava o manifesto e o projeto em
/// execução recarrega (hot reload) com a foto nova.
/// </summary>
/// <example>
/// <code>
/// var nome = ctx.Options.Get&lt;string&gt;("nome");            // salvo, senão o padrão do manifesto
/// var raio = ctx.Options.Get("raio", 16);                     // com reserva, nunca lança
/// if (ctx.Options.Has("saudacao")) ctx.Log.Info(ctx.Options.Get&lt;string&gt;("saudacao"));
/// var perfil = ctx.Ai().ProfileForModel(ctx.Options.Get("modelo", ""));   // "type": "ai-model" ("" = o padrão do ModBridge)
/// </code>
/// </example>
public sealed class ScriptOptions
{
    private readonly Dictionary<string, ProjectOption> _definitions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, JsonElement> _saved = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _keys = [];

    /// <summary>Cria as opções a partir das declarações e dos valores salvos.</summary>
    /// <param name="definitions">Opções declaradas (a primeira de cada chave vale).</param>
    /// <param name="values">Valores salvos (chave → JSON); os inválidos para a declaração são ignorados (vale o padrão).</param>
    public ScriptOptions(IEnumerable<ProjectOption>? definitions, IReadOnlyDictionary<string, JsonElement>? values)
    {
        var list = new List<ProjectOption>();
        foreach (var definition in definitions ?? Array.Empty<ProjectOption>())
        {
            if (definition is null || string.IsNullOrWhiteSpace(definition.Key) || _definitions.ContainsKey(definition.Key))
            {
                continue;
            }

            _definitions[definition.Key] = definition;
            list.Add(definition);
            _keys.Add(definition.Key);
        }

        Definitions = list;
        foreach (var (key, value) in values ?? new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(key) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                continue;
            }

            if (_definitions.TryGetValue(key, out var definition))
            {
                if (definition.TryNormalize(value, out var normalized, out _))
                {
                    _saved[definition.Key] = normalized;
                }

                continue;
            }

            if (!_saved.ContainsKey(key))
            {
                _saved[key] = value.Clone();
                _keys.Add(key);
            }
        }
    }

    /// <summary>Sem opções (contexto avulso, modo antigo, projeto sem <c>"options"</c>).</summary>
    public static ScriptOptions Empty { get; } = new(null, null);

    /// <summary>As opções declaradas, na ordem do manifesto.</summary>
    public IReadOnlyList<ProjectOption> Definitions { get; }

    /// <summary>Chaves conhecidas: as declaradas (na ordem) e as salvas sem declaração.</summary>
    public IReadOnlyList<string> Keys => _keys;

    /// <summary>A opção tem valor (salvo ou padrão declarado)?</summary>
    public bool Has(string key) => TryGetElement(key, out _);

    /// <summary>A opção tem um valor salvo no projeto (diferente de "vale o padrão")?</summary>
    public bool IsSet(string key) => !string.IsNullOrWhiteSpace(key) && _saved.ContainsKey(key.Trim());

    /// <summary>A declaração da opção (nula se não declarada).</summary>
    public ProjectOption? Definition(string key) =>
        !string.IsNullOrWhiteSpace(key) && _definitions.TryGetValue(key.Trim(), out var definition) ? definition : null;

    /// <summary>O valor bruto (salvo, senão o padrão); nulo se não houver.</summary>
    public JsonElement? GetElement(string key) => TryGetElement(key, out var value) ? value : null;

    /// <summary>
    /// O valor da opção convertido para <typeparamref name="T"/> (<c>string</c>, <c>bool</c>, <c>int</c>, <c>long</c>,
    /// <c>double</c>, <c>float</c>, <c>decimal</c>, enum pelo nome, <see cref="JsonElement"/> ou qualquer tipo que o
    /// <see cref="JsonSerializer"/> leia): o salvo no projeto, senão o padrão do manifesto.
    /// </summary>
    /// <exception cref="KeyNotFoundException">A opção não tem valor (nem salvo nem padrão).</exception>
    /// <exception cref="InvalidCastException">O valor não converte para <typeparamref name="T"/>.</exception>
    public T Get<T>(string key)
    {
        if (!TryGetElement(key, out var element))
        {
            throw new KeyNotFoundException(
                $"A opção \"{key}\" não tem valor: declare-a em \"options\" do manifesto com um \"default\" (ou salve um valor no painel Opções).");
        }

        if (!ProjectOptionValues.TryConvert<T>(element, out var value))
        {
            throw new InvalidCastException($"A opção \"{key}\" ({element.GetRawText()}) não converte para {typeof(T).Name}.");
        }

        return value;
    }

    /// <summary>O valor da opção, ou <paramref name="fallback"/> se não houver valor ou ele não converter. Nunca lança.</summary>
    public T Get<T>(string key, T fallback) => TryGet<T>(key, out var value) ? value : fallback;

    /// <summary>Tenta ler e converter o valor da opção.</summary>
    public bool TryGet<T>(string key, out T value)
    {
        if (TryGetElement(key, out var element) && ProjectOptionValues.TryConvert(element, out value))
        {
            return true;
        }

        value = default!;
        return false;
    }

    /// <summary>
    /// Texto estável com as chaves e os valores efetivos (o <see cref="ProjectHost"/> recarrega quando ele muda).
    /// </summary>
    public string Fingerprint()
    {
        var sb = new StringBuilder();
        foreach (var key in _keys)
        {
            sb.Append(key.ToLowerInvariant()).Append('=');
            sb.Append(TryGetElement(key, out var value) ? value.GetRawText() : "-");
            sb.Append(';');
        }

        return sb.ToString();
    }

    private bool TryGetElement(string key, out JsonElement value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var trimmed = key.Trim();
        if (_saved.TryGetValue(trimmed, out value))
        {
            return true;
        }

        if (_definitions.TryGetValue(trimmed, out var definition) && definition.Default is { } fallback)
        {
            value = fallback;
            return true;
        }

        return false;
    }
}

/// <summary>Leitura e conversão dos valores das opções (JSON ↔ tipos do .NET) e das seções do manifesto.</summary>
internal static class ProjectOptionValues
{
    /// <summary>Texto de um valor simples (texto, número, booleano); nulo para objeto/lista/nulo.</summary>
    public static string? ReadText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null,
    };

    /// <summary>Número (JSON ou texto, com ponto ou vírgula decimal); NaN/infinito não valem.</summary>
    public static bool TryReadDouble(JsonElement value, out double number)
    {
        number = 0;
        if (value.ValueKind == JsonValueKind.Number)
        {
            return value.TryGetDouble(out number) && double.IsFinite(number);
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var text = (value.GetString() ?? string.Empty).Trim();
        if (text.Contains(',', StringComparison.Ordinal) && !text.Contains('.', StringComparison.Ordinal))
        {
            text = text.Replace(',', '.');
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
    }

    /// <summary>Booleano (JSON, 0/1 ou texto: true/false, sim/não, s/n, 1/0, ligado/desligado).</summary>
    public static bool TryReadBool(JsonElement value, out bool flag)
    {
        flag = false;
        switch (value.ValueKind)
        {
            case JsonValueKind.True:
                flag = true;
                return true;
            case JsonValueKind.False:
                return true;
            case JsonValueKind.Number when value.TryGetDouble(out var n) && (n == 0 || n == 1):
                flag = n == 1;
                return true;
            case JsonValueKind.String:
                switch ((value.GetString() ?? string.Empty).Trim().ToLowerInvariant())
                {
                    case "true" or "sim" or "s" or "1" or "ligado" or "on" or "yes":
                        flag = true;
                        return true;
                    case "false" or "não" or "nao" or "n" or "0" or "desligado" or "off" or "no":
                        return true;
                }

                return false;
            default:
                return false;
        }
    }

    /// <summary>Converte um valor para <typeparamref name="T"/> (ver <see cref="ScriptOptions.Get{T}(string)"/>).</summary>
    public static bool TryConvert<T>(JsonElement element, out T value)
    {
        value = default!;
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        object? result = null;
        try
        {
            if (target == typeof(JsonElement))
            {
                result = element.Clone();
            }
            else if (target == typeof(string))
            {
                result = element.ValueKind == JsonValueKind.String ? element.GetString() : element.GetRawText();
            }
            else if (target == typeof(bool))
            {
                if (TryReadBool(element, out var flag))
                {
                    result = flag;
                }
            }
            else if (target == typeof(int) || target == typeof(long) || target == typeof(short) || target == typeof(byte))
            {
                if (TryReadDouble(element, out var number) && Math.Abs(number - Math.Round(number)) < 1e-9)
                {
                    result = Convert.ChangeType(Math.Round(number), target, CultureInfo.InvariantCulture);
                }
            }
            else if (target == typeof(double) || target == typeof(float) || target == typeof(decimal))
            {
                if (TryReadDouble(element, out var number))
                {
                    result = Convert.ChangeType(number, target, CultureInfo.InvariantCulture);
                }
            }
            else if (target.IsEnum)
            {
                var text = ReadText(element);
                if (text is not null && Enum.TryParse(target, text, ignoreCase: true, out var parsed))
                {
                    result = parsed;
                }
            }
            else
            {
                result = element.Deserialize(target);
            }
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidCastException or OverflowException
                                       or NotSupportedException or ArgumentException)
        {
            return false;
        }

        if (result is null)
        {
            return false;
        }

        value = (T)result;
        return true;
    }

    /// <summary>
    /// Opções declaradas em <c>"options"</c> (lista de objetos; itens inválidos são pulados e contados em
    /// <paramref name="warnings"/>). Ausente/nulo = lista vazia.
    /// </summary>
    public static IReadOnlyList<ProjectOption> ParseDefinitions(JsonElement? section, List<string>? warnings = null)
    {
        var result = new List<ProjectOption>();
        if (section is not { } element || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return result;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            warnings?.Add("\"options\" precisa ser uma lista.");
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            index++;
            if (item.ValueKind != JsonValueKind.Object)
            {
                warnings?.Add($"\"options\"[{index}] não é um objeto.");
                continue;
            }

            var key = GetString(item, "key")?.Trim();
            if (string.IsNullOrEmpty(key))
            {
                warnings?.Add($"\"options\"[{index}] sem \"key\".");
                continue;
            }

            if (!seen.Add(key))
            {
                warnings?.Add($"\"options\": a chave \"{key}\" aparece mais de uma vez (vale a primeira).");
                continue;
            }

            var type = (GetString(item, "type") ?? ProjectOptionTypes.String).Trim().ToLowerInvariant();
            type = type switch
            {
                "integer" or "inteiro" => ProjectOptionTypes.Int,
                "number" or "float" or "decimal" or "numero" or "número" => ProjectOptionTypes.Double,
                "boolean" => ProjectOptionTypes.Bool,
                "enum" or "select" or "lista" => ProjectOptionTypes.Choice,
                "text" or "texto" => ProjectOptionTypes.String,
                "aimodel" or "ai_model" or "modelo-ia" or "modelo_ia" or "modelo-de-ia" => ProjectOptionTypes.AiModel,
                "aivoice" or "ai_voice" or "voz" => ProjectOptionTypes.AiVoice,
                _ => type,
            };
            if (!ProjectOptionTypes.All.Contains(type, StringComparer.Ordinal))
            {
                warnings?.Add($"\"options\": tipo \"{type}\" desconhecido em \"{key}\" (vale \"string\").");
                type = ProjectOptionTypes.String;
            }

            var choices = new List<ProjectOptionChoice>();
            if (TryGetProperty(item, "choices", out var choicesElement) && choicesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var choice in choicesElement.EnumerateArray())
                {
                    if (choice.ValueKind == JsonValueKind.Object)
                    {
                        var value = GetString(choice, "value");
                        if (!string.IsNullOrEmpty(value))
                        {
                            choices.Add(new ProjectOptionChoice(value, GetString(choice, "label") ?? value));
                        }
                    }
                    else if (ReadText(choice) is { Length: > 0 } text)
                    {
                        choices.Add(new ProjectOptionChoice(text, text));
                    }
                }
            }

            var option = new ProjectOption(
                key,
                GetString(item, "label") is { Length: > 0 } label ? label : key,
                type,
                null,
                choices,
                GetString(item, "help") ?? string.Empty,
                GetNumber(item, "min"),
                GetNumber(item, "max"));
            if (TryGetProperty(item, "default", out var defaultElement) && defaultElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                if (option.TryNormalize(defaultElement, out var normalized, out var error))
                {
                    option = option with { Default = normalized };
                }
                else
                {
                    warnings?.Add($"\"options\": padrão inválido em \"{key}\": {error}");
                }
            }

            // Modelo de IA sem padrão (ou com padrão inválido) = "" (o modelo padrão do ModBridge; na voz, a padrão do motor).
            if (type is ProjectOptionTypes.AiModel or ProjectOptionTypes.AiVoice && option.Default is null)
            {
                option = option with { Default = JsonSerializer.SerializeToElement(string.Empty) };
            }

            result.Add(option);
        }

        return result;
    }

    /// <summary>Valores salvos em <c>"optionValues"</c> (objeto chave → valor). Ausente/inválido = vazio.</summary>
    public static IReadOnlyDictionary<string, JsonElement> ParseValues(JsonElement? section)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (section is not { ValueKind: JsonValueKind.Object } element)
        {
            return result;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) && !result.ContainsKey(property.Name))
            {
                result[property.Name] = property.Value.Clone();
            }
        }

        return result;
    }

    /// <summary>Objeto JSON com os valores (ordem: <paramref name="order"/>, depois os outros por chave).</summary>
    public static JsonElement ToElement(IReadOnlyDictionary<string, JsonElement> values, IEnumerable<string> order)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in order.Concat(values.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase)))
            {
                if (written.Add(key) && values.TryGetValue(key, out var value))
                {
                    writer.WritePropertyName(key);
                    value.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.ToArray());
        return document.RootElement.Clone();
    }

    /// <summary>Propriedade de um objeto sem diferença de maiúsculas.</summary>
    public static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    /// <summary>Texto de uma propriedade (número/booleano viram texto); nulo se ausente.</summary>
    public static string? GetString(JsonElement element, string name) =>
        TryGetProperty(element, name, out var value) ? ReadText(value) : null;

    private static double? GetNumber(JsonElement element, string name) =>
        TryGetProperty(element, name, out var value) && TryReadDouble(value, out var number) ? number : null;
}
