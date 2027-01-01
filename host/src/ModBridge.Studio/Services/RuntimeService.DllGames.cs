using System.IO;
using ModBridge.Installers;
using ModBridge.Runtime.Updates;
using ModBridge.Scripting;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>Os jogos que entram por DLL (<see cref="DllGameInstaller"/>) na tela Jogar: imagem, pasta e arquivos da NVIDIA. O resto usa o
/// fluxo comum (<c>games/*</c>).</summary>
internal sealed partial class RuntimeService
{
    private static DllGameInstaller DllGame(string gameId) =>
        GameInstallers.Find(gameId) as DllGameInstaller ?? throw new StudioException($"Instalador de {gameId} não encontrado.");

    private async Task<InstallResultDto> LoggedAsync(InstallResult result)
    {
        WriteLog(result.Success ? ScriptLogLevel.Info : ScriptLogLevel.Error, "jogos", result.Message);
        await RefreshMonitorQuietlyAsync();
        return new InstallResultDto(result.Success, result.Message, result.InstalledPath);
    }

    /// <summary><c>dllGame/setMonitorPlay</c>.</summary>
    public async Task<InstallResultDto> SetDllGameMonitorPlayAsync(DllGameMonitorParams p, CancellationToken ct) =>
        await LoggedAsync(await DllGame(p.GameId).SetMonitorPlayAsync(p.Frames, p.Dlss, p.OwnDlss, p.Latency, p.Fill, p.Sharpness, ct));

    /// <summary><c>dllGame/setVr</c>.</summary>
    public async Task<InstallResultDto> SetDllGameVrAsync(DllGameVrParams p, CancellationToken ct) =>
        await LoggedAsync(await DllGame(p.GameId).SetVrAsync(p.Enabled, ct));

    /// <summary><c>dllGame/setVrPlay</c>.</summary>
    public async Task<InstallResultDto> SetDllGameVrPlayAsync(DllGameVrPlayParams p, CancellationToken ct) =>
        await LoggedAsync(await DllGame(p.GameId).SetVrPlayAsync(p.Performance, p.WalkByHand, p.Hud, p.Frames, p.Dlss, p.OwnDlss, p.Latency, p.FollowBody, p.Sharpness, p.ManualReload, p.BodyItems, p.PalmByLook, p.KeepWeapon, ct));

    /// <summary><c>dllGame/setVrStart</c>.</summary>
    public async Task<InstallResultDto> SetDllGameVrStartAsync(DllGameVrStartParams p, CancellationToken ct) =>
        await LoggedAsync(await DllGame(p.GameId).SetVrStartAsync(p.ContinueLast, p.MenuOnMonitor, ct));

    /// <summary><c>dllGame/enterVr</c>.</summary>
    public async Task<InstallResultDto> EnterDllGameVrAsync(DllGameParams p, CancellationToken ct) => await LoggedAsync(await DllGame(p.GameId).EnterVrAsync(ct));

    private static DllGameVrDto? VrOf(DllGameInstaller installer)
    {
        if (!installer.HasVr)
        {
            return null;
        }

        var openXr = OpenXrRuntimes.Active();
        return new DllGameVrDto(installer.VrEnabled, openXr?.Name, openXr?.Exists ?? false, installer.VrPlay, installer.VrInProgress, installer.VrOneEye,
            installer.HasVrStart ? installer.VrStart : null);
    }

    /// <summary><c>dllGame/setChoice</c>.</summary>
    public async Task<InstallResultDto> SetDllGameChoiceAsync(DllGameChoiceParams p, CancellationToken ct) =>
        await LoggedAsync(await DllGame(p.GameId).SetChoiceAsync(p.Key, p.Value, ct));

    /// <summary><c>dllGame/findNvidia</c>.</summary>
    public async Task<InstallResultDto> FindDllGameNvidiaAsync(DllGameDirectoryParams p, CancellationToken ct) =>
        await LoggedAsync(await DllGame(p.GameId).FindNvidiaAsync(p.Directory, ct));

