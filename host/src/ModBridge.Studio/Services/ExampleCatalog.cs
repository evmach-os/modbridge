using System.IO;
using System.Text;
using System.Text.Json;
using ModBridge.Scripting;

namespace ModBridge.Studio.Services;

/// <summary>Um exemplo da galeria: uma pasta com <c>modbridge.project.json</c>.</summary>
/// <param name="Id"><c>"&lt;grupo&gt;/&lt;pasta&gt;"</c> (só a pasta no layout antigo, com o projeto solto na raiz).</param>
/// <param name="Group">Categoria (pasta de cima: <c>geral</c>, <c>minecraft</c>, <c>ia</c>...; <c>geral</c> no layout antigo).</param>
/// <param name="Folder">Nome da pasta do exemplo (ex.: <c>06-MemoriaDoParceiroIA</c>).</param>
/// <param name="Directory">Caminho absoluto da pasta.</param>
/// <param name="Name">Nome do projeto (manifesto).</param>
/// <param name="Description">Descrição do manifesto.</param>
/// <param name="Summary">Resumo tirado do <c>LEIAME.md</c>.</param>
/// <param name="FileCount">Quantidade de arquivos <c>.cs</c> do exemplo.</param>
/// <param name="Number">Número no início da pasta (<c>06-...</c> → 6); nulo sem número.</param>
/// <param name="RequiresAi">Usa a IA local: categoria <c>ia</c> ou <c>"requiresAi": true</c> no manifesto.</param>
/// <param name="Games">Jogos em que funciona: o do grupo, ou <c>"games"</c> do manifesto; vazio = qualquer jogo.</param>
/// <param name="Language"><c>csharp</c> | <c>lua</c> | <c>typescript</c> (<see cref="ProjectLanguages"/>).</param>
internal sealed record ExampleProject(
    string Id,
    string Group,
    string Folder,
    string Directory,
    string Name,
    string Description,
    string Summary,
    int FileCount,
    int? Number,
    bool RequiresAi,
    IReadOnlyList<string> Games,
    string Language);

/// <summary>Uma versão de um cartão da galeria (ex.: "sem IA" / "com IA").</summary>
internal sealed record ExampleVersion(ExampleProject Project, string Label);

/// <summary>
/// Um cartão da galeria: as versões do mesmo exemplo (mesmo número na mesma categoria, ex.:
/// <c>minecraft/06-MemoriaDoParceiro</c> e <c>minecraft/06-MemoriaDoParceiroIA</c>). A primeira é a padrão (as sem IA
/// vêm antes). O nível sai do número, igual para todas. As versões em Lua e TypeScript (<c>linguagens/01-OlaMundo-Lua</c>) entram
/// no cartão do exemplo em C# com o mesmo nome de pasta (<c>geral/01-OlaMundo</c>).
/// </summary>
internal sealed record ExampleCard(string Group, string GroupName, int GroupOrder, string Level, IReadOnlyList<ExampleVersion> Versions)
{
    /// <summary>Versão padrão do cartão (a primeira).</summary>
    public ExampleVersion Default => Versions[0];

    /// <summary>Jogos em que alguma das versões funciona; vazio = qualquer jogo.</summary>
    public IReadOnlyList<string> Games => Versions.Any(v => v.Project.Games.Count == 0)
        ? []
        : Versions.SelectMany(v => v.Project.Games).Distinct(StringComparer.Ordinal).ToList();
}

/// <summary>
/// Leitura da pasta de exemplos (<c>&lt;saída&gt;/examples</c>, cópia de <c>host/examples</c>): descreve cada exemplo
/// (manifesto, resumo do LEIAME, nível, se usa IA) e junta as versões do mesmo exemplo num cartão. Sem dependência do
/// WPF (os testes do Studio compilam este arquivo).
/// </summary>
internal static class ExampleCatalog
{
    /// <summary>Categoria dos exemplos de IA local (todos exigem a IA ativa).</summary>
    public const string AiGroup = "ia";

    /// <summary>Pasta das versões em Lua e TypeScript. Não é uma categoria da galeria: cada uma entra no cartão do exemplo dela.</summary>
    public const string LanguagesGroup = "linguagens";

