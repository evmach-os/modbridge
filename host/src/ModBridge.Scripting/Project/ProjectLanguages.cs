namespace ModBridge.Scripting;

/// <summary>Linguagens de um projeto (campo <c>"language"</c> do manifesto). Um projeto usa uma só.</summary>
public static class ProjectLanguages
{
    /// <summary>C# (o padrão).</summary>
    public const string CSharp = "csharp";

    /// <summary>Lua 5.4.</summary>
    public const string Lua = "lua";

    /// <summary>TypeScript e JavaScript, que podem se misturar no mesmo projeto.</summary>
    public const string TypeScript = "typescript";

    private static readonly string[] s_csharp = [".cs"];
    private static readonly string[] s_lua = [".lua"];
    private static readonly string[] s_typescript = [".ts", ".js"];

    /// <summary>Todas.</summary>
    public static IReadOnlyList<string> All { get; } = [CSharp, Lua, TypeScript];

    /// <summary>Extensões de código de uma linguagem.</summary>
    public static IReadOnlyList<string> Extensions(string language) => language switch
    {
        Lua => s_lua,
        TypeScript => s_typescript,
        _ => s_csharp,
    };

    /// <summary>Extensão dos arquivos novos.</summary>
    public static string DefaultExtension(string language) => Extensions(language)[0];

    /// <summary>Nome para mostrar.</summary>
    public static string DisplayName(string language) => language switch
    {
        Lua => "Lua",
        TypeScript => "TypeScript",
        _ => "C#",
    };

    /// <summary>Nome da linguagem como o manifesto a escreve; nulo se vazio ou desconhecido.</summary>
    public static string? Normalize(string? language) => language?.Trim().ToLowerInvariant() switch
    {
        "csharp" or "c#" or "cs" => CSharp,
        "lua" => Lua,
        "typescript" or "javascript" or "ts" or "js" => TypeScript,
        _ => null,
    };

    /// <summary>Linguagem de um arquivo de código; nulo se não for código de projeto (<c>.d.ts</c> só descreve tipos).</summary>
    public static string? OfFile(string path) =>
        path.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase)
            ? null
            : Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".cs" => CSharp,
                ".lua" => Lua,
                ".ts" or ".js" => TypeScript,
                _ => null,
            };

    internal static bool IsSource(string path, IReadOnlyList<string> extensions) =>
        OfFile(path) is not null && extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Linguagem pelos arquivos da pasta (sem nenhum: C#).</summary>
    internal static string Infer(string directory) => FirstFiles(directory).Select(f => f.Key).FirstOrDefault() ?? CSharp;

    /// <summary>Um arquivo de cada linguagem encontrada.</summary>
    internal static IReadOnlyList<KeyValuePair<string, string>> FirstFiles(string directory)
    {
        var files = ScriptProject.EnumerateSourceFiles(directory, [.. s_csharp, .. s_lua, .. s_typescript]);
        return All.Select(l => KeyValuePair.Create(l, files.FirstOrDefault(f => OfFile(f) == l)!)).Where(p => p.Value is not null).ToList();
    }

    /// <summary>Por que a linguagem do projeto não serve (nulo = serve).</summary>
    internal static string? Problem(ScriptProject project)
    {
        var declared = project.Manifest.Language;
        if (!string.IsNullOrWhiteSpace(declared) && Normalize(declared) is null)
        {
            return $"linguagem desconhecida no manifesto: \"{declared}\". Use {string.Join(", ", All.Select(l => $"\"{l}\""))}.";
        }

        var found = FirstFiles(project.SourceDirectory);
        var other = found.FirstOrDefault(f => f.Key != project.Language);
        if (other.Value is null)
        {
            return null;
        }

        var mine = found.FirstOrDefault(f => f.Key == project.Language);
        var name = Path.GetRelativePath(project.SourceDirectory, other.Value);
        return mine.Value is null
            ? $"o projeto é em {DisplayName(project.Language)}, mas {name} é {DisplayName(other.Key)}."
            : $"um projeto usa uma linguagem só: {Path.GetRelativePath(project.SourceDirectory, mine.Value)} é {DisplayName(mine.Key)} e {name} é {DisplayName(other.Key)}.";
    }
}
