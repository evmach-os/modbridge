using System.Collections.Concurrent;
using ModBridge.Ai;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Complemento do protocolo 1.9 (CONTRACTS §22.9) sem bridge: nomes, constantes e ajudantes do SDK.</summary>
public sealed class WorldObjectsUnitTests
{
    [Fact]
    public void Names_KnowWorldObjects()
    {
        Assert.Equal("world.objects", CapabilityNames.WorldObjects);
        Assert.Contains(CapabilityNames.WorldObjects, CapabilityNames.Game);
        Assert.Contains(CapabilityNames.WorldObjects, CapabilityNames.All);
        Assert.Equal(
            new[] { "door", "container", "corpse", "ore_vein", "station", "light", "lever", "button", "bed", "item", "other" },
            ObjectKinds.All);
        Assert.Equal("forge", CraftStations.Forge);
        Assert.Equal("crafting_table", CraftStations.CraftingTable);
        Assert.Equal("unlock", CommonAbilities.Unlock);
        Assert.Equal("light_torch", CommonAbilities.LightTorch);
        Assert.Equal(64, ObjectKinds.MaxRadiusM);
        Assert.Equal(256, ObjectKinds.MaxLimit);
    }

    [Fact]
    public void WorldObject_ReadsExtra_AndItemsOfReadsTheList()
    {
        var forge = new WorldObject { Id = "0x0001A2B3", Kind = "station" };
        forge.Extra["station"] = Value.From("forge");
        Assert.Equal(CraftStations.Forge, forge.Station());
        Assert.True(forge.IsKind(ObjectKinds.Station));
        Assert.Equal(string.Empty, forge.Ore());

        var item = new WorldObject { Kind = "item" };
        item.Extra["item"] = Value.From("mock:item/apple x2");
        Assert.Equal("mock:item/apple x2", item.ItemText());

        var data = new Dictionary<string, Value> { ["items"] = Value.From(new[] { "mock:ore x1", "mock:gold x3" }) };
        Assert.Equal(new[] { "mock:ore x1", "mock:gold x3" }, ObjectKinds.ItemsOf(data));
        Assert.Empty(ObjectKinds.ItemsOf(new Dictionary<string, Value>()));
        Assert.Empty(ObjectKinds.ItemsOf(null));
    }
}

/// <summary>
/// Complemento do protocolo 1.9 contra o bridge real com o mock (sessão <c>mock-1</c>): <c>World.GetObjectsAsync</c>,
/// o veio de minério (<c>missing_tool</c> sem picareta), <c>unlock</c>/<c>light_torch</c>, a <c>station</c> do
/// <c>CraftAsync</c> e a ferramenta de IA <c>procurar_objetos</c>.
/// </summary>
[Collection(BridgeCollection.Name)]
public sealed class WorldObjectsTests
{
    private readonly BridgeFixture _bridge;

