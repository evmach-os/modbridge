using System.IO;
using System.Runtime.InteropServices;
using ModBridge.Installers;
using ModBridge.Scripting;
using ModBridge.Studio.Rpc;
using ModBridge.Studio.Settings;

namespace ModBridge.Studio.Services;

/// <summary>
/// O mod de cada jogo (<c>games/setMod</c>), abrir o jogo (<c>games/launch</c>, <c>--play</c>) e o atalho dele. O agente roda um
/// projeto por vez: o do jogo aberto, se ele tem um; senão, o projeto ativo.
/// </summary>
internal sealed partial class RuntimeService
{
    private string? WantedProject(StudioSettings settings) =>
        GameMods.Wanted(settings, Games.Where(g => g.Connected).Select(g => g.GameId).ToList(), AgentGame());

    private string? AgentGame()
    {
        var session = _agent?.SessionId;
        return session is null ? null : Games.FirstOrDefault(g => string.Equals(g.SessionId, session, StringComparison.Ordinal))?.GameId;
    }

    /// <summary>Falso se o agente roda num jogo que passou a usar outro mod (ou nenhum).</summary>
    private bool RunsWhereItShould(StudioSettings settings) =>
        AgentGame() is not { } game || PathUtil.SamePath(GameMods.For(settings, game), _agentProject);

    /// <summary>Um jogo abriu ou fechou: troca o projeto do agente se o mod daquele jogo é outro.</summary>
    private void FollowGames()
    {
        var settings = _settings.Current;
        if (settings.GameMods.Count > 0 && !PathUtil.SamePath(WantedProject(settings), _agentProject))
        {
            _ = EnsureAgentAsync();
        }
    }

    /// <summary>Escolhe o mod de um jogo (vazio = nenhum).</summary>
    public async Task<RuntimeStatusDto> SetGameModAsync(string gameId, string? directory)
    {
        var game = FindInstaller(gameId).GameId.ToLowerInvariant();
        var full = string.IsNullOrWhiteSpace(directory) ? string.Empty : NormalizeDirectory(directory) ?? throw new StudioException("Pasta inválida.");
        if (full.Length > 0 && !ScriptProject.IsProject(full))
        {
            throw new StudioException($"Este mod não está mais no computador: {full}");
        }

        _settings.Update(s => s.GameMods[game] = full);
        await EnsureAgentAsync();
        return GetStatus();
    }

    // ------------------------------------------------------------------ abrir o jogo

    /// <summary>Abre o jogo do jeito que o mod precisa (Skyrim pelo SKSE, os da Steam por ela).</summary>
    public async Task<InstallResultDto> LaunchGameAsync(string gameId, CancellationToken ct)
    {
        var found = FindInstaller(gameId);
        if (found is DllGameInstaller dll)
        {
            return await LoggedAsync(await Task.Run(dll.Launch, ct));
        }

        switch (found.GameId)
        {
            case CyberpunkInstaller.Id:
                return await LaunchCyberpunkAsync(ct);
            case SkyrimInstaller.Id:
                return await LaunchSkyrimAsync(ct);
            case MinecraftInstaller.Id:
                return await LoggedAsync(await Task.Run(MinecraftLauncher.Open, ct));
            case VRChatInstaller.Id:
                return await LoggedAsync(await Task.Run(() => MinecraftLauncher.Start("steam://rungameid/438100", "Abrindo o VRChat pela Steam…"), ct));
            default:
                throw new StudioException("Abra este jogo do jeito que você já abre: o ModBridge conecta sozinho.");
        }
    }

