using System.Reflection;
using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Sdk;
using Xunit;
using SessionInfo = ModBridge.Protocol.V1.SessionInfo;

namespace ModBridge.IntegrationTests;

/// <summary>Contexto do jogo (<see cref="GameContextBuilder"/>) contra o bridge real com o adaptador mock.</summary>
[Collection(BridgeCollection.Name)]
public sealed class GameContextTests
{
    private readonly BridgeFixture _bridge;

    public GameContextTests(BridgeFixture bridge)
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
    public async Task Default_HasSessionPlayerWorldNearbyEventsAndNotes()
    {
        var memory = new EventMemory();
        memory.Note("O jogador pediu madeira.");

        var text = await GameContextBuilder.BuildAsync(Bridge.Session, memory, GameContext.Default, new GameContextOptions(), Ct);

        var lines = text.Split('\n');
        Assert.Equal("Jogo: mock mock-1.0", lines[0]);
        Assert.StartsWith("Jogador: MockPlayer #mock-player em (", lines[1]);
        Assert.Matches(@"^Mundo: \d\d:\d\d", lines[2]);
        Assert.StartsWith("Por perto (24 m): ", lines[3]);
        Assert.StartsWith("Últimos 30 s: ", lines[4]);
        Assert.Equal("Notas: O jogador pediu madeira.", lines[^1]);
        Assert.DoesNotContain("Companheiros", text);
        Assert.DoesNotContain("mock-player a ", text);
    }

    [Fact]
    public async Task All_IncludesCompanionsAndPerception()
    {
        var session = Bridge.Session;
        var companion = await session.Companions.SpawnAsync(name: "Lia Contexto", ct: Ct);
        try
        {
            var text = await GameContextBuilder.BuildAsync(session, new EventMemory(), GameContext.All, new GameContextOptions(), Ct);

            Assert.Contains("Companheiros: \"Lia Contexto\" #" + companion.Id, text);
            Assert.Contains("Percepção: ", text);
        }
        finally
        {
            await session.Companions.DespawnAsync(companion.Id, CancellationToken.None);
        }
    }

    [Fact]
    public async Task Observer_IsAnNpc_PerceptionAndNearbyAreFromIt()
    {
        var session = Bridge.Session;
        var npc = (await session.Npcs.ListAsync(ct: Ct))[0];

        var text = await GameContextBuilder.BuildAsync(
            session,
            new EventMemory(),
            GameContext.Nearby | GameContext.Perception,
            new GameContextOptions { ObserverId = npc.Id, NearbyRadius = 500 },
            Ct);

        Assert.Contains("Percepção de ", text);
        Assert.DoesNotContain("#" + npc.Id + " ", text.Split('\n')[0]);
        Assert.Contains("#mock-player", text);
    }

    [Fact]
    public async Task Json_IsValidJsonWithTheSections()
    {
        var memory = new EventMemory();
        memory.Note("Nota.");

        var json = await GameContextBuilder.BuildAsync(
            Bridge.Session, memory, GameContext.Default, new GameContextOptions { Json = true }, Ct);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("mock mock-1.0", root.GetProperty("jogo").GetString());
        Assert.Equal("MockPlayer", root.GetProperty("jogador").GetProperty("nome").GetString());
        Assert.Equal(3, root.GetProperty("jogador").GetProperty("posicao").GetArrayLength());
        Assert.Equal(JsonValueKind.Array, root.GetProperty("porPerto").ValueKind);
        Assert.Equal("Nota.", root.GetProperty("notas")[0].GetString());
    }

    [Fact]
    public async Task MaxTokens_CutsSections_ButNotesLeaveLast()
    {
        var memory = new EventMemory();
        memory.Note("Madeira.");

        var text = await GameContextBuilder.BuildAsync(
            Bridge.Session, memory, GameContext.All, new GameContextOptions { MaxTokens = 15 }, Ct);

        Assert.True(text.Length <= 60, $"deveria caber em ~15 tokens (60 caracteres): {text}");
        Assert.EndsWith("Notas: Madeira.", text);
        Assert.DoesNotContain("Por perto", text);
        Assert.DoesNotContain("Percepção", text);
    }

    [Fact]
    public async Task MissingCapabilities_SectionsAreLeftOut()
    {
        var session = RestrictedSessions.Without(Bridge.Session, CapabilityNames.WorldQuery, CapabilityNames.NpcQuery, CapabilityNames.PlayerQuery);

        var text = await GameContextBuilder.BuildAsync(session, new EventMemory(), GameContext.Default, new GameContextOptions(), Ct);

        Assert.StartsWith("Jogo: mock mock-1.0", text);
        Assert.DoesNotContain("Mundo:", text);
        Assert.DoesNotContain("Jogador:", text);
        Assert.DoesNotContain("Por perto", text);
        Assert.Contains("Últimos 30 s: nada", text);
    }

    [Fact]
    public async Task AiRequest_Preview_UsesTheRealContext()
    {
        var env = new AiEnvironment(Bridge.Client, Bridge.Session, AiSettings.Default);

        var preview = await env.For().Prompt("Onde estou?").WithContext(GameContext.Player | GameContext.World).PreviewAsync(Ct);

        Assert.Contains("[Contexto do jogo]\nJogador: MockPlayer", preview);
        Assert.Contains("\nMundo: ", preview);
        Assert.EndsWith("[Pedido]\nOnde estou?", preview);
    }
}

/// <summary>Uma cópia da sessão do mock sem algumas capacidades (o construtor da sessão é interno ao SDK).</summary>
file static class RestrictedSessions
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
