using System.Diagnostics;
using ModBridge.Installers;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>Dark Souls III contra pastas falsas. Nada toca o jogo, a Steam ou os dados de verdade.</summary>
public sealed class DarkSouls3InstallerTests : IDisposable
{
    private readonly string _root = TestUtil.NewTempDirectory("darksouls3");
    private readonly string _common;
    private readonly string _game;
    private readonly string _payload;
    private readonly List<ProcessStartInfo> _started = [];
    private string _home;
    private DateTime? _running;
    private Action<string, string>? _mover;

    public DarkSouls3InstallerTests()
    {
        _common = Path.Combine(_root, "Steam", "steamapps", "common");
        _game = Path.Combine(_common, "DARK SOULS III");
        _payload = Path.Combine(_root, "dist");
        _home = Path.Combine(_root, "Programa", "dados");
        Game("1.15.2.0");
        Pack("v1");
    }

    private string Bin => Path.Combine(_game, "Game");

    private string Proxy => Path.Combine(Bin, "dinput8.dll");

    private string Mod => Path.Combine(Bin, "modbridge_darksouls3.dll");

    private string HomeFile => Path.Combine(Bin, "modbridge-dados.txt");

    private string Data => Path.Combine(_home, "darksouls3");

    public void Dispose() => TestUtil.TryDelete(_root);

    private GraphicsCard? _card;

    private ConnectorInstaller New() => new(Connectors.Find("darksouls3")!, new DllGameInstallerOptions
    {
        SteamDirectoryLocator = () => Path.Combine(_root, "Steam"),
        FileVersionReader = f => File.Exists(f) ? File.ReadAllText(f) : null,
        BundledPayloadLocator = () => _payload,
        HomeDirectory = _home,
        GameStartedAt = _ => _running,
        ProcessStarter = _started.Add,
        GraphicsCardReader = () => _card,
        FileMover = _mover,
    });

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private void Game(string version) => Write(Path.Combine(Bin, "DarkSoulsIII.exe"), version);

    private void Pack(string version)
    {
        Write(Path.Combine(_payload, "Game", "dinput8.dll"), "proxy " + version);
        Write(Path.Combine(_payload, "Game", "modbridge_darksouls3.dll"), "mod " + version);
    }

    private Task<InstallResult> Install() => New().InstallAsync(new GameInstallTarget("game", "x", Bin, null), _payload, TestUtil.Ct);

    private Task<InstallResult> Uninstall() => New().UninstallAsync(new GameInstallTarget("game", "x", Bin, null), TestUtil.Ct);

    private void AssertClean(params string[] others) =>
        Assert.Equal(new[] { "DarkSoulsIII.exe" }.Concat(others).Order(), Directory.EnumerateFiles(Bin).Select(f => Path.GetFileName(f)!).Order());

    [Fact]
    public async Task Install_WarnsAboutOnline_AndRemoveLeavesTheFolderAsItWas()
    {
        var before = New().Detect();
        Assert.Equal(InstallState.GameFound, before.State);
        Assert.Contains("offline", before.Message);
        Assert.Contains("banir", before.Message);

        var result = await Install();

        Assert.True(result.Success, result.Message);
        Assert.Contains("offline", result.Message);
        Assert.Equal("proxy v1", File.ReadAllText(Proxy));
        Assert.Equal("mod v1", File.ReadAllText(Mod));
        Assert.Equal(InstallState.Installed, New().Detect().State);

        Assert.True((await Uninstall()).Success);
        AssertClean();
    }

    [Fact]
    public async Task AnotherModsDll_StopsTheInstall_AndStays()
    {
        Write(Proxy, "Mod Engine");

        var status = New().Detect();
        var result = await Install();
        await Uninstall();

        Assert.Empty(status.Targets);
        Assert.Contains("Mod Engine", status.Message);
        Assert.False(result.Success);
        Assert.Equal("Mod Engine", File.ReadAllText(Proxy));
        AssertClean("dinput8.dll");
    }

    [Fact]
    public async Task Remove_NeverSaysOnlineIsSafe_WhenSomethingStayed()
    {
        Assert.True((await Install()).Success);
        File.WriteAllText(Proxy, "trocada por outro mod");

        var result = await Uninstall();

        Assert.False(result.Success);
        Assert.Contains("dinput8.dll", result.Message);
        Assert.True(File.Exists(Proxy));
    }

    [Fact]
    public async Task OtherVersions_AreRefused()
    {
        Game("1.15.3.0");

        Assert.Equal(InstallState.UnsupportedVersion, New().Detect().State);
        Assert.False((await Install()).Success);
        AssertClean();
    }

