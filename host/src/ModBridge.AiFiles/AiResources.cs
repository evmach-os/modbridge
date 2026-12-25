using System.Reflection;
using System.Text;

namespace ModBridge.AiFiles;

/// <summary>
/// Recursos embutidos no assembly: modelos de texto (<c>Modelos/**</c>), guias dos jogos (<c>docs/jogos/**/README.md</c>) e
/// os XML docs da API (<c>ApiDocs/&lt;Assembly&gt;.xml</c>). Os nomes lógicos podem vir com <c>\</c> (o
/// <c>%(RecursiveDir)</c> do MSBuild): aqui viram caminhos com <c>/</c>.
/// </summary>
internal static class AiResources
{
    private const string TemplatesPrefix = "ModBridge.AiFiles.Modelos.";
    private const string GamesPrefix = "ModBridge.AiFiles.Jogos.";
    private const string ApiDocsPrefix = "ModBridge.AiFiles.ApiDocs.";

    private static readonly Assembly s_assembly = typeof(AiResources).Assembly;

    private static readonly Lazy<IReadOnlyDictionary<string, string>> s_templates = new(() => Index(TemplatesPrefix));
    private static readonly Lazy<IReadOnlyDictionary<string, string>> s_games = new(() => Index(GamesPrefix));

    /// <summary>Modelo pelo caminho relativo a <c>Modelos/</c> (ex.: <c>AGENTS.md</c>, <c>receitas/novo-evento.md</c>); nulo se não existe.</summary>
    public static string? Template(string relativePath) => Read(s_templates.Value, relativePath);

    /// <summary>Modelo obrigatório (falta = erro de build do ModBridge, não do usuário).</summary>
    public static string RequiredTemplate(string relativePath) =>
        Template(relativePath) ?? throw new InvalidOperationException($"Modelo embutido não encontrado: Modelos/{relativePath}.");

    /// <summary>Caminhos (relativos a <c>Modelos/</c>) dos modelos de uma pasta (ex.: <c>receitas</c>).</summary>
    public static IReadOnlyList<string> TemplatesIn(string folder)
    {
        var prefix = folder.TrimEnd('/') + "/";
        return s_templates.Value.Keys
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && k.IndexOf('/', prefix.Length) < 0)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Ids dos jogos com guia embutido (<c>docs/jogos/&lt;id&gt;/README.md</c>), em ordem alfabética.</summary>
    public static IReadOnlyList<string> GameIds() =>
        s_games.Value.Keys
            .Select(k => k.Split('/'))
            .Where(parts => parts.Length == 2 && string.Equals(parts[1], "README.md", StringComparison.OrdinalIgnoreCase))
            .Select(parts => parts[0].ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

    /// <summary>Guia de um jogo (<c>docs/jogos/&lt;id&gt;/README.md</c>); nulo se não existe.</summary>
    public static string? GameGuide(string gameId) => Read(s_games.Value, gameId + "/README.md");

    /// <summary>Índice dos jogos (<c>docs/jogos/README.md</c>); nulo se não existe.</summary>
    public static string? GamesIndex() => Read(s_games.Value, "README.md");

    /// <summary>XML doc embutido de um assembly (ex.: <c>ModBridge.Sdk</c>); nulo se não foi embutido.</summary>
    public static Stream? ApiDoc(string assemblyName) => s_assembly.GetManifestResourceStream(ApiDocsPrefix + assemblyName + ".xml");

    private static IReadOnlyDictionary<string, string> Index(string prefix)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in s_assembly.GetManifestResourceNames())
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                map[name[prefix.Length..].Replace('\\', '/')] = name;
            }
        }

        return map;
    }

    private static string? Read(IReadOnlyDictionary<string, string> index, string relativePath)
    {
        if (!index.TryGetValue(relativePath.Replace('\\', '/'), out var name))
        {
            return null;
        }

        using var stream = s_assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
