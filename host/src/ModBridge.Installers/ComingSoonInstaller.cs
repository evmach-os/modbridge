namespace ModBridge.Installers;

/// <summary>
/// Jogo ainda não suportado: <see cref="Detect"/> devolve <see cref="InstallState.NotSupportedYet"/>;
/// instalar/remover não faz nada.
/// </summary>
public sealed class ComingSoonInstaller : IGameModInstaller
{
    /// <summary>Cria o instalador "em breve".</summary>
    /// <param name="gameId">Id do jogo.</param>
    /// <param name="displayName">Nome do jogo.</param>
    public ComingSoonInstaller(string gameId, string displayName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        GameId = gameId;
        DisplayName = displayName;
    }

    /// <inheritdoc />
    public string GameId { get; }

    /// <inheritdoc />
    public string DisplayName { get; }

    private string Message => $"{DisplayName}: ainda não disponível.";

    /// <inheritdoc />
    public GameInstallStatus Detect(string? gameDirectory = null) =>
        new(InstallState.NotSupportedYet, Message, [], null);

    /// <inheritdoc />
    public Task<InstallResult> InstallAsync(GameInstallTarget target, string modFile, CancellationToken ct = default) =>
        Task.FromResult(new InstallResult(false, Message, null));

    /// <inheritdoc />
    public Task<InstallResult> UninstallAsync(GameInstallTarget target, CancellationToken ct = default) =>
        Task.FromResult(new InstallResult(false, Message, null));
}
