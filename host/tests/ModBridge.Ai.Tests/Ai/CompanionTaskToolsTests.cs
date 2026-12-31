using ModBridge.Sdk;
using ModBridge.Testing;
using Xunit;
using static ModBridge.Ai.Tests.AiLayer.AiTestSupport;
using InventoryItem = ModBridge.Protocol.V1.InventoryItem;
using InventoryState = ModBridge.Protocol.V1.InventoryState;

namespace ModBridge.Ai.Tests.AiLayer;

/// <summary>
/// Protocolo 1.6 sem bridge: as ferramentas do parceiro autônomo (<c>obter</c>, <c>procurar</c>, <c>fabricar</c>,
/// <c>colocar</c>, <c>cavar_escada</c>, <c>expressao</c>, <c>mudar_cor</c>) — capacidades, DryRun, validação, apelidos
/// em português e o motor falso.
/// </summary>
public sealed class CompanionTaskToolsTests
{
    private const string CompanionId = "lia-1";

    private static readonly string[] TaskTools = ["obter", "procurar", "fabricar", "colocar", "cavar_escada", "expressao", "mudar_cor"];

    private static GameSession FullSession() => FakeSession(
        "teste-1",
        CapabilityNames.CompanionSpawn,
        CapabilityNames.CompanionControl,
        CapabilityNames.CompanionInventory,
        CapabilityNames.CompanionDig,
        CapabilityNames.CompanionCraft,
        CapabilityNames.WorldBlocks);

    [Fact]
    public void ForCompanion_TaskTools_FollowTheirCapabilities()
    {
        var all = GameToolset.ForCompanion(FullSession(), CompanionId);
        Assert.Equal(
            new[]
            {
                "andar_ate", "seguir", "parar", "falar", "olhar_para", "atacar", "pegar_item", "entregar_item",
                "inventario_parceiro", "equipar", "mudar_nome",
                "fabricar", "colocar", "expressao", "mudar_cor",
                "minerar", "obter", "procurar", "cavar_escada", "cavar_tunel", "quebrar_bloco", "vir_ate",
                "esperar", "animacao", "ver_arredores",
            },
            all.Names);
        Assert.Equal(all.Names, all.ToToolbox().Names);

        // mudar_cor é de companion.control (como expressao): sem ela, some.
        var controlOnly = GameToolset.ForCompanion(FakeSession("teste-1", CapabilityNames.CompanionControl), CompanionId);
        Assert.Contains("mudar_cor", controlOnly.Names);
        var noControl = GameToolset.ForCompanion(
            FakeSession("teste-1", CapabilityNames.CompanionCraft, CapabilityNames.CompanionDig),
            CompanionId);
        Assert.DoesNotContain("mudar_cor", noControl.Names);
        Assert.DoesNotContain("expressao", noControl.Names);

        // Só companion.craft: fabricar e colocar.
        var craftOnly = GameToolset.ForCompanion(FakeSession("teste-1", CapabilityNames.CompanionCraft), CompanionId);
        Assert.Equal(new[] { "fabricar", "colocar", "ver_arredores" }, craftOnly.Names);

        // Protocolo 1.8, feitas pelo host: companion.dig = minerar, obter, cavar_escada, cavar_tunel e quebrar_bloco;
        // world.blocks (só ler o mundo) = procurar e vir_ate.
        var digOnly = GameToolset.ForCompanion(FakeSession("teste-1", CapabilityNames.CompanionDig), CompanionId);
        Assert.Equal(new[] { "minerar", "obter", "cavar_escada", "cavar_tunel", "quebrar_bloco", "ver_arredores" }, digOnly.Names);
        var blocksOnly = GameToolset.ForCompanion(FakeSession("teste-1", CapabilityNames.WorldBlocks), CompanionId);
        Assert.Equal(new[] { "procurar", "vir_ate", "ver_arredores" }, blocksOnly.Names);

        // Shim 1.5 (ou servidor sem a permissão de minerar): nada de obter/fabricar; expressao vem com companion.control.
        var old = GameToolset.ForCompanion(
            FakeSession("teste-1", CapabilityNames.CompanionControl, CapabilityNames.CompanionInventory),
            CompanionId);
        Assert.Contains("expressao", old.Names);
        Assert.Contains("mudar_cor", old.Names);
        Assert.DoesNotContain("obter", old.Names);
        Assert.DoesNotContain("procurar", old.Names);
        Assert.DoesNotContain("fabricar", old.Names);
        Assert.DoesNotContain("colocar", old.Names);
        Assert.DoesNotContain("cavar_escada", old.Names);
    }

