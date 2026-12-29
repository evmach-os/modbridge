using System.Reflection;
using ModBridge.Ai;
using ModBridge.Sdk;
using Xunit;
using SessionInfo = ModBridge.Protocol.V1.SessionInfo;
using Vec3 = ModBridge.Protocol.V1.Vec3;

namespace ModBridge.IntegrationTests;

/// <summary>Ferramentas de jogo (<see cref="GameToolset"/>) contra o bridge real com o adaptador mock.</summary>
[Collection(BridgeCollection.Name)]
public sealed class GameToolsTests
{
    private readonly BridgeFixture _bridge;

    public GameToolsTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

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
    public void PlayerTools_AllAvailableOnTheMock()
    {
        var tools = GameToolset.ForPlayer(Bridge.Session);

        Assert.Equal(
            new[]
            {
                "andar", "parar", "pular", "olhar_para", "virar", "atacar", "usar_item", "falar_no_chat",
                "inventario", "selecionar_slot", "ativar", "procurar_objetos", "ver_arredores",
            },
            tools.Names);
        Assert.Equal(tools.Names, tools.ToToolbox().Names);
    }

    [Fact]
    public async Task PlayerTools_InventoryAndSelectSlot_ReachTheGame()
    {
        var session = Bridge.Session;
        Assert.SkipUnless(
            session.Capabilities.HasAll(CapabilityNames.PlayerInventory, CapabilityNames.PlayerEquip),
            "a sessão do mock não declara player.inventory/player.equip (bridge sem o protocolo 1.3?).");
        var tools = GameToolset.ForPlayer(session);
        var before = await session.Player.GetInventoryAsync(ct: Ct);

        try
        {
            var text = await tools.InvokeAsync("inventario", "{}", null, Ct);
            Assert.Contains("barra (slot selecionado", text);
            Assert.Contains("minecraft:bow", text);
            Assert.Contains("mochila:", text);
            Assert.Contains("fome:", text);

            var selected = await tools.InvokeAsync("selecionar_slot", """{"slot":1}""", null, Ct);
            Assert.StartsWith("ok: slot 1 selecionado", selected);
            Assert.Equal(1, (await session.Player.GetInventoryAsync(ct: Ct)).SelectedSlot);

            Assert.StartsWith("erro:", await tools.InvokeAsync("selecionar_slot", """{"slot":9}""", null, Ct));
            Assert.Equal("erro: slot deve ser 0 ou mais", await tools.InvokeAsync("selecionar_slot", """{"slot":-1}""", null, Ct));
        }
        finally
        {
            // A fixture é compartilhada: devolve o slot de antes.
            await session.Player.SelectSlotAsync(before.SelectedSlot, ct: CancellationToken.None);
        }
    }

    [Fact]
    public async Task PlayerTools_Inventory_WorksInDryRun()
    {
        var session = Bridge.Session;
        Assert.SkipUnless(
            session.Capabilities.HasAll(CapabilityNames.PlayerInventory, CapabilityNames.PlayerEquip),
            "a sessão do mock não declara player.inventory/player.equip (bridge sem o protocolo 1.3?).");
        var records = new List<AiToolCallRecord>();
        var tools = GameToolset.ForPlayer(session);
        tools.DryRun = true;

        var text = await tools.InvokeAsync("inventario", "{}", records.Add, Ct);
        var select = await tools.InvokeAsync("selecionar_slot", """{"slot":2}""", records.Add, Ct);

        Assert.StartsWith("barra (slot selecionado", text);
        Assert.True(records[0].Executed, "inventario é só leitura: roda mesmo em DryRun");
        Assert.StartsWith("simulado: selecionar_slot", select);
        Assert.False(records[1].Executed);
    }

