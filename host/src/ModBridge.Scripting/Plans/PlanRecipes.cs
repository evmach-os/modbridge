using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModBridge.Scripting;

/// <summary>
/// A pasta das receitas em JSON (<c>Planos/*.json</c>, editáveis no Studio): a do projeto ou, num projeto vinculado a um
/// nativo, a do nativo (só leitura). Relida sozinha quando um arquivo muda (o hot reload das receitas: a próxima leitura
/// vê a versão nova, com ou sem o projeto rodando).
/// </summary>
internal sealed class PlanRecipeFolder
{
    /// <summary>Nome da pasta-padrão (grupo <c>plans</c> do explorador).</summary>
    public const string FolderName = "Planos";

    private readonly Func<string?> _folder;
    private readonly Func<bool> _readOnly;
    private readonly IScriptLog? _log;
    private readonly object _lock = new();
    private string? _signature;
    private IReadOnlyList<JsonPlanRecipe> _recipes = [];

    /// <param name="folder">A pasta (calculada a cada leitura: o vínculo com o nativo pode mudar).</param>
    /// <param name="readOnly">As receitas são só leitura (nativo vinculado)?</param>
    /// <param name="log">Avisos (receita inválida, recarga).</param>
    public PlanRecipeFolder(Func<string?> folder, Func<bool> readOnly, IScriptLog? log = null)
    {
        _folder = folder;
        _readOnly = readOnly;
        _log = log;
    }

    /// <summary>A pasta <c>Planos/</c> do projeto: a do nativo, se vinculado (<see cref="ScriptProject.SourceDirectory"/>).</summary>
    public static PlanRecipeFolder For(ScriptProject project, IScriptLog? log = null) =>
        new(() => Path.Combine(project.SourceDirectory, FolderName), () => project.Native is not null, log);

    /// <summary>A pasta (nula se não deu para calcular).</summary>
    public string? FolderPath
    {
        get
        {
            try
            {
                return _folder() is { Length: > 0 } path ? Path.GetFullPath(path) : null;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
            {
                return null;
            }
        }
    }

    /// <summary>As receitas (válidas e inválidas, por caminho), relidas se algum arquivo mudou.</summary>
    public IReadOnlyList<JsonPlanRecipe> All()
    {
        var folder = FolderPath;
        var files = folder is null ? new List<string>() : ListFiles(folder);
        var signature = Signature(folder, files);
        bool reloaded;
        lock (_lock)
        {
            if (string.Equals(signature, _signature, StringComparison.Ordinal))
            {
                return _recipes;
            }

            reloaded = _signature is not null;
        }

        bool readOnly;
        try
        {
            readOnly = _readOnly();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            readOnly = false;
        }

        var loaded = new List<JsonPlanRecipe>(files.Count);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var recipe = JsonPlanRecipe.Load(file, readOnly);
            if (recipe.Error is null && names.TryGetValue(recipe.Name, out var first))
            {
                recipe = recipe.WithError($"outra receita já usa o nome '{recipe.Name}' ({Path.GetFileName(first)})");
            }
            else if (recipe.Error is null)
            {
                names[recipe.Name] = file;
            }

            loaded.Add(recipe);
        }

        lock (_lock)
        {
            _signature = signature;
            _recipes = loaded;
        }

        if (_log is not null)
        {
            foreach (var invalid in loaded.Where(r => r.Error is not null))
            {
                _log.Warn($"receita {invalid.Path} inválida: {invalid.Error}");
            }

            if (reloaded)
            {
                _log.Info($"receitas JSON relidas: {loaded.Count(r => r.Error is null)} válida(s) em {folder}.");
            }
        }

        return loaded;
    }

