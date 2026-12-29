using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using ModBridge.Installers;
using ModBridge.Runtime.Diagnostics;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>
/// Cyberpunk contra pastas falsas (Steam, bibliotecas, jogo, %LOCALAPPDATA%, pacote). Nada toca o jogo, a Steam, o registro ou os
/// dados de verdade.
/// </summary>
public sealed class CyberpunkInstallerTests : IDisposable
{
    private const string Known = CyberpunkInstaller.SupportedFileVersion;

    private readonly string _root = TestUtil.NewTempDirectory("cyberpunk");
    private readonly string _steam;
    private readonly string _library;
    private readonly string _game;
    private readonly string _payload;
    private readonly string _data;
    private readonly List<ProcessStartInfo> _started = [];
    private DateTime? _running;
    private string? _openXr;
    private Action<string, string>? _mover;

    public CyberpunkInstallerTests()
    {
        _steam = Path.Combine(_root, "Steam");
        _library = Path.Combine(_root, "Biblioteca Steam");
        _game = Path.Combine(_library, "steamapps", "common", "Cyberpunk 2077");
        _payload = Path.Combine(_root, "dist");
        _data = Path.Combine(_root, "LocalAppData");
        Write(Path.Combine(_steam, "steamapps", "libraryfolders.vdf"),
            $$"""
              "libraryfolders"
              {
                  "0" { "path" "{{_steam.Replace(@"\", @"\\", StringComparison.Ordinal)}}" }
                  "1" { "path" "{{_library.Replace(@"\", @"\\", StringComparison.Ordinal)}}" "apps" { "1091500" "1" } }
              }
              """);
        Pack("v1");
    }

    private string BinDir => Path.Combine(_game, "bin", "x64");

    private string Proxy => Path.Combine(BinDir, "hid.dll");

    private string Mod => Path.Combine(BinDir, "modbridge_cyberpunk.dll");

    private string Manifest => Path.Combine(BinDir, "modbridge-install.json");

    private string DevManifest => Path.Combine(BinDir, "modbridge-dev.json");