    private static readonly string[] s_languages = [ProjectLanguages.CSharp, ProjectLanguages.Lua, ProjectLanguages.TypeScript];

    /// <summary>Rótulo da versão que usa a IA local.</summary>
    public const string WithAiLabel = "com IA";

    /// <summary>Rótulo da versão que não usa a IA local.</summary>
    public const string WithoutAiLabel = "sem IA";

    private const string RequiresAiProperty = "requiresAi";
    private const string GamesProperty = "games";

    private static readonly JsonDocumentOptions s_manifestRead = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>Cartões da galeria, na ordem de exibição (categoria, depois número/pasta).</summary>
    public static IReadOnlyList<ExampleCard> Load(string root) => Group(Scan(root));

    /// <summary>
    /// Exemplos em <c>&lt;raiz&gt;/&lt;grupo&gt;/&lt;exemplo&gt;</c> (grupos: <c>geral</c>, <c>midia</c>, <c>ia</c> e um por jogo,
    /// ex.: <c>minecraft</c>, <c>vrchat</c>); projetos soltos na raiz (layout antigo) entram no grupo <c>geral</c>, com id =
    /// nome da pasta. Pasta inexistente ou ilegível = lista vazia.
    /// </summary>
    public static IReadOnlyList<ExampleProject> Scan(string root)
    {
        var result = new List<ExampleProject>();
        if (string.IsNullOrWhiteSpace(root) || !System.IO.Directory.Exists(root))
        {
            return result;
        }

        var fullRoot = Path.GetFullPath(root);
        List<string> top;
        try
        {
            top = System.IO.Directory.EnumerateDirectories(fullRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return result;
        }

        foreach (var dir in top)
        {
            var folder = Path.GetFileName(dir);
            if (ScriptProject.IsProject(dir))
            {
                result.Add(Describe(dir, folder, "geral"));
                continue;
            }

            List<string> children;
            try
            {
                children = System.IO.Directory.EnumerateDirectories(dir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var child in children.Where(ScriptProject.IsProject))
            {
                result.Add(Describe(child, folder + "/" + Path.GetFileName(child), folder));
            }
        }

        return result;
    }

    /// <summary>
    /// Junta as versões: mesmo número no início da pasta, na mesma categoria (exemplos sem número ficam sozinhos).
    /// C# primeiro e, em cada linguagem, a versão sem IA antes; rótulos "sem IA" / "com IA" (ou o nome da pasta sem o número, se
    /// repetirem na mesma linguagem).
    /// </summary>
    public static IReadOnlyList<ExampleCard> Group(IEnumerable<ExampleProject> projects)
    {
        var cards = new List<ExampleCard>();
        var all = projects.ToList();
        var originals = all.Where(p => !InLanguagesGroup(p) && IsSharedGroup(p.Group)).ToLookup(FolderTitle, StringComparer.OrdinalIgnoreCase);
        foreach (var bucket in all.GroupBy(p => VersionKey(InLanguagesGroup(p) ? originals[FolderTitle(p)].FirstOrDefault() ?? p : p), StringComparer.OrdinalIgnoreCase))
        {
            var versions = Label(bucket
                .OrderBy(p => Array.IndexOf(s_languages, p.Language))
                .ThenBy(p => p.RequiresAi)
                .ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .ToList());
            var main = versions[0].Project;
            var group = InLanguagesGroup(main) ? "geral" : main.Group;
            var (groupName, order) = GroupInfo(group);
            cards.Add(new ExampleCard(group, groupName, order, LevelOf(group, main.Folder, main.Summary), versions));
        }

        return cards
            .OrderBy(c => c.GroupOrder)
            .ThenBy(c => c.Group, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Default.Project.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>O exemplo da pasta <paramref name="directory"/> (categoria <paramref name="group"/>) usa a IA local?</summary>
    public static bool RequiresAi(string group, string directory) =>
        IsAiGroup(group) || ReadRequiresAi(directory);

    /// <summary>A categoria é a dos exemplos de IA local (<c>ia</c>)?</summary>
    public static bool IsAiGroup(string? group) => string.Equals(group, AiGroup, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>"requiresAi": true</c> no manifesto da pasta (manifesto ausente ou inválido = falso).</summary>
    public static bool ReadRequiresAi(string directory) =>
        ReadManifest(directory, RequiresAiProperty, value => value.ValueKind == JsonValueKind.True, false);

    /// <summary>
    /// Jogos em que o exemplo funciona: numa categoria de jogo, o próprio jogo; nas outras, <c>"games"</c> do manifesto
    /// (ids em minúsculas). Vazio = qualquer jogo.
    /// </summary>
    public static IReadOnlyList<string> GamesOf(string group, string directory) =>
        IsSharedGroup(group)
            ? ReadManifest<IReadOnlyList<string>>(directory, GamesProperty, ReadGames, [])
            : [group.ToLowerInvariant()];

    /// <summary>A categoria não é de um jogo (<c>geral</c>, <c>linguagens</c>, <c>midia</c>, <c>ia</c>)?</summary>
    public static bool IsSharedGroup(string group) => group.ToLowerInvariant() is "geral" or LanguagesGroup or "midia" or AiGroup;

    private static bool InLanguagesGroup(ExampleProject project) => string.Equals(project.Group, LanguagesGroup, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string> ReadGames(JsonElement value) =>
        value.ValueKind != JsonValueKind.Array
            ? []
            : value.EnumerateArray()
                .Where(g => g.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(g.GetString()))
                .Select(g => g.GetString()!.Trim().ToLowerInvariant())
                .Distinct(StringComparer.Ordinal)
                .ToList();

    /// <summary>Uma chave do manifesto da pasta; <paramref name="missing"/> se ela ou o manifesto faltar ou for inválido.</summary>
    private static T ReadManifest<T>(string directory, string key, Func<JsonElement, T> read, T missing)
    {
        try
        {
            var path = Path.Combine(directory, ScriptProject.ManifestFileName);
            if (!File.Exists(path))
            {
                return missing;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(path), s_manifestRead);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return missing;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase))
                {
                    return read(property.Value);
                }
            }

            return missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return missing;
        }
    }

    /// <summary>Número no início da pasta (<c>06-Memoria</c> → 6); nulo sem número.</summary>
    public static int? LeadingNumber(string folder)
    {
        var digits = new string((folder ?? string.Empty).TakeWhile(char.IsAsciiDigit).ToArray());
        return digits.Length > 0 && int.TryParse(digits, out var number) ? number : null;
    }

    /// <summary>Nome e ordem de exibição de uma categoria.</summary>
    public static (string Name, int Order) GroupInfo(string group) => group.ToLowerInvariant() switch
    {
        "geral" => ("Geral", 0),
        "minecraft" => ("Minecraft", 10),
        "skyrim" => ("Skyrim", 15),
        "vrchat" => ("VRChat", 20),
        "bg3" => ("Baldur's Gate 3", 30),
        "witcher3" => ("The Witcher 3", 40),
        "cyberpunk" => ("Cyberpunk 2077", 50),
        "darksouls3" => ("Dark Souls III", 60),
        "re4-2005" => ("Resident Evil 4 (2005)", 65),
        "re4" => ("Resident Evil 4 (remake)", 66),
        "midia" => ("Mídia (prints e clipes)", 90),
        AiGroup => ("IA local", 95),
        _ => (group, 80),
    };

    /// <summary>
    /// Nível pelo número no início da pasta: em <c>geral</c>, 01–05 simples e 06+ complexos; nos grupos de jogo,
    /// 01–03 simples e 04+ complexos (também em <c>ia</c>); <c>midia</c> são ferramentas (simples). Sem número, procura
    /// "complexo" no resumo.
    /// </summary>
    public static string LevelOf(string group, string folder, string summary)
    {
        if (string.Equals(group, "midia", StringComparison.OrdinalIgnoreCase))
        {
            return "simples";
        }

        if (LeadingNumber(folder) is { } number)
        {
            var firstComplex = string.Equals(group, "geral", StringComparison.OrdinalIgnoreCase) ? 6 : 4;
            return number >= firstComplex ? "complexo" : "simples";
        }

        return summary.Contains("complex", StringComparison.OrdinalIgnoreCase) ? "complexo" : "simples";
    }

    /// <summary>Descreve o exemplo da pasta (manifesto, resumo do LEIAME, arquivos .cs, número, IA).</summary>
    public static ExampleProject Describe(string dir, string id, string group)
    {
        var folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(dir));
        var name = folder;
        var description = string.Empty;
        var language = ProjectLanguages.CSharp;
        try
        {
            var project = ScriptProject.Load(dir);
            var manifest = project.Manifest;
            language = project.Language;
            name = string.IsNullOrWhiteSpace(manifest.Name) ? folder : manifest.Name;
            description = manifest.Description ?? string.Empty;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
        }

        var fileCount = 0;
        try
        {
            fileCount = System.IO.Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Count(f => ProjectLanguages.OfFile(f) is not null && !ScriptProject.IsExcludedPath(dir, f));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return new ExampleProject(
            id,
            group,
            folder,
            Path.GetFullPath(dir),
            name,
            description,
            ReadSummary(dir),
            fileCount,
            LeadingNumber(folder),
            RequiresAi(group, dir),
            GamesOf(group, dir),
            language);
    }

    /// <summary>Chave das versões: categoria (a parte do id antes da pasta) + número; sem número, o próprio id.</summary>
    private static string VersionKey(ExampleProject project)
    {
        if (project.Number is not { } number)
        {
            return "id:" + project.Id;
        }

        var slash = project.Id.LastIndexOf('/');
        var category = slash < 0 ? string.Empty : project.Id[..slash];
        return $"n:{category}/{number}";
    }

    private static IReadOnlyList<ExampleVersion> Label(IReadOnlyList<ExampleProject> versions)
    {
        // Duas versões sem IA (ou duas com IA) na mesma linguagem: o nome da pasta sem o número distingue.
        var repeated = versions.GroupBy(v => (v.Language, v.RequiresAi)).Any(g => g.Count() > 1);
        return versions.Select(v => new ExampleVersion(v, repeated ? FolderTitle(v) : v.RequiresAi ? WithAiLabel : WithoutAiLabel)).ToList();
    }

    /// <summary><c>06-MemoriaDoParceiroIA</c> → <c>MemoriaDoParceiroIA</c>; em <c>linguagens</c>, sem o <c>-Lua</c> do fim (vazio = o nome do manifesto).</summary>
    private static string FolderTitle(ExampleProject project)
    {
        var title = project.Folder.TrimStart('0', '1', '2', '3', '4', '5', '6', '7', '8', '9').TrimStart('-', '_', ' ', '.');
        if (InLanguagesGroup(project) && title.LastIndexOf('-') is > 0 and var dash)
        {
            title = title[..dash];
        }

        return title.Length > 0 ? title : project.Name;
    }

    /// <summary>Primeiro parágrafo do LEIAME.md (sem o título), até ~320 caracteres.</summary>
    private static string ReadSummary(string dir)
    {
        string? path = null;
        foreach (var candidate in new[] { "LEIAME.md", "Leiame.md", "leiame.md", "README.md" })
        {
            var p = Path.Combine(dir, candidate);
            if (File.Exists(p))
            {
                path = p;
                break;
            }
        }

        if (path is null)
        {
            return string.Empty;
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('#') || line.StartsWith("<!--", StringComparison.Ordinal) || line.StartsWith("```", StringComparison.Ordinal))
            {
                if (sb.Length > 0)
                {
                    break;
                }

                continue;
            }

            if (line.Length == 0)
            {
                if (sb.Length > 0)
                {
                    break;
                }

                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(line.TrimStart('>', '-', '*', ' '));
        }

        var text = sb.ToString().Replace("**", string.Empty, StringComparison.Ordinal).Replace("`", string.Empty, StringComparison.Ordinal);
        return text.Length > 320 ? text[..317].TrimEnd() + "..." : text;
    }
}
