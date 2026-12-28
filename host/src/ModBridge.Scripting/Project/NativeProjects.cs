namespace ModBridge.Scripting;

/// <summary>Seção <c>"native"</c> do manifesto de um nativo (projeto pronto que vem com o app).</summary>
/// <param name="Id">Id do nativo (o que vai em <c>"nativeRef"</c>; sem a seção <c>id</c> = nome da pasta).</param>
/// <param name="Title">Título na galeria (sem <c>title</c> = o nome do manifesto).</param>
/// <param name="Description">Descrição na galeria (sem <c>description</c> = a do manifesto).</param>
/// <param name="RequiresAi">Usa a IA local (<c>requiresAi</c> na seção ou na raiz do manifesto): só com a IA ativa.</param>
/// <param name="Version">Versão do nativo (acompanha o app; ex.: <c>0.3.6</c>).</param>
public sealed record NativeInfo(string Id, string Title, string Description, bool RequiresAi, string Version)
{
    /// <summary>Título por jogo (<c>"titles": { "skyrim": "Companheira com IA" }</c>), pelo id do jogo; vazio = só o <see cref="Title"/>.</summary>
    public IReadOnlyDictionary<string, string> Titles { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>O título no jogo <paramref name="game"/> (sem um próprio, ou sem jogo, o <see cref="Title"/>).</summary>
    public string TitleFor(string? game) =>
        !string.IsNullOrWhiteSpace(game) && Titles.TryGetValue(game.Trim(), out var title) ? title : Title;
}

/// <summary>Um nativo encontrado na pasta de nativos (<c>&lt;app&gt;/nativos/&lt;id&gt;</c>).</summary>
/// <param name="Info">A seção <c>"native"</c>.</param>
/// <param name="Directory">Pasta do nativo (absoluta; só leitura para os projetos vinculados).</param>
/// <param name="Name">Nome do projeto (manifesto do nativo).</param>
/// <param name="FileCount">Arquivos <c>.cs</c> do nativo.</param>
/// <param name="Options">Opções sem código declaradas (<c>"options"</c>).</param>
public sealed record NativeProject(NativeInfo Info, string Directory, string Name, int FileCount, IReadOnlyList<ProjectOption> Options);

/// <summary><c>"nativeOrigin"</c>: de qual nativo (e versão) um projeto foi copiado ao ser "tornado seu".</summary>
public sealed record NativeOrigin(string Id, string Version);

/// <summary>Resultado de <see cref="NativeProjects.Fork"/>.</summary>
/// <param name="Id">Id do nativo de origem.</param>
/// <param name="Version">Versão do nativo copiada.</param>
/// <param name="NativeDirectory">Pasta do nativo (de onde os arquivos vieram).</param>
/// <param name="Copied">Arquivos copiados (relativos, com <c>/</c>).</param>
/// <param name="Skipped">Arquivos que já existiam no projeto e ficaram como estavam (relativos, com <c>/</c>).</param>
/// <param name="StateCopied">O estado/memória do vinculado (<c>&lt;dados&gt;/nativos/&lt;id&gt;/.state</c>) foi copiado para o
/// <c>.state</c> do projeto.</param>
public sealed record NativeForkResult(
    string Id,
    string Version,
    string NativeDirectory,
    IReadOnlyList<string> Copied,
    IReadOnlyList<string> Skipped,
    bool StateCopied);

/// <summary>
/// Nativos: projetos prontos mantidos com o app (<c>host/nativos/&lt;id&gt;</c> no repositório, <c>&lt;saída&gt;/nativos</c> no
/// build e dentro do <c>ModBridge.exe</c>). Um projeto VAZIO pode USAR um nativo (<c>"nativeRef": "&lt;id&gt;"</c> no manifesto):
/// o <see cref="ProjectHost"/> compila os arquivos do nativo (pasta do app, só leitura, atualiza com o app) e o estado fica
/// em <c>&lt;dados&gt;/nativos/&lt;id&gt;/.state</c>. "Tornar seu" (<see cref="Fork"/>) copia os arquivos e o estado para o
/// projeto e troca <c>"nativeRef"</c> por <c>"nativeOrigin"</c>.
/// </summary>
public static class NativeProjects
{
    /// <summary>Nome da pasta dos nativos (no app) e da pasta de dados dos vinculados (em <c>MODBRIDGE_HOME</c>).</summary>
    public const string FolderName = "nativos";

