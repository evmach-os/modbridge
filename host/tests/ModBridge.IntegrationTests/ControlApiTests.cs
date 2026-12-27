using System.Collections.Concurrent;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Control API contra o bridge real com o adaptador mock.</summary>
[Collection(BridgeCollection.Name)]
public sealed class ControlApiTests
{
    private readonly BridgeFixture _bridge;

    public ControlApiTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    /// <summary>Fixture do bridge; pula o teste se o binário não existir.</summary>
    private BridgeFixture Bridge
    {
        get
        {
            _bridge.SkipIfUnavailable();
            return _bridge;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Ping_WithoutSession_ReachesBridge()
    {
        var result = await Bridge.Client.PingAsync(null, Ct);

        Assert.False(result.IncludesGame);
        Assert.True(result.RoundTrip > TimeSpan.Zero);
        Assert.True(result.BridgeTimeUs > 0, "bridge_time_us deve vir preenchido");
    }

    [Fact]
    public async Task Ping_WithSession_ReachesGame()
    {
        var result = await Bridge.Client.PingAsync(BridgeFixture.MockSessionId, Ct);

        Assert.Equal(BridgeFixture.MockSessionId, result.Session);
        Assert.True(result.RoundTrip > TimeSpan.Zero);
        Assert.True(result.LinkRoundTrip >= TimeSpan.Zero);
    }

    [Fact]
    public async Task Ping_OverTcp_Works()
    {
        await using var tcp = await Bridge.ConnectAsync($"tcp://{Bridge.ControlTcp}", Ct);
        var result = await tcp.PingAsync(null, Ct);

        Assert.Equal(ControlTransport.Tcp, tcp.Address.Transport);
        Assert.True(result.RoundTrip > TimeSpan.Zero);
    }

    [Fact]
    public async Task ListSessions_FindsMock()
    {
        var sessions = await Bridge.Client.ListSessionsAsync(Ct);

        var mock = Assert.Single(sessions, s => s.Id == BridgeFixture.MockSessionId);
        Assert.False(string.IsNullOrEmpty(mock.Game));
        Assert.NotEmpty(mock.Capabilities);
    }

    [Fact]
    public async Task Capabilities_DeclareCoreGameSet()
    {
        var caps = await Bridge.Client.GetCapabilitiesAsync(BridgeFixture.MockSessionId, Ct);

        foreach (var name in new[]
                 {
                     CapabilityNames.PlayerQuery, CapabilityNames.PlayerMovement, CapabilityNames.PlayerLook,
                     CapabilityNames.PlayerInventory, CapabilityNames.PlayerEquip,
                     CapabilityNames.WorldQuery, CapabilityNames.NpcQuery, CapabilityNames.NpcMoveTo,
                     CapabilityNames.CompanionSpawn, CapabilityNames.CompanionControl,
                     CapabilityNames.PerceptionVision, CapabilityNames.PerceptionHearing,
                     CapabilityNames.EventsEntity,
                 })
        {
            Assert.True(caps.Has(name), $"o mock deveria declarar '{name}'. Declaradas: {caps}");
        }

        // --no-media: o bridge não soma input.*/media.*.
        Assert.False(caps.Has(CapabilityNames.MediaScreen), "com --no-media não deveria haver media.screen");
    }

    [Fact]
    public async Task PlayerMovement_ChangesPositionOverTime()
    {
        var player = Bridge.Session.Player;
        var before = await player.GetLocalAsync(Ct);
        Assert.NotNull(before.Position);

        await player.SetMovementAsync(forward: 1, ct: Ct);
        try
        {
            var moved = await TestUtil.PollAsync(
                async () => (await player.GetLocalAsync(Ct)).Position.DistanceTo(before.Position) > 0.5,
                TimeSpan.FromSeconds(5),
                Ct);
            Assert.True(moved, "o jogador deveria ter andado mais de 0,5 m em 5 s");
        }
        finally
        {
            await player.StopAsync(ct: CancellationToken.None);
        }
    }

    [Fact]
    public async Task Look_And_Jump_AreAccepted()
    {
        var player = Bridge.Session.Player;
        var reply = await player.TurnAsync(45, 0, ct: Ct);
        Assert.Equal(ResultCode.Ok, reply.Code);

        if (Bridge.Session.Capabilities.Has(CapabilityNames.PlayerJump))
        {
            reply = await player.JumpAsync(ct: Ct);
            Assert.Equal(ResultCode.Ok, reply.Code);
        }
    }

    [Fact]
    public async Task ListNpcs_ReturnsNpcs()
    {
        var npcs = await Bridge.Session.Npcs.ListAsync(ct: Ct);

        Assert.NotEmpty(npcs);
        Assert.All(npcs, n =>
        {
            Assert.False(string.IsNullOrEmpty(n.Id));
            Assert.NotNull(n.Position);
            Assert.False(n.IsCompanion, "companheiros não aparecem em ListNpcs");
        });

        var first = npcs[0];
        var again = await Bridge.Session.Npcs.GetAsync(first.Id, Ct);
        Assert.Equal(first.Id, again.Id);
    }

    [Fact]
    public async Task ListNpcs_NearFilter_RespectsRadius()
    {
        var me = await Bridge.Session.Player.GetLocalAsync(Ct);
        var near = await Bridge.Session.Npcs.ListAsync(near: me.Position, radius: 8, ct: Ct);

        Assert.All(near, n => Assert.True(n.DistanceTo(me.Position) <= 8.5, $"{n.Describe()} fora do raio"));
    }

    [Fact]
    public async Task MoveTo_MovesNpcTowardsTarget()
    {
        var npcs = await Bridge.Session.Npcs.ListAsync(ct: Ct);
        var npc = npcs.FirstOrDefault(n => n.Alive) ?? npcs.FirstOrDefault();
        Assert.NotNull(npc);
        // Parte de um lugar aberto: passeando sozinho, ele pode estar de frente para a parede do mock (x = 10).
        var start = new Vec3(6, 64, 4);
        await Bridge.Session.Player.TeleportAsync(start, entityId: npc.Id, ct: Ct);
        var target = start + new Vec3(0, 0, 4);
        var initial = start.DistanceTo(target);

        await Bridge.Session.Npcs.MoveToAsync(npc.Id, target, speed: 1.0, ct: Ct);

        var approached = await TestUtil.PollAsync(
            async () => (await Bridge.Session.Npcs.GetAsync(npc.Id, Ct)).DistanceTo(target) < initial - 1.0,
            TimeSpan.FromSeconds(8),
            Ct);
        Assert.True(approached, $"o NPC {npc.Id} deveria ter se aproximado de {target.Format()}");
    }

    [Fact]
    public async Task Companion_SpawnControlDespawn()
    {
        var companions = Bridge.Session.Companions;
        var spawned = await companions.SpawnAsync(name: "Teste P2", ct: Ct);
        try
        {
            Assert.False(string.IsNullOrEmpty(spawned.Id));
            Assert.True(spawned.IsCompanion, "o companheiro deve ter o marcador 'companion'");

            var list = await companions.ListAsync(Ct);
            Assert.Contains(list, c => c.Id == spawned.Id);

            Assert.Equal(ResultCode.Ok, (await companions.SayAsync(spawned.Id, "Olá!", ct: Ct)).Code);
            Assert.Equal(ResultCode.Ok, (await companions.FollowAsync(spawned.Id, ct: Ct)).Code);
            var target = spawned.Position + new Vec3(2, 0, 0);
            Assert.Equal(ResultCode.Ok, (await companions.MoveToAsync(spawned.Id, target, ct: Ct)).Code);
            Assert.Equal(ResultCode.Ok, (await companions.StopAsync(spawned.Id, Ct)).Code);

            var npcs = await Bridge.Session.Npcs.ListAsync(ct: Ct);
            Assert.DoesNotContain(npcs, n => n.Id == spawned.Id);
        }
        finally
        {
            await companions.DespawnAsync(spawned.Id, CancellationToken.None);
        }

        var after = await companions.ListAsync(Ct);
        Assert.DoesNotContain(after, c => c.Id == spawned.Id);
    }

    [Fact]
    public async Task Perception_ReportForNpc()
    {
        var npcs = await Bridge.Session.Npcs.ListAsync(ct: Ct);
        var npc = npcs.First();

        var report = await Bridge.Session.Perception.GetAsync(npc.Id, Ct);

        Assert.NotNull(report);
        Assert.Equal(npc.Id, report.Observer?.Id);
        Assert.All(report.Seen, s => Assert.True(s.Distance >= 0));
        Assert.All(report.Heard, h => Assert.InRange(h.Volume, 0f, 1f));
    }

    [Fact]
    public async Task Events_ReceiveEntityAndSoundEvents()
    {
        var received = new ConcurrentQueue<GameEvent>();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var subscription = await Bridge.Client.Events.OpenAsync(
            new EventFilter { Session = BridgeFixture.MockSessionId, Types = ["entity.*", "sound.*"] },
            cts.Token);
        var reader = Task.Run(
            async () =>
            {
                try
                {
                    await foreach (var e in subscription.ReadAllAsync(cts.Token))
                    {
                        received.Enqueue(e);
                    }
                }
                catch (OperationCanceledException)
                {
                }
            },
            CancellationToken.None);

        // Provoca eventos: spawn/despawn de companheiro (entity.*) e ações do jogador (som).
        var spawned = await Bridge.Session.Companions.SpawnAsync(name: "Evento P2", ct: Ct);
        await Bridge.Session.Companions.DespawnAsync(spawned.Id, Ct);
        if (Bridge.Session.Capabilities.Has(CapabilityNames.PlayerJump))
        {
            await Bridge.Session.Player.JumpAsync(ct: Ct);
        }

        var gotBoth = await TestUtil.PollAsync(
            () => received.Any(e => e.Is("entity.*")) && received.Any(e => e.Is(EventTypes.SoundPlayed)),
            TimeSpan.FromSeconds(10),
            Ct);

        cts.Cancel();
        await reader;
        var types = string.Join(", ", received.Select(e => e.Type).Distinct());
        Assert.True(received.Any(e => e.Is("entity.*")), $"nenhum entity.* recebido; tipos: [{types}]");
        Assert.True(gotBoth, $"nenhum sound.played recebido em 10 s; tipos: [{types}]");
        Assert.All(received, e => Assert.Equal(BridgeFixture.MockSessionId, e.Session));
    }

    [Fact]
    public async Task Events_TypedSubscribe_Works()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        var first = new TaskCompletionSource<GameEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = Task.Run(
            async () =>
            {
                try
                {
                    await foreach (var e in Bridge.Session.SubscribeAsync(EventFilter.ForTypes("entity.*"), cts.Token))
                    {
                        first.TrySetResult(e);
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                }
            },
            CancellationToken.None);

        await Task.Delay(300, Ct);
        var spawned = await Bridge.Session.Companions.SpawnAsync(name: "Evento P2b", ct: Ct);
        await Bridge.Session.Companions.DespawnAsync(spawned.Id, Ct);

        var e = await first.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.StartsWith("entity.", e.Type, StringComparison.Ordinal);
        cts.Cancel();
        await reader;
    }

    [Fact]
    public void CapabilityRequire_ThrowsForMissing()
    {
        var caps = Bridge.Session.Capabilities;

        var ex = Assert.Throws<CapabilityMissingException>(() => caps.Require("does.not.exist"));
        Assert.Equal("does.not.exist", ex.Capability);
        Assert.False(caps.Has("does.not.exist"));
    }

    [Fact]
    public async Task MissingCapability_ServerSide_ThrowsCapabilityMissing()
    {
        var caps = Bridge.Session.Capabilities;
        var missing = CapabilityNames.Game.FirstOrDefault(c => !caps.Has(c));
        Assert.SkipWhen(missing is null, "o mock declara todas as capacidades de jogo; nada para testar do lado do servidor.");

        var session = Bridge.Session;
        Func<Task> call = missing switch
        {
            CapabilityNames.PlayerTeleport => () => session.Player.TeleportAsync(Vec3.Zero, ct: Ct),
            CapabilityNames.PlayerUseItem => () => session.Player.UseItemAsync(ct: Ct),
            CapabilityNames.PlayerAttack => () => session.Player.AttackAsync(ct: Ct),
            CapabilityNames.PlayerChat => () => session.Player.ChatAsync("teste", ct: Ct),
            CapabilityNames.PlayerJump => () => session.Player.JumpAsync(ct: Ct),
            CapabilityNames.PlayerInventory => () => session.Player.GetInventoryAsync(ct: Ct),
            CapabilityNames.PlayerEquip => () => session.Player.SwapHandsAsync(ct: Ct),
            CapabilityNames.CompanionInventory => () => session.Companions.GetInventoryAsync("nao-existe", Ct),
            CapabilityNames.CompanionDig => () => session.Companions.BreakBlockAsync("nao-existe", Vec3.Zero, ct: Ct),
            CapabilityNames.CompanionCraft => () => session.Companions.CraftAsync("nao-existe", "minecraft:stick", ct: Ct),
            CapabilityNames.WorldBlocks => () => session.World.GetBlocksAsync(Vec3.Zero, new Vec3(1, 1, 1), ct: Ct),
            CapabilityNames.WorldTime => () => session.World.SetTimeAsync(0, ct: Ct),
            CapabilityNames.WorldWeather => () => session.World.SetWeatherAsync(WeatherKinds.Clear, ct: Ct),
            CapabilityNames.WorldBlock => () => session.World.SetBlockAsync(Vec3.Zero, "test:block", ct: Ct),
            CapabilityNames.WorldDespawn => () => session.World.DespawnAsync("nao-existe", Ct),
            CapabilityNames.NpcSay => () => session.Npcs.SayAsync("nao-existe", "oi", ct: Ct),
            CapabilityNames.NpcAnimation => () => session.Npcs.PlayAnimationAsync("nao-existe", "wave", ct: Ct),
            CapabilityNames.NpcFollow => () => session.Npcs.StopFollowingAsync("nao-existe", Ct),
            CapabilityNames.NpcAttack => () => session.Npcs.ClearTargetAsync("nao-existe", Ct),
            CapabilityNames.NpcLookAt => () => session.Npcs.LookAtAsync("nao-existe", Vec3.Zero, Ct),
            _ => null!,
        };
        Assert.SkipWhen(call is null, $"sem chamada de teste para '{missing}'.");

        var ex = await Assert.ThrowsAsync<CapabilityMissingException>(call);
        Assert.Equal(missing, ex.Capability);
    }

    [Fact]
    public async Task Input_WithNoMedia_IsUnavailable()
    {
        // Requisição vazia: mesmo se o input estivesse ativo, não apertaria nada.
        var ex = await Assert.ThrowsAnyAsync<ModBridgeException>(
            () => Bridge.Client.Input.SendKeysAsync(new SendKeysRequest(), Ct));

        Assert.True(
            ex is ModBridgeUnavailableException or CapabilityMissingException,
            $"esperava UNAVAILABLE/UNIMPLEMENTED com --no-media, veio {ex.GetType().Name}: {ex.Message}");
    }

    [Fact]
    public async Task UnknownSession_ThrowsNotFound()
    {
        await Assert.ThrowsAsync<ModBridgeNotFoundException>(() => Bridge.Client.GetSessionAsync("nao-existe-99", Ct));

        var request = new GetPlayersRequest { Session = "nao-existe-99" };
        await Assert.ThrowsAsync<ModBridgeNotFoundException>(() =>
            Bridge.Client.InvokeAsync(o => Bridge.Client.Raw.Player.GetPlayersAsync(request, o), CapabilityNames.PlayerQuery, Ct));
    }

    [Fact]
    public async Task UnknownNpc_ThrowsNotFound()
    {
        await Assert.ThrowsAsync<ModBridgeNotFoundException>(() => Bridge.Session.Npcs.GetAsync("nao-existe-npc", Ct));
        Assert.Null(await Bridge.Session.Npcs.TryGetAsync("nao-existe-npc", Ct));
    }

    [Fact]
    public async Task World_QueryAndTimeWeather()
    {
        var world = await Bridge.Session.World.GetAsync(ct: Ct);
        Assert.NotNull(world);
        Assert.True(world.DayLengthMs >= 0);

        if (Bridge.Session.Capabilities.Has(CapabilityNames.WorldTime) && world.DayLengthMs > 0)
        {
            var target = world.DayLengthMs / 2;
            await Bridge.Session.World.SetTimeAsync(target, ct: Ct);
            var after = await Bridge.Session.World.GetAsync(ct: Ct);
            Assert.InRange(after.TimeOfDayMs, target - 5_000, target + 60_000);
        }

        if (Bridge.Session.Capabilities.Has(CapabilityNames.WorldWeather))
        {
            await Bridge.Session.World.SetWeatherAsync(WeatherKinds.Rain, TimeSpan.FromSeconds(30), ct: Ct);
            var after = await Bridge.Session.World.GetAsync(ct: Ct);
            Assert.Equal(WeatherKinds.Rain, after.Weather);
            await Bridge.Session.World.SetWeatherAsync(WeatherKinds.Clear, ct: Ct);
        }
    }
}
