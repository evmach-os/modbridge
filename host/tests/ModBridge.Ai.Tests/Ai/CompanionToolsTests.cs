using ModBridge.Sdk;
using ModBridge.Testing;
using Xunit;
using static ModBridge.Ai.Tests.AiLayer.AiTestSupport;
using InventoryItem = ModBridge.Protocol.V1.InventoryItem;
using InventoryState = ModBridge.Protocol.V1.InventoryState;

namespace ModBridge.Ai.Tests.AiLayer;

/// <summary>
/// Protocolo 1.4 sem bridge: as ferramentas de equipamento e mineração do companheiro (<c>inventario_parceiro</c>,
/// <c>equipar</c>, <c>minerar</c>) — capacidades, DryRun, validação, apelidos em português e o motor falso.
/// Protocolo 1.5: <c>mudar_nome</c>.
/// </summary>
public sealed class CompanionToolsTests
{
    private const string CompanionId = "lia-1";

    private static GameSession FullSession() => FakeSession(
        "teste-1",
        CapabilityNames.CompanionSpawn,
        CapabilityNames.CompanionControl,
        CapabilityNames.CompanionInventory,
        CapabilityNames.CompanionDig);

    [Fact]
    public void ForCompanion_NewTools_FollowTheirCapabilities()
    {
        var all = GameToolset.ForCompanion(FullSession(), CompanionId);
        Assert.Equal(
            new[]
            {
                "andar_ate", "seguir", "parar", "falar", "olhar_para", "atacar", "pegar_item", "entregar_item",
                "inventario_parceiro", "equipar", "mudar_nome", "expressao", "mudar_cor",
                "minerar", "obter", "cavar_escada", "cavar_tunel", "quebrar_bloco", "esperar", "animacao",
                "ver_arredores",
            },
            all.Names); // sem companion.craft/world.blocks: das do 1.6 só expressao e mudar_cor; do 1.8 as de companion.dig;
                        // do 1.9 só esperar (companion.control)
        Assert.Equal(all.Names, all.ToToolbox().Names);

        // Shim 1.3: só companion.control — nada de inventário, equipar ou minerar.
        var old = GameToolset.ForCompanion(FakeSession("teste-1", CapabilityNames.CompanionControl), CompanionId);
        Assert.Contains("entregar_item", old.Names);
        Assert.Contains("mudar_nome", old.Names); // companion.control: aparece também num shim antigo (o jogo recusa a ação)
        Assert.DoesNotContain("inventario_parceiro", old.Names);
        Assert.DoesNotContain("equipar", old.Names);
        Assert.DoesNotContain("minerar", old.Names);

        // companion.inventory sem companion.dig (ex.: servidor com a permissão de minerar desligada).
        var noMine = GameToolset.ForCompanion(
            FakeSession("teste-1", CapabilityNames.CompanionControl, CapabilityNames.CompanionInventory),
            CompanionId);
        Assert.Contains("inventario_parceiro", noMine.Names);
        Assert.Contains("equipar", noMine.Names);
        Assert.DoesNotContain("minerar", noMine.Names);

        // Só companion.dig: as do host que quebram blocos (e ver_arredores, que não depende de capacidade).
        var mineOnly = GameToolset.ForCompanion(FakeSession("teste-1", CapabilityNames.CompanionDig), CompanionId);
        Assert.Equal(new[] { "minerar", "obter", "cavar_escada", "cavar_tunel", "quebrar_bloco", "ver_arredores" }, mineOnly.Names);
    }

    [Fact]
    public async Task DryRun_SimulatesEquipAndMine_ButTheInventoryReadStillRuns()
    {
        var records = new List<AiToolCallRecord>();
        var tools = GameToolset.ForCompanion(FullSession(), CompanionId);
        tools.DryRun = true;

        var mine = await tools.InvokeAsync("minerar", """{"alvo":"ore","quantidade":5,"raio":null}""", records.Add, Ct);
        var equip = await tools.InvokeAsync("equipar", """{"item":"minecraft:iron_sword","slot":null}""", records.Add, Ct);
        var inventory = await tools.InvokeAsync("inventario_parceiro", "{}", records.Add, Ct);

        Assert.StartsWith("simulado: minerar", mine);
        Assert.Contains("\"alvo\":\"ore\"", mine);
        Assert.False(records[0].Executed);
        Assert.StartsWith("simulado: equipar", equip);
        Assert.False(records[1].Executed);

        // inventario_parceiro é só leitura: roda mesmo em DryRun (aqui sem bridge, então volta erro — mas não simulado).
        Assert.True(records[2].Executed, "inventario_parceiro é só leitura: roda mesmo em DryRun");
        Assert.False(inventory.StartsWith("simulado", StringComparison.Ordinal), inventory);
    }

