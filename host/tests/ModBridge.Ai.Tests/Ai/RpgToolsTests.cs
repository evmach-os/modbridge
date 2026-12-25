using System.Text.Json;
using ModBridge.Sdk;
using Xunit;
using static ModBridge.Ai.Tests.AiLayer.AiTestSupport;
using Capability = ModBridge.Protocol.V1.Capability;
using Value = ModBridge.Protocol.V1.Value;

namespace ModBridge.Ai.Tests.AiLayer;

/// <summary>
/// Protocolo 1.9 sem bridge (CONTRACTS §22.6): as ferramentas <c>esperar</c>, <c>interagir</c>,
/// <c>usar_habilidade</c>, <c>mudar_aparencia</c> (companheira) e <c>ativar</c> (jogador) — cada uma só com a sua
/// capacidade, o <c>enum</c> vindo dos <c>params</c> e a validação antes de chamar o jogo.
/// </summary>
public sealed class RpgToolsTests
{
    private const string CompanionId = "lia-1";

    private static Capability Cap(string name, string? param = null, params string[] list)
    {
        var cap = new Capability { Name = name, Version = 1 };
        if (param is not null)
        {
            cap.Params[param] = Value.From(list);
        }

        return cap;
    }

    private static GameSession RpgSession() => FakeSession(
        "skyrim-1",
        [
            Cap(CapabilityNames.CompanionControl),
            Cap(CapabilityNames.CompanionInteract),
            Cap(CapabilityNames.CompanionAbilities, "list", "heal", "flames"),
            Cap(CapabilityNames.CompanionAppearance, "avatars", "default", "red", "blue"),
            Cap(CapabilityNames.PlayerAutopilot),
        ]);

    [Fact]
    public void ForCompanion_RpgTools_FollowTheirCapabilities()
    {
        var all = GameToolset.ForCompanion(RpgSession(), CompanionId);
        foreach (var name in new[] { "esperar", "interagir", "usar_habilidade", "mudar_aparencia" })
        {
            Assert.Contains(name, all.Names);
        }

        Assert.DoesNotContain("ativar", all.Names); // ativar é do jogador
        Assert.Equal(all.Names, all.ToToolbox().Names);

        // Só companion.control: esperar entra; as outras três não.
        var control = GameToolset.ForCompanion(FakeSession("teste-1", CapabilityNames.CompanionControl), CompanionId);
        Assert.Contains("esperar", control.Names);
        Assert.DoesNotContain("interagir", control.Names);
        Assert.DoesNotContain("usar_habilidade", control.Names);
        Assert.DoesNotContain("mudar_aparencia", control.Names);

        // Cada uma com a sua capacidade.
        Assert.Equal(
            new[] { "interagir", "ver_arredores" },
            GameToolset.ForCompanion(FakeSession("teste-1", CapabilityNames.CompanionInteract), CompanionId).Names);
        Assert.Equal(
            new[] { "usar_habilidade", "ver_arredores" },
            GameToolset.ForCompanion(FakeSession("teste-1", CapabilityNames.CompanionAbilities), CompanionId).Names);
        Assert.Equal(
            new[] { "mudar_aparencia", "ver_arredores" },
            GameToolset.ForCompanion(FakeSession("teste-1", CapabilityNames.CompanionAppearance), CompanionId).Names);
    }

    [Fact]
    public void ForPlayer_Activate_NeedsAutopilot()
    {
        Assert.Contains("ativar", GameToolset.ForPlayer(RpgSession()).Names);
        Assert.DoesNotContain(
            "ativar",
            GameToolset.ForPlayer(FakeSession("teste-1", CapabilityNames.PlayerMovement, CapabilityNames.PlayerTasks)).Names);
    }