    /// <summary>O que falta de um fabricante neste jogo, e de onde vem.</summary>
    private static (VendorDownload From, IReadOnlyList<string> Missing) Vendor(DllGameInstaller installer, string vendor, string? file) => vendor switch
    {
        "nvidia" => (VendorDownload.Nvidia(), Only(installer.Inspect().MissingNvidia, file)),
        "intel" => (VendorDownload.Intel(), Only(installer.Inspect().MissingIntel, file)),
        _ => throw new StudioException("Fabricante desconhecido."),
    };

    private static IReadOnlyList<string> Only(IReadOnlyList<string> missing, string? file) => file is null ? missing : [.. missing.Where(name => name == file)];

    /// <summary><c>dllGame/vendorLicense</c>: nada é baixado além dela.</summary>
    public async Task<VendorLicenseDto> DllGameVendorLicenseAsync(DllGameVendorLicenseParams p, CancellationToken ct)
    {
        var (from, missing) = Vendor(DllGame(p.GameId), p.Vendor, p.File);
        using var _ = from;
        try
        {
            var (text, sha256) = await from.LicenseAsync(ct);
            return new VendorLicenseDto(text, sha256, from.Version, from.SizeOf(missing));
        }
        catch (UpdateException ex)
        {
            throw new StudioException(ex.Message);
        }
    }

    /// <summary><c>dllGame/downloadVendor</c>.</summary>
    public async Task<InstallResultDto> DownloadDllGameVendorAsync(DllGameVendorParams p, CancellationToken ct)
    {
        var installer = DllGame(p.GameId);
        var (from, missing) = Vendor(installer, p.Vendor, p.File);
        using var _ = from;
        try
        {
            await from.BringAsync(installer.DataDirectory, missing, p.License, ct);
            return await LoggedAsync(new InstallResult(true, "Arquivos prontos. Se o jogo estiver aberto, abra-o de novo.", installer.DataDirectory));
        }
        catch (UpdateException ex)
        {
            return await LoggedAsync(new InstallResult(false, ex.Message, null));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return await LoggedAsync(new InstallResult(false, "Não foi possível guardar os arquivos: " + ex.Message, null));
        }
    }

    /// <summary>Guarda a pasta escolhida (nula = voltar a procurar na Steam).</summary>
    public async Task<InstallResultDto> SetDllGameDirectoryAsync(DllGameDirectoryParams p, CancellationToken ct)
    {
        var installer = DllGame(p.GameId);
        string? game = null;
        if (!string.IsNullOrWhiteSpace(p.Directory))
        {
            game = await Task.Run(() => installer.ResolveGameDirectory(p.Directory), ct)
                   ?? throw new StudioException($"O {installer.Executable} não está nessa pasta. Escolha a pasta do jogo.");
        }

        _settings.Update(s => s.SetGameDirectory(installer.GameId, game));
        installer.ChosenDirectory = game;
        return await LoggedAsync(new InstallResult(true, game is null ? $"Procurando {installer.DisplayName} na Steam de novo." : $"Pasta de {installer.DisplayName}: {game}", game));
    }

    private static DllGameCardDto? SafeDllGameCard(DllGameInstaller installer)
    {
        try
        {
            var d = installer.Inspect();
            return new DllGameCardDto(
                d.GameDirectory,
                d.Chosen,
                installer.KnownAs(d.GameFileVersion) ?? d.GameFileVersion,
                d.GameSupported,
                installer.KnownVersion,
                Camel(d.Files.ToString()),
                d.Foreign,
                d.Running,
                d.LastStart is { } s
                    ? new ModStartDto(new DateTimeOffset(s.At).ToUnixTimeMilliseconds(), s.On, s.Reason, s.VrOn, s.VrReason, s.LogFile)
                    : null,
                d.MissingNvidia,
                d.Conflicts.Select(c => new ModConflictDto(c.Name, c.Text, c.Files)).ToList(),
                installer.Notice,
                installer.AsksBeforeInstall,
                installer.MonitorPlay,
                installer.FindSaves()?.Directory,
                installer.Choices,
                installer.Chosen,
                installer.Screen,
                VrOf(installer),
                d.NotLoaded,
                installer.GameDlss,
                d.Built,
                d.MissingIntel,
                installer.Card);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("detectar " + installer.DisplayName, ex);
            return null;
        }
    }
}
