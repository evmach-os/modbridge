using ModBridge.Installers;
using ModBridge.Scripting;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>
/// Skyrim no painel "Jogos e mods" (docs/propostas/PLANO-SKYRIM.md §4 e §7): SKSE com o aceite do usuário (pedido no
/// front-end, como o ViGEmBus), <c>bAlwaysActive</c> e "Abrir com SKSE". Instalar/remover o ModBridge usa o fluxo comum
/// (<c>games/install</c> / <c>games/uninstall</c>).
/// </summary>
internal sealed partial class RuntimeService
{
    private static SkyrimInstaller Skyrim =>
        GameInstallers.Find(SkyrimInstaller.Id) as SkyrimInstaller
        ?? throw new StudioException("Instalador do Skyrim não encontrado.");

    /// <summary>Põe os avatares do usuário de volta no <c>ModBridge.esp</c> (painel Blender); nulo = nenhum.</summary>
    public Func<CancellationToken, Task<InstallResult?>>? ReapplySkyrimAvatars { get; set; }

    /// <summary>O mod acabou de ser instalado com o .esp do pacote: os avatares do usuário entram de novo. Falha só avisa.</summary>
    private async Task ReapplyAvatarsQuietlyAsync(CancellationToken ct)
    {
        try
        {
            if (ReapplySkyrimAvatars is { } reapply && await reapply(ct) is { } result)
            {
                WriteLog(result.Success ? ScriptLogLevel.Info : ScriptLogLevel.Warning, "jogos", result.Message);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            WriteLog(ScriptLogLevel.Warning, "jogos", "Os seus avatares não voltaram para o ModBridge.esp: " + JsonRpcHost.Describe(ex)
                + " Use \"Copiar para o jogo\" no painel Blender.");
        }
    }

    /// <summary>Instala o SKSE64 (<c>archive</c> = arquivo oficial; <c>bundled</c> = build do código-fonte que vem no pacote).</summary>
    public async Task<InstallResultDto> InstallSkseAsync(string source, string? archivePath, CancellationToken ct)
    {
        var kind = string.Equals(source, "bundled", StringComparison.OrdinalIgnoreCase) ? SkseSource.Bundled : SkseSource.Archive;
        WriteLog(ScriptLogLevel.Info, "jogos", kind == SkseSource.Bundled
            ? "Instalando o SKSE64 (build do código-fonte oficial que vem no ModBridge)..."
            : $"Instalando o SKSE64 a partir de {archivePath ?? "o arquivo oficial achado em Downloads"}...");
        InstallResult result;
        try
        {
            result = await Skyrim.InstallSkseAsync(kind, archivePath, null, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not StudioException)
        {
            throw new StudioException("Falha ao instalar o SKSE: " + JsonRpcHost.Describe(ex));
        }

        WriteLog(result.Success ? ScriptLogLevel.Info : ScriptLogLevel.Error, "jogos", result.Message);
        await RefreshMonitorQuietlyAsync();
        return new InstallResultDto(result.Success, result.Message, result.InstalledPath);
    }

    /// <summary>Liga/desliga <c>bAlwaysActive=1</c> no SkyrimCustom.ini.</summary>
    public async Task<InstallResultDto> SetSkyrimAlwaysActiveAsync(bool enabled, CancellationToken ct)
    {
        var result = await Skyrim.SetAlwaysActiveAsync(enabled, null, ct);
        WriteLog(result.Success ? ScriptLogLevel.Info : ScriptLogLevel.Error, "jogos", result.Message);
        return new InstallResultDto(result.Success, result.Message, result.InstalledPath);
    }

    /// <summary>
    /// "Permitir pela área de trabalho remota": guarda a escolha nas configurações do Studio (volta ao reinstalar o mod) e grava
    /// <c>[game] allow_remote_desktop</c> no ModBridge.toml instalado.
    /// </summary>
    public async Task<InstallResultDto> SetSkyrimAllowRemoteDesktopAsync(bool enabled, CancellationToken ct)
    {
        _settings.Update(s => s.SkyrimAllowRemoteDesktop = enabled);
        var result = await Skyrim.SetAllowRemoteDesktopAsync(enabled, null, ct);
        if (!result.Success && !Skyrim.Inspect().ModInstalled)
        {
            // Sem o mod no jogo, a escolha fica guardada e vale ao instalar.
            result = new InstallResult(true, result.Message, null);
        }

        WriteLog(result.Success ? ScriptLogLevel.Info : ScriptLogLevel.Error, "jogos", result.Message);
        return new InstallResultDto(result.Success, result.Message, result.InstalledPath);
    }

    /// <summary>O mod acabou de ser instalado: a escolha do Studio sobre a área de trabalho remota volta ao ModBridge.toml.</summary>
    private async Task ReapplyRemoteDesktopQuietlyAsync(CancellationToken ct)
    {
        if (_settings.Current.SkyrimAllowRemoteDesktop is not { } allow)
        {
            return;
        }

        var result = await Skyrim.SetAllowRemoteDesktopAsync(allow, null, ct);
        if (!result.Success)
        {
            WriteLog(ScriptLogLevel.Warning, "jogos", result.Message);
        }
    }

    /// <summary>Abre o Skyrim pelo <c>skse64_loader.exe</c>.</summary>
    public async Task<InstallResultDto> LaunchSkyrimAsync(CancellationToken ct)
    {
        var result = await Task.Run(() => Skyrim.LaunchWithSkse(), ct);
        WriteLog(result.Success ? ScriptLogLevel.Info : ScriptLogLevel.Error, "jogos", result.Message);
        return new InstallResultDto(result.Success, result.Message, result.InstalledPath);
    }

    private SkyrimCardDto? SafeSkyrimCard(SkyrimInstaller installer)
    {
        try
        {
            var d = installer.Inspect();
            return new SkyrimCardDto(
                d.GameDirectory,
                d.GameVersion,
                SkyrimInstaller.SupportedGameVersion,
                d.GameSupported,
                Camel(d.Store.ToString()),
                Camel(d.Skse.ToString()),
                d.SkseVersion,
                SkyrimInstaller.SupportedSkseVersion,
                d.SkseInstalledByModBridge,
                d.SkseArchives,
                SkyrimInstaller.SkseArchiveName,
                SkyrimInstaller.SkseNexusUrl,
                d.BundledSkse is not null,
                d.BundledSkseHasScripts,
                d.PluginActive,
                d.PluginsFile,
                d.AlwaysActive,
                d.AlwaysActiveFile,
                d.CanLaunch,
                _settings.Current.SkyrimAllowRemoteDesktop ?? installer.GetAllowRemoteDesktop(d.GameDirectory),
                SkyrimInstaller.IsRemoteSession());
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("detectar o Skyrim", ex);
            return null;
        }
    }
}