    [Fact]
    public async Task DryRun_SimulatesEveryTaskTool()
    {
        var records = new List<AiToolCallRecord>();
        var tools = GameToolset.ForCompanion(FullSession(), CompanionId);
        tools.DryRun = true;

        var obtain = await tools.InvokeAsync("obter", """{"alvo":"ferro","quantidade":3}""", records.Add, Ct);
        var explore = await tools.InvokeAsync("procurar", """{"alvo":"caverna","distancia":null}""", records.Add, Ct);
        var craft = await tools.InvokeAsync("fabricar", """{"item":"picareta de pedra","quantidade":null}""", records.Add, Ct);
        var place = await tools.InvokeAsync("colocar", """{"bloco":"mesa de trabalho"}""", records.Add, Ct);
        var stairs = await tools.InvokeAsync("cavar_escada", """{"profundidade":10}""", records.Add, Ct);
        var face = await tools.InvokeAsync("expressao", """{"face":"feliz"}""", records.Add, Ct);
        var color = await tools.InvokeAsync("mudar_cor", """{"cor":"preto"}""", records.Add, Ct);

        Assert.StartsWith("simulado: obter", obtain);
        Assert.Contains("\"alvo\":\"ferro\"", obtain);
        Assert.StartsWith("simulado: procurar", explore);
        Assert.StartsWith("simulado: fabricar", craft);
        Assert.Contains("\"item\":\"picareta de pedra\"", craft);
        Assert.StartsWith("simulado: colocar", place);
        Assert.StartsWith("simulado: cavar_escada", stairs);
        Assert.StartsWith("simulado: expressao", face);
        Assert.StartsWith("simulado: mudar_cor", color);
        Assert.Contains("\"cor\":\"preto\"", color);
        Assert.Equal(TaskTools, records.Select(r => r.Name).ToArray());
        Assert.All(records, r => Assert.False(r.Executed, $"{r.Name} é efeito: em DryRun não roda"));
        Assert.All(records, r => Assert.Null(r.Error));
    }

    [Fact]
    public async Task InvalidArguments_AreAnsweredWithoutCallingTheGame()
    {
        var records = new List<AiToolCallRecord>();
        var tools = GameToolset.ForCompanion(FullSession(), CompanionId);

        var noTarget = await tools.InvokeAsync("obter", """{"alvo":"  ","quantidade":null}""", records.Add, Ct);
        var shape = await tools.InvokeAsync("obter", """{"alvo":"caverna","quantidade":null}""", records.Add, Ct);
        var noExplore = await tools.InvokeAsync("procurar", """{"alvo":"","distancia":10}""", records.Add, Ct);
        var noItem = await tools.InvokeAsync("fabricar", """{"item":" ","quantidade":1}""", records.Add, Ct);
        var bareTool = await tools.InvokeAsync("fabricar", """{"item":"uma picareta","quantidade":1}""", records.Add, Ct);
        var noBlock = await tools.InvokeAsync("colocar", "{}", records.Add, Ct);
        var noDepth = await tools.InvokeAsync("cavar_escada", """{"profundidade":null}""", records.Add, Ct);
        var zeroDepth = await tools.InvokeAsync("cavar_escada", """{"profundidade":0}""", records.Add, Ct);
        var badFace = await tools.InvokeAsync("expressao", """{"face":"dançando"}""", records.Add, Ct);
        var noFace = await tools.InvokeAsync("expressao", """{"face":""}""", records.Add, Ct);
        var badColor = await tools.InvokeAsync("mudar_cor", """{"cor":"xadrez"}""", records.Add, Ct);
        var noColor = await tools.InvokeAsync("mudar_cor", """{"cor":"  "}""", records.Add, Ct);
        var badArgs = await tools.InvokeAsync("obter", """{"alvo":"ferro","quantidade":"muitos"}""", records.Add, Ct);

        Assert.StartsWith("erro: informe alvo", noTarget);
        Assert.StartsWith("erro: obter é para materiais", shape);
        Assert.Contains("use procurar", shape);
        Assert.StartsWith("erro: informe alvo", noExplore);
        Assert.StartsWith("erro: informe item", noItem);
        Assert.Equal("erro: diga de que material (ex.: \"picareta de madeira\", \"picareta de pedra\")", bareTool);
        Assert.StartsWith("erro: informe bloco", noBlock);
        Assert.StartsWith("erro: informe profundidade (1 a 64 blocos)", noDepth);
        Assert.StartsWith("erro: informe profundidade", zeroDepth);
        Assert.StartsWith("erro: a face \"dançando\" não existe", badFace);
        Assert.Equal("erro: informe face (ex.: \"feliz\")", noFace);
        Assert.StartsWith("erro: a cor \"xadrez\" não existe; use azul, vermelho", badColor);
        Assert.Equal("erro: informe cor (ex.: \"vermelho\")", noColor);
        Assert.StartsWith("erro: argumentos inválidos para obter", badArgs);
        Assert.Equal(13, records.Count);
        Assert.All(records, r => Assert.NotNull(r.Error));
    }