    [Fact]
    public async Task InvalidArguments_AreAnsweredWithoutCallingTheGame()
    {
        var records = new List<AiToolCallRecord>();
        var tools = GameToolset.ForCompanion(FullSession(), CompanionId);

        var noTarget = await tools.InvokeAsync("minerar", """{"alvo":"  ","quantidade":null,"raio":null}""", records.Add, Ct);
        var badSlot = await tools.InvokeAsync("equipar", """{"item":null,"slot":"cauda"}""", records.Add, Ct);
        var badArgs = await tools.InvokeAsync("minerar", """{"alvo":"ore","quantidade":"muitos","raio":null}""", records.Add, Ct);

        Assert.StartsWith("erro: informe alvo", noTarget);
        Assert.StartsWith("erro: slot \"cauda\" não existe", badSlot);
        Assert.StartsWith("erro: argumentos inválidos para minerar", badArgs);
        Assert.All(records, r => Assert.NotNull(r.Error));
    }

    [Fact]
    public async Task MudarNome_DryRunIsSimulated_AndBadNamesAreAnsweredWithoutCallingTheGame()
    {
        var records = new List<AiToolCallRecord>();
        var dry = GameToolset.ForCompanion(FullSession(), CompanionId);
        dry.DryRun = true;

        var simulated = await dry.InvokeAsync("mudar_nome", """{"nome":"Nova"}""", records.Add, Ct);

        Assert.StartsWith("simulado: mudar_nome", simulated);
        Assert.Contains("\"nome\":\"Nova\"", simulated);
        Assert.False(Assert.Single(records).Executed);

        records.Clear();
        var tools = GameToolset.ForCompanion(FullSession(), CompanionId);
        var blank = await tools.InvokeAsync("mudar_nome", """{"nome":"   "}""", records.Add, Ct);
        var missing = await tools.InvokeAsync("mudar_nome", "{}", records.Add, Ct);
        var tooLong = await tools.InvokeAsync("mudar_nome", $$"""{"nome":"{{new string('x', 33)}}"}""", records.Add, Ct);

        Assert.Equal("erro: informe nome", blank);
        Assert.Equal("erro: informe nome", missing);
        Assert.StartsWith("erro: o nome passa de 32 caracteres", tooLong);
        Assert.Equal(3, records.Count);
        Assert.All(records, r => Assert.NotNull(r.Error));
    }

    [Fact]
    public async Task Minerar_ValidatesTargetShapeAndDirection_WithoutCallingTheGame()
    {
        var records = new List<AiToolCallRecord>();
        var tools = GameToolset.ForCompanion(FullSession(), CompanionId);

        var unknown = await tools.InvokeAsync("minerar", """{"alvo":"xyzzy"}""", records.Add, Ct);
        var badShape = await tools.InvokeAsync("minerar", """{"alvo":"pedra","formato":"espiral"}""", records.Add, Ct);
        var badDir = await tools.InvokeAsync("minerar", """{"alvo":"pedra","direcao":"cima"}""", records.Add, Ct);
        var tunnel = await tools.InvokeAsync("cavar_tunel", """{"comprimento":0}""", records.Add, Ct);

        Assert.StartsWith("erro: não sei o que é \"xyzzy\"", unknown);
        Assert.StartsWith("erro: formato deve ser", badShape);
        Assert.StartsWith("erro: direcao deve ser", badDir);
        Assert.StartsWith("erro: informe comprimento", tunnel);
        Assert.All(records, r => Assert.NotNull(r.Error));
    }

    [Theory]
    [InlineData(null, "auto")]
    [InlineData("", "auto")]
    [InlineData("auto", "auto")]
    [InlineData("main", "main")]
    [InlineData("mão principal", "main")]
    [InlineData("OFF", "off")]
    [InlineData("mão secundária", "off")]
    [InlineData("cabeça", "head")]
    [InlineData("peito", "chest")]
    [InlineData("pernas", "legs")]
    [InlineData("pés", "feet")]
    [InlineData("cauda", null)]
    public void NormalizeEquipSlot_AcceptsProtocolAndPortugueseNames(string? input, string? expected) =>
        Assert.Equal(expected, GameToolset.NormalizeEquipSlot(input));

    [Theory]
    [InlineData("minecraft:stone_pickaxe", "minecraft:stone_pickaxe")]
    [InlineData("STONE_PICKAXE", "minecraft:stone_pickaxe")]
    [InlineData("Iron Sword", "minecraft:iron_sword")]
    [InlineData("espada", "minecraft:iron_sword")]
    [InlineData("espada de ferro", "minecraft:iron_sword")]
    [InlineData("sword", "minecraft:iron_sword")]
    [InlineData("picareta", "minecraft:stone_pickaxe")]
    [InlineData("capacete", "minecraft:iron_helmet")]
    [InlineData("apple", "minecraft:apple")]
    [InlineData("comida", "minecraft:apple")]
    [InlineData("diamante", null)]
    public void FindCarried_ByIdNameKindOrPortugueseAlias(string wanted, string? expectedId) =>
        Assert.Equal(expectedId, GameToolset.FindCarried(Loadout(), wanted)?.Id);

