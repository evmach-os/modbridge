using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using Xunit;

namespace ModBridge.Coop.Tests;

public sealed class RulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly LootRef Chest = new(0, "0x1");

    [Fact]
    public void Loot_EachPlayerTakesTheirCopyOnce_EvenAfterReload()
    {
        var ledger = new LootLedger();
        ledger.Record("0x1", "Baú", [new("espada", "Espada", 1), new("ouro", "Ouro", 100, Money: true), new("carta", "Carta", 1, Quest: true)], "host", 2, false, false, 5);

        Assert.Equal(3, ledger.Left("0x1", "host").Count);
        Assert.Equal(2, ledger.Left("0x1", "ana").Count); // o item de missão do host não vai para ela
        var grant = ledger.Take("0x1", "ana", Chest);
        Assert.Equal(["espada", "ouro"], grant!.Items.Select(i => i.Id));
        Assert.Null(ledger.Take("0x1", "ana", Chest));

        ledger = LootLedger.Load(ledger.Save());
        ledger.Record("0x1", "Baú", [new("outra", "Outra", 1)], "host", 2, false, false, 6);
        Assert.Empty(ledger.Left("0x1", "ana"));
        Assert.Equal(3, ledger.Left("0x1", "host").Count);
        Assert.Equal(grant.Id, Assert.Single(ledger.Pending("ana")).Id);
        ledger.Confirm("bia", grant.Id);
        Assert.Single(ledger.Pending("ana"));
        ledger.Confirm("ana", grant.Id);
        Assert.Empty(ledger.Pending("ana"));
    }

    [Fact]
    public void Loot_PartialTake_NeverGivesMoreThanLeft()
    {
        var ledger = new LootLedger();
        ledger.Record("0x1", "", [new("flecha", "Flecha", 10)], "host", 2, false, true, 0);
        ledger.Left("0x1", "ana");
        Assert.Equal(4, ledger.Take("0x1", "ana", Chest, [new("flecha", "", 4)])!.Items[0].Count);
        Assert.Equal(6, ledger.Take("0x1", "ana", Chest, [new("flecha", "", 99)])!.Items[0].Count);
        Assert.Null(ledger.Take("0x1", "ana", Chest, [new("flecha", "", 1)]));
        Assert.Empty(LootLedger.Load(ledger.Save()).Left("0x1", "ana")); // dinâmico: não vai para o disco
    }

    [Fact]
    public void Loot_QuestItemsComeFromTheOwnSave_AndMoneyCanBeSplit()
    {
        var ledger = new LootLedger();
        ledger.Record("0x1", "", [new("ouro", "Ouro", 101, Money: true)], "host", 3, true, false, 0);
        var ana = ledger.Left("0x1", "ana", [new("chave", "Chave", 1, Quest: true), new("falso", "Falso", 99)]);
        Assert.Equal([("ouro", 34), ("chave", 1)], ana.Select(i => (i.Id, i.Count)));
    }

    [Fact]
    public void Loot_ARefilledChestIsNew()
    {
        var ledger = new LootLedger();
        ledger.Record("0x1", "", [new("a", "A", 1)], "host", 1, false, false, 0);
        Assert.True(ledger.Knows("0x1", 29));
        Assert.False(ledger.Knows("0x1", 31));
    }

    [Fact]
    public void Hit_ChecksReachAndRate()
    {
        var rules = new HitRules();
        Vec3 here = new(0, 0, 0), near = new(3, 0, 0), far = new(30, 0, 0);
        Assert.Equal(20, rules.Judge(1, 10, "attack", here, near, 2, T0));
        Assert.Equal(0, rules.Judge(1, 10, "attack", here, far, 1, T0));
        Assert.Equal(10, rules.Judge(1, 10, "projectile", here, far, 1, T0));
        Assert.Equal(0, rules.Judge(1, double.NaN, "attack", here, near, 1, T0));
        Assert.Equal(0, rules.Judge(1, 10, "attack", null, near, 1, T0));
        Assert.Equal(HitRules.MaxPerSecond, Enumerable.Range(0, 50).Count(_ => rules.Judge(2, 1, "attack", here, near, 1, T0) > 0));
        Assert.True(rules.Judge(2, 1, "attack", here, near, 1, T0.AddSeconds(2)) > 0);
    }

    [Fact]
    public void FriendlyFire_IsOffByDefault_AndNeverHitsOneself()
    {
        Assert.False(HitRules.Allowed(CoopKeys.Player(2), CoopKeys.Player(1), new()));
        Assert.True(HitRules.Allowed(CoopKeys.Player(2), CoopKeys.Player(1), new() { FriendlyFire = true }));
        Assert.False(HitRules.Allowed(CoopKeys.Player(2), CoopKeys.Companion(2), new() { FriendlyFire = true }));
    }

    [Fact]
    public void Downed_AFriendRaises_WalkingAwayStartsOver()
    {
        var rules = new DownedRules();
        uint[] all = [1, 2];
        Assert.True(rules.Fell(2, new(), T0));
        Assert.False(rules.Fell(2, new(), T0));
        Assert.NotNull(rules.Help(1, 2, 20, T0));
        Assert.Null(rules.Help(1, 2, 2, T0));
        Assert.Empty(rules.Tick((_, _) => 2, all, T0.AddSeconds(3)));
        Assert.Empty(rules.Tick((_, _) => 30, all, T0.AddSeconds(5)));
        Assert.Null(rules.Help(1, 2, 2, T0.AddSeconds(6)));
        Assert.Equal((2u, DownedEnd.Raised, 1u), Assert.Single(rules.Tick((_, _) => 2, all, T0.AddSeconds(10))));
        Assert.False(rules.IsDown(2));
    }

    [Fact]
    public void Downed_TimeOutOrAllDown_IsLost()
    {
        var rules = new DownedRules();
        rules.Fell(2, new() { DownedSeconds = 10 }, T0);
        Assert.Equal(DownedEnd.Lost, Assert.Single(rules.Tick((_, _) => 99, [1u, 2u], T0.AddSeconds(11))).End);
        rules.Fell(1, new(), T0);
        rules.Fell(2, new(), T0);
        Assert.Equal(2, rules.Tick((_, _) => 1, [1u, 2u], T0.AddSeconds(1)).Count);
    }

    [Fact]
    public void Region_HasSlack_AndOtherWorldsAreFar()
    {
        var host = At("Tamriel", 0);
        Assert.False(RegionRules.Inside(host, At("Tamriel", 65), false));
        Assert.True(RegionRules.Inside(host, At("Tamriel", 65), true));
        Assert.False(RegionRules.Inside(host, At("Caverna", 0), true));
    }

    [Fact]
    public void Visit_SaysWhyNot()
    {
        var ok = At("Tamriel", 0);
        Assert.Null(VisitRules.Refusal(ok, ok));
        Assert.Contains("combate", VisitRules.Refusal(ok, ok with { InCombat = true }));
        Assert.Contains("caído", VisitRules.Refusal(ok, ok with { Downed = true }));
        Assert.Contains("carregando", VisitRules.Refusal(ok with { Ready = false }, ok));
        Assert.Contains("carregando", VisitRules.Refusal(null, ok));
    }

    [Fact]
    public void Wire_RoundTrips_AndTheSenderIsNotTrusted()
    {
        var (topic, data) = CoopWire.Write(new HurtNote(CoopKeys.Player(2), 12.5, "attack") { From = 3 });
        Assert.Equal("hurt", topic);
        Assert.Equal(new HurtNote(CoopKeys.Player(2), 12.5, "attack") { From = 2 }, CoopWire.Read(topic, data, 2));
        Assert.Equal(3u, CoopWire.Read(topic, data)!.From);
        Assert.Null(CoopWire.Read("nada", data));
        Assert.Null(CoopWire.Read(topic, "{"u8));
        var rules = CoopWire.Write(new RulesNote(new CoopOptions { EnemyDamage = 0 }));
        Assert.Equal(0, ((RulesNote)CoopWire.Read(rules.Topic, rules.Data)!).Options.EnemyDamage);
    }

    [Fact]
    public void Shared_OnlyWhenTheGameIsSure()
    {
        WorldObject Box(params (string, bool)[] extra)
        {
            var o = new WorldObject { Id = "1", Kind = "container" };
            foreach (var (k, v) in extra)
            {
                o.Extra[k] = Value.From(v);
            }

            return o;
        }

        Assert.False(CoopPlay.Shared(Box()));
        Assert.False(CoopPlay.Shared(Box(("owned", false), ("storage", true))));
        Assert.False(CoopPlay.Shared(Box(("owned", true), ("storage", false))));
        Assert.True(CoopPlay.Shared(Box(("owned", false), ("storage", false))));
    }

    private static WhereNote At(string world, double x) => new(world, world, x, 0, 0, 0, false, false, true, 1);
}