    /// <summary>A receita com esse nome (sem diferenciar maiúsculas; a válida antes da inválida), ou nula.</summary>
    public JsonPlanRecipe? Find(string name)
    {
        var all = All();
        return all.FirstOrDefault(r => r.Error is null && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static List<string> ListFiles(string folder)
    {
        var result = new List<string>();
        try
        {
            if (!Directory.Exists(folder))
            {
                return result;
            }

            foreach (var file in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories))
            {
                if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !ScriptProject.IsExcludedPath(folder, file))
                {
                    result.Add(Path.GetFullPath(file));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Pasta sumiu ou sem permissão no meio da busca: o que deu.
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    private static string Signature(string? folder, List<string> files)
    {
        var sb = new StringBuilder(folder ?? "-");
        foreach (var file in files)
        {
            sb.Append('|').Append(file);
            try
            {
                var info = new FileInfo(file);
                sb.Append(':').Append(info.LastWriteTimeUtc.Ticks).Append(':').Append(info.Length);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                sb.Append(":?");
            }
        }

        return sb.ToString();
    }
}

/// <summary>
/// Uma receita em JSON (NIVEL-4-E-PLANOS §9.1):
/// <code>
/// { "receita": "fazer_tochas", "descricao": "...", "objetivo": "Fazer {quantidade} tochas",
///   "padroes": { "quantidade": 4 },
///   "passos": [ { "id", "habilidade", "args", "descricao", "pular_se": [...], "pronto_quando": [...], "prazo_s",
///                 "alternativas": [...] } ] }
/// </code>
/// <c>{arg}</c> em textos é trocado pelo argumento (de <c>ActionArgs</c>, senão de <c>"padroes"</c>); um texto que é só
/// <c>"{arg}"</c> vira o valor com o tipo dele (número continua número; sem o argumento = nulo).
/// </summary>
internal sealed class JsonPlanRecipe
{
    private static readonly JsonDocumentOptions s_document = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonWriterOptions s_writer = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly Regex s_placeholder = new(@"\{([\p{L}_][\p{L}\p{N}_]*)\}", RegexOptions.CultureInvariant);

    private static readonly Regex s_whole = new(@"^\s*\{([\p{L}_][\p{L}\p{N}_]*)\}\s*$", RegexOptions.CultureInvariant);

    private JsonPlanRecipe(string name, string description, string path, bool readOnly, JsonElement root, string? error)
    {
        Name = name;
        Description = description;
        Path = path;
        ReadOnly = readOnly;
        Root = root;
        Error = error;
    }

    /// <summary>Nome (<c>"receita"</c>; sem ele, o nome do arquivo).</summary>
    public string Name { get; }

    /// <summary>Descrição (<c>"descricao"</c>).</summary>
    public string Description { get; }

    /// <summary>Arquivo.</summary>
    public string Path { get; }

    /// <summary>Só leitura (nativo vinculado)?</summary>
    public bool ReadOnly { get; }

    /// <summary>Por que é inválida (nula = válida).</summary>
    public string? Error { get; }

    private JsonElement Root { get; }

    /// <summary>Para o Studio (<c>plans/recipes</c>).</summary>
    public RecipeInfo ToInfo() => new(Name, Description, PlanRecipeSources.Json, Path, ReadOnly, Error);

    /// <summary>Lê e confere um arquivo (erro vira <see cref="Error"/>, nunca exceção).</summary>
    public static JsonPlanRecipe Load(string path, bool readOnly)
    {
        string text;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Invalid(path, readOnly, $"não deu para ler: {ex.Message}");
        }

        return Parse(text, path, readOnly);
    }

    /// <summary>Lê e confere o texto de uma receita (erro vira <see cref="Error"/>).</summary>
    public static JsonPlanRecipe Parse(string text, string path, bool readOnly)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(text, s_document);
            root = doc.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            return Invalid(path, readOnly, $"JSON inválido: {ex.Message}");
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            return Invalid(path, readOnly, "precisa ser um objeto: { \"receita\", \"descricao\", \"objetivo\", \"passos\": [...] }");
        }

        var name = GetString(root, "receita") is { } declared && declared.Trim().Length > 0
            ? declared.Trim()
            : System.IO.Path.GetFileNameWithoutExtension(path);
        var description = GetString(root, "descricao")?.Trim() ?? string.Empty;
        string? error = null;
        try
        {
            // Confere a estrutura montando com os padrões (sem argumentos).
            _ = BuildSteps(root, Values(root, null));
        }
        catch (InvalidDataException ex)
        {
            error = ex.Message;
        }

        return new JsonPlanRecipe(name, description, path, readOnly, root, error);
    }

    /// <summary>Monta o plano com os argumentos.</summary>
    /// <exception cref="InvalidDataException">A receita é inválida.</exception>
    public Plan Build(IReadOnlyDictionary<string, object?>? args, string planId)
    {
        if (Error is not null)
        {
            throw new InvalidDataException(Error);
        }

        var values = Values(Root, args);
        var template = GetString(Root, "objetivo") is { } goal && goal.Trim().Length > 0
            ? goal
            : Description.Length > 0 ? Description : Name;
        return new Plan(planId, Substitute(template, values).Trim(), BuildSteps(Root, values), PlanOrigins.Recipe, Name);
    }

    /// <summary>Cópia com um erro (nome repetido).</summary>
    public JsonPlanRecipe WithError(string error) => new(Name, Description, Path, ReadOnly, Root, error);

    // ------------------------------------------------------------------ montagem

    private static JsonPlanRecipe Invalid(string path, bool readOnly, string error) =>
        new(System.IO.Path.GetFileNameWithoutExtension(path), string.Empty, path, readOnly, default, error);

    /// <summary>Valores para <c>{arg}</c>: os <c>"padroes"</c> da receita e, por cima, os argumentos.</summary>
    private static Dictionary<string, object?> Values(JsonElement root, IReadOnlyDictionary<string, object?>? args)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (TryGet(root, "padroes", out var defaults) && defaults.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in defaults.EnumerateObject())
            {
                values[property.Name] = property.Value.ValueKind == JsonValueKind.Null ? null : property.Value.Clone();
            }
        }