    /// <summary>Seção do manifesto que marca um nativo.</summary>
    public const string NativeSection = "native";

    /// <summary>Propriedade do manifesto do projeto vinculado: o id do nativo usado.</summary>
    public const string NativeRefProperty = "nativeRef";

    /// <summary>Propriedade do manifesto de um projeto tornado seu: <c>{ "id", "version" }</c> do nativo de origem.</summary>
    public const string NativeOriginProperty = "nativeOrigin";

    /// <summary>Variável de ambiente que troca a pasta dos nativos (desenvolvimento, host de linha de comando, testes).</summary>
    public const string DirectoryEnvironmentVariable = "MODBRIDGE_NATIVES";

    /// <summary>Variável de ambiente da pasta de dados do ModBridge (a mesma do <c>ModBridgeHome</c> e do bridge).</summary>
    public const string HomeEnvironmentVariable = "MODBRIDGE_HOME";

    /// <summary>Pasta do estado de cada vinculado dentro de <c>&lt;dados&gt;/nativos/&lt;id&gt;</c>.</summary>
    public const string StateFolderName = ".state";

    /// <summary>Pasta dos nativos do app: <c>MODBRIDGE_NATIVES</c>, senão <c>&lt;AppContext.BaseDirectory&gt;/nativos</c>.</summary>
    public static string DefaultDirectory
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable(DirectoryEnvironmentVariable);
            return string.IsNullOrWhiteSpace(custom)
                ? Path.Combine(AppContext.BaseDirectory, FolderName)
                : Path.GetFullPath(custom.Trim());
        }
    }

    /// <summary>
    /// Pasta de dados dos projetos vinculados (por usuário, sobrevive às atualizações do app):
    /// <c>&lt;MODBRIDGE_HOME ou %LOCALAPPDATA%\ModBridge&gt;/nativos</c> — a mesma regra do <c>ModBridgeHome</c> (inclusive o
    /// modo portátil, que define <c>MODBRIDGE_HOME</c> no processo).
    /// </summary>
    public static string DefaultDataDirectory
    {
        get
        {
            var home = Environment.GetEnvironmentVariable(HomeEnvironmentVariable);
            var root = string.IsNullOrWhiteSpace(home)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModBridge")
                : Path.GetFullPath(home.Trim());
            return Path.Combine(root, FolderName);
        }
    }

    /// <summary>Id válido: letras/números ASCII, <c>-</c>, <c>_</c> ou <c>.</c>, até 64 caracteres, sem começar com ponto.</summary>
    public static bool IsValidId(string? id) =>
        !string.IsNullOrWhiteSpace(id)
        && id.Length <= 64
        && id[0] != '.'
        && !id.Contains("..", StringComparison.Ordinal)
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    /// <summary>
    /// Os nativos da pasta (<paramref name="root"/>; nulo = <see cref="DefaultDirectory"/>): subpastas com
    /// <c>modbridge.project.json</c> que tenham a seção <c>"native"</c>, por título. Pasta ausente = lista vazia.
    /// </summary>
    public static IReadOnlyList<NativeProject> List(string? root = null) =>
        Scan(root).Select(r => r.Project).ToList();

    /// <summary>O nativo <paramref name="id"/> (sem diferença de maiúsculas), ou nulo.</summary>
    public static NativeProject? Find(string id, string? root = null) => Resolve(id, root)?.Project;

    /// <summary>Pasta do estado de um vinculado: <c>&lt;dados&gt;/nativos/&lt;id&gt;/.state</c>.</summary>
    /// <param name="id">Id do nativo.</param>
    /// <param name="dataRoot">Pasta de dados dos vinculados (nulo = <see cref="DefaultDataDirectory"/>).</param>
    public static string StateDirectoryFor(string id, string? dataRoot = null)
    {
        if (!IsValidId(id))
        {
            throw new ArgumentException($"Id de nativo inválido: \"{id}\".", nameof(id));
        }

        var root = string.IsNullOrWhiteSpace(dataRoot) ? DefaultDataDirectory : Path.GetFullPath(dataRoot);
        return Path.Combine(root, id.ToLowerInvariant(), StateFolderName);
    }

    /// <summary>O projeto está vazio (sem <c>.cs</c> próprios e sem usar um nativo)? Só esses podem usar um nativo.</summary>
    public static bool IsEmpty(ScriptProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return !project.IsLinked && project.GetOwnSourceFiles().Count == 0;
    }

    /// <summary>
    /// Faz o projeto USAR o nativo <paramref name="id"/>: grava <c>"nativeRef"</c> no manifesto e relê (o código passa a ser o
    /// do nativo, o estado o de <see cref="StateDirectoryFor"/>). Só para projeto sem <c>.cs</c> próprios (um já vinculado pode
    /// trocar de nativo). Procura o nativo em <see cref="ScriptProject.NativesDirectory"/>.
    /// </summary>
    /// <exception cref="ArgumentException">Id inválido.</exception>
    /// <exception cref="InvalidOperationException">Nativo não encontrado ou o projeto já tem código.</exception>
    /// <exception cref="IOException">Não deu para gravar o manifesto.</exception>
    public static NativeProject Link(ScriptProject project, string id)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!IsValidId(id))
        {
            throw new ArgumentException($"Id de nativo inválido: \"{id}\".", nameof(id));
        }

        var resolved = Resolve(id, project.NativesDirectory)
            ?? throw new InvalidOperationException($"Nativo não encontrado: \"{id}\" (pasta {project.NativesDirectory ?? DefaultDirectory}).");
        var own = project.GetOwnSourceFiles();
        if (own.Count > 0)
        {
            throw new InvalidOperationException(
                $"O projeto já tem código ({own.Count} arquivo(s) .cs): só um projeto vazio pode usar um nativo. "
                + $"Crie um projeto novo (vazio) para usar \"{resolved.Project.Info.Title}\".");
        }

        project.SetNativeRef(resolved.Project.Info.Id);
        return resolved.Project;
    }

    /// <summary>Deixa de usar o nativo: tira <c>"nativeRef"</c> (o projeto volta a ser vazio; o estado do vinculado fica nos dados).</summary>
    /// <exception cref="IOException">Não deu para gravar o manifesto.</exception>
    public static void Unlink(ScriptProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.IsLinked)
        {
            project.SetNativeRef(null);
        }
    }

    /// <summary>
    /// "Tornar este projeto seu": copia o estado do vinculado (<c>&lt;dados&gt;/nativos/&lt;id&gt;/.state</c>) para
    /// <c>&lt;projeto&gt;/.state</c>, os arquivos e subpastas do nativo para o projeto (sem sobrescrever os que já existem; o
    /// manifesto do nativo não é copiado: <c>tickMs</c>, as seções <c>ai</c>/<c>memory</c> e as propriedades que o projeto não
    /// tem — <c>options</c>, <c>requiresAi</c>... — passam para o manifesto do projeto) e troca <c>"nativeRef"</c> por
    /// <c>"nativeOrigin": {"id", "version"}</c>. Depois disso o projeto é um projeto comum, editável, que não atualiza mais
    /// com o app. Pare a execução do projeto antes (o estado em uso pode estar aberto).
    /// </summary>
    /// <exception cref="InvalidOperationException">O projeto não usa um nativo, ou o nativo não foi encontrado.</exception>
    /// <exception cref="IOException">Falha ao copiar (nada é trocado no manifesto; repetir completa a cópia).</exception>
    /// <exception cref="UnauthorizedAccessException">Sem permissão na pasta do projeto.</exception>
    public static NativeForkResult Fork(ScriptProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var id = project.NativeRef
                 ?? throw new InvalidOperationException("O projeto não usa um nativo (não há \"nativeRef\" no manifesto).");
        var native = project.Native
                     ?? throw new InvalidOperationException(project.NativeError ?? $"Nativo não encontrado: \"{id}\".");

        // Estado primeiro (é o que pode estar travado por um store aberto): se falhar, nada mudou no projeto.
        var stateCopied = CopyState(project.StateDirectory, Path.Combine(project.Directory, StateFolderName));

        var copied = new List<string>();
        var skipped = new List<string>();
        CopyTree(native.Directory, project.Directory, native.Directory, copied, skipped);
        project.DetachFromNative(new NativeOrigin(native.Info.Id, native.Info.Version));
        NativeUpdate.SaveBase(project.Directory, native.Directory);
        return new NativeForkResult(native.Info.Id, native.Info.Version, native.Directory, copied, skipped, stateCopied);
    }

    /// <summary>O nativo <paramref name="id"/> lido do disco (pasta <c>&lt;raiz&gt;/&lt;id&gt;</c> primeiro; senão procura pela seção).</summary>
    internal static ScriptProject.ResolvedNative? Resolve(string id, string? root)
    {
        if (!IsValidId(id))
        {
            return null;
        }

        var dir = string.IsNullOrWhiteSpace(root) ? DefaultDirectory : Path.GetFullPath(root);
        if (!System.IO.Directory.Exists(dir))
        {
            return null;
        }

        var direct = Path.Combine(dir, id);
        if (System.IO.Directory.Exists(direct)
            && ScriptProject.ReadNative(direct, out _) is { } match
            && string.Equals(match.Project.Info.Id, id, StringComparison.OrdinalIgnoreCase))
        {
            return match;
        }

        return Scan(dir).FirstOrDefault(r => string.Equals(r.Project.Info.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private static List<ScriptProject.ResolvedNative> Scan(string? root)
    {
        var result = new List<ScriptProject.ResolvedNative>();
        var dir = string.IsNullOrWhiteSpace(root) ? DefaultDirectory : Path.GetFullPath(root);
        List<string> children;
        try
        {
            if (!System.IO.Directory.Exists(dir))
            {
                return result;
            }

            children = System.IO.Directory.EnumerateDirectories(dir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return result;
        }

        foreach (var child in children)
        {
            if (ScriptProject.ReadNative(child, out _) is { } native
                && !result.Any(r => string.Equals(r.Project.Info.Id, native.Project.Info.Id, StringComparison.OrdinalIgnoreCase)))
            {
                result.Add(native);
            }
        }

        result.Sort((a, b) => string.Compare(a.Project.Info.Title, b.Project.Info.Title, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    private static void CopyTree(string source, string target, string root, List<string> copied, List<string> skipped)
    {
        System.IO.Directory.CreateDirectory(target);
        var atRoot = string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)),
            StringComparison.OrdinalIgnoreCase);
        foreach (var file in System.IO.Directory.EnumerateFiles(source))
        {
            var name = Path.GetFileName(file);
            if (atRoot && string.Equals(name, ScriptProject.ManifestFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue; // o manifesto do nativo é mesclado no do projeto (DetachFromNative), não copiado
            }

            var relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            var destination = Path.Combine(target, name);
            if (File.Exists(destination))
            {
                skipped.Add(relative);
                continue;
            }

            File.Copy(file, destination, overwrite: false);
            copied.Add(relative);
        }

        foreach (var dir in System.IO.Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(dir);
            if (ScriptProject.ExcludedDirectoryNames.Contains(name, StringComparer.OrdinalIgnoreCase)
                || name is ".git" or ".vs" or ".vscode" or ".idea")
            {
                continue;
            }

            CopyTree(dir, Path.Combine(target, name), root, copied, skipped);
        }
    }

    /// <summary>Copia (sobrescrevendo) o estado do vinculado para o projeto. Falso se não havia estado.</summary>
    private static bool CopyState(string source, string target)
    {
        if (!System.IO.Directory.Exists(source)
            || string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)),
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var any = false;
        foreach (var file in System.IO.Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
            any = true;
        }

        return any;
    }
}