    private string VrToml => Path.Combine(_data, "ModBridge", "cyberpunk", "vr.toml");

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        TestUtil.TryDelete(_root);
    }

    private CyberpunkInstaller New() => new(new CyberpunkInstallerOptions
    {
        SteamDirectoryLocator = () => _steam,
        FileVersionReader = f => File.Exists(f) ? File.ReadAllText(f) : null,
        FileDescriptionReader = File.ReadAllText,
        BundledPayloadLocator = () => _payload,
        LocalAppDataDirectory = _data,
        OpenXrManifestReader = () => _openXr,
        GameStartedAt = _ => _running,
        ProcessStarter = _started.Add,
        FileMover = _mover,
        PeopleBuilder = Build,
    });

    private string? _buildError;
    private int _built;

    private string? Build(string tool, string game, string who, string model, string output)
    {
        _built++;
        Assert.Equal(_game, game);
        File.WriteAllText(output, who + " de " + File.ReadAllText(model));
        return _buildError;
    }

    private string ModFolder => Path.Combine(_game, "archive", "pc", "mod");

    private string Iris => Path.Combine(ModFolder, "modbridge_iris.archive");

    private void PackPeople(string version)
    {
        Write(Path.Combine(_payload, "pessoas", "mb-archive.exe"), "ferramenta");
        Write(Path.Combine(_payload, "pessoas", "iris.glb"), "modelo " + version);
        Write(Path.Combine(_payload, "pessoas", "kael.glb"), "modelo " + version);
    }

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private void Game(string version = Known, string? directory = null) =>
        Write(Path.Combine(directory ?? _game, "bin", "x64", "Cyberpunk2077.exe"), version);

    private void Pack(string version)
    {
        Write(Path.Combine(_payload, "bin", "x64", "hid.dll"), "proxy " + version);
        Write(Path.Combine(_payload, "bin", "x64", "modbridge_cyberpunk.dll"), "mod " + version);
    }

    private async Task<InstallResult> Install()
    {
        var installer = New();
        return await installer.InstallAsync(Assert.Single(installer.Detect().Targets), _payload, TestUtil.Ct);
    }

    private async Task<InstallResult> Uninstall()
    {
        var installer = New();
        return await installer.UninstallAsync(Assert.Single(installer.Detect().Targets), TestUtil.Ct);
    }

    private async Task Installed()
    {
        Game();
        var result = await Install();
        Assert.True(result.Success, result.Message);
    }

    private static void Same(string expected, string file) => Assert.Equal(expected, File.ReadAllText(file));

    /// <summary>Só o jogo ficou em <c>bin\x64</c>.</summary>
    private void AssertClean(params string[] others) =>
        Assert.Equal(new[] { "Cyberpunk2077.exe" }.Concat(others).Order(), Directory.EnumerateFiles(BinDir).Select(f => Path.GetFileName(f)!).Order());

    // ------------------------------------------------------------------ achar o jogo

    [Fact]
    public void Detect_FindsTheGame_InAnyLibrary()
    {
        Game();

        var installer = New();
        var status = installer.Detect();

        Assert.Equal(InstallState.GameFound, status.State);
        Assert.Equal(_game, installer.Inspect().GameDirectory);
        Assert.Equal("2.51", Assert.Single(status.Targets).GameVersion);
        Assert.Equal(ModFilesState.None, installer.Inspect().Files);
    }

    [Fact]
    public void Detect_PrefersTheLibraryThatSteamUses_OverALeftoverFolder()
    {
        Game("0.0.0.1", Path.Combine(_steam, "steamapps", "common", "Cyberpunk 2077"));
        var real = Path.Combine(_library, "steamapps", "common", "CP77");
        Game(directory: real);
        Write(Path.Combine(_library, "steamapps", "appmanifest_1091500.acf"), "\"AppState\" { \"installdir\" \"CP77\" }");

        Assert.Equal(real, New().Inspect().GameDirectory);
    }

    [Fact]
    public void Detect_IgnoresAFolderWithoutTheExecutable()
    {
        Write(Path.Combine(BinDir, "dxgi.dll"), "resto");

        Assert.Equal(InstallState.NotDetected, New().Detect().State);
    }

    [Fact]
    public void ChosenDirectory_Works_AndFallsBackToSteamWhenTheGameLeaves()
    {
        Game();
        var other = Path.Combine(_root, "Outro lugar");
        Game(directory: other);
        var installer = New();

        Assert.Equal(other, installer.ResolveGameDirectory(other));
        Assert.Equal(other, installer.ResolveGameDirectory(Path.Combine(other, "bin", "x64")));
        Assert.Equal(_game, installer.ResolveGameDirectory(_library));
        Assert.Null(installer.ResolveGameDirectory(_root));

        installer.ChosenDirectory = other;
        Assert.Equal((other, true), (installer.Inspect().GameDirectory, installer.Inspect().Chosen));

        Directory.Delete(other, recursive: true);
        Assert.Equal((_game, false), (installer.Inspect().GameDirectory, installer.Inspect().Chosen));
    }

    [Theory]
    [InlineData("goggame-1423049311.info", "GOG")]
    [InlineData("MicrosoftGame.config", "Microsoft Store")]
    public async Task OtherStores_AreRefused(string marker, string store)
    {
        Game();
        Write(Path.Combine(_game, marker), "x");
        var installer = New();

        var status = installer.Detect();
        var result = await installer.InstallAsync(new GameInstallTarget("game", "x", BinDir, null), _payload, TestUtil.Ct);

        Assert.Equal(InstallState.UnsupportedVersion, status.State);
        Assert.Contains(store, status.Message);
        Assert.False(result.Success);
        AssertClean();
    }

    // ------------------------------------------------------------------ instalar, atualizar, reparar, remover

    [Fact]
    public async Task Install_ThenRemove_LeavesTheFolderAsItWas()
    {
        await Installed();

        Same("proxy v1", Proxy);
        Same("mod v1", Mod);
        Assert.Equal(InstallState.Installed, New().Detect().State);
        Assert.Equal(ModFilesState.Complete, New().Inspect().Files);

        var result = await Uninstall();

        Assert.True(result.Success, result.Message);
        AssertClean();
        Assert.Equal(InstallState.GameFound, New().Detect().State);
    }

    [Fact]
    public async Task People_AreBuiltOnce_UpdatedAndRemoved()
    {
        PackPeople("v1");
        await Installed();

        Same("iris de modelo v1", Iris);
        Assert.Equal(["iris", "kael"], New().Inspect().People);
        Assert.Equal(ModFilesState.Complete, New().Inspect().Files);

        PackPeople("v22");
        Assert.Equal(ModFilesState.Outdated, New().Inspect().Files);
        Assert.True((await Install()).Success);
        Same("iris de modelo v22", Iris);
        Assert.Equal(4, _built);

        Assert.True((await Uninstall()).Success);
        AssertClean();
        Assert.False(Directory.Exists(ModFolder));
    }

    [Fact]
    public async Task People_ThatFailToBuild_DoNotStopTheRest()
    {
        PackPeople("v1");
        _buildError = "faltou espaço";
        Game();

        var result = await Install();

        Assert.True(result.Success);
        Assert.Contains("faltou espaço", result.Message);
        Assert.Empty(New().Inspect().People);
        Assert.Equal(ModFilesState.Complete, New().Inspect().Files);
        Assert.Empty(Directory.EnumerateFiles(ModFolder));
    }

    [Fact]
    public async Task People_NeverTouchSomeoneElsesArchive()
    {
        PackPeople("v1");
        Write(Iris, "de outro mod");
        Write(Path.Combine(ModFolder, "outro.archive"), "outro");
        Game();

        Assert.True((await Install()).Success);
        Assert.True((await Uninstall()).Success);

        Same("de outro mod", Iris);
        Same("outro", Path.Combine(ModFolder, "outro.archive"));
    }

    [Fact]
    public async Task Update_ReplacesOurFiles_AndDropsTheOnesThatLeftThePackage()
    {
        Write(Path.Combine(_payload, "bin", "x64", "modbridge_extra.dll"), "extra v1");
        await Installed();
        Assert.True(File.Exists(Path.Combine(BinDir, "modbridge_extra.dll")));

        File.Delete(Path.Combine(_payload, "bin", "x64", "modbridge_extra.dll"));
        Pack("v2");
        Assert.Equal(InstallState.Outdated, New().Detect().State);
        var result = await Install();

        Assert.True(result.Success, result.Message);
        Same("proxy v2", Proxy);
        Same("mod v2", Mod);
        AssertClean("hid.dll", "modbridge_cyberpunk.dll", "modbridge-install.json");
        Assert.Equal(InstallState.Installed, New().Detect().State);
    }

    [Fact]
    public async Task Repair_PutsBackAMissingFile()
    {
        await Installed();
        File.Delete(Mod);

        Assert.Equal(ModFilesState.Incomplete, New().Inspect().Files);
        var result = await Install();

        Assert.True(result.Success, result.Message);
        Assert.Contains("consertado", result.Message);
        Same("mod v1", Mod);
    }

    [Fact]
    public async Task GameOpen_RefusesToInstallAndRemove()
    {
        Game();
        _running = DateTime.Now;

        var install = await Install();
        Assert.False(install.Success);
        Assert.Contains("Feche o jogo", install.Message);
        AssertClean();

        _running = null;
        await Installed();
        _running = DateTime.MinValue; // aberto, sem saber desde quando
        Assert.False((await Uninstall()).Success);
        Assert.True(File.Exists(Proxy));
    }

    [Theory]
    [InlineData("hid.dll")]
    [InlineData("modbridge_cyberpunk.dll")]
    public async Task SomeoneElsesFile_WithOurName_IsNeverTouched(string name)
    {
        Game();
        Write(Path.Combine(BinDir, name), "de outro mod");
        var installer = New();

        var status = installer.Detect();
        var result = await installer.InstallAsync(new GameInstallTarget("game", "x", BinDir, null), _payload, TestUtil.Ct);
        await installer.UninstallAsync(new GameInstallTarget("game", "x", BinDir, null), TestUtil.Ct);

        Assert.Equal(InstallState.GameFound, status.State);
        Assert.Contains(name, status.Message);
        Assert.Empty(status.Targets);
        Assert.False(result.Success);
        Same("de outro mod", Path.Combine(BinDir, name));
        AssertClean(name);
    }

    [Fact]
    public async Task FileReplacedByAnotherMod_AfterInstalling_StaysOnUpdateAndRemove()
    {
        await Installed();
        File.WriteAllText(Proxy, "de outro mod");
        Pack("v2");

        Assert.False((await Install()).Success);
        Same("mod v1", Mod); // nada pela metade
        var result = await Uninstall();

        Assert.True(result.Success, result.Message);
        Assert.Contains("hid.dll ficou", result.Message);
        Same("de outro mod", Proxy);
        AssertClean("hid.dll");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task CrashInTheMiddle_OfTheFirstInstall_CanBeRepairedOrRemoved(int movedBefore)
    {
        Game();
        await CrashAfter(movedBefore);

        Assert.Equal(ModFilesState.Incomplete, New().Inspect().Files);
        Assert.Equal(InstallState.Outdated, New().Detect().State);
        Assert.False(File.Exists(Proxy)); // sem a proxy, o jogo nem vê o resto

        Assert.True((await Install()).Success);
        Assert.Equal(ModFilesState.Complete, New().Inspect().Files);
        AssertClean("hid.dll", "modbridge_cyberpunk.dll", "modbridge-install.json");

        Assert.True((await Uninstall()).Success);
        await CrashAfter(movedBefore);
        Assert.True((await Uninstall()).Success);
        AssertClean();
    }

    [Fact]
    public async Task CrashInTheMiddle_OfAnUpdate_KnowsBothVersions()
    {
        await Installed();
        Pack("v2");
        await CrashAfter(1); // mod v2 com proxy v1
        Same("mod v2", Mod);
        Same("proxy v1", Proxy);

        Pack("v3"); // e o pacote ainda mudou antes do conserto
        var result = await Install();

        Assert.True(result.Success, result.Message);
        Same("mod v3", Mod);
        Same("proxy v3", Proxy);
        Assert.True((await Uninstall()).Success);
        AssertClean();
    }

    /// <summary>Para como numa queda de energia: o que já foi escrito fica, e nada mais roda.</summary>
    private async Task CrashAfter(int moves)
    {
        _mover = (from, to) =>
        {
            if (moves-- == 0)
            {
                throw new PowerCutException();
            }

            File.Move(from, to, overwrite: true);
        };
        await Assert.ThrowsAsync<PowerCutException>(Install);
        _mover = null;
    }

    private sealed class PowerCutException : Exception;

    [Fact]
    public async Task ReadOnlyFilesOfOurs_AreUpdatedAndRemoved()
    {
        await Installed();
        Pack("v2");
        foreach (var file in new[] { Proxy, Mod, Path.Combine(_payload, "bin", "x64", "hid.dll") })
        {
            File.SetAttributes(file, FileAttributes.ReadOnly);
        }

        Assert.True((await Install()).Success);
        Same("proxy v2", Proxy);
        File.SetAttributes(Proxy, FileAttributes.ReadOnly);
        Assert.True((await Uninstall()).Success);
        AssertClean();
    }

    [Fact]
    public async Task FolderWithoutPermission_ExplainsWhatToDo()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "ACL do Windows");
        Game();
        var info = new DirectoryInfo(BinDir);
        var rule = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.CreateFiles | FileSystemRights.Delete, AccessControlType.Deny);
        var security = info.GetAccessControl();
        security.AddAccessRule(rule);
        info.SetAccessControl(security);
        try
        {
            var result = await Install();

            Assert.False(result.Success);
            Assert.Contains("não deixou gravar", result.Message);
            Assert.Contains("administrador", result.Message);
        }
        finally
        {
            security.RemoveAccessRule(rule);
            info.SetAccessControl(security);
        }

        AssertClean();
    }

    [Fact]
    public async Task FileInUse_FailsWithAClearMessage_AndCanBeRepaired()
    {
        await Installed();
        Pack("v2");
        using (new FileStream(Proxy, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = await Install();
            Assert.False(result.Success);
            Assert.Contains("outro programa está usando", result.Message);
        }

        Assert.True((await Install()).Success);
        Same("proxy v2", Proxy);
    }

    // ------------------------------------------------------------------ deploy-dev.ps1 e cópia à mão

    [Fact]
    public async Task DevDeploy_IsRecognized_ThenBecomesOurs()
    {
        Game();
        DevDeploy();

        Assert.Equal(ModFilesState.Complete, New().Inspect().Files);
        Pack("v2");
        Assert.Equal(ModFilesState.Outdated, New().Inspect().Files);
        Assert.True((await Install()).Success);

        Assert.False(File.Exists(DevManifest));
        Assert.True((await Uninstall()).Success);
        AssertClean();
    }

    [Fact]
    public async Task DevDeploy_CanBeRemoved()
    {
        Game();
        DevDeploy();
        Pack("v2");

        Assert.True((await Uninstall()).Success);
        AssertClean();
    }

    /// <summary>Como o <c>deploy-dev.ps1</c> grava: UTF-8 com BOM e hash em maiúsculas.</summary>
    private void DevDeploy()
    {
        var hashes = new Dictionary<string, string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(_payload, "bin", "x64")))
        {
            File.Copy(file, Path.Combine(BinDir, Path.GetFileName(file)));
            hashes[Path.GetFileName(file)] = DllManifest.Hash(file).ToUpperInvariant();
        }

        File.WriteAllText(DevManifest, JsonSerializer.Serialize(hashes), new UTF8Encoding(true));
    }

    [Fact]
    public async Task CopiedByHand_IdenticalToThePackage_CanBeRemoved()
    {
        Game();
        File.Copy(Path.Combine(_payload, "bin", "x64", "hid.dll"), Proxy);
        File.Copy(Path.Combine(_payload, "bin", "x64", "modbridge_cyberpunk.dll"), Mod);

        Assert.Equal(InstallState.Installed, New().Detect().State);
        Assert.True((await Uninstall()).Success);
        AssertClean();
    }

    [Fact]
    public async Task Manifest_CannotPointOutsideTheFolder()
    {
        await Installed();
        var victim = Path.Combine(_game, "bin", "vitima.dll");
        Write(victim, "x");
        File.WriteAllText(Manifest, JsonSerializer.Serialize(new { files = new[] { new { name = @"..\vitima.dll", sha256 = DllManifest.Hash(victim) } } }));

        Assert.True((await Uninstall()).Success);
        Assert.True(File.Exists(victim));
    }

    // ------------------------------------------------------------------ versão do jogo

    [Fact]
    public async Task UnknownGameVersion_InstallsNothing()
    {
        Game("3.0.90.1");
        var status = New().Detect();
        var result = await New().InstallAsync(new GameInstallTarget("game", "x", BinDir, null), _payload, TestUtil.Ct);

        Assert.Equal(InstallState.UnsupportedVersion, status.State);
        Assert.Empty(status.Targets);
        Assert.False(result.Success);
        AssertClean();
    }

    [Fact]
    public async Task GameUpdatedAfterInstalling_WarnsThatVrWillNotStart_AndCanBeRemoved()
    {
        await Installed();
        Game("3.0.90.1");

        var status = New().Detect();

        Assert.True(New().Inspect().GameUpdated);
        Assert.Equal(InstallState.UnsupportedVersion, status.State);
        Assert.Contains("O jogo foi atualizado", status.Message);
        Assert.Contains("O VR e o ModBridge não ligam", status.Message);
        Assert.True((await Uninstall()).Success);
        AssertClean();
    }

    // ------------------------------------------------------------------ VR ou monitor

    [Fact]
    public async Task Mode_ChangesWithoutReinstalling_AndSurvivesRemoval()
    {
        await Installed();
        var before = File.GetLastWriteTimeUtc(Mod);

        Assert.Null(New().Inspect().VrEnabled);
        Assert.Contains("modo monitor", New().Detect().Message);
        Assert.True((await New().SetVrAsync(true, TestUtil.Ct)).Success);
        Assert.True(New().Inspect().VrEnabled);
        Assert.Contains("modo VR", New().Detect().Message);
        Assert.Equal(before, File.GetLastWriteTimeUtc(Mod));

        await Uninstall();
        Assert.True(New().Inspect().VrEnabled);
        await New().SetVrAsync(false, TestUtil.Ct);
        Assert.False(New().Inspect().VrEnabled);
    }

    [Theory]
    [InlineData("# meu\r\nenabled = false # liga\r\nescala = 1.0\r\n", "# meu\r\nenabled = true # liga\r\nescala = 1.0\r\n")]
    [InlineData("escala = 1.0\n[conforto]\nenabled = false\n", "enabled = true\nescala = 1.0\n[conforto]\nenabled = false\n")]
    [InlineData("nota = \"\"\"\nenabled = false\n\"\"\"\n'enabled'=false", "nota = \"\"\"\nenabled = false\n\"\"\"\n'enabled'=true")]
    [InlineData("\uFEFFenabled=false\n#enabled = false\n", "\uFEFFenabled=true\n#enabled = false\n")]
    [InlineData("enabled =\nx = 1\n", "enabled =true\nx = 1\n")]
    [InlineData("", "enabled = true\n")]
    public void VrToml_KeepsEverythingElse(string before, string after)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(VrToml)!);
        File.WriteAllBytes(VrToml, Encoding.UTF8.GetBytes(before));

        Assert.NotEqual(true, CyberpunkVrConfig.Get(VrToml));
        CyberpunkVrConfig.Set(VrToml, true);

        Assert.Equal(after, Encoding.UTF8.GetString(File.ReadAllBytes(VrToml)));
        Assert.True(CyberpunkVrConfig.Get(VrToml));
    }

    [Theory]
    [InlineData("enabled = true", "enabled = true\n[start]\nenter = 3\nmenu = \"monitor\"\ncontinue_last = false\n")]
    [InlineData("enabled = true\r\n[start]\r\nmenu = 'headset' # aqui\r\n[stereo]\r\nenter = 9\r\n",
        "enabled = true\r\n[start]\r\nenter = 3\r\ncontinue_last = false\r\nmenu = \"monitor\" # aqui\r\n[stereo]\r\nenter = 9\r\n")]
    public void VrStart_ChangesOnlyItsKeys(string before, string after)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(VrToml)!);
        File.WriteAllText(VrToml, before);
        Assert.Equal(new CyberpunkVrStart(true, false, 0), CyberpunkVrConfig.GetStart(VrToml));

        var start = new CyberpunkVrStart(false, true, 3);
        CyberpunkVrConfig.SetStart(VrToml, start);

        Same(after, VrToml);
        Assert.Equal(start, CyberpunkVrConfig.GetStart(VrToml));
        Assert.True(CyberpunkVrConfig.Get(VrToml));
    }

    [Fact]
    public async Task VrPlay_ChangesOnlyWhatWasAsked()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(VrToml)!);
        File.WriteAllText(VrToml, "enabled = true\n[comfort] # corpo\nvignette = 0.5\n[stereo]\nmode = \"full\" # meu\n[start]\nenter = 4\n");
        Assert.Equal(new CyberpunkVrPlay(false, false, "wrist", "off", "game", true, "on"), New().VrPlay);

        Assert.True((await New().SetVrPlayAsync(true, null, null, ct: TestUtil.Ct)).Success);
        Assert.Equal(new CyberpunkVrPlay(true, false, "wrist", "off", "game", true, "on"), New().VrPlay);
        Assert.True((await New().SetVrPlayAsync(null, true, null, ct: TestUtil.Ct)).Success);

        Assert.Equal(new CyberpunkVrPlay(true, true, "wrist", "off", "game", true, "on"), New().VrPlay);
        Same("enabled = true\n[comfort] # corpo\nwalk = \"hand\"\nvignette = 0.5\n[stereo]\nmode = \"depth\" # meu\n[start]\nenter = 4\n", VrToml);
        await New().SetVrPlayAsync(false, false, "screen", ct: TestUtil.Ct);
        Assert.Equal(new CyberpunkVrPlay(false, false, "screen", "off", "game", true, "on"), New().VrPlay);
        await New().SetVrPlayAsync(null, null, "wrist", ct: TestUtil.Ct);
        Assert.Equal(new CyberpunkVrPlay(false, false, "wrist", "off", "game", true, "on"), New().VrPlay);
        Assert.Contains("hud = \"wrist\"", File.ReadAllText(VrToml), StringComparison.Ordinal);

        await New().SetVrPlayAsync(null, null, null, "2:3", "quality", false, ct: TestUtil.Ct);
        Assert.Equal(new CyberpunkVrPlay(false, false, "wrist", "2:3", "quality", false, "on"), New().VrPlay);
        Assert.Contains("[frames]\nratio = \"2:3\"", File.ReadAllText(VrToml), StringComparison.Ordinal);
        Assert.Contains("[dlss]\nfrom = \"game\"\nmode = \"quality\"", File.ReadAllText(VrToml), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => CyberpunkVrConfig.SetPlay(VrToml, null, null, null, "9:1"));
        Assert.Throws<ArgumentException>(() => CyberpunkVrConfig.SetPlay(VrToml, null, null, null, "game"));
        File.WriteAllText(VrToml, "[dlss]\nmode = \"outro\"\n");
        Assert.Equal("game", New().VrPlay.Dlss);
        Assert.Equal("on", New().VrPlay.Latency);
        Assert.True(New().VrPlay.FollowBody);
        CyberpunkVrConfig.SetPlay(VrToml, null, null, null, followBody: false);
        Assert.False(New().VrPlay.FollowBody);
        Assert.Contains("[comfort]\nbody_tracking = false", File.ReadAllText(VrToml), StringComparison.Ordinal);
        Assert.True(New().VrPlay.ManualReload);
        await New().SetVrPlayAsync(null, null, null, manualReload: false, ct: TestUtil.Ct);
        Assert.False(New().VrPlay.ManualReload);
        Assert.Contains("reload = \"simple\"", File.ReadAllText(VrToml), StringComparison.Ordinal);
        await New().SetVrPlayAsync(null, null, null, manualReload: true, ct: TestUtil.Ct);
        Assert.True(New().VrPlay.ManualReload);
        var shown = New().VrPlay.BodyItems;
        await New().SetVrPlayAsync(null, null, null, bodyItems: !shown, ct: TestUtil.Ct);
        Assert.Equal(!shown, New().VrPlay.BodyItems);
        Assert.Contains($"body_items = {(shown ? "false" : "true")}", File.ReadAllText(VrToml), StringComparison.Ordinal);
        CyberpunkVrConfig.SetPlay(VrToml, null, null, null, latency: "game");
        Assert.Equal("game", New().VrPlay.Latency);
        Assert.Contains("[latency]\nmode = \"game\"", File.ReadAllText(VrToml), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => CyberpunkVrConfig.SetPlay(VrToml, null, null, null, latency: "outro"));
    }

    [Fact]
    public async Task MonitorPlay_StartsAsTheGameAndDoesNotTouchVr()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(VrToml)!);
        File.WriteAllText(VrToml, "enabled = false\n[dlss]\nmode = \"quality\"\n");
        Assert.Equal(new MonitorPlay("game", "game", false, "game"), New().MonitorPlay);

        var vr = New().VrPlay;
        Assert.True((await New().SetMonitorPlayAsync("nvidia", "dlaa", true, "on", ct: TestUtil.Ct)).Success);
        Assert.Equal(new MonitorPlay("nvidia", "dlaa", true, "on"), New().MonitorPlay);
        Assert.Equal(vr, New().VrPlay);
        Assert.True((await New().SetMonitorPlayAsync(frames: "reprojection", ct: TestUtil.Ct)).Success);
        Assert.Equal(new MonitorPlay("reprojection", "dlaa", true, "on"), New().MonitorPlay);
        Assert.Equal(0, New().VrPlay.Sharpness);
        Assert.True((await New().SetMonitorPlayAsync(sharpness: 0.3, ct: TestUtil.Ct)).Success);
        Assert.True((await New().SetVrPlayAsync(null, null, null, sharpness: 0.45, ct: TestUtil.Ct)).Success);
        Assert.Equal((0.3, 0.45), (New().MonitorPlay.Sharpness, New().VrPlay.Sharpness));
        Assert.Throws<ArgumentException>(() => CyberpunkVrConfig.SetMonitor(VrToml, frames: "1:1"));
    }

    [Fact]
    public async Task EnterVr_OnlyWithTheGameOpen()
    {
        Game();
        Assert.False((await New().EnterVrAsync(TestUtil.Ct)).Success);
        Assert.False(File.Exists(VrToml));

        _running = DateTime.Now;
        Assert.True((await New().EnterVrAsync(TestUtil.Ct)).Success);
        Assert.True((await New().EnterVrAsync(TestUtil.Ct)).Success);
        Assert.Equal((2, true), (New().VrStart.Enter, CyberpunkVrConfig.Get(VrToml)));
    }

    [Fact]
    public async Task Launch_InVr_SkipsTheLauncher_UnlessTheGameHasItsOwnMods()
    {
        Game();
        Write(Path.Combine(_steam, "steam.exe"), "x");
        await New().SetVrAsync(true, TestUtil.Ct);
        Assert.True(New().Launch().Success);
        Assert.Equal(Path.Combine(_steam, "steam.exe"), _started[0].FileName);
        Assert.Equal("-applaunch 1091500 --launcher-skip -skipStartScreen", _started[0].Arguments);

        Write(Path.Combine(_game, "mods", "outro", "info.json"), "{}");
        Assert.True(New().Launch().Success);
        Assert.Equal(CyberpunkInstaller.SteamLaunchUrl, _started[1].FileName);
    }

    [Fact]
    public async Task VrToml_ReadOnlyOrNotUtf8_IsNotDamaged()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(VrToml)!);
        byte[] latin1 = [.. "# opção\nenabled = false\n"u8.ToArray().Select(b => b), 0xE7];
        File.WriteAllBytes(VrToml, latin1);
        Assert.Contains("UTF-8", (await New().SetVrAsync(true, TestUtil.Ct)).Message);
        Assert.Equal(latin1, File.ReadAllBytes(VrToml));

        File.WriteAllText(VrToml, "enabled = false\n");
        File.SetAttributes(VrToml, FileAttributes.ReadOnly);
        Assert.False((await New().SetVrAsync(true, TestUtil.Ct)).Success);
        Same("enabled = false\n", VrToml);
    }

    [Fact]
    public async Task WithoutHeadsetSoftware_InstallsAndOpensNormally()
    {
        await New().SetVrAsync(true, TestUtil.Ct);
        await Installed();

        Assert.Null(New().Inspect().OpenXr);
        Assert.Contains(New().Detect().Notes, n => n is { Id: "vr", Warning: true });
        Assert.True(New().Launch().Success);
    }

    [Theory]
    [InlineData("virtualdesktop-openxr.json", "Virtual Desktop")]
    [InlineData("steamxr_win64.json", "SteamVR")]
    [InlineData("outro.json", "Runtime X")]
    public void OpenXr_ShowsTheActiveRuntime(string file, string name)
    {
        _openXr = Path.Combine(_root, "xr", file);
        Write(_openXr, "{ \"runtime\": { \"name\": \"Runtime X\", \"library_path\": \"x.dll\" } }");
        Assert.Equal((name, true), (New().Inspect().OpenXr!.Name, New().Inspect().OpenXr!.Exists));

        File.Delete(_openXr);
        Assert.False(New().Inspect().OpenXr!.Exists);
    }

    // ------------------------------------------------------------------ outros mods

    [Fact]
    public async Task OtherMods_AreReportedOnce_AndNeverTouched()
    {
        Game();
        string[] others =
        [
            @"red4ext\RED4ext.dll", @"bin\x64\winmm.dll", @"bin\x64\version.dll", @"bin\x64\plugins\cyber_engine_tweaks.asi", @"bin\x64\dxgi.dll",
            @"bin\x64\ReShade.ini", @"bin\x64\dinput8.dll", "vortex.deployment.json",
        ];
        foreach (var other in others)
        {
            Write(Path.Combine(_game, other), "de outro");
        }

        Write(Path.Combine(BinDir, "d3d11.dll"), "Microsoft Corporation"); // cópia da original não conta
        var found = New().Inspect().Conflicts;

        Assert.Equal(["RED4ext", "Cyber Engine Tweaks", "ReShade", "Vortex", "dinput8.dll"], found.Select(c => c.Name));
        Assert.Contains(@"bin\x64\winmm.dll", found[0].Files);
        Assert.True((await Install()).Success);
        Assert.True((await Uninstall()).Success);
        Assert.All(others, o => Same("de outro", Path.Combine(_game, o)));
    }

    [Fact]
    public void OtherVrMod_ClaimsItsProxy()
    {
        Game();
        Write(Path.Combine(BinDir, "CyberpunkVR.ini"), "x");
        Write(Path.Combine(BinDir, "dxgi.dll"), "x");

        var conflict = Assert.Single(New().Inspect().Conflicts);
        Assert.Equal("othervr", conflict.Id);
        Assert.Equal(2, conflict.Files.Count);
    }

    // ------------------------------------------------------------------ última abertura

    private static string Stamp(DateTime at) => at.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);

    private void ProxyLog(DateTime at, params string[] lines) => ProxyLogAt(Path.Combine(BinDir, "modbridge.log"), at, lines);

    private static void ProxyLogAt(string file, DateTime at, params string[] lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.AppendAllText(file, string.Concat(
            lines.Prepend(@"[proxy] proxy carregada em D:\jogo\bin\x64\Cyberpunk2077.exe (repassa para System32\hid.dll)").Select(l => $"{Stamp(at)} {l}\r\n")));
    }

    [Fact]
    public async Task LastStart_On()
    {
        await Installed();
        Assert.Null(New().Inspect().LastStart);
        ProxyLog(DateTime.Now.AddMinutes(1), "[cyberpunk] Cyberpunk 2077 2.51: versão conhecida", "[proxy] modbridge_cyberpunk.dll ligada");

        var start = New().Inspect().LastStart!;

        Assert.True(start.On);
        Assert.Null(start.Reason);
        Assert.Contains(New().Detect().Notes, n => n is { Id: "start", Warning: false });
    }

    [Theory]
    [InlineData("[cyberpunk] desligado: versão desconhecida do jogo: arquivo 3.0.90.1, produto 3.0.1", "não conhece esta versão")]
    [InlineData("[proxy] o jogo segue sem o ModBridge: modbridge_cyberpunk.dll não está na pasta da proxy", "antivírus")]
    [InlineData("[cyberpunk] desligado: sem a pasta LOCALAPPDATA", "Sem a pasta LOCALAPPDATA.")]
    [InlineData("[proxy] modbridge_cyberpunk.dll carregada, mas ficou desligada (código 2); veja as linhas dela", "sem dizer o motivo")]
    public async Task LastStart_Off_SaysWhy(string line, string expected)
    {
        await Installed();
        ProxyLog(DateTime.Now.AddMinutes(1), "[proxy] modbridge_cyberpunk.dll ligada");
        ProxyLog(DateTime.Now.AddMinutes(2), line);

        var start = New().Inspect().LastStart!;

        Assert.False(start.On);
        Assert.Contains(expected, start.Reason);
        Assert.Contains(New().Detect().Notes, n => n is { Id: "start", Warning: true });
    }

    [Fact]
    public async Task LastStart_FromBeforeTheInstall_DoesNotCount()
    {
        Game();
        ProxyLog(DateTime.Now.AddHours(-1), "[cyberpunk] desligado: motivo velho");
        await Installed();

        Assert.Null(New().Inspect().LastStart);
    }

    [Fact]
    public async Task LastStart_UsesTheNewestLog_AndTheReadingAndVrLines()
    {
        await Installed();
        await New().SetVrAsync(true, TestUtil.Ct);
        var at = DateTime.Now.AddMinutes(5);
        ProxyLog(DateTime.Now.AddMinutes(1), "[proxy] modbridge_cyberpunk.dll ligada");
        var fallback = Path.Combine(_data, "ModBridge", "modbridge.log");
        ProxyLogAt(fallback, at, "[proxy] modbridge_cyberpunk.dll ligada", "[cyberpunk] VR ligado: procurando o headset", "[cyberpunk] headset não encontrado. Tentando de novo sozinho");
        string Utc(int seconds) => at.ToUniversalTime().AddSeconds(seconds).ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", System.Globalization.CultureInfo.InvariantCulture);
        Write(Path.Combine(_data, "ModBridge", "cyberpunk", "modbridge-cyberpunk.log"),
            $"{Utc(-60)} ERROR modbridge-leitura mb_cyberpunk_rtti::session: leitura desligada: velho\n"
            + $"{Utc(3)}  INFO modbridge-leitura mb_cyberpunk_rtti::session: jogador encontrado\n");

        var start = New().Inspect().LastStart!;
        Assert.Equal((fallback, true, false, "Headset não encontrado."), (start.LogFile, start.On, start.VrOn, start.VrReason));
        Assert.Null(start.Reason);

        File.AppendAllText(New().GameLogFile,
            $"{Utc(4)} ERROR modbridge-leitura mb_cyberpunk_rtti::session: leitura desligada: gamePuppet com herança inesperada\n{Utc(5)}  INFO main mb_vr: a imagem do jogo está no headset\n");
        start = New().Inspect().LastStart!;
        Assert.Contains("herança inesperada", start.Reason);
        Assert.True(start.VrOn);
    }

    /// <summary>Linhas copiadas de uma abertura de verdade.</summary>
    [Fact]
    public void Logs_FromTheRealGame_AreUnderstood()
    {
        string[] proxy =
        [
            @"2026-12-26 05:05:52.413 [proxy] proxy carregada em D:\Jogos\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe (repassa para System32\hid.dll)",
            "2026-12-26 05:05:52.415 [cyberpunk] Cyberpunk 2077 2.51: versão conhecida",
            @"2026-12-26 05:05:52.480 [cyberpunk] leitura ligada; detalhes em C:\Users\x\AppData\Local\ModBridge\cyberpunk",
            "2026-12-26 05:05:52.480 [proxy] modbridge_cyberpunk.dll ligada",
        ];
        var start = CyberpunkLogs.ParseProxy(proxy, "modbridge.log")!;
        Assert.True(start.On);
        Assert.Null(start.Reason);

        var utc = start.At.ToUniversalTime().AddSeconds(1).ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", System.Globalization.CultureInfo.InvariantCulture);
        start = CyberpunkLogs.WithGameLog(start, [$"{utc} ERROR modbridge-leitura mb_cyberpunk_rtti::session: leitura desligada: entEntity: descritor ilegível"]);
        Assert.Equal("A leitura do jogo parou (entEntity: descritor ilegível).", start.Reason);
    }

    /// <summary>As mensagens do mb-vr-d3d12 (control.rs e session.rs).</summary>
    [Theory]
    [InlineData(null, null, "VR desligado até C:\\x\\vr.toml ter enabled = true")]
    [InlineData(false, "O headset não chegou a mostrar a imagem.", "VR ligado: procurando o headset")]
    [InlineData(false, "Headset desligado.", "VR ligado: procurando o headset", "headset desligado. Tentando de novo sozinho")]
    [InlineData(true, null, "VR ligado: procurando o headset", "a imagem do jogo está no headset", "VR desligado: o jogo está como antes")]
    [InlineData(false, "A sessão terminou.", "a imagem do jogo está no headset",
        "VR desligado: a sessão terminou. O jogo segue na tela normal; para tentar de novo, desligue e ligue o VR")]
    public void Logs_VrLines(bool? on, string? reason, params string[] lines)
    {
        string[] log = ["[proxy] proxy carregada em C:\\x\\Cyberpunk2077.exe (repassa para System32\\hid.dll)", "[proxy] modbridge_cyberpunk.dll ligada", .. lines.Select(l => "[cyberpunk] " + l)];

        var start = CyberpunkLogs.ParseProxy([.. log.Select(l => "2026-12-26 05:05:52.413 " + l)], "x")!;

        Assert.Equal((true, null, on, reason), (start.On, start.Reason, start.VrOn, start.VrReason));
    }

    [Fact]
    public async Task GameOpen_WithoutTheProxy_SaysItDidNotLoad()
    {
        await Installed();
        _running = DateTime.Now.AddMinutes(-2);
        Assert.True(New().Inspect().NotLoaded);

        _running = DateTime.Now.AddSeconds(-5); // ainda abrindo
        Assert.False(New().Inspect().NotLoaded);
    }

    // ------------------------------------------------------------------ abrir, pacote e diagnóstico

    [Fact]
    public void Launch_UsesSteam_OrTheExecutableOutsideIt()
    {
        Game();
        Assert.True(New().Launch().Success);
        Assert.Equal("steam://rungameid/1091500", _started[0].FileName);

        var other = Path.Combine(_root, "Avulso");
        Game(directory: other);
        var installer = New();
        installer.ChosenDirectory = other;
        Assert.True(installer.Launch().Success);
        Assert.Equal(Path.Combine(other, "bin", "x64", "Cyberpunk2077.exe"), _started[1].FileName);

        _running = DateTime.Now;
        Assert.False(New().Launch().Success);
        Assert.Equal(2, _started.Count);
    }

    [Fact]
    public async Task PackageWithoutTheDlls_InstallsNothing()
    {
        Game();
        File.Delete(Path.Combine(_payload, "bin", "x64", "hid.dll"));

        Assert.Null(New().Inspect().BundledPayload);
        Assert.False((await Install()).Success);
        AssertClean();
    }

    [Fact]
    public void FindBundledMod_IsTheFolderWithBothDlls()
    {
        var app = Path.Combine(_root, "app");
        var mods = Path.Combine(app, "mods", "cyberpunk");
        Write(Path.Combine(mods, "bin", "x64", "hid.dll"), "x");
        Assert.Null(GameInstallers.FindBundledMod("cyberpunk", app, searchDevelopmentBuild: false));

        Write(Path.Combine(mods, "bin", "x64", "modbridge_cyberpunk.dll"), "x");
        Assert.Equal(mods, GameInstallers.FindBundledMod("cyberpunk", app, searchDevelopmentBuild: false));
    }

    [Fact]
    public async Task Diagnostics_ShowInstallStartAndOtherMods()
    {
        await Installed();
        Write(Path.Combine(BinDir, "winmm.dll"), "RED4ext");
        ProxyLog(DateTime.Now.AddMinutes(1), "[cyberpunk] desligado: motivo novo");
        var facts = new DiagnosticFacts { Bridge = BridgeState.Running, BridgeAnswers = true, Ai = AiStatus.Disabled(null), Games = [("cyberpunk", "Cyberpunk 2077", New().Detect())] };

        var items = DiagnosticChecks.Evaluate(facts).Where(i => i.Id.StartsWith("game:cyberpunk", StringComparison.Ordinal)).ToList();

        Assert.Equal(["game:cyberpunk", "game:cyberpunk:start", "game:cyberpunk:mod:red4ext"], items.Select(i => i.Id));
        Assert.Equal([DiagnosticLevel.Ok, DiagnosticLevel.Warning, DiagnosticLevel.Warning], items.Select(i => i.Level));
        Assert.Contains("Motivo novo.", items[1].Text);
    }
}
