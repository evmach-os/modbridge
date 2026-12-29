namespace ModBridge.Installers;

/// <summary>Instaladores conhecidos e localização dos mods que vêm no pacote.</summary>
public static class GameInstallers
{
    /// <summary>
    /// Minecraft, VRChat (sem mod: OSC), Skyrim SE (fase 8, em implementação), Cyberpunk 2077 (VR) e os jogos "em
    /// breve" (BG3 na fase 9, Witcher 3 na 10).
    /// </summary>
    public static IReadOnlyList<IGameModInstaller> All { get; } =
    [
        new MinecraftInstaller(),
        new VRChatInstaller(),
        new SkyrimInstaller(),
        new ComingSoonInstaller("bg3", "Baldur's Gate 3", 9),
        new ComingSoonInstaller("witcher3", "The Witcher 3", 10),
        new CyberpunkInstaller(),
        new DarkSouls3Installer(),
        new ResidentEvil4Installer(),
        new ResidentEvil4RemakeInstaller(),
    ];

    /// <summary>Instalador de um jogo pelo id (sem diferenciar maiúsculas), ou nulo.</summary>
    public static IGameModInstaller? Find(string gameId) =>
        All.FirstOrDefault(i => string.Equals(i.GameId, gameId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Arquivo do mod que vem no pacote: <c>&lt;base&gt;/mods/&lt;jogo&gt;/</c> (no Minecraft, o
    /// <c>modbridge-*.jar</c> mais novo). Em desenvolvimento (sem a pasta), procura o jar compilado em
    /// <c>&lt;repo&gt;/games/&lt;jogo&gt;/build/libs/</c>. No Skyrim é uma <b>pasta</b>: <c>&lt;base&gt;/mods/skyrim/</c> no pacote
    /// ou <c>&lt;repo&gt;/games/skyrim/dist/</c> no desenvolvimento (layout em <see cref="SkyrimPayload"/>), e no
    /// Cyberpunk também (<c>mods/cyberpunk/</c> ou <c>games/cyberpunk/dist/</c>, com <c>bin\x64\*.dll</c>). Nulo se não achar.
    /// </summary>
    public static string? FindBundledMod(string gameId) =>
        FindBundledMod(gameId, AppContext.BaseDirectory, searchDevelopmentBuild: true);

    /// <summary>Versão testável de <see cref="FindBundledMod(string)"/> com a pasta base explícita.</summary>
    internal static string? FindBundledMod(string gameId, string baseDirectory, bool searchDevelopmentBuild)
    {
        if (string.IsNullOrWhiteSpace(gameId) || string.IsNullOrWhiteSpace(baseDirectory))
        {
            return null;
        }

        if (string.Equals(gameId, SkyrimInstaller.Id, StringComparison.OrdinalIgnoreCase))
        {
            return FindModFolder(baseDirectory, searchDevelopmentBuild, Path.Combine("mods", "skyrim"), Path.Combine("games", "skyrim", "dist"),
                dir => SkyrimPayload.Plan(dir).Count > 0);
        }

        if (string.Equals(gameId, CyberpunkInstaller.Id, StringComparison.OrdinalIgnoreCase))
        {
            return FindModFolder(baseDirectory, searchDevelopmentBuild, Path.Combine("mods", "cyberpunk"), Path.Combine("games", "cyberpunk", "dist"),
                dir => CyberpunkInstaller.Plan(dir).Count > 0);
        }

        if (Find(gameId) is DllGameInstaller game)
        {
            return FindModFolder(baseDirectory, searchDevelopmentBuild, Path.Combine("mods", game.GameId), Path.Combine("games", game.GameId, "dist"),
                dir => game.Plan(dir).Count > 0);
        }

        var bundled = PickModFile(Path.Combine(baseDirectory, "mods", gameId), gameId);
        if (bundled is not null || !searchDevelopmentBuild)
        {
            return bundled;
        }

        var repo = FindRepositoryRoot(baseDirectory);
        return repo is null ? null : PickModFile(Path.Combine(repo, "games", gameId, "build", "libs"), gameId);
    }

    /// <summary>
    /// Build do SKSE64 (código-fonte oficial, tag fixada) que vai no pacote: <c>&lt;base&gt;/mods/skyrim/skse/</c>; em
    /// desenvolvimento, <c>&lt;repo&gt;/games/skyrim/plugin/.deps/skse-dist/</c> (gerado por
    /// <c>games/skyrim/scripts/fetch-deps.ps1</c>). Nulo se não achar.
    /// </summary>
    public static string? FindBundledSkse() => FindBundledSkse(AppContext.BaseDirectory, searchDevelopmentBuild: true);

    /// <summary>Versão testável de <see cref="FindBundledSkse()"/> com a pasta base explícita.</summary>
    internal static string? FindBundledSkse(string baseDirectory, bool searchDevelopmentBuild) =>
        FindModFolder(baseDirectory, searchDevelopmentBuild, Path.Combine("mods", "skyrim", "skse"),
            Path.Combine("games", "skyrim", "plugin", ".deps", "skse-dist"),
            dir => File.Exists(Path.Combine(dir, SkyrimInstaller.SkseLoader)));

    private static string? FindModFolder(
        string baseDirectory,
        bool searchDevelopmentBuild,
        string bundledRelative,
        string repoRelative,
        Func<string, bool> accept)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            return null;
        }

        var bundled = Path.Combine(baseDirectory, bundledRelative);
        if (Directory.Exists(bundled) && accept(bundled))
        {
            return bundled;
        }

        if (!searchDevelopmentBuild)
        {
            return null;
        }

        var repo = FindRepositoryRoot(baseDirectory);
        var dev = repo is null ? null : Path.Combine(repo, repoRelative);
        return dev is not null && Directory.Exists(dev) && accept(dev) ? dev : null;
    }

    /// <summary>Escolhe o arquivo do mod numa pasta (o de versão mais nova; ignora jars auxiliares).</summary>
    private static string? PickModFile(string directory, string gameId)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (string.Equals(gameId, MinecraftInstaller.Id, StringComparison.OrdinalIgnoreCase))
        {
            return files
                .Where(f => ModJar.LooksLikeModBridgeJar(Path.GetFileName(f)))
                .Select(f => ModJar.Read(f))
                .Where(j => j.ModId is null || j.ModId.Equals(ModJar.ModBridgeModId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(j => j.Version, Comparer<string?>.Create(VersionText.Compare))
                .ThenByDescending(j => File.GetLastWriteTimeUtc(j.Path))
                .Select(j => j.Path)
                .FirstOrDefault();
        }

        // Outros jogos (fases 9 e 10): o primeiro arquivo que não seja auxiliar.
        return files
            .Where(f => !ModJar.IsAuxiliaryJar(Path.GetFileName(f)))
            .OrderByDescending(f => File.GetLastWriteTimeUtc(f))
            .FirstOrDefault();
    }

    /// <summary>Sobe a partir de <paramref name="start"/> até achar a raiz do repositório (bridge/ + proto/ + games/).</summary>
    internal static string? FindRepositoryRoot(string start)
    {
        DirectoryInfo? dir;
        try
        {
            dir = new DirectoryInfo(start);
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            return null;
        }

        for (var depth = 0; dir is not null && depth < 12; depth++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "bridge"))
                && Directory.Exists(Path.Combine(dir.FullName, "proto"))
                && Directory.Exists(Path.Combine(dir.FullName, "games")))
            {
                return dir.FullName;
            }
        }

        return null;
    }
}
