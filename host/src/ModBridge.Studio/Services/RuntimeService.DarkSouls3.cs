using ModBridge.Installers;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>Dark Souls III na tela Jogar: imagem, pasta e arquivos da NVIDIA. O resto usa o fluxo comum (<c>games/*</c>).</summary>
internal sealed partial class RuntimeService
{
    private static DarkSouls3Installer DarkSouls3 =>
        GameInstallers.Find(DarkSouls3Installer.Id) as DarkSouls3Installer
        ?? throw new StudioException("Instalador do Dark Souls III não encontrado.");

    /// <summary><c>darksouls3/setMonitorPlay</c>.</summary>
    public async Task<InstallResultDto> SetDarkSouls3MonitorPlayAsync(MonitorPlayParams p, CancellationToken ct) =>
        await LoggedAsync(await DarkSouls3.SetMonitorPlayAsync(p.Frames, p.Dlss, p.OwnDlss, p.Latency, p.Fill, p.Sharpness, ct));

    /// <summary><c>darksouls3/findNvidia</c>.</summary>
    public async Task<InstallResultDto> FindDarkSouls3NvidiaAsync(string? directory, CancellationToken ct) =>
        await LoggedAsync(await DarkSouls3.FindNvidiaAsync(directory, ct));

    /// <summary>Guarda a pasta escolhida (nula = voltar a procurar na Steam).</summary>
    public async Task<InstallResultDto> SetDarkSouls3DirectoryAsync(string? directory, CancellationToken ct)
    {
        string? game = null;
        if (!string.IsNullOrWhiteSpace(directory))
        {
            game = await Task.Run(() => DarkSouls3.ResolveGameDirectory(directory), ct)
                   ?? throw new StudioException($"O {DarkSouls3Installer.GameExecutable} não está nessa pasta. Escolha a pasta do jogo, a que tem \"Game\" dentro.");
        }

        _settings.Update(s => s.DarkSouls3Directory = game ?? string.Empty);
        DarkSouls3.ChosenDirectory = game;
        return await LoggedAsync(new InstallResult(true, game is null ? "Procurando o Dark Souls III na Steam de novo." : $"Pasta do Dark Souls III: {game}", game));
    }

    private static DarkSouls3CardDto? SafeDarkSouls3Card(DarkSouls3Installer installer)
    {
        try
        {
            var d = installer.Inspect();
            return new DarkSouls3CardDto(
                d.GameDirectory,
                d.Chosen,
                d.GameSupported ? DarkSouls3Installer.SupportedGameVersion : d.GameFileVersion,
                d.GameSupported,
                DarkSouls3Installer.SupportedGameVersion,
                Camel(d.Files.ToString()),
                d.Foreign,
                d.Running,
                d.LastStart is { } s
                    ? new CyberpunkStartDto(new DateTimeOffset(s.At).ToUnixTimeMilliseconds(), s.On, s.Reason, s.VrOn, s.VrReason, s.LogFile)
                    : null,
                d.MissingNvidia,
                d.Conflicts,
                DarkSouls3Installer.OfflineNotice,
                installer.MonitorPlay,
                installer.FindSaves()?.Directory);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("detectar o Dark Souls III", ex);
            return null;
        }
    }
}
