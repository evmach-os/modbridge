using System.Collections.Concurrent;
using System.IO;
using System.Text;
using ModBridge.Scripting;
using ModBridge.Studio.Rpc;
using ModBridge.Studio.Settings;

namespace ModBridge.Studio.Services;

/// <summary>
/// Projeto aberto no Studio: abrir/criar/fechar, árvore do explorador, leitura/gravação de arquivos, novo arquivo
/// por tipo (modelos do <see cref="ProjectTemplates"/>), renomear/excluir e o watcher de mudanças externas.
/// Todos os caminhos recebidos do front-end são validados: só dentro da pasta do projeto.
/// </summary>
internal sealed class ProjectService : IDisposable
{
    /// <summary>Extensões listadas no explorador (o código entra no projeto; os outros são só editáveis).</summary>
    private static readonly HashSet<string> s_listedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".lua", ".ts", ".js", ".json", ".md", ".txt",
    };

    private static readonly HashSet<string> s_hiddenDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".vscode", ".idea", "node_modules",
    };

    private const int MaxListedFiles = 5000;

    private readonly LanguageHost _language;
    private readonly SettingsStore _settings;
    private readonly JsonRpcHost _rpc;
    private readonly ConsoleSink _console;
    private readonly object _gate = new();
    private readonly object _pendingLock = new();
    private readonly HashSet<string> _pendingChanges = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _selfWrites = new(StringComparer.OrdinalIgnoreCase);
    private ScriptProject? _project;
    private string? _root;
    private FileSystemWatcher? _watcher;
    private Timer? _debounce;
    private bool _pendingFull;

    public ProjectService(LanguageHost language, SettingsStore settings, JsonRpcHost rpc, ConsoleSink console)
    {
        _language = language;
        _settings = settings;
        _rpc = rpc;
        _console = console;
        AiFiles = new AiFilesService(console);
    }

    /// <summary>Arquivos de IA dos projetos (AGENTS.md, CLAUDE.md, .modbridge/ai/...): criados/atualizados ao abrir.</summary>
    public AiFilesService AiFiles { get; }

    /// <summary>Projeto aberto (nulo = nenhum).</summary>
    public ScriptProject? Current
    {
        get
        {
            lock (_gate)
            {
                return _project;
            }
        }
    }

    /// <summary>Pasta (absoluta) do projeto aberto.</summary>
    public string? Root
    {
        get
        {
            lock (_gate)
            {
                return _root;
            }
        }
    }

    // ------------------------------------------------------------------ abrir / criar / fechar

    public async Task<ProjectInfoDto> OpenAsync(string directory, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new StudioException("Informe a pasta do projeto.");
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!Directory.Exists(full))
        {
            _settings.RemoveRecent(full);
            throw new StudioException($"A pasta não existe: {full}");
        }

        if (!ScriptProject.IsProject(full))
        {
            throw new StudioException(
                $"A pasta não é um projeto ModBridge (falta o {ScriptProject.ManifestFileName}): {full}");
        }

        ScriptProject project;
        try
        {
            project = ScriptProject.Load(full);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new StudioException($"Não foi possível ler o projeto: {ex.Message}");
        }

        Close();
        // Vinculado a um nativo: os serviços de linguagem trabalham sobre o código do nativo (só leitura no editor).
        await _language.OpenProjectAsync(project.SourceDirectory, ct);
        lock (_gate)
        {
            _project = project;
            _root = full;
        }

        // Arquivos de IA: cria se faltar, regera se a versão/jogo/exe/pasta/nativo mudou (antes do watcher: não é mudança externa).
        await Task.Run(() => AiFiles.EnsureOnOpen(project), CancellationToken.None);
        await Task.Run(() => WriteEditorTypes(project), CancellationToken.None);
        StartWatcher(full);
        _settings.AddRecent(full);
        _console.Info("studio", $"Projeto aberto: {project.Manifest.Name} ({full})");
        return BuildInfo(project, full);
    }

    // Só ajuda outros editores: sem conseguir gravar, o projeto abre igual.
    private void WriteEditorTypes(ScriptProject project)
    {
        try
        {
            EditorTypes.Write(project);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _console.Info("studio", $"Os tipos para outros editores não foram gravados: {ex.Message}");
        }
    }

    public Task<ProjectInfoDto> CreateAsync(string parentDirectory, string name, string? description, string? language, CancellationToken ct)
    {
        name = (name ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            throw new StudioException("Informe o nome do projeto.");
        }

        if (string.IsNullOrWhiteSpace(parentDirectory) || !Directory.Exists(parentDirectory))
        {
            throw new StudioException("Escolha uma pasta existente para criar o projeto.");
        }

        var directory = Path.Combine(Path.GetFullPath(parentDirectory), ToFolderName(name));
        if (ScriptProject.IsProject(directory))
        {
            throw new StudioException($"Já existe um projeto em {directory}.");
        }

        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
        {
            throw new StudioException($"A pasta {directory} já existe e não está vazia. Escolha outro nome ou outro local.");
        }

        try
        {
            ScriptProject.Create(directory, name, string.IsNullOrWhiteSpace(description) ? null : description.Trim(), language);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            throw new StudioException($"Não foi possível criar o projeto: {ex.Message}");
        }

        return OpenAsync(directory, ct);
    }

    public void Close()
    {
        FileSystemWatcher? watcher;
        lock (_gate)
        {
            watcher = _watcher;
            _watcher = null;
            _project = null;
            _root = null;
        }

        if (watcher is not null)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }

        lock (_pendingLock)
        {
            _pendingChanges.Clear();
            _pendingFull = false;
        }

        _language.CloseProject();
    }

    public ProjectInfoDto? GetInfo()
    {
        ScriptProject? project;
        string? root;
        lock (_gate)
        {
            project = _project;
            root = _root;
        }

        return project is null || root is null ? null : BuildInfo(project, root);
    }

    // ------------------------------------------------------------------ arquivos

    public string ReadFile(string path)
    {
        var full = EnsureReadable(path);
        if (!File.Exists(full))
        {
            throw new StudioException($"O arquivo não existe: {full}");
        }

        try
        {
            return LanguageHost.ReadShared(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StudioException($"Não foi possível ler {Path.GetFileName(full)}: {ex.Message}");
        }
    }

    public WriteFileResult WriteFile(string path, string text)
    {
        var full = EnsureInside(path);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var bom = HasUtf8Bom(full);
            MarkSelfWrite(full);
            File.WriteAllText(full, text, new UTF8Encoding(bom));
            MarkSelfWrite(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StudioException($"Não foi possível salvar {Path.GetFileName(full)}: {ex.Message}");
        }

        _language.SetDocument(full, text);

        if (!string.Equals(Path.GetFileName(full), ScriptProject.ManifestFileName, StringComparison.OrdinalIgnoreCase)
            || !PathUtil.SamePath(Path.GetDirectoryName(full), Root))
        {
            return new WriteFileResult(null, null);
        }

        // Manifesto salvo pelo editor: relê (nome, tickMs, sessão...).
        var project = Current;
        if (project is null)
        {
            return new WriteFileResult(null, null);
        }

        var ok = project.ReloadManifest();
        var info = GetInfo();
        return ok
            ? new WriteFileResult(info, null)
            : new WriteFileResult(info, "O manifesto salvo não é um JSON válido; o Studio continua usando a versão anterior.");
    }

    /// <summary>Novo arquivo pelo modelo do tipo (STUDIO-CONTRACTS §5), na pasta certa.</summary>
    public NewFileResult CreateFile(string kind, string className, string? eventType)
    {
        var root = Root ?? throw new StudioException("Abra um projeto primeiro.");
        if (Current is { IsLinked: true } linked)
        {
            throw new StudioException(
                $"Este projeto usa o nativo \"{linked.Native?.Info.Title ?? linked.NativeRef}\" (código só leitura, atualiza com o ModBridge). "
                + "Torne o projeto seu (\"Tornar este projeto seu…\") para criar arquivos.");
        }

        kind = (kind ?? string.Empty).Trim();
        className = (className ?? string.Empty).Trim();
        if (!ProjectTemplates.Kinds.Contains(kind, StringComparer.Ordinal))
        {
            throw new StudioException($"Tipo de arquivo desconhecido: {kind}.");
        }

        if (!ProjectTemplates.IsValidClassName(className))
        {
            throw new StudioException(
                $"'{className}' não é um nome válido: use letras, números e _ (sem começar com número nem usar palavra reservada).");
        }

        string? type = null;
        if (kind == ProjectTemplates.Event)
        {
            type = string.IsNullOrWhiteSpace(eventType) ? null : eventType.Trim();
            if (type is null)
            {
                throw new StudioException("Escolha o tipo de evento.");
            }
        }

        var language = Current?.Language ?? ProjectLanguages.CSharp;
        var fileName = className + ProjectLanguages.DefaultExtension(language);
        var folder = Path.Combine(root, EventSafeFolder(kind, type).Replace('/', Path.DirectorySeparatorChar));
        var path = Path.Combine(folder, fileName);
        if (File.Exists(path))
        {
            throw new StudioException($"Já existe {Path.GetRelativePath(root, path)}.");
        }

        // Em Lua e TypeScript cada arquivo é um módulo: o nome pode se repetir em outra pasta.
        var duplicate = language == ProjectLanguages.CSharp ? FindFileByName(root, fileName) : null;
        if (duplicate is not null)
        {
            throw new StudioException(
                $"Já existe um arquivo {fileName} no projeto ({Path.GetRelativePath(root, duplicate)}). As classes de um projeto compilam juntas: escolha outro nome.");
        }

        string text;
        try
        {
            text = ProjectTemplates.Create(kind, className, type, language);
        }
        catch (ArgumentException ex)
        {
            throw new StudioException(ex.Message);
        }

        try
        {
            Directory.CreateDirectory(folder);
            MarkSelfWrite(path);
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new StudioException($"Não foi possível criar o arquivo: {ex.Message}");
        }

        _language.SetDocument(path, text);
        return new NewFileResult(path);
    }

    public string RenameFile(string path, string newName)
    {
        var full = EnsureInside(path);
        if (!File.Exists(full))
        {
            throw new StudioException($"O arquivo não existe: {full}");
        }

        if (IsManifest(full))
        {
            throw new StudioException($"O {ScriptProject.ManifestFileName} não pode ser renomeado.");
        }

        newName = (newName ?? string.Empty).Trim();
        if (newName.Length == 0 || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || newName is "." or "..")
        {
            throw new StudioException("Nome de arquivo inválido.");
        }

        if (Path.GetExtension(newName).Length == 0)
        {
            newName += Path.GetExtension(full);
        }

        var target = Path.Combine(Path.GetDirectoryName(full)!, newName);
        if (string.Equals(target, full, StringComparison.Ordinal))
        {
            return full;
        }

        if (File.Exists(target) && !string.Equals(target, full, StringComparison.OrdinalIgnoreCase))
        {
            throw new StudioException($"Já existe um arquivo chamado {newName}.");
        }

        try
        {
            MarkSelfWrite(full);
            MarkSelfWrite(target);
            File.Move(full, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StudioException($"Não foi possível renomear: {ex.Message}");
        }

        _language.RenameDocument(full, target);
        return target;
    }

    public void DeleteFile(string path)
    {
        var full = EnsureInside(path);
        if (IsManifest(full))
        {
            throw new StudioException($"O {ScriptProject.ManifestFileName} não pode ser excluído.");
        }

        if (!File.Exists(full))
        {
            _language.RemoveDocument(full);
            return;
        }

        try
        {
            MarkSelfWrite(full);
            File.Delete(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StudioException($"Não foi possível excluir: {ex.Message}");
        }

        _language.RemoveDocument(full);

        // Subpasta de evento que ficou vazia (Eventos/<tipo>/): remove também.
        var root = Root;
        var dir = Path.GetDirectoryName(full);
        if (root is not null && dir is not null)
        {
            var eventsRoot = Path.Combine(root, FolderOf("events", "Eventos"));
            if (PathUtil.SamePath(Path.GetDirectoryName(dir), eventsRoot)
                && Directory.Exists(dir)
                && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                try
                {
                    Directory.Delete(dir);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    // ------------------------------------------------------------------ árvore

    private ProjectInfoDto BuildInfo(ScriptProject project, string root)
    {
        var manifest = project.Manifest;

        // Vinculado a um nativo: a árvore mostra os arquivos do nativo (só leitura, Native = true) junto com os do projeto
        // (manifesto, LEIAME...); o do projeto vale quando os dois têm o mesmo caminho relativo.
        var nativeDir = project.Native?.Directory;
        var roots = nativeDir is null ? new[] { root } : new[] { root, nativeDir };
        var folders = StandardFolders()
            .Select(f => new FolderDto(
                f.RelativePath.Replace('\\', '/').Trim('/'),
                f.Kind,
                f.DisplayName,
                f.Description,
                roots.Any(r => Directory.Exists(Path.Combine(r, f.RelativePath.Replace('/', Path.DirectorySeparatorChar))))))
            .ToList();

        var files = new List<FileDto>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in roots)
        {
            var fromNative = !ReferenceEquals(dir, root);
            foreach (var file in EnumerateFiles(dir))
            {
                var relative = Path.GetRelativePath(dir, file).Replace('\\', '/');
                if (fromNative && string.Equals(relative, ScriptProject.ManifestFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue; // o manifesto que vale é o do projeto
                }

                if (!seen.Add(relative))
                {
                    continue;
                }

                var (group, eventFolder) = Classify(relative, folders);
                files.Add(new FileDto(
                    file,
                    relative,
                    Path.GetFileName(file),
                    group,
                    eventFolder is null ? null : ScriptProject.EventTypeFromFolder(eventFolder),
                    eventFolder,
                    fromNative));
            }
        }

        files.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));

        var eventFolders = new List<EventFolderDto>();
        var events = folders.FirstOrDefault(f => f.Kind == "events");
        if (events is not null)
        {
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in roots)
            {
                var eventsDir = Path.Combine(dir, events.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    if (Directory.Exists(eventsDir))
                    {
                        foreach (var name in Directory.EnumerateDirectories(eventsDir).Select(Path.GetFileName))
                        {
                            if (!string.IsNullOrEmpty(name) && !IsExcludedDirectory(name))
                            {
                                names.Add(name);
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            eventFolders.AddRange(names.Select(n => new EventFolderDto(n, ScriptProject.EventTypeFromFolder(n))));
        }

        var origin = project.NativeOrigin;
        return new ProjectInfoDto(
            root,
            manifest.Name,
            manifest.Description,
            manifest.SdkVersion,
            manifest.TickMs,
            manifest.Session,
            Path.Combine(root, ScriptProject.ManifestFileName),
            folders,
            files,
            eventFolders,
            NativesService.Describe(project),
            origin is null ? null : new NativeOriginDto(origin.Id, origin.Version),
            project.OptionDefinitions.Count,
            !project.IsLinked && !files.Any(f => !f.Native && PathUtil.IsCode(f.Path)),
            StateDirectoryOf(project),
            project.Language,
            NativeUpdate.NewerVersion(project),
            project.Character is not null);
    }

    /// <summary>
    /// Pasta de dados do personagem (<see cref="ScriptProject.StateDirectory"/>: <c>&lt;projeto&gt;/.state</c> ou, vinculado a
    /// um nativo, <c>&lt;ModBridgeHome&gt;/nativos/&lt;id&gt;/.state</c>); nula se não der para calcular. Não cria nada.
    /// </summary>
    private static string? StateDirectoryOf(ScriptProject project)
    {
        try
        {
            return Path.GetFullPath(project.StateDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (string Group, string? EventType) Classify(string relative, IReadOnlyList<FolderDto> folders)
    {
        FolderDto? best = null;
        foreach (var folder in folders)
        {
            if (folder.RelativePath.Length > 0
                && relative.StartsWith(folder.RelativePath + "/", StringComparison.OrdinalIgnoreCase)
                && (best is null || folder.RelativePath.Length > best.RelativePath.Length))
            {
                best = folder;
            }
        }

        if (best is null)
        {
            return (relative.Contains('/') ? "other" : "root", null);
        }

        if (best.Kind != "events")
        {
            return (best.Kind, null);
        }

        var rest = relative[(best.RelativePath.Length + 1)..];
        var slash = rest.IndexOf('/');
        return ("events", slash > 0 ? rest[..slash] : null);
    }

    private static IEnumerable<string> EnumerateFiles(string root)
    {
        var result = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0 && result.Count < MaxListedFiles)
        {
            var dir = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    if (s_listedExtensions.Contains(Path.GetExtension(file)))
                    {
                        result.Add(Path.GetFullPath(file));
                    }
                }

                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    if (!IsExcludedDirectory(Path.GetFileName(sub)))
                    {
                        pending.Push(sub);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return result;
    }

    private static string? FindFileByName(string root, string fileName) =>
        EnumerateFiles(root).FirstOrDefault(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase));

    private static bool IsExcludedDirectory(string name) =>
        s_hiddenDirectories.Contains(name)
        || ScriptProject.ExcludedDirectoryNames.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static readonly ProjectFolder[] s_fallbackFolders =
    {
        new ProjectFolder("Principal", "main", "Ação principal", string.Empty),
        new ProjectFolder("Eventos", "events", "Ações de evento", string.Empty),
        new ProjectFolder("Acoes/Sincronas", "sync-actions", "Ações síncronas", string.Empty),
        new ProjectFolder("Acoes/Assincronas", "async-actions", "Ações assíncronas", string.Empty),
        new ProjectFolder("Cerebros", "brains", "Cérebros", string.Empty),
        new ProjectFolder("Conexoes", "connections", "Conexão", string.Empty),
        new ProjectFolder("Compartilhado", "shared", "Compartilhado", string.Empty),
    };

    private static IReadOnlyList<ProjectFolder> StandardFolders()
    {
        var folders = ScriptProject.StandardFolders;
        if (folders is { Count: > 0 })
        {
            return folders;
        }

        return s_fallbackFolders;
    }

    private static string FolderOf(string folderKind, string fallback) =>
        StandardFolders().FirstOrDefault(f => f.Kind == folderKind)?.RelativePath.Replace('/', Path.DirectorySeparatorChar)
        ?? fallback;

    /// <summary>
    /// Pasta (relativa, com <c>/</c>) de um novo arquivo. Eventos: <c>Eventos/&lt;tipo&gt;</c> com o <c>*</c> dos
    /// curingas trocado por <c>todos</c> (<see cref="ScriptProject.EventFolderName"/>): <c>entity.*</c> →
    /// <c>Eventos/entity.todos</c>, <c>*</c> → <c>Eventos/todos</c>.
    /// </summary>
    internal static string EventSafeFolder(string kind, string? eventType)
    {
        if (kind == ProjectTemplates.Event && eventType is not null)
        {
            var folderName = ScriptProject.EventFolderName(eventType);
            if (folderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || folderName.Trim('.').Length == 0)
            {
                throw new StudioException($"Tipo de evento inválido para nome de pasta: '{eventType}'.");
            }

            var events = StandardFolders().FirstOrDefault(f => f.Kind == "events")?.RelativePath.Replace('\\', '/').Trim('/');
            return (string.IsNullOrEmpty(events) ? "Eventos" : events) + "/" + folderName;
        }

        return ProjectTemplates.FolderFor(kind, eventType);
    }

    // ------------------------------------------------------------------ watcher (mudanças fora do Studio)

    private void StartWatcher(string root)
    {
        try
        {
            var watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };
            watcher.Changed += (_, e) => QueueChange(e.FullPath);
            watcher.Created += (_, e) => QueueChange(e.FullPath);
            watcher.Deleted += (_, e) => QueueChange(e.FullPath);
            watcher.Renamed += (_, e) =>
            {
                QueueChange(e.OldFullPath);
                QueueChange(e.FullPath);
            };
            watcher.Error += (_, _) => QueueChange(null, full: true);
            watcher.EnableRaisingEvents = true;
            lock (_gate)
            {
                _watcher = watcher;
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException)
        {
            _console.Warn("studio", $"Sem monitoramento de mudanças externas na pasta do projeto: {ex.Message}");
        }
    }

    private void QueueChange(string? path, bool full = false)
    {
        var root = Root;
        if (root is null)
        {
            return;
        }

        if (path is not null && ScriptProject.IsExcludedPath(root, path))
        {
            return;
        }

        lock (_pendingLock)
        {
            if (path is not null)
            {
                _pendingChanges.Add(path);
            }

            _pendingFull |= full;
            _debounce ??= new Timer(_ => FlushChanges());
            _debounce.Change(350, Timeout.Infinite);
        }
    }

    private void FlushChanges()
    {
        string[] paths;
        bool full;
        lock (_pendingLock)
        {
            paths = [.. _pendingChanges];
            _pendingChanges.Clear();
            full = _pendingFull;
            _pendingFull = false;
        }

        var root = Root;
        if (root is null)
        {
            return;
        }

        var external = new List<string>();
        foreach (var path in paths)
        {
            if (IsRecentSelfWrite(path))
            {
                continue;
            }

            external.Add(path);
            try
            {
                _language.OnDiskChanged(path);
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("sincronizar documento alterado fora", ex);
            }
        }

        if (external.Count > 0 || full)
        {
            _rpc.Notify("project/changed", new ProjectChangedDto(external, full));
        }
    }

    private void MarkSelfWrite(string path) => _selfWrites[path] = DateTime.UtcNow;

    private bool IsRecentSelfWrite(string path)
    {
        if (!_selfWrites.TryGetValue(path, out var when))
        {
            return false;
        }

        if (DateTime.UtcNow - when < TimeSpan.FromSeconds(2))
        {
            return true;
        }

        _selfWrites.TryRemove(path, out _);
        return false;
    }

    // ------------------------------------------------------------------ util

    private string EnsureInside(string path)
    {
        var root = Root ?? throw new StudioException("Nenhum projeto aberto.");
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new StudioException("Caminho vazio.");
        }

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new StudioException($"Caminho inválido: {path}");
        }

        if (!PathUtil.IsInside(root, full))
        {
            if (Current?.Native is { } native && PathUtil.IsInside(native.Directory, full))
            {
                throw new StudioException(
                    $"{Path.GetFileName(full)} é do nativo \"{native.Info.Title}\": só leitura (atualiza com o ModBridge). "
                    + "Torne o projeto seu (\"Tornar este projeto seu…\") para editar.");
            }

            throw new StudioException($"O caminho está fora do projeto: {full}");
        }

        return full;
    }

    /// <summary>Caminho que pode ser LIDO: dentro do projeto ou, num projeto vinculado, dentro da pasta do nativo.</summary>
    private string EnsureReadable(string path)
    {
        if (Current?.Native is { } native && !string.IsNullOrWhiteSpace(path))
        {
            try
            {
                var full = Path.GetFullPath(path);
                if (PathUtil.IsInside(native.Directory, full))
                {
                    return full;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // cai no EnsureInside, que explica
            }
        }

        return EnsureInside(path);
    }

    /// <summary>
    /// O Studio vai gravar <paramref name="path"/> por fora do <see cref="WriteFile"/> (ex.: o manifesto pelas Opções ou pelo
    /// vínculo com um nativo): o watcher não trata como mudança externa.
    /// </summary>
    public void NotifySelfWrite(string path) => MarkSelfWrite(Path.GetFullPath(path));

    private bool IsManifest(string full) =>
        string.Equals(Path.GetFileName(full), ScriptProject.ManifestFileName, StringComparison.OrdinalIgnoreCase)
        && PathUtil.SamePath(Path.GetDirectoryName(full), Root);

    private static bool HasUtf8Bom(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> head = stackalloc byte[3];
            var read = stream.Read(head);
            return read == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Nome de pasta a partir do nome do projeto (sem caracteres inválidos).</summary>
    internal static string ToFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name.Trim())
        {
            sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '-' : ch);
        }

        var result = sb.ToString().Trim().TrimEnd('.');
        return result.Length == 0 ? "Projeto" : result;
    }

    public void Dispose()
    {
        Close();
        lock (_pendingLock)
        {
            _debounce?.Dispose();
            _debounce = null;
        }
    }
}