    [Fact]
    public void Schemas_CarryTheDeclaredLists()
    {
        var toolbox = GameToolset.ForCompanion(RpgSession(), CompanionId);

        Assert.Equal(new[] { "heal", "flames" }, EnumOf(toolbox, "usar_habilidade", "habilidade"));
        Assert.Equal(new[] { "default", "red", "blue" }, EnumOf(toolbox, "mudar_aparencia", "aparencia"));

        // Sem params: texto livre (sem enum).
        var bare = GameToolset.ForCompanion(FakeSession("teste-1", CapabilityNames.CompanionAbilities), CompanionId);
        Assert.Null(EnumOf(bare, "usar_habilidade", "habilidade"));
    }

    [Fact]
    public async Task DryRun_SimulatesEveryRpgTool()
    {
        var records = new List<AiToolCallRecord>();
        var tools = GameToolset.ForCompanion(RpgSession(), CompanionId);
        tools.DryRun = true;
        var player = GameToolset.ForPlayer(RpgSession());
        player.DryRun = true;

        Assert.StartsWith("simulado: esperar", await tools.InvokeAsync("esperar", """{"passear":true}""", records.Add, Ct));
        Assert.StartsWith("simulado: interagir", await tools.InvokeAsync("interagir", """{"entityId":"Baú #mock:chest"}""", records.Add, Ct));
        Assert.StartsWith("simulado: usar_habilidade", await tools.InvokeAsync("usar_habilidade", """{"habilidade":"heal"}""", records.Add, Ct));
        Assert.StartsWith("simulado: mudar_aparencia", await tools.InvokeAsync("mudar_aparencia", """{"aparencia":"red"}""", records.Add, Ct));
        Assert.StartsWith("simulado: ativar", await player.InvokeAsync("ativar", """{"x":2,"y":64,"z":-3}""", records.Add, Ct));

        Assert.Equal(new[] { "esperar", "interagir", "usar_habilidade", "mudar_aparencia", "ativar" }, records.Select(r => r.Name));
        Assert.Contains("\"entityId\":\"mock:chest\"", records[1].ArgumentsJson); // o "Nome #id" vira só o id
        Assert.All(records, r => Assert.False(r.Executed));
    }

    [Fact]
    public async Task UnknownNames_AreAnsweredWithoutCallingTheGame()
    {
        var records = new List<AiToolCallRecord>();
        var tools = GameToolset.ForCompanion(RpgSession(), CompanionId);

        var badAbility = await tools.InvokeAsync("usar_habilidade", """{"habilidade":"raio"}""", records.Add, Ct);
        var noAbility = await tools.InvokeAsync("usar_habilidade", """{"habilidade":" "}""", records.Add, Ct);
        var badAvatar = await tools.InvokeAsync("mudar_aparencia", """{"aparencia":"dourado"}""", records.Add, Ct);
        var noAvatar = await tools.InvokeAsync("mudar_aparencia", "{}", records.Add, Ct);

        Assert.Equal("erro: a habilidade \"raio\" não existe; use heal, flames", badAbility);
        Assert.Equal("erro: informe habilidade (heal, flames)", noAbility);
        Assert.Equal("erro: a aparência \"dourado\" não existe; use default, red, blue", badAvatar);
        Assert.StartsWith("erro: ", noAvatar);
        Assert.All(records, r => Assert.NotNull(r.Error));
    }

    [Fact]
    public void MatchChoice_IgnoresCase()
    {
        IReadOnlyList<string> list = ["heal", "Flames"];
        Assert.Equal("heal", GameToolset.MatchChoice(list, " HEAL "));
        Assert.Equal("Flames", GameToolset.MatchChoice(list, "flames"));
        Assert.Null(GameToolset.MatchChoice(list, "frost"));
    }

    private static string[]? EnumOf(GameToolset tools, string tool, string field)
    {
        var schema = tools.SchemaOf(tool) ?? throw new InvalidOperationException($"{tool} indisponível");
        using var doc = JsonDocument.Parse(schema);
        var prop = doc.RootElement.GetProperty("properties").GetProperty(field);
        return prop.TryGetProperty("enum", out var values) ? values.EnumerateArray().Select(v => v.GetString()!).ToArray() : null;
    }
}
