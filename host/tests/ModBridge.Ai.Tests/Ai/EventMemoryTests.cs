using ModBridge.Sdk;
using Xunit;
using EntityRef = ModBridge.Protocol.V1.EntityRef;
using EntityState = ModBridge.Protocol.V1.EntityState;
using Event = ModBridge.Protocol.V1.Event;
using Value = ModBridge.Protocol.V1.Value;

namespace ModBridge.Ai.Tests.AiLayer;

/// <summary>Memória de eventos: textos por tipo, janela, notas e filtro.</summary>
public sealed class EventMemoryTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    private static GameEvent Ev(
        string type,
        DateTimeOffset at,
        string? source = null,
        string? target = null,
        IReadOnlyDictionary<string, object?>? data = null,
        EntityState? entity = null)
    {
        var raw = new Event { Type = type, Session = "teste-1", TimestampMs = at.ToUnixTimeMilliseconds() };
        if (source is not null)
        {
            raw.Source = new EntityRef { Id = source };
        }

        if (target is not null)
        {
            raw.Target = new EntityRef { Id = target };
        }

        foreach (var kv in data ?? new Dictionary<string, object?>())
        {
            raw.Data[kv.Key] = Value.From(kv.Value);
        }

        if (entity is not null)
        {
            raw.Entity = entity;
        }

        return new GameEvent(raw);
    }

    private static EntityState Entity(string id, string type, string name = "") =>
        new() { Ref = new EntityRef { Id = id }, Type = type, Name = name };

    [Fact]
    public void Chat_UsesTheLearnedName()
    {
        var time = new ManualTime(Start);
        var memory = new EventMemory(50, time);

        memory.Record(Ev(EventTypes.EntitySpawned, Start, "p1", entity: Entity("p1", "minecraft:player", "Alice")));
        memory.Record(Ev(EventTypes.PlayerChat, Start, "p1", data: new Dictionary<string, object?> { ["message"] = "vamos minerar" }));

        var recent = memory.Recent(TimeSpan.FromSeconds(30));
        Assert.Equal("Alice no chat: \"vamos minerar\"", recent[0].Text);
        Assert.Equal("Alice apareceu", recent[1].Text);
        Assert.Equal("p1", recent[0].SourceId);
    }

    [Fact]
    public void Damage_Death_AndTargetTexts()
    {
        var time = new ManualTime(Start);
        var memory = new EventMemory(50, time);
        memory.Record(Ev(EventTypes.EntitySpawned, Start, "z1", entity: Entity("z1", "minecraft:zombie")));

        memory.Record(Ev(EventTypes.EntityDamaged, Start, "z1", "p1", new Dictionary<string, object?> { ["amount"] = 4.0, ["cause"] = "player" }));
        memory.Record(Ev(EventTypes.EntityDied, Start, "z1"));
        memory.Record(Ev(EventTypes.EntityTargetChanged, Start, "z1"));

        var texts = memory.Recent(TimeSpan.FromSeconds(30)).Select(e => e.Text).ToList();
        Assert.Contains("zombie levou 4 de dano de p1 (player)", texts);
        Assert.Contains("zombie morreu", texts);
        Assert.Contains("zombie ficou sem alvo", texts);
    }

    [Fact]
    public void EntityUpdated_IsIgnored_ButTeachesTheName()
    {
        var memory = new EventMemory(50, new ManualTime(Start));

        memory.Record(Ev(EventTypes.EntityUpdated, Start, "v1", entity: Entity("v1", "minecraft:villager", "Bob")));
        Assert.Empty(memory.Recent(TimeSpan.FromMinutes(1)));

        memory.Record(Ev(EventTypes.EntityRemoved, Start, "v1"));
        Assert.Equal("Bob sumiu", Assert.Single(memory.Recent(TimeSpan.FromMinutes(1))).Text);
    }

    [Fact]
    public void UnknownType_UsesTheGenericText()
    {
        var memory = new EventMemory(50, new ManualTime(Start));

        memory.Record(Ev("custom.thing", Start, "a1", "b2", new Dictionary<string, object?> { ["k"] = 1L }));

        Assert.Equal("custom.thing a1→b2 {k=1}", Assert.Single(memory.Recent(TimeSpan.FromMinutes(1))).Text);
    }

    [Fact]
    public void Sound_Companion_AndMediaTexts()
    {
        var memory = new EventMemory(50, new ManualTime(Start));

        memory.Record(Ev(EventTypes.SoundPlayed, Start, data: new Dictionary<string, object?> { ["sound"] = "entity.zombie.ambient", ["category"] = "hostile" }));
        memory.Record(Ev(EventTypes.CompanionInteract, Start, "p1", "c1", new Dictionary<string, object?> { ["item"] = "pão" }));
        memory.Record(Ev(EventTypes.CompanionActionFinished, Start, "c1", data: new Dictionary<string, object?> { ["action"] = "move_to", ["success"] = false }));
        memory.Record(Ev(MediaEventTypes.Screenshot, Start));

        var texts = memory.Recent(TimeSpan.FromMinutes(1)).Select(e => e.Text).ToList();
        Assert.Contains("som entity.zombie.ambient (hostile)", texts);
        Assert.Contains("p1 interagiu com c1 segurando pão", texts);
        Assert.Contains("c1 terminou move_to (falhou)", texts);
        Assert.Contains("print salvo", texts);
    }

    [Fact]
    public void CompanionItemReceived_AndMineResults_Protocol14()
    {
        var memory = new EventMemory(50, new ManualTime(Start));

        memory.Record(Ev(EventTypes.CompanionItemReceived, Start, "p1", "c1", new Dictionary<string, object?>
        {
            ["item"] = "minecraft:iron_sword", ["count"] = 1, ["from"] = "p1", ["source"] = "click", ["slot"] = "main", ["equipped"] = true,
        }));
        memory.Record(Ev(EventTypes.CompanionItemReceived, Start, null, "c1", new Dictionary<string, object?>
        {
            ["item"] = "minecraft:bread", ["count"] = 3, ["from"] = "p1", ["source"] = "thrown", ["slot"] = "backpack", ["equipped"] = false,
        }));
        memory.Record(Ev(EventTypes.CompanionActionFinished, Start, "c1", data: new Dictionary<string, object?>
        {
            ["action"] = "mine", ["success"] = true, ["mined"] = 3, ["items"] = new[] { "minecraft:raw_iron x3" },
        }));
        memory.Record(Ev(EventTypes.CompanionActionFinished, Start, "c1", data: new Dictionary<string, object?>
        {
            ["action"] = "mine", ["success"] = false, ["mined"] = 0, ["reason"] = "missing_tool", ["needed"] = "stone_pickaxe",
        }));
        memory.Record(Ev(EventTypes.CompanionActionFinished, Start, "c1", data: new Dictionary<string, object?>
        {
            // Tolerância: items como lista de mapas {id, count}.
            ["action"] = "mine", ["success"] = true, ["mined"] = 2,
            ["items"] = new object[] { new Dictionary<string, object?> { ["id"] = "minecraft:cobblestone", ["count"] = 2 } },
        }));

        var texts = memory.Recent(TimeSpan.FromMinutes(1)).Select(e => e.Text).ToList();
        Assert.Contains("p1 deu minecraft:iron_sword para c1 (equipou: mão principal)", texts);
        Assert.Contains("p1 deu minecraft:bread ×3 para c1 (guardou na mochila)", texts);
        Assert.Contains("c1 minerou 3 bloco(s) e recolheu minecraft:raw_iron x3", texts);
        Assert.Contains("c1 não conseguiu minerar (missing_tool: precisa de stone_pickaxe)", texts);
        Assert.Contains("c1 minerou 2 bloco(s) e recolheu minecraft:cobblestone x2", texts);
    }

    [Fact]
    public void CompanionTaskEvents_Protocol16()
    {
        var memory = new EventMemory(50, new ManualTime(Start));
        memory.Record(Ev(EventTypes.EntitySpawned, Start, "c1", entity: Entity("c1", "modbridge:companion", "Nova")));

        memory.Record(Ev(EventTypes.CompanionTaskProgress, Start, "c1", data: new Dictionary<string, object?>
        {
            ["action"] = "obtain", ["step"] = "picareta_pedra", ["detail"] = "fazendo a picareta de pedra", ["progress"] = 0.4,
        }));
        memory.Record(Ev(EventTypes.CompanionTaskProgress, Start, "c1", data: new Dictionary<string, object?>
        {
            ["action"] = "explore", ["step"] = "caverna",
        }));
        memory.Record(Ev(EventTypes.CompanionHealed, Start, "c1", data: new Dictionary<string, object?>
        {
            ["item"] = "minecraft:iron_ingot", ["amount"] = 6.0, ["health"] = 14.0, ["source"] = "backpack",
        }));
        memory.Record(Ev(EventTypes.CompanionHealed, Start, "c1", data: new Dictionary<string, object?>
        {
            ["item"] = "minecraft:diamond", ["amount"] = 20.0, ["health"] = 20.0, ["source"] = "given",
        }));
        memory.Record(Ev(EventTypes.CompanionShutdown, Start, "c1", data: new Dictionary<string, object?> { ["cause"] = "zombie" }));
        memory.Record(Ev(EventTypes.CompanionRebooted, Start, "c1", data: new Dictionary<string, object?> { ["health"] = 10.0 }));

        // Fim das ações do 1.6 em companion.action_finished.
        memory.Record(Ev(EventTypes.CompanionActionFinished, Start, "c1", data: new Dictionary<string, object?>
        {
            ["action"] = "craft", ["success"] = true, ["crafted"] = "minecraft:stone_pickaxe x1",
        }));
        memory.Record(Ev(EventTypes.CompanionActionFinished, Start, "c1", data: new Dictionary<string, object?>
        {
            ["action"] = "craft", ["success"] = false, ["reason"] = "missing_materials",
            ["missing"] = new[] { "minecraft:stick x2", "minecraft:cobblestone x3" },
        }));
        memory.Record(Ev(EventTypes.CompanionActionFinished, Start, "c1", data: new Dictionary<string, object?>
        {
            ["action"] = "explore", ["success"] = true, ["best_kind"] = "ravine", ["visible_targets"] = 3,
        }));
        memory.Record(Ev(EventTypes.CompanionActionFinished, Start, "c1", data: new Dictionary<string, object?>
        {
            ["action"] = "explore", ["success"] = false, ["reason"] = "nothing_found",
        }));
        memory.Record(Ev(EventTypes.CompanionActionFinished, Start, "c1", data: new Dictionary<string, object?>
        {
            ["action"] = "obtain", ["success"] = true, ["obtained"] = "minecraft:raw_iron x3",
            ["extras"] = new[] { "minecraft:coal x5" }, ["steps"] = new[] { "madeira", "mesa", "minerando" },
        }));
        memory.Record(Ev(EventTypes.CompanionActionFinished, Start, "c1", data: new Dictionary<string, object?>
        {
            ["action"] = "obtain", ["success"] = false, ["reason"] = "shutdown",
        }));
        memory.Record(Ev(EventTypes.CompanionActionFinished, Start, "c1", data: new Dictionary<string, object?>
        {
            ["action"] = "staircase", ["success"] = true, ["dug"] = 24, ["depth"] = 12,
        }));

        var texts = memory.Recent(TimeSpan.FromMinutes(1)).Select(e => e.Text).ToList();
        Assert.Contains("Nova (obter): fazendo a picareta de pedra (40%)", texts);
        Assert.Contains("Nova (procurar): etapa caverna", texts);
        Assert.Contains("Nova comeu minecraft:iron_ingot da mochila e recuperou 6 de vida (agora 14)", texts);
        Assert.Contains("Nova comeu minecraft:diamond que ganhou e recuperou 20 de vida (agora 20)", texts);
        Assert.Contains("Nova desligou (sem vida: zombie)", texts);
        Assert.Contains("Nova religou (vida 10)", texts);
        Assert.Contains("Nova fabricou minecraft:stone_pickaxe x1", texts);
        Assert.Contains("Nova não conseguiu fabricar (missing_materials: falta minecraft:stick x2, minecraft:cobblestone x3)", texts);
        Assert.Contains("Nova achou uma ravina com 3 alvo(s) à vista", texts);
        Assert.Contains("Nova não achou nada (nothing_found)", texts);
        Assert.Contains("Nova obteve minecraft:raw_iron x3 e também minecraft:coal x5", texts);
        Assert.Contains("Nova não conseguiu obter (shutdown)", texts);
        Assert.Contains("Nova cavou uma escada de 12 bloco(s) para baixo (24 quebrado(s))", texts);
    }

    [Fact]
    public void Window_DropsOldEvents_AndDescribeIsMostRecentFirst()
    {
        var time = new ManualTime(Start);
        var memory = new EventMemory(50, time);
        memory.Record(Ev(EventTypes.EntitySpawned, Start, "p1", entity: Entity("p1", "minecraft:player", "Alice")));
        memory.Record(Ev(EventTypes.EntityDamaged, Start, "p1", data: new Dictionary<string, object?> { ["amount"] = 2 }));
        time.Now = Start.AddSeconds(8);
        memory.Record(Ev(EventTypes.PlayerChat, time.Now, "p1", data: new Dictionary<string, object?> { ["message"] = "oi" }));
        time.Now = Start.AddSeconds(12);

        Assert.Equal(
            "[há 4 s] Alice no chat: \"oi\"; [há 12 s] Alice levou 2 de dano; [há 12 s] Alice apareceu",
            memory.Describe(TimeSpan.FromSeconds(30)));

        time.Now = Start.AddSeconds(35);
        var recent = memory.Recent(TimeSpan.FromSeconds(30));
        Assert.Equal("Alice no chat: \"oi\"", Assert.Single(recent).Text);
        Assert.Equal(3, memory.Recent(TimeSpan.FromMinutes(1)).Count);
        Assert.Single(memory.Recent(TimeSpan.FromMinutes(1), max: 1));
    }

    [Fact]
    public void TypeFilter_AcceptsWildcards()
    {
        var memory = new EventMemory(50, new ManualTime(Start));
        memory.Record(Ev(EventTypes.PlayerChat, Start, "p1", data: new Dictionary<string, object?> { ["message"] = "oi" }));
        memory.Record(Ev(EventTypes.EntityDied, Start, "z1"));
        memory.Record(Ev(EventTypes.EntityRemoved, Start, "z1"));

        var entity = memory.Recent(TimeSpan.FromMinutes(1), 20, ["entity.*"]);
        var chat = memory.Recent(TimeSpan.FromMinutes(1), 20, [EventTypes.PlayerChat]);

        Assert.Equal(2, entity.Count);
        Assert.All(entity, e => Assert.StartsWith("entity.", e.Type));
        Assert.Equal(EventTypes.PlayerChat, Assert.Single(chat).Type);
    }

    [Fact]
    public void Ring_KeepsOnlyTheCapacity()
    {
        var memory = new EventMemory(3, new ManualTime(Start));
        for (var i = 0; i < 5; i++)
        {
            memory.Record(Ev("custom.n", Start, "e" + i));
        }

        var sources = memory.Recent(TimeSpan.FromMinutes(1)).Select(e => e.SourceId).ToList();
        Assert.Equal(3, sources.Count);
        Assert.DoesNotContain("e0", sources);
        Assert.DoesNotContain("e1", sources);
    }

    [Fact]
    public void Notes_KeepTheLastTen()
    {
        var memory = new EventMemory();
        for (var i = 1; i <= 12; i++)
        {
            memory.Note($"nota {i}");
        }

        memory.Note("   ");

        Assert.Equal(10, memory.Notes.Count);
        Assert.Equal("nota 3", memory.Notes[0]);
        Assert.Equal("nota 12", memory.Notes[^1]);
    }

    [Fact]
    public void Clear_ForgetsEventsAndNotes()
    {
        var memory = new EventMemory(10, new ManualTime(Start));
        memory.Record(Ev(EventTypes.EntityDied, Start, "z1"));
        memory.Note("algo");

        memory.Clear();

        Assert.Empty(memory.Recent(TimeSpan.FromMinutes(1)));
        Assert.Empty(memory.Notes);
        Assert.Equal("", memory.Describe(TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void FarClockSkew_UsesTheReceiptTime()
    {
        var time = new ManualTime(Start);
        var memory = new EventMemory(10, time);

        memory.Record(Ev(EventTypes.EntityDied, Start.AddHours(-3), "z1"));

        Assert.Equal(Start, Assert.Single(memory.Recent(TimeSpan.FromSeconds(5))).Time);
    }
}