    [Fact]
    public async Task PlayerTools_JumpWalkAndLook_ReachTheGame()
    {
        var session = Bridge.Session;
        var tools = GameToolset.ForPlayer(session);
        var found = await session.Player.GetLocalAsync(Ct);
        try
        {
            // Outro teste pode ter deixado o jogador de cara para a parede do mundo simulado: começa num lugar livre.
            await session.Player.TeleportAsync(new Vec3(0, 64, 0), ct: Ct);
            await session.Player.LookAsync(0, 0, ct: Ct);
            var before = await session.Player.GetLocalAsync(Ct);

            Assert.StartsWith("ok", await tools.InvokeAsync("pular", "{}", null, Ct));
            var walk = await tools.InvokeAsync("andar", """{"forward":1,"strafe":0,"durationMs":1000,"sprint":null}""", null, Ct);
            Assert.StartsWith("ok: andou 1000 ms", walk);
            Assert.StartsWith("ok", await tools.InvokeAsync("virar", """{"yawDelta":30,"pitchDelta":0}""", null, Ct));

            var after = await session.Player.GetLocalAsync(Ct);
            Assert.True(after.Position.DistanceTo(before.Position) > 0.2, $"o jogador deveria ter andado (antes {before.Position.Format()}, depois {after.Position.Format()})");
        }
        finally
        {
            await session.Player.TeleportAsync(found.Position, ct: CancellationToken.None);
        }
    }

    [Fact]
    public async Task PlayerTools_WalkClampsDurationAndAxes()
    {
        var tools = GameToolset.ForPlayer(Bridge.Session);

        var walk = await tools.InvokeAsync("andar", """{"forward":9,"strafe":-9,"durationMs":1,"sprint":false}""", null, Ct);

        Assert.Equal("ok: andou 100 ms (frente 1, lado -1)", walk);
    }

    [Fact]
    public async Task PlayerTools_Chat_BlocksCommands()
    {
        var tools = GameToolset.ForPlayer(Bridge.Session);

        Assert.StartsWith("erro:", await tools.InvokeAsync("falar_no_chat", """{"text":"/op eu"}""", null, Ct));
        Assert.StartsWith("ok: escreveu no chat", await tools.InvokeAsync("falar_no_chat", """{"text":"olá"}""", null, Ct));
    }

    [Fact]
    public async Task DryRun_DoesNotCallTheGame_ButLookAroundStillWorks()
    {
        var session = Bridge.Session;
        var records = new List<AiToolCallRecord>();
        var tools = GameToolset.ForPlayer(session);
        tools.DryRun = true;
        await session.Player.StopAsync(ct: Ct);
        await Task.Delay(500, Ct); // o jogador para de vez (outros testes podem tê-lo movido)
        var before = await session.Player.GetLocalAsync(Ct);

        var walk = await tools.InvokeAsync("andar", """{"forward":1,"strafe":0,"durationMs":1000,"sprint":null}""", records.Add, Ct);
        var look = await tools.InvokeAsync("ver_arredores", "{}", records.Add, Ct);
        await Task.Delay(300, Ct);

        Assert.StartsWith("simulado: andar", walk);
        Assert.Contains("Jogador: MockPlayer", look);
        Assert.False(records[0].Executed);
        Assert.True(records[1].Executed);
        var after = await session.Player.GetLocalAsync(Ct);
        Assert.True(after.Position.DistanceTo(before.Position) < 0.05, "em DryRun o jogador não pode andar");
    }

    [Fact]
    public async Task CompanionTools_MoveSayFollowStop()
    {
        var session = Bridge.Session;
        var companion = await session.Companions.SpawnAsync(name: "Lia Ferramentas", ct: Ct);
        try
        {
            var tools = GameToolset.ForCompanion(session, companion.Id);
            Assert.Contains("pegar_item", tools.Names);
            Assert.Contains("entregar_item", tools.Names);

            var target = companion.Position + new Vec3(2, 0, 0);
            var move = await tools.InvokeAsync(
                "andar_ate",
                $$"""{"x":{{target.X.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"y":{{target.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"z":{{target.Z.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"speed":null}""",
                null,
                Ct);
            Assert.StartsWith("ok: andando até (", move);
            Assert.Equal("ok: disse \"Oi!\"", await tools.InvokeAsync("falar", """{"text":"Oi!"}""", null, Ct));
            Assert.StartsWith("ok: seguindo", await tools.InvokeAsync("seguir", """{"targetId":null,"distance":null}""", null, Ct));
            Assert.Equal("ok: parado", await tools.InvokeAsync("parar", "{}", null, Ct));
            Assert.StartsWith("ok", await tools.InvokeAsync("olhar_para", """{"targetId":"mock-player","x":null,"y":null,"z":null}""", null, Ct));
            Assert.StartsWith("erro:", await tools.InvokeAsync("olhar_para", """{"targetId":null,"x":null,"y":null,"z":null}""", null, Ct));
            Assert.Contains("Jogador:", await tools.InvokeAsync("ver_arredores", "{}", null, Ct));
        }
        finally
        {
            await session.Companions.DespawnAsync(companion.Id, CancellationToken.None);
        }
    }

