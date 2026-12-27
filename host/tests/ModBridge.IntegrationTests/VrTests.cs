using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Protocolo 1.13 e 1.14 (CONTRACTS §27): <c>session.Vr</c>, os gestos e as regras deles, com o jogador de VR simulado do mock.</summary>
[Collection(BridgeCollection.Name)]
public sealed class VrTests(BridgeFixture fixture)
{
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private GameSession Session
    {
        get
        {
            fixture.SkipIfUnavailable();
            Assert.SkipUnless(
                fixture.Session.Capabilities.HasAll(CapabilityNames.VrStatus, CapabilityNames.VrPose),
                "o mock não declara as capacidades do protocolo 1.13 (bridge antigo?).");
            return fixture.Session;
        }
    }

    [Fact]
    public async Task Frame_ComesFromMemory_AndMatchesTheBridge()
    {
        var vr = Session.Vr;
        Assert.True(await TestUtil.PollAsync(() => vr.Read() is not null, s_limit, Ct), "sem quadro na memória");
        var frame = vr.Read()!;
        Assert.True(frame.Head.Tracked && frame.Left.Pose.Tracked && frame.Right.Pose.Tracked);
        Assert.InRange(frame.Head.Position.Y, 1.6, 1.8);
        Assert.True(frame.Left.Pose.Position.X < 0 && frame.Right.Pose.Position.X > 0);
        Assert.NotNull(frame.Head.WorldPosition);

        var before = frame.CapturedUs;
        Assert.True(await TestUtil.PollAsync(() => vr.Read() is { } f && f.CapturedUs > before, s_limit, Ct), "o quadro não anda");

        // O estado do jogo, no mesmo mapeamento, continua legível.
        Assert.True(await TestUtil.PollAsync(() => Session.Live.Read()?.Player is not null, s_limit, Ct));

        var status = await vr.GetStatusAsync(Ct);
        Assert.True(status.Active);
        Assert.Equal(VrPosture.Standing, status.Posture);

        var count = 0;
        await foreach (var f in vr.WatchAsync(30, Ct))
        {
            Assert.True(f.Status.Active);
            if (++count == 5)
            {
                break;
            }
        }
    }

    [Fact]
    public async Task Haptics_ValidatesTheLimits()
    {
        var vr = Session.Vr;
        var reply = await vr.HapticsAsync(VrHand.Left, 0.5, TimeSpan.FromMilliseconds(80), Ct);
        Assert.Equal("left", reply.Data["hand"].StringValue);
        Assert.Equal(80, reply.Data["duration_ms"].IntValue);
        await vr.HapticsAsync(VrHand.Both, 0, ct: Ct);
        await Assert.ThrowsAsync<ModBridgeInvalidArgumentException>(() => vr.HapticsAsync(VrHand.Left, 1.5, TimeSpan.FromMilliseconds(80), Ct));
        await Assert.ThrowsAsync<ModBridgeInvalidArgumentException>(() => vr.HapticsAsync(VrHand.Left, 0.5, TimeSpan.FromSeconds(6), Ct));
    }

    [Fact]
    public async Task VrOff_SaysWhy()
    {
        var session = Session;
        try
        {
            await session.Player.ChatAsync("/mb vr off sem headset", ct: Ct);
            Assert.True(await TestUtil.PollAsync(() => session.Vr.Read() is null, s_limit, Ct));
            VrStatus status = await session.Vr.GetStatusAsync(Ct);
            Assert.False(status.Active);
            Assert.Equal("sem headset", status.Failure);
            var ex = await Assert.ThrowsAsync<ModBridgeUnavailableException>(() => session.Vr.GetFrameAsync(Ct));
            Assert.Contains("sem headset", ex.Message, StringComparison.Ordinal);
            await Assert.ThrowsAsync<ModBridgeUnavailableException>(
                () => session.Vr.HapticsAsync(VrHand.Left, 0.5, TimeSpan.FromMilliseconds(80), Ct));
        }
        finally
        {
            await session.Player.ChatAsync("/mb vr on", ct: Ct);
        }

        Assert.True(await TestUtil.PollAsync(() => session.Vr.Read() is not null, s_limit, Ct));
    }

