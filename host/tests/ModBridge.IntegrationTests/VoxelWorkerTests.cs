using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using ModBridge.Voxels;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Protocolo 1.8 contra um bridge PRÓPRIO com o mock: o jogo só dá as primitivas (ler blocos, quebrar um bloco, andar
/// por pontos) e o host decide tudo (<c>ModBridge.Voxels</c>). Terreno do mock: terra em y 60–63, pedra abaixo, parede
/// de pedra em x = 10 (z −3..3, y 64–65) com carvão em (10, 64, −3), o jogador em (0, 64, 0).
/// </summary>
public sealed class VoxelWorkerTests : IClassFixture<BridgeFixture>
{
    private const string MockPlayerId = "mock-player";

    private readonly BridgeFixture _bridge;

    public VoxelWorkerTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private GameSession BlocksSession
    {
        get
        {
            _bridge.SkipIfUnavailable();
            var session = _bridge.Session;
            Assert.SkipUnless(
                session.Capabilities.HasAll(
                    CapabilityNames.WorldBlocks,
                    CapabilityNames.CompanionSpawn,
                    CapabilityNames.CompanionControl,
                    CapabilityNames.CompanionDig,
                    CapabilityNames.CompanionInventory,
                    CapabilityNames.WorldSpawn),
                "a sessão do mock não declara world.blocks/companion.dig (bridge sem o protocolo 1.8?).");
            return session;
        }
    }

    [Fact]
    public async Task GetBlocks_ReadsTheMockGround_WithBlockInfo()
    {
        var session = BlocksSession;

        var region = await session.World.GetBlocksAsync(new Vec3(9, 58, -4), new Vec3(11, 66, 4), includeInfo: true, ct: Ct);

        Assert.Equal("mock:air", region.AirId);
        Assert.Equal((3, 9, 9), (region.SizeX, region.SizeY, region.SizeZ));
        Assert.Equal("mock:stone", region.IdAt(10, 64, 0)); // a parede
        Assert.Equal("mock:coal_ore", region.IdAt(10, 64, -3));
        Assert.Equal("mock:dirt", region.IdAt(9, 63, 0));
        Assert.Equal("mock:stone", region.IdAt(9, 59, 0));
        Assert.Equal("mock:air", region.IdAt(9, 64, 0));
        var stone = region.InfoOf("mock:stone")!;
        Assert.True(stone.Solid);
        Assert.Equal("pickaxe", stone.Tool);
        Assert.Equal("mock:cobblestone", stone.Drop);

        // Mais que o limite de um pedido: o SDK divide e junta.
        var big = await session.World.GetBlocksAsync(new Vec3(-40, 60, -40), new Vec3(40, 66, 40), ct: Ct);
        Assert.Equal(81 * 7 * 81, big.Cells().Count());
        Assert.Equal("mock:stone", big.IdAt(10, 65, 3));
    }

    [Fact]
    public async Task Gather_Pedra_TakesStoneFromTheWall_NotOtherBlocks()
    {
        var session = BlocksSession;
        var companion = await SpawnWithPickaxeAsync(session, new Vec3(7, 64, 0), "Teste Juntar");
        try
        {
            await using var worker = new VoxelWorker(VoxelBodies.Companion(session, companion.Id));
            var messages = new List<string>();
            worker.Progress = (m, _) => messages.Add(m);

            var r = await worker.GatherAsync("pedra", 2, new GatherOptions { Pattern = DigPattern.Visible, Radius = 8 }, Ct);

            Assert.True(r.Success, r.Message);
            Assert.True(r.Count >= 2, r.Message);
            var inventory = await session.Companions.GetInventoryAsync(companion.Id, Ct);
            Assert.True(VoxelGame.Count(inventory, new BlockMatcher("mock:cobblestone")) >= 2, "o pedregulho deveria estar com ele");
            Assert.Equal(0, VoxelGame.Count(inventory, new BlockMatcher("mock:coal")));
            Assert.NotEmpty(messages);

            // O host leu o mundo: a parede tem 2 blocos a menos.
            var wall = await session.World.GetBlocksAsync(new Vec3(10, 64, -3), new Vec3(10, 65, 3), ct: Ct);
            Assert.True(wall.Cells().Count(c => c.Id == "mock:air") >= 2);
            Assert.Equal("mock:coal_ore", wall.IdAt(10, 64, -3)); // carvão não é "pedra"
        }
        finally
        {
            await RestoreWallAsync(session);
            await QuietlyAsync(() => session.Companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    [Fact]
    public async Task Obtain_Pedra_ComesBackAndDropsItAtTheOwnersFeet()
    {
        var session = BlocksSession;
        var companion = await SpawnWithPickaxeAsync(session, new Vec3(7, 64, 0), "Teste Entrega");
        try
        {
            var player = (await session.Player.GetPlayersAsync(Ct))[0];
            var before = VoxelGame.Count(await session.Player.GetInventoryAsync(player.Id, Ct), new BlockMatcher("mock:cobblestone"));
            await using var worker = new VoxelWorker(VoxelBodies.Companion(session, companion.Id));

            var r = await worker.ObtainAsync("pedra", 2, player.Id, new GatherOptions { Radius = 8 }, Ct);

            Assert.True(r.Success, r.Message);
            Assert.Contains("soltei no seu pé", r.Message, StringComparison.Ordinal);
            var after = VoxelGame.Count(await session.Player.GetInventoryAsync(player.Id, Ct), new BlockMatcher("mock:cobblestone"));
            Assert.True(after - before >= 2, $"o jogador deveria ter recebido 2 pedregulhos (antes {before}, depois {after})");
            Assert.Equal(0, VoxelGame.Count(await session.Companions.GetInventoryAsync(companion.Id, Ct), new BlockMatcher("mock:cobblestone")));
        }
        finally
        {
            await RestoreWallAsync(session);
            await QuietlyAsync(() => session.Companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    [Fact]
    public async Task Obtain_ThinksAloud_ChangesPlans_ThenGivesUp()
    {
        var session = BlocksSession;
        var companion = await SpawnWithPickaxeAsync(session, new Vec3(-12, 64, -14), "Teste Pensar");
        try
        {
            await using var worker = new VoxelWorker(VoxelBodies.Companion(session, companion.Id));
            worker.Vocabulary.Define("unobtanio", "unobtânio", "mock:unobtainium", "mock:unobtainium");
            var thoughts = new List<string>();
            worker.Thought = thoughts.Add;

            var r = await worker.ObtainAsync("unobtanio", 1, null, new GatherOptions { Radius = 8, MaxDigStages = 1, MaxDepth = 1 }, Ct);

            Assert.False(r.Success);
            Assert.Equal("gave_up", r.Reason);
            Assert.StartsWith("desisti de conseguir unobtânio", r.Message, StringComparison.Ordinal);
            Assert.True(r.Tried.Count >= 3, string.Join(" | ", r.Tried));
            Assert.Contains(thoughts, t => t.Contains("mas vou pensar mais", StringComparison.Ordinal));
            Assert.Contains(thoughts, t => t.StartsWith("vou mudar meus planos", StringComparison.Ordinal));
        }
        finally
        {
            await QuietlyAsync(() => session.Companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    [Fact]
    public async Task Achieve_StonePickaxe_FromLogs_MakesEveryStepByItself()
    {
        var session = BlocksSession;
        var at = new Vec3(7, 64, 0);
        var companion = await session.Companions.SpawnAsync(name: "Teste Planejar", position: at, ct: Ct);
        try
        {
            for (var i = 0; i < 4; i++)
            {
                var log = await session.World.SpawnEntityAsync("mock:item/oak_log", at + new Vec3(0, 0, 1.2), ct: Ct);
                await session.Companions.PickUpAsync(companion.Id, entityId: log.Id, ct: Ct);
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
                while (VoxelGame.Count(await session.Companions.GetInventoryAsync(companion.Id, Ct), new BlockMatcher("mock:*_log|mock:item/*_log")) <= i)
                {
                    Assert.True(DateTime.UtcNow < deadline, "o tronco do chão deveria estar com ele");
                    await Task.Delay(100, Ct);
                }
            }

            await using var worker = new VoxelWorker(VoxelBodies.Companion(session, companion.Id));
            var r = await worker.AchieveAsync("stone_pickaxe", 1, null, Ct);

            Assert.True(r.Success, r.Message);
            var inventory = await session.Companions.GetInventoryAsync(companion.Id, Ct);
            Assert.NotNull(inventory.FindItem("stone_pickaxe"));
            Assert.NotNull(inventory.FindItem("wooden_pickaxe")); // precisou dela para a pedra
        }
        finally
        {
            await RestoreWallAsync(session);
            await QuietlyAsync(() => session.Companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    [Fact]
    public async Task Staircase_DigsDownStepByStep()
    {
        var session = BlocksSession;
        var start = new Vec3(-10, 64, -10);
        var companion = await SpawnWithPickaxeAsync(session, start, "Teste Escada");
        try
        {
            await using var worker = new VoxelWorker(VoxelBodies.Companion(session, companion.Id));

            var r = await worker.StaircaseAsync(Facing.West, 3, 1, null, Ct);

            Assert.True(r.Success, r.Message);
            var feet = await worker.FeetAsync(Ct);
            Assert.NotNull(feet);
            Assert.Equal(61, feet.Value.Y);
            Assert.Equal(-13, feet.Value.X);
            var dug = await session.World.GetBlocksAsync(new Vec3(-13, 61, -10), new Vec3(-11, 63, -10), ct: Ct);
            Assert.Equal("mock:air", dug.IdAt(-11, 63, -10));
            Assert.Equal("mock:air", dug.IdAt(-13, 61, -10));
        }
        finally
        {
            await QuietlyAsync(() => session.Companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    [Fact]
    public async Task ComeTo_WalksUpToThePlayer_WithTheHostPath()
    {
        var session = BlocksSession;
        var companion = await session.Companions.SpawnAsync(name: "Teste Vem", position: new Vec3(-6, 64, 5), ct: Ct);
        try
        {
            await using var worker = new VoxelWorker(VoxelBodies.Companion(session, companion.Id));

            var r = await worker.ComeToAsync(MockPlayerId, 2.5, Ct);

            Assert.True(r.Success, r.Message);
            var me = await session.Companions.TryGetAsync(companion.Id, Ct);
            var player = await session.FindEntityAsync(MockPlayerId, Ct);
            Assert.True(me!.Position.DistanceTo(player!.Position) <= 4.5, $"deveria estar perto ({me.Position} → {player.Position})");
        }
        finally
        {
            await QuietlyAsync(() => session.Companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    [Fact]
    public async Task Jobs_StartFinishAndRaiseTheHostEvent()
    {
        var session = BlocksSession;
        var companion = await session.Companions.SpawnAsync(name: "Teste Trabalho", position: new Vec3(-4, 64, 4), ct: Ct);
        var finished = new TaskCompletionSource<VoxelJobInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new List<GameEvent>();
        using var sub = VoxelJobs.Subscribe(() => session, e =>
        {
            lock (events)
            {
                events.Add(e);
            }
        });
        void OnFinished(GameSession s, VoxelJobInfo info)
        {
            if (info.BodyId == companion.Id)
            {
                finished.TrySetResult(info);
            }
        }

        VoxelJobs.Finished += OnFinished;
        try
        {
            var task = VoxelJobs.Start(session, companion.Id, "come", (w, ct) => w.ComeToAsync(MockPlayerId, 2.5, ct), Ct);
            Assert.Equal("come", VoxelJobs.Current(session, companion.Id));
            var result = await task.WaitAsync(TimeSpan.FromSeconds(60), Ct);
            var info = await finished.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

            Assert.True(result.Success, result.Message);
            Assert.Equal("come", info.Action);
            Assert.False(info.Cancelled);
            Assert.Null(VoxelJobs.Current(session, companion.Id));
            GameEvent done;
            lock (events)
            {
                done = Assert.Single(events, e => e.Type == VoxelJobs.FinishedEvent);
            }

            Assert.Equal(companion.Id, done.SourceId);
            Assert.Equal("come", done.GetString("action"));
            Assert.True(done.GetBool("success"));

            // Um trabalho novo cancela o anterior do mesmo corpo.
            var slow = VoxelJobs.Start(session, companion.Id, "wait", async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                return WorkResult.Ok("não deveria");
            }, Ct);
            Assert.True(VoxelJobs.Stop(session, companion.Id));
            var stopped = await slow.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.False(stopped.Success);
            Assert.Equal("interrupted", stopped.Reason);
        }
        finally
        {
            VoxelJobs.Finished -= OnFinished;
            await QuietlyAsync(() => session.Companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    // ------------------------------------------------------------------ ajudantes

    private static async Task<EntityState> SpawnWithPickaxeAsync(GameSession session, Vec3 at, string name)
    {
        var companion = await session.Companions.SpawnAsync(name: name, position: at, ct: Ct);
        var pickaxe = await session.World.SpawnEntityAsync("mock:item/wooden_pickaxe", at + new Vec3(0, 0, 1.2), ct: Ct);
        await session.Companions.PickUpAsync(companion.Id, entityId: pickaxe.Id, ct: Ct);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var inventory = await session.Companions.GetInventoryAsync(companion.Id, Ct);
            if (inventory.FindItem("wooden_pickaxe") is not null)
            {
                return companion;
            }

            await Task.Delay(100, Ct);
        }

        throw new TimeoutException("a picareta pega do chão deveria estar com ele");
    }

    private static async Task RestoreWallAsync(GameSession session)
    {
        for (var z = -3; z <= 3; z++)
        {
            for (var y = 64; y <= 65; y++)
            {
                var id = (z, y) switch
                {
                    (-3, 64) => "mock:coal_ore",
                    (-3, 65) => "mock:iron_ore",
                    (3, 64) => "mock:iron_ore",
                    _ => "mock:stone",
                };
                await QuietlyAsync(() => session.World.SetBlockAsync(new Vec3(10, y, z), id, ct: CancellationToken.None));
            }
        }
    }

    private static async Task QuietlyAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception)
        {
            // limpeza: ignora
        }
    }
}