    [Theory]
    [InlineData("ferro", "ferro")]
    [InlineData("Ferro", "ferro")]
    [InlineData("o ferro", "ferro")]
    [InlineData("minério de ferro", "ferro")]
    [InlineData("ferro cru", "ferro")]
    [InlineData("carvão", "carvao")]
    [InlineData("Carvao", "carvao")]
    [InlineData("cobre", "cobre")]
    [InlineData("ouro", "ouro")]
    [InlineData("diamantes", "diamante")]
    [InlineData("redstone", "redstone")]
    [InlineData("lápis-lazúli", "lapis")]
    [InlineData("esmeralda", "esmeralda")]
    [InlineData("madeira", "madeira")]
    [InlineData("troncos", "madeira")]
    [InlineData("pedra", "pedra")]
    [InlineData("umas pedras", "pedra")]
    [InlineData("pedregulho", "pedra")]
    [InlineData("minério", "minerio")]
    [InlineData(" minecraft:iron_ore ", "minecraft:iron_ore")]
    [InlineData("#minecraft:iron_ores", "#minecraft:iron_ores")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    [InlineData("xyzzy", null)]
    public void Vocabulary_MapsPortugueseNames(string? input, string? expected) =>
        Assert.Equal(expected, ModBridge.Voxels.VoxelGame.For("minecraft").Vocabulary.Resolve(input)?.Key);

    [Theory]
    [InlineData("caverna", "cave")]
    [InlineData("uma caverna", "cave")]
    [InlineData("ravina", "ravine")]
    [InlineData("paredão", "cliff")]
    [InlineData("montanha", "cliff")]
    [InlineData("ferro", null)]
    public void ShapeOf_RecognizesTerrainShapes(string input, string? expected) =>
        Assert.Equal(expected, ModBridge.Voxels.VoxelWorker.ShapeOf(input));

    [Fact]
    public void VoxelGame_IsTheSameForTheWholeSession_SoScriptChangesReachTheTools()
    {
        var session = FakeSession("teste-1", CapabilityNames.CompanionDig);
        var game = ModBridge.Voxels.VoxelGame.For(session);
        Assert.Same(game, ModBridge.Voxels.VoxelGame.For(session));
        Assert.NotSame(game, ModBridge.Voxels.VoxelGame.For(FakeSession("teste-2")));

        game.Vocabulary.Define("granito", "granito", "granite", "granite", aliases: ["pedra rosa"]);
        Assert.Equal("granito", ModBridge.Voxels.VoxelGame.For(session).Vocabulary.Resolve("pedra rosa")?.Key);

        var custom = new ModBridge.Voxels.BlockWorldGame(GameKnowledge.Model);
        ModBridge.Voxels.VoxelGame.Use(session, custom);
        Assert.Same(custom, ModBridge.Voxels.VoxelGame.For(session));
    }

    [Fact]
    public void Vocabulary_Pedra_IsStoneAndCobblestoneOnly()
    {
        var pedra = ModBridge.Voxels.VoxelGame.For("minecraft").Vocabulary.Resolve("pedra")!;
        Assert.True(pedra.Blocks.MatchesId("minecraft:stone"));
        Assert.True(pedra.Blocks.MatchesId("minecraft:cobblestone"));
        Assert.False(pedra.Blocks.MatchesId("minecraft:diorite"));
        Assert.False(pedra.Blocks.MatchesId("minecraft:andesite"));
        Assert.False(pedra.Blocks.MatchesId("minecraft:granite"));
        Assert.False(pedra.Blocks.MatchesId("mock:stone"));
        Assert.True(pedra.Items.MatchesId("minecraft:cobblestone"));
    }

    [Theory]
    [InlineData("mesa de trabalho", "minecraft:crafting_table")]
    [InlineData("Mesa de Trabalho", "minecraft:crafting_table")]
    [InlineData("uma mesa de trabalho", "minecraft:crafting_table")]
    [InlineData("bancada", "minecraft:crafting_table")]
    [InlineData("gravetos", "minecraft:stick")]
    [InlineData("tocha", "minecraft:torch")]
    [InlineData("tochas", "minecraft:torch")]
    [InlineData("fornalha", "minecraft:furnace")]
    [InlineData("baú", "minecraft:chest")]
    [InlineData("pedregulho", "minecraft:cobblestone")]
    [InlineData("picareta de madeira", "minecraft:wooden_pickaxe")]
    [InlineData("picareta de pedra", "minecraft:stone_pickaxe")]
    [InlineData("Picareta de Pedra!", "minecraft:stone_pickaxe")]
    [InlineData("picaretas de ferro", "minecraft:iron_pickaxe")]
    [InlineData("machado de pedra", "minecraft:stone_axe")]
    [InlineData("espada de diamante", "minecraft:diamond_sword")]
    [InlineData("espada de ouro", "minecraft:golden_sword")]
    [InlineData("pá de madeira", "minecraft:wooden_shovel")]
    [InlineData("tábuas", "minecraft:oak_planks")]
    [InlineData("tábuas de bétula", "minecraft:birch_planks")]
    [InlineData("Stone Pickaxe", "stone_pickaxe")]
    [InlineData("minecraft:stone_pickaxe", "minecraft:stone_pickaxe")]
    [InlineData(" minecraft:torch ", "minecraft:torch")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void NormalizeCraftItem_MapsPortugueseNames(string? input, string? expected) =>
        Assert.Equal(expected, GameToolset.NormalizeCraftItem(input, GameKnowledge.For("minecraft")));

    [Theory]
    [InlineData("picareta", "picareta")]
    [InlineData("uma picareta", "picareta")]
    [InlineData("machados", "machado")]
    [InlineData("pá", "pá")]
    [InlineData("picareta de pedra", null)]
    [InlineData("mesa de trabalho", null)]
    public void BareToolName_AsksForTheMaterial(string input, string? expected) =>
        Assert.Equal(expected, GameToolset.BareToolName(input));

    [Theory]
    [InlineData("feliz", "happy")]
    [InlineData("Feliz!", "happy")]
    [InlineData("happy", "happy")]
    [InlineData("bravo", "angry")]
    [InlineData("pensando", "thinking")]
    [InlineData("focado", "focused")]
    [InlineData("surpreso", "surprised")]
    [InlineData("triste", "sad")]
    [InlineData("amor", "love")]
    [InlineData("coração", "love")]
    [InlineData("descansando", "resting")]
    [InlineData("machucado", "hurt")]
    [InlineData("falando", "talking")]
    [InlineData("neutro", "neutral")]
    [InlineData("auto", "auto")]
    [InlineData("automático", "auto")]
    [InlineData("dançando", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void NormalizeFace_AcceptsPortugueseAndProtocolNames(string? input, string? expected) =>
        Assert.Equal(expected, GameToolset.NormalizeFace(input));

    [Fact]
    public void NormalizeFace_KnowsEveryProtocolFace()
    {
        foreach (var face in CompanionFaces.All)
        {
            Assert.Equal(face, GameToolset.NormalizeFace(face));
        }
    }

    [Theory]
    [InlineData("preto", "grafite")]
    [InlineData("Cinza", "grafite")]
    [InlineData("vermelha", "vermelho")]
    [InlineData("lilás", "roxo")]
    [InlineData("pink", "rosa")]
    [InlineData("padrão", "default")]
    [InlineData("xadrez", null)]
    public void MudarCor_UsesTheSdkColorNames(string input, string? expected) =>
        Assert.Equal(expected, CompanionSkins.FromText(input));

    [Fact]
    public async Task MudarCor_AcceptsAnAlias_AndGoesToTheGame()
    {
        var records = new List<AiToolCallRecord>();
        var tools = GameToolset.ForCompanion(FullSession(), CompanionId);

        // Sem bridge: "Preto" passa da validação (vira grafite) e o erro que volta é o da chamada ao jogo.
        var result = await tools.InvokeAsync("mudar_cor", """{"cor":"Preto"}""", records.Add, Ct);

        Assert.StartsWith("erro:", result);
        Assert.False(result.StartsWith("erro: a cor", StringComparison.Ordinal), result);
        Assert.False(result.StartsWith("erro: informe cor", StringComparison.Ordinal), result);
        Assert.True(Assert.Single(records).Executed);
    }

    [Theory]
    [InlineData("minecraft:birch_log", "minecraft:birch_planks")]
    [InlineData("minecraft:dark_oak_log", "minecraft:dark_oak_planks")]
    [InlineData("minecraft:stripped_spruce_log", "minecraft:spruce_planks")]
    [InlineData("minecraft:crimson_stem", "minecraft:crimson_planks")]
    [InlineData("minecraft:cherry_wood", "minecraft:cherry_planks")]
    [InlineData("minecraft:bamboo_block", "minecraft:bamboo_planks")]
    [InlineData("minecraft:cobblestone", null)]
    public void PlanksFor_UsesTheCarriedLog(string carried, string? expected)
    {
        var inventory = new InventoryState { MainHand = new InventoryItem { Slot = -1 } };
        inventory.Backpack.Add(new InventoryItem { Slot = 0, Id = carried, Count = 4, MaxCount = 64 });

        Assert.Equal(expected, GameToolset.PlanksFor(inventory));
    }

    [Theory]
    [InlineData("Uma Picareta-de-Pedra!", "picareta de pedra")]
    [InlineData("  CARVÃO  ", "carvao")]
    [InlineData("o  ferro", "ferro")]
    [InlineData("a", "a")]
    public void AliasKey_FoldsCaseAccentsArticlesAndPunctuation(string input, string expected) =>
        Assert.Equal(expected, GameToolset.AliasKey(input));

    [Fact]
    public async Task Motor_ChoosesObter_ForABigRequest_InDryRun()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = r => r.ToolResults.Count == 0
            ? new FakeReply("", [("obter", """{"alvo":"ferro","quantidade":2}""")])
            : new FakeReply("Deixa comigo! " + r.ToolResults[0].Content);
        var env = NewEnvironment(Settings(motor.AddressText, Visao), session: FullSession());
        var tools = GameToolset.ForCompanion(env.Session, CompanionId);
        tools.DryRun = true;

        var result = await env.For("visao").Prompt("Procura ferro pra mim.").WithGameTools(tools).SendAsync(Ct);

        var call = Assert.Single(result.ToolCalls);
        Assert.Equal("obter", call.Name);
        Assert.False(call.Executed);
        Assert.StartsWith("simulado: obter", call.Result);
        Assert.StartsWith("Deixa comigo! simulado: obter", result.Text);
        var declared = motor.Requests[0].ToolNames;
        foreach (var name in TaskTools)
        {
            Assert.Contains(name, declared);
        }

        Assert.Contains("minerar", declared);
    }
}
