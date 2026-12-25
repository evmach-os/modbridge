using System.Collections.Concurrent;
using ModBridge.Protocol.V1;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>Testes que mexem em estado do processo (variáveis de ambiente) ou sobem o bridge real: em série.</summary>
[CollectionDefinition(SerialCollection.Name, DisableParallelization = true)]
public sealed class SerialCollection
{
    public const string Name = "serial";
}

/// <summary>Linha MODBRIDGE_READY, sondagem do modo anexado, escolha de sessão, iniciar com o Windows e instância única.</summary>
public sealed class RuntimeUnitTests
{
    [Fact]
    public void ReadyLine_ParsesAllFields()
    {
        Assert.True(BridgeReadyLine.TryParse(
            "MODBRIDGE_READY control_pipe=modbridge-control control_tcp=127.0.0.1:47900 gamelink=127.0.0.1:47800",
            out var r));

        Assert.Equal("modbridge-control", r.ControlPipe);
        Assert.Equal("127.0.0.1:47900", r.ControlTcp);
        Assert.Equal("127.0.0.1:47800", r.GameLink);
        Assert.Equal("pipe://modbridge-control", r.ControlAddress);
    }

    [Fact]
    public void ReadyLine_NoPipe_FallsBackToTcp_AndFullPipePathIsNormalized()
    {
        Assert.True(BridgeReadyLine.TryParse("MODBRIDGE_READY control_pipe=- control_tcp=127.0.0.1:5000 gamelink=127.0.0.1:6000", out var tcp));
        Assert.Null(tcp.ControlPipe);
        Assert.Equal("tcp://127.0.0.1:5000", tcp.ControlAddress);

        Assert.True(BridgeReadyLine.TryParse(@"MODBRIDGE_READY control_pipe=\\.\pipe\x-1 control_tcp=- gamelink=127.0.0.1:1", out var pipe));
        Assert.Equal("x-1", pipe.ControlPipe);
        Assert.Null(pipe.ControlTcp);
    }

    [Theory]
    [InlineData("")]
    [InlineData("2026-12-19 INFO bridge iniciando")]
    [InlineData("MODBRIDGE_READYX control_pipe=a")]
    public void ReadyLine_RejectsOtherLines(string line) => Assert.False(BridgeReadyLine.TryParse(line, out _));

    [Fact]
    public void ProbeAddress_FollowsArguments()
    {
        Assert.Equal("pipe://modbridge-control", BridgeSupervisor.ProbeAddress(["--no-prompt"]));
        Assert.Equal("pipe://meu-pipe", BridgeSupervisor.ProbeAddress(["--control-pipe", "meu-pipe", "--mock"]));
        Assert.Equal("pipe://outro", BridgeSupervisor.ProbeAddress(["--control-pipe=outro"]));
        Assert.Equal("tcp://127.0.0.1:47900", BridgeSupervisor.ProbeAddress(["--no-control-pipe"]));
        Assert.Equal("tcp://127.0.0.1:5555", BridgeSupervisor.ProbeAddress(["--no-control-pipe", "--control-tcp", "127.0.0.1:5555"]));
        Assert.Null(BridgeSupervisor.ProbeAddress(["--no-control-pipe", "--control-tcp", "127.0.0.1:0"]));
    }

    [Fact]
    public void PickSession_ManifestSession_GameFilter_Oldest()
    {
        var sessions = new List<SessionInfo>
        {
            new() { Id = "minecraft-2", Game = "minecraft", ConnectedAtMs = 300 },
            new() { Id = "mock-1", Game = "mock", ConnectedAtMs = 100 },
            new() { Id = "minecraft-1", Game = "minecraft", ConnectedAtMs = 200 },
        };

        Assert.Equal("mock-1", ProjectAgent.PickSession(sessions, "", null)?.Id);
        Assert.Equal("minecraft-1", ProjectAgent.PickSession(sessions, "", "Minecraft")?.Id);
        Assert.Equal("minecraft-2", ProjectAgent.PickSession(sessions, " minecraft-2 ", null)?.Id);
        Assert.Null(ProjectAgent.PickSession(sessions, "mock-1", "minecraft"));
        Assert.Null(ProjectAgent.PickSession(sessions, "", "bg3"));
        Assert.Null(ProjectAgent.PickSession([], "", null));
    }

