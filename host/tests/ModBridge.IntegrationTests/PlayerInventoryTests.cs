using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Protocolo 1.3 (CONTRACTS §16) sem bridge: nomes, versão e os ajudantes de <see cref="InventoryItem"/> e
/// <see cref="InventoryState"/> com um inventário montado à mão (o mesmo do mock).
/// </summary>
public sealed class PlayerInventoryUnitTests
{
    [Fact]
    public void Names_KnowInventoryCapabilities_AndProtocol13()
    {
        Assert.Equal("player.inventory", CapabilityNames.PlayerInventory);
        Assert.Equal("player.equip", CapabilityNames.PlayerEquip);
        Assert.Contains(CapabilityNames.PlayerInventory, CapabilityNames.Game);
        Assert.Contains(CapabilityNames.PlayerEquip, CapabilityNames.Game);
        Assert.Contains(CapabilityNames.PlayerInventory, CapabilityNames.All);
        Assert.Contains(CapabilityNames.PlayerEquip, CapabilityNames.All);
        Assert.DoesNotContain(CapabilityNames.PlayerInventory, CapabilityNames.Bridge);
        Assert.Equal(1u, ProtocolInfo.Major);
        Assert.True(ProtocolInfo.Minor >= 3, $"o SDK deveria falar o protocolo 1.3 ou mais novo (fala 1.{ProtocolInfo.Minor})");
        Assert.Equal(TimeSpan.FromSeconds(5), PlayerApi.MaxLookDuration);

        Assert.Equal(
            new[]
            {
                "food", "weapon", "melee", "sword", "axe", "ranged", "bow", "crossbow", "ammo", "arrow", "shield", "tool",
                "block", "potion", "armor", "throwable",
            },
            new[]
            {
                ItemKinds.Food, ItemKinds.Weapon, ItemKinds.Melee, ItemKinds.Sword, ItemKinds.Axe, ItemKinds.Ranged,
                ItemKinds.Bow, ItemKinds.Crossbow, ItemKinds.Ammo, ItemKinds.Arrow, ItemKinds.Shield, ItemKinds.Tool,
                ItemKinds.Block, ItemKinds.Potion, ItemKinds.Armor, ItemKinds.Throwable,
            });
    }

    [Fact]
    public void InventoryItem_IsEmpty_And_Is()
    {
        var bow = Item(1, "minecraft:bow", 1, ItemKinds.Bow, ItemKinds.Ranged, ItemKinds.Weapon);
        var emptySlot = new InventoryItem { Slot = 4 };
        var zeroCount = Item(5, "minecraft:arrow", 0, ItemKinds.Arrow);

        Assert.False(bow.IsEmpty);
        Assert.True(bow.Is(ItemKinds.Bow));
        Assert.True(bow.Is(ItemKinds.Weapon));
        Assert.False(bow.Is(ItemKinds.Melee));
        Assert.False(bow.Is(string.Empty));
        Assert.True(emptySlot.IsEmpty);
        Assert.False(emptySlot.Is(ItemKinds.Bow));
        Assert.True(zeroCount.IsEmpty);
        Assert.False(zeroCount.Is(ItemKinds.Arrow)); // slot vazio nunca tem categoria
    }

    [Fact]
    public void FindInHotbar_FirstWithKind_PreferringTheSelectedSlot()
    {
        var inventory = MockLoadout();

        Assert.Same(inventory.Hotbar[1], inventory.FindInHotbar(ItemKinds.Bow));
        Assert.Equal(2, inventory.FindInHotbar(ItemKinds.Food)?.Slot);
        Assert.Equal(0, inventory.FindInHotbar(ItemKinds.Weapon)?.Slot); // espada (selecionada) antes do arco
        Assert.Null(inventory.FindInHotbar(ItemKinds.Arrow)); // flechas só na mochila
        Assert.Null(inventory.FindInHotbar(ItemKinds.Potion));
        Assert.Null(inventory.FindInHotbar(string.Empty));

        inventory.SelectedSlot = 1;
        Assert.Equal(1, inventory.FindInHotbar(ItemKinds.Weapon)?.Slot); // agora o arco, que está selecionado
        Assert.Equal(0, inventory.FindInHotbar(ItemKinds.Melee)?.Slot); // o selecionado não tem: o primeiro da barra

        inventory.SelectedSlot = 42; // fora da barra: só a busca normal
        Assert.Equal(0, inventory.FindInHotbar(ItemKinds.Weapon)?.Slot);
    }

