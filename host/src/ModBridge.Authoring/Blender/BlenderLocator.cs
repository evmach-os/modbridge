using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace ModBridge.Authoring.Blender;

/// <summary>Um Blender instalado.</summary>
/// <param name="Path"><c>blender.exe</c>.</param>
/// <param name="Version">Versão (ex.: <c>5.3.1</c>; vazia se não deu para ler).</param>
/// <param name="HasMpfb">Tem a extensão MPFB2 (corpo do personagem)?</param>
/// <param name="AddonVersion">Versão do add-on do ModBridge instalada (nula = não instalado).</param>
public sealed record BlenderInstall(string Path, string Version, bool HasMpfb, string? AddonVersion);

/// <summary>Acha o Blender e instala o add-on do ModBridge pelo instalador de extensões do próprio Blender.</summary>
public static partial class BlenderLocator
{
    /// <summary>Id da extensão (o do <c>blender_manifest.toml</c>).</summary>
    public const string AddonId = "mb_blender";

    /// <summary>Versão mínima (a do manifesto do add-on).</summary>
    public static readonly Version MinimumVersion = new(4, 2);

    /// <summary>Os Blenders achados, do mais novo para o mais antigo; o escolhido pelo usuário vem primeiro.</summary>
    /// <param name="chosen"><c>blender.exe</c> escolhido nas configurações (vazio = nenhum).</param>
    public static IReadOnlyList<BlenderInstall> Find(string? chosen = null)
    {
        var found = new List<string>();
        foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var folder = Path.Combine(Environment.GetFolderPath(root), "Blender Foundation");
            if (Directory.Exists(folder))
            {
                found.AddRange(Directory.EnumerateDirectories(folder).Select(d => Path.Combine(d, "blender.exe")));
            }

            found.Add(Path.Combine(Environment.GetFolderPath(root), "Steam", "steamapps", "common", "Blender", "blender.exe"));
        }

        found.AddRange((Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.Trim('"'))
            .Where(d => d.IndexOfAny(Path.GetInvalidPathChars()) < 0)
            .Select(d => Path.Combine(d, "blender.exe")));
        var ordered = found.Where(File.Exists).OrderByDescending(p => ParseVersion(VersionOf(p)) ?? new Version(0, 0)).ToList();
        if (!string.IsNullOrWhiteSpace(chosen) && File.Exists(chosen))
        {
            ordered.Insert(0, Path.GetFullPath(chosen));
        }

        return ordered.Distinct(StringComparer.OrdinalIgnoreCase).Select(Describe).ToList();
    }

    /// <summary>Descreve um <c>blender.exe</c> (versão, MPFB2 e o add-on, lidos do disco: não abre o Blender).</summary>
    public static BlenderInstall Describe(string path)
    {
        var version = VersionOf(path);
        var extensions = ExtensionsFolder(version);
        var hasMpfb = Directory.Exists(extensions)
                      && Directory.EnumerateDirectories(extensions).Any(repo => File.Exists(Path.Combine(repo, "mpfb", "blender_manifest.toml")));
        var addon = extensions is null ? null : ManifestVersion(Path.Combine(extensions, "user_default", AddonId, "blender_manifest.toml"));
        return new BlenderInstall(path, version, hasMpfb, addon);
    }

    /// <summary>A versão do add-on que vem com o ModBridge: a do próprio ModBridge (docs/VERSOES.md). Nula = a ferramenta não veio.</summary>
    public static string? BundledAddonVersion() =>
        ManifestVersion(Path.Combine(AuthoringTools.Blender, AddonId, "blender_manifest.toml")) is null ? null : ProgramVersion;

    private static string ProgramVersion => typeof(BlenderLocator).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>
    /// Instala (ou atualiza) e liga o add-on: monta o .zip da extensão e chama
    /// <c>blender --command extension install-file --repo user_default --enable</c>. Não toca em nenhum .blend.
    /// </summary>
    public static async Task InstallAddonAsync(string blender, CancellationToken ct)
    {
        CheckVersion(blender);
        var temp = Directory.CreateTempSubdirectory("modbridge-addon-");
        try
        {
            var zip = Path.Combine(temp.FullName, AddonId + ".zip");
            PackAddon(zip);
            var (code, tail) = await ProcessRunner.RunAsync(
                blender, ["--command", "extension", "install-file", "--repo", "user_default", "--enable", zip], temp.FullName, null, ct).ConfigureAwait(false);
            if (code != 0)
            {
                throw new AuthoringException("O Blender não instalou o add-on:\n" + string.Join('\n', tail));
            }
        }
        finally
        {
            try
            {
                temp.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Fica na pasta temporária.
            }
        }
    }

    /// <summary>O .zip da extensão (só os .py e o manifesto, com a versão do ModBridge).</summary>
    internal static void PackAddon(string zip)
    {
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(AuthoringTools.Blender, AddonId)).Where(f => Path.GetExtension(f) is ".py" or ".toml"))
        {
            if (Path.GetFileName(file) != "blender_manifest.toml")
            {
                archive.CreateEntryFromFile(file, Path.GetFileName(file));
                continue;
            }

            using var writer = new StreamWriter(archive.CreateEntry("blender_manifest.toml").Open());
            writer.Write(ManifestVersionPattern().Replace(File.ReadAllText(file), $"version = \"{ProgramVersion}\"", 1));
        }
    }

    internal static void CheckVersion(string blender)
    {
        if (!File.Exists(blender))
        {
            throw new AuthoringException($"Blender não encontrado: {blender}. Instale-o (winget install BlenderFoundation.Blender) ou escolha o blender.exe.");
        }

        if (ParseVersion(VersionOf(blender)) is { } version && version < MinimumVersion)
        {
            throw new AuthoringException($"Blender {version} é antigo demais: o painel precisa do {MinimumVersion} ou mais novo.");
        }
    }

    internal static Version? ParseVersion(string text) =>
        Version.TryParse(VersionPattern().Match(text).Value, out var version) ? version : null;

    private static string VersionOf(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            var text = VersionPattern().Match(info.ProductVersion ?? info.FileVersion ?? string.Empty).Value;
            return text.Length > 0 ? text : VersionPattern().Match(Path.GetFileName(Path.GetDirectoryName(path)) ?? string.Empty).Value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    /// <summary><c>%APPDATA%\Blender Foundation\Blender\&lt;X.Y&gt;\extensions</c>.</summary>
    private static string? ExtensionsFolder(string version) =>
        ParseVersion(version) is { } v
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Blender Foundation", "Blender", $"{v.Major}.{v.Minor}", "extensions")
            : null;

    private static string? ManifestVersion(string manifest)
    {
        try
        {
            return File.Exists(manifest) && ManifestVersionPattern().Match(File.ReadAllText(manifest)) is { Success: true } m ? m.Groups[1].Value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\d+\.\d+(\.\d+)?")]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"(?m)^version\s*=\s*""([^""]+)""")]
    private static partial Regex ManifestVersionPattern();
}
