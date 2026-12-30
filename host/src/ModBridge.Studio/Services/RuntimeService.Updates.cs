using System.IO;
using ModBridge.Installers;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>O que a atualização do ModBridge precisa saber dos jogos: qual está aberto e em qual o mod ficou de outra versão.</summary>
internal sealed partial class RuntimeService
{
    /// <summary>O nome de um jogo aberto, ligado ou não ao ModBridge; nulo = nenhum.</summary>
    public string? OpenGame() =>
        Games.FirstOrDefault(g => g.Connected)?.DisplayName ?? GameInstallers.All.FirstOrDefault(IsOpen)?.DisplayName;

    /// <summary>Este jogo está aberto?</summary>
    public bool IsOpen(string gameId) => GameInstallers.Find(gameId) is { } installer && IsOpen(installer);

    /// <summary>Põe no jogo o mod do conector que acabou de chegar, se já havia um nele. Nulo = não havia nada a trocar.</summary>
    public async Task<string?> RefreshModAsync(string gameId, CancellationToken ct)
    {
        await RefreshMonitorQuietlyAsync();
        if ((await GetGamesAsync(refresh: false, ct)).Games.FirstOrDefault(g => g.GameId == gameId) is not { } game)
        {
            return null;
        }

        string? message = null;
        foreach (var target in game.Install?.Targets.Where(t => t.InstalledModFile is not null) ?? [])
        {
            message = (await InstallModAsync(gameId, target.Id, ct)).Message;
        }

        return message;
    }

    // A escolha da pessoa fica nas preferências: um conector que chega ou muda de versão a recebe de novo.
    private void BringDirectories()
    {
        foreach (var game in GameInstallers.All.OfType<IConnectorGame>())
        {
            game.ChosenDirectory = game is CyberpunkInstaller ? _settings.Current.CyberpunkDirectory : _settings.Current.GetGameDirectory(game.GameId);
        }
    }

    private bool IsOpen(IGameModInstaller installer) =>
        Games.Any(g => g.Connected && string.Equals(g.GameId, installer.GameId, StringComparison.OrdinalIgnoreCase))
        || installer switch
        {
            SkyrimInstaller skyrim => skyrim.IsGameRunning(),
            CyberpunkInstaller cyberpunk => SafeCyberpunkCard(cyberpunk)?.Running == true,
            DllGameInstaller dll => SafeDllGameCard(dll)?.Running == true,
            _ => false,
        };

    /// <summary>Os jogos em que o mod instalado não é o deste ModBridge, para mais ou para menos.</summary>
    public async Task<IReadOnlyList<UpdateModDto>> GetStaleModsAsync(CancellationToken ct) =>
        [.. (await GetGamesAsync(refresh: false, ct)).Games.Where(g => StaleTargets(g).Count > 0 || WaitsConnector(g))
            .Select(g => new UpdateModDto(g.GameId, g.DisplayName, IsOpen(FindInstaller(g.GameId))))];

    /// <summary>Põe o mod deste ModBridge em cada um deles. O que estiver aberto fica como está, e a mensagem diz.</summary>
    public async Task<IReadOnlyList<InstallResultDto>> UpdateStaleModsAsync(CancellationToken ct)
    {
        var results = new List<InstallResultDto>();
        foreach (var game in (await GetGamesAsync(refresh: false, ct)).Games)
        {
            if (WaitsConnector(game) && PrepareConnectorAsync is { } prepare)
            {
                var (success, message) = await prepare(game.GameId); // baixa e põe no jogo
                results.Add(new(success, success ? message : $"{game.DisplayName}: {message} O mod que está no jogo continua valendo.", null));
                continue;
            }

            foreach (var target in StaleTargets(game))
            {
                if (IsOpen(FindInstaller(game.GameId)))
                {
                    results.Add(new(false, $"Feche {game.DisplayName} para atualizar o mod dele.", null));
                    break;
                }

                try
                {
                    results.Add(await InstallModAsync(game.GameId, target.Id, ct));
                }
                catch (StudioException ex)
                {
                    results.Add(new(false, $"{game.DisplayName}: {ex.Message}", null));
                }
            }
        }

        return results;
    }

    /// <summary>Baixa o conector de um jogo e atualiza o mod nele (<see cref="ConnectorStudioService"/>).</summary>
    public Func<string, Task<ConnectorResultDto>>? PrepareConnectorAsync { get; set; }

    /// <summary>A situação do conector de um jogo.</summary>
    public Func<string, ConnectorStateDto?>? ConnectorOf { get; set; }

    // O jogo tem o mod (posto por um ModBridge que ainda o trazia dentro, ou por um conector anterior), e há um conector a baixar.
    private bool WaitsConnector(GameCardDto game) =>
        game.Install?.Targets.Any(t => t.InstalledModFile is not null) == true && ConnectorOf?.Invoke(game.GameId)?.Offer is not null;

    private static IReadOnlyList<GameTargetDto> StaleTargets(GameCardDto game)
    {
        if (game.Install is not { BundledModFile: not null } install)
        {
            return [];
        }

        // O Minecraft só chama de antigo o que é mais velho; depois de voltar de versão, o do jogo é mais novo.
        var many = game.GameId == MinecraftInstaller.Id;
        return [.. install.Targets.Where(t => t.InstalledModFile is not null && (many ? t.InstalledModVersion != install.BundledVersion : install.State == "outdated"))];
    }
}
