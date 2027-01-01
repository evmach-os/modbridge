using System.Diagnostics;
using ModBridge.Installers;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>Um jogo inventado, de 32 bits: programa de imagem ao lado, teclas à escolha e início na pasta de cima. O que é comum está em <see cref="DarkSouls3InstallerTests"/>.</summary>
public sealed class OldGameInstallerTests : IDisposable
{
    private readonly string _root = TestUtil.NewTempDirectory("jogo-antigo");
    private readonly string _game;
    private readonly string _payload;
    private readonly List<ProcessStartInfo> _started = [];

    public OldGameInstallerTests()
    {
        _game = Path.Combine(_root, "Jogos", "Jogo Antigo");
        _payload = Path.Combine(_root, "dist");
        Game(0x11223344, 0x01000000);
        foreach (var name in new[] { "dinput8.dll", "modbridge_jogo_antigo.dll", "modbridge-imagem.exe" })
        {
            Write(Path.Combine(_payload, "Bin32", name), "nosso " + name);
        }
    }

    private string Bin => Path.Combine(_game, "Bin32");

    public void Dispose() => TestUtil.TryDelete(_root);

    private ConnectorInstaller New() => new(Connectors.Find("jogo-antigo")!, new DllGameInstallerOptions
    {
        SteamDirectoryLocator = () => null,
        BundledPayloadLocator = () => _payload,
        HomeDirectory = Path.Combine(_root, "dados"),
        GameStartedAt = _ => null,
        ProcessStarter = _started.Add,
    }) { ChosenDirectory = _game };

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>Só o cabeçalho de um executável.</summary>
    private void Game(uint date, uint size)
    {
        var exe = new byte[512];
        "MZ"u8.CopyTo(exe);
        BitConverter.GetBytes(128).CopyTo(exe, 60);
        "PE"u8.CopyTo(exe.AsSpan(128));
        BitConverter.GetBytes(date).CopyTo(exe, 136);
        BitConverter.GetBytes(size).CopyTo(exe, 208);
        Directory.CreateDirectory(Bin);
        File.WriteAllBytes(Path.Combine(Bin, "antigo.exe"), exe);
    }

    [Fact]
    public async Task Install_BringsTheImageProgram_AndRemoveLeavesTheFolderAsItWas()
    {
        var target = Assert.Single(New().Detect().Targets);
        Assert.Equal("1.1.0", target.GameVersion);
        var result = await New().InstallAsync(target, _payload, TestUtil.Ct);
        Assert.True(result.Success, result.Message);
        Assert.Equal("nosso modbridge-imagem.exe", File.ReadAllText(Path.Combine(Bin, "modbridge-imagem.exe")));
        Assert.Equal(InstallState.Installed, New().Detect().State);

        File.Delete(Path.Combine(Bin, "modbridge-imagem.exe"));
        Assert.Equal(ModFilesState.Incomplete, New().Inspect().Files);

        Assert.True((await New().UninstallAsync(target, TestUtil.Ct)).Success);
        Assert.Equal("antigo.exe", Path.GetFileName(Assert.Single(Directory.EnumerateFiles(Bin))));
    }

    [Fact]
    public void WithoutTheImageProgram_ThePackageDoesNotCount()
    {
        File.Delete(Path.Combine(_payload, "Bin32", "modbridge-imagem.exe"));
        Assert.Null(New().Inspect().BundledPayload);
    }

    [Fact]
    public void AnotherExecutable_IsRefused_EvenIfItSaysTheSameVersion()
    {
        Game(0x11223345, 0x01000000);
        var status = New().Detect();
        Assert.Equal(InstallState.UnsupportedVersion, status.State);
        Assert.Contains("11223345-1000000", status.Message);
        File.WriteAllText(Path.Combine(Bin, "antigo.exe"), "curto");
        Assert.Equal(InstallState.UnsupportedVersion, New().Detect().State);
    }

    [Fact]
    public async Task Choices_StartModern_AndKeepTheRestOfTheFile()
    {
        var game = New();
        Assert.Equal(("modern", "adapted", "direct"), (game.Chosen["controls"], game.Chosen["foes"], game.Chosen["pickup"]));
        Assert.True((await game.SetMonitorPlayAsync(frames: "nvidia", ct: TestUtil.Ct)).Success);
        Assert.True((await game.SetChoiceAsync("controls", "classic", TestUtil.Ct)).Success);
        Assert.Equal(("classic", "adapted", "nvidia"), (game.Chosen["controls"], game.Chosen["foes"], game.MonitorPlay.Frames));
        await Assert.ThrowsAsync<ArgumentException>(() => game.SetChoiceAsync("controls", "outro", TestUtil.Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => game.SetChoiceAsync("outra", "classic", TestUtil.Ct));
    }

    [Fact]
    public async Task AKey_CanBeAnyOne_ButOnlyAKey()
    {
        var game = New();
        Assert.Equal(("70", "32"), (game.Chosen["key_knife"], game.Chosen["key_dodge"]));
        Assert.True((await game.SetChoiceAsync("key_knife", "86", TestUtil.Ct)).Success);
        Assert.Equal("86", game.Chosen["key_knife"]);
        foreach (var wrong in new[] { "0", "255", "-4", "V", "" })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => game.SetChoiceAsync("key_knife", wrong, TestUtil.Ct));
        }

        File.WriteAllText(game.ConfigFile, "[game]\nkey_knife = \"999\"\nmouse = \"70\"\n");
        Assert.Equal(("70", "100"), (game.Chosen["key_knife"], game.Chosen["mouse"]));
    }

    [Fact]
    public void Launch_StartsFromTheFolderAbove()
    {
        Assert.True(New().Launch().Success);
        Assert.Equal(_game, Assert.Single(_started).WorkingDirectory);
    }
}
