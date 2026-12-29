using System.Diagnostics;
using System.IO;
using ModBridge.Installers;
using ModBridge.Runtime;
using ModBridge.Scripting;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>
/// Cyberpunk 2077 no painel "Jogos e mods": VR ou monitor, pasta do jogo e abrir. Instalar,
/// atualizar, reparar e remover usam o fluxo comum (<c>games/install</c> / <c>games/uninstall</c>).
/// </summary>
internal sealed partial class RuntimeService
{
    private static CyberpunkInstaller Cyberpunk =>
        GameInstallers.Find(CyberpunkInstaller.Id) as CyberpunkInstaller
        ?? throw new StudioException("Instalador do Cyberpunk não encontrado.");

    /// <summary>Escolhe VR ou monitor (<c>vr.toml</c>).</summary>
    public async Task<InstallResultDto> SetCyberpunkVrAsync(bool vr, CancellationToken ct) =>
        await LoggedAsync(await Cyberpunk.SetVrAsync(vr, ct));

    /// <summary>Muda como o VR começa (<c>[start]</c> do <c>vr.toml</c>).</summary>
    public async Task<InstallResultDto> SetCyberpunkVrStartAsync(CyberpunkVrStartParams p, CancellationToken ct) =>
        await LoggedAsync(await Cyberpunk.SetVrStartAsync(
            s => s with { ContinueLast = p.ContinueLast ?? s.ContinueLast, MenuOnMonitor = p.MenuOnMonitor ?? s.MenuOnMonitor }, ct));

    /// <summary>Muda como se joga em VR (<c>[stereo]</c> e <c>[comfort]</c> do <c>vr.toml</c>).</summary>
    public async Task<InstallResultDto> SetCyberpunkVrPlayAsync(CyberpunkVrPlayParams p, CancellationToken ct) =>
        await LoggedAsync(await Cyberpunk.SetVrPlayAsync(p.Performance, p.WalkByHand, p.Hud, p.Frames, p.Dlss, p.OwnDlss, p.Latency, p.FollowBody, p.Sharpness, p.ManualReload, p.BodyItems, p.PalmByLook, p.KeepWeapon, ct));

    /// <summary><c>cyberpunk/setMonitorPlay</c>.</summary>
    public async Task<InstallResultDto> SetCyberpunkMonitorPlayAsync(MonitorPlayParams p, CancellationToken ct) =>
        await LoggedAsync(await Cyberpunk.SetMonitorPlayAsync(p.Frames, p.Dlss, p.OwnDlss, p.Latency, p.Sharpness, ct));

    /// <summary>Volta ao VR com o jogo aberto.</summary>
    public async Task<InstallResultDto> EnterCyberpunkVrAsync(CancellationToken ct) => await LoggedAsync(await Cyberpunk.EnterVrAsync(ct));

    private static readonly TimeSpan s_headsetLimit = TimeSpan.FromSeconds(8);

    /// <summary>
    /// Há um headset conectado? Pergunta ao programa de VR num processo à parte. Só ao Virtual Desktop: perguntar aos outros abriria o
    /// programa deles na tela.
    /// </summary>
    public async Task<VrHeadsetDto> FindHeadsetAsync(CancellationToken ct)
    {
        var unknown = new VrHeadsetDto("unknown", null);
        if (OpenXrRuntimes.Active() is not { Exists: true, Asks: true } || BridgeLocator.FindBridgeExe() is not { } exe)
        {
            return unknown;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(s_headsetLimit);
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(exe, "--vr-headset")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8,
            },
        };
        try
        {
            process.Start();
            var lines = (await process.StandardOutput.ReadToEndAsync(limit.Token)).Split('\n', StringSplitOptions.TrimEntries);
            return lines[0] switch
            {
                "connected" => new VrHeadsetDto("connected", lines.ElementAtOrDefault(2)),
                "missing" => new VrHeadsetDto("missing", null),
                _ => unknown,
            };
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.ComponentModel.Win32Exception or IOException)
        {
            try
            {
                process.Kill();
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // nem chegou a abrir, ou já fechou
            }

            return unknown;
        }
    }

    /// <summary>Abre o jogo.</summary>
    public async Task<InstallResultDto> LaunchCyberpunkAsync(CancellationToken ct) =>
        await LoggedAsync(await Task.Run(Cyberpunk.Launch, ct));

    /// <summary>Guarda a pasta escolhida (nula = voltar a procurar na Steam).</summary>
    public async Task<InstallResultDto> SetCyberpunkDirectoryAsync(string? directory, CancellationToken ct)
    {
        string? game = null;
        if (!string.IsNullOrWhiteSpace(directory))
        {
            game = await Task.Run(() => Cyberpunk.ResolveGameDirectory(directory), ct)
                   ?? throw new StudioException($"O {CyberpunkInstaller.GameExecutable} não está nessa pasta. Escolha a pasta do jogo, a que tem \"bin\" dentro.");
        }

        _settings.Update(s => s.CyberpunkDirectory = game ?? string.Empty);
        Cyberpunk.ChosenDirectory = game;
        return await LoggedAsync(new InstallResult(true, game is null ? "Procurando o Cyberpunk na Steam de novo." : $"Pasta do Cyberpunk: {game}", game));
    }

    private async Task<InstallResultDto> LoggedAsync(InstallResult result)
    {
        WriteLog(result.Success ? ScriptLogLevel.Info : ScriptLogLevel.Error, "jogos", result.Message);
        await RefreshMonitorQuietlyAsync();
        return new InstallResultDto(result.Success, result.Message, result.InstalledPath);
    }

    private static CyberpunkCardDto? SafeCyberpunkCard(CyberpunkInstaller installer)
    {
        try
        {
            var d = installer.Inspect();
            var start = installer.VrStart;
            var play = installer.VrPlay;
            return new CyberpunkCardDto(
                d.GameDirectory,
                d.Chosen,
                d.GameVersion ?? d.GameFileVersion,
                d.GameSupported,
                Camel(d.Files.ToString()),
                d.Foreign,
                d.VrEnabled,
                d.OpenXr?.Name,
                d.OpenXr?.Exists ?? false,
                d.Conflicts.Select(c => new CyberpunkConflictDto(c.Name, c.Text, c.Files)).ToList(),
                d.Running,
                d.NotLoaded,
                d.LastStart is { } s
                    ? new CyberpunkStartDto(new DateTimeOffset(s.At).ToUnixTimeMilliseconds(), s.On, s.Reason, s.VrOn, s.VrReason, s.LogFile)
                    : null,
                start.ContinueLast,
                start.MenuOnMonitor,
                d.People,
                play.Performance,
                play.WalkByHand,
                play.Hud,
                play.Frames,
                play.Dlss,
                play.OwnDlss,
                play.Sharpness,
                play.Latency,
                installer.MonitorPlay,
                play.FollowBody,
                play.ManualReload,
                play.BodyItems,
                play.PalmByLook,
                play.KeepWeapon);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("detectar o Cyberpunk", ex);
            return null;
        }
    }
}
