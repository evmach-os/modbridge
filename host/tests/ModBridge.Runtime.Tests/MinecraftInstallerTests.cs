using ModBridge.Installers;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>Detecção e instalação do mod do Minecraft contra uma pasta <c>.minecraft</c> falsa.</summary>
public sealed class MinecraftInstallerTests : IDisposable
{
    private readonly string _root;
    private readonly string _minecraft;
    private string? _bundled;

    public MinecraftInstallerTests()
    {
        _root = TestUtil.NewTempDirectory("mc");
        _minecraft = Path.Combine(_root, ".minecraft");
    }

    public void Dispose() => TestUtil.TryDelete(_root);

    private MinecraftInstaller NewInstaller() => new(_minecraft, () => _bundled);

    [Fact]
    public void Detect_MissingFolder_NotDetected()
    {
        var status = NewInstaller().Detect();

        Assert.Equal(InstallState.NotDetected, status.State);
        Assert.Empty(status.Targets);
        Assert.Contains("não encontrado", status.Message);
    }

    [Fact]
    public void Detect_VanillaOnly_LoaderMissing_WithHelpUrlAndExactVersions()
    {
        TestUtil.CreateVersion(_minecraft, "26.4.1");
        TestUtil.WriteLauncherProfiles(_minecraft, ("vanilla", "Última versão", "latest-release", null));

        var status = NewInstaller().Detect();

        Assert.Equal(InstallState.LoaderMissing, status.State);
        Assert.Equal("https://fabricmc.net/use/installer/", status.HelpUrl);
        Assert.Empty(status.Targets);
        Assert.Contains("26.4.1", status.Message);
        Assert.Contains("0.20.1", status.Message);
        Assert.Contains("Fabric API é opcional", status.Message);
    }

    [Fact]
    public void Detect_IncompatibleFabric_LoaderMissing_ExplainsWhatWasFound()
    {
        TestUtil.WriteLauncherProfiles(_minecraft, ("old", "Fabric antigo", "fabric-loader-0.19.2-26.4.1", null));
        TestUtil.CreateVersion(_minecraft, "fabric-loader-0.20.1-26.3.0");

        var status = NewInstaller().Detect();

        Assert.Equal(InstallState.LoaderMissing, status.State);
        Assert.Contains("incompatível", status.Message);
        Assert.Contains("0.19.2", status.Message);
        Assert.Contains("26.3.0", status.Message);
        Assert.Equal(MinecraftInstaller.FabricInstallerUrl, status.HelpUrl);
    }

    [Fact]
    public void Detect_FabricProfiles_GameFound_OneTargetPerModsFolder()
    {
        var instanceDir = Path.Combine(_root, "instancias", "b");
        TestUtil.WriteLauncherProfiles(
            _minecraft,
            ("a", "Fabric principal", "fabric-loader-0.20.1-26.4.1", null),
            ("b", "Fabric instância", "fabric-loader-0.21.0-26.4.2", instanceDir),
            ("c", "Vanilla", "26.4.1", null));
        TestUtil.CreateVersion(_minecraft, "fabric-loader-0.20.1-26.4.1"); // coberta pelo perfil "a"
        TestUtil.CreateVersion(_minecraft, "26.4.1");

        var status = NewInstaller().Detect();

        Assert.Equal(InstallState.GameFound, status.State);
        Assert.Equal(2, status.Targets.Count);

        var a = Assert.Single(status.Targets, t => t.Id == "profile:a");
        Assert.Equal(Path.Combine(Path.GetFullPath(_minecraft), "mods"), a.ModsDirectory);
        Assert.Equal("0.20.1", a.LoaderVersion);
        Assert.Equal("26.4.1", a.GameVersion);
        Assert.Null(a.InstalledModFile);

        var b = Assert.Single(status.Targets, t => t.Id == "profile:b");
        Assert.Equal(Path.Combine(Path.GetFullPath(instanceDir), "mods"), b.ModsDirectory);
        Assert.Equal("0.21.0", b.LoaderVersion);
        Assert.Contains("Fabric instância", b.DisplayName);
        Assert.Contains("opcional", status.Message);
    }

    [Fact]
    public void Detect_VersionsFolderOnly_TargetsDefaultMods()
    {
        TestUtil.CreateVersion(_minecraft, "fabric-loader-0.20.1-26.4.1");

        var status = NewInstaller().Detect();

        Assert.Equal(InstallState.GameFound, status.State);
        var target = Assert.Single(status.Targets);
        Assert.Equal("version:fabric-loader-0.20.1-26.4.1", target.Id);
        Assert.Equal(Path.Combine(Path.GetFullPath(_minecraft), "mods"), target.ModsDirectory);
    }

