using System.IO;
using ModBridge.Studio.Settings;

namespace ModBridge.Studio.Services;

/// <summary>Qual mod roda em cada jogo (<see cref="StudioSettings.GameMods"/>).</summary>
internal static class GameMods
{
    /// <summary>O mod do jogo: o escolhido para ele (nulo se a escolha é "nenhum") ou, sem escolha, o projeto ativo.</summary>
    internal static string? For(StudioSettings settings, string game) =>
        settings.GameMods.TryGetValue((game ?? string.Empty).Trim().ToLowerInvariant(), out var chosen)
            ? Directory(chosen)
            : Directory(settings.ActiveProject);

    /// <summary>O projeto que deve rodar com estes jogos abertos. <paramref name="current"/> = o jogo em que o agente já roda.</summary>
    internal static string? Wanted(StudioSettings settings, IReadOnlyList<string> connected, string? current)
    {
        foreach (var game in connected.OrderByDescending(g => string.Equals(g, current, StringComparison.OrdinalIgnoreCase)))
        {
            if (For(settings, game) is { } project)
            {
                return project;
            }
        }

        return Directory(settings.ActiveProject);
    }

    private static string? Directory(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));
}
