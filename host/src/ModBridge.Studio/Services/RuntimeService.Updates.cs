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
        [.. (await GetGamesAsync(refresh: false, ct)).Games.Where(g => StaleTargets(g).Count > 0)
            .Select(g => new UpdateModDto(g.GameId, g.DisplayName, IsOpen(FindInstaller(g.GameId))))];

    /// <summary>Põe o mod deste ModBridge em cada um deles. O que estiver aberto fica como está, e a mensagem diz.</summary>
    public async Task<IReadOnlyList<InstallResultDto>> UpdateStaleModsAsync(CancellationToken ct)
    {
        var results = new List<InstallResultDto>();
        foreach (var game in (await GetGamesAsync(refresh: false, ct)).Games)
        {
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