    [Fact]
    public void HasAndCountOf_CoverHotbarHandsAndBackpack_WithoutCountingTheMainHandTwice()
    {
        var inventory = MockLoadout();

        Assert.True(inventory.Has(ItemKinds.Arrow));
        Assert.True(inventory.Has(ItemKinds.Shield));
        Assert.False(inventory.Has(ItemKinds.Potion));
        Assert.False(inventory.Has(string.Empty));
        Assert.Equal(32, inventory.CountOf(ItemKinds.Arrow));
        Assert.Equal(8, inventory.CountOf(ItemKinds.Food));
        Assert.Equal(1, inventory.CountOf(ItemKinds.Sword)); // mão principal = slot 0 da barra: conta uma vez só
        Assert.Equal(2, inventory.CountOf(ItemKinds.Weapon));
        Assert.Equal(0, inventory.CountOf(ItemKinds.Potion));

        // Mão secundária conta.
        inventory.OffHand = Item(-1, "minecraft:arrow", 16, ItemKinds.Ammo, ItemKinds.Arrow);
        Assert.Equal(48, inventory.CountOf(ItemKinds.Arrow));

        // Jogo sem barra: a mão principal conta à parte.
        var noHotbar = new InventoryState { MainHand = Item(0, "jogo:espada", 1, ItemKinds.Sword) };
        Assert.True(noHotbar.Has(ItemKinds.Sword));
        Assert.Equal(1, noHotbar.CountOf(ItemKinds.Sword));
        Assert.Null(noHotbar.FindInHotbar(ItemKinds.Sword));

        // Mão principal fora da barra (slot -1): também conta à parte.
        var outside = MockLoadout();
        outside.MainHand = Item(-1, "jogo:tocha", 3, ItemKinds.Block);
        Assert.Equal(3, outside.CountOf(ItemKinds.Block));
    }

    [Fact]
    public void Food_FractionAndHunger()
    {
        var inventory = MockLoadout();
        Assert.True(inventory.HasHunger);
        Assert.Equal(0.7, inventory.FoodFraction, 6);

        inventory.Food = 25; // acima do máximo: limitado a 1
        Assert.Equal(1d, inventory.FoodFraction);
        inventory.Food = -1;
        Assert.Equal(0d, inventory.FoodFraction);

        var noHunger = new InventoryState();
        Assert.False(noHunger.HasHunger);
        Assert.Equal(1d, noHunger.FoodFraction);
    }

    /// <summary>O inventário inicial do mock (contrato do protocolo 1.3), montado à mão.</summary>
    internal static InventoryState MockLoadout()
    {
        var inventory = new InventoryState { SelectedSlot = 0, Food = 14, MaxFood = 20, Saturation = 0 };
        inventory.Hotbar.Add(Item(0, "minecraft:diamond_sword", 1, ItemKinds.Sword, ItemKinds.Melee, ItemKinds.Weapon));
        inventory.Hotbar.Add(Item(1, "minecraft:bow", 1, ItemKinds.Bow, ItemKinds.Ranged, ItemKinds.Weapon));
        inventory.Hotbar.Add(Item(2, "minecraft:cooked_beef", 8, ItemKinds.Food));
        inventory.Hotbar.Add(Item(3, "minecraft:shield", 1, ItemKinds.Shield));
        for (var slot = 4; slot < 9; slot++)
        {
            inventory.Hotbar.Add(new InventoryItem { Slot = slot });
        }

        inventory.MainHand = Item(0, "minecraft:diamond_sword", 1, ItemKinds.Sword, ItemKinds.Melee, ItemKinds.Weapon);
        inventory.OffHand = new InventoryItem { Slot = -1 };
        inventory.Backpack.Add(Item(9, "minecraft:arrow", 32, ItemKinds.Ammo, ItemKinds.Arrow));
        return inventory;
    }

