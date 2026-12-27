using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>O que um projeto cria com <c>world.spawn</c> sai do jogo com ele, nas três linguagens.</summary>
[Collection(BridgeCollection.Name)]
public sealed class SpawnedEntitiesTests(BridgeFixture fixture)
{
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);

    private BridgeFixture Bridge
    {
        get
        {
            fixture.SkipIfUnavailable();
            return fixture;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Cria dois: "guardado" fica em ctx.state; "solto", não.</summary>
    private static (string File, string Code) TwoSpawns(string ext) => ext switch
    {
        "cs" => ("Principal/Two.cs", """
            public sealed class Two : ModScript
            {
                public override async Task OnStart(ScriptContext ctx)
                {
                    if (ctx.State.Get<string?>("guardado", null) is { } before)
                    {
                        ctx.Log.Info("achado:" + (await ctx.Session.Npcs.TryGetAsync(before) is not null));
                        return;
                    }

                    var kept = await ctx.Session.World.SpawnEntityAsync("zombie", new Vec3(3, 64, 3), "guardado#");
                    await ctx.Session.World.SpawnEntityAsync("zombie", new Vec3(5, 64, 3), "solto#");
                    ctx.State.Set("guardado", kept.Id);
                    ctx.Log.Info("criados");
                }
            }
            """),
        "lua" => ("Principal/dois.lua", """
            return {
              onStart = function(ctx)
                local antes = ctx.state.get("guardado")
                if antes then
                  ctx.log.info("achado:" .. (ctx.session.npcs.tryGet(antes) and "True" or "False"))
                  return
                end
                local g = ctx.session.world.spawnEntity("zombie", { x = 3, y = 64, z = 3 }, "guardado#")
                ctx.session.world.spawnEntity("zombie", { x = 5, y = 64, z = 3 }, "solto#")
                ctx.state.set("guardado", g.id)
                ctx.log.info("criados")
              end,
            }
            """),
        _ => ("Principal/dois.ts", """
            export default {
              async onStart(ctx: any) {
                const antes = ctx.state.get("guardado");
                if (antes) {
                  ctx.log.info("achado:" + ((await ctx.session.npcs.tryGet(antes)) ? "True" : "False"));
                  return;
                }
                const g = await ctx.session.world.spawnEntity("zombie", { x: 3, y: 64, z: 3 }, "guardado#");
                await ctx.session.world.spawnEntity("zombie", { x: 5, y: 64, z: 3 }, "solto#");
                ctx.state.set("guardado", g.id);
                ctx.log.info("criados");
              },
            };
            """),
    };

    [Theory]
    [InlineData("cs")]
    [InlineData("lua")]
    [InlineData("ts")]
    public async Task ProjectCreations_LeaveWithIt_AndReloadKeepsOnlyWhatIsInState(string ext)
    {
        var mark = "-" + Guid.NewGuid().ToString("N")[..8];
        var (file, code) = TwoSpawns(ext);
        await using var p = new Running(Bridge, file, code.Replace("#", mark));
        await p.StartAsync();
        await p.WaitAsync("criados");
        await SeesAsync(mark, ["guardado" + mark, "solto" + mark]);

        Assert.True((await p.Host.ReloadAsync(Ct)).Success);
        await p.WaitAsync("achado:True");
        await SeesAsync(mark, ["guardado" + mark]);

        await p.Host.StopAsync(Ct);
        await SeesAsync(mark, []);
        Assert.True(p.Log.Contains("1 criação(ões) do projeto removida(s)"));
    }

    [Fact]
    public async Task FailedStart_RemovesWhatItCreated()
    {
        var mark = "falhou-" + Guid.NewGuid().ToString("N")[..8];
        await using var p = new Running(Bridge, "Principal/Fails.cs", $$"""
            public sealed class Fails : ModScript
            {
                public override async Task OnStart(ScriptContext ctx)
                {
                    await ctx.Session.World.SpawnEntityAsync("zombie", new Vec3(3, 64, 3), "{{mark}}");
                    ctx.Log.Info("criado");
                    throw new InvalidOperationException("de propósito");
                }
            }
            """);
        await p.StartAsync();
        await p.WaitAsync("1 criação(ões) do projeto removida(s)");
        await SeesAsync(mark, []);
    }

    [Fact]
    public async Task Tracker_IgnoresOthers_AndCatchesCancelledSpawns()
    {
        var mark = "conta-" + Guid.NewGuid().ToString("N")[..8];
        var other = await Bridge.Session.World.SpawnEntityAsync("zombie", new Vec3(1, 64, 1), mark + "-alheio", ct: Ct);
        try
        {
            var mine = new SpawnedEntities();
            var session = mine.Watch(Bridge.Session);
            Assert.Same(session, mine.Watch(session));
            Assert.Equal(Bridge.Session.Id, session.Id);

            var removed = await session.World.SpawnEntityAsync("zombie", new Vec3(2, 64, 1), mark, ct: Ct);
            await session.World.DespawnAsync(removed.Id, Ct);
            Assert.Empty(mine.Ids);

            // Quem pediu desistiu, mas o jogo cria assim mesmo.
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var given = session.World.SpawnEntityAsync("zombie", new Vec3(3, 64, 1), mark, ct: cancel.Token);
            await cancel.CancelAsync();
            try
            {
                await given;
            }
            catch (OperationCanceledException)
            {
            }

            Assert.Equal((1, 0), await mine.DespawnAsync(s_limit));
            Assert.Equal((0, 0), await mine.DespawnAsync(s_limit));
            await SeesAsync(mark, [mark + "-alheio"]);
        }
        finally
        {
            await Bridge.Session.World.DespawnAsync(other.Id, CancellationToken.None);
        }
    }

    /// <summary>A lista vem do estado do jogo, que chega de tempos em tempos.</summary>
    private async Task SeesAsync(string mark, string[] names)
    {
        List<string> now = [];
        await TestUtil.PollAsync(async () => (now = await NamesAsync(mark)).SequenceEqual(names), s_limit, Ct);
        Assert.Equal(names, now);
    }

    private async Task<List<string>> NamesAsync(string mark) =>
        [.. (await Bridge.Session.Npcs.ListAsync(ct: Ct)).Select(n => n.Name).Where(n => n.Contains(mark, StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

    private sealed class Running : IAsyncDisposable
    {
        private readonly string _directory = TestUtil.NewTempDirectory("criados");

        public Running(BridgeFixture bridge, string file, string code)
        {
            ScriptProject.Create(_directory, "criados");
            TestUtil.WriteFile(_directory, file, code);
            Host = new ProjectHost(bridge.Client, bridge.Session, new ProjectHostOptions
            {
                ProjectDirectory = _directory,
                WatchForChanges = false,
                PersistState = false,
                Log = Log,
            });
        }

        public CapturingLog Log { get; } = new("criados");

        public ProjectHost Host { get; }

        public async Task StartAsync()
        {
            var build = await Host.StartAsync(Ct);
            Assert.True(build.Success, string.Join(Environment.NewLine, build.Diagnostics));
        }

        public async Task WaitAsync(string text) =>
            Assert.True(await TestUtil.PollAsync(() => Log.Contains(text), s_limit, Ct), $"faltou \"{text}\" em:{Environment.NewLine}{string.Join(Environment.NewLine, Log.Messages)}");

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            TestUtil.TryDelete(_directory);
        }
    }
}