    [Fact]
    public void Detect_ExplicitDirectory_OverridesDefault()
    {
        var other = Path.Combine(_root, "outra-minecraft");
        TestUtil.CreateVersion(other, "fabric-loader-0.20.1-26.4.1");

        var status = NewInstaller().Detect(other);

        Assert.Equal(InstallState.GameFound, status.State);
        Assert.StartsWith(Path.GetFullPath(other), Assert.Single(status.Targets).ModsDirectory);
    }

    [Fact]
    public async Task Install_Upgrade_Uninstall_RoundTrip()
    {
        TestUtil.WriteLauncherProfiles(_minecraft, ("fab", "Fabric", "fabric-loader-0.20.1-26.4.1", null));
        var mods = Path.Combine(_minecraft, "mods");
        TestUtil.CreateFakeJar(mods, "modbridge-0.1.0.jar", "modbridge", "0.1.0");
        TestUtil.CreateFakeJar(mods, "outro-mod-1.0.jar", "outromod", "1.0");
        _bundled = TestUtil.CreateFakeJar(Path.Combine(_root, "pacote", "mods", "minecraft"), "modbridge-0.2.0.jar", "modbridge", "0.2.0");
        var installer = NewInstaller();

        // Instalado, mas mais antigo que o do pacote.
        var before = installer.Detect();
        Assert.Equal(InstallState.Outdated, before.State);
        Assert.Equal("0.1.0", before.InstalledVersion);
        Assert.Equal("0.2.0", before.BundledVersion);
        Assert.True(before.IsModInstalled);
        var target = Assert.Single(before.Targets);
        Assert.Equal("0.1.0", target.InstalledModVersion);

        // Atualiza: copia o novo e remove o antigo (o outro mod fica).
        var install = await installer.InstallAsync(target, _bundled, TestUtil.Ct);
        Assert.True(install.Success, install.Message);
        Assert.Equal(Path.Combine(mods, "modbridge-0.2.0.jar"), install.InstalledPath);
        Assert.True(File.Exists(Path.Combine(mods, "modbridge-0.2.0.jar")));
        Assert.False(File.Exists(Path.Combine(mods, "modbridge-0.1.0.jar")));
        Assert.True(File.Exists(Path.Combine(mods, "outro-mod-1.0.jar")));
        Assert.Empty(Directory.GetFiles(mods, "*.tmp"));

        var after = installer.Detect();
        Assert.Equal(InstallState.Installed, after.State);
        Assert.Equal("0.2.0", after.InstalledVersion);
        Assert.Equal(Path.Combine(Path.GetFullPath(mods), "modbridge-0.2.0.jar"), after.InstalledPath);

        // Reinstalar a mesma versão não duplica.
        var again = await installer.InstallAsync(after.Targets[0], _bundled, TestUtil.Ct);
        Assert.True(again.Success, again.Message);
        Assert.Single(Directory.GetFiles(mods, "modbridge-*.jar"));

        // Remove.
        var uninstall = await installer.UninstallAsync(after.Targets[0], TestUtil.Ct);
        Assert.True(uninstall.Success, uninstall.Message);
        Assert.Empty(Directory.GetFiles(mods, "modbridge*.jar"));
        Assert.True(File.Exists(Path.Combine(mods, "outro-mod-1.0.jar")));
        Assert.Equal(InstallState.GameFound, installer.Detect().State);

        // Remover de novo: nada a fazer, mas não é erro.
        var none = await installer.UninstallAsync(after.Targets[0], TestUtil.Ct);
        Assert.True(none.Success);
    }

    [Fact]
    public async Task Install_CreatesModsFolder_AndNormalizesFileName()
    {
        TestUtil.CreateVersion(_minecraft, "fabric-loader-0.20.1-26.4.1");
        var source = TestUtil.CreateFakeJar(Path.Combine(_root, "build"), "saida-do-gradle.jar", "modbridge", "0.3.0");
        var installer = NewInstaller();
        var target = Assert.Single(installer.Detect().Targets);
        Assert.False(Directory.Exists(target.ModsDirectory));

        var result = await installer.InstallAsync(target, source, TestUtil.Ct);

        Assert.True(result.Success, result.Message);
        Assert.Equal(Path.Combine(target.ModsDirectory, "modbridge-0.3.0.jar"), result.InstalledPath);
        var status = installer.Detect();
        Assert.Equal(InstallState.Installed, status.State); // sem jar no pacote: não há como estar desatualizado
        Assert.Equal("0.3.0", status.InstalledVersion);
    }

    [Fact]
    public async Task Install_RejectsJarOfAnotherMod_AndMissingFile()
    {
        TestUtil.CreateVersion(_minecraft, "fabric-loader-0.20.1-26.4.1");
        var installer = NewInstaller();
        var target = Assert.Single(installer.Detect().Targets);
        var other = TestUtil.CreateFakeJar(Path.Combine(_root, "x"), "modbridge-9.9.9.jar", "outromod", "9.9.9");

        var wrong = await installer.InstallAsync(target, other, TestUtil.Ct);
        var missing = await installer.InstallAsync(target, Path.Combine(_root, "nao-existe.jar"), TestUtil.Ct);

        Assert.False(wrong.Success);
        Assert.Contains("outromod", wrong.Message);
        Assert.False(missing.Success);
        Assert.Null(missing.InstalledPath);
    }

