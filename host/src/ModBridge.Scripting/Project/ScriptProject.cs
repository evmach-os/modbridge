using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModBridge.Ai;
using ModBridge.Memory;

namespace ModBridge.Scripting;

/// <summary>
/// Manifesto do projeto (<c>modbridge.project.json</c>, JSON em camelCase).
/// </summary>
/// <param name="FormatVersion">Versão do formato do manifesto (1).</param>
/// <param name="Name">Nome do projeto.</param>
/// <param name="Description">Descrição livre.</param>
/// <param name="SdkVersion">Versão do SDK para a qual o projeto foi escrito (<c>"0.1"</c>).</param>
/// <param name="TickMs">Intervalo de tick em ms (padrão 50).</param>
/// <param name="Session">Sessão de jogo (vazio = a única conectada).</param>
public sealed record ProjectManifest(int FormatVersion, string Name, string Description, string SdkVersion, int TickMs, string Session)
{
    /// <summary>Versão atual do formato.</summary>
    public const int CurrentFormatVersion = 1;

    /// <summary>Versão do SDK gravada em projetos novos.</summary>
    public const string CurrentSdkVersion = "0.1";

    /// <summary>Tick padrão (ms).</summary>
    public const int DefaultTickMs = 50;

    /// <summary>
    /// IA local (seção opcional <c>"ai"</c>: perfis do motor-llm, endereço, rastro). Sem a seção:
    /// <see cref="AiSettings.Default"/> (só o perfil <c>padrao</c>, com o modelo padrão do motor).
    /// </summary>
    [JsonIgnore]
    public AiSettings Ai { get; init; } = AiSettings.Default;

    /// <summary>Linguagem declarada (campo opcional <c>"language"</c>: <c>csharp</c>, <c>lua</c> ou <c>typescript</c>); vazio = a dos arquivos.</summary>
    [JsonIgnore]
    public string Language { get; init; } = string.Empty;

    /// <summary>
    /// Memória de personagem (seção opcional <c>"memory"</c>: formato JSON ou SQLite, gravação automática, limite de
    /// episódios). Sem a seção: <see cref="ProjectMemorySettings.Default"/>.
    /// </summary>
    [JsonIgnore]
    public ProjectMemorySettings Memory { get; init; } = ProjectMemorySettings.Default;

    /// <summary>Manifesto padrão de um projeto novo.</summary>
    public static ProjectManifest CreateDefault(string name, string? description = null) =>
        new(CurrentFormatVersion, name, description ?? string.Empty, CurrentSdkVersion, DefaultTickMs, string.Empty);
}

/// <summary>Pasta padrão de um projeto (§1 do STUDIO-CONTRACTS).</summary>
/// <param name="RelativePath">Caminho relativo ao projeto, com <c>/</c> como separador (ex.: <c>Acoes/Sincronas</c>).</param>
/// <param name="Kind"><c>main</c> | <c>events</c> | <c>sync-actions</c> | <c>async-actions</c> | <c>brains</c> | <c>reflexes</c> | <c>plans</c> (receitas JSON) | <c>connections</c> | <c>shared</c>.</param>
/// <param name="DisplayName">Nome para mostrar.</param>
/// <param name="Description">O que vai na pasta.</param>
public sealed record ProjectFolder(string RelativePath, string Kind, string DisplayName, string Description);

/// <summary>
/// Projeto do ModBridge: uma pasta com <c>modbridge.project.json</c> e os arquivos C# organizados nas pastas
/// padrão (<see cref="StandardFolders"/>). Todos os <c>*.cs</c> (recursivo, exceto <c>bin/</c>, <c>obj/</c>,
/// <c>.state/</c> e <c>.studio/</c>) são compilados juntos num só assembly. Quem executa é o
/// <see cref="ProjectHost"/>.
/// </summary>
public sealed partial class ScriptProject
{
    /// <summary>Nome do arquivo de manifesto.</summary>
    public const string ManifestFileName = "modbridge.project.json";

