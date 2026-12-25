using System.Collections.Concurrent;
using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Protocolo 1.4 (CONTRACTS §17) sem bridge: nomes, versão, constantes e o catálogo de eventos.
/// </summary>
public sealed class CompanionGearUnitTests
{
    [Fact]
    public void Names_KnowCompanionInventoryAndDig_AndProtocol14()
    {
        Assert.Equal("companion.inventory", CapabilityNames.CompanionInventory);
        Assert.Equal("companion.dig", CapabilityNames.CompanionDig);
        Assert.Contains(CapabilityNames.CompanionInventory, CapabilityNames.Game);
        Assert.Contains(CapabilityNames.CompanionDig, CapabilityNames.Game);
        Assert.Contains(CapabilityNames.CompanionInventory, CapabilityNames.All);
        Assert.Contains(CapabilityNames.CompanionDig, CapabilityNames.All);
        Assert.DoesNotContain(CapabilityNames.CompanionDig, CapabilityNames.Bridge);
        Assert.Equal(1u, ProtocolInfo.Major);
        Assert.True(ProtocolInfo.Minor >= 4, $"o SDK deveria falar o protocolo 1.4 ou mais novo (fala 1.{ProtocolInfo.Minor})");
        Assert.Equal("companion.item_received", EventTypes.CompanionItemReceived);

        Assert.Equal(
            new[] { "auto", "main", "off", "head", "chest", "legs", "feet", "backpack" },
            new[]
            {
                EquipSlots.Auto, EquipSlots.Main, EquipSlots.Off, EquipSlots.Head, EquipSlots.Chest, EquipSlots.Legs,
                EquipSlots.Feet, EquipSlots.Backpack,
            });
    }

    [Fact]
    public void EventCatalog_KnowsItemReceived_AndTheMineResult()
    {
        var info = EventCatalog.Find(EventTypes.CompanionItemReceived);
        Assert.NotNull(info);
        Assert.Equal(CapabilityNames.EventsCompanion, info.Capability);
        Assert.Equal(new[] { "item", "count", "from", "source", "slot", "equipped" }, info.DataKeys.ToArray());
        Assert.Null(info.Payload);
        Assert.True(EventCatalog.IsKnown("companion.item_received"));
        Assert.True(EventCatalog.Matches("companion.*", EventTypes.CompanionItemReceived));
        Assert.Contains(
            EventCatalog.ForCapabilities([CapabilityNames.EventsCompanion]),
            i => i.Type == EventTypes.CompanionItemReceived);

        var finished = EventCatalog.Find(EventTypes.CompanionActionFinished);
        Assert.NotNull(finished);
        Assert.Contains("needed", finished.DataKeys);
        Assert.Contains("drop", finished.DataKeys); // break_block (protocolo 1.8)
        Assert.Contains("collected", finished.DataKeys);
    }
}

/// <summary>
/// Protocolo 1.4 contra um bridge PRÓPRIO com o mock (fixture de classe): inventário, equipamento, item recebido,
/// <c>give</c> sem item e mineração do companheiro. Cada teste cria o seu companheiro (e os seus blocos) e limpa no fim.
/// </summary>
public sealed class CompanionGearTests : IClassFixture<BridgeFixture>
{
    private const string MockPlayerId = "mock-player";

    private readonly BridgeFixture _bridge;

    public CompanionGearTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Sessão do mock; pula sem bridge ou sem as capacidades do protocolo 1.4.</summary>
    private GameSession GearSession
    {
        get
        {
            _bridge.SkipIfUnavailable();
            var session = _bridge.Session;
            Assert.SkipUnless(
                session.Capabilities.HasAll(
                    CapabilityNames.CompanionSpawn,
                    CapabilityNames.CompanionControl,
                    CapabilityNames.CompanionInventory,
                    CapabilityNames.CompanionDig,
                    CapabilityNames.WorldSpawn),
                "a sessão do mock não declara companion.inventory/companion.dig (bridge sem o protocolo 1.8?).");
            return session;
        }
    }

