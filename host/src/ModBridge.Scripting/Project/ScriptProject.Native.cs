using System.Text.Json;
using ModBridge.Ai;

namespace ModBridge.Scripting;

/// <summary>
/// Nativos e opções sem código do <see cref="ScriptProject"/>: <c>"nativeRef"</c> (o projeto USA um nativo: código da pasta do
/// app, estado em <c>&lt;dados&gt;/nativos/&lt;id&gt;/.state</c>), <c>"nativeOrigin"</c>, <c>"options"</c> e
/// <c>"optionValues"</c> (ver <see cref="NativeProjects"/> e <see cref="ScriptOptions"/>).
/// </summary>
public sealed partial class ScriptProject
{
    /// <summary>Propriedade do manifesto com as opções declaradas (lista).</summary>
    public const string OptionsProperty = "options";

    /// <summary>Propriedade do manifesto com os valores salvos das opções (objeto chave → valor).</summary>
    public const string OptionValuesProperty = "optionValues";

    // Propriedades que não passam por SetManifestProperty (as conhecidas do host e o vínculo, que exige reler).
    private static readonly HashSet<string> s_reservedProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "formatVersion", "name", "description", "sdkVersion", "tickMs", "session", "ai", "memory",
        NativeProjects.NativeRefProperty,
    };

    // Seções que vieram do nativo (o projeto vinculado não tinha a sua): SaveManifest não as grava no projeto.
    private AiSettings? _inheritedAi;
    private ProjectMemorySettings? _inheritedMemory;
    private volatile ResolvedNative? _native;
    private volatile string? _nativeError;
    private volatile ScriptOptions? _scriptOptions;
    private volatile IReadOnlyList<ProjectOption>? _optionDefinitions;

    /// <summary>
    /// Lê o projeto procurando o nativo do <c>"nativeRef"</c> em <paramref name="nativesDirectory"/> (nulo =
    /// <see cref="NativeProjects.DefaultDirectory"/>) e guardando o estado do vinculado em
    /// <paramref name="nativesDataDirectory"/> (nulo = <see cref="NativeProjects.DefaultDataDirectory"/>).
    /// </summary>
    /// <exception cref="FileNotFoundException">A pasta não tem <see cref="ManifestFileName"/>.</exception>
    /// <exception cref="InvalidDataException">O manifesto não é um JSON válido.</exception>
    public static ScriptProject Load(string directory, string? nativesDirectory, string? nativesDataDirectory = null)
    {
        var project = Load(directory);
        if (string.IsNullOrWhiteSpace(nativesDirectory) && string.IsNullOrWhiteSpace(nativesDataDirectory))
        {
            return project;
        }

        project.NativesDirectory = string.IsNullOrWhiteSpace(nativesDirectory) ? null : Path.GetFullPath(nativesDirectory);
        project.NativesDataDirectory = string.IsNullOrWhiteSpace(nativesDataDirectory) ? null : Path.GetFullPath(nativesDataDirectory);
        if (project.NativeRef is not null && !project.TryReloadManifest(out var error))
        {
            throw new InvalidDataException(error);
        }

        return project;
    }

    /// <summary>Pasta onde o <c>"nativeRef"</c> é procurado (nulo = <see cref="NativeProjects.DefaultDirectory"/>).</summary>
    public string? NativesDirectory { get; private set; }

    /// <summary>Pasta de dados dos vinculados (nulo = <see cref="NativeProjects.DefaultDataDirectory"/>).</summary>
    public string? NativesDataDirectory { get; private set; }

    /// <summary>Id do nativo que o projeto usa (<c>"nativeRef"</c>), ou nulo.</summary>
    public string? NativeRef =>
        GetManifestProperty(NativeProjects.NativeRefProperty) is { ValueKind: JsonValueKind.String } value
        && value.GetString() is { } id
        && !string.IsNullOrWhiteSpace(id)
            ? id.Trim()
            : null;

    /// <summary>O projeto usa um nativo (tem <c>"nativeRef"</c>, encontrado ou não)?</summary>
    public bool IsLinked => NativeRef is not null;

    /// <summary>O nativo usado (nulo sem <c>"nativeRef"</c> ou se ele não foi encontrado — ver <see cref="NativeError"/>).</summary>
    public NativeProject? Native => _native?.Project;

    /// <summary>Por que o <c>"nativeRef"</c> não pôde ser usado (nativo ausente, manifesto dele inválido); nulo se está tudo certo.</summary>
    public string? NativeError => _nativeError;

    /// <summary>De qual nativo o projeto foi copiado (<c>"nativeOrigin"</c>), ou nulo.</summary>
    public NativeOrigin? NativeOrigin =>
        GetManifestProperty(NativeProjects.NativeOriginProperty) is { ValueKind: JsonValueKind.Object } origin
        && ProjectOptionValues.GetString(origin, "id") is { Length: > 0 } id
            ? new NativeOrigin(id, ProjectOptionValues.GetString(origin, "version") ?? string.Empty)
            : null;

    /// <summary>Pasta cujos <c>.cs</c> são compilados: a do nativo (vinculado) ou a do próprio projeto.</summary>
    public string SourceDirectory => _native?.Project.Directory ?? Directory;

    /// <summary>
    /// Pasta do estado (<c>ctx.State</c> salvo ao parar, memória de personagem): <c>&lt;projeto&gt;/.state</c>; vinculado a um
    /// nativo, <c>&lt;dados&gt;/nativos/&lt;id&gt;/.state</c> (<see cref="NativeProjects.StateDirectoryFor"/>).
    /// </summary>
    public string StateDirectory =>
        NativeRef is { } id && NativeProjects.IsValidId(id)
            ? NativeProjects.StateDirectoryFor(_native?.Project.Info.Id ?? id, NativesDataDirectory)
            : Path.Combine(Directory, NativeProjects.StateFolderName);

    /// <summary>
    /// Opções declaradas: as do nativo (vinculado, se ele declara) ou as do próprio manifesto (<c>"options"</c>).
    /// </summary>
    public IReadOnlyList<ProjectOption> OptionDefinitions
    {
        get
        {
            var cached = _optionDefinitions;
            if (cached is not null)
            {
                return cached;
            }

            var native = _native;
            cached = native is not null && native.Project.Options.Count > 0
                ? native.Project.Options
                : ProjectOptionValues.ParseDefinitions(GetManifestProperty(OptionsProperty));
            _optionDefinitions = cached;
            return cached;
        }
    }

    /// <summary>A pessoa que se escolhe na tela Personagem (<c>"character"</c>), de quem declara as opções; nulo = não há.</summary>
    public ProjectCharacter? Character =>
        ProjectCharacter.Parse(_native is { Project.Options.Count: > 0 } native
            ? native.Extra.FirstOrDefault(e => string.Equals(e.Key, "character", StringComparison.OrdinalIgnoreCase)) is { Key: not null } found ? found.Value : null
            : GetManifestProperty("character")) is { } character && OptionDefinitions.Any(o => o.Key == character.Look) ? character : null;

    /// <summary>Valores salvos no projeto (<c>"optionValues"</c>), chave → JSON.</summary>
    public IReadOnlyDictionary<string, JsonElement> OptionValues =>
        ProjectOptionValues.ParseValues(GetManifestProperty(OptionValuesProperty));

    /// <summary>As opções como os scripts as veem (<c>ctx.Options</c>): foto refeita quando o manifesto é relido/gravado.</summary>
    public ScriptOptions Options
    {
        get
        {
            var cached = _scriptOptions;
            if (cached is null)
            {
                cached = new ScriptOptions(OptionDefinitions, OptionValues);
                _scriptOptions = cached;
            }

            return cached;
        }
    }

    /// <summary>Texto que muda quando o valor efetivo de alguma opção muda (o <see cref="ProjectHost"/> recarrega).</summary>
    public string OptionsFingerprint => Options.Fingerprint();

    /// <summary>Arquivos <c>.cs</c> da própria pasta do projeto (mesmo vinculado: os do nativo ficam em <see cref="GetSourceFiles"/>).</summary>
    public IReadOnlyList<string> GetOwnSourceFiles() => EnumerateSourceFiles(Directory, ProjectLanguages.Extensions(Language));

    /// <summary>Uma propriedade de nível superior que o host não interpreta (<c>"options"</c>, <c>"requiresAi"</c>...), ou nula.</summary>
    public JsonElement? GetManifestProperty(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        foreach (var (key, value) in _extraProperties)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>
    /// Troca (ou tira, com nulo) uma propriedade de nível superior que o host não interpreta; grave com
    /// <see cref="SaveManifest"/>. As do host (<c>name</c>, <c>ai</c>...) têm API própria; o vínculo com um nativo usa
    /// <see cref="NativeProjects.Link"/> / <see cref="NativeProjects.Unlink"/>.
    /// </summary>
    /// <exception cref="ArgumentException">Nome vazio ou reservado.</exception>
    public void SetManifestProperty(string name, JsonElement? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (s_reservedProperties.Contains(name))
        {
            throw new ArgumentException($"\"{name}\" não pode ser trocada por SetManifestProperty.", nameof(name));
        }

        SetExtra(name, value);
    }

    /// <summary>
    /// Grava valores das opções (<c>"optionValues"</c>) e o manifesto. Cada valor é conferido e normalizado pelo tipo
    /// declarado; nulo (ou JSON <c>null</c>) volta ao padrão. Com o projeto rodando, o <see cref="ProjectHost"/> recarrega.
    /// </summary>
    /// <exception cref="ArgumentException">Opção desconhecida ou valor inválido (mensagem em pt-BR; nada é gravado).</exception>
    /// <exception cref="IOException">Não deu para gravar o manifesto.</exception>
    public void SetOptionValues(IEnumerable<KeyValuePair<string, JsonElement?>> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var definitions = new Dictionary<string, ProjectOption>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in OptionDefinitions)
        {
            definitions.TryAdd(definition.Key, definition);
        }

        var values = new Dictionary<string, JsonElement>(OptionValues, StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        foreach (var (key, value) in changes)
        {
            if (string.IsNullOrWhiteSpace(key) || !definitions.TryGetValue(key.Trim(), out var definition))
            {
                errors.Add($"Opção desconhecida: \"{key}\".");
                continue;
            }

            if (value is not { } element || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                values.Remove(definition.Key);
                continue;
            }

            if (!definition.TryNormalize(element, out var normalized, out var error))
            {
                errors.Add($"{definition.Label}: {error}");
                continue;
            }

            values.Remove(definition.Key);
            values[definition.Key] = normalized;
        }

        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors));
        }

        SetExtra(
            OptionValuesProperty,
            values.Count == 0 ? null : ProjectOptionValues.ToElement(values, definitions.Values.Select(d => d.Key)));
        SaveManifest();
    }

    /// <summary>
    /// Um nativo lido do disco: o projeto (catálogo), o manifesto (tickMs, ai, memory), se ele declara as seções
    /// <c>ai</c>/<c>memory</c> e as outras propriedades.
    /// </summary>
    internal sealed record ResolvedNative(
        NativeProject Project,
        ProjectManifest Manifest,
        bool HasAi,
        bool HasMemory,
        IReadOnlyList<KeyValuePair<string, JsonElement>> Extra);

    /// <summary>Lê o nativo da pasta (precisa da seção <c>"native"</c>); nulo com o motivo em <paramref name="error"/>.</summary>
    internal static ResolvedNative? ReadNative(string directory, out string? error)
    {
        error = null;
        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = ex.Message;
            return null;
        }

        var manifestPath = Path.Combine(full, ManifestFileName);
        var folder = Path.GetFileName(full);
        if (!File.Exists(manifestPath))
        {
            error = $"{full} não tem {ManifestFileName}.";
            return null;
        }

        ProjectManifest manifest;
        ManifestSections sections;
        try
        {
            manifest = ReadManifest(manifestPath, folder, out sections);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            error = $"manifesto do nativo em {full} inválido: {ex.Message}";
            return null;
        }

        JsonElement? section = null;
        var requiresAiRoot = false;
        foreach (var (name, value) in sections.Extra)
        {
            if (string.Equals(name, NativeProjects.NativeSection, StringComparison.OrdinalIgnoreCase))
            {
                section ??= value;
            }
            else if (string.Equals(name, "requiresAi", StringComparison.OrdinalIgnoreCase))
            {
                requiresAiRoot = value.ValueKind == JsonValueKind.True;
            }
        }

        if (section is not { ValueKind: JsonValueKind.Object } native)
        {
            error = $"{full}: o manifesto não tem a seção \"{NativeProjects.NativeSection}\".";
            return null;
        }

        var id = ProjectOptionValues.GetString(native, "id")?.Trim();
        if (string.IsNullOrEmpty(id))
        {
            id = folder;
        }

        if (!NativeProjects.IsValidId(id))
        {
            error = $"{full}: id de nativo inválido (\"{id}\").";
            return null;
        }

        var requiresAi = requiresAiRoot
                         || (ProjectOptionValues.TryGetProperty(native, "requiresAi", out var flag) && flag.ValueKind == JsonValueKind.True);
        var info = new NativeInfo(
            id,
            ProjectOptionValues.GetString(native, "title") is { Length: > 0 } title ? title : manifest.Name,
            ProjectOptionValues.GetString(native, "description") is { Length: > 0 } description ? description : manifest.Description,
            requiresAi,
            ProjectOptionValues.GetString(native, "version") ?? string.Empty)
        {
            Titles = ReadTitles(native),
        };
        var options = ProjectOptionValues.ParseDefinitions(
            sections.Extra.FirstOrDefault(e => string.Equals(e.Key, OptionsProperty, StringComparison.OrdinalIgnoreCase)) is { Key: not null } o
                ? o.Value
                : null);
        var project = new NativeProject(info, full, manifest.Name, EnumerateSourceFiles(full, ProjectLanguages.Extensions(ProjectLanguages.CSharp)).Count, options);
        return new ResolvedNative(project, manifest, sections.HasAi, sections.HasMemory, sections.Extra);
    }

    /// <summary><c>"titles"</c> da seção <c>"native"</c>: jogo → título (o que não for texto é ignorado).</summary>
    private static Dictionary<string, string> ReadTitles(JsonElement native)
    {
        var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (ProjectOptionValues.TryGetProperty(native, "titles", out var section) && section.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in section.EnumerateObject())
            {
                if (entry.Value.ValueKind == JsonValueKind.String && entry.Value.GetString()?.Trim() is { Length: > 0 } text)
                {
                    titles[entry.Name.Trim()] = text;
                }
            }
        }

        return titles;
    }

    /// <summary>
    /// Depois de ler o manifesto (fresco do disco): resolve o <c>"nativeRef"</c> e herda do nativo <c>tickMs</c> e as seções
    /// <c>ai</c>/<c>memory</c> que o projeto não tem. Chamado por <see cref="Load(string)"/> e <see cref="TryReloadManifest"/>.
    /// </summary>
    private void ApplyNative()
    {
        _inheritedAi = null;
        _inheritedMemory = null;
        _native = null;
        _nativeError = null;
        ResetOptionCaches();

        var id = NativeRef;
        if (id is null)
        {
            return;
        }

        if (!NativeProjects.IsValidId(id))
        {
            _nativeError = $"\"{NativeProjects.NativeRefProperty}\" inválido no {ManifestFileName}: \"{id}\".";
            return;
        }

        var resolved = NativeProjects.Resolve(id, NativesDirectory);
        if (resolved is null)
        {
            _nativeError =
                $"O projeto usa o nativo \"{id}\", que não foi encontrado em {NativesDirectory ?? NativeProjects.DefaultDirectory}. "
                + "Atualize o ModBridge ou abra o projeto num ModBridge que tenha esse nativo.";
            return;
        }

        var manifest = Manifest with { TickMs = resolved.Manifest.TickMs };
        if (!_hasAiSection && resolved.HasAi)
        {
            manifest = manifest with { Ai = resolved.Manifest.Ai };
            _inheritedAi = resolved.Manifest.Ai;
        }

        if (!_hasMemorySection && resolved.HasMemory)
        {
            manifest = manifest with { Memory = resolved.Manifest.Memory };
            _inheritedMemory = resolved.Manifest.Memory;
        }

        Manifest = manifest;
        _native = resolved;
    }

    /// <summary>Grava (ou tira) o <c>"nativeRef"</c> e relê o manifesto (o código e o estado passam a ser os do nativo).</summary>
    internal void SetNativeRef(string? id)
    {
        SetExtra(NativeProjects.NativeRefProperty, id is null ? null : JsonSerializer.SerializeToElement(id));
        SaveManifest();
        if (!TryReloadManifest(out var error))
        {
            throw new IOException(error);
        }
    }

    /// <summary>
    /// "Tornar seu" (depois de copiar os arquivos): as seções herdadas viram do projeto, as propriedades do nativo que o
    /// projeto não tem passam para ele (menos <c>"native"</c>), <c>"nativeRef"</c> sai e <c>"nativeOrigin"</c> entra.
    /// </summary>
    internal void DetachFromNative(NativeOrigin origin)
    {
        var native = _native;
        if (_inheritedAi is not null)
        {
            _hasAiSection = true;
        }

        if (_inheritedMemory is not null)
        {
            _hasMemorySection = true;
        }

        _inheritedAi = null;
        _inheritedMemory = null;
        if (native is not null)
        {
            foreach (var (name, value) in native.Extra)
            {
                if (string.Equals(name, NativeProjects.NativeSection, StringComparison.OrdinalIgnoreCase)
                    || s_reservedProperties.Contains(name)
                    || string.Equals(name, NativeProjects.NativeOriginProperty, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, OptionValuesProperty, StringComparison.OrdinalIgnoreCase)
                    || GetManifestProperty(name) is not null)
                {
                    continue;
                }

                SetExtra(name, value);
            }
        }

        SetExtra(NativeProjects.NativeRefProperty, null);
        SetExtra(
            NativeProjects.NativeOriginProperty,
            JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["id"] = origin.Id, ["version"] = origin.Version }));
        SaveManifest();
        if (!TryReloadManifest(out var error))
        {
            throw new IOException(error);
        }
    }

    private void SetExtra(string name, JsonElement? value)
    {
        var list = new List<KeyValuePair<string, JsonElement>>(_extraProperties.Count + 1);
        var replaced = false;
        foreach (var entry in _extraProperties)
        {
            if (string.Equals(entry.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                if (value is { } element && !replaced)
                {
                    list.Add(new KeyValuePair<string, JsonElement>(entry.Key, element.Clone()));
                }

                replaced = true;
                continue;
            }

            list.Add(entry);
        }

        if (!replaced && value is { } added)
        {
            list.Add(new KeyValuePair<string, JsonElement>(name, added.Clone()));
        }

        _extraProperties = list;
        ResetOptionCaches();
    }

    private void ResetOptionCaches()
    {
        _scriptOptions = null;
        _optionDefinitions = null;
    }
}