    internal static InventoryItem Item(int slot, string id, int count, params string[] kinds)
    {
        var item = new InventoryItem { Slot = slot, Id = id, Name = id, Count = count, MaxCount = 64 };
        item.Kinds.Add(kinds);
        return item;
    }
}

/// <summary>
/// Protocolo 1.3 contra um bridge PRÓPRIO com o mock (fixture de classe, não a coleção compartilhada): o inventário
/// começa sempre igual ao do contrato, sem a interferência dos exemplos que rodam na fixture compartilhada.
/// </summary>
public sealed class PlayerInventoryTests : IClassFixture<BridgeFixture>
{
    private readonly BridgeFixture _bridge;

    public PlayerInventoryTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Sessão do mock; pula sem bridge ou sem as capacidades do protocolo 1.3.</summary>
    private GameSession InventorySession
    {
        get
        {
            _bridge.SkipIfUnavailable();
            var session = _bridge.Session;
            Assert.SkipUnless(
                session.Capabilities.HasAll(CapabilityNames.PlayerInventory, CapabilityNames.PlayerEquip),
                "a sessão do mock não declara player.inventory/player.equip (bridge sem o protocolo 1.3?).");
            return session;
        }
    }

    [Fact]
    public async Task Inventory_StartsWithContractLoadout_ThenSelectEatAndSwapHands()
    {
        var player = InventorySession.Player;

        // 1) Inventário inicial do mock: espada, arco, carne ×8 e escudo na barra; flechas ×32 na mochila; fome 14/20.
        var inventory = await player.GetInventoryAsync(ct: Ct);
        Assert.Equal(Enumerable.Range(0, 9), inventory.Hotbar.Select(i => i.Slot));
        Assert.Equal(0, inventory.SelectedSlot);
        AssertItem(inventory.Hotbar[0], "minecraft:diamond_sword", 1, ItemKinds.Sword, ItemKinds.Melee, ItemKinds.Weapon);
        AssertItem(inventory.Hotbar[1], "minecraft:bow", 1, ItemKinds.Bow, ItemKinds.Ranged, ItemKinds.Weapon);
        AssertItem(inventory.Hotbar[2], "minecraft:cooked_beef", 8, ItemKinds.Food);
        AssertItem(inventory.Hotbar[3], "minecraft:shield", 1, ItemKinds.Shield);
        Assert.All(inventory.Hotbar.Skip(4), i => Assert.True(i.IsEmpty, $"slot {i.Slot} deveria estar vazio: {i.Id}"));
        Assert.Equal("minecraft:diamond_sword", inventory.MainHand?.Id);
        Assert.True(inventory.OffHand is null || inventory.OffHand.IsEmpty, $"mão secundária deveria estar vazia: {inventory.OffHand?.Id}");
        var arrows = Assert.Single(inventory.Backpack, i => i.Is(ItemKinds.Arrow));
        Assert.Equal("minecraft:arrow", arrows.Id);
        Assert.Equal(32, arrows.Count);
        Assert.Equal(9, arrows.Slot);
        Assert.Equal(14d, inventory.Food);
        Assert.Equal(20d, inventory.MaxFood);
        if (inventory.Hotbar[2].Extra.TryGetValue("nutrition", out var nutrition))
        {
            Assert.Equal(8, nutrition.As(0));
        }

        // 2) Ajudantes sobre o estado real.
        Assert.Equal(1, inventory.FindInHotbar(ItemKinds.Bow)?.Slot);
        Assert.Equal(2, inventory.FindInHotbar(ItemKinds.Food)?.Slot);
        Assert.True(inventory.Has(ItemKinds.Arrow));
        Assert.Equal(32, inventory.CountOf(ItemKinds.Arrow));
        Assert.True(inventory.HasHunger);
        Assert.Equal(0.7, inventory.FoodFraction, 6);

        // 3) SelectSlot(2): a carne vai para a mão principal.
        var selected = await player.SelectSlotAsync(2, ct: Ct);
        Assert.Equal(ResultCode.Ok, selected.Code);
        if (selected.Data.TryGetValue("item", out var selectedItem))
        {
            Assert.Equal("minecraft:cooked_beef", selectedItem.AsString());
        }

        inventory = await WaitForInventoryAsync(
            player,
            i => i.SelectedSlot == 2 && i.MainHand?.Id == "minecraft:cooked_beef",
            "a carne deveria estar na mão principal (slot 2)");
        Assert.Equal(2, inventory.MainHand.Slot);

        // 4) Comer: usar segurando ≥ 1 s com comida na mão → fome 14 + 8 (máx. 20) e uma carne a menos.
        await player.UseItemAsync("main", TimeSpan.FromMilliseconds(1200), ct: Ct);
        inventory = await WaitForInventoryAsync(player, i => i.Food > 14, "a fome deveria ter subido de 14 depois de comer");
        Assert.Equal(20d, inventory.Food);
        Assert.Equal(7, inventory.Hotbar[2].Count);
        Assert.Equal(7, inventory.CountOf(ItemKinds.Food));
        Assert.Equal(1d, inventory.FoodFraction);

        // 5) SwapHands com o escudo selecionado: o escudo vai para a mão secundária e o slot 3 fica com o que
        // estava nela (nada).
        await player.SelectSlotAsync(3, ct: Ct);
        var swapped = await player.SwapHandsAsync(ct: Ct);
        Assert.Equal(ResultCode.Ok, swapped.Code);
        if (swapped.Data.TryGetValue("off_hand", out var offHandId))
        {
            Assert.Equal("minecraft:shield", offHandId.AsString());
        }

        inventory = await WaitForInventoryAsync(
            player,
            i => i.OffHand?.Id == "minecraft:shield",
            "o escudo deveria estar na mão secundária");
        Assert.True(inventory.OffHand.Is(ItemKinds.Shield));
        Assert.Equal(-1, inventory.OffHand.Slot);
        Assert.True(inventory.Hotbar[3].IsEmpty, $"o slot 3 deveria ter ficado vazio: {inventory.Hotbar[3].Id}");
        Assert.True(inventory.MainHand is null || inventory.MainHand.IsEmpty, $"mão principal deveria estar vazia: {inventory.MainHand?.Id}");
        Assert.True(inventory.Has(ItemKinds.Shield));
        Assert.Null(inventory.FindInHotbar(ItemKinds.Shield));

        // 6) Trocar de novo desfaz; volta ao slot 0.
        await player.SwapHandsAsync(ct: Ct);
        inventory = await WaitForInventoryAsync(
            player,
            i => i.Hotbar[3].Id == "minecraft:shield" && (i.OffHand is null || i.OffHand.IsEmpty),
            "a segunda troca deveria devolver o escudo ao slot 3");
        Assert.Equal("minecraft:shield", inventory.MainHand?.Id);
        await player.SelectSlotAsync(0, ct: Ct);
    }

