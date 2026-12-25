using System.Diagnostics;
using ModBridge.Installers;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>
/// Detecção, SKSE, instalação e remoção do ModBridge no Skyrim contra pastas falsas (Steam, biblioteca, pasta do jogo,
/// %LOCALAPPDATA%, Documentos e Downloads temporários). Nada toca a instalação real do jogo.
/// </summary>
public sealed class SkyrimInstallerTests : IDisposable
{
    private readonly string _root;
    private readonly string _steam;
    private readonly string _library;
    private readonly string _game;
    private readonly string _localAppData;
    private readonly string _documents;
    private readonly string _downloads;
    private readonly string _payload;
    private readonly string _bundledSkse;
    private readonly List<ProcessStartInfo> _started = [];
    private bool _steamFound = true;
    private bool _payloadFound = true;
    private bool _bundledSkseFound = true;

    public SkyrimInstallerTests()
    {
        _root = TestUtil.NewTempDirectory("skyrim");
        _steam = Path.Combine(_root, "Steam");
        _library = Path.Combine(_root, "SteamLibrary");
        _game = Path.Combine(_library, "steamapps", "common", "Skyrim Special Edition");
        _localAppData = Path.Combine(_root, "LocalAppData");
        _documents = Path.Combine(_root, "Documents");
        _downloads = Path.Combine(_root, "Downloads");
        _payload = Path.Combine(_root, "dist");
        _bundledSkse = Path.Combine(_root, "skse-dist");

        Directory.CreateDirectory(Path.Combine(_steam, "steamapps"));
        Directory.CreateDirectory(_downloads);
        var libraryVdf = _library.Replace(@"\", @"\\", StringComparison.Ordinal);
        File.WriteAllText(
            Path.Combine(_steam, "steamapps", "libraryfolders.vdf"),
            $$"""
              "libraryfolders"
              {
                  "0" { "path" "{{_steam.Replace(@"\", @"\\", StringComparison.Ordinal)}}" "apps" { "228980" "1" } }
                  "1" { "path" "{{libraryVdf}}" "apps" { "489830" "1" } }
              }
              """);
    }

    public void Dispose() => TestUtil.TryDelete(_root);

    // ------------------------------------------------------------------ montagem das pastas falsas

    /// <summary>Lê a "versão" de um arquivo falso: conteúdo <c>ver:1.7.104.0</c>.</summary>
    private static string? FakeVersion(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var text = File.ReadAllText(path);
        return text.StartsWith("ver:", StringComparison.Ordinal) ? text[4..].Trim() : null;
    }

    private SkyrimInstaller NewInstaller() => new(new SkyrimInstallerOptions
    {
        SteamDirectoryLocator = () => _steamFound ? _steam : null,
        FileVersionReader = FakeVersion,
        BundledPayloadLocator = () => _payloadFound ? _payload : null,
        BundledSkseLocator = () => _bundledSkseFound ? _bundledSkse : null,
        LocalAppDataDirectory = _localAppData,
        DocumentsDirectory = _documents,
        DownloadDirectories = [_downloads],
        ProcessStarter = psi =>
        {
            _started.Add(psi);
            return true;
        },
    });

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private void CreateGame(string version = "1.7.104.0", string storeMarker = "steam_api64.dll", string? installDir = null)
    {
        var dir = installDir is null ? _game : Path.Combine(_library, "steamapps", "common", installDir);
        Write(Path.Combine(dir, "SkyrimSE.exe"), "ver:" + version);
        Write(Path.Combine(dir, storeMarker), "x");
        Directory.CreateDirectory(Path.Combine(dir, "Data"));
        Write(Path.Combine(dir, "Data", "Skyrim.esm"), "vanilla");
    }

    private static void CreateSkse(string dir, string runtimeDll = "skse64_1_7_104.dll", string version = "0, 2, 3, 1", bool scripts = true)
    {
        Write(Path.Combine(dir, "skse64_loader.exe"), "loader");
        Write(Path.Combine(dir, runtimeDll), "ver:" + version);
        if (scripts)
        {
            Write(Path.Combine(dir, "Data", "Scripts", "Form.pex"), "skse form");
            Write(Path.Combine(dir, "Data", "Scripts", "Source", "Form.psc"), "skse form src");
        }
    }

    private void CreatePayload(string dllVersion = "0.4.0.0", string esp = "esp v1")
    {
        Write(Path.Combine(_payload, "Data", "SKSE", "Plugins", "ModBridge.dll"), "ver:" + dllVersion);
        Write(Path.Combine(_payload, "Data", "SKSE", "Plugins", "ModBridge.toml"), "[bridge]\n");
        Write(Path.Combine(_payload, "Data", "Scripts", "MB_Native.pex"), "pex");
        Write(Path.Combine(_payload, "Data", "ModBridge.esp"), esp);
        Write(Path.Combine(_payload, "Data", "Meshes", "ModBridge", "avatar.nif"), "nif");
    }

    private string PluginsTxt => Path.Combine(_localAppData, "Skyrim Special Edition", "Plugins.txt");

    private string CustomIni => Path.Combine(_documents, "My Games", "Skyrim Special Edition", "SkyrimCustom.ini");

    private async Task<GameInstallTarget> InstallReadyAsync(SkyrimInstaller installer)
    {
        CreateGame();
        CreateSkse(_game);
        CreatePayload();
        var status = installer.Detect();
        Assert.Equal(InstallState.GameFound, status.State);
        var target = Assert.Single(status.Targets);
        var result = await installer.InstallAsync(target, _payload, TestUtil.Ct);
        Assert.True(result.Success, result.Message);
        return target;
    }

    // ------------------------------------------------------------------ detecção

    [Fact]
    public void Detect_NoSteam_NotDetected()
    {
        _steamFound = false;

        var status = NewInstaller().Detect();

        Assert.Equal(InstallState.NotDetected, status.State);
        Assert.Empty(status.Targets);
        Assert.Contains("Steam", status.Message);
    }

    [Fact]
    public void Detect_GameInSecondLibrary_NoSkse_LoaderMissing_OffersSources()
    {
        CreateGame();
        Write(Path.Combine(_downloads, "skse64_2_03_01.7z"), "7z");
        CreateSkse(_bundledSkse);

        var installer = NewInstaller();
        var status = installer.Detect();
        var d = installer.Inspect();

        Assert.Equal(InstallState.LoaderMissing, status.State);
        Assert.Empty(status.Targets);
        Assert.Contains("SKSE64", status.Message);
        Assert.Contains("skse64_2_03_01.7z", status.Message);
        Assert.Contains("código-fonte oficial", status.Message);
        Assert.Equal(SkyrimInstaller.SkseNexusUrl, status.HelpUrl);
        Assert.Equal(_game, d.GameDirectory);
        Assert.Equal("1.7.104", d.GameVersion);
        Assert.Equal(SkyrimStore.Steam, d.Store);
        Assert.True(d.GameSupported);
        Assert.Equal(SkseState.Missing, d.Skse);
        Assert.Equal(Path.Combine(_downloads, "skse64_2_03_01.7z"), Assert.Single(d.SkseArchives));
        Assert.True(d.BundledSkseHasScripts);
    }

    [Fact]
    public void Detect_UsesInstallDirFromAppManifest()
    {
        CreateGame(installDir: "Skyrim SE Custom");
        Write(
            Path.Combine(_library, "steamapps", "appmanifest_489830.acf"),
            "\"AppState\"\n{\n  \"appid\" \"489830\"\n  \"installdir\" \"Skyrim SE Custom\"\n}\n");

        var d = NewInstaller().Inspect();

        Assert.Equal(Path.Combine(_library, "steamapps", "common", "Skyrim SE Custom"), d.GameDirectory);
    }

    [Fact]
    public void Detect_OtherGameVersion_UnsupportedVersion_WithExactMessage()
    {
        CreateGame(version: "1.6.1170.0");
        CreateSkse(_game);

        var status = NewInstaller().Detect();

        Assert.Equal(InstallState.UnsupportedVersion, status.State);
        Assert.StartsWith("Skyrim 1.6.1170 ainda não suportado (ModBridge suporta 1.7.104).", status.Message);
        Assert.Empty(status.Targets);
    }

    [Theory]
    [InlineData("Galaxy64.dll", "GOG")]
    [InlineData("EOSSDK-Win64-Shipping.dll", "Epic")]
    [InlineData("appxmanifest.xml", "Microsoft Store")]
    public void Detect_OtherStores_NotSupported(string marker, string expected)
    {
        CreateGame(storeMarker: marker);

        var status = NewInstaller().Detect(_game);

        Assert.Equal(InstallState.UnsupportedVersion, status.State);
        Assert.Contains(expected, status.Message);
        Assert.Contains("não suportado", status.Message);
    }

    [Fact]
    public void Detect_ExplicitLibraryFolder_FindsGame()
    {
        CreateGame();

        var d = NewInstaller().Inspect(_library);

        Assert.Equal(_game, d.GameDirectory);
    }

    [Fact]
    public void Detect_SkseForOtherRuntime_LoaderMissing()
    {
        CreateGame();
        CreateSkse(_game, runtimeDll: "skse64_1_6_1170.dll", version: "0, 2, 2, 6");

        var installer = NewInstaller();
        var status = installer.Detect();

        Assert.Equal(InstallState.LoaderMissing, status.State);
        Assert.Contains("outra versão do jogo (1.6.1170)", status.Message);
        Assert.Equal(SkseState.OtherRuntime, installer.Inspect().Skse);
    }

    [Fact]
    public void Detect_SkseInstalled_GameFound_WithTarget()
    {
        CreateGame();
        CreateSkse(_game);
        CreatePayload();

        var installer = NewInstaller();
        var status = installer.Detect();

        Assert.Equal(InstallState.GameFound, status.State);
        var target = Assert.Single(status.Targets);
        Assert.Equal(SkyrimInstaller.TargetId, target.Id);
        Assert.Equal(Path.Combine(_game, "Data"), target.ModsDirectory);
        Assert.Equal("SKSE 2.3.1", target.LoaderVersion);
        Assert.Equal("1.7.104", target.GameVersion);
        Assert.Equal("0.4.0", status.BundledVersion);
        Assert.True(installer.Inspect().CanLaunch);
    }

    [Theory]
    [InlineData("0, 2, 3, 1", "2.3.1")]
    [InlineData("0.2.3.1", "2.3.1")]
    [InlineData("2.3.1", "2.3.1")]
    [InlineData(null, null)]
    public void NormalizeSkseVersion(string? raw, string? expected) =>
        Assert.Equal(expected, SkyrimInstaller.NormalizeSkseVersion(raw));

    // ------------------------------------------------------------------ instalar / remover o ModBridge

    [Fact]
    public async Task Install_CopiesFiles_ActivatesPluginOnce_WritesManifest()
    {
        Write(PluginsTxt, "# This file is used by Skyrim to keep track of your downloaded content.\r\n*Outro.esp\r\nModBridge.esp\r\n");
        var installer = NewInstaller();

        await InstallReadyAsync(installer);

        Assert.True(File.Exists(Path.Combine(_game, "Data", "SKSE", "Plugins", "ModBridge.dll")));
        Assert.True(File.Exists(Path.Combine(_game, "Data", "SKSE", "Plugins", "ModBridge.toml")));
        Assert.True(File.Exists(Path.Combine(_game, "Data", "Scripts", "MB_Native.pex")));
        Assert.True(File.Exists(Path.Combine(_game, "Data", "ModBridge.esp")));
        Assert.True(File.Exists(Path.Combine(_game, "Data", "Meshes", "ModBridge", "avatar.nif")));
        Assert.True(File.Exists(Path.Combine(_game, "Data", "SKSE", "ModBridge", "install.json")));

        var lines = File.ReadAllLines(PluginsTxt);
        Assert.Equal(1, lines.Count(l => l.Contains("ModBridge.esp", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains("*ModBridge.esp", lines);
        Assert.Contains("*Outro.esp", lines);

        var status = installer.Detect();
        Assert.Equal(InstallState.Installed, status.State);
        Assert.Equal("0.4.0", status.InstalledVersion);
        Assert.True(installer.Inspect().PluginActive);

        // Instalar de novo não duplica a linha.
        await installer.InstallAsync(status.Targets[0], _payload, TestUtil.Ct);
        Assert.Equal(1, File.ReadAllLines(PluginsTxt).Count(l => l.Contains("ModBridge.esp", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Install_FromDevelopmentDist_IncludesAvatars_WithoutPreviewsOrSnippets()
    {
        CreateGame();
        CreateSkse(_game);
        CreatePayload();
        var avatar = Path.Combine(_payload, "avatar");
        Write(Path.Combine(avatar, "meshes", "modbridge", "avatar", "lucy", "lucy.nif"), "nif");
        Write(Path.Combine(avatar, "meshes", "modbridge", "avatar", "lucy", "lucy.physics.json"), "{}");
        Write(Path.Combine(avatar, "meshes", "modbridge", "avatar", "lucy", "lucy.preview.png"), "png");
        Write(Path.Combine(avatar, "textures", "modbridge", "avatar", "lucy", "vestido.dds"), "dds");
        Write(Path.Combine(avatar, "mb-avatar", "lucy.esp.toml"), "toml");

        await InstallReadyAsync(NewInstaller());

        var data = Path.Combine(_game, "Data");
        Assert.True(File.Exists(Path.Combine(data, "Meshes", "modbridge", "avatar", "lucy", "lucy.nif")));
        Assert.True(File.Exists(Path.Combine(data, "Meshes", "modbridge", "avatar", "lucy", "lucy.physics.json")));
        Assert.True(File.Exists(Path.Combine(data, "Textures", "modbridge", "avatar", "lucy", "vestido.dds")));
        Assert.Empty(Directory.EnumerateFiles(data, "*.png", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(data, "*.esp.toml", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Detect_PayloadChanged_Outdated_ThenUpdateRemovesOldFiles()
    {
        var installer = NewInstaller();
        var target = await InstallReadyAsync(installer);

        File.Delete(Path.Combine(_payload, "Data", "Meshes", "ModBridge", "avatar.nif"));
        CreatePayloadFileChange();
        Assert.Equal(InstallState.Outdated, installer.Detect().State);

        var result = await installer.InstallAsync(target, _payload, TestUtil.Ct);

        Assert.True(result.Success, result.Message);
        Assert.Equal(InstallState.Installed, installer.Detect().State);
        Assert.False(File.Exists(Path.Combine(_game, "Data", "Meshes", "ModBridge", "avatar.nif")));
        Assert.False(Directory.Exists(Path.Combine(_game, "Data", "Meshes")));
        Assert.Equal("esp v2", File.ReadAllText(Path.Combine(_game, "Data", "ModBridge.esp")));
    }

    [Fact]
    public async Task AllowRemoteDesktop_WrittenToToml_SurvivesUpdate_LegacyDevKeyRead()
    {
        var installer = NewInstaller();
        var target = await InstallReadyAsync(installer);
        var toml = Path.Combine(_game, "Data", "SKSE", "Plugins", "ModBridge.toml");
        Assert.False(installer.GetAllowRemoteDesktop());

        // Nome antigo ([dev]) ainda vale.
        File.AppendAllText(toml, "[dev]\nallow_remote_desktop = true # comentário\n");
        Assert.True(installer.GetAllowRemoteDesktop());

        var result = await installer.SetAllowRemoteDesktopAsync(true, null, TestUtil.Ct);
        Assert.True(result.Success, result.Message);
        var text = File.ReadAllText(toml);
        Assert.Contains("[game]", text, StringComparison.Ordinal);
        Assert.Single(text.Split('\n'), l => l.Trim().StartsWith("allow_remote_desktop", StringComparison.Ordinal));
        Assert.Equal(InstallState.Installed, installer.Detect().State); // mexer no toml não conta como versão diferente

        // Atualizar o mod (o pacote traz o toml sem a chave) mantém a escolha.
        CreatePayloadFileChange();
        Assert.True((await installer.InstallAsync(target, _payload, TestUtil.Ct)).Success);
        Assert.True(installer.GetAllowRemoteDesktop());

        Assert.True((await installer.SetAllowRemoteDesktopAsync(false, null, TestUtil.Ct)).Success);
        Assert.False(installer.GetAllowRemoteDesktop());

        await installer.UninstallAsync(target, TestUtil.Ct);
        Assert.False(File.Exists(toml));
        Assert.False((await installer.SetAllowRemoteDesktopAsync(true, null, TestUtil.Ct)).Success);
    }

    private void CreatePayloadFileChange() => Write(Path.Combine(_payload, "Data", "ModBridge.esp"), "esp v2");

    [Fact]
    public async Task Install_WithoutSkse_Refuses()
    {
        CreateGame();
        CreatePayload();
        var installer = NewInstaller();
        var target = new GameInstallTarget(SkyrimInstaller.TargetId, "Skyrim", Path.Combine(_game, "Data"), null);

        var result = await installer.InstallAsync(target, _payload, TestUtil.Ct);

        Assert.False(result.Success);
        Assert.Contains("SKSE", result.Message);
        Assert.False(File.Exists(Path.Combine(_game, "Data", "ModBridge.esp")));
    }

    [Fact]
    public async Task Uninstall_RemovesOnlyOurFiles_RestoresBackup_DeactivatesPlugin()
    {
        CreateGame();
        // Um arquivo do usuário com o mesmo nome de um nosso: guardado e devolvido.
        Write(Path.Combine(_game, "Data", "Scripts", "MB_Native.pex"), "do usuário");
        Write(Path.Combine(_game, "Data", "Scripts", "OutroMod.pex"), "outro mod");
        var installer = NewInstaller();
        var target = await InstallReadyAsync(installer);
        Assert.Equal("pex", File.ReadAllText(Path.Combine(_game, "Data", "Scripts", "MB_Native.pex")));

        var result = await installer.UninstallAsync(target, TestUtil.Ct);

        Assert.True(result.Success, result.Message);
        Assert.Equal("do usuário", File.ReadAllText(Path.Combine(_game, "Data", "Scripts", "MB_Native.pex")));
        Assert.True(File.Exists(Path.Combine(_game, "Data", "Scripts", "OutroMod.pex")));
        Assert.True(File.Exists(Path.Combine(_game, "Data", "Skyrim.esm")));
        Assert.False(File.Exists(Path.Combine(_game, "Data", "ModBridge.esp")));
        Assert.False(File.Exists(Path.Combine(_game, "Data", "SKSE", "Plugins", "ModBridge.dll")));
        Assert.False(Directory.Exists(Path.Combine(_game, "Data", "SKSE", "ModBridge")));
        Assert.DoesNotContain(File.ReadAllLines(PluginsTxt), l => l.Contains("ModBridge.esp", StringComparison.OrdinalIgnoreCase));
        // SKSE que já estava lá (não instalado pelo ModBridge) fica.
        Assert.True(File.Exists(Path.Combine(_game, "skse64_loader.exe")));
        Assert.Equal(InstallState.GameFound, installer.Detect().State);
    }

    [Fact]
    public async Task Uninstall_WithoutManifest_RemovesModBridgeFilesByName()
    {
        CreateGame();
        CreateSkse(_game);
        Write(Path.Combine(_game, "Data", "SKSE", "Plugins", "ModBridge.dll"), "ver:0.4.0.0");
        Write(Path.Combine(_game, "Data", "SKSE", "Plugins", "Outro.dll"), "outro");
        Write(Path.Combine(_game, "Data", "Scripts", "MB_Native.pex"), "pex");
        Write(Path.Combine(_game, "Data", "ModBridge.esp"), "esp");
        Write(PluginsTxt, "*ModBridge.esp\r\n");
        var installer = NewInstaller();

        var status = installer.Detect();
        Assert.Equal(InstallState.Installed, status.State);
        Assert.Contains("sem o instalador", status.Message);

        var result = await installer.UninstallAsync(status.Targets[0], TestUtil.Ct);

        Assert.True(result.Success, result.Message);
        Assert.False(File.Exists(Path.Combine(_game, "Data", "SKSE", "Plugins", "ModBridge.dll")));
        Assert.True(File.Exists(Path.Combine(_game, "Data", "SKSE", "Plugins", "Outro.dll")));
        Assert.False(File.Exists(Path.Combine(_game, "Data", "ModBridge.esp")));
        Assert.Empty(File.ReadAllLines(PluginsTxt));
    }

    // ------------------------------------------------------------------ SKSE

    [Fact]
    public async Task InstallSkse_Bundled_CopiesAndRecordsManifest_UninstallRemovesIt()
    {
        CreateGame();
        CreateSkse(_bundledSkse);
        CreatePayload();
        Write(Path.Combine(_game, "Data", "Scripts", "Form.pex"), "vanilla solto");
        var installer = NewInstaller();

        var skse = await installer.InstallSkseAsync(SkseSource.Bundled, null, null, TestUtil.Ct);

        Assert.True(skse.Success, skse.Message);
        Assert.Contains("SKSE 2.3.1", skse.Message);
        var d = installer.Inspect();
        Assert.Equal(SkseState.Installed, d.Skse);
        Assert.Equal("2.3.1", d.SkseVersion);
        Assert.True(d.SkseInstalledByModBridge);
        Assert.Equal("skse form", File.ReadAllText(Path.Combine(_game, "Data", "Scripts", "Form.pex")));

        var target = installer.Detect().Targets[0];
        Assert.True((await installer.InstallAsync(target, _payload, TestUtil.Ct)).Success);
        var removed = await installer.UninstallAsync(target, TestUtil.Ct);

        Assert.True(removed.Success, removed.Message);
        Assert.Contains("SKSE", removed.Message);
        Assert.False(File.Exists(Path.Combine(_game, "skse64_loader.exe")));
        Assert.False(File.Exists(Path.Combine(_game, "skse64_1_7_104.dll")));
        Assert.Equal("vanilla solto", File.ReadAllText(Path.Combine(_game, "Data", "Scripts", "Form.pex")));
        Assert.False(File.Exists(Path.Combine(_game, "Data", "SKSE", "ModBridge", "install.json")));
    }

    [Fact]
    public async Task Uninstall_KeepsSkse_WhenOtherSksePluginsExist()
    {
        CreateGame();
        CreateSkse(_bundledSkse);
        CreatePayload();
        var installer = NewInstaller();
        Assert.True((await installer.InstallSkseAsync(SkseSource.Bundled, null, null, TestUtil.Ct)).Success);
        var target = installer.Detect().Targets[0];
        Assert.True((await installer.InstallAsync(target, _payload, TestUtil.Ct)).Success);
        Write(Path.Combine(_game, "Data", "SKSE", "Plugins", "OutroMod.dll"), "outro");

        var removed = await installer.UninstallAsync(target, TestUtil.Ct);

        Assert.True(removed.Success, removed.Message);
        Assert.Contains("o SKSE ficou", removed.Message);
        Assert.True(File.Exists(Path.Combine(_game, "skse64_loader.exe")));
        Assert.True(installer.Inspect().SkseInstalledByModBridge);
    }

    [Fact]
    public async Task InstallSkse_ExtractedFolder_WrongRuntime_Refused()
    {
        CreateGame();
        var extracted = Path.Combine(_downloads, "skse64_2_02_06");
        CreateSkse(Path.Combine(extracted, "skse64_2_02_06"), runtimeDll: "skse64_1_6_1170.dll", version: "0, 2, 2, 6");

        var result = await NewInstaller().InstallSkseAsync(SkseSource.Archive, extracted, null, TestUtil.Ct);

        Assert.False(result.Success);
        Assert.Contains("1.6.1170", result.Message);
        Assert.False(File.Exists(Path.Combine(_game, "skse64_loader.exe")));
    }

    [Fact]
    public async Task InstallSkse_OfficialSevenZip_ExtractsWithWindowsTar()
    {
        var tar = SkyrimFileOps.FindTar();
        if (tar is null)
        {
            return; // fora do Windows (ou sem o tar.exe): nada a testar aqui
        }

        CreateGame();
        var src = Path.Combine(_root, "src7z");
        CreateSkse(Path.Combine(src, "skse64_2_03_01"));
        var archive = Path.Combine(_downloads, "skse64_2_03_01.7z");
        using (var process = Process.Start(new ProcessStartInfo(tar)
               {
                   ArgumentList = { "--format", "7zip", "-cf", archive, "-C", src, "skse64_2_03_01" },
                   UseShellExecute = false,
                   CreateNoWindow = true,
               })!)
        {
            await process.WaitForExitAsync(TestUtil.Ct);
            Assert.Equal(0, process.ExitCode);
        }

        var installer = NewInstaller();
        Assert.Equal(archive, Assert.Single(installer.Inspect().SkseArchives));

        // Caminho nulo = o achado em Downloads.
        var result = await installer.InstallSkseAsync(SkseSource.Archive, null, null, TestUtil.Ct);

        Assert.True(result.Success, result.Message);
        Assert.Contains("arquivo oficial", result.Message);
        Assert.True(File.Exists(Path.Combine(_game, "skse64_loader.exe")));
        Assert.True(File.Exists(Path.Combine(_game, "Data", "Scripts", "Source", "Form.psc")));
        Assert.Equal(SkseState.Installed, installer.Inspect().Skse);
    }

    [Fact]
    public async Task InstallSkse_UnsupportedGame_Refused()
    {
        CreateGame(version: "1.7.200.0");
        CreateSkse(_bundledSkse);

        var result = await NewInstaller().InstallSkseAsync(SkseSource.Bundled, null, null, TestUtil.Ct);

        Assert.False(result.Success);
        Assert.Contains("Skyrim 1.7.200 ainda não suportado (ModBridge suporta 1.7.104)", result.Message);
    }

    // ------------------------------------------------------------------ bAlwaysActive e abrir

    [Fact]
    public async Task AlwaysActive_WritesSkyrimCustomIni_AndUninstallRestoresPrevious()
    {
        Write(CustomIni, "[Display]\r\niSize W=1920\r\n\r\n[General]\r\nsLanguage=ENGLISH\r\n");
        var installer = NewInstaller();
        var target = await InstallReadyAsync(installer);
        Assert.False(installer.Inspect().AlwaysActive);

        var on = await installer.SetAlwaysActiveAsync(true, null, TestUtil.Ct);

        Assert.True(on.Success, on.Message);
        Assert.True(installer.Inspect().AlwaysActive);
        var text = File.ReadAllText(CustomIni);
        Assert.Contains("[General]\r\nsLanguage=ENGLISH\r\nbAlwaysActive=1", text);
        Assert.Contains("iSize W=1920", text);

        await installer.UninstallAsync(target, TestUtil.Ct);

        Assert.DoesNotContain("bAlwaysActive", File.ReadAllText(CustomIni));
        Assert.Contains("sLanguage=ENGLISH", File.ReadAllText(CustomIni));
        Assert.False(installer.Inspect().AlwaysActive);
    }

    [Fact]
    public void AlwaysActive_ReadsSkyrimIniWhenCustomHasNothing()
    {
        Write(Path.Combine(_documents, "My Games", "Skyrim Special Edition", "Skyrim.ini"), "[General]\nbAlwaysActive=1\n");

        Assert.True(NewInstaller().Inspect().AlwaysActive);
    }

    [Fact]
    public void Launch_StartsSkseLoaderInGameFolder()
    {
        CreateGame();
        CreateSkse(_game);

        var result = NewInstaller().LaunchWithSkse();

        Assert.True(result.Success, result.Message);
        var psi = Assert.Single(_started);
        Assert.Equal(Path.Combine(_game, "skse64_loader.exe"), psi.FileName);
        Assert.Equal(_game, psi.WorkingDirectory);
    }

    [Fact]
    public void Launch_WithoutSkse_Refuses()
    {
        CreateGame();

        var result = NewInstaller().LaunchWithSkse();

        Assert.False(result.Success);
        Assert.Empty(_started);
    }

    // ------------------------------------------------------------------ arquivos auxiliares e pacote

    [Fact]
    public void PluginsTxt_ActivateAndRemove_NoDuplicates()
    {
        Write(PluginsTxt, "# comentário ModBridge.esp\r\n*A.esp\r\nmodbridge.esp\r\n*ModBridge.esp\r\n");

        Assert.True(SkyrimPluginsTxt.Activate(PluginsTxt, "ModBridge.esp"));
        Assert.Equal(new[] { "# comentário ModBridge.esp", "*A.esp", "*ModBridge.esp" }, File.ReadAllLines(PluginsTxt));
        Assert.False(SkyrimPluginsTxt.Activate(PluginsTxt, "ModBridge.esp"));

        Assert.True(SkyrimPluginsTxt.Remove(PluginsTxt, "ModBridge.esp"));
        Assert.Equal(new[] { "# comentário ModBridge.esp", "*A.esp" }, File.ReadAllLines(PluginsTxt));
    }

    [Fact]
    public void Ini_SetCreatesSectionAndReplacesKey()
    {
        var ini = Path.Combine(_root, "a.ini");
        Write(ini, "[Display]\r\nx=1\r\n");

        SkyrimIni.Set(ini, "General", "bAlwaysActive", "1");
        Assert.Equal("1", SkyrimIni.Get(ini, "general", "BALWAYSACTIVE"));
        SkyrimIni.Set(ini, "General", "bAlwaysActive", "0");
        Assert.Equal("0", SkyrimIni.Get(ini, "General", "bAlwaysActive"));
        Assert.Equal("1", SkyrimIni.Get(ini, "Display", "x"));
        SkyrimIni.Set(ini, "General", "bAlwaysActive", null);
        Assert.Null(SkyrimIni.Get(ini, "General", "bAlwaysActive"));
    }

    [Fact]
    public void Payload_FlatLayout_MapsByExtension_AndIgnoresSkseFolder()
    {
        var flat = Path.Combine(_root, "flat");
        Write(Path.Combine(flat, "ModBridge.dll"), "dll");
        Write(Path.Combine(flat, "ModBridge.toml"), "toml");
        Write(Path.Combine(flat, "MB_Native.pex"), "pex");
        Write(Path.Combine(flat, "ModBridge.esp"), "esp");
        Write(Path.Combine(flat, "ModBridge.pdb"), "pdb");
        Write(Path.Combine(flat, "Textures", "ModBridge", "a.dds"), "dds");
        Write(Path.Combine(flat, "skse", "skse64_loader.exe"), "loader");

        var plan = SkyrimPayload.Plan(flat).Select(p => p.Relative).ToArray();

        Assert.Equal(
            new[]
            {
                @"Data\ModBridge.esp",
                @"Data\Scripts\MB_Native.pex",
                @"Data\SKSE\Plugins\ModBridge.dll",
                @"Data\SKSE\Plugins\ModBridge.toml",
                @"Data\Textures\ModBridge\a.dds",
            },
            plan);
    }

    [Fact]
    public void FindBundled_PackageLayout()
    {
        var baseDir = Path.Combine(_root, "app");
        Assert.Null(GameInstallers.FindBundledMod("skyrim", baseDir, searchDevelopmentBuild: false));
        Assert.Null(GameInstallers.FindBundledSkse(baseDir, searchDevelopmentBuild: false));

        Write(Path.Combine(baseDir, "mods", "skyrim", "Data", "SKSE", "Plugins", "ModBridge.dll"), "dll");
        CreateSkse(Path.Combine(baseDir, "mods", "skyrim", "skse"));

        Assert.Equal(Path.Combine(baseDir, "mods", "skyrim"), GameInstallers.FindBundledMod("skyrim", baseDir, searchDevelopmentBuild: false));
        Assert.Equal(Path.Combine(baseDir, "mods", "skyrim", "skse"), GameInstallers.FindBundledSkse(baseDir, searchDevelopmentBuild: false));
        // O SKSE do pacote nunca entra nos arquivos do ModBridge.
        Assert.DoesNotContain(SkyrimPayload.Plan(Path.Combine(baseDir, "mods", "skyrim")), p => p.Relative.Contains("skse64", StringComparison.OrdinalIgnoreCase));
    }
}