    [Fact]
    public void IsDifferentInstance_ComparesConnectionTimeAndInstance()
    {
        var a = new SessionInfo { Id = "mock-1", ConnectedAtMs = 100, InstanceId = "i1" };

        Assert.False(ProjectAgent.IsDifferentInstance(a, new SessionInfo { Id = "mock-1", ConnectedAtMs = 100, InstanceId = "i1" }));
        Assert.True(ProjectAgent.IsDifferentInstance(a, new SessionInfo { Id = "mock-1", ConnectedAtMs = 200, InstanceId = "i1" }));
        Assert.True(ProjectAgent.IsDifferentInstance(a, new SessionInfo { Id = "mock-1", ConnectedAtMs = 100, InstanceId = "i2" }));
        Assert.False(ProjectAgent.IsDifferentInstance(a, new SessionInfo { Id = "mock-1" }));
    }

    [Fact]
    public void AutoStart_RoundTrip_UnderTestName()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("iniciar com o Windows só existe no Windows.");
        }

        var name = $"ModBridge.Tests.{Guid.NewGuid():N}";
        const string exe = @"C:\Program Files\ModBridge Teste\ModBridge.exe";
        try
        {
            Assert.False(AutoStart.IsEnabled(name));

            AutoStart.Enable(exe, "--tray", name);
            Assert.True(AutoStart.IsEnabled(name));
            Assert.Equal($"\"{exe}\" --tray", AutoStart.GetCommand(name));

            AutoStart.Enable(exe, "", name);
            Assert.Equal($"\"{exe}\"", AutoStart.GetCommand(name));

            AutoStart.Disable(name);
            Assert.False(AutoStart.IsEnabled(name));
            AutoStart.Disable(name); // de novo: não é erro
        }
        finally
        {
            AutoStart.Disable(name);
        }
    }

    [Fact]
    public async Task SingleInstance_SecondInstanceForwardsArguments()
    {
        var name = $"Tests.{Guid.NewGuid():N}";
        var received = new ConcurrentQueue<string[]>();
        using (var primary = SingleInstance.TryAcquire(name, [], args => received.Enqueue(args)))
        {
            Assert.NotNull(primary);
            Assert.Equal($@"Local\ModBridge.Studio.{name}", primary.MutexName);

            var second = SingleInstance.TryAcquire(name, ["--project", @"C:\meus projetos\demo", "--tray"], _ => { });
            Assert.Null(second);

            await TestUtil.WaitUntilAsync(() => !received.IsEmpty, TimeSpan.FromSeconds(10), "argumentos da segunda instância");
            Assert.True(received.TryDequeue(out var args));
            Assert.Equal(new[] { "--project", @"C:\meus projetos\demo", "--tray" }, args);
        }

        // Liberada: outra execução vira a principal.
        using var next = SingleInstance.TryAcquire(name, [], _ => { });
        Assert.NotNull(next);
    }

    [Fact]
    public void SingleInstance_ParseIgnoresGarbage()
    {
        Assert.Empty(SingleInstance.Parse([]));
        Assert.Empty(SingleInstance.Parse("nao é json"u8.ToArray()));
        Assert.Equal(new[] { "a", "b" }, SingleInstance.Parse("[\"a\",\"b\"]"u8.ToArray()));
    }

    [Fact]
    public async Task GamepadDriver_MissingCli_Throws()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => GamepadDriver.RunSetupAsync(Path.Combine(Path.GetTempPath(), $"nao-existe-{Guid.NewGuid():N}", "modbridge.exe"), TestUtil.Ct));
    }
}