        if (args is not null)
        {
            foreach (var (key, value) in args)
            {
                values[key] = value;
            }
        }

        return values;
    }

    private static List<PlanStep> BuildSteps(JsonElement root, IReadOnlyDictionary<string, object?> values)
    {
        if (!TryGet(root, "passos", out var steps) || steps.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("falta a lista \"passos\": [ { \"habilidade\": \"...\" } ].");
        }

        var result = new List<PlanStep>();
        var index = 0;
        foreach (var step in steps.EnumerateArray())
        {
            index++;
            result.Add(ParseStep(step, values, $"passo {index}"));
        }

        if (result.Count == 0)
        {
            throw new InvalidDataException("\"passos\" está vazia.");
        }

        return result;
    }

    private static PlanStep ParseStep(JsonElement step, IReadOnlyDictionary<string, object?> values, string where)
    {
        if (step.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{where}: cada passo precisa ser um objeto.");
        }

        var skill = GetString(step, "habilidade");
        if (string.IsNullOrWhiteSpace(skill))
        {
            throw new InvalidDataException($"{where}: falta \"habilidade\".");
        }

        skill = Substitute(skill, values).Trim();
        var id = GetString(step, "id") is { } rawId ? Substitute(rawId, values).Trim() : string.Empty;
        var label = id.Length > 0 ? $"{where} ('{id}')" : where;

        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (TryGet(step, "args", out var rawArgs) && rawArgs.ValueKind != JsonValueKind.Null)
        {
            if (rawArgs.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"{label}: \"args\" precisa ser um objeto.");
            }

            foreach (var property in rawArgs.EnumerateObject())
            {
                args[property.Name] = SubstituteValue(property.Value, values);
            }
        }

        var description = GetString(step, "descricao") is { } text ? Substitute(text, values).Trim() : skill;
        var skipIf = Conditions(step, "pular_se", values, label);
        var doneWhen = Conditions(step, "pronto_quando", values, label);

        TimeSpan? timeout = null;
        if (TryGet(step, "prazo_s", out var deadline) && deadline.ValueKind != JsonValueKind.Null)
        {
            timeout = Seconds(deadline, values, label);
        }

        List<PlanStep>? alternatives = null;
        if (TryGet(step, "alternativas", out var rawAlternatives) && rawAlternatives.ValueKind != JsonValueKind.Null)
        {
            if (rawAlternatives.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException($"{label}: \"alternativas\" precisa ser uma lista de passos.");
            }

            alternatives = [];
            var n = 0;
            foreach (var alternative in rawAlternatives.EnumerateArray())
            {
                n++;
                alternatives.Add(ParseStep(alternative, values, $"{label}, alternativa {n}"));
            }
        }

        return new PlanStep(
            id,
            skill,
            args,
            description.Length > 0 ? description : skill,
            skipIf,
            doneWhen,
            timeout,
            alternatives is { Count: > 0 } ? alternatives : null);
    }

    private static List<string>? Conditions(JsonElement step, string property, IReadOnlyDictionary<string, object?> values, string where)
    {
        if (!TryGet(step, property, out var raw) || raw.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var result = new List<string>();
        if (raw.ValueKind == JsonValueKind.String)
        {
            result.Add(Substitute(raw.GetString() ?? string.Empty, values).Trim());
        }
        else if (raw.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in raw.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    throw new InvalidDataException($"{where}: \"{property}\" precisa ser uma lista de textos (ex.: [\"tem:stone_pickaxe\"]).");
                }

                result.Add(Substitute(item.GetString() ?? string.Empty, values).Trim());
            }
        }
        else
        {
            throw new InvalidDataException($"{where}: \"{property}\" precisa ser uma lista de textos.");
        }

        result.RemoveAll(c => c.Length == 0);
        return result.Count == 0 ? null : result;
    }

    private static TimeSpan? Seconds(JsonElement raw, IReadOnlyDictionary<string, object?> values, string where)
    {
        double seconds;
        if (raw.ValueKind == JsonValueKind.Number)
        {
            seconds = raw.GetDouble();
        }
        else if (raw.ValueKind == JsonValueKind.String)
        {
            var text = Substitute(raw.GetString() ?? string.Empty, values).Trim();
            if (text.Length == 0 || s_whole.IsMatch(text))
            {
                return null; // "{prazo}" sem o argumento: prazo padrão
            }

            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds))
            {
                throw new InvalidDataException($"{where}: \"prazo_s\" precisa ser um número de segundos (veio \"{text}\").");
            }
        }
        else
        {
            throw new InvalidDataException($"{where}: \"prazo_s\" precisa ser um número de segundos.");
        }

        return double.IsFinite(seconds) && seconds > 0 ? TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.FromDays(1).TotalSeconds)) : null;
    }

    // ------------------------------------------------------------------ {arg}

    /// <summary>Troca <c>{arg}</c> no texto (argumento desconhecido = fica como está).</summary>
    internal static string Substitute(string text, IReadOnlyDictionary<string, object?> values) =>
        text.IndexOf('{') < 0
            ? text
            : s_placeholder.Replace(text, m => values.TryGetValue(m.Groups[1].Value, out var value) ? PlanJson.Text(value) : m.Value);

    /// <summary>Um valor de <c>"args"</c>: <c>"{arg}"</c> sozinho = o valor do argumento (nulo se não veio); textos com <c>{arg}</c> trocados.</summary>
    private static object? SubstituteValue(JsonElement value, IReadOnlyDictionary<string, object?> values)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;
            case JsonValueKind.String:
                var text = value.GetString() ?? string.Empty;
                var whole = s_whole.Match(text);
                if (whole.Success)
                {
                    return values.TryGetValue(whole.Groups[1].Value, out var raw) ? raw : null;
                }

                return Substitute(text, values);
            case JsonValueKind.Object:
            case JsonValueKind.Array:
                if (value.GetRawText().IndexOf('{', 1) < 0)
                {
                    return value.Clone();
                }

                using (var buffer = new MemoryStream())
                {
                    using (var writer = new Utf8JsonWriter(buffer, s_writer))
                    {
                        WriteSubstituted(writer, value, values);
                    }

                    using var doc = JsonDocument.Parse(buffer.ToArray());
                    return doc.RootElement.Clone();
                }

            default:
                return value.Clone();
        }
    }

    private static void WriteSubstituted(Utf8JsonWriter writer, JsonElement value, IReadOnlyDictionary<string, object?> values)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    WriteSubstituted(writer, property.Value, values);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                {
                    WriteSubstituted(writer, item, values);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                var text = value.GetString() ?? string.Empty;
                var whole = s_whole.Match(text);
                if (whole.Success && values.TryGetValue(whole.Groups[1].Value, out var raw))
                {
                    PlanJson.ToElement(raw).WriteTo(writer);
                }
                else if (whole.Success)
                {
                    writer.WriteNullValue();
                }
                else
                {
                    writer.WriteStringValue(Substitute(text, values));
                }

                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    // ------------------------------------------------------------------ JSON

    private static bool TryGet(JsonElement element, string name, out JsonElement value)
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

    private static string? GetString(JsonElement element, string name) =>
        TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