    /// <summary>O mesmo exemplo nas três linguagens: chamar traz o companheiro, a palma faz ele parar.</summary>
    [Theory]
    [InlineData("geral/09-GestosNoVr")]
    [InlineData("linguagens/12-GestosNoVr-Lua")]
    [InlineData("linguagens/12-GestosNoVr-TypeScript")]
    public async Task Example_AnswersToGestures(string example)
    {
        var session = Session;
        var log = new CapturingLog("gestos");
        var friend = await session.Companions.SpawnAsync("Lia", ct: Ct);
        try
        {
            await using var host = new ProjectHost(fixture.Client, session, new ProjectHostOptions
            {
                ProjectDirectory = Path.Combine(TestUtil.ExamplesDirectory, example.Replace('/', Path.DirectorySeparatorChar)),
                WatchForChanges = false,
                PersistState = false,
                Log = log,
            });
            var build = await host.StartAsync(Ct);
            Assert.True(build.Success, string.Join(Environment.NewLine, build.Diagnostics));
            using var stop = new CancellationTokenSource();
            var running = Task.WhenAll(host.RunTickLoopAsync(TimeSpan.FromMilliseconds(20), 0, stop.Token), host.PumpEventsAsync(stop.Token));

            await session.Player.ChatAsync("/mb vr beckon right", ct: Ct);
            await WaitAsync("vindo");
            // Os braços descem antes do próximo gesto.
            await Task.Delay(2300, Ct);
            await session.Player.ChatAsync("/mb vr stop left", ct: Ct);
            await WaitAsync("parado");
            Assert.True(log.Contains("gesto: beckon"));
            Assert.True(log.Contains("gesto: stop"));
            Assert.DoesNotContain(log.Messages, m => m.Contains("erro", StringComparison.OrdinalIgnoreCase));
            await stop.CancelAsync();
            await running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        finally
        {
            await session.Companions.DespawnAsync(friend.Id, ct: Ct);
            await Task.Delay(2300, Ct);
        }

        async Task WaitAsync(string text) => Assert.True(
            await TestUtil.PollAsync(() => log.Contains(text), s_limit, Ct),
            $"faltou \"{text}\" em:{Environment.NewLine}{string.Join(Environment.NewLine, log.Messages)}");
    }

    private GameSession RulesSession
    {
        get
        {
            var session = Session;
            Assert.SkipUnless(session.Capabilities.Has(CapabilityNames.VrRules), "o mock não declara vr.rules (bridge antigo?).");
            return session;
        }
    }

    [Fact]
    public async Task Rules_SayWhatIsWrong_AndKeepTheOldOnes()
    {
        var vr = RulesSession.Vr;
        var state = await vr.SetRulesAsync([new VrRule { Name = "chamar", Place = VrPlaces.Back }], Ct);
        try
        {
            Assert.Contains("jump", state.Actions);
            Assert.Equal("weapon.draw", Assert.Single(state.Gestures).Action);
            var places = typeof(VrPlaces).GetFields().Select(p => (string)p.GetRawConstantValue()!);
            Assert.Equal(state.Places.Order(), places.Order());

            var wrong = await Assert.ThrowsAsync<ModBridgeInvalidArgumentException>(
                () => vr.SetRulesAsync([new VrRule { Name = "x", Place = "joelho" }], Ct));
            Assert.Contains("joelho", wrong.Message, StringComparison.Ordinal);
            Assert.Equal("chamar", Assert.Single((await vr.GetRulesAsync(Ct)).Rules).Rule.Name);
        }
        finally
        {
            Assert.Empty((await vr.SetRulesAsync([], Ct)).Rules);
        }
    }

    /// <summary>O mesmo exemplo nas três linguagens. Ao parar, as regras saem.</summary>
    [Theory]
    [InlineData("geral/10-RegrasNoVr")]
    [InlineData("linguagens/13-RegrasNoVr-Lua")]
    [InlineData("linguagens/13-RegrasNoVr-TypeScript")]
    public async Task Example_CreatesItsOwnGestures(string example)
    {
        var session = RulesSession;
        var friend = await session.Companions.SpawnAsync("Lia", ct: Ct);
        try
        {
            await using (var project = await RunningProject.StartAsync(fixture, session, Path.Combine(TestUtil.ExamplesDirectory, example.Replace('/', Path.DirectorySeparatorChar))))
            {
                await project.WaitAsync("gestos prontos");
                Assert.Contains("weapon.draw", project.Log.Messages.First(m => m.Contains("gestos prontos", StringComparison.Ordinal)), StringComparison.Ordinal);
                await ReachAsync(session, "back");
                await project.WaitAsync("regra: chamar (right)");
                await project.WaitAsync("Lia: vindo");
                await ReachAsync(session, "chest left hold");
                await project.WaitAsync("regra: esperar (left)");
                await project.WaitAsync("Lia: parado");
                Assert.DoesNotContain(project.Log.Messages, m => m.Contains("erro", StringComparison.OrdinalIgnoreCase));
            }

            Assert.Empty((await session.Vr.GetRulesAsync(Ct)).Rules);
        }
        finally
        {
            await session.Companions.DespawnAsync(friend.Id, ct: Ct);
        }
    }

    /// <summary>
    /// Dois projetos no mesmo lugar: só o primeiro recebe. A recarga sem as regras devolve a vez ao outro e o gesto padrão ao
    /// jogo; quem para de vez não consegue mandar mais nada.
    /// </summary>
    [Fact]
    public async Task TwoProjects_TakeTurns_AndTheDefaultsComeBack()
    {
        var session = RulesSession;
        var first = TestUtil.NewTempDirectory("regras-a");
        var second = TestUtil.NewTempDirectory("regras-b");
        const string Off = ", { gesture = \"draw\", action = \"none\" }";
        Write(first, "primeiro", Off);
        Write(second, "segundo", string.Empty);
        await using var a = await RunningProject.StartAsync(fixture, session, first);
        await a.WaitAsync("pronto");
        await using var b = await RunningProject.StartAsync(fixture, session, second);
        await b.WaitAsync("pronto");
        var rules = (await session.Vr.GetRulesAsync(Ct)).Rules;
        Assert.Equal(["", "", "primeiro"], rules.Select(r => r.BlockedBy));

        await ReachAsync(session, "back");
        await a.WaitAsync("fui eu: primeiro");
        var armed = Armed(session);
        await ReachAsync(session, "hip");
        Assert.Equal(armed, Armed(session));
        Assert.False(b.Log.Contains("fui eu"));

        File.WriteAllText(Path.Combine(first, "Principal", "regras.lua"), "return component({ onStart = function(ctx) ctx.log.info('sem regras') end })");
        await a.Host.ReloadAsync(ct: Ct);
        await a.WaitAsync("sem regras");
        Assert.Equal("segundo", Assert.Single((await session.Vr.GetRulesAsync(Ct)).Rules).Owner);
        await ReachAsync(session, "back");
        await b.WaitAsync("fui eu: segundo");
        await ReachAsync(session, "hip");
        Assert.True(await TestUtil.PollAsync(() => Armed(session) != armed, s_limit, Ct), "o gesto padrão não voltou");

        var late = b.Host.Session.Vr;
        await b.Host.StopAsync(Ct);
        Assert.Empty((await session.Vr.GetRulesAsync(Ct)).Rules);
        await Assert.ThrowsAsync<InvalidOperationException>(() => late.SetRulesAsync([new VrRule { Name = "tarde", Place = "back" }], Ct));

        static void Write(string directory, string name, string more)
        {
            Directory.CreateDirectory(Path.Combine(directory, "Principal"));
            File.WriteAllText(
                Path.Combine(directory, "modbridge.project.json"),
                $$"""{ "formatVersion": 1, "name": "{{name}}", "sdkVersion": "0.1", "language": "lua" }""");
            File.WriteAllText(
                Path.Combine(directory, "Principal", "regras.lua"),
                $$"""
                return component({
                  onStart = function(ctx)
                    ctx.session.vr.setRules({ { name = "{{name}}", place = "back" }{{more}} })
                    ctx.log.info("pronto")
                  end,
                  onEvent = function(ctx, e)
                    if e.type == "vr.rule" then ctx.log.info("fui eu: " .. e.data.rule) end
                  end,
                })
                """);
        }
    }

    private static bool Armed(GameSession session) => session.Vr.Read()?.Right.Holding == true;

    /// <summary>A mão simulada vai ao lugar, aperta e volta.</summary>
    private static async Task ReachAsync(GameSession session, string where)
    {
        await session.Player.ChatAsync("/mb vr at " + where, ct: Ct);
        await Task.Delay(where.EndsWith("hold", StringComparison.Ordinal) ? 1800 : 900, Ct);
    }

    private sealed class RunningProject(ProjectHost host, CapturingLog log) : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private Task _running = Task.CompletedTask;

        public ProjectHost Host => host;

        public CapturingLog Log => log;

        public static async Task<RunningProject> StartAsync(BridgeFixture fixture, GameSession session, string directory)
        {
            var log = new CapturingLog("regras");
            var host = new ProjectHost(fixture.Client, session, new ProjectHostOptions
            {
                ProjectDirectory = directory,
                WatchForChanges = false,
                PersistState = false,
                Log = log,
            });
            var project = new RunningProject(host, log);
            var build = await host.StartAsync(Ct);
            Assert.True(build.Success, string.Join(Environment.NewLine, build.Diagnostics));
            project._running = Task.WhenAll(
                host.RunTickLoopAsync(TimeSpan.FromMilliseconds(20), 0, project._stop.Token),
                host.PumpEventsAsync(project._stop.Token));
            return project;
        }

        public async Task WaitAsync(string text) => Assert.True(
            await TestUtil.PollAsync(() => log.Contains(text), s_limit, Ct),
            $"faltou \"{text}\" em:{Environment.NewLine}{string.Join(Environment.NewLine, log.Messages)}");

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await host.DisposeAsync();
            _stop.Dispose();
        }
    }
}