    private static readonly JsonSerializerOptions s_json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly JsonDocumentOptions s_document = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    // Texto em pt-BR legível no manifesto (ex.: "system" dos perfis): sem escapar acentos.
    private static readonly JsonWriterOptions s_writer = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // Propriedades do manifesto que o host conhece (as outras são preservadas como vieram em SaveManifest).
    private static readonly HashSet<string> s_knownProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "formatVersion", "name", "description", "sdkVersion", "tickMs", "session", "ai", "memory", "language",
    };

    // A seção "ai" existia no arquivo lido (SaveManifest a mantém mesmo que volte ao padrão).
    private bool _hasAiSection;

    // A seção "memory" existia no arquivo lido (idem).
    private bool _hasMemorySection;

    // Propriedades de nível superior que o host não usa (ex.: "requiresAi" da galeria do Studio): voltam no SaveManifest.
    private IReadOnlyList<KeyValuePair<string, JsonElement>> _extraProperties;

    private ScriptProject(string directory, ProjectManifest manifest, ManifestSections sections)
    {
        Directory = directory;
        Manifest = manifest;
        _hasAiSection = sections.HasAi;
        _hasMemorySection = sections.HasMemory;
        _extraProperties = sections.Extra;
    }

    /// <summary>Pasta do projeto (caminho absoluto).</summary>
    public string Directory { get; }

    /// <summary>Caminho absoluto do manifesto.</summary>
    public string ManifestPath => Path.Combine(Directory, ManifestFileName);

    /// <summary>Manifesto. Para alterar: <c>project.Manifest = project.Manifest with { TickMs = 100 }</c> e <see cref="SaveManifest"/>.</summary>
    public ProjectManifest Manifest { get; set; }

    /// <summary>Pasta das memórias de personagem do projeto (<c>&lt;projeto&gt;/.state/memoria</c>; SQLite: <c>.state/memoria.db</c>).</summary>
    public string MemoryDirectory => Path.Combine(StateDirectory, MemoryOptions.DefaultFolderName);

    /// <summary>
    /// Opções de um <see cref="MemoryStore"/> para este projeto, no formato do manifesto (seção <c>"memory"</c>). Para
    /// abrir as memórias com o projeto parado (ex.: painel "Memória" do Studio): <c>await using var store = new
    /// MemoryStore(project.CreateMemoryOptions());</c>. Com o projeto rodando, use o <see cref="ProjectHost.Memory"/> dele.
    /// </summary>
    /// <param name="summarizer">Resumo dos episódios antigos (IA); nulo = corta os mais velhos.</param>
    /// <param name="log">Avisos do store.</param>
    public MemoryOptions CreateMemoryOptions(MemorySummarizer? summarizer = null, Action<string>? log = null) =>
        Manifest.Memory.ToOptions(MemoryDirectory, summarizer, log);

    /// <summary>Pastas padrão de um projeto, na ordem em que aparecem no Studio.</summary>
    public static IReadOnlyList<ProjectFolder> StandardFolders { get; } =
    [
        new("Principal", "main", "Ação principal",
            "Classes IModScript (ou ModScript): OnStart ao carregar, OnTick a cada tick, OnEvent para cada evento e OnStop ao descarregar."),
        new("Eventos", "events", "Ações de evento",
            "Uma subpasta por tipo de evento (ex.: Eventos/companion.interact/; curinga com \"todos\": Eventos/entity.todos/ = entity.*) com classes [OnEvent(\"tipo\")] : IEventHandler."),
        new("Acoes/Sincronas", "sync-actions", "Ações síncronas",
            "Classes [Action(\"nome\")] : ISyncAction. Rodam inteiras dentro do tick de quem chama; chamadas ao jogo com ctx.Fire(...)."),
        new("Acoes/Assincronas", "async-actions", "Ações assíncronas",
            "Classes [Action(\"nome\")] : IAsyncAction. Podem esperar o jogo e durar vários ticks; canceláveis."),
        new("Cerebros", "brains", "Cérebros",
            "Classes [Brain] : Brain<T>: a cada ciclo percebem o jogo, pedem uma decisão à IA local e agem."),
        new("Reflexos", "reflexes", "Reflexos",
            "Classes [Reflex]: o cérebro reativo — decide em milissegundos, sem a IA local, e aprende com o que acontece depois."),
        new("Planos", "plans", "Planos",
            "Receitas de planos em JSON (*.json): passos com habilidades registradas em ctx.Plans, condições e alternativas. Não são compiladas."),
        new("Conexoes", "connections", "Conexão",
            "Classes IConnectionHandler: OnConnectedAsync quando o projeto começa com o jogo conectado, OnDisconnectedAsync quando para ou a sessão cai."),
        new("Compartilhado", "shared", "Compartilhado",
            "Código comum (helpers, tipos, estado compartilhado) usado pelas outras pastas."),
    ];

    /// <summary>Palavra usada no nome da pasta no lugar do curinga <c>*</c> (que o Windows não aceita em nomes).</summary>
    public const string WildcardFolderWord = "todos";

    /// <summary>Nomes de pasta ignorados na busca de fontes (em qualquer nível).</summary>
    public static IReadOnlyList<string> ExcludedDirectoryNames { get; } = ["bin", "obj", ".state", ".studio"];

    /// <summary>A pasta é um projeto (tem <see cref="ManifestFileName"/>)?</summary>
    public static bool IsProject(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return false;
        }

        try
        {
            return File.Exists(Path.Combine(directory, ManifestFileName));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>Lê o projeto (manifesto) de uma pasta.</summary>
    /// <exception cref="FileNotFoundException">A pasta não tem <see cref="ManifestFileName"/>.</exception>
    /// <exception cref="InvalidDataException">O manifesto não é um JSON válido.</exception>
    public static ScriptProject Load(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var full = Path.GetFullPath(directory);
        var manifestPath = Path.Combine(full, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            throw new FileNotFoundException(
                $"'{full}' não é um projeto ModBridge (falta o {ManifestFileName}).",
                manifestPath);
        }

        var manifest = ReadManifest(manifestPath, Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), out var sections);
        var project = new ScriptProject(full, manifest, sections);
        project.ApplyNative(); // "nativeRef": código/estado do nativo (ScriptProject.Native.cs)
        return project;
    }

    /// <summary>
    /// Cria um projeto novo: a pasta (se não existir), as pastas padrão, o manifesto e um <c>.gitignore</c> com
    /// <c>.state/</c> (estado e memória de personagem são locais).
    /// </summary>
    /// <exception cref="InvalidOperationException">A pasta já é um projeto.</exception>
    public static ScriptProject Create(string directory, string name, string? description = null, string? language = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var full = Path.GetFullPath(directory);
        if (IsProject(full))
        {
            throw new InvalidOperationException($"'{full}' já é um projeto ModBridge.");
        }

        System.IO.Directory.CreateDirectory(full);
        foreach (var folder in StandardFolders)
        {
            System.IO.Directory.CreateDirectory(ToFullPath(full, folder.RelativePath));
        }

        var project = new ScriptProject(
            full,
            ProjectManifest.CreateDefault(name, description) with { Language = ProjectLanguages.Normalize(language) is { } l and not ProjectLanguages.CSharp ? l : string.Empty },
            ManifestSections.None);
        project.SaveManifest();
        WriteGitIgnore(full);
        EditorTypes.Write(project);
        return project;
    }

    /// <summary>
    /// Arquivos <c>*.cs</c> do projeto (caminhos absolutos, ordenados), recursivo, sem os que estão em
    /// <see cref="ExcludedDirectoryNames"/>. Projeto vinculado a um nativo (<c>"nativeRef"</c>): os do nativo
    /// (<see cref="SourceDirectory"/>).
    /// </summary>
    public IReadOnlyList<string> GetSourceFiles() => EnumerateSourceFiles(SourceDirectory, ProjectLanguages.Extensions(Language));

    /// <summary>
    /// Linguagem do projeto (<see cref="ProjectLanguages"/>): a do manifesto (<c>"language"</c>) ou, sem ela, a dos arquivos.
    /// </summary>
    public string Language => ProjectLanguages.Normalize(Manifest.Language) ?? ProjectLanguages.Infer(SourceDirectory);

    internal static IReadOnlyList<string> EnumerateSourceFiles(string root, IReadOnlyList<string> extensions)
    {
        if (!System.IO.Directory.Exists(root))
        {
            return [];
        }

        var result = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            try
            {
                foreach (var file in System.IO.Directory.EnumerateFiles(dir))
                {
                    if (ProjectLanguages.IsSource(file, extensions))
                    {
                        result.Add(Path.GetFullPath(file));
                    }
                }

                foreach (var sub in System.IO.Directory.EnumerateDirectories(dir))
                {
                    if (!IsExcludedDirectoryName(Path.GetFileName(sub)) && Path.GetFileName(sub) is not (".modbridge" or "node_modules"))
                    {
                        pending.Push(sub);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Pasta sumiu ou sem permissão no meio da busca: ignora.
            }
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    /// <summary>
    /// Grava o manifesto (<see cref="Manifest"/>) em <see cref="ManifestPath"/>. As seções <c>"ai"</c> e <c>"memory"</c>
    /// só são escritas se já existiam no arquivo ou se não são as padrão. Propriedades que o host não conhece (ex.:
    /// <c>"requiresAi"</c>) voltam como estavam.
    /// </summary>
    public void SaveManifest()
    {
        System.IO.Directory.CreateDirectory(Directory);
        var manifest = Manifest;
        JsonElement? ai = null;
        if (_hasAiSection)
        {
            ai = AiSettingsJson.ToElement(manifest.Ai);
        }
        else if (!ReferenceEquals(manifest.Ai, AiSettings.Default) && !ReferenceEquals(manifest.Ai, _inheritedAi))
        {
            // (_inheritedAi: seção que veio do nativo vinculado; fica só no nativo.)
            var element = AiSettingsJson.ToElement(manifest.Ai);
            if (!string.Equals(element.GetRawText(), AiSettingsJson.ToText(AiSettings.Default), StringComparison.Ordinal))
            {
                ai = element;
            }
        }

        var memory = manifest.Memory ?? ProjectMemorySettings.Default;
        var writeMemory = _hasMemorySection
                          || (!Equals(memory, ProjectMemorySettings.Default) && !ReferenceEquals(memory, _inheritedMemory));

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, s_writer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", manifest.FormatVersion);
            writer.WriteString("name", manifest.Name);
            writer.WriteString("description", manifest.Description);
            writer.WriteString("sdkVersion", manifest.SdkVersion);
            writer.WriteNumber("tickMs", manifest.TickMs);
            writer.WriteString("session", manifest.Session);
            if (!string.IsNullOrWhiteSpace(manifest.Language))
            {
                writer.WriteString("language", manifest.Language);
            }

            if (ai is { } section)
            {
                writer.WritePropertyName("ai");
                section.WriteTo(writer);
            }

            if (writeMemory)
            {
                writer.WritePropertyName("memory");
                memory.WriteTo(writer);
            }

            foreach (var (name, value) in _extraProperties)
            {
                if (LearningSettings.IsSection(name))
                {
                    continue; // "learning" vai do disco, logo abaixo
                }

                writer.WritePropertyName(name);
                value.WriteTo(writer);
            }

            // Ajustes do aprendizado (Studio): gravados à parte; aqui vai o que está no disco agora (LearningSettings).
            LearningSettings.WriteSection(writer, ManifestPath, _extraProperties);

            writer.WriteEndObject();
        }

        var json = Encoding.UTF8.GetString(buffer.ToArray());
        var temp = ManifestPath + ".tmp";
        File.WriteAllText(temp, json + Environment.NewLine);
        File.Move(temp, ManifestPath, overwrite: true);
        if (ai is not null)
        {
            _hasAiSection = true;
        }

        if (writeMemory)
        {
            _hasMemorySection = true;
        }
    }

    /// <summary>Relê o manifesto do disco (mantém o atual se o arquivo estiver inválido ou sumir).</summary>
    /// <returns>Verdadeiro se leu.</returns>
    public bool ReloadManifest() => TryReloadManifest(out _);

    /// <summary>Relê o manifesto; se não der, mantém o atual e devolve o motivo em <paramref name="error"/>.</summary>
    internal bool TryReloadManifest(out string? error)
    {
        try
        {
            Manifest = ReadManifest(ManifestPath, Manifest.Name, out var sections);
            _hasAiSection = sections.HasAi;
            _hasMemorySection = sections.HasMemory;
            _extraProperties = sections.Extra;
            ApplyNative(); // "nativeRef" (ScriptProject.Native.cs)
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// O caminho está numa pasta ignorada (<see cref="ExcludedDirectoryNames"/>) dentro do projeto em
    /// <paramref name="projectDirectory"/>? Caminhos fora do projeto também contam como ignorados.
    /// </summary>
    public static bool IsExcludedPath(string projectDirectory, string path)
    {
        ArgumentNullException.ThrowIfNull(projectDirectory);
        ArgumentNullException.ThrowIfNull(path);
        string relative;
        try
        {
            relative = Path.GetRelativePath(Path.GetFullPath(projectDirectory), Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }

        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            return true;
        }

        var parts = relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);

        // O último pedaço é o próprio arquivo; só as pastas contam.
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (IsExcludedDirectoryName(parts[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Nome da subpasta de <c>Eventos/</c> para um tipo de evento: o próprio tipo, com <c>*</c> trocado por
    /// <c>todos</c> — <c>"companion.interact"</c> → <c>"companion.interact"</c>, <c>"entity.*"</c> →
    /// <c>"entity.todos"</c>, <c>"*"</c> → <c>"todos"</c>.
    /// </summary>
    public static string EventFolderName(string eventType)
    {
        ArgumentNullException.ThrowIfNull(eventType);
        var trimmed = eventType.Trim();
        return trimmed.Length == 0 ? WildcardFolderWord : trimmed.Replace("*", WildcardFolderWord, StringComparison.Ordinal);
    }

    /// <summary>
    /// Tipo de evento (como vai no <c>[OnEvent]</c>) a partir do nome da subpasta de <c>Eventos/</c>: cada trecho
    /// (separado por ponto) igual a <c>todos</c> vira <c>*</c> — <c>"entity.todos"</c> → <c>"entity.*"</c>,
    /// <c>"todos"</c> → <c>"*"</c>, <c>"entity.died"</c> → <c>"entity.died"</c>.
    /// </summary>
    public static string EventTypeFromFolder(string folderName)
    {
        ArgumentNullException.ThrowIfNull(folderName);
        var parts = folderName.Trim().Split('.');
        for (var i = 0; i < parts.Length; i++)
        {
            if (string.Equals(parts[i], WildcardFolderWord, StringComparison.OrdinalIgnoreCase))
            {
                parts[i] = "*";
            }
        }

        return string.Join('.', parts);
    }

    /// <summary>Caminho absoluto de uma pasta relativa do projeto (aceita <c>/</c> como separador).</summary>
    public string GetFolderPath(string relativePath) => ToFullPath(Directory, relativePath);

    /// <inheritdoc />
    public override string ToString() => $"{Manifest.Name} ({Directory})";

    private static bool IsExcludedDirectoryName(string name) =>
        ExcludedDirectoryNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));

    private static string ToFullPath(string root, string relativePath) =>
        Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static ProjectManifest ReadManifest(string manifestPath, string fallbackName, out ManifestSections sections)
    {
        var text = File.ReadAllText(manifestPath);
        ManifestDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<ManifestDto>(text, s_json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{ManifestFileName} inválido: {ex.Message}", ex);
        }

        if (dto is null)
        {
            throw new InvalidDataException($"{ManifestFileName} vazio.");
        }

        var format = dto.FormatVersion ?? 0;
        var tickMs = dto.TickMs ?? 0;
        sections = ReadSections(text);
        return new ProjectManifest(
            format > 0 ? format : ProjectManifest.CurrentFormatVersion,
            string.IsNullOrWhiteSpace(dto.Name) ? fallbackName : dto.Name,
            dto.Description ?? string.Empty,
            string.IsNullOrWhiteSpace(dto.SdkVersion) ? ProjectManifest.CurrentSdkVersion : dto.SdkVersion,
            tickMs > 0 ? tickMs : ProjectManifest.DefaultTickMs,
            dto.Session ?? string.Empty)
        {
            Ai = sections.Ai,
            Memory = sections.Memory,
            Language = dto.Language ?? string.Empty,
        };
    }

    /// <summary>
    /// Seções opcionais <c>"ai"</c> e <c>"memory"</c> (nomes sem diferença de maiúsculas; ausente ou nula = padrão) e as
    /// propriedades que o host não conhece (guardadas para voltar no <see cref="SaveManifest"/>).
    /// </summary>
    /// <exception cref="InvalidDataException">Uma seção existe mas é inválida (mensagem em pt-BR).</exception>
    private static ManifestSections ReadSections(string text)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text, s_document);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{ManifestFileName} inválido: {ex.Message}", ex);
        }

        var ai = AiSettings.Default;
        var hasAi = false;
        var memory = ProjectMemorySettings.Default;
        var hasMemory = false;
        var extra = new List<KeyValuePair<string, JsonElement>>();
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return ManifestSections.None;
            }

            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "ai", StringComparison.OrdinalIgnoreCase))
                {
                    if (hasAi || property.Value.ValueKind == JsonValueKind.Null)
                    {
                        continue;
                    }

                    if (property.Value.ValueKind != JsonValueKind.Object)
                    {
                        throw new InvalidDataException($"{ManifestFileName}: a seção \"ai\" precisa ser um objeto.");
                    }

                    hasAi = true;
                    try
                    {
                        ai = AiSettings.Parse(property.Value);
                    }
                    catch (Exception ex) when (ex is AiException or JsonException or InvalidOperationException or FormatException
                                                   or ArgumentException or KeyNotFoundException)
                    {
                        throw new InvalidDataException($"{ManifestFileName}: seção \"ai\" inválida: {ex.Message}", ex);
                    }
                }
                else if (string.Equals(property.Name, "memory", StringComparison.OrdinalIgnoreCase))
                {
                    if (hasMemory || property.Value.ValueKind == JsonValueKind.Null)
                    {
                        continue;
                    }

                    hasMemory = true;
                    try
                    {
                        memory = ProjectMemorySettings.Parse(property.Value);
                    }
                    catch (InvalidDataException ex)
                    {
                        throw new InvalidDataException($"{ManifestFileName}: {ex.Message}", ex);
                    }
                }
                else if (!s_knownProperties.Contains(property.Name)
                         && !extra.Any(e => string.Equals(e.Key, property.Name, StringComparison.Ordinal)))
                {
                    extra.Add(new KeyValuePair<string, JsonElement>(property.Name, property.Value.Clone()));
                }
            }
        }

        return new ManifestSections(ai, hasAi, memory, hasMemory, extra);
    }

    /// <summary>Cria <c>.gitignore</c> com <c>.state/</c> num projeto novo (não mexe num que já exista).</summary>
    private static void WriteGitIgnore(string directory)
    {
        var path = Path.Combine(directory, ".gitignore");
        if (File.Exists(path))
        {
            return;
        }

        try
        {
            File.WriteAllText(
                path,
                "# Estado local do ModBridge (ctx.State e memória de personagem): não vai para o repositório."
                + Environment.NewLine + ".state/" + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Só conveniência para quem usa git: o projeto funciona sem.
        }
    }

    /// <summary>O que o manifesto tem além dos campos simples.</summary>
    private sealed record ManifestSections(
        AiSettings Ai,
        bool HasAi,
        ProjectMemorySettings Memory,
        bool HasMemory,
        IReadOnlyList<KeyValuePair<string, JsonElement>> Extra)
    {
        public static ManifestSections None { get; } =
            new(AiSettings.Default, false, ProjectMemorySettings.Default, false, []);
    }

    private sealed class ManifestDto
    {
        public int? FormatVersion { get; set; }

        public string? Name { get; set; }

        public string? Description { get; set; }

        public string? SdkVersion { get; set; }

        public int? TickMs { get; set; }

        public string? Session { get; set; }

        public string? Language { get; set; }
    }
}
