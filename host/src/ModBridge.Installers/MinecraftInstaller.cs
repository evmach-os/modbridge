using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModBridge.Installers;

/// <summary>
/// Minecraft (Fabric): acha a pasta <c>.minecraft</c>, os perfis Fabric compatíveis (loader ≥ 0.20.1 para
/// Minecraft 26.4.x, de <c>launcher_profiles.json</c> e de <c>versions/</c>), a pasta <c>mods</c> de cada um e
/// o <c>modbridge-*.jar</c> já instalado. Instalar = copiar o jar e remover os <c>modbridge-*.jar</c> antigos.
/// </summary>
public sealed partial class MinecraftInstaller : IConnectorGame
{
    /// <summary>Id do jogo.</summary>
    public const string Id = "minecraft";

    /// <summary>Versão do Minecraft em que o mod foi feito (CONTRACTS §2).</summary>
    public const string RecommendedMinecraftVersion = "26.4.1";

    /// <summary>Linha de versões aceita (26.4.x).</summary>
    public const string SupportedMinecraftLine = "26.4";

    /// <summary>Versão mínima do Fabric Loader.</summary>
    public const string MinimumLoaderVersion = "0.20.1";

    /// <summary>Instalador oficial do Fabric.</summary>
    public const string FabricInstallerUrl = "https://fabricmc.net/use/installer/";

    private static readonly string[] s_profileFiles = ["launcher_profiles.json", "launcher_profiles_microsoft_store.json"];

    private readonly string? _defaultDirectory;
    private readonly Func<string?> _bundledModLocator;

    /// <summary>Instalador de um conector: <c>%APPDATA%\.minecraft</c> e o jar que vem nele.</summary>
    public MinecraftInstaller(ConnectorManifest manifest)
        : this(null, null) => Manifest = manifest;

    /// <summary>Instalador com pasta padrão e localizador do jar do pacote próprios (testes, outras instalações).</summary>
    /// <param name="defaultMinecraftDirectory">Pasta <c>.minecraft</c> usada quando <see cref="Detect"/> não recebe uma (nulo = <c>%APPDATA%\.minecraft</c>).</param>
    /// <param name="bundledModLocator">Devolve o jar do pacote (nulo = <see cref="GameInstallers.FindBundledMod(string)"/>).</param>
    public MinecraftInstaller(string? defaultMinecraftDirectory, Func<string?>? bundledModLocator)
    {
        _defaultDirectory = defaultMinecraftDirectory;
        _bundledModLocator = bundledModLocator ?? (() => GameInstallers.FindBundledMod(Id));
    }

    /// <inheritdoc />
    public ConnectorManifest Manifest { get; init; } = Connectors.Find(Id)!;

    /// <inheritdoc />
    public string? FindPayload(string folder) => ModJar.Pick(folder);

    /// <inheritdoc />
    public string GameId => Id;

    /// <inheritdoc />
    public string DisplayName => "Minecraft";

    /// <summary>Pasta padrão do launcher oficial: <c>%APPDATA%\.minecraft</c>.</summary>
    public static string DefaultMinecraftDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");

    /// <summary>Texto com as versões exatas a escolher no instalador do Fabric.</summary>
    public static string FabricChoiceHint =>
        $"No instalador do Fabric ({FabricInstallerUrl}), aba Client: escolha Minecraft {RecommendedMinecraftVersion} " +
        $"e Loader {MinimumLoaderVersion} (ou mais novo), deixe \"Create profile\" marcado e clique em Install; " +
        $"depois abra o jogo uma vez pelo launcher com o perfil \"fabric-loader-{RecommendedMinecraftVersion}\".";

    /// <summary>Aviso sobre o Fabric API.</summary>
    public const string FabricApiNote = "O Fabric API é opcional: o ModBridge funciona sem ele.";

