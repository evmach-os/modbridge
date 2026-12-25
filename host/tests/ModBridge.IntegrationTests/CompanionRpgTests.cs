using System.Collections.Concurrent;
using ModBridge.Ai;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Protocolo 1.9 (CONTRACTS §22) sem bridge: a versão, os nomes e o mapa ação → capacidade do SDK.</summary>
public sealed class CompanionRpgUnitTests
{
    [Fact]
    public void ProtocolInfo_IsProtocol19()
    {
        Assert.Equal(1u, ProtocolInfo.Major);
        Assert.True(ProtocolInfo.Minor >= 9);
    }

    [Fact]
    public void Names_KnowTheRpgCapabilitiesAndEvents()
    {
        foreach (var name in new[]
                 {
                     CapabilityNames.CompanionInteract, CapabilityNames.CompanionAbilities, CapabilityNames.CompanionAppearance,
                     CapabilityNames.EventsDialogue, CapabilityNames.EventsQuest, CapabilityNames.EventsLocation,
                 })
        {
            Assert.Contains(name, CapabilityNames.Game);
        }

        Assert.Equal("companion.control_released", EventTypes.CompanionControlReleased);
        Assert.Equal("dialogue.line", EventTypes.DialogueLine);
        Assert.Equal("quest.updated", EventTypes.QuestUpdated);
        Assert.Equal("location.changed", EventTypes.LocationChanged);
    }

    [Fact]
    public void CapabilityFor_MapsTheNewActions()
    {
        static ControlCompanionRequest R(Action<ControlCompanionRequest> set)
        {
            var r = new ControlCompanionRequest();
            set(r);
            return r;
        }

        Assert.Equal(CapabilityNames.CompanionControl, CompanionApi.CapabilityFor(R(r => r.Wait = new CompanionWait())));
        Assert.Equal(CapabilityNames.CompanionInteract, CompanionApi.CapabilityFor(R(r => r.Interact = new CompanionInteract())));
        Assert.Equal(CapabilityNames.CompanionAbilities, CompanionApi.CapabilityFor(R(r => r.UseAbility = new CompanionUseAbility())));
        Assert.Equal(CapabilityNames.CompanionAppearance, CompanionApi.CapabilityFor(R(r => r.Appearance = new CompanionAppearance())));
        Assert.Equal(
            CapabilityNames.PlayerAutopilot,
            PlayerApi.CapabilityFor(new PlayerTaskRequest { Activate = new PlayerActivate() }));
    }
}

/// <summary>
/// Protocolo 1.9 contra o bridge real com o mock (sessão <c>mock-1</c>): <c>wait</c>, <c>interact</c>,
/// <c>use_ability</c>, <c>appearance</c>, o <c>activate</c> do jogador, a regra de controle (<c>/mb dialogue</c>),
/// a queda (<c>/mb downed</c>), missão e lugar, e as ferramentas de IA chegando ao jogo.
/// </summary>
[Collection(BridgeCollection.Name)]
public sealed class CompanionRpgTests
{
    private readonly BridgeFixture _bridge;

