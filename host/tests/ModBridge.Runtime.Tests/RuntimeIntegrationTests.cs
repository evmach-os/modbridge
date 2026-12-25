using System.Collections.Concurrent;
using System.Diagnostics;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>
/// <see cref="BridgeSupervisor"/> e <see cref="ProjectAgent"/> contra o binário real do bridge com <c>--mock</c>
/// (sessão <c>mock-1</c>), em portas livres e num pipe próprio. O executável vem de <c>MODBRIDGE_BRIDGE_EXE</c> ou de
/// <c>bridge/target/{release,debug}/</c> (mesma busca do app); sem ele, os testes são pulados com o motivo.
/// </summary>
[Collection(SerialCollection.Name)]
public sealed class RuntimeIntegrationTests : IDisposable
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(90);

    private readonly List<string> _tempDirs = [];

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            TestUtil.TryDelete(dir);
        }
    }

    private static string RequireBridgeExe()
    {
        var exe = BridgeLocator.FindBridgeExe();
        if (exe is null)
        {
            Assert.Skip("binário do bridge não encontrado: compile bridge/ (cargo build) ou defina MODBRIDGE_BRIDGE_EXE.");
        }

        return exe!;
    }

    private BridgeSupervisorOptions NewOptions(string exe, out string pipe)
    {
        pipe = $"modbridge-test-{Guid.NewGuid():N}";
        var home = TestUtil.NewTempDirectory("home");
        _tempDirs.Add(home);
        var options = new BridgeSupervisorOptions
        {
            ExecutablePath = exe,
            Arguments =
            [
                "--no-prompt", "--no-media", "--mock", "--no-vrchat",
                "--control-pipe", pipe,
                "--control-tcp", $"127.0.0.1:{TestUtil.FreeTcpPort()}",
                "--gamelink", $"127.0.0.1:{TestUtil.FreeTcpPort()}",
            ],
            RestartDelay = TimeSpan.FromMilliseconds(200),
            ReadyTimeout = TimeSpan.FromSeconds(30),
        };
        options.EnvironmentVariables["MODBRIDGE_HOME"] = home;
        options.EnvironmentVariables["MODBRIDGE_CONTROL"] = null;
        return options;
    }

    private static void KillProcess(int pid)
    {
        using var p = Process.GetProcessById(pid);
        p.Kill(entireProcessTree: true);
        p.WaitForExit(10_000);
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    [Fact]
    public async Task Supervisor_MissingExecutable_Fails_WithoutThrowing()
    {
        await using var supervisor = new BridgeSupervisor(new BridgeSupervisorOptions
        {
            ExecutablePath = Path.Combine(Path.GetTempPath(), $"nao-existe-{Guid.NewGuid():N}", "modbridge-bridge.exe"),
            AttachToExisting = false,
        });
        var lines = new ConcurrentQueue<BridgeLogLine>();
        supervisor.Log += (_, l) => lines.Enqueue(l);

        await supervisor.StartAsync(TestUtil.Ct);

        Assert.Equal(BridgeState.Failed, supervisor.State);
        Assert.False(supervisor.OwnsProcess);
        Assert.Contains(lines, l => l.IsError && l.Text.Contains("não encontrado", StringComparison.Ordinal));

        await supervisor.StopAsync(TestUtil.Ct);
        Assert.Equal(BridgeState.Stopped, supervisor.State);
    }

    [Fact]
    public async Task Supervisor_StartsBridge_ThenRestartsAfterKill()
    {
        var exe = RequireBridgeExe();
        var options = NewOptions(exe, out var pipe);
        await using var supervisor = new BridgeSupervisor(options);
        var states = new ConcurrentQueue<BridgeState>();
        supervisor.StateChanged += (_, s) => states.Enqueue(s);

        await supervisor.StartAsync(TestUtil.Ct);

        Assert.True(supervisor.State == BridgeState.Running, $"estado {supervisor.State}{Environment.NewLine}{supervisor.RecentOutput}");
        Assert.True(supervisor.OwnsProcess);
        Assert.Equal($"pipe://{pipe}", supervisor.ControlAddress);
        Assert.False(string.IsNullOrEmpty(supervisor.GameLinkAddress));
        Assert.Equal(new[] { BridgeState.Starting, BridgeState.Running }, states.ToArray());

        await using (var client = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions { Address = supervisor.ControlAddress }, TestUtil.Ct))
        {
            var session = await client.WaitForSessionAsync("mock-1", TimeSpan.FromSeconds(15), TestUtil.Ct);
            Assert.Equal("mock", session.Game);
        }

        var firstPid = supervisor.ProcessId;
        Assert.NotNull(firstPid);
        KillProcess(firstPid.Value);

        await TestUtil.WaitUntilAsync(
            () => supervisor.State == BridgeState.Running && supervisor.ProcessId is { } pid && pid != firstPid,
            Long,
            "o supervisor reiniciar o bridge",
            () => $"estado {supervisor.State}{Environment.NewLine}{supervisor.RecentOutput}");
        Assert.Contains(BridgeState.Crashed, states);
        Assert.Equal(1, supervisor.RestartCount);

        await using (var client = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions { Address = supervisor.ControlAddress }, TestUtil.Ct))
        {
            await client.WaitForSessionAsync("mock-1", TimeSpan.FromSeconds(15), TestUtil.Ct);
        }

        var secondPid = supervisor.ProcessId!.Value;
        await supervisor.StopAsync(TestUtil.Ct);

        Assert.Equal(BridgeState.Stopped, supervisor.State);
        Assert.Null(supervisor.ControlAddress);
        await TestUtil.WaitUntilAsync(() => !IsAlive(secondPid), TimeSpan.FromSeconds(15), "o bridge encerrar no Stop");
    }

    [Fact]
    public async Task Supervisor_AttachesToBridgeAlreadyRunning()
    {
        var exe = RequireBridgeExe();
        var options = NewOptions(exe, out _);
        await using var owner = new BridgeSupervisor(options);
        await owner.StartAsync(TestUtil.Ct);
        Assert.True(owner.State == BridgeState.Running, $"estado {owner.State}{Environment.NewLine}{owner.RecentOutput}");

        var second = new BridgeSupervisor(new BridgeSupervisorOptions
        {
            ExecutablePath = exe,
            Arguments = options.Arguments,
        });
        await using (second)
        {
            await second.StartAsync(TestUtil.Ct);

            Assert.Equal(BridgeState.Attached, second.State);
            Assert.False(second.OwnsProcess);
            Assert.Null(second.ProcessId);
            Assert.Equal(owner.ControlAddress, second.ControlAddress);

            await second.StopAsync(TestUtil.Ct);
            Assert.Equal(BridgeState.Stopped, second.State);
        }

        // Parar (e descartar) quem só estava anexado não derruba o bridge do outro.
        Assert.Equal(BridgeState.Running, owner.State);
        await using var client = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions { Address = owner.ControlAddress }, TestUtil.Ct);
        await client.PingAsync(null, TestUtil.Ct);
    }

    [Fact]
    public async Task Agent_WithoutBridge_WaitsAndStopsCleanly()
    {
        var dir = TestUtil.NewTempDirectory("agente-sem-bridge");
        _tempDirs.Add(dir);
        ScriptProject.Create(dir, "Sem bridge");
        await using var agent = new ProjectAgent(new ProjectAgentOptions
        {
            ProjectDirectory = dir,
            ControlAddress = $"pipe://modbridge-test-ausente-{Guid.NewGuid():N}",
        });

        await agent.StartAsync(TestUtil.Ct);
        await TestUtil.WaitUntilAsync(() => agent.State == AgentState.WaitingForBridge, TimeSpan.FromSeconds(10), "WaitingForBridge");
        await Task.Delay(500, TestUtil.Ct);
        Assert.Equal(AgentState.WaitingForBridge, agent.State);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await agent.StopAsync(cts.Token);
        Assert.Equal(AgentState.Idle, agent.State);
        Assert.Null(agent.Host);
    }

    [Fact]
    public async Task Agent_RunsProjectOnMock_AndRecoversAfterBridgeRestart()
    {
        var exe = RequireBridgeExe();
        var dir = TestUtil.NewTempDirectory("agente");
        _tempDirs.Add(dir);
        ScriptProject.Create(dir, "Agente teste");
        File.WriteAllText(
            Path.Combine(dir, "Principal", "AgenteTeste.cs"),
            """
            using System.Threading.Tasks;
            using ModBridge.Scripting;

            public sealed class AgenteTeste : ModScript
            {
                public override Task OnStart(ScriptContext ctx)
                {
                    ctx.Log.Info("agente-teste: OnStart");
                    return Task.CompletedTask;
                }
            }
            """);

        await using var supervisor = new BridgeSupervisor(NewOptions(exe, out _));
        await supervisor.StartAsync(TestUtil.Ct);
        Assert.True(supervisor.State == BridgeState.Running, $"estado {supervisor.State}{Environment.NewLine}{supervisor.RecentOutput}");

        var log = new CapturingLog();
        var builds = new ConcurrentQueue<ProjectBuildResult>();
        var errors = new ConcurrentQueue<ScriptErrorEventArgs>();
        var runningCount = 0;
        await using var agent = new ProjectAgent(new ProjectAgentOptions
        {
            ProjectDirectory = dir,
            ControlAddress = supervisor.ControlAddress,
            Game = "mock",
            Log = log,
            WatchForChanges = false,
        });
        agent.Built += (_, b) => builds.Enqueue(b);
        agent.ScriptError += (_, e) => errors.Enqueue(e);
        agent.StateChanged += (_, s) =>
        {
            if (s == AgentState.Running)
            {
                Interlocked.Increment(ref runningCount);
            }
        };

        string Diagnostics() =>
            $"agente {agent.State}, bridge {supervisor.State}{Environment.NewLine}{log.Text}{Environment.NewLine}{supervisor.RecentOutput}";

        await agent.StartAsync(TestUtil.Ct);
        await TestUtil.WaitUntilAsync(() => agent.State == AgentState.Running, Long, "o agente rodar o projeto", Diagnostics);

        Assert.Equal("mock-1", agent.SessionId);
        Assert.NotNull(agent.Host);
        Assert.Contains(builds, b => b.Success);
        Assert.Empty(errors);

        // O bridge cai e volta (supervisor): o agente para o projeto e roda de novo na nova mock-1.
        KillProcess(supervisor.ProcessId!.Value);
        await TestUtil.WaitUntilAsync(
            () => Volatile.Read(ref runningCount) >= 2 && agent.State == AgentState.Running && supervisor.State == BridgeState.Running,
            Long,
            "o agente voltar a rodar depois do reinício do bridge",
            Diagnostics);
        Assert.Equal("mock-1", agent.SessionId);

        await agent.StopAsync(TestUtil.Ct);
        Assert.Equal(AgentState.Idle, agent.State);
        Assert.Null(agent.Host);
        Assert.Null(agent.SessionId);
    }
}