    [Fact]
    public async Task GameOpen_RefusesToTouchTheFiles()
    {
        _running = DateTime.Now;

        Assert.False((await Install()).Success);
        Assert.False(New().Launch().Success);
        AssertClean();
    }

    [Fact]
    public async Task AnInstallThatStopsHalfway_IsRepaired()
    {
        _mover = (_, _) => throw new IOException("caiu");
        Assert.False((await Install()).Success);
        Assert.Equal(ModFilesState.Incomplete, New().Inspect().Files);

        _mover = null;
        var result = await Install();

        Assert.True(result.Success, result.Message);
        Assert.Contains("consertado", result.Message);
        Assert.Equal(ModFilesState.Complete, New().Inspect().Files);

        Pack("v2");
        Assert.Equal(InstallState.Outdated, New().Detect().State);
        Assert.True((await Install()).Success);
        Assert.Equal("mod v2", File.ReadAllText(Mod));
    }

    [Fact]
    public void TheFolder_CanBeTheGameItsBinOrALibrary()
    {
        var installer = New();

        Assert.Equal(_game, installer.ResolveGameDirectory(_game));
        Assert.Equal(_game, installer.ResolveGameDirectory(Bin));
        Assert.Equal(_game, installer.ResolveGameDirectory(Path.Combine(_root, "Steam")));
        Assert.Null(installer.ResolveGameDirectory(_root));
    }

    [Fact]
    public void Launch_GoesThroughSteam()
    {
        Assert.True(New().Launch().Success);
        Assert.Equal("steam://rungameid/374320", Assert.Single(_started).FileName);
    }

    [Fact]
    public async Task ImageChoices_AreKept_WithoutTouchingTheRest()
    {
        var installer = New();
        Assert.Equal(new MonitorPlay(), installer.MonitorPlay);

        Assert.True((await installer.SetMonitorPlayAsync(dlss: "quality", ownDlss: true, fill: true, ct: TestUtil.Ct)).Success);
        Assert.True((await installer.SetMonitorPlayAsync(frames: "nvidia", ct: TestUtil.Ct)).Success);

        Assert.Equal(new MonitorPlay("nvidia", "quality", true, "game", true), installer.MonitorPlay);
        Assert.Null(installer.MonitorPlay.Sharpness);
        Assert.True((await installer.SetMonitorPlayAsync(sharpness: 0.5, ct: TestUtil.Ct)).Success);
        Assert.Equal(new MonitorPlay("nvidia", "quality", true, "game", true, 0.5), installer.MonitorPlay);
        var text = File.ReadAllText(installer.ConfigFile);
        Assert.Contains("[monitor]", text);
        Assert.Contains("window = \"fill\"", text);
        Assert.DoesNotContain("Cyberpunk", text);
    }

    [Fact]
    public async Task FriendLife_StartsInTheCorner_AndKeepsTheImageChoices()
    {
        var installer = New();
        Assert.Equal("corner", installer.Chosen["friend_life"]);
        Assert.True((await installer.SetMonitorPlayAsync(dlss: "quality", ownDlss: true, ct: TestUtil.Ct)).Success);
        Assert.True((await installer.SetChoiceAsync("friend_life", "both", TestUtil.Ct)).Success);
        Assert.Equal(("both", "quality"), (installer.Chosen["friend_life"], installer.MonitorPlay.Dlss));
        await Assert.ThrowsAsync<ArgumentException>(() => installer.SetChoiceAsync("friend_life", "pés", TestUtil.Ct));
    }

    [Fact]
    public async Task NvidiaFiles_AreCopiedFromAnotherGame_NewestFirst_AndTheSourceStays()
    {
        Assert.Equal(["nvngx_dlss.dll", "nvngx_dlssg.dll"], New().Inspect().MissingNvidia);
        var old = Path.Combine(_common, "Antigo", "nvngx_dlss.dll");
        var recent = Path.Combine(_common, "Novo", "bin", "x64", "nvngx_dlss.dll");
        Write(old, "2.4.0.0");
        Write(recent, "310.1.0.0");
        Write(Path.Combine(_common, "Outro", "nvngx_dlss.dll"), "3.7.20.0");

        var first = await New().FindNvidiaAsync(ct: TestUtil.Ct);

        Assert.False(first.Success);
        Assert.Contains("nvngx_dlssg.dll", first.Message);
        Assert.Equal("310.1.0.0", File.ReadAllText(Path.Combine(Data, "nvngx_dlss.dll")));
        Assert.True(File.Exists(recent));

        var folder = Path.Combine(_root, "Escolhida");
        Write(Path.Combine(folder, "nvngx_dlssg.dll"), "310.1.0.0");
        Assert.True((await New().FindNvidiaAsync(folder, TestUtil.Ct)).Success);
        Assert.Empty(New().Inspect().MissingNvidia);
    }

