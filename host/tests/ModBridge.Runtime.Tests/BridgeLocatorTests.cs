using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>Ordem de busca do executável: explícito → variável de ambiente → &lt;base&gt;/bridge → repositório.</summary>
[Collection(SerialCollection.Name)] // mexe em MODBRIDGE_BRIDGE_EXE, que os testes com o bridge real leem
public sealed class BridgeLocatorTests : IDisposable
{
    private readonly string _root;
    private readonly string _exe = BridgeLocator.BridgeExeName;

    public BridgeLocatorTests()
    {
        _root = TestUtil.NewTempDirectory("locator");
    }

    public void Dispose() => TestUtil.TryDelete(_root);

    private string Touch(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    [Fact]
    public void Explicit_WinsOverEverything_AndMissingExplicitMeansNull()
    {
        var explicitExe = Touch("explicito", _exe);
        var envExe = Touch("env", _exe);
        var baseDir = Path.Combine(_root, "app");
        Touch("app", "bridge", _exe);

        Assert.Equal(explicitExe, BridgeLocator.Find(_exe, explicitExe, envExe, baseDir));
        Assert.Null(BridgeLocator.Find(_exe, Path.Combine(_root, "nao-existe", _exe), envExe, baseDir));
    }

    [Fact]
    public void EnvironmentVariable_ComesBeforeBundled_AndIsSkippedWhenMissing()
    {
        var envExe = Touch("env", _exe);
        var baseDir = Path.Combine(_root, "app");
        var bundled = Touch("app", "bridge", _exe);

        Assert.Equal(envExe, BridgeLocator.Find(_exe, null, envExe, baseDir));
        Assert.Equal(envExe, BridgeLocator.Find(_exe, null, $"\"{envExe}\"", baseDir));
        Assert.Equal(bundled, BridgeLocator.Find(_exe, null, Path.Combine(_root, "sumiu", _exe), baseDir));
        Assert.Equal(bundled, BridgeLocator.Find(_exe, "  ", null, baseDir));
    }

    [Fact]
    public void Development_RepositoryTarget_ReleaseBeforeDebug()
    {
        Directory.CreateDirectory(Path.Combine(_root, "repo", "proto"));
        var debug = Touch("repo", "bridge", "target", "debug", _exe);
        var baseDir = Path.Combine(_root, "repo", "host", "src", "ModBridge.Studio", "bin", "Debug", "net10.0-windows");
        Directory.CreateDirectory(baseDir);

        Assert.Equal(debug, BridgeLocator.Find(_exe, null, null, baseDir));

        var release = Touch("repo", "bridge", "target", "release", _exe);
        Assert.Equal(release, BridgeLocator.Find(_exe, null, null, baseDir));
    }

    [Fact]
    public void NothingFound_ReturnsNull()
    {
        var baseDir = Path.Combine(_root, "vazio");
        Directory.CreateDirectory(baseDir);

        Assert.Null(BridgeLocator.Find(_exe, null, null, baseDir));
    }

    [Fact]
    public void PublicApi_UsesEnvironmentVariable()
    {
        var envExe = Touch("publico", _exe);
        var cli = Touch("publico", BridgeLocator.CliExeName);
        var previous = Environment.GetEnvironmentVariable(BridgeLocator.BridgeExeEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(BridgeLocator.BridgeExeEnvironmentVariable, envExe);

            Assert.Equal(envExe, BridgeLocator.FindBridgeExe());
            Assert.Equal(cli, BridgeLocator.FindCliExe());
        }
        finally
        {
            Environment.SetEnvironmentVariable(BridgeLocator.BridgeExeEnvironmentVariable, previous);
        }
    }
}