    [Fact]
    public void Detect_UsesFileNameVersion_WhenFabricModJsonHasPlaceholder()
    {
        TestUtil.CreateVersion(_minecraft, "fabric-loader-0.20.1-26.4.1");
        TestUtil.CreateFakeJar(Path.Combine(_minecraft, "mods"), "modbridge-0.1.5.jar", "modbridge", "${version}");

        var status = NewInstaller().Detect();

        Assert.Equal(InstallState.Installed, status.State);
        Assert.Equal("0.1.5", status.InstalledVersion);
    }

    [Theory]
    [InlineData("fabric-loader-0.20.1-26.4.1", "0.20.1", "26.4.1")]
    [InlineData("fabric-loader-0.21.0-26.4", "0.21.0", "26.4")]
    [InlineData("fabric-loader-0.20.1+build.5-26.4.2", "0.20.1+build.5", "26.4.2")]
    public void ParseFabricVersionId_Parses(string id, string loader, string minecraft)
    {
        var parsed = MinecraftInstaller.ParseFabricVersionId(id);

        Assert.NotNull(parsed);
        Assert.Equal(loader, parsed.Value.Loader);
        Assert.Equal(minecraft, parsed.Value.Minecraft);
    }

    [Theory]
    [InlineData("26.4.1")]
    [InlineData("latest-release")]
    [InlineData("forge-26.4.1")]
    [InlineData("")]
    public void ParseFabricVersionId_RejectsNonFabric(string id) =>
        Assert.Null(MinecraftInstaller.ParseFabricVersionId(id));

    [Theory]
    [InlineData("0.20.1", "26.4.1", true)]
    [InlineData("0.20.2", "26.4", true)]
    [InlineData("1.0.0", "26.4.9", true)]
    [InlineData("0.20.0", "26.4.1", false)]
    [InlineData("0.19.9", "26.4.1", false)]
    [InlineData("0.20.1", "26.3.2", false)]
    [InlineData("0.20.1", "26.40", false)]
    [InlineData("0.20.1", "1.21.4", false)]
    public void IsCompatible_LoaderAndMinecraftVersion(string loader, string minecraft, bool expected) =>
        Assert.Equal(expected, MinecraftInstaller.IsCompatible(loader, minecraft));

    [Theory]
    [InlineData("0.1.0", "0.2.0", -1)]
    [InlineData("0.10.0", "0.9.9", 1)]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("1.0.0-SNAPSHOT", "1.0.0", -1)]
    [InlineData("1.0.0+build.2", "1.0.0", 0)]
    [InlineData("abc", "0.0.1", -1)]
    public void VersionText_Compare(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(VersionText.Compare(a, b)));

    [Fact]
    public void ThePayload_IsTheNewestMainJar()
    {
        var dir = Path.Combine(_root, "mod");
        TestUtil.CreateFakeJar(dir, "modbridge-0.1.0.jar", "modbridge", "0.1.0");
        TestUtil.CreateFakeJar(dir, "modbridge-0.2.0.jar", "modbridge", "0.2.0");
        TestUtil.CreateFakeJar(dir, "modbridge-0.3.0-sources.jar", null, null);

        var found = ModJar.Pick(dir);

        Assert.Equal(Path.Combine(dir, "modbridge-0.2.0.jar"), found);
        Assert.Null(ModJar.Pick(Path.Combine(_root, "outra")));
        Assert.Null(GameInstallers.FindBundledMod("bg3"));
    }

    [Fact]
    public void GameInstallers_All_HasMinecraftAndComingSoonGames()
    {
        Assert.Equal(
            new[] { "cyberpunk", "darksouls3", "minecraft", "re4-2005", "re4", "skyrim", "vrchat", "bg3", "witcher3" },
            GameInstallers.All.Select(i => i.GameId).ToArray());
        Assert.IsType<MinecraftInstaller>(GameInstallers.Find("MINECRAFT"));
        Assert.IsType<SkyrimInstaller>(GameInstallers.Find("skyrim"));
        Assert.IsType<CyberpunkInstaller>(GameInstallers.Find("cyberpunk"));
        Assert.Empty(Connectors.Refused);
        Assert.IsType<ConnectorInstaller>(GameInstallers.Find("darksouls3"));
        Assert.Same(GameInstallers.Find("re4"), GameInstallers.Find("residentevil4remake"));

        var phases = new Dictionary<string, string> { ["bg3"] = "fase 9", ["witcher3"] = "fase 10" };
        foreach (var (id, phase) in phases)
        {
            var status = GameInstallers.Find(id)!.Detect();
            Assert.Equal(InstallState.NotSupportedYet, status.State);
            Assert.Contains(phase, status.Message);
        }
    }
}
