using System.IO;
using ModBridge.AiFiles;
using ModBridge.Runtime;
using ModBridge.Scripting;
using ModBridge.Studio.Services;

namespace ModBridge.Studio.Rpc;

/// <summary>Os mods da pessoa, vistos sem abrir o editor: <c>mods/list</c> e <c>mods/useReady</c>; e o mod e o atalho de cada jogo.</summary>
internal sealed partial class StudioRpc
{
    /// <summary>Onde ficam os mods criados no modo jogar (cada um é um projeto comum, que o Studio também abre).</summary>
    private static string ModsDirectory => ModBridgeHome.PathOf("mods");

    private void RegisterMods()
    {
        _rpc.Handle<IReadOnlyList<ModDto>>("mods/list", _ => Task.Run(ListMods));
        _rpc.Handle<NativeIdParams, ModDto>("mods/useReady", UseReadyAsync);
        _rpc.Handle<GameModParams, RuntimeStatusDto>("games/setMod", (p, _) => _runtime.SetGameModAsync(p.GameId, p.Directory));
        _rpc.Handle<GameIdParams, InstallResultDto>("games/launch", (p, ct) => _runtime.LaunchGameAsync(p.GameId, ct));
        _rpc.Handle<InstallResultDto>("app/shortcuts", _ => _runtime.CreateAppShortcutsAsync());
        _rpc.Handle<GameIdParams, InstallResultDto>("games/shortcut", (p, _) => _runtime.CreateShortcutAsync(p.GameId));
    }

    private IReadOnlyList<ModDto> ListMods()
    {
        var settings = _settings.Current;
        var folders = Directory.Exists(ModsDirectory) ? Directory.GetDirectories(ModsDirectory) : [];
        return settings.GameMods.Values.Append(settings.ActiveProject).Concat(settings.RecentProjects).Concat(folders)
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => Path.TrimEndingDirectorySeparator(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(DescribeMod)
            .OfType<ModDto>()
            .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Nulo se a pasta sumiu ou não é um projeto legível.</summary>
    private static ModDto? DescribeMod(string directory)
    {
        try
        {
            if (!ScriptProject.IsProject(directory))
            {
                return null;
            }

            var project = ScriptProject.Load(directory);
            var native = project.Native?.Info;
            // "geral" no guia de IA = serve em qualquer jogo.
            IReadOnlyList<string> games = native is not null
                ? native.Titles.Keys.Select(k => k.ToLowerInvariant()).ToList()
                : GameGuide.Normalize(GameGuide.DetectFromCode(directory)) is { } game && game != GameGuide.Generic ? [game] : [];
            return new ModDto(
                directory,
                project.Manifest.Name,
                native?.Description ?? project.Manifest.Description,
                games,
                native?.Id,
                native?.Version,
                native?.RequiresAi ?? false,
                project.OptionDefinitions.Count,
                project.OptionDefinitions.Any(o => o.Key == "cyberpunkAparencia"));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>O pronto entra nos mods da pessoa: um projeto vazio ligado a ele. De novo o mesmo = o que já existe.</summary>
    private async Task<ModDto> UseReadyAsync(NativeIdParams p, CancellationToken ct)
    {
        var native = await Task.Run(() => Natives.Get(p.Id), ct);
        await EnsureAiForNativeAsync(native, ct);
        return await Task.Run(
            () =>
            {
                if (ListMods().FirstOrDefault(m => string.Equals(m.Ready, native.Info.Id, StringComparison.OrdinalIgnoreCase)) is { } known)
                {
                    return known;
                }

                try
                {
                    var directory = Path.Combine(ModsDirectory, native.Info.Id);
                    for (var i = 2; Directory.Exists(directory); i++)
                    {
                        directory = Path.Combine(ModsDirectory, $"{native.Info.Id}-{i}");
                    }

                    NativeProjects.Link(ScriptProject.Create(directory, native.Info.Title, native.Info.Description), native.Info.Id);
                    return DescribeMod(directory) ?? throw new StudioException("O mod foi criado, mas não pôde ser lido.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    throw new StudioException("Não foi possível adicionar o mod: " + ex.Message);
                }
            },
            ct);
    }
}