    public WorldObjectsTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    private BridgeFixture Bridge
    {
        get
        {
            _bridge.SkipIfUnavailable();
            Assert.SkipUnless(
                _bridge.Session.Capabilities.Has(CapabilityNames.WorldObjects),
                "o mock não declara world.objects (bridge antigo?).");
            return _bridge;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetObjects_ListsStationsVeinsAndLocks_SortedAndFiltered()
    {
        var world = Bridge.Session.World;
        var all = await world.GetObjectsAsync(radiusM: 64, ct: Ct);
        Assert.NotEmpty(all.Objects);
        var distances = all.Objects.Select(o => o.DistanceM).ToList();
        Assert.Equal(distances.Order().ToList(), distances);

        var forge = Assert.Single(all.Objects, o => o.Id == "mock:forge");
        Assert.True(forge.IsKind(ObjectKinds.Station));
        Assert.Equal(CraftStations.Forge, forge.Station());
        Assert.Contains(all.Objects, o => o.Id == "mock:ore_vein" && o.Kind == ObjectKinds.OreVein);
        var gate = Assert.Single(all.Objects, o => o.Id == "mock:gate");
        Assert.True(gate.Locked);
        Assert.Equal("master", gate.LockLevel);

        var doors = await world.GetObjectsAsync(radiusM: 64, kinds: [ObjectKinds.Door], limit: 1, ct: Ct);
        var door = Assert.Single(doors.Objects);
        Assert.Equal(ObjectKinds.Door, door.Kind);
        Assert.True(doors.Truncated);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => world.GetObjectsAsync(radiusM: 100, ct: Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => world.GetObjectsAsync(limit: 1000, ct: Ct));
    }

    [Fact]
    public async Task VeinUnlockTorchAndStation_ReachTheGame()
    {
        var session = Bridge.Session;
        var companions = session.Companions;
        var companion = await companions.SpawnAsync(name: "Teste Objetos", ct: Ct);
        var received = new ConcurrentQueue<GameEvent>();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var subscription = await _bridge.Client.Events.OpenAsync(
            new EventFilter { Session = session.Id, Types = [EventTypes.CompanionActionFinished] },
            cts.Token);
        var reader = Task.Run(
            async () =>
            {
                try
                {
                    await foreach (var e in subscription.ReadAllAsync(cts.Token))
                    {
                        if (e.SourceId == companion.Id)
                        {
                            received.Enqueue(e);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
            },
            CancellationToken.None);
        await Task.Delay(200, Ct); // a assinatura entra em vigor no bridge

        async Task<GameEvent> FinishedAsync(string action, string because)
        {
            GameEvent? found = null;
            var ok = await TestUtil.PollAsync(
                () =>
                {
                    while (found is null && received.TryDequeue(out var e))
                    {
                        if (e.GetString("action") == action)
                        {
                            found = e;
                        }
                    }

                    return found is not null;
                },
                TimeSpan.FromSeconds(20),
                Ct);
            Assert.True(ok, $"{because}: sem o fim");
            return found!;
        }

        try
        {
            // A companheira nova não tem picareta: minerar o veio falha com missing_tool.
            var reply = await companions.InteractAsync(companion.Id, "mock:ore_vein", ct: Ct);
            Assert.True(reply.Data["accepted"].AsBool());
            var fin = await FinishedAsync("interact", "veio");
            Assert.False(fin.GetBool("success"));
            Assert.Equal("missing_tool", fin.GetString("reason"));
            Assert.Equal("pickaxe", fin.GetString("needed"));

            // Fechadura mestre: too_hard (antes de olhar a gazua).
            await companions.UseAbilityAsync(companion.Id, CommonAbilities.Unlock, "mock:gate", ct: Ct);
            fin = await FinishedAsync("use_ability", "unlock");
            Assert.Equal("too_hard", fin.GetString("reason"));

            // Tocha na mão.
            await companions.UseAbilityAsync(companion.Id, CommonAbilities.LightTorch, ct: Ct);
            fin = await FinishedAsync("use_ability", "light_torch");
            Assert.True(fin.GetBool("success"), fin.ToString());
            Assert.Equal("lit", fin.GetString("state"));

            // Estação que não serve a receita: no_station.
            await companions.CraftAsync(companion.Id, "stick", 1, CraftStations.Forge, Ct);
            fin = await FinishedAsync("craft", "craft na forja");
            Assert.False(fin.GetBool("success"));
            Assert.Equal("no_station", fin.GetString("reason"));

            // O jogador também: success = false, no_station.
            var craft = (await session.Player.CraftAsync("stick", 1, CraftStations.Forge, Ct)).ToCraftResult();
            Assert.False(craft.Success);
            Assert.Equal("no_station", craft.Reason);
        }
        finally
        {
            await cts.CancelAsync();
            await reader;
            await companions.DespawnAsync(companion.Id, CancellationToken.None);
        }
    }

    [Fact]
    public async Task AiTool_ProcurarObjetos_ListsTheForge()
    {
        var session = Bridge.Session;
        var companion = await session.Companions.SpawnAsync(name: "Teste Procurar Objetos", ct: Ct);
        try
        {
            var tools = GameToolset.ForCompanion(session, companion.Id);
            Assert.Contains("procurar_objetos", tools.Names);
            Assert.Contains("procurar_objetos", GameToolset.ForPlayer(session).Names);

            var text = await tools.InvokeAsync("procurar_objetos", """{"tipo":"station","raio":64}""", null, Ct);
            Assert.Contains("mock:forge | station (forge)", text);
            Assert.StartsWith("erro: tipo", await tools.InvokeAsync("procurar_objetos", """{"tipo":"castelo"}""", null, Ct));
        }
        finally
        {
            await session.Companions.DespawnAsync(companion.Id, CancellationToken.None);
        }
    }
}
