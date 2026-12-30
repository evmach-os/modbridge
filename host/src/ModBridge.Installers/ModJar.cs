using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModBridge.Installers;

/// <summary>Informação lida de um <c>.jar</c> de mod Fabric.</summary>
/// <param name="Path">Arquivo.</param>
/// <param name="ModId">Id do mod (do <c>fabric.mod.json</c>; nulo se não deu para ler).</param>
/// <param name="Version">Versão (do <c>fabric.mod.json</c> ou do nome do arquivo).</param>
internal sealed record ModJarInfo(string Path, string? ModId, string? Version);

/// <summary>Leitura de jars de mods Fabric (nome do arquivo e <c>fabric.mod.json</c>).</summary>
internal static partial class ModJar
{
    /// <summary>Id do mod do ModBridge (fabric.mod.json).</summary>
    public const string ModBridgeModId = "modbridge";

    [GeneratedRegex(@"^modbridge-(?<version>\d+(?:\.\d+)*(?:[-+][0-9A-Za-z.+-]*)?)\.jar$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FileNameRegex();

    /// <summary>O nome parece um jar do ModBridge (<c>modbridge.jar</c> ou <c>modbridge-*.jar</c>)?</summary>
    public static bool LooksLikeModBridgeJar(string fileName)
    {
        if (!fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IsAuxiliaryJar(fileName))
        {
            return false;
        }

        return fileName.Equals("modbridge.jar", StringComparison.OrdinalIgnoreCase)
               || fileName.StartsWith("modbridge-", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Jars auxiliares do Gradle que nunca são o mod (<c>-sources</c>, <c>-dev</c>, <c>-javadoc</c>).</summary>
    public static bool IsAuxiliaryJar(string fileName)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(fileName);
        return name.EndsWith("-sources", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith("-dev", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith("-javadoc", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Versão tirada do nome (<c>modbridge-0.1.0.jar</c> → <c>0.1.0</c>).</summary>
    public static string? VersionFromFileName(string fileName)
    {
        var m = FileNameRegex().Match(System.IO.Path.GetFileName(fileName));
        return m.Success ? m.Groups["version"].Value : null;
    }

    /// <summary>
    /// Lê o jar: id e versão do <c>fabric.mod.json</c> (se der) e, sem isso, a versão do nome do arquivo.
    /// Nunca lança.
    /// </summary>
    public static ModJarInfo Read(string path)
    {
        string? id = null;
        string? version = null;
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry("fabric.mod.json");
            if (entry is not null)
            {
                using var stream = entry.Open();
                using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String)
                    {
                        id = idElement.GetString();
                    }

                    if (root.TryGetProperty("version", out var vElement) && vElement.ValueKind == JsonValueKind.String)
                    {
                        version = vElement.GetString();
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException
                                       or NotSupportedException)
        {
        }

        // "${version}" sem expandir (jar de desenvolvimento) não serve.
        if (string.IsNullOrWhiteSpace(version) || version.Contains("${", StringComparison.Ordinal))
        {
            version = VersionFromFileName(path);
        }

        return new ModJarInfo(path, id, version);
    }

    /// <summary>O mod de uma pasta de arquivos nossos: o de versão mais nova, sem os jars auxiliares. Nulo se não houver.</summary>
    public static string? Pick(string directory) => !Directory.Exists(directory) ? null
        : Directory.EnumerateFiles(directory)
            .Where(f => LooksLikeModBridgeJar(System.IO.Path.GetFileName(f)))
            .Select(Read)
            .Where(j => j.ModId is null || j.ModId.Equals(ModBridgeModId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(j => j.Version, Comparer<string?>.Create(VersionText.Compare))
            .ThenByDescending(j => File.GetLastWriteTimeUtc(j.Path))
            .Select(j => j.Path)
            .FirstOrDefault();

    /// <summary>
    /// Jars do ModBridge numa pasta de mods: nome <c>modbridge*.jar</c> cujo <c>fabric.mod.json</c> tem id
    /// <c>modbridge</c> (ou não pôde ser lido). Ordenados da versão mais nova para a mais antiga.
    /// </summary>
    public static IReadOnlyList<ModJarInfo> FindInstalled(string modsDirectory)
    {
        if (!Directory.Exists(modsDirectory))
        {
            return [];
        }

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(modsDirectory, "*.jar", SearchOption.TopDirectoryOnly).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var result = new List<ModJarInfo>();
        foreach (var file in files)
        {
            if (!LooksLikeModBridgeJar(System.IO.Path.GetFileName(file)))
            {
                continue;
            }

            var info = Read(file);
            if (info.ModId is not null && !info.ModId.Equals(ModBridgeModId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(info);
        }

        result.Sort((a, b) => VersionText.Compare(b.Version, a.Version));
        return result;
    }
}