    public CompanionRpgTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    private BridgeFixture Bridge
    {
        get
        {
            _bridge.SkipIfUnavailable();
            Assert.SkipUnless(
                _bridge.Session.Capabilities.HasAll(
                    CapabilityNames.CompanionInteract,
                    CapabilityNames.CompanionAbilities,
                    CapabilityNames.CompanionAppearance),
                "o mock não declara as capacidades do protocolo 1.9 (bridge antigo?).");
            return _bridge;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Capabilities_CarryTheLists()
    {
        var caps = Bridge.Session.Capabilities;
        Assert.Equal(
            new[] { "heal", "flames", CommonAbilities.Unlock, CommonAbilities.LightTorch },
            caps.GetParam(CapabilityNames.CompanionAbilities, "list")?.AsStringList());
        Assert.Equal(new[] { "default", "red", "blue" }, caps.GetParam(CapabilityNames.CompanionAppearance, "avatars")?.AsStringList());
        Assert.True(caps.HasAll(CapabilityNames.EventsDialogue, CapabilityNames.EventsQuest, CapabilityNames.EventsLocation));
    }

    [Fact]
    public async Task WaitInteractAbilityAndAppearance_ReachTheGame()
    {
        var session = Bridge.Session;
        var companions = session.Companions;
        var companion = await companions.SpawnAsync(name: "Teste RPG", ct: Ct);
        await using var events = await Events.OpenAsync(_bridge, session, [EventTypes.CompanionActionFinished]);
        try
        {
            var reply = await companions.WaitAsync(companion.Id, sandbox: true, radiusM: 4, ct: Ct);
            Assert.Equal("sandbox", reply.Data["mode"].AsString());
            Assert.Throws<ArgumentException>(() => { _ = companions.WaitAsync(companion.Id, radiusM: -1, ct: Ct); });

            reply = await companions.InteractAsync(companion.Id, "mock:chest", ct: Ct);
            Assert.True(reply.Data["accepted"].AsBool());
            // Só os desta companheira: o fim de uma ação de outro teste ainda pode chegar aqui.
            var fin = await events.NextAsync(e => e.SourceId == companion.Id && e.GetString("action") == "interact", "fim do interact");
            Assert.True(fin.GetBool("success"), fin.ToString());
            Assert.Equal("container", fin.GetString("kind"));
            Assert.Contains(fin.GetString("state"), new[] { "open", "closed" });

            await companions.InteractAsync(companion.Id, "mock:nada", ct: Ct);
            fin = await events.NextAsync(e => e.GetString("action") == "interact", "interact sem alvo");
            Assert.False(fin.GetBool("success"));
            Assert.Equal("not_found", fin.GetString("reason"));

            await companions.UseAbilityAsync(companion.Id, "heal", ct: Ct);
            fin = await events.NextAsync(e => e.GetString("action") == "use_ability", "fim do use_ability");
            Assert.True(fin.GetBool("success"), fin.ToString());
            Assert.Equal("heal", fin.GetString("ability"));

            await companions.UseAbilityAsync(companion.Id, "raio", ct: Ct);
            fin = await events.NextAsync(e => e.GetString("action") == "use_ability", "habilidade desconhecida");
            Assert.Equal("unknown_ability", fin.GetString("reason"));

            reply = await companions.SetAppearanceAsync(companion.Id, "red", Ct);
            Assert.Equal("red", reply.Data["avatar"].AsString());
            var listed = await companions.TryGetAsync(companion.Id, Ct);
            Assert.Equal("red", listed?.Extra["avatar"].AsString());
            var ex = await Assert.ThrowsAsync<ModBridgeInvalidArgumentException>(
                () => companions.SetAppearanceAsync(companion.Id, "dourado", Ct));
            Assert.Contains("unknown_avatar", ex.Message);
        }
        finally
        {
            await companions.DespawnAsync(companion.Id, CancellationToken.None);
        }
    }

    [Fact]
    public async Task ControlRule_DialogueHoldsTheCompanion_ThenGivesHerBack()
    {
        var session = Bridge.Session;
        var companions = session.Companions;
        var companion = await companions.SpawnAsync(name: "Teste Controle", ct: Ct);
        await using var events = await Events.OpenAsync(
            _bridge,
            session,
            [EventTypes.DialogueLine, EventTypes.CompanionControlReleased, EventTypes.CompanionControlRestored,
             EventTypes.CompanionDowned, EventTypes.CompanionRecovered]);
        try
        {
            await session.Player.ChatAsync("/mb dialogue Que dia bonito", ct: Ct);
            var line = await events.NextAsync(e => e.Type == EventTypes.DialogueLine, "dialogue.line");
            Assert.Equal("Que dia bonito", line.GetString("text"));
            var released = await events.NextAsync(
                e => e.Type == EventTypes.CompanionControlReleased && e.SourceId == companion.Id,
                "control_released");
            Assert.Equal("dialogue", released.GetString("cause"));

            var ex = await Assert.ThrowsAsync<ModBridgeUnavailableException>(() => companions.StopAsync(companion.Id, Ct));
            Assert.Contains("dialogue", ex.Message);
            Assert.Equal("game", (await companions.TryGetAsync(companion.Id, Ct))?.Extra["control"].AsString());

            var restored = await events.NextAsync(
                e => e.Type == EventTypes.CompanionControlRestored && e.SourceId == companion.Id,
                "control_restored");
            Assert.Equal("dialogue", restored.GetString("cause"));
            await companions.StopAsync(companion.Id, Ct); // de volta ao host

            await session.Player.ChatAsync("/mb downed", ct: Ct);
            var downed = await events.NextAsync(e => e.Type == EventTypes.CompanionDowned && e.SourceId == companion.Id, "downed");
            Assert.Equal("damage", downed.GetString("cause"));
            await events.NextAsync(e => e.Type == EventTypes.CompanionRecovered && e.SourceId == companion.Id, "recovered");
        }
        finally
        {
            await TryDespawnAfterControlAsync(companions, companion.Id);
        }
    }

    [Fact]
    public async Task QuestAndLocation_ArriveAsEvents()
    {
        var session = Bridge.Session;
        await using var events = await Events.OpenAsync(_bridge, session, [EventTypes.QuestUpdated, EventTypes.LocationChanged]);

        await session.Player.ChatAsync("/mb quest mock:q 10", ct: Ct);
        var quest = await events.NextAsync(e => e.Type == EventTypes.QuestUpdated, "quest.updated");
        Assert.Equal("mock:q", quest.GetString("quest"));
        Assert.Equal("objective", quest.GetString("state"));

        await session.Player.ChatAsync("/mb location mock:inn interior", ct: Ct);
        var place = await events.NextAsync(e => e.Type == EventTypes.LocationChanged, "location.changed");
        Assert.Equal("mock:inn", place.GetString("location"));
        Assert.Equal("interior", place.GetString("kind"));
    }

    [Fact]
    public async Task PlayerActivate_TogglesTheChest_AndTooFarFails()
    {
        var session = Bridge.Session;
        Assert.SkipUnless(session.Capabilities.Has(CapabilityNames.PlayerTeleport), "sem player.teleport no mock.");
        await using var events = await Events.OpenAsync(_bridge, session, [EventTypes.PlayerTaskFinished]);
        var start = (await session.Player.GetLocalAsync(Ct)).Position;
        try
        {
            await ActivateRoundAsync(session, events);
        }
        finally
        {
            await session.Player.TeleportAsync(start, ct: CancellationToken.None); // os outros testes contam com o jogador no lugar
        }
    }

    private static async Task ActivateRoundAsync(GameSession session, Events events)
    {
        await session.Player.TeleportAsync(new Vec3(1, 64, -1), ct: Ct);
        var reply = await session.Player.ActivateAsync("mock:chest", ct: Ct);
        Assert.True(reply.Data["accepted"].AsBool());
        var first = await events.NextAsync(e => e.GetString("action") == "activate", "activate");
        Assert.True(first.GetBool("success"), first.ToString());
        Assert.Equal("mock:chest", first.GetString("target"));

        // De novo: o estado inverte.
        await session.Player.ActivateAsync(position: new Vec3(2, 64, -3), ct: Ct);
        var second = await events.NextAsync(e => e.GetString("action") == "activate", "activate de novo");
        Assert.NotEqual(first.GetString("state"), second.GetString("state"));

        // A porta fica a mais de 4,5 m: too_far (o jogador não anda sozinho).
        await session.Player.TeleportAsync(new Vec3(20, 64, 20), ct: Ct);
        await session.Player.ActivateAsync("mock:door", ct: Ct);
        var far = await events.NextAsync(e => e.GetString("action") == "activate", "activate longe");
        Assert.False(far.GetBool("success"));
        Assert.Equal("too_far", far.GetString("reason"));
    }

    [Fact]
    public async Task AiTools_ReachTheGame()
    {
        var session = Bridge.Session;
        var companion = await session.Companions.SpawnAsync(name: "Teste Ferramentas RPG", ct: Ct);
        try
        {
            var tools = GameToolset.ForCompanion(session, companion.Id);
            foreach (var name in new[] { "esperar", "interagir", "usar_habilidade", "mudar_aparencia" })
            {
                Assert.Contains(name, tools.Names);
            }

            Assert.StartsWith("ok: esperando", await tools.InvokeAsync("esperar", "{}", null, Ct));
            Assert.StartsWith("ok: usando heal", await tools.InvokeAsync("usar_habilidade", """{"habilidade":"HEAL"}""", null, Ct));
            Assert.Equal("ok: aparência blue", await tools.InvokeAsync("mudar_aparencia", """{"aparencia":"blue"}""", null, Ct));
            Assert.StartsWith("ok: indo usar mock:door", await tools.InvokeAsync("interagir", """{"entityId":"Porta #mock:door"}""", null, Ct));
            Assert.StartsWith("erro: a aparência", await tools.InvokeAsync("mudar_aparencia", """{"aparencia":"dourado"}""", null, Ct));
            Assert.Contains("ativar", GameToolset.ForPlayer(session).Names);
        }
        finally
        {
            await session.Companions.DespawnAsync(companion.Id, CancellationToken.None);
        }
    }

    /// <summary>Remove a companheira; se o jogo ainda a segura (regra de controle), espera um pouco e tenta de novo.</summary>
    private static async Task TryDespawnAfterControlAsync(CompanionApi companions, string id)
    {
        for (var i = 0; i < 10; i++)
        {
            try
            {
                await companions.DespawnAsync(id, CancellationToken.None);
                return;
            }
            catch (ModBridgeUnavailableException)
            {
                await Task.Delay(300, CancellationToken.None);
            }
            catch (Exception)
            {
                return; // limpeza: ignora
            }
        }
    }

    /// <summary>Assina eventos da sessão e guarda os que chegam, para esperar por eles.</summary>
    private sealed class Events : IAsyncDisposable
    {
        private readonly ConcurrentQueue<GameEvent> _received = new();
        private readonly CancellationTokenSource _cts;
        private readonly EventSubscription _subscription;
        private readonly Task _reader;

        private Events(EventSubscription subscription, CancellationTokenSource cts)
        {
            _subscription = subscription;
            _cts = cts;
            _reader = Task.Run(ReadAsync, CancellationToken.None);
        }

        public static async Task<Events> OpenAsync(BridgeFixture bridge, GameSession session, List<string> types)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var subscription = await bridge.Client.Events.OpenAsync(new EventFilter { Session = session.Id, Types = types }, cts.Token);
            var events = new Events(subscription, cts);
            await Task.Delay(200, Ct); // a assinatura entra em vigor no bridge
            return events;
        }

        /// <summary>O próximo evento (na ordem de chegada) que casa com <paramref name="match"/>; descarta os outros.</summary>
        public async Task<GameEvent> NextAsync(Func<GameEvent, bool> match, string because)
        {
            var limit = TimeSpan.FromSeconds(15);
            GameEvent? found = null;
            var ok = await TestUtil.PollAsync(
                () =>
                {
                    while (found is null && _received.TryDequeue(out var e))
                    {
                        if (match(e))
                        {
                            found = e;
                        }
                    }

                    return found is not null;
                },
                limit,
                Ct);
            Assert.True(ok, $"{because}: {limit.TotalSeconds:0} s sem o evento");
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
