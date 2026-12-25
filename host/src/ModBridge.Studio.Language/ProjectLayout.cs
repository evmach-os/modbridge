namespace ModBridge.Studio.Language;

/// <summary>
/// Regras de estrutura do projeto (STUDIO-CONTRACTS §1): quais <c>.cs</c> entram na compilação e em que pasta-padrão
/// (grupo) cada arquivo está (usado pelas validações MB0001/MB0003/MB0007).
/// </summary>
internal static class ProjectLayout
{
    /// <summary>Pastas ignoradas em qualquer nível do projeto.</summary>
    private static readonly string[] s_excludedDirectories = ["bin", "obj", ".state", ".studio"];

    /// <summary>Pasta das ações de evento.</summary>
    public const string EventsFolder = "Eventos";

    /// <summary>Pasta das ações.</summary>
    public const string ActionsFolder = "Acoes";

    /// <summary>Subpasta das ações síncronas.</summary>
    public const string SyncActionsFolder = "Sincronas";

    /// <summary>Subpasta das ações assíncronas.</summary>
    public const string AsyncActionsFolder = "Assincronas";

    /// <summary>Pasta dos cérebros de IA (<c>[Brain] : Brain&lt;T&gt;</c>).</summary>
    public const string BrainsFolder = "Cerebros";

    /// <summary>Grupo (tipo de pasta-padrão, <c>ProjectFolder.Kind</c>) dos cérebros.</summary>
    public const string BrainsGroup = "brains";

    /// <summary>Pasta dos reflexos (<c>[Reflex]</c>, o cérebro reativo).</summary>
    public const string ReflexesFolder = "Reflexos";

    /// <summary>Grupo (tipo de pasta-padrão) dos reflexos.</summary>
    public const string ReflexesGroup = "reflexes";

    /// <summary>Pasta das receitas de planos em JSON (<c>Planos/*.json</c>; não são compiladas).</summary>
    public const string PlansFolder = "Planos";

    /// <summary>Grupo (tipo de pasta-padrão) das receitas de planos.</summary>
    public const string PlansGroup = "plans";

    /// <summary>Normaliza um caminho (absoluto, separadores do sistema).</summary>
    public static string NormalizePath(string path) => Path.GetFullPath(path);

    /// <summary>Lista os <c>.cs</c> do projeto (recursivo, exceto <c>bin/</c>, <c>obj/</c>, <c>.state/</c>, <c>.studio/</c>).</summary>
    public static IReadOnlyList<string> EnumerateSourceFiles(string projectRoot)
    {
        var result = new List<string>();
        if (!Directory.Exists(projectRoot))
        {
            return result;
        }

        var pending = new Stack<string>();
        pending.Push(projectRoot);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.cs"))
                {
                    result.Add(NormalizePath(file));
                }

                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    if (!IsExcludedDirectoryName(Path.GetFileName(sub)))
                    {
                        pending.Push(sub);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Pasta inacessível: segue com o resto.
            }
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    /// <summary>
    /// O arquivo entra no projeto? Precisa ser <c>.cs</c>; com projeto aberto, precisa estar dentro da raiz e fora das
    /// pastas ignoradas. Sem projeto aberto, qualquer <c>.cs</c> vale (modo avulso).
    /// </summary>
    public static bool IsProjectSourceFile(string? projectRoot, string fullPath)
    {
        if (!fullPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (projectRoot is null)
        {
            return true;
        }

        var segments = GetRelativeDirectorySegments(projectRoot, fullPath);
        return segments is not null && !segments.Any(IsExcludedDirectoryName);
    }

    /// <summary>
    /// Pastas (relativas à raiz do projeto) do diretório do arquivo, ou nulo se o arquivo está fora do projeto.
    /// Ex.: <c>Eventos/entity.died/X.cs</c> → <c>["Eventos", "entity.died"]</c>.
    /// </summary>
    public static string[]? GetRelativeDirectorySegments(string? projectRoot, string? fullPath)
    {
        if (projectRoot is null || string.IsNullOrEmpty(fullPath))
        {
            return null;
        }

        var directory = Path.GetDirectoryName(fullPath);
        if (directory is null)
        {
            return null;
        }

        var relative = Path.GetRelativePath(projectRoot, directory);
        if (relative == ".")
        {
            return [];
        }

        if (Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            return null;
        }

        return relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>
    /// Tipo de evento da pasta (<c>Eventos/&lt;tipo&gt;/...</c>) ou nulo. A palavra <c>todos</c> na pasta
    /// é o curinga (<c>*</c> não é permitido em nomes de pasta no Windows):
    /// <c>Eventos/entity.todos/</c> → <c>entity.*</c>, <c>Eventos/todos/</c> → <c>*</c>.
    /// </summary>
    public static string? GetEventFolder(string[]? segments) =>
        segments is { Length: >= 2 } && Is(segments[0], EventsFolder) ? EventTypeFromFolder(segments[1]) : null;

    /// <summary>Converte o nome da pasta de evento no tipo de evento (STUDIO-CONTRACTS §1).</summary>
    /// <remarks>Usa o mesmo mapeamento do runtime (<c>todos</c> ↔ <c>*</c>).</remarks>
    public static string EventTypeFromFolder(string folderName) =>
        ModBridge.Scripting.ScriptProject.EventTypeFromFolder(folderName);

    /// <summary>Arquivo em <c>Acoes/Sincronas/</c> (ou subpasta)?</summary>
    public static bool IsInSyncActionsFolder(string[]? segments) =>
        segments is { Length: >= 2 } && Is(segments[0], ActionsFolder) && Is(segments[1], SyncActionsFolder);

    /// <summary>Arquivo em <c>Acoes/Assincronas/</c> (ou subpasta)?</summary>
    public static bool IsInAsyncActionsFolder(string[]? segments) =>
        segments is { Length: >= 2 } && Is(segments[0], ActionsFolder) && Is(segments[1], AsyncActionsFolder);

    /// <summary>Arquivo em <c>Cerebros/</c> (ou subpasta)?</summary>
    public static bool IsInBrainsFolder(string[]? segments) =>
        segments is { Length: >= 1 } && Is(segments[0], BrainsFolder);

    /// <summary>Arquivo em <c>Reflexos/</c> (ou subpasta)?</summary>
    public static bool IsInReflexesFolder(string[]? segments) =>
        segments is { Length: >= 1 } && Is(segments[0], ReflexesFolder);

    /// <summary>
    /// Grupo do arquivo: o <c>Kind</c> da pasta-padrão (<see cref="ModBridge.Scripting.ScriptProject.StandardFolders"/>)
    /// mais específica que contém o arquivo — <c>main</c>, <c>events</c>, <c>sync-actions</c>, <c>async-actions</c>,
    /// <c>brains</c>, <c>reflexes</c>, <c>plans</c>, <c>connections</c>, <c>shared</c> — ou nulo (raiz, outra pasta ou fora do projeto).
    /// </summary>
    public static string? GetGroup(string[]? segments)
    {
        if (segments is null || segments.Length == 0)
        {
            return null;
        }

        string? best = null;
        var bestLength = 0;
        foreach (var folder in ModBridge.Scripting.ScriptProject.StandardFolders)
        {
            var parts = folder.RelativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= bestLength || parts.Length > segments.Length)
            {
                continue;
            }

            var match = true;
            for (var i = 0; i < parts.Length; i++)
            {
                if (!Is(parts[i], segments[i]))
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                best = folder.Kind;
                bestLength = parts.Length;
            }
        }

        return best;
    }

    private static bool IsExcludedDirectoryName(string name) =>
        s_excludedDirectories.Any(d => Is(d, name));

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