    [Fact]
    public async Task Inventory_PickUpFollowsTheRules_EquipAndGiveTheLastCollected()
    {
        var session = GearSession;
        var companions = session.Companions;
        var companion = await companions.SpawnAsync(name: "Teste Equipamento", ct: Ct);
        try
        {
            // 1) Começa sem nada, no formato do inventário do jogador: sem barra e sem fome.
            var inventory = await companions.GetInventoryAsync(companion.Id, Ct);
            Assert.Equal(companion.Id, inventory.Player?.Id);
            Assert.Empty(inventory.Hotbar);
            Assert.False(inventory.HasHunger);
            Assert.True(inventory.MainHand is null || inventory.MainHand.IsEmpty, $"mão principal deveria estar vazia: {inventory.MainHand?.Id}");
            Assert.DoesNotContain(inventory.Backpack, i => !i.IsEmpty);

            // 2) Pega uma espada: arma melhor que a mão vazia → mão principal.
            var sword = await session.World.SpawnEntityAsync("mock:item/iron_sword", companion.Position + new Vec3(1.5, 0, 0), ct: Ct);
            await companions.PickUpAsync(companion.Id, entityId: sword.Id, ct: Ct);
            inventory = await WaitForInventoryAsync(
                companions,
                companion.Id,
                i => i.MainHand is { } main && !main.IsEmpty && main.Is(ItemKinds.Sword),
                "a espada pega do chão deveria ir para a mão principal");
            var swordId = inventory.MainHand.Id;

            // 3) Pega uma maçã: vai para a mochila e a espada continua na mão.
            var apple = await session.World.SpawnEntityAsync("mock:item/apple", companion.Position + new Vec3(0, 0, 1.5), ct: Ct);
            await companions.PickUpAsync(companion.Id, entityId: apple.Id, ct: Ct);
            inventory = await WaitForInventoryAsync(
                companions,
                companion.Id,
                i => i.FindItem("apple") is not null,
                "a maçã pega do chão deveria estar com ele");
            var appleId = inventory.FindItem("apple")!.Id;
            Assert.Equal(swordId, inventory.MainHand?.Id);
            Assert.Contains(inventory.Backpack, i => i.Id == appleId);
            Assert.True(inventory.Has(ItemKinds.Weapon));
            Assert.True(inventory.Has(ItemKinds.Food));

            // 4) Equip explícito: a maçã vai para a mão principal e a espada para a mochila.
            var reply = await companions.EquipAsync(companion.Id, appleId, EquipSlots.Main, Ct);
            Assert.Equal(ResultCode.Ok, reply.Code);
            Assert.Equal(EquipSlots.Main, reply.Data["slot"].AsString());
            Assert.Equal(appleId, reply.Data["item"].AsString());
            inventory = await WaitForInventoryAsync(
                companions,
                companion.Id,
                i => i.MainHand?.Id == appleId,
                "a maçã deveria estar na mão principal depois do equip");
            Assert.Contains(inventory.Backpack, i => i.Id == swordId);

            // 5) Equip sem item: ele escolhe sozinho a melhor arma.
            Assert.Equal(ResultCode.Ok, (await companions.EquipAsync(companion.Id, ct: Ct)).Code);
            inventory = await WaitForInventoryAsync(
                companions,
                companion.Id,
                i => i.MainHand?.Id == swordId,
                "o equip automático deveria pôr a espada de volta na mão");

            // 6) Erros: item que ele não carrega, slot que não aceita o item e slot desconhecido.
            await Assert.ThrowsAsync<ModBridgeNotFoundException>(
                () => companions.EquipAsync(companion.Id, "minecraft:netherite_sword", ct: Ct));
            await Assert.ThrowsAsync<ModBridgeInvalidArgumentException>(
                () => companions.EquipAsync(companion.Id, swordId, EquipSlots.Head, Ct));
            await Assert.ThrowsAsync<ModBridgeInvalidArgumentException>(
                () => companions.EquipAsync(companion.Id, swordId, "cauda", Ct));
            Assert.Equal(swordId, (await companions.GetInventoryAsync(companion.Id, Ct)).MainHand?.Id);

            // 7) give sem item = o último item coletado (a maçã), não a espada da mão.
            Assert.Equal(ResultCode.Ok, (await companions.GiveAsync(companion.Id, ct: Ct)).Code);
            inventory = await WaitForInventoryAsync(
                companions,
                companion.Id,
                i => i.FindItem(appleId) is null,
                "o give sem item deveria entregar a maçã (o último item coletado)",
                TimeSpan.FromSeconds(20));
            Assert.Equal(swordId, inventory.MainHand?.Id);
        }
        finally
        {
            await QuietlyAsync(() => companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    [Fact]
    public async Task ThrownItem_RaisesItemReceived_AndTheShieldGoesToTheOffHand()
    {
        var session = GearSession;
        Assert.SkipUnless(session.Capabilities.Has(CapabilityNames.EventsCompanion), "a sessão do mock não declara events.companion.");
        var companions = session.Companions;
        var companion = await companions.SpawnAsync(name: "Teste Presente", position: new Vec3(-25, 64, 20), ct: Ct);
        try
        {
            await using var events = await CompanionEvents.OpenAsync(_bridge, session, companion.Id);

            // Item "jogado" pelo jogador (no mock: extra thrown_by), que o companheiro pega do chão.
            var shield = await session.World.SpawnEntityAsync(
                "mock:item/shield",
                companion.Position + new Vec3(1.5, 0, 0),
                extra: new Dictionary<string, object?> { ["thrown_by"] = MockPlayerId },
                ct: Ct);
            await companions.PickUpAsync(companion.Id, entityId: shield.Id, ct: Ct);

            var received = await events.NextAsync(e => e.Is(EventTypes.CompanionItemReceived), "deveria chegar companion.item_received");
            Assert.Equal(MockPlayerId, received.SourceId);
            Assert.Equal(companion.Id, received.TargetId);
            Assert.Equal("mock:item/shield", received.GetString("item"));
            Assert.Equal(1L, received.GetLong("count") ?? -1);
            Assert.Equal(MockPlayerId, received.GetString("from"));
            Assert.Equal("thrown", received.GetString("source"));
            Assert.Equal(EquipSlots.Off, received.GetString("slot"));
            Assert.True(received.GetBool("equipped"), "o escudo deveria ter sido equipado sozinho");

            var inventory = await companions.GetInventoryAsync(companion.Id, Ct);
            Assert.True(inventory.OffHand is { } off && off.Is(ItemKinds.Shield), $"o escudo deveria estar na mão secundária: {inventory.OffHand?.Id}");
        }
        finally
        {
            await QuietlyAsync(() => companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    [Fact]
    public async Task BreakBlock_NeedsAPickaxe_ThenBreaksCollectsAndWearsTheTool()
    {
        var session = GearSession;
        Assert.SkipUnless(
            session.Capabilities.HasAll(CapabilityNames.WorldBlock, CapabilityNames.EventsCompanion),
            "a sessão do mock não declara world.block/events.companion.");
        var companions = session.Companions;
        var origin = new Vec3(-20, 64, -20);
        var stone = new Vec3(-17, 64, -20); // longe da parede do mock (x = 10), exposto por cima
        var companion = await companions.SpawnAsync(name: "Teste Quebrar", position: origin, ct: Ct);
        await session.World.SetBlockAsync(stone, "mock:stone", ct: Ct);
        try
        {
            await using var events = await CompanionEvents.OpenAsync(_bridge, session, companion.Id);

            // 1) Sem picareta: a ação começa (OK), mas termina sem quebrar e diz o que falta.
            var started = await companions.BreakBlockAsync(companion.Id, stone, ct: Ct);
            Assert.Equal(ResultCode.Ok, started.Code);
            var failed = await events.NextAsync(IsBreakFinished, "o break_block sem picareta deveria terminar");
            Assert.False(failed.GetBool("success"));
            Assert.Equal("missing_tool", failed.GetString("reason"));
            Assert.Contains("pickaxe", failed.GetString("needed") ?? string.Empty, StringComparison.Ordinal);

            // 2) Ele pega uma picareta do chão: ferramenta vai para a mochila (não tira nada da mão).
            var pickaxe = await session.World.SpawnEntityAsync("mock:item/wooden_pickaxe", origin + new Vec3(-1.5, 0, 0), ct: Ct);
            await companions.PickUpAsync(companion.Id, entityId: pickaxe.Id, ct: Ct);
            var inventory = await WaitForInventoryAsync(
                companions,
                companion.Id,
                i => i.FindItem("wooden_pickaxe") is not null,
                "a picareta pega do chão deveria estar com ele");
            var before = inventory.FindItem("wooden_pickaxe")!;
            Assert.True(before.Is(ItemKinds.Tool));
            Assert.Contains(inventory.Backpack, i => i.Id == before.Id);
            Assert.True(before.MaxDurability > 0 && before.Durability > 0, "a picareta deveria ter durabilidade");

            // 3) Agora quebra: recolhe o drop (pedra vira pedregulho) e gasta durabilidade.
            await companions.BreakBlockAsync(companion.Id, stone, ct: Ct);
            var done = await events.NextAsync(IsBreakFinished, "o break_block com picareta deveria terminar");
            Assert.True(done.GetBool("success"), $"o break_block deveria dar certo (reason: {done.GetString("reason")})");
            Assert.Contains("cobblestone", done.GetString("drop") ?? string.Empty, StringComparison.Ordinal);
            Assert.True(done.GetBool("collected") ?? false, "o drop deveria ser recolhido");
            inventory = await companions.GetInventoryAsync(companion.Id, Ct);
            Assert.True(inventory.Has(ItemKinds.Block), "o drop deveria estar com ele");
            var after = inventory.FindItem("wooden_pickaxe");
            Assert.NotNull(after);
            Assert.True(after.Durability < before.Durability, $"a picareta deveria gastar durabilidade ({before.Durability} → {after.Durability})");

            // 4) Ar no lugar: o jogo responde NOT_FOUND na hora (nada a quebrar).
            await Assert.ThrowsAsync<ModBridgeNotFoundException>(() => companions.BreakBlockAsync(companion.Id, stone, ct: Ct));

            // 5) Longe demais: começa, mas termina com too_far (o jogo não anda — o caminho é do host).
            var far = new Vec3(-40, 64, -20);
            await session.World.SetBlockAsync(far, "mock:stone", ct: Ct);
            try
            {
                await companions.BreakBlockAsync(companion.Id, far, ct: Ct);
                var tooFar = await events.NextAsync(IsBreakFinished, "o break_block longe deveria terminar");
                Assert.False(tooFar.GetBool("success"));
                Assert.Equal("too_far", tooFar.GetString("reason"));
            }
            finally
            {
                await QuietlyAsync(() => session.World.SetBlockAsync(far, "air", ct: CancellationToken.None));
            }
        }
        finally
        {
            await QuietlyAsync(() => session.World.SetBlockAsync(stone, "air", ct: CancellationToken.None));
            await QuietlyAsync(() => companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    // ------------------------------------------------------------------ ajudantes

    private static bool IsBreakFinished(GameEvent e) =>
        e.Is(EventTypes.CompanionActionFinished) && e.GetString("action") == "break_block";

    /// <summary>Relê o inventário do companheiro até a condição valer (o jogo aplica nos ticks seguintes).</summary>
    private static async Task<InventoryState> WaitForInventoryAsync(
        CompanionApi companions,
        string companionId,
        Func<InventoryState, bool> condition,
        string because,
        TimeSpan? timeout = null)
    {
        InventoryState? last = null;
        var ok = await TestUtil.PollAsync(
            async () =>
            {
                last = await companions.GetInventoryAsync(companionId, Ct);
                return condition(last);
            },
            timeout ?? TimeSpan.FromSeconds(10),
            Ct);
        Assert.True(ok, $"{because}. Último inventário: {last}");
        Assert.NotNull(last);
        return last;
    }

    /// <summary>Limpeza de melhor esforço (a fixture é da classe: o que sobrar não atrapalha, mas evita acúmulo).</summary>
    private static async Task QuietlyAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception)
        {
            // limpeza: ignora (o companheiro/bloco pode já não existir)
        }
    }

    /// <summary>Assina os eventos <c>companion.*</c> de um companheiro e guarda os que chegam, para esperar por eles.</summary>
    private sealed class CompanionEvents : IAsyncDisposable
    {
        private readonly ConcurrentQueue<GameEvent> _received = new();
        private readonly CancellationTokenSource _cts;
        private readonly EventSubscription _subscription;
        private readonly Task _reader;

        private CompanionEvents(EventSubscription subscription, CancellationTokenSource cts)
        {
            _subscription = subscription;
            _cts = cts;
            _reader = Task.Run(ReadAsync, CancellationToken.None);
        }

        public static async Task<CompanionEvents> OpenAsync(BridgeFixture bridge, GameSession session, string companionId)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var subscription = await bridge.Client.Events.OpenAsync(
                new EventFilter
                {
                    Session = session.Id,
                    Types = [EventTypes.CompanionActionFinished, EventTypes.CompanionItemReceived],
                    EntityIds = [companionId],
                },
                cts.Token);
            var events = new CompanionEvents(subscription, cts);
            await Task.Delay(200, Ct); // a assinatura entra em vigor no bridge
            return events;
        }

        /// <summary>O próximo evento (na ordem de chegada) que casa com <paramref name="match"/>; descarta os outros.</summary>
        public async Task<GameEvent> NextAsync(Func<GameEvent, bool> match, string because)
        {
            GameEvent? found = null;
            var seen = new List<string>();
            var ok = await TestUtil.PollAsync(
                () =>
                {
                    while (found is null && _received.TryDequeue(out var e))
                    {
                        if (match(e))
                        {
                            found = e;
                        }
                        else
                        {
                            seen.Add($"{e.Type} {e.GetString("action")}".TrimEnd());
                        }
                    }

                    return found is not null;
                },
                TimeSpan.FromSeconds(20),
                Ct);
            Assert.True(ok, $"{because} (20 s sem o evento; descartados: [{string.Join(", ", seen)}])");
            return found!;
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            await _reader;
            await _subscription.DisposeAsync();
            _cts.Dispose();
        }

        private async Task ReadAsync()
        {
            try
            {
                await foreach (var e in _subscription.ReadAllAsync(_cts.Token))
                {
                    _received.Enqueue(e);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                // o stream caiu: os testes vão acusar a falta do evento
            }
        }
    }
}
