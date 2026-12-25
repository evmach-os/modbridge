using System.Collections.Concurrent;
using System.Reflection;
using ModBridge.Ai;
using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Protocolo 1.6 (CONTRACTS §19) sem bridge: versão, nomes, constantes, a capacidade de cada ação, o catálogo de eventos
/// e a validação dos argumentos do SDK (antes de chamar o bridge).
/// </summary>
public sealed class CompanionTasksUnitTests
{
    [Fact]
    public void ProtocolInfo_IsProtocol16()
    {
        Assert.Equal(1u, ProtocolInfo.Major);
        Assert.True(ProtocolInfo.Minor >= 6, $"o SDK deveria falar o protocolo 1.6 ou mais novo (fala 1.{ProtocolInfo.Minor})");
    }

    [Fact]
    public void Names_KnowCraftExploreAndTheNewEvents()
    {
        Assert.Equal("companion.craft", CapabilityNames.CompanionCraft);
        Assert.Equal("companion.dig", CapabilityNames.CompanionDig);
        Assert.Equal("world.blocks", CapabilityNames.WorldBlocks);
        foreach (var cap in new[] { CapabilityNames.CompanionCraft, CapabilityNames.CompanionDig, CapabilityNames.WorldBlocks })
        {
            Assert.Contains(cap, CapabilityNames.Game);
            Assert.Contains(cap, CapabilityNames.All);
            Assert.DoesNotContain(cap, CapabilityNames.Bridge);
        }

        // Protocolo 1.8: as macros saíram do jogo (o host faz com ModBridge.Voxels).
        Assert.DoesNotContain("companion.mine", CapabilityNames.Game);
        Assert.DoesNotContain("companion.explore", CapabilityNames.Game);
        Assert.DoesNotContain(CapabilityNames.Retired, CapabilityNames.Game);

        Assert.Equal("companion.task_progress", EventTypes.CompanionTaskProgress);
        Assert.Equal("companion.healed", EventTypes.CompanionHealed);
        Assert.Equal("companion.shutdown", EventTypes.CompanionShutdown);
        Assert.Equal("companion.rebooted", EventTypes.CompanionRebooted);

        Assert.Equal(
            new[] { "neutral", "happy", "angry", "resting", "thinking", "focused", "surprised", "hurt", "sad", "love", "talking" },
            CompanionFaces.All.ToArray());
        Assert.Equal("auto", CompanionFaces.Auto);
        Assert.DoesNotContain(CompanionFaces.Auto, CompanionFaces.All);
        Assert.Equal(new[] { "on", "off", "blink" }, new[] { CompanionAntenna.On, CompanionAntenna.Off, CompanionAntenna.Blink });
    }

    [Fact]
    public void CompanionSkins_PaletteAndDefault()
    {
        Assert.Equal(
            new[] { "azul", "vermelho", "verde", "amarelo", "roxo", "laranja", "rosa", "grafite" },
            CompanionSkins.All.ToArray());
        Assert.Equal(
            new[]
            {
                CompanionSkins.Azul, CompanionSkins.Vermelho, CompanionSkins.Verde, CompanionSkins.Amarelo,
                CompanionSkins.Roxo, CompanionSkins.Laranja, CompanionSkins.Rosa, CompanionSkins.Grafite,
            },
            CompanionSkins.All.ToArray());
        Assert.Equal("default", CompanionSkins.Default);
        Assert.DoesNotContain(CompanionSkins.Default, CompanionSkins.All);
    }