    [Fact]
    public void FindItem_InTheSdk_MatchesIdShortIdAndName()
    {
        var inventory = Loadout();

        Assert.Equal("minecraft:iron_sword", inventory.FindItem("minecraft:iron_sword")?.Id);
        Assert.Equal("minecraft:iron_sword", inventory.FindItem("iron_sword")?.Id);
        Assert.Equal("minecraft:iron_sword", inventory.FindItem("iron sword")?.Id);
        Assert.Equal("minecraft:iron_helmet", inventory.FindItem("iron_helmet")?.Id); // armadura conta
        Assert.Null(inventory.FindItem("sword")); // categoria não é id: use Has/CountOf
        Assert.Null(inventory.FindItem(" "));
        Assert.True(inventory.Has(ItemKinds.Weapon));
        Assert.Equal(3, inventory.CountOf(ItemKinds.Food));
        Assert.False(inventory.HasHunger);
    }

    [Fact]
    public void DescribeCompanionInventory_HandsArmorAndBackpack_WithDurability()
    {
        var text = GameToolset.DescribeCompanionInventory(Loadout());
        var lines = text.Split(Environment.NewLine);

        Assert.Equal(
            "mão principal: Iron Sword (minecraft:iron_sword) [sword, melee, weapon] (durabilidade 200/250); mão secundária: vazia",
            lines[0]);
        Assert.Equal("armadura: Iron Helmet (minecraft:iron_helmet) [armor] (durabilidade 150/165)", lines[1]);
        Assert.Equal(
            "mochila: Stone Pickaxe (minecraft:stone_pickaxe) [tool] (durabilidade 120/131); Apple (minecraft:apple) ×3 [food]",
            lines[2]);
        Assert.Equal(3, lines.Length);

        var empty = GameToolset.DescribeCompanionInventory(new InventoryState());
        Assert.Equal(
            string.Join(Environment.NewLine, "mão principal: vazia; mão secundária: vazia", "armadura: nenhuma", "mochila: vazia"),
            empty);
    }

    [Fact]
    public async Task Motor_CallsMinerar_WithTheNewToolsDeclared_InDryRun()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = r => r.ToolResults.Count == 0
            ? new FakeReply("", [("minerar", """{"alvo":"minério","quantidade":5,"raio":null}""")])
            : new FakeReply("Certo! " + r.ToolResults[0].Content);
        var env = NewEnvironment(Settings(motor.AddressText, Visao), session: FullSession());
        var tools = GameToolset.ForCompanion(env.Session, CompanionId);
        tools.DryRun = true;

        var result = await env.For("visao").Prompt("Minera 5 de minério pra mim.").WithGameTools(tools).SendAsync(Ct);

        var call = Assert.Single(result.ToolCalls);
        Assert.Equal("minerar", call.Name);
        Assert.False(call.Executed);
        Assert.StartsWith("simulado: minerar", call.Result);
        Assert.StartsWith("Certo! simulado: minerar", result.Text);
        var declared = motor.Requests[0].ToolNames;
        Assert.Contains("minerar", declared);
        Assert.Contains("equipar", declared);
        Assert.Contains("inventario_parceiro", declared);
        Assert.Contains("entregar_item", declared);
        Assert.Contains("mudar_nome", declared);
    }

    /// <summary>
    /// Um companheiro equipado: espada na mão, capacete, picareta e maçãs na mochila (barra vazia, sem fome — como o
    /// <c>GetCompanionInventory</c>).
    /// </summary>
    private static InventoryState Loadout()
    {
        var inventory = new InventoryState
        {
            MainHand = Item(-1, "minecraft:iron_sword", "Iron Sword", 1, 200, 250, ItemKinds.Sword, ItemKinds.Melee, ItemKinds.Weapon),
            OffHand = new InventoryItem { Slot = -1 },
        };
        inventory.Armor.Add(Item(-1, "minecraft:iron_helmet", "Iron Helmet", 1, 150, 165, ItemKinds.Armor));
        inventory.Backpack.Add(Item(0, "minecraft:stone_pickaxe", "Stone Pickaxe", 1, 120, 131, ItemKinds.Tool));
        inventory.Backpack.Add(Item(1, "minecraft:apple", "Apple", 3, 0, 0, ItemKinds.Food));
        return inventory;
    }

    private static InventoryItem Item(int slot, string id, string name, int count, int durability, int maxDurability, params string[] kinds)
    {
        var item = new InventoryItem
        {
            Slot = slot,
            Id = id,
            Name = name,
            Count = count,
            MaxCount = maxDurability > 0 ? 1 : 64,
            Durability = durability,
            MaxDurability = maxDurability,
        };
        item.Kinds.Add(kinds);
        return item;
    }
}