    [GeneratedRegex(@"^fabric-loader-(?<loader>\d+(?:\.\d+)+(?:[-+][0-9A-Za-z.+-]*)?)-(?<mc>\d[0-9A-Za-z.\-]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex FabricVersionRegex();

    /// <inheritdoc />
    public GameInstallStatus Detect(string? gameDirectory = null)
    {
        var root = string.IsNullOrWhiteSpace(gameDirectory)
            ? (_defaultDirectory ?? DefaultMinecraftDirectory)
            : gameDirectory;
        root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(root.Trim()));

        var bundledVersion = TryGetBundledVersion();

        if (!Directory.Exists(root))
        {
            return new GameInstallStatus(
                InstallState.NotDetected,
                $"Minecraft não encontrado em {root}. Instale o Minecraft (launcher oficial) e abra o jogo uma vez, " +
                "ou informe a pasta .minecraft.",
                [],
                null)
            {
                BundledVersion = bundledVersion,
            };
        }

        var scan = Scan(root);
        var compatible = scan.Candidates.Where(c => c.Compatible).ToList();

        if (compatible.Count == 0)
        {
            return new GameInstallStatus(
                InstallState.LoaderMissing,
                BuildLoaderMissingMessage(scan),
                [],
                FabricInstallerUrl)
            {
                BundledVersion = bundledVersion,
            };
        }

        // Um alvo por pasta de mods (perfis que dividem a pasta recebem o mod juntos).
        var targets = new List<GameInstallTarget>();
        foreach (var group in compatible.GroupBy(c => NormalizeDir(c.ModsDirectory), StringComparer.OrdinalIgnoreCase))
        {
            var items = group.ToList();
            var fromProfiles = items.Where(i => i.ProfileKey is not null).ToList();
            var main = fromProfiles.Count > 0 ? fromProfiles[0] : items[0];
            var bestLoader = items.Select(i => i.LoaderVersion)
                .OrderByDescending(v => v, Comparer<string>.Create(VersionText.Compare))
                .First();
            var names = (fromProfiles.Count > 0 ? fromProfiles : items)
                .Select(i => i.DisplayName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var installed = ModJar.FindInstalled(main.ModsDirectory);
            var newest = installed.Count > 0 ? installed[0] : null;

            targets.Add(new GameInstallTarget(
                main.ProfileKey is not null ? "profile:" + main.ProfileKey : "version:" + main.VersionId,
                $"{string.Join(" / ", names)} (Fabric {bestLoader}, Minecraft {main.MinecraftVersion})",
                main.ModsDirectory,
                bestLoader)
            {
                InstalledModFile = newest?.Path,
                InstalledModVersion = newest?.Version,
                GameVersion = main.MinecraftVersion,
            });
        }

        var withMod = targets.Where(t => t.InstalledModFile is not null).ToList();
        if (withMod.Count == 0)
        {
            var list = string.Join("; ", targets.Select(t => t.DisplayName));
            return new GameInstallStatus(
                InstallState.GameFound,
                $"Fabric encontrado ({targets.Count} {(targets.Count == 1 ? "perfil" : "perfis")}: {list}). " +
                $"O mod do ModBridge não está instalado. {FabricApiNote}",
                targets,
                null)
            {
                BundledVersion = bundledVersion,
            };
        }

        var best = withMod
            .OrderByDescending(t => t.InstalledModVersion, Comparer<string?>.Create(VersionText.Compare))
            .First();
        var outdated = bundledVersion is not null
                       && withMod.Any(t => VersionText.Compare(t.InstalledModVersion, bundledVersion) < 0);
        var missing = targets.Count - withMod.Count;

        string message;
        InstallState state;
        if (outdated)
        {
            state = InstallState.Outdated;
            var old = withMod.Where(t => VersionText.Compare(t.InstalledModVersion, bundledVersion) < 0)
                .Select(t => $"{t.InstalledModVersion ?? "?"} em {t.DisplayName}");
            message = $"Mod do ModBridge desatualizado ({string.Join("; ", old)}). " +
                      $"Atualize para a versão {bundledVersion}.";
        }
        else
        {
            state = InstallState.Installed;
            message = $"Mod do ModBridge {best.InstalledModVersion ?? "(versão desconhecida)"} instalado em {best.ModsDirectory}.";
        }

        if (missing > 0)
        {
            message += $" Há {missing} {(missing == 1 ? "outro perfil" : "outros perfis")} Fabric compatível sem o mod.";
        }

        return new GameInstallStatus(state, message, targets, null)
        {
            InstalledVersion = best.InstalledModVersion,
            InstalledPath = best.InstalledModFile,
            BundledVersion = bundledVersion,
        };
    }

    /// <inheritdoc />
    public Task<InstallResult> InstallAsync(GameInstallTarget target, string modFile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Task.Run(() => Install(target, modFile, ct), ct);
    }

    /// <inheritdoc />
    public Task<InstallResult> UninstallAsync(GameInstallTarget target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Task.Run(() => Uninstall(target, ct), ct);
    }

    private static InstallResult Install(GameInstallTarget target, string modFile, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(modFile) || !File.Exists(modFile))
        {
            return new InstallResult(false, $"Arquivo do mod não encontrado: {modFile}", null);
        }

        if (!modFile.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            return new InstallResult(false, $"O mod do Minecraft precisa ser um .jar: {modFile}", null);
        }

        var source = ModJar.Read(modFile);
        if (source.ModId is not null && !source.ModId.Equals(ModJar.ModBridgeModId, StringComparison.OrdinalIgnoreCase))
        {
            return new InstallResult(
                false,
                $"{Path.GetFileName(modFile)} não é o mod do ModBridge (id '{source.ModId}').",
                null);
        }

        var modsDir = target.ModsDirectory;
        var fileName = Path.GetFileName(modFile);
        if (!ModJar.LooksLikeModBridgeJar(fileName))
        {
            // Nome padronizado para a detecção (e para a remoção das versões antigas) achar o arquivo.
            fileName = $"modbridge-{source.Version ?? "dev"}.jar";
        }

        var destination = Path.Combine(modsDir, fileName);
        string? temp = null;
        try
        {
            Directory.CreateDirectory(modsDir);
            temp = Path.Combine(modsDir, $".modbridge-install-{Guid.NewGuid():N}.tmp");
            File.Copy(modFile, temp, overwrite: true);
            ct.ThrowIfCancellationRequested();

            var removed = new List<string>();
            foreach (var old in ModJar.FindInstalled(modsDir))
            {
                if (string.Equals(Path.GetFullPath(old.Path), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                File.Delete(old.Path);
                removed.Add(Path.GetFileName(old.Path));
            }

            File.Move(temp, destination, overwrite: true);
            temp = null;

            var msg = $"ModBridge {source.Version ?? string.Empty} instalado em {modsDir}.".Replace("  ", " ", StringComparison.Ordinal);
            if (removed.Count > 0)
            {
                msg += $" Removido: {string.Join(", ", removed)}.";
            }

            msg += $" Abra o Minecraft com o perfil Fabric ({target.DisplayName}). {FabricApiNote}";
            return new InstallResult(true, msg, destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new InstallResult(
                false,
                $"Não foi possível instalar em {modsDir}: {ex.Message} Feche o Minecraft e tente de novo.",
                null);
        }
        finally
        {
            if (temp is not null)
            {
                TryDelete(temp);
            }
        }
    }

    private static InstallResult Uninstall(GameInstallTarget target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var installed = ModJar.FindInstalled(target.ModsDirectory);
        if (installed.Count == 0)
        {
            return new InstallResult(true, $"Nenhum mod do ModBridge em {target.ModsDirectory}.", null);
        }

        var removed = new List<string>();
        try
        {
            foreach (var jar in installed)
            {
                ct.ThrowIfCancellationRequested();
                File.Delete(jar.Path);
                removed.Add(Path.GetFileName(jar.Path));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var done = removed.Count > 0 ? $" Já removido: {string.Join(", ", removed)}." : string.Empty;
            return new InstallResult(
                false,
                $"Não foi possível remover o mod de {target.ModsDirectory}: {ex.Message} Feche o Minecraft e tente de novo.{done}",
                null);
        }

        return new InstallResult(true, $"Removido de {target.ModsDirectory}: {string.Join(", ", removed)}.", null);
    }

    private string? TryGetBundledVersion()
    {
        try
        {
            var bundled = _bundledModLocator();
            return bundled is not null && File.Exists(bundled) ? ModJar.Read(bundled).Version : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------
    // Varredura de perfis e versões
    // ------------------------------------------------------------------

    /// <summary>Uma versão Fabric achada (num perfil do launcher ou na pasta versions/).</summary>
    internal sealed record FabricCandidate(
        string? ProfileKey,
        string DisplayName,
        string VersionId,
        string LoaderVersion,
        string MinecraftVersion,
        string ModsDirectory,
        bool Compatible);

    /// <summary>Resultado da varredura.</summary>
    internal sealed record ScanResult(
        string Root,
        IReadOnlyList<FabricCandidate> Candidates,
        IReadOnlyList<string> VanillaVersions,
        bool ProfilesFileFound);

    /// <summary>Lê os perfis do launcher e a pasta versions/.</summary>
    internal static ScanResult Scan(string root)
    {
        var candidates = new List<FabricCandidate>();
        var defaultMods = Path.Combine(root, "mods");
        var profilesFound = false;

        foreach (var profileFile in s_profileFiles)
        {
            var path = Path.Combine(root, profileFile);
            if (!File.Exists(path))
            {
                continue;
            }

            profilesFound = true;
            foreach (var profile in ReadProfiles(path))
            {
                var parsed = ParseFabricVersionId(profile.LastVersionId);
                if (parsed is null)
                {
                    continue;
                }

                var gameDir = string.IsNullOrWhiteSpace(profile.GameDir)
                    ? root
                    : ResolveDir(root, profile.GameDir);
                var name = string.IsNullOrWhiteSpace(profile.Name) ? profile.LastVersionId! : profile.Name!;
                if (candidates.Any(c => c.ProfileKey == profile.Key))
                {
                    continue;
                }

                candidates.Add(new FabricCandidate(
                    profile.Key,
                    name,
                    profile.LastVersionId!,
                    parsed.Value.Loader,
                    parsed.Value.Minecraft,
                    Path.Combine(gameDir, "mods"),
                    IsCompatible(parsed.Value.Loader, parsed.Value.Minecraft)));
            }
        }

        var vanilla = new List<string>();
        var versionsDir = Path.Combine(root, "versions");
        if (Directory.Exists(versionsDir))
        {
            List<string> dirs;
            try
            {
                dirs = Directory.EnumerateDirectories(versionsDir)
                    .Select(d => Path.GetFileName(d))
                    .Where(n => !string.IsNullOrEmpty(n))
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                dirs = [];
            }

            foreach (var versionId in dirs.Order(StringComparer.OrdinalIgnoreCase))
            {
                var parsed = ParseFabricVersionId(versionId);
                if (parsed is null)
                {
                    vanilla.Add(versionId);
                    continue;
                }

                // Já coberta por um perfil? Então o perfil (com o gameDir certo) basta.
                if (candidates.Any(c => c.ProfileKey is not null
                                        && string.Equals(c.VersionId, versionId, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                candidates.Add(new FabricCandidate(
                    null,
                    versionId,
                    versionId,
                    parsed.Value.Loader,
                    parsed.Value.Minecraft,
                    defaultMods,
                    IsCompatible(parsed.Value.Loader, parsed.Value.Minecraft)));
            }
        }

        return new ScanResult(root, candidates, vanilla, profilesFound);
    }

    /// <summary><c>fabric-loader-0.20.1-26.4.1</c> → (0.20.1, 26.4.1).</summary>
    internal static (string Loader, string Minecraft)? ParseFabricVersionId(string? versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId))
        {
            return null;
        }

        var m = FabricVersionRegex().Match(versionId.Trim());
        return m.Success ? (m.Groups["loader"].Value, m.Groups["mc"].Value) : null;
    }

    /// <summary>Loader ≥ 0.20.1 e Minecraft 26.4.x?</summary>
    internal static bool IsCompatible(string loaderVersion, string minecraftVersion) =>
        VersionText.AtLeast(loaderVersion, MinimumLoaderVersion) && IsSupportedMinecraft(minecraftVersion);

    /// <summary>Minecraft 26.4 ou 26.4.x (inclui pré-lançamentos 26.4.x-pre).</summary>
    internal static bool IsSupportedMinecraft(string minecraftVersion)
    {
        var v = minecraftVersion.Trim();
        return v.Equals(SupportedMinecraftLine, StringComparison.OrdinalIgnoreCase)
               || v.StartsWith(SupportedMinecraftLine + ".", StringComparison.OrdinalIgnoreCase)
               || v.StartsWith(SupportedMinecraftLine + "-", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record LauncherProfile(string Key, string? Name, string? LastVersionId, string? GameDir);

    private static List<LauncherProfile> ReadProfiles(string path)
    {
        var result = new List<LauncherProfile>();
        try
        {
            using var stream = File.OpenRead(path);
            using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("profiles", out var profiles)
                || profiles.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            foreach (var p in profiles.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                result.Add(new LauncherProfile(
                    p.Name,
                    GetString(p.Value, "name"),
                    GetString(p.Value, "lastVersionId"),
                    GetString(p.Value, "gameDir")));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        return result;
    }

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    private static string ResolveDir(string root, string dir)
    {
        var expanded = Environment.ExpandEnvironmentVariables(dir.Trim());
        try
        {
            return Path.GetFullPath(Path.IsPathRooted(expanded) ? expanded : Path.Combine(root, expanded));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return root;
        }
    }

    private static string NormalizeDir(string dir)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return dir;
        }
    }

    private static string BuildLoaderMissingMessage(ScanResult scan)
    {
        var incompatible = scan.Candidates.Where(c => !c.Compatible).ToList();
        var hasMinecraft = scan.VanillaVersions.Any(IsSupportedMinecraft);
        var text = new System.Text.StringBuilder();

        if (incompatible.Count > 0)
        {
            var found = string.Join(", ", incompatible
                .Select(c => $"Fabric {c.LoaderVersion} para Minecraft {c.MinecraftVersion}")
                .Distinct(StringComparer.OrdinalIgnoreCase));
            text.Append($"Há Fabric instalado, mas incompatível ({found}). O ModBridge precisa de Minecraft ")
                .Append($"{SupportedMinecraftLine}.x com Fabric Loader {MinimumLoaderVersion} ou mais novo. ");
        }
        else
        {
            text.Append($"Fabric Loader não encontrado em {scan.Root}. O ModBridge é um mod Fabric e precisa do loader. ");
        }

        if (!hasMinecraft)
        {
            text.Append($"Se ainda não jogou o Minecraft {RecommendedMinecraftVersion}, abra-o uma vez pelo launcher antes. ");
        }

        text.Append(FabricChoiceHint).Append(' ').Append(FabricApiNote);
        return text.ToString();
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
