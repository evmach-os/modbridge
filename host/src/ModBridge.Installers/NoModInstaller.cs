namespace ModBridge.Installers;

/// <summary>
/// Um jogo sem mod para instalar: o bridge conversa com ele por uma interface do próprio jogo. <see cref="Detect"/> só diz se o jogo está neste
/// computador (<see cref="InstallState.NotRequired"/> ou <see cref="InstallState.NotDetected"/>); instalar e remover não fazem nada.
/// </summary>
public sealed class NoModInstaller(ConnectorManifest manifest, Func<string?>? steamDirectoryLocator = null) : IConnectorGame
{
    /// <inheritdoc />
    public ConnectorManifest Manifest { get; } = manifest;

    /// <inheritdoc />
    public string GameId => Manifest.Game;

    /// <inheritdoc />
    public string DisplayName => Manifest.Name;

    /// <summary>Página do jogo na loja da Steam.</summary>
    public string StoreUrl => $"https://store.steampowered.com/app/{Manifest.Steam}/";

    /// <inheritdoc />
    public string? FindPayload(string folder) => null;

    /// <inheritdoc />
    /// <remarks><paramref name="gameDirectory"/>, se informado, é a pasta do jogo ou uma biblioteca da Steam.</remarks>
    public GameInstallStatus Detect(string? gameDirectory = null)
    {
        if (FindGameExecutable(gameDirectory) is not null)
        {
            return new GameInstallStatus(InstallState.NotRequired, Manifest.InstalledText ?? "Sem mod: nada a instalar.", [], Manifest.Help);
        }

        var steam = LocateSteam();
        var why = !string.IsNullOrWhiteSpace(gameDirectory) ? $"em {GameFiles.Normalize(gameDirectory) ?? gameDirectory} (falta o {Manifest.Executable})"
            : steam is null ? "porque a Steam não foi encontrada neste PC. Instale a Steam (winget install Valve.Steam)"
            : $"nas bibliotecas da Steam ({SteamLibraries.List(steam).Count} pasta(s) procurada(s))";
        return new GameInstallStatus(InstallState.NotDetected,
            $"{DisplayName} não encontrado {why}. Instale o jogo pela Steam e abra-o uma vez, ou informe a pasta dele.", [], StoreUrl);
    }

    /// <summary>O executável do jogo (na pasta informada ou nas bibliotecas da Steam), ou nulo.</summary>
    public string? FindGameExecutable(string? gameDirectory = null)
    {
        var game = string.IsNullOrWhiteSpace(gameDirectory) ? SteamGame.Find(LocateSteam(), Manifest.Steam, Manifest.Folder, IsGame)
            : GameFiles.Normalize(gameDirectory) is { } dir
                ? new[] { dir, Path.Combine(dir, "steamapps", "common", Manifest.Folder), Path.Combine(dir, "common", Manifest.Folder) }.FirstOrDefault(IsGame)
                : null;
        return game is null ? null : Path.Combine(game, Manifest.Executable);
    }

    /// <inheritdoc />
    public Task<InstallResult> InstallAsync(GameInstallTarget target, string modFile, CancellationToken ct = default) =>
        Task.FromResult(new InstallResult(true, $"{DisplayName}: nada a instalar. {Manifest.InstalledText}".TrimEnd(), null));

    /// <inheritdoc />
    public Task<InstallResult> UninstallAsync(GameInstallTarget target, CancellationToken ct = default) =>
        Task.FromResult(new InstallResult(true, $"{DisplayName}: nada a instalar nem remover (sem mod).", null));

    /// <inheritdoc />
    public InstallResult Launch() => SteamGame.Open("steam://rungameid/" + Manifest.Steam, $"Abrindo o {DisplayName} pela Steam…");

    private bool IsGame(string directory) => File.Exists(Path.Combine(directory, Manifest.Executable));

    private string? LocateSteam()
    {
        try
        {
            return (steamDirectoryLocator is null ? SteamLibraries.FindSteam() : steamDirectoryLocator()) is { } steam && GameFiles.Normalize(steam) is { } dir && Directory.Exists(dir) ? dir : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }
}