    /// <summary>
    /// O atalho do jogo (<c>--play</c>): instala ou atualiza o mod se for só isso que falta e abre. O que pede uma escolha da
    /// pessoa (SKSE, onde instalar) volta como erro, e a tela Jogar mostra.
    /// </summary>
    public async Task<InstallResultDto> PlayAsync(string gameId, CancellationToken ct)
    {
        var installer = FindInstaller(gameId);
        var status = await Task.Run(() => SafeDetect(installer), ct);
        var card = installer is CyberpunkInstaller cyberpunk ? await Task.Run(() => SafeCyberpunkCard(cyberpunk), ct) : null;
        var stale = card is null ? status.State is InstallState.Outdated or InstallState.GameFound : card.Files != "complete";
        if (installer is DllGameInstaller { AsksBeforeInstall: true } && status.State == InstallState.GameFound)
        {
            // Instalar muda algo fora do mod, como perder o online: quem decide é a pessoa, na tela Jogar.
            return new InstallResultDto(false, $"O mod não está em {installer.DisplayName}. Instale pela tela Jogar.", null);
        }

        if (stale && status.Targets.Count == 1 && SafeFindBundledMod(installer.GameId) is not null)
        {
            var result = await InstallModAsync(installer.GameId, status.Targets[0].Id, ct);
            if (!result.Success)
            {
                return result;
            }
        }

        return await LaunchGameAsync(installer.GameId, ct);
    }

    /// <summary>Os dois atalhos do programa: um só para jogar, outro para criar.</summary>
    public async Task<InstallResultDto> CreateAppShortcutsAsync()
    {
        foreach (var mode in new[] { StudioMode.Play, StudioMode.Studio })
        {
            WriteOnDesktop(StudioMode.AppName(mode), "--" + mode);
        }

        return await LoggedAsync(new InstallResult(true, "Atalhos criados na área de trabalho: ModBridge e ModBridge Studio.", null));
    }

    private static string WriteOnDesktop(string name, string arguments)
    {
        var file = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            string.Join("-", name.Split(Path.GetInvalidFileNameChars())) + ".lnk");
        try
        {
            ShortcutFile.Write(file, arguments, name);
            return file;
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new StudioException("Não foi possível criar o atalho: " + ex.Message);
        }
    }

    /// <summary>Atalho na área de trabalho que abre o jogo com as escolhas atuais, sem abrir a janela.</summary>
    public async Task<InstallResultDto> CreateShortcutAsync(string gameId)
    {
        var installer = FindInstaller(gameId);
        var vr = installer is CyberpunkInstaller cyberpunk && SafeCyberpunkCard(cyberpunk)?.VrEnabled == true;
        var name = installer.DisplayName + (vr ? " em VR" : string.Empty) + " (ModBridge)";
        var file = WriteOnDesktop(name, "--play " + installer.GameId);
        return await LoggedAsync(new InstallResult(true, $"Atalho criado na área de trabalho: {name}.", file));
    }
}

/// <summary>O programa que abre o Minecraft (o mod entra pelo perfil do Fabric escolhido nele).</summary>
internal static class MinecraftLauncher
{
    private const string StoreApp = "Microsoft.4297127D64EC6_8wekyb3d8bbwe";

    public static InstallResult Open()
    {
        var packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", StoreApp);
        if (Directory.Exists(packages))
        {
            return Start($@"shell:AppsFolder\{StoreApp}!Minecraft", Opened);
        }

        var classic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Minecraft Launcher", "MinecraftLauncher.exe");
        return File.Exists(classic)
            ? Start(classic, Opened)
            : new InstallResult(false, "Não achei o programa do Minecraft. Abra o jogo como você já abre: o ModBridge conecta sozinho.", null);
    }

    private const string Opened = "Abrindo o Minecraft. Escolha o perfil do Fabric e clique em Jogar.";

    public static InstallResult Start(string target, string message)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
            return new InstallResult(true, message, null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new InstallResult(false, "Não foi possível abrir o jogo: " + ex.Message, null);
        }
    }
}

/// <summary>Atalhos do Windows (<c>.lnk</c>) para este programa.</summary>
internal static class ShortcutFile
{
    public static void Write(string file, string arguments, string description)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("não achei o programa");
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("o Windows não oferece atalhos aqui");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic link = shell.CreateShortcut(file);
            link.TargetPath = exe;
            link.Arguments = arguments;
            link.Description = description;
            link.WorkingDirectory = Path.GetDirectoryName(exe);
            link.IconLocation = exe + ",0";
            link.Save();
            Marshal.FinalReleaseComObject(link);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }
}
