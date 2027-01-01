using System.Diagnostics;
using ModBridge.Installers;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>O que o remake tem de próprio: o executável na raiz e o VR. O que é comum está em <see cref="DarkSouls3InstallerTests"/>.</summary>
public sealed class ResidentEvil4RemakeInstallerTests : IDisposable
{
    private readonly string _root = TestUtil.NewTempDirectory("re4");
    private readonly string _game;
    private readonly string _payload;
    private bool _open;

    public ResidentEvil4RemakeInstallerTests()
    {
        _game = Path.Combine(_root, "Jogos", "RESIDENT EVIL 4  BIOHAZARD RE4");
        _payload = Path.Combine(_root, "dist");
        Directory.CreateDirectory(_game);
        Directory.CreateDirectory(_payload);
        var exe = new byte[512];
        "MZ"u8.CopyTo(exe);
        BitConverter.GetBytes(128).CopyTo(exe, 60);
        "PE"u8.CopyTo(exe.AsSpan(128));
        BitConverter.GetBytes(0x69A8F652).CopyTo(exe, 136);
        BitConverter.GetBytes(0x0E405000).CopyTo(exe, 208);
        File.WriteAllBytes(Path.Combine(_game, "re4.exe"), exe);
        foreach (var name in new[] { "dinput8.dll", "modbridge_re4.dll" })
        {
            File.WriteAllText(Path.Combine(_payload, name), "nosso " + name);
        }
    }

    public void Dispose() => TestUtil.TryDelete(_root);

    private DllGameInstallerOptions Options => new()
    {
        SteamDirectoryLocator = () => null,
        BundledPayloadLocator = () => _payload,
        HomeDirectory = Path.Combine(_root, "dados"),
        GameStartedAt = _ => _open ? DateTime.Now : null,
        ProcessStarter = (ProcessStartInfo _) => { },
    };

    private ConnectorInstaller New() => new(Connectors.Find("re4")!, Options) { ChosenDirectory = _game };

    [Fact]
    public async Task Install_GoesBesideTheExecutable_AndRemoveLeavesTheFolderAsItWas()
    {
        var target = Assert.Single(New().Detect().Targets);
        Assert.Equal("22377325", target.GameVersion);
        var result = await New().InstallAsync(target, _payload, TestUtil.Ct);
        Assert.True(result.Success, result.Message);
        Assert.Equal("nosso modbridge_re4.dll", File.ReadAllText(Path.Combine(_game, "modbridge_re4.dll")));
        Assert.Equal(InstallState.Installed, New().Detect().State);
        File.WriteAllText(Path.Combine(_game, "modbridge.log"), "da última abertura");
        Assert.True((await New().UninstallAsync(target, TestUtil.Ct)).Success);
        Assert.Equal("re4.exe", Path.GetFileName(Assert.Single(Directory.EnumerateFileSystemEntries(_game))));
    }

    [Fact]
    public async Task Vr_StartsOff_AndItsChoicesDoNotTouchTheMonitor()
    {
        var game = New();
        Assert.Equal("3d", game.Chosen["scenes"]);
        Assert.False(game.VrEnabled);
        Assert.True((await game.SetMonitorPlayAsync(frames: "reprojection", ct: TestUtil.Ct)).Success);
        Assert.True((await game.SetVrAsync(true, TestUtil.Ct)).Success);
        Assert.True((await game.SetVrPlayAsync(frames: "nvidia", dlss: "quality", ownDlss: true, manualReload: false, ct: TestUtil.Ct)).Success);
        Assert.True(game.VrEnabled);
        Assert.Equal(("nvidia", "quality", true, false), (game.VrPlay.Frames, game.VrPlay.Dlss, game.VrPlay.OwnDlss, game.VrPlay.ManualReload));
        Assert.Equal(("reprojection", "game"), (game.MonitorPlay.Frames, game.MonitorPlay.Dlss));
        Assert.True((await game.SetVrAsync(false, TestUtil.Ct)).Success);
        Assert.False(game.VrEnabled);
        Assert.Equal("nvidia", game.VrPlay.Frames);
    }

    [Fact]
    public async Task Laser_StartsOff_AndIsTheSameKeyThePanelChanges()
    {
        var game = New();
        Assert.Equal("false", game.Chosen["laser"]);
        Assert.True(game.VrPlay.BodyItems);
        Assert.True((await game.SetVrPlayAsync(bodyItems: false, palmByLook: true, keepWeapon: true, ct: TestUtil.Ct)).Success);
        Assert.Equal((false, true, true), (game.VrPlay.BodyItems, game.VrPlay.PalmByLook, game.VrPlay.KeepWeapon));
        Assert.True((await game.SetVrPlayAsync(manualReload: false, ct: TestUtil.Ct)).Success);
        Assert.True((await game.SetChoiceAsync("laser", "true", TestUtil.Ct)).Success);
        Assert.Equal("true", game.Chosen["laser"]);
        var text = File.ReadAllText(game.ConfigFile);
        Assert.Contains("laser = true", text);
        Assert.DoesNotContain("[game]", text);
        await Assert.ThrowsAsync<ArgumentException>(() => game.SetChoiceAsync("laser", "sim", TestUtil.Ct));
    }

    [Fact]
    public async Task EnterVr_OnlyWithTheGameOpen()
    {
        Assert.False((await New().EnterVrAsync(TestUtil.Ct)).Success);
        _open = true;
        Assert.True((await New().EnterVrAsync(TestUtil.Ct)).Success);
        Assert.True((await New().EnterVrAsync(TestUtil.Ct)).Success);
        Assert.True(New().VrEnabled);
        Assert.Contains("enter = 2", File.ReadAllText(New().ConfigFile));
        Assert.Contains("fechar e abrir", (await New().SetVrAsync(false, TestUtil.Ct)).Message);
    }

    [Fact]
    public async Task AGameWithoutVr_RefusesIt()
    {
        var old = new ConnectorInstaller(Connectors.Find("jogo-antigo")!, Options);
        Assert.False(old.HasVr);
        await Assert.ThrowsAsync<InvalidOperationException>(() => old.SetVrAsync(true, TestUtil.Ct));
        Assert.False(File.Exists(old.ConfigFile));
    }
}
