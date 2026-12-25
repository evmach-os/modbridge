using ModBridge.Sdk;
using Xunit;
using EntityRef = ModBridge.Protocol.V1.EntityRef;
using EntityState = ModBridge.Protocol.V1.EntityState;
using Event = ModBridge.Protocol.V1.Event;
using Value = ModBridge.Protocol.V1.Value;
using Vec3 = ModBridge.Protocol.V1.Vec3;

namespace ModBridge.Ai.Tests.AiLayer;

/// <summary>Protocolo 1.7: frases curtas da memória para o piloto automático do jogador.</summary>
public sealed class EventMemoryPlayerTasksTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static GameEvent Ev(string type, IReadOnlyDictionary<string, object?> data)
    {
        var raw = new Event
        {
            Type = type,
            Session = "teste-1",
            TimestampMs = Start.ToUnixTimeMilliseconds(),
            Source = new EntityRef { Id = "p1" },
        };
        foreach (var kv in data)
        {
            raw.Data[kv.Key] = Value.From(kv.Value);
        }

        return new GameEvent(raw);
    }

    private static string Describe(params GameEvent[] events)
    {
        var memory = new EventMemory(50, new ManualTime(Start));
        memory.Record(new GameEvent(new Event
        {
            Type = EventTypes.EntitySpawned,
            Session = "teste-1",
            TimestampMs = Start.ToUnixTimeMilliseconds(),
            Source = new EntityRef { Id = "p1" },
            Entity = new EntityState { Ref = new EntityRef { Id = "p1" }, Type = "minecraft:player", Name = "Steve" },
        }));
        foreach (var e in events)
        {
            memory.Record(e);
        }

        return memory.Recent(TimeSpan.FromSeconds(30))[0].Text;
    }

    [Fact]
    public void Progress_IsShort_WithActionAndPercent()
    {
        var text = Describe(Ev(EventTypes.PlayerTaskProgress, new Dictionary<string, object?>
        {
            ["action"] = "walk", ["step"] = "ponto", ["detail"] = "2/5", ["progress"] = 0.4,
        }));
        Assert.Equal("Steve (andar): 2/5 (40%)", text);
    }

    [Fact]
    public void Finished_DescribesEachAction()
    {
        Assert.Equal(
            "Steve chegou em (1, 64, 2) (andar)",
            Describe(Ev(EventTypes.PlayerTaskFinished, new Dictionary<string, object?>
            {
                ["action"] = "walk", ["success"] = true, ["position"] = new Vec3(1, 64, 2),
            })).Replace(".0", ""));
        Assert.Equal(
            "Steve quebrou minecraft:iron_ore e pegou minecraft:raw_iron x1",
            Describe(Ev(EventTypes.PlayerTaskFinished, new Dictionary<string, object?>
            {
                ["action"] = "mine_block", ["success"] = true, ["block"] = "minecraft:iron_ore",
                ["drop"] = "minecraft:raw_iron x1", ["collected"] = true,
            })));
        Assert.Equal(
            "Steve coletou minecraft:cobblestone x2",
            Describe(Ev(EventTypes.PlayerTaskFinished, new Dictionary<string, object?>
            {
                ["action"] = "collect", ["success"] = true, ["items"] = new[] { "minecraft:cobblestone x2" },
            })));
        Assert.Equal(
            "Steve comeu minecraft:bread (fome 20)",
            Describe(Ev(EventTypes.PlayerTaskFinished, new Dictionary<string, object?>
            {
                ["action"] = "eat", ["success"] = true, ["item"] = "minecraft:bread", ["food"] = 20.0,
            })));
    }

    [Fact]
    public void Failure_SaysWhyInPortuguese()
    {
        Assert.Equal(
            "Steve não conseguiu minerar: falta stone_pickaxe",
            Describe(Ev(EventTypes.PlayerTaskFinished, new Dictionary<string, object?>
            {
                ["action"] = "mine_block", ["success"] = false, ["reason"] = "missing_tool", ["needed"] = "stone_pickaxe",
            })));
        Assert.Equal(
            "Steve não conseguiu andar: ficou preso",
            Describe(Ev(EventTypes.PlayerTaskFinished, new Dictionary<string, object?>
            {
                ["action"] = "walk", ["success"] = false, ["reason"] = "stuck",
            })));
        Assert.Equal(
            "Steve não conseguiu comer: sem fome",
            Describe(Ev(EventTypes.PlayerTaskFinished, new Dictionary<string, object?>
            {
                ["action"] = "eat", ["success"] = false, ["reason"] = "not_hungry",
            })));
        Assert.Equal(
            "Steve não conseguiu coletar: algo_novo",
            Describe(Ev(EventTypes.PlayerTaskFinished, new Dictionary<string, object?>
            {
                ["action"] = "collect", ["success"] = false, ["reason"] = "algo_novo",
            })));
    }
}