    [Fact]
    public async Task SelectSlot_OutsideTheHotbar_ThrowsInvalidArgument_AndKeepsTheSelection()
    {
        var player = InventorySession.Player;
        var before = await player.GetInventoryAsync(ct: Ct);

        await Assert.ThrowsAsync<ModBridgeInvalidArgumentException>(() => player.SelectSlotAsync(9, ct: Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => player.SelectSlotAsync(-1, ct: Ct));

        var after = await player.GetInventoryAsync(ct: Ct);
        Assert.Equal(before.SelectedSlot, after.SelectedSlot);
    }

    [Fact]
    public async Task Look_WithAndWithoutDuration_IsAcceptedByTheMock()
    {
        _bridge.SkipIfUnavailable();
        var session = _bridge.Session;
        var player = session.Player;
        var me = await player.GetLocalAsync(Ct);
        Assert.NotNull(me.Position);
        var ahead = me.Position + new Vec3(3, 0, 3);

        // TimeSpan.Zero = instantâneo (duration_ms = 0); nulo = automático (campo ausente). O mock gira na hora.
        Assert.Equal(ResultCode.Ok, (await player.LookAtAsync(ahead, duration: TimeSpan.Zero, ct: Ct)).Code);
        Assert.Equal(ResultCode.Ok, (await player.LookAtAsync(ahead, ct: Ct)).Code);
        Assert.Equal(ResultCode.Ok, (await player.TurnAsync(30, 0, duration: TimeSpan.FromMilliseconds(300), ct: Ct)).Code);
        Assert.Equal(ResultCode.Ok, (await player.TurnAsync(-30, ct: Ct)).Code);

        var npc = (await session.Npcs.ListAsync(ct: Ct)).FirstOrDefault(n => n.Alive);
        if (npc is not null)
        {
            // Acima de 5 s o SDK limita a PlayerApi.MaxLookDuration.
            Assert.Equal(ResultCode.Ok, (await player.LookAtEntityAsync(npc.Id, duration: TimeSpan.FromSeconds(10), ct: Ct)).Code);
            Assert.Equal(ResultCode.Ok, (await player.LookAtEntityAsync(npc.Id, ct: Ct)).Code);
        }

        // Rotação absoluta instantânea: o mock reflete o yaw pedido.
        Assert.Equal(ResultCode.Ok, (await player.LookAsync(90, 0, duration: TimeSpan.Zero, ct: Ct)).Code);
        Assert.Equal(ResultCode.Ok, (await player.LookAsync(90, 0, ct: Ct)).Code);
        var turned = await TestUtil.PollAsync(
            async () =>
            {
                var rotation = (await player.GetLocalAsync(Ct)).Rotation;
                return rotation is null || Math.Abs(DeltaAngle(rotation.Yaw, 90)) < 1;
            },
            TimeSpan.FromSeconds(3),
            Ct);
        Assert.True(turned, "o mock deveria estar olhando para yaw 90 depois do LookAsync");
    }

    // ------------------------------------------------------------------ ajudantes

    private static void AssertItem(InventoryItem item, string id, int count, params string[] kinds)
    {
        Assert.Equal(id, item.Id);
        Assert.Equal(count, item.Count);
        Assert.False(item.IsEmpty);
        foreach (var kind in kinds)
        {
            Assert.True(item.Is(kind), $"{id} deveria ter a categoria '{kind}' (tem: {string.Join(", ", item.Kinds)})");
        }
    }

    /// <summary>Relê o inventário até a condição valer (o jogo pode aplicar no tick seguinte).</summary>
    private static async Task<InventoryState> WaitForInventoryAsync(
        PlayerApi player,
        Func<InventoryState, bool> condition,
        string because)
    {
        InventoryState? last = null;
        var ok = await TestUtil.PollAsync(
            async () =>
            {
                last = await player.GetInventoryAsync(ct: Ct);
                return condition(last);
            },
            TimeSpan.FromSeconds(5),
            Ct);
        Assert.True(ok, $"{because}. Último inventário: {last}");
        Assert.NotNull(last);
        return last;
    }

    /// <summary>Diferença entre dois ângulos em graus, em (-180, 180].</summary>
    private static double DeltaAngle(double a, double b) => ((((a - b) % 360) + 540) % 360) - 180;
}