    [Theory]
    [InlineData("azul", true)]
    [InlineData("grafite", true)]
    [InlineData(" Vermelho ", true)]
    [InlineData("ROSA", true)]
    [InlineData("default", true)]
    [InlineData("Default", true)]
    [InlineData("vermelha", false)]
    [InlineData("preto", false)]
    [InlineData("padrão", false)]
    [InlineData("xadrez", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    public void CompanionSkins_IsKnown_OnlyPaletteNamesAndDefault(string? skin, bool expected) =>
        Assert.Equal(expected, CompanionSkins.IsKnown(skin));

    [Theory]
    [InlineData("azul", "azul")]
    [InlineData("Blue", "azul")]
    [InlineData("vermelho", "vermelho")]
    [InlineData("Vermelha", "vermelho")]
    [InlineData("red", "vermelho")]
    [InlineData("  VERDE  ", "verde")]
    [InlineData("green", "verde")]
    [InlineData("amarela", "amarelo")]
    [InlineData("yellow", "amarelo")]
    [InlineData("roxa", "roxo")]
    [InlineData("lilás", "roxo")]
    [InlineData("Lilas", "roxo")]
    [InlineData("violeta", "roxo")]
    [InlineData("purple", "roxo")]
    [InlineData("laranja", "laranja")]
    [InlineData("orange", "laranja")]
    [InlineData("rosa", "rosa")]
    [InlineData("rosada", "rosa")]
    [InlineData("pink", "rosa")]
    [InlineData("cor-de-rosa", "rosa")]
    [InlineData("grafite", "grafite")]
    [InlineData("preto", "grafite")]
    [InlineData("Preta!", "grafite")]
    [InlineData("cinza", "grafite")]
    [InlineData("cinzento", "grafite")]
    [InlineData("black", "grafite")]
    [InlineData("gray", "grafite")]
    [InlineData("grey", "grafite")]
    [InlineData("graphite", "grafite")]
    [InlineData("padrão", "default")]
    [InlineData("PADRAO", "default")]
    [InlineData("default", "default")]
    [InlineData("normal", "default")]
    [InlineData("original", "default")]
    [InlineData("xadrez", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void CompanionSkins_FromText_MapsAliasesAccentsAndCase(string? text, string? expected) =>
        Assert.Equal(expected, CompanionSkins.FromText(text));

    [Fact]
    public void CompanionSkins_FromText_KnowsEveryPaletteName()
    {
        foreach (var skin in CompanionSkins.All)
        {
            Assert.Equal(skin, CompanionSkins.FromText(skin));
            Assert.True(CompanionSkins.IsKnown(skin));
        }
    }

    [Fact]
    public void EntityState_Skin_ReadsExtra()
    {
        Assert.Equal("", new EntityState().Skin);

        var red = new EntityState();
        red.Extra["skin"] = Value.From("vermelho");
        Assert.Equal("vermelho", red.Skin);

        var standard = new EntityState();
        standard.Extra["skin"] = Value.From("");
        Assert.Equal("", standard.Skin);
    }

    [Fact]
    public void CapabilityFor_PicksTheCapabilityByAction()
    {
        static ControlCompanionRequest Req(Action<ControlCompanionRequest> set)
        {
            var r = new ControlCompanionRequest { CompanionId = "c1" };
            set(r);
            return r;
        }

        Assert.Equal("companion.craft", CompanionApi.CapabilityFor(Req(r => r.Craft = new CompanionCraft { Item = "minecraft:stick" })));
        Assert.Equal("companion.craft", CompanionApi.CapabilityFor(Req(r => r.Place = new CompanionPlace { Block = "minecraft:torch" })));
        Assert.Equal(CapabilityNames.Retired, CompanionApi.CapabilityFor(Req(r => r.Explore = new CompanionExplore { Target = "cave" })));
        Assert.Equal(CapabilityNames.Retired, CompanionApi.CapabilityFor(Req(r => r.Obtain = new CompanionObtain { Target = "iron" })));
        Assert.Equal(CapabilityNames.Retired, CompanionApi.CapabilityFor(Req(r => r.Staircase = new CompanionStaircase { Depth = 5 })));
        Assert.Equal("companion.dig", CompanionApi.CapabilityFor(Req(r => r.BreakBlock = new CompanionBreakBlock { Position = new Vec3(1, 64, 1) })));
        Assert.Equal("companion.control", CompanionApi.CapabilityFor(Req(r => r.Walk = new CompanionWalk())));
        Assert.Equal("companion.control", CompanionApi.CapabilityFor(Req(r => r.Expression = new CompanionExpression { Face = "happy" })));
        Assert.Equal("companion.control", CompanionApi.CapabilityFor(Req(r => r.Rename = new CompanionRename { Name = "Nova" })));
        Assert.Equal("companion.control", CompanionApi.CapabilityFor(Req(r => r.Stop = new CompanionStop())));
        Assert.Equal("companion.control", CompanionApi.CapabilityFor(Req(_ => { })));
        Assert.Equal("companion.inventory", CompanionApi.CapabilityFor(Req(r => r.Equip = new CompanionEquip())));
        Assert.Equal(CapabilityNames.Retired, CompanionApi.CapabilityFor(Req(r => r.Mine = new CompanionMine { Target = "ore" })));
        Assert.Throws<ArgumentNullException>(() => CompanionApi.CapabilityFor(null!));
    }

    [Fact]
    public void EventCatalog_KnowsTheNewCompanionEvents()
    {
        var expected = new (string Type, string[] Keys)[]
        {
            (EventTypes.CompanionTaskProgress, new[] { "action", "step", "detail", "progress" }),
            (EventTypes.CompanionHealed, new[] { "item", "amount", "health", "source" }),
            (EventTypes.CompanionShutdown, new[] { "cause" }),
            (EventTypes.CompanionRebooted, new[] { "health" }),
        };
        foreach (var (type, keys) in expected)
        {
            var info = EventCatalog.Find(type);
            Assert.NotNull(info);
            Assert.Equal(CapabilityNames.EventsCompanion, info.Capability);
            Assert.Equal(keys, info.DataKeys.ToArray());
            Assert.Equal("o companheiro", info.Source);
            Assert.Null(info.Payload);
            Assert.False(string.IsNullOrWhiteSpace(info.Description));
            Assert.True(EventCatalog.Matches("companion.*", type));
            Assert.Contains(EventCatalog.ForCapabilities([CapabilityNames.EventsCompanion]), i => i.Type == type);
        }
    }

    [Fact]
    public void EntityState_IsShutDown_ByPoseOrPowered()
    {
        Assert.False(new EntityState { Pose = "standing" }.IsShutDown);
        Assert.True(new EntityState { Pose = "shutdown" }.IsShutDown);

        var unpowered = new EntityState { Pose = "sitting" };
        unpowered.Extra["powered"] = Value.From(false);
        Assert.True(unpowered.IsShutDown);

        var powered = new EntityState();
        powered.Extra["powered"] = Value.From(true);
        Assert.False(powered.IsShutDown);
    }

    [Fact]
    public async Task Sdk_ValidatesArguments_BeforeCallingTheBridge()
    {
        // Sessão sem bridge (o pipe não existe): os erros de argumento saem antes de qualquer chamada.
        var companions = OfflineSessions.Create(CapabilityNames.CompanionCraft, CapabilityNames.CompanionDig, CapabilityNames.CompanionControl).Companions;
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<ArgumentException>(() => companions.CraftAsync("c1", " ", ct: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => companions.CraftAsync("", "minecraft:stick", ct: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => companions.PlaceAsync("c1", "", ct: ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => companions.BreakBlockAsync("c1", null!, ct: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => companions.BreakBlockAsync("c1", new Vec3(double.NaN, 64, 0), ct: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => companions.WalkAsync("c1", [], ct: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => companions.WalkAsync("c1", [new Vec3(double.PositiveInfinity, 64, 0)], ct: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => companions.PlaceAsync("c1", "minecraft:dirt", new Vec3(1, 64, 1), false, ct, "diagonal"));
        await Assert.ThrowsAsync<ArgumentException>(() => companions.ExpressAsync("c1", ct: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => companions.ExpressAsync("c1", " ", antenna: "", ct: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => companions.ExpressAsync("c1", null, null, " ", skin: "  ", ct: ct));
        // A forma antiga (ct na 5ª posição) ainda compila e valida igual.
        await Assert.ThrowsAsync<ArgumentException>(() => companions.ExpressAsync("c1", null, null, null, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => companions.SetSkinAsync("c1", "", ct));
        await Assert.ThrowsAsync<ArgumentException>(() => companions.SetSkinAsync("c1", "xadrez", ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => companions.SetSkinAsync("c1", null!, ct));
    }

    [Fact]
    public void ExpressAsync_CompatOverload_IsHiddenFromTheEditor()
    {
        // A forma antiga, com o ct na 5ª posição, cai na sobrecarga de compatibilidade (escondida do editor e da referência).
        var hidden = typeof(CompanionApi).GetMethod(
            nameof(CompanionApi.ExpressAsync),
            [typeof(string), typeof(string), typeof(TimeSpan?), typeof(string), typeof(CancellationToken)]);
        Assert.NotNull(hidden);
        var browsable = hidden.GetCustomAttribute<System.ComponentModel.EditorBrowsableAttribute>();
        Assert.Equal(System.ComponentModel.EditorBrowsableState.Never, browsable?.State);

        var full = typeof(CompanionApi).GetMethod(
            nameof(CompanionApi.ExpressAsync),
            [typeof(string), typeof(string), typeof(TimeSpan?), typeof(string), typeof(string), typeof(CancellationToken)]);
        Assert.NotNull(full);
        Assert.Null(full.GetCustomAttribute<System.ComponentModel.EditorBrowsableAttribute>());
    }
}

/// <summary>
/// Protocolo 1.6 contra um bridge PRÓPRIO com o mock (fixture de classe): <c>craft</c>, <c>explore</c>,
/// <c>obtain</c>, <c>staircase</c> e <c>expression</c> (face, antena e cor do corpo), os eventos <c>companion.task_progress</c> e
/// <c>companion.action_finished</c>, e as ferramentas da IA chegando ao jogo. O mock simula de forma simplificada
/// (receitas fixas pequenas; explore/obtain/staircase determinísticos na grade): os testes conferem o contrato (formato
/// do fim e do andamento), não o resultado exato. Cada teste cria o seu companheiro e o remove no fim.
/// </summary>
public sealed class CompanionTasksTests : IClassFixture<BridgeFixture>
{
    private readonly BridgeFixture _bridge;

    public CompanionTasksTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Sessão do mock; pula sem bridge ou sem as capacidades do protocolo 1.6.</summary>
    private GameSession TaskSession
    {
        get
        {
            _bridge.SkipIfUnavailable();
            var session = _bridge.Session;
            Assert.SkipUnless(
                session.Capabilities.HasAll(
                    CapabilityNames.CompanionSpawn,
                    CapabilityNames.CompanionControl,
                    CapabilityNames.CompanionCraft,
                    CapabilityNames.CompanionDig,
                    CapabilityNames.WorldBlocks,
                    CapabilityNames.EventsCompanion),
                "a sessão do mock não declara companion.craft/companion.dig/world.blocks (bridge sem o protocolo 1.8?).");
            return session;
        }
    }

    [Fact]
    public async Task Craft_WithoutMaterials_FinishesWithWhatIsMissing()
    {
        var session = TaskSession;
        var companions = session.Companions;
        var companion = await companions.SpawnAsync(name: "Teste Fabricar", ct: Ct);
        try
        {
            await using var events = await TaskEvents.OpenAsync(_bridge, session, companion.Id);

            // Companheiro novo não carrega nada: a ação começa (OK) e termina dizendo o que falta.
            var started = await companions.CraftAsync(companion.Id, "minecraft:crafting_table", ct: Ct);
            Assert.Equal(ResultCode.Ok, started.Code);

            var finished = await events.NextAsync(e => IsFinished(e, "craft"), "o craft sem material deveria terminar");
            Assert.False(finished.GetBool("success"), "sem material o craft não pode dar certo");
            Assert.Equal("missing_materials", finished.GetString("reason"));
            Assert.NotEmpty(finished.GetStringList("missing"));
        }
        finally
        {
            await QuietlyAsync(() => companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    [Fact]
    public async Task RetiredMacros_AreRefused_TheHostDoesThemNow()
    {
        var session = TaskSession;
        var companions = session.Companions;
        var companion = await companions.SpawnAsync(name: "Teste Aposentadas", ct: Ct);
        try
        {
            // O SDK nem manda: a capacidade "retired.1.8" não existe em nenhum jogo.
            foreach (var request in new[]
                     {
                         new ControlCompanionRequest { CompanionId = companion.Id, Explore = new CompanionExplore { Target = "cave" } },
                         new ControlCompanionRequest { CompanionId = companion.Id, Obtain = new CompanionObtain { Target = "iron", Count = 1 } },
                         new ControlCompanionRequest { CompanionId = companion.Id, Staircase = new CompanionStaircase { Depth = 3 } },
                         new ControlCompanionRequest { CompanionId = companion.Id, Mine = new CompanionMine { Target = "stone", Count = 1 } },
                     })
            {
                await Assert.ThrowsAnyAsync<ModBridgeException>(() => companions.ControlAsync(request, Ct));
            }
        }
        finally
        {
            await QuietlyAsync(() => companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    [Fact]
    public async Task Expression_FaceAndAntenna_AreAccepted()
    {
        var session = TaskSession;
        var companions = session.Companions;
        var companion = await companions.SpawnAsync(name: "Teste Expressão", ct: Ct);
        try
        {
            Assert.Equal(ResultCode.Ok, (await companions.ExpressAsync(companion.Id, CompanionFaces.Happy, TimeSpan.FromSeconds(2), ct: Ct)).Code);
            Assert.Equal(ResultCode.Ok, (await companions.ExpressAsync(companion.Id, antenna: CompanionAntenna.On, ct: Ct)).Code);
            Assert.Equal(ResultCode.Ok, (await companions.ExpressAsync(companion.Id, CompanionFaces.Auto, antenna: CompanionAntenna.Blink, ct: Ct)).Code);
            await Assert.ThrowsAsync<ModBridgeNotFoundException>(() => companions.ExpressAsync("nao-existe", CompanionFaces.Happy, ct: Ct));
        }
        finally
        {
            await QuietlyAsync(() => companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    [Fact]
    public async Task Skin_RoundTrip_ShowsInTheStateAndBackToDefault()
    {
        var session = TaskSession;
        var companions = session.Companions;
        var companion = await companions.SpawnAsync(name: "Teste Cor", ct: Ct);
        try
        {
            // Padrão: extra.skin vazio.
            Assert.Equal("", (await companions.TryGetAsync(companion.Id, Ct))?.Skin);

            var red = await companions.SetSkinAsync(companion.Id, CompanionSkins.Vermelho, Ct);
            Assert.Equal(ResultCode.Ok, red.Code);
            Assert.Equal("vermelho", red.Data["skin"].AsString());
            Assert.Equal("vermelho", (await companions.TryGetAsync(companion.Id, Ct))?.Skin);

            // Apelido pelo atalho; a cor continua depois de mudar a expressão.
            Assert.Equal("grafite", (await companions.SetSkinAsync(companion.Id, "Preto", Ct)).Data["skin"].AsString());
            Assert.Equal(ResultCode.Ok, (await companions.ExpressAsync(companion.Id, CompanionFaces.Happy, ct: Ct)).Code);
            Assert.Equal("grafite", (await companions.TryGetAsync(companion.Id, Ct))?.Skin);

            // Pelo ExpressAsync, junto com a face.
            var both = await companions.ExpressAsync(companion.Id, CompanionFaces.Auto, skin: CompanionSkins.Verde, ct: Ct);
            Assert.Equal(ResultCode.Ok, both.Code);
            Assert.Equal("verde", both.Data["skin"].AsString());

            // Nome que o jogo não conhece (sem passar pela validação do atalho): INVALID_ARGUMENT, e nada muda.
            await Assert.ThrowsAsync<ModBridgeInvalidArgumentException>(
                () => companions.ExpressAsync(companion.Id, skin: "xadrez", ct: Ct));
            Assert.Equal("verde", (await companions.TryGetAsync(companion.Id, Ct))?.Skin);

            // default volta ao padrão: extra.skin vazio.
            var back = await companions.SetSkinAsync(companion.Id, CompanionSkins.Default, Ct);
            Assert.Equal(ResultCode.Ok, back.Code);
            Assert.Equal("", back.Data["skin"].AsString() ?? "");
            Assert.Equal("", (await companions.TryGetAsync(companion.Id, Ct))?.Skin);

            await Assert.ThrowsAsync<ModBridgeNotFoundException>(() => companions.SetSkinAsync("nao-existe", CompanionSkins.Rosa, Ct));
        }
        finally
        {
            await QuietlyAsync(() => companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    [Fact]
    public async Task AiTools_ObterAndExpressao_ReachTheGame()
    {
        var session = TaskSession;
        var companions = session.Companions;
        var companion = await companions.SpawnAsync(name: "Teste IA Obter", ct: Ct);
        try
        {
            var tools = GameToolset.ForCompanion(session, companion.Id);
            foreach (var name in new[] { "obter", "procurar", "fabricar", "colocar", "cavar_escada", "cavar_tunel", "minerar", "quebrar_bloco", "vir_ate", "expressao", "mudar_cor" })
            {
                Assert.Contains(name, tools.Names);
            }

            // Protocolo 1.8: o host resolve a palavra no vocabulário do jogo e começa o trabalho (o fim chega como evento).
            Assert.Equal(
                "ok: indo obter 2 de carvão (ferramenta, busca, mineração e volta); o andamento e o fim chegam como eventos",
                await tools.InvokeAsync("obter", """{"alvo":"carvão","quantidade":2}""", null, Ct));
            Assert.Equal("ok: parado", await tools.InvokeAsync("parar", "{}", null, Ct));
            Assert.StartsWith(
                "erro: obter é para materiais",
                await tools.InvokeAsync("obter", """{"alvo":"caverna","quantidade":null}""", null, Ct));
            Assert.Equal("ok: expressão happy por 10 s", await tools.InvokeAsync("expressao", """{"face":"feliz"}""", null, Ct));
            Assert.Equal("ok: expressão automática", await tools.InvokeAsync("expressao", """{"face":"auto"}""", null, Ct));

            // mudar_cor: apelido em português vira o nome da paleta e chega ao estado.
            Assert.Equal("ok: agora estou grafite", await tools.InvokeAsync("mudar_cor", """{"cor":"preto"}""", null, Ct));
            Assert.Equal("grafite", (await companions.TryGetAsync(companion.Id, Ct))?.Skin);
            Assert.StartsWith("erro: a cor \"xadrez\" não existe", await tools.InvokeAsync("mudar_cor", """{"cor":"xadrez"}""", null, Ct));
            Assert.Equal("ok: voltei à cor padrão", await tools.InvokeAsync("mudar_cor", """{"cor":"padrão"}""", null, Ct));
            Assert.Equal("", (await companions.TryGetAsync(companion.Id, Ct))?.Skin);
        }
        finally
        {
            await QuietlyAsync(() => companions.StopAsync(companion.Id, CancellationToken.None));
            await QuietlyAsync(() => companions.DespawnAsync(companion.Id, CancellationToken.None));
        }
    }

    // ------------------------------------------------------------------ ajudantes

    private static bool IsFinished(GameEvent e, string action) =>
        e.Is(EventTypes.CompanionActionFinished) && e.GetString("action") == action;

    /// <summary>Limpeza de melhor esforço (a fixture é da classe: o que sobrar não atrapalha, mas evita acúmulo).</summary>
    private static async Task QuietlyAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception)
        {
            // limpeza: ignora (o companheiro pode já não existir)
        }
    }

    /// <summary>Assina os eventos de tarefa de um companheiro e guarda os que chegam, para esperar por eles.</summary>
    private sealed class TaskEvents : IAsyncDisposable
    {
        private readonly ConcurrentQueue<GameEvent> _received = new();
        private readonly CancellationTokenSource _cts;
        private readonly EventSubscription _subscription;
        private readonly Task _reader;

        private TaskEvents(EventSubscription subscription, CancellationTokenSource cts)
        {
            _subscription = subscription;
            _cts = cts;
            _reader = Task.Run(ReadAsync, CancellationToken.None);
        }

        public static async Task<TaskEvents> OpenAsync(BridgeFixture bridge, GameSession session, string companionId)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var subscription = await bridge.Client.Events.OpenAsync(
                new EventFilter
                {
                    Session = session.Id,
                    Types = [EventTypes.CompanionActionFinished, EventTypes.CompanionTaskProgress],
                    EntityIds = [companionId],
                },
                cts.Token);
            var events = new TaskEvents(subscription, cts);
            await Task.Delay(200, Ct); // a assinatura entra em vigor no bridge
            return events;
        }

        /// <summary>O próximo evento (na ordem de chegada) que casa com <paramref name="match"/>; descarta os outros.</summary>
        public async Task<GameEvent> NextAsync(Func<GameEvent, bool> match, string because, TimeSpan? timeout = null)
        {
            var limit = timeout ?? TimeSpan.FromSeconds(20);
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
                            seen.Add($"{e.Type} {e.GetString("action")} {e.GetString("step")}".TrimEnd());
                        }
                    }

                    return found is not null;
                },
                limit,
                Ct);
            Assert.True(ok, $"{because} ({limit.TotalSeconds:0} s sem o evento; descartados: [{string.Join(", ", seen)}])");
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

/// <summary>Uma sessão sem bridge (o construtor da sessão é interno ao SDK): só para erros de argumento.</summary>
file static class OfflineSessions
{
    public static GameSession Create(params string[] capabilities)
    {
        var client = ModBridgeClient.Create(ControlAddress.Pipe("mb-tests-sem-bridge-" + Guid.NewGuid().ToString("N")));
        var info = new SessionInfo { Id = "offline-1", Game = "teste", GameVersion = "1.0" };
        var caps = new CapabilitySet(capabilities.Select(c => new Capability { Name = c, Version = 1 }));
        var ctor = typeof(GameSession).GetConstructor(
                       BindingFlags.Instance | BindingFlags.NonPublic,
                       binder: null,
                       [typeof(ModBridgeClient), typeof(SessionInfo), typeof(CapabilitySet)],
                       modifiers: null)
                   ?? throw new InvalidOperationException("GameSession mudou: o construtor interno (client, info, capabilities) não existe mais.");
        return (GameSession)ctor.Invoke([client, info, caps]);
    }
}
