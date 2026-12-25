namespace ModBridge.Installers;

/// <summary>
/// Jogo ainda não suportado: <see cref="Detect"/> devolve <see cref="InstallState.NotSupportedYet"/> com a fase do
/// ROADMAP em que o suporte está previsto; instalar/remover não faz nada.
/// </summary>
public sealed class ComingSoonInstaller : IGameModInstaller
{
    /// <summary>Cria o instalador "em breve".</summary>
    /// <param name="gameId">Id do jogo.</param>
    /// <param name="displayName">Nome do jogo.</param>
    /// <param name="roadmapPhase">Fase do ROADMAP em que o suporte está previsto.</param>
    public ComingSoonInstaller(string gameId, string displayName, int roadmapPhase)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        GameId = gameId;
        DisplayName = displayName;
        RoadmapPhase = roadmapPhase;
    }

    /// <inheritdoc />
    public string GameId { get; }

    /// <inheritdoc />
    public string DisplayName { get; }

    /// <summary>Fase do ROADMAP em que o suporte está previsto.</summary>
    public int RoadmapPhase { get; }

    private string Message => $"{DisplayName}: suporte previsto na fase {RoadmapPhase} do ROADMAP (ainda não disponível).";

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