    [Fact]
    public async Task CompanionTools_InventoryEquipAndMine_ReachTheGame()
    {
        var session = Bridge.Session;
        Assert.SkipUnless(
            session.Capabilities.HasAll(CapabilityNames.CompanionInventory, CapabilityNames.CompanionDig),
            "a sessão do mock não declara companion.inventory/companion.dig (bridge sem o protocolo 1.8?).");
        var companion = await session.Companions.SpawnAsync(name: "Lia Itens", ct: Ct);
        try
        {
            var tools = GameToolset.ForCompanion(session, companion.Id);
            Assert.Contains("inventario_parceiro", tools.Names);
            Assert.Contains("equipar", tools.Names);
            Assert.Contains("minerar", tools.Names);

            // Companheiro novo: mãos e mochila vazias.
            var text = await tools.InvokeAsync("inventario_parceiro", "{}", null, Ct);
            Assert.Contains("mão principal: vazia", text);
            Assert.Contains("mochila: vazia", text);

            // Item que ele não carrega: erro com o que ele carrega, sem mandar o equip; sem item = escolhe sozinho.
            Assert.StartsWith(
                "erro: você não carrega \"espada\"",
                await tools.InvokeAsync("equipar", """{"item":"espada","slot":null}""", null, Ct));
            Assert.StartsWith("ok", await tools.InvokeAsync("equipar", """{"item":null,"slot":null}""", null, Ct));
            Assert.StartsWith("erro: slot", await tools.InvokeAsync("equipar", """{"item":null,"slot":"cauda"}""", null, Ct));

            // Minerar (protocolo 1.8): o host resolve "pedra" no vocabulário do jogo e começa o trabalho (o fim chega
            // como evento host.work_finished); parar cancela o trabalho do host.
            Assert.Equal(
                "ok: juntando 2 de pedra; o fim chega como evento",
                await tools.InvokeAsync("minerar", """{"alvo":"pedra","quantidade":2,"raio":null}""", null, Ct));
            Assert.Equal("gather", ModBridge.Voxels.VoxelJobs.Current(session, companion.Id));
            Assert.Equal("ok: parado", await tools.InvokeAsync("parar", "{}", null, Ct));
            Assert.Null(ModBridge.Voxels.VoxelJobs.Current(session, companion.Id));
        }
        finally
        {
            await session.Companions.DespawnAsync(companion.Id, CancellationToken.None);
        }
    }

    [Fact]
    public async Task CompanionTools_MudarNome_RenamesInTheGame()
    {
        var session = Bridge.Session;
        var companion = await session.Companions.SpawnAsync(name: "Lia Nome", ct: Ct);
        try
        {
            var tools = GameToolset.ForCompanion(session, companion.Id);
            Assert.Contains("mudar_nome", tools.Names);

            Assert.Equal("ok: agora o nome é Aurora", await tools.InvokeAsync("mudar_nome", """{"nome":" Aurora "}""", null, Ct));
            Assert.Equal("Aurora", (await session.Companions.TryGetAsync(companion.Id, Ct))?.Name);

            // Nome vazio é recusado pela ferramenta (não tira o nome).
            Assert.Equal("erro: informe nome", await tools.InvokeAsync("mudar_nome", """{"nome":""}""", null, Ct));
            Assert.Equal("Aurora", (await session.Companions.TryGetAsync(companion.Id, Ct))?.Name);
        }
        finally
        {
            await session.Companions.DespawnAsync(companion.Id, CancellationToken.None);
        }
    }

