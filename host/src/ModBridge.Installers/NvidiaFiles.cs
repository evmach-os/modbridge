using System.Diagnostics;

namespace ModBridge.Installers;

/// <summary>
/// Os arquivos do DLSS num jogo que não os traz. São da NVIDIA e não vêm com o ModBridge: copiamos os de outro jogo da pessoa para a
/// nossa pasta de dados, e o jogo de onde saíram não muda.
/// </summary>
internal static class NvidiaFiles
{
    /// <summary>Amplia a imagem.</summary>
    public const string Upscaling = "nvngx_dlss.dll";

    /// <summary>Gera quadros (RTX 40 ou mais nova).</summary>
    public const string Frames = "nvngx_dlssg.dll";

    /// <summary>A primeira versão com o que usamos.</summary>
    private const string Oldest = "3.1";

    private static readonly EnumerationOptions s_deep = new() { RecurseSubdirectories = true, MaxRecursionDepth = 7, IgnoreInaccessible = true };

    /// <summary>Os que não estão em nenhuma destas pastas.</summary>
    public static IReadOnlyList<string> Missing(params string[] folders) =>
        [.. new[] { Upscaling, Frames }.Where(name => !folders.Any(f => File.Exists(Path.Combine(f, name))))];

    /// <summary>
    /// Copia para <paramref name="to"/> os que faltam nele, da versão mais nova que houver em <paramref name="roots"/>. Devolve os que
    /// continuam faltando.
    /// </summary>
    public static IReadOnlyList<string> Bring(string to, IReadOnlyList<string> roots, Func<string, string?>? versionOf, CancellationToken ct)
    {
        var missing = Missing(to);
        if (missing.Count == 0)
        {
            return missing;
        }

        var version = versionOf ?? Version;
        var found = roots.Where(Directory.Exists)
            .SelectMany(root => Directory.EnumerateFiles(root, "nvngx_dlss*.dll", s_deep))
            .Where(path =>
            {
                ct.ThrowIfCancellationRequested();
                return missing.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);
            })
            .Select(path => (Path: path, Version: version(path)))
            .Where(f => VersionText.AtLeast(f.Version, Oldest))
            .ToLookup(f => Path.GetFileName(f.Path), StringComparer.OrdinalIgnoreCase);
        foreach (var name in missing.Where(found.Contains))
        {
            var best = found[name].OrderByDescending(f => f.Version, Comparer<string?>.Create(VersionText.Compare)).First();
            Directory.CreateDirectory(to);
            var temp = Path.Combine(to, name + DllManifest.TempSuffix);
            File.Copy(best.Path, temp, overwrite: true);
            File.SetAttributes(temp, FileAttributes.Normal);
            File.Move(temp, Path.Combine(to, name), overwrite: true);
        }

        return Missing(to);
    }

    /// <summary>A versão, se o arquivo for mesmo da NVIDIA.</summary>
    private static string? Version(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return info.CompanyName?.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) == true
                ? $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}"
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