    [Theory]
    [InlineData(0x10DE, 0x2503, "NVIDIA GeForce RTX 3060", true, false)]
    [InlineData(0x10DE, 0x2208, "NVIDIA GeForce RTX 3080 Ti", true, false)]
    [InlineData(0x10DE, 0x2786, "NVIDIA GeForce RTX 4070", true, true)]
    [InlineData(0x10DE, 0x2C05, "NVIDIA GeForce RTX 5070 Ti", true, true)]
    [InlineData(0x10DE, 0x21C4, "NVIDIA GeForce GTX 1660 SUPER", false, false)]
    [InlineData(0x1002, 0x73DF, "AMD Radeon RX 6700 XT", false, false)]
    public async Task OnlyTheFilesTheCardUses_AreAskedFor(int vendor, int device, string name, bool dlss, bool frames)
    {
        _card = GraphicsCard.Of(vendor, device, name);
        Assert.Equal((dlss, frames), (_card.Dlss, _card.Frames));
        string[] wanted = [.. dlss ? ["nvngx_dlss.dll"] : Array.Empty<string>(), .. frames ? ["nvngx_dlssg.dll"] : Array.Empty<string>()];
        Assert.Equal(wanted, New().Inspect().MissingNvidia);
        Write(Path.Combine(_common, "Outro", "nvngx_dlss.dll"), "310.1.0.0");
        Assert.Equal(!frames, (await New().FindNvidiaAsync(ct: TestUtil.Ct)).Success);
    }

    [Fact]
    public async Task IntelFiles_AreAskedFor_OnlyWhenThePersonChoosesXess()
    {
        Assert.True((await Install()).Success);
        string[] both = ["libxell.dll", "libxess_fg.dll"];
        Assert.Equal(both, New().Inspect().MissingIntel);
        Assert.DoesNotContain(New().Detect().Notes, n => n.Text.Contains("libxell.dll", StringComparison.Ordinal));
        Assert.True((await New().SetMonitorPlayAsync(frames: "xess", ct: TestUtil.Ct)).Success);
        Assert.Contains(New().Detect().Notes, n => n.Text.Contains("libxell.dll e libxess_fg.dll", StringComparison.Ordinal));
        foreach (var name in both)
        {
            Write(Path.Combine(Data, name), "3.0.2");
        }

        Assert.Empty(New().Inspect().MissingIntel);
    }

    [Fact]
    public void Saves_AreInTheModBridgeFolder_NeverTheNormalOnes()
    {
        Assert.Null(New().FindSaves());
        var folder = Path.Combine(_home, "saves", "darksouls3");
        Write(Path.Combine(folder, "0110", "DS30000.sl2"), "save");
        Assert.Equal(new GameSaves(folder, "*.sl2"), New().FindSaves());
    }

    [Fact]
    public async Task TheGame_IsToldWhereTheDataIs_AndTheSavesFollowTheChoice()
    {
        Assert.True((await Install()).Success);
        Assert.Equal(_home, File.ReadAllText(HomeFile));
        var before = Path.Combine(_home, "saves", "darksouls3", "0110", "DS30000.sl2");
        Write(before, "com o mod");
        Write(Path.Combine(Data, "vr.toml"), "antes");

        _home = Path.Combine(_root, "Outra", "dados");
        Write(Path.Combine(Data, "vr.toml"), "daqui");
        Assert.True(New().Launch().Success);

        Assert.Equal(_home, File.ReadAllText(HomeFile));
        Assert.Equal("com o mod", File.ReadAllText(Path.Combine(_home, "saves", "darksouls3", "0110", "DS30000.sl2")));
        Assert.Equal("daqui", File.ReadAllText(Path.Combine(Data, "vr.toml"))); // o que já existe na nova não é trocado
        Assert.True(File.Exists(before));

        var target = Assert.Single(New().Detect().Targets);
        Assert.True((await New().UninstallAsync(target, TestUtil.Ct)).Success);
        Assert.False(File.Exists(HomeFile));
        Assert.True(File.Exists(before));
    }

    [Fact]
    public async Task TheLastStart_ComesFromTheProxyLog()
    {
        Assert.True((await Install()).Success);
        var at = DateTime.Now.AddMinutes(1).ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
        Write(Path.Combine(Bin, "modbridge.log"),
            $"{at} [proxy] proxy carregada em DarkSoulsIII.exe\n{at} [darksouls3] desligado: versão desconhecida do jogo: 1.4.1.0\n");

        var start = New().Inspect().LastStart;

        Assert.NotNull(start);
        Assert.False(start.On);
        Assert.Contains("não conhece esta versão", start.Reason);
    }
}