    [Fact]
    public async Task NpcTools_SayMoveAndLook()
    {
        var session = Bridge.Session;
        var npc = (await session.Npcs.ListAsync(ct: Ct))[0];
        var tools = GameToolset.ForNpc(session, npc.Id);

        Assert.Equal("ok: disse \"Olá, viajante.\"", await tools.InvokeAsync("falar", """{"text":"Olá, viajante."}""", null, Ct));
        Assert.StartsWith("ok", await tools.InvokeAsync("olhar_para", """{"targetId":"mock-player","x":null,"y":null,"z":null}""", null, Ct));
        var p = npc.Position;
        var move = await tools.InvokeAsync(
            "andar_ate",
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $$"""{"x":{{p.X + 1}},"y":{{p.Y}},"z":{{p.Z}},"speed":1}"""),
            null,
            Ct);
        Assert.StartsWith("ok: andando até", move);
        Assert.StartsWith("ok: seguindo mock-player", await tools.InvokeAsync("seguir", """{"targetId":null,"distance":3}""", null, Ct));
        Assert.Equal("ok: parou de seguir", await tools.InvokeAsync("parar_de_seguir", "{}", null, Ct));
    }

    [Fact]
    public async Task SdkError_BecomesErrorText_NeverAnException()
    {
        var tools = GameToolset.ForNpc(Bridge.Session, "nao-existe");
        var records = new List<AiToolCallRecord>();

        var result = await tools.InvokeAsync("falar", """{"text":"oi"}""", records.Add, Ct);

        Assert.StartsWith("erro: ", result);
        Assert.Equal(result, Assert.Single(records).Error);
    }

    [Fact]
    public async Task InvalidArguments_BecomeErrorText()
    {
        var tools = GameToolset.ForPlayer(Bridge.Session);

        var result = await tools.InvokeAsync("virar", """{"yawDelta":"muito"}""", null, Ct);

        Assert.StartsWith("erro: argumentos inválidos para virar", result);
    }

    [Fact]
    public async Task MissingCapability_ToolIsAbsent()
    {
        var session = RestrictedToolSessions.Without(Bridge.Session, CapabilityNames.PlayerJump, CapabilityNames.PlayerChat);
        var tools = GameToolset.ForPlayer(session);

        Assert.DoesNotContain("pular", tools.Names);
        Assert.DoesNotContain("falar_no_chat", tools.Names);
        Assert.Contains("andar", tools.Names);
        Assert.Equal("erro: a ferramenta \"pular\" não está disponível", await tools.InvokeAsync("pular", "{}", null, Ct));
        Assert.DoesNotContain("pular", tools.ToToolbox().Names);
    }

    [Fact]
    public void OnlyAndExcept_FilterTheNames()
    {
        var tools = GameToolset.ForNpc(Bridge.Session, "qualquer").Only("parar_de_seguir", "falar", "atacar").Except("atacar");

        Assert.Equal(new[] { "parar_de_seguir", "falar" }, tools.Names);
    }

    [Fact]
    public async Task EmptyToolset_WithCustomTool()
    {
        var tools = GameToolset.Empty(Bridge.Session)
            .Add<EchoArgs>("eco", "Repete o texto.", (a, _) => Task.FromResult("eco: " + a.Text));

        Assert.Equal(new[] { "eco" }, tools.Names);
        Assert.Equal("eco: oi", await tools.InvokeAsync("eco", """{"text":"oi"}""", null, Ct));
    }

    /// <summary>Argumentos da ferramenta própria de teste.</summary>
    public sealed record EchoArgs(string Text);
}

/// <summary>Uma cópia da sessão do mock sem algumas capacidades (o construtor da sessão é interno ao SDK).</summary>
file static class RestrictedToolSessions
{
    public static GameSession Without(GameSession session, params string[] removed)
    {
        var caps = new CapabilitySet(session.Capabilities.Where(c => !removed.Contains(c.Name)));
        var ctor = typeof(GameSession).GetConstructor(
                       BindingFlags.Instance | BindingFlags.NonPublic,
                       binder: null,
                       [typeof(ModBridgeClient), typeof(SessionInfo), typeof(CapabilitySet)],
                       modifiers: null)
                   ?? throw new InvalidOperationException("GameSession mudou: o construtor interno (client, info, capabilities) não existe mais.");
        return (GameSession)ctor.Invoke([session.Client, session.Info, caps]);
    }
}
