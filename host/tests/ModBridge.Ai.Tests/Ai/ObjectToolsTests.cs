using ModBridge.Sdk;
using Xunit;
using static ModBridge.Ai.Tests.AiLayer.AiTestSupport;
using Value = ModBridge.Protocol.V1.Value;
using Vec3 = ModBridge.Protocol.V1.Vec3;
using WorldObject = ModBridge.Protocol.V1.WorldObject;

namespace ModBridge.Ai.Tests.AiLayer;

/// <summary>
/// Complemento do protocolo 1.9 sem bridge (CONTRACTS §22.9): a ferramenta <c>procurar_objetos</c> só aparece com
/// <c>world.objects</c> (para a companheira e para o jogador), recusa tipo desconhecido sem chamar o jogo e descreve a
/// lista com id, tipo, estação, estado, fechadura e distância.
/// </summary>
public sealed class ObjectToolsTests
{
    [Fact]
    public void ProcurarObjetos_FollowsWorldObjects()
    {
        var with = FakeSession("skyrim-1", CapabilityNames.WorldObjects);
        Assert.Contains("procurar_objetos", GameToolset.ForCompanion(with, "lia-1").Names);
        Assert.Contains("procurar_objetos", GameToolset.ForPlayer(with).Names);

        var without = FakeSession("teste-1", CapabilityNames.CompanionInteract, CapabilityNames.WorldBlocks);
        Assert.DoesNotContain("procurar_objetos", GameToolset.ForCompanion(without, "lia-1").Names);
        Assert.DoesNotContain("procurar_objetos", GameToolset.ForPlayer(without).Names);
    }

    [Fact]
    public async Task UnknownKind_IsAnsweredWithoutCallingTheGame()
    {
        var records = new List<AiToolCallRecord>();
        var tools = GameToolset.ForCompanion(FakeSession("skyrim-1", CapabilityNames.WorldObjects), "lia-1");
        var answer = await tools.InvokeAsync("procurar_objetos", """{"tipo":"castelo"}""", records.Add, Ct);
        Assert.StartsWith("erro: tipo \"castelo\" não existe; use door, container", answer);
        Assert.All(records, r => Assert.NotNull(r.Error));
    }

    [Fact]
    public async Task DryRun_SimulatesProcurarObjetos()
    {
        var records = new List<AiToolCallRecord>();
        var tools = GameToolset.ForCompanion(FakeSession("skyrim-1", CapabilityNames.WorldObjects), "lia-1");
        tools.DryRun = true;
        var answer = await tools.InvokeAsync("procurar_objetos", """{"tipo":"station","raio":20}""", records.Add, Ct);
        Assert.NotNull(answer);
        Assert.Equal(new[] { "procurar_objetos" }, records.Select(r => r.Name));
    }

    [Fact]
    public void DescribeObjects_ListsIdKindStationStateLockAndDistance()
    {
        var forge = new WorldObject
        {
            Id = "0x000A1B2C",
            Kind = ObjectKinds.Station,
            Name = "Forja",
            DistanceM = 4.2,
            Position = new Vec3(10, 20, 3),
        };
        forge.Extra["station"] = Value.From("forge");
        var chest = new WorldObject
        {
            Id = "0x00012345",
            Kind = ObjectKinds.Container,
            Name = "Baú",
            State = "closed",
            Locked = true,
            LockLevel = "adept",
            DistanceM = 7,
        };

        var text = GameToolset.DescribeObjects([forge, chest], truncated: true, kind: null, radius: 16);
        var lines = text.Split('\n');
        Assert.Equal("2 objeto(s) a até 16 m (há mais; diminua o raio ou filtre pelo tipo):", lines[0]);
        Assert.StartsWith("- 0x000A1B2C | station (forge) | Forja | 4.2 m | ", lines[1]);
        Assert.Equal("- 0x00012345 | container | Baú | closed | trancado (adept) | 7 m", lines[2]);

        Assert.Equal("nenhum station por perto", GameToolset.DescribeObjects([], false, ObjectKinds.Station, 0));
    }
}
