using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Coop.Tests;

public sealed class RulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly LootRef Chest = new(0, "0x1");

    [Fact]
    public void TheModOfTheGame_HasToBeTheSame_OnBothSides()
    {
        var session = new ModBridge.Protocol.V1.SessionInfo { Game = "jogo", GameVersion = "1.0" };
        var host = CoopRequirements.Of(session, "0.10.0", "1.1.0");
        Assert.Empty(CoopRequirements.Differences(host, CoopRequirements.Of(session, "0.10.0", "1.1.0")));
        Assert.Equal(["mod (host: 1.1.0; você: 1.0.0)"], CoopRequirements.Differences(host, CoopRequirements.Of(session, "0.10.0", "1.0.0")));
        Assert.Empty(CoopRequirements.Differences(host, CoopRequirements.Closed("jogo", "0.10.0"))); // fechado, ainda não se sabe
    }

    [Fact]
    public void Loot_EachPlayerTakesTheirCopyOnce_EvenAfterReload()
    {
        var ledger = new LootLedger();
        ledger.Record("0x1", "Baú", [new("espada", "Espada", 1), new("ouro", "Ouro", 100, Money: true), new("carta", "Carta", 1, Quest: true)], "host", 2, new(), false, 5);

        Assert.Equal(3, ledger.Left("0x1", "host").Count);
        Assert.Equal(2, ledger.Left("0x1", "ana").Count); // o item de missão do host não vai para ela
        var grant = ledger.Take("0x1", "ana", Chest);
        Assert.Equal(["espada", "ouro"], grant!.Items.Select(i => i.Id));
        Assert.Null(ledger.Take("0x1", "ana", Chest));

        ledger = LootLedger.Load(ledger.Save());
        ledger.Record("0x1", "Baú", [new("outra", "Outra", 1)], "host", 2, new(), false, 6);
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
        ledger.Record("0x1", "", [new("flecha", "Flecha", 10)], "host", 2, new(), true, 0);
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
        ledger.Record("0x1", "", [new("ouro", "Ouro", 101, Money: true)], "host", 3, new() { Money = MoneyShare.Split }, false, 0);
        var ana = ledger.Left("0x1", "ana", [new("chave", "Chave", 1, Quest: true), new("falso", "Falso", 99)]);
        Assert.Equal([("ouro", 34), ("chave", 1)], ana.Select(i => (i.Id, i.Count)));
    }

    [Fact]
    public void Loot_ARefilledChestIsNew()
    {
        var ledger = new LootLedger();
        ledger.Record("0x1", "", [new("a", "A", 1)], "host", 1, new(), false, 0);
        Assert.True(ledger.Knows("0x1", 29));
        Assert.False(ledger.Knows("0x1", 31));
    }

    [Fact]
    public void Loot_First_IsOneForAll_AndTheQuestItemStaysWithTheHost()
    {
        var ledger = new LootLedger();
        CoopOptions rules = new() { Loot = LootShare.First, Money = MoneyShare.First };
        ledger.Record("0x1", "", [new("rifle", "Rifle", 1), new("bala", "Bala", 30), new("ouro", "Ouro", 50, Money: true), new("chip", "Chip", 1, Quest: true)], "host", 3, rules, false, 0);
        Assert.Equal(["rifle", "bala", "ouro"], ledger.Left("0x1", "ana").Select(i => i.Id));
        Assert.Contains("chip", ledger.Left("0x1", "host").Select(i => i.Id));
        ledger.Left("0x1", "bia");

        var ana = ledger.Take("0x1", "ana", Chest, [new("rifle", "", 1), new("bala", "", 10)])!;
        Assert.Equal(ana.Items, ana.Single);
        Assert.Null(ledger.Take("0x1", "bia", Chest, [new("rifle", "", 1)]));

        ledger = LootLedger.Load(ledger.Save());
        Assert.Equal([("bala", 20), ("ouro", 50)], ledger.Take("0x1", "bia", Chest)!.Items.Select(i => (i.Id, i.Count)));
        Assert.Empty(ledger.Left("0x1", "ana"));
        var host = ledger.Take("0x1", "host", Chest)!;
        Assert.Equal("chip", Assert.Single(host.Items).Id);
        Assert.Empty(host.Single!);
    }

    [Fact]
    public void Loot_Raffle_GoesToWhoFought_AndPassesOnWhenTheWinnerLeaves()
    {
        var ledger = new LootLedger(new Random(1));
        var items = Enumerable.Range(0, 40).Select(n => new LootItem($"i{n}", "", 2)).ToList();
        ledger.Record("0x1", "", items, "host", 4, new() { Loot = LootShare.Raffle }, false, 0);
        Assert.Empty(ledger.Left("0x1", "ana")); // ainda sem sorteio

        string[] all = ["host", "ana", "bia", "caio"];
        var drawn = ledger.Draw("0x1", ["ana", "bia"], all);
        Assert.Equal(40, drawn.Count);
        Assert.Equal(["ana", "bia"], drawn.Select(d => d.Player).Distinct().Order());
        Assert.Empty(ledger.Draw("0x1", ["ana", "bia"], all)); // sorteia uma vez só
        Assert.Empty(ledger.Left("0x1", "caio"));

        // Ana caiu antes de pegar: o que era dela vai para quem ficou, mesmo depois de reabrir a sala.
        ledger = LootLedger.Load(ledger.Save());
        Assert.All(ledger.Draw("0x1", ["ana", "bia"], ["host", "bia"]), d => Assert.Equal("bia", d.Player));
        Assert.Equal(40, ledger.Left("0x1", "bia").Count);
        Assert.Equal(40, ledger.Take("0x1", "bia", Chest)!.Single!.Count);

        // Todos os que lutaram saíram: concorre quem está.
        ledger.Record("0x2", "", items, "host", 4, new() { Loot = LootShare.Raffle }, false, 0);
        Assert.All(ledger.Draw("0x2", ["ana"], ["host"]), d => Assert.Equal("host", d.Player));
    }

    [Fact]
    public void Loot_AChangeOfRules_IsOnlyForTheNext()
    {
        var ledger = new LootLedger();
        ledger.Record("0x1", "", [new("a", "A", 1)], "host", 2, new(), false, 0);
        ledger.Record("0x1", "", [new("a", "A", 1)], "host", 2, new() { Loot = LootShare.First }, false, 0);
        ledger.Left("0x1", "ana");
        Assert.NotNull(ledger.Take("0x1", "ana", Chest));
        Assert.Single(ledger.Left("0x1", "bia"));
    }

    [Fact]
    public void Loot_ABookFromBefore_StillOpens()
    {
        var ledger = LootLedger.Load("""{"Objects":{"0x1":{"Name":"Baú","Items":[{"Id":"a","Name":"A","Count":1,"Quest":false,"Money":false}],"Day":0,"Left":{}}},"Grants":[]}""");
        Assert.Single(ledger.Left("0x1", "ana"));
        Assert.Empty(ledger.Draw("0x1", ["ana"], ["ana"]));
    }

    [Fact]
    public void Options_WhatIsNotARule_IsTheDefault()
    {
        static CoopOptions Read(string json) => ((RulesNote)CoopWire.Read("rules", System.Text.Encoding.UTF8.GetBytes($$"""{"options":{{json}}}"""))!).Options.Clean();

        Assert.Equal(new CoopOptions(), Read("{}"));
        Assert.Equal(MoneyShare.First, Read("""{"money":"first"}""").Money);
        Assert.Equal((LootShare.Raffle, XpShare.Killer), Read("""{"loot":"Raffle","xp":"Killer"}""") is var o ? (o.Loot, o.Xp) : default);
        Assert.Equal(LootShare.Each, Read("""{"loot":77}""").Loot);
        foreach (var money in Enum.GetValues<MoneyShare>())
        {
            var options = new CoopOptions { Money = money, Loot = LootShare.First };
            Assert.Equal(options, ((RulesNote)CoopWire.Read("rules", CoopRoomCard.Write(options))!).Options);
        }
    }

    [Fact]
    public void FoeLife_GrowsWithThePeople_MoreForTheStronger()
    {
        static double[] Life(FoeRank rank, FightLevel level = FightLevel.Normal, FoeMechanics by = FoeMechanics.ModBridge) =>
            [.. new[] { 1, 2, 3, 4 }.Select(n => new CoopOptions { Level = level, Mechanics = by }.Life(n, rank))];
        static double[] Damage(FoeRank rank, FightLevel level = FightLevel.Normal, FoeMechanics by = FoeMechanics.ModBridge) =>
            [.. new[] { 1, 2, 3, 4 }.Select(n => new CoopOptions { Level = level, Mechanics = by }.Damage(n, rank))];
        Assert.Equal([1, 1.1, 1.15, 1.2], Life(FoeRank.Weak));
        Assert.Equal([1, 1.2, 1.3, 1.4], Life(FoeRank.Common));
        Assert.Equal([1, 1.3, 1.45, 1.6], Life(FoeRank.Elite));
        Assert.Equal([1, 1.4, 1.6, 1.8], Life(FoeRank.Miniboss));
        Assert.Equal([1, 1.5, 1.75, 2], Life(FoeRank.Boss));
        Assert.Equal([1, 1.32, 1.43, 1.54], Life(FoeRank.Common, FightLevel.Hard));
        Assert.Equal([1, 1.21, 1.32, 1.43], Life(FoeRank.Boss, FightLevel.Hard, FoeMechanics.Simple));
        Assert.Equal([1, 1, 1, 1], Life(FoeRank.Boss, by: FoeMechanics.Native));
        Assert.Equal([1, 1.1, 1.1, 1.1], Life(FoeRank.Boss, FightLevel.Hard, FoeMechanics.Native));
        Assert.Equal([1, 1, 1, 1], Damage(FoeRank.Common, FightLevel.Hard));
        Assert.Equal([1, 1.05, 1.07, 1.09], Damage(FoeRank.Elite));
        Assert.Equal([1, 1.1, 1.15, 1.2], Damage(FoeRank.Boss));
        Assert.Equal([1, 1.21, 1.265, 1.32], Damage(FoeRank.Boss, FightLevel.Hard));
        Assert.Equal([1, 1, 1, 1], Damage(FoeRank.Boss, FightLevel.Hard, FoeMechanics.Simple));
        var hard = new CoopOptions { Level = FightLevel.Hard };
        Assert.Equal((2.75, 1.43), (hard.Life(6, FoeRank.Boss), hard.Damage(6, FoeRank.Boss)));
        Assert.Equal((2.75, 1.43), (hard.Life(8, FoeRank.Boss), hard.Damage(8, FoeRank.Boss)));
        Assert.Equal((1.5, 1.5, 1), (new CoopOptions { FoeLife = 1.5 }.Life(4, FoeRank.Boss), new CoopOptions { FoeLife = 1.5 }.Life(4, FoeRank.Common), new CoopOptions { FoeLife = 1.5 }.Life(1, FoeRank.Boss)));
    }

    [Fact]
    public void FoeLife_IsWithinReason_AndOnlyWhereItWorks()
    {
        Assert.Equal((0.5, 5, null), (Clean(0), Clean(99), Clean(double.NaN)));
        Assert.Equal(1.4, new CoopSupport(FoeHealth: true).Fit(new() { FoeLife = 1.4 }).FoeLife);
        Assert.Equal(new CoopOptions(), new CoopSupport().Fit(new() { FoeLife = 1.4, Level = FightLevel.Hard, Mechanics = FoeMechanics.Simple }));
        Assert.Equal(FoeMechanics.ModBridge, new CoopSupport(Target: true).Fit(new() { Mechanics = FoeMechanics.Native }).Mechanics);
        Assert.Equal(FoeMechanics.ModBridge, new CoopSupport(Target: true, Native: true).Fit(new() { Mechanics = FoeMechanics.Simple }).Mechanics);
        Assert.Equal(FoeMechanics.Native, new CoopSupport(Target: true, Native: true).Fit(new() { Mechanics = FoeMechanics.Native }).Mechanics);

        static double? Clean(double life) => new CoopOptions { FoeLife = life }.Clean().FoeLife;
    }

    [Fact]
    public void Options_AChoiceStays()
    {
        var kept = new CoopOptions { Mechanics = FoeMechanics.Simple, FoeLife = 1.15, FallenSeconds = 60, Level = FightLevel.Hard };
        Assert.Equal(kept, ((RulesNote)CoopWire.Read("rules", CoopRoomCard.Write(kept))!).Options);
    }

    [Fact]
    public void RoomSize_GoesInSteps()
    {
        Assert.Equal([4u, 2, 2, 4, 4, 8, 8, 8], new uint[] { 0, 1, 2, 3, 4, 5, 8, 99 }.Select(CoopRoomSizes.Clean));
    }

    [Fact]
    public void Card_ShowsTheRules_AndSurvivesNonsense()
    {
        var info = new CoopInviteInfo { HostName = "Ana", Players = 3, MaxPlayers = 8, Rules = Google.Protobuf.ByteString.CopyFrom(CoopRoomCard.Write(new() { Loot = LootShare.Raffle })) };
        var card = CoopRoomCard.Read(info);
        Assert.Equal(("Ana", 3u, 8u, LootShare.Raffle), (card.HostName, card.Players, card.MaxPlayers, card.Options!.Loot));
        foreach (var bad in new[] { "", "{", "{}", "[1]", """{"options":null}""" })
        {
            Assert.Null(CoopRoomCard.Read(new CoopInviteInfo { Rules = Google.Protobuf.ByteString.CopyFromUtf8(bad) }).Options);
        }
    }

    [Fact]
    public void Support_IsWhatTheGameDeclares()
    {
        static CoopSupport Of(params (string Name, object Value)[] given)
        {
            var capability = new Capability { Name = CapabilityNames.CoopCombat };
            foreach (var (name, value) in given)
            {
                capability.Params[name] = Value.From(value);
            }

            return CoopSupport.Of(new CapabilitySet([capability]));
        }

        CoopSupport combat = new(Bodies: false);
        Assert.Equal(combat, Of());
        Assert.Equal(new CoopSupport(Bodies: false, Combat: false), CoopSupport.Of(new CapabilitySet([])));
        Assert.Equal(new CoopSupport(Bodies: false, Combat: false, Progress: true), CoopSupport.Of(new CapabilitySet([new Capability { Name = CapabilityNames.CoopProgress }])));
        var based = new Capability { Name = CapabilityNames.CoopProgress };
        based.Params["host_base"] = Value.From(true);
        Assert.Equal(new CoopSupport(Bodies: false, Combat: false, Progress: true, HostBase: true), CoopSupport.Of(new CapabilitySet([based])));
        Assert.Equal(new CoopSupport(Combat: false), CoopSupport.Of(new CapabilitySet([new Capability { Name = CapabilityNames.CoopPose }, new Capability { Name = CapabilityNames.CoopPuppet }])));
        Assert.Equal(new CoopSupport(true, true, false, Bodies: false), Of(("loot_remove", true), ("experience", true), ("guest_quest_items", false)));
        Assert.Equal(combat with { WholeMap = true }, Of(("whole_map", true)));
        Assert.Equal(combat with { FoeHealth = true, Difficulty = true }, Of(("foe_health", true), ("difficulty", true)));
        Assert.Equal(combat with { Target = true, Native = true }, Of(("target", true), ("native", true)));
        var puppet = new Capability { Name = CapabilityNames.CoopPuppet };
        puppet.Params["allies"] = Value.From(true);
        Assert.True(CoopSupport.Of(new CapabilitySet([puppet])).Allies);
        Assert.Equal(combat, Of(("loot_remove", "sim"), ("experience", 1.0), ("guest_quest_items", "não")));
    }

    [Fact]
    public void Invite_SaysWhatDiffers()
    {
        var host = new CoopAbout("jogo", "2.5", "1.2", new());
        Assert.Empty(host.Differences(host with { Game = "Jogo", Support = new(true) }));
        Assert.Single(host.Differences(new("outro", "9", "9", new())));
        Assert.Equal(2, host.Differences(host with { GameVersion = "2.4", ModBridge = "1.1" }).Count);

        var sent = CoopRoomCard.Read(new CoopInviteInfo { Rules = Google.Protobuf.ByteString.CopyFrom(CoopRoomCard.Write(new(), host with { GameVersion = "2\n" + new string('9', 500) })) });
        Assert.Equal(64, sent.About!.GameVersion.Length);
        Assert.DoesNotContain('\n', sent.About.GameVersion);
        var bare = CoopRoomCard.Read(new CoopInviteInfo { Rules = Google.Protobuf.ByteString.CopyFromUtf8("""{"options":{},"about":{}}""") });
        Assert.Equal(new CoopAbout("", "", "", new()), bare.About);
    }

    [Fact]
    public void Hit_ChecksReachAndRate()
    {
        var rules = new HitRules();
        Vec3 here = new(0, 0, 0), near = new(3, 0, 0), far = new(30, 0, 0);
        Assert.Equal(20, rules.Judge(1, 10, "attack", here, near, 2, T0));
        Assert.Equal(0, rules.Judge(1, 10, "attack", here, far, 1, T0));
        Assert.Equal(10, rules.Judge(1, 10, "projectile", here, far, 1, T0));
        // O jogo de quem bateu já tirou a vida: o inimigo estar noutro ponto aqui, ou ainda sem lugar, não faz o golpe sumir.
        Assert.Equal(10, rules.Judge(3, 10, HitRules.Landed, here, new(400, 0, 0), 1, T0));
        Assert.Equal(10, rules.Judge(3, 10, HitRules.Landed, null, null, 1, T0));
        Assert.Equal(0, rules.Judge(3, double.NaN, HitRules.Landed, here, near, 1, T0));
        Assert.Equal(0, rules.Judge(1, double.NaN, "attack", here, near, 1, T0));
        Assert.Equal(0, rules.Judge(1, 10, "attack", null, near, 1, T0));
        Assert.Equal(HitRules.MaxPerSecond, Enumerable.Range(0, 500).Count(_ => rules.Judge(2, 1, "attack", here, near, 1, T0) > 0));
        Assert.True(rules.Judge(2, 1, "attack", here, near, 1, T0.AddSeconds(2)) > 0);

        // Uma granada no meio de quarenta, e uma automática em cada um: nenhum golpe some. E o dilúvio tem fim.
        Assert.All(Enumerable.Range(1, 200), n => Assert.Equal(5, rules.Judge(5, 5, HitRules.Landed, here, near, 1, T0, key: (uint)(n % 40) + 1)));
        Assert.Equal(HitRules.MaxPerSecondInAll - 200, Enumerable.Range(0, 2000).Count(n => rules.Judge(5, 5, HitRules.Landed, here, near, 1, T0, key: (uint)n) > 0));

        // Um chefe de 26.000 de vida derrubado de uma vez no jogo do amigo cai também no de quem hospeda.
        Assert.Equal(26_000, rules.Judge(4, 26_000, HitRules.Landed, here, near, 1, T0, 26_000));
        Assert.Equal(26_000, rules.Judge(4, 1e9, HitRules.Landed, here, near, 1, T0, 26_000));
        Assert.Equal(HitRules.MaxAmount, rules.Judge(4, 1e9, HitRules.Landed, here, near, 1, T0, 500));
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
        rules.Fell(2, new() { FallenSeconds = 10 }, T0);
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
        Assert.True(RegionRules.Inside(host, At("Tamriel", 5_000), false, wholeMap: true));
        Assert.False(RegionRules.Inside(host, At("Caverna", 0), true, wholeMap: true));
    }

    [Fact]
    public void Region_IsOneWithTheNextMap_WhenBothAreLoaded()
    {
        var host = At("m30_00", 0);
        var guest = At("m30_01", 20);
        Assert.False(RegionRules.Inside(host, guest, true, wholeMap: true));
        // Basta um dos jogos ter os dois.
        Assert.True(RegionRules.Inside(host with { Near = "m31_00,m30_01" }, guest, false));
        Assert.True(RegionRules.Inside(host, guest with { Near = "m30_00" }, false));
        Assert.False(RegionRules.Sees(host with { Near = "m30_010" }, "m30_01"));
        Assert.False(RegionRules.Sees(host with { Near = "m30_01", Ready = false }, "m30_01"));
        Assert.False(RegionRules.Sees(host, ""));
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
