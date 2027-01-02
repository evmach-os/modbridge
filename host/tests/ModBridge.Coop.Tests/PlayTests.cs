using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Google.Protobuf;
using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Coop.Tests;

/// <summary>Uma partida inteira com jogos e sala de mentira: host (1), Bia (2) e Caio (3).</summary>
public sealed partial class PlayTests
{
    [Fact]
    public async Task First_TheOthersLoseTheItem_AndTheQuestItemStaysWithTheHost()
    {
        await using var party = await Party.OpenAsync(new() { Loot = LootShare.First });
        party.Loot("arca", new("rifle", "Rifle", 1), new("ouro", "Ouro", 90, Money: true), new("chip", "Chip", 1, Quest: true));
        await party.Until(() => party[2].Did(r => r.LootLock?.EntityId == "arca"), "a arca travada");

        party[2].Open("arca");
        await party.Until(() => party[2].Got("rifle") == 1, "Bia com o rifle");
        await party.Until(() => party[1].Removed("rifle") && party[3].Removed("rifle"), "o rifle fora dos outros jogos");
        Assert.False(party[2].Removed("rifle"));
        Assert.Equal(90, party[2].Got("ouro"));

        party[3].Open("arca");
        party[1].Open("arca");
        await party.Until(() => party[3].Got("ouro") == 90 && party[1].Got("ouro") == 90, "o dinheiro de cada um");
        Assert.Equal((0, 0), (party[3].Got("rifle"), party[1].Got("rifle")));
        Assert.Equal((1, 0, 0), (party[1].Got("chip"), party[2].Got("chip"), party[3].Got("chip")));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task GuestQuestItem_FollowsWhatTheGameDeclares(bool declared, int received)
    {
        await using var party = await Party.OpenAsync(new(), new(SingleLoot: true, Experience: true, GuestQuestItems: declared));
        party.Loot("arca", new LootItem("rifle", "Rifle", 1), new LootItem("chip", "Chip", 1, Quest: true));
        party[2].Contents["arca"] = [new("rifle", "Rifle", 1), new("carta", "Carta", 1, Quest: true)];
        await party.Until(() => party[2].Did(r => r.LootLock?.EntityId == "arca"), "a arca travada");

        party[2].Open("arca");
        await party.Until(() => party[2].Got("rifle") == 1, "Bia com o rifle");
        Assert.Equal((received, 0), (party[2].Got("carta"), party[2].Got("chip")));
        party[1].Open("arca");
        await party.Until(() => party[1].Got("chip") == 1, "o item de missão do host");
    }

    [Fact]
    public async Task Chest_TheHostHasNotSeenYet_IsStillShared()
    {
        await using var party = await Party.OpenAsync(new());
        party.Loot("arca", new LootItem("rifle", "Rifle", 1));
        Assert.True(party[1].Objects.TryTake(out var chest));
        await party.Until(() => party[2].Did(r => r.LootLock?.EntityId == "arca"), "a arca travada");

        party[1].Objects.Add(chest);
        party[2].Open("arca");
        await party.Until(() => party[2].Got("rifle") == 1, "Bia com o rifle");
    }

    [Fact]
    public async Task QuestChest_IsOnlyTheHosts()
    {
        await using var party = await Party.OpenAsync(new());
        party.Loot("arca", new LootItem("rifle", "Rifle", 1));
        foreach (var game in party.Games)
        {
            game.Objects.Single().Extra["quest"] = Value.From(true);
        }

        await party.Until(() => party[2].Did(r => r.LootLock is { EntityId: "arca", Enabled: true }), "a arca travada na Bia");
        await party.Until(() => party[2].Notices.Any(t => t == "J1 está na partida."), "quem está na sala");
        party[2].Open("arca");
        await party.Until(() => party[2].Notices.Any(t => t.StartsWith("Isto é de uma missão", StringComparison.Ordinal)), "o aviso");
        Assert.Equal(0, party[2].Got("rifle"));
        Assert.False(party[2].Did(r => r.LootLock is { EntityId: "arca", Enabled: false }));
        Assert.False(party[1].Did(r => r.LootLock?.EntityId == "arca"), "no host, a missão segue como sempre");
    }

    [Fact]
    public async Task RuleTheGameCannotKeep_GoesBackToTheDefault()
    {
        await using var party = await Party.OpenAsync(new() { Loot = LootShare.Raffle, Money = MoneyShare.First, Xp = XpShare.Killer }, new());
        await party.Until(() => party.Card?.About is not null, "o convite");
        Assert.Equal((new CoopOptions(), "jogo", "2.5", "1.2.3"), (party.Card!.Options, party.Card.About!.Game, party.Card.About.GameVersion, party.Card.About.ModBridge));
        party.Plays[0].SetOptions(new() { Loot = LootShare.First, Money = MoneyShare.Split });
        await party.Until(() => party.Plays.All(p => p.View.Options == new CoopOptions { Money = MoneyShare.Split }), "só a regra que vale");
    }

    [Fact]
    public async Task Raffle_EachItemGoesToOnePerson()
    {
        await using var party = await Party.OpenAsync(new() { Loot = LootShare.Raffle });
        party.Loot("arca", [.. Enumerable.Range(0, 12).Select(n => new LootItem($"item{n}", $"Item {n}", 1))]);
        foreach (var peer in new uint[] { 1, 2, 3 })
        {
            await party.Until(() => party[peer].Did(r => r.LootLock?.EntityId == "arca"), "a arca travada");
            party[peer].Open("arca");
        }

        await party.Until(() => Enumerable.Range(0, 12).All(n => party.Games.Sum(g => g.Got($"item{n}")) == 1), "tudo entregue uma vez");
        await party.Until(() => party[3].Notices.Any(t => t.StartsWith("Sorteio em Arca", StringComparison.Ordinal)), "o aviso do sorteio");
    }

    [Fact]
    public async Task Enemy_OneThatLeftDoesNotStopTheOthers()
    {
        await using var party = await Party.OpenAsync(new());
        party[1].Gone = "sumiu";
        party.Enemy("sumiu", experience: 0);
        party.Enemy("lobo", experience: 0);
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "o que ficou é dividido");
        Assert.False(party[2].Did(r => r.PuppetBind?.EntityId == "sumiu"));
        Assert.Null(party.Plays[0].View.Problem);
    }

    /// <summary>A internet do convidado cai, e enquanto isso o inimigo sai do mundo do host e volta com outra chave.</summary>
    [Fact]
    public async Task Enemy_ThatLeftAndCameBackDuringADrop_IsLinkedOnce()
    {
        await using var party = await Party.OpenAsync(new());
        party.Enemy("lobo", experience: 0);
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "o lobo ligado na Bia");
        var old = party[2].Requests.First(r => r.PuppetBind?.EntityId == "lobo").PuppetBind.Key;

        party.Deaf = 2;
        party.HostReady(2, false);
        party[1].Away = "lobo";
        await Task.Delay(300, TestContext.Current.CancellationToken);
        party.Time.Advance(TimeSpan.FromSeconds(4));
        await party.Until(() => party[1].Did(r => r.Unshare?.Key == old), "saiu do mundo do host");
        party[1].Away = "";
        await party.Until(() => party[1].Requests.Count(r => r.Share?.EntityId == "lobo") == 2, "e voltou");
        var now = party[1].Requests.Last(r => r.Share?.EntityId == "lobo").Share.Key;
        Assert.NotEqual(old, now);

        party.Deaf = 0;
        party.HostReady(2, true);
        await party.Until(() => party[2].Did(r => r.PuppetBind?.Key == now), "ligado de novo na Bia");
        var asked = party[2].Requests.ToList();
        var removed = asked.FindIndex(r => r.PuppetRemove?.Key == old);
        Assert.True(removed >= 0 && removed < asked.FindIndex(r => r.PuppetBind?.Key == now), "a ligação velha sai antes de a nova entrar");
        await party.Until(() => party[2].Requests.Last(r => r.Guard?.EntityId == "lobo").Guard.Enabled, "e ele segue protegido");
    }

    [Fact]
    public async Task Enemy_AlreadyDeadAtTheHost_FallsHereToo_AndNeverGetsANewBody()
    {
        await using var party = await Party.OpenAsync(new());
        // O host já o derrotou; no jogo de quem entrou ele ainda está vivo.
        party.Enemy("morto", experience: 50, set: (e, host) => (e.Alive, e.Health) = host ? (false, 0) : (true, 100));
        // Este já morreu nos dois.
        party.Enemy("dois", experience: 50, set: (e, _) => (e.Alive, e.Health) = (false, 0));
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "morto") && party[2].Did(r => r.Life is { Dead: true }), "a morte do host na Bia");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(party[2].Did(r => r.PuppetSpawn?.Name == "Lobo"));
        Assert.False(party[2].Did(r => r.Experience is not null));
        Assert.False(party[1].Did(r => r.Share?.EntityId == "morto"));
    }

    [Fact]
    public async Task Enemy_ThatComesBackAfterARest_IsSharedAgain()
    {
        await using var party = await Party.OpenAsync(new());
        var enemy = party.Enemy("lobo", experience: 0, set: (e, host) => (e.Alive, e.Health) = host ? (false, 0) : (true, 100));
        await party.Until(() => party[2].Did(r => r.Life is { Dead: true }), "a morte do host na Bia");
        (enemy.Alive, enemy.Health) = (true, 100);
        await party.Until(() => party[1].Did(r => r.Share?.EntityId == "lobo"), "a pose dele volta a sair");
    }

    /// <summary>A morte dele se perdeu com a ligação caída: no jogo do host, ele segue de pé.</summary>
    [Fact]
    public async Task Enemy_ThatFellOnlyHere_GetsANewBody()
    {
        await using var party = await Party.OpenAsync(new());
        EntityState? here = null;
        party.Enemy("lobo", experience: 0, set: (e, host) => here = host ? null : here ?? e);
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "o lobo ligado na Bia");
        (here!.Alive, here.Health) = (false, 0);
        await Task.Delay(3_000, TestContext.Current.CancellationToken);
        Assert.False(party[2].Did(r => r.PuppetSpawn?.Name == "Lobo"), "o golpe ainda pode estar a caminho");
        party.Time.Advance(TimeSpan.FromSeconds(8));
        await party.Until(() => party[2].Did(r => r.PuppetSpawn?.Name == "Lobo"), "o lobo do host com um corpo novo");
    }

    /// <summary>Com alguém caído, a ordem que se perdeu se repete; quem já caiu aqui e voltou num descanso fica de pé.</summary>
    [Fact]
    public async Task Enemy_WhoseDeathWasLost_IsKilledAgain_EvenWhileSomeoneWaits()
    {
        await using var party = await Party.OpenAsync(new(), new(Respawn: true));
        EntityState? here = null;
        var enemy = party.Enemy("lobo", experience: 0, set: (e, host) => here = host ? null : here ?? e);
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "o lobo ligado na Bia");
        party[3].Emit(EventTypes.CoopFell, "jogador", "", ("place", "casa3"));
        await party.Until(() => party[2].Did(r => r.Respawn?.Fallen.Count == 1), "a Bia soube do Caio");
        (enemy.Alive, enemy.Health) = (false, 0);
        await party.Until(() => party[2].Requests.Count(r => r.Life is { Dead: true }) >= 3, "a ordem se repete enquanto ele está de pé");
        (here!.Alive, here.Health) = (false, 0);
        await Task.Delay(3_000, TestContext.Current.CancellationToken);
        var told = party[2].Requests.Count(r => r.Life is { Dead: true });
        (here.Alive, here.Health) = (true, 100);
        await Task.Delay(3_000, TestContext.Current.CancellationToken);
        Assert.Equal(told, party[2].Requests.Count(r => r.Life is { Dead: true }));
    }

    [Fact]
    public async Task Enemy_ThatComesBackOnlyHere_FallsAgain_ButNotWhileSomeoneWaits()
    {
        await using var party = await Party.OpenAsync(new(), new(Respawn: true));
        var enemy = party.Enemy("lobo", experience: 0);
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "o inimigo ligado na Bia");
        party[3].Emit(EventTypes.CoopFell, "jogador", "", ("place", "casa3"));
        await party.Until(() => party[2].Did(r => r.Respawn?.Fallen.Count == 1), "a Bia soube do Caio");
        // Morre no host; no da Bia, que descansou, está de pé.
        (enemy.Alive, enemy.Health) = (false, 0);
        await party.Until(() => party[2].Did(r => r.Life is { Dead: true }), "a morte do host na Bia");
        await Task.Delay(5_000, TestContext.Current.CancellationToken);
        Assert.Equal(1, party[2].Requests.Count(r => r.PuppetBind?.EntityId == "lobo"));

        party[3].Emit(EventTypes.CoopReturned, "jogador", "");
        await party.Until(() => party[2].Requests.Count(r => r.PuppetBind?.EntityId == "lobo") == 2, "ligado de novo");
        await party.Until(() => party[2].Requests.Count(r => r.Life is { Dead: true }) >= 2, "e cai de novo");
    }

    [Theory]
    [InlineData(XpShare.Fighters)]
    [InlineData(XpShare.Killer)]
    public async Task Xp_GoesToWhoTheRuleSays(XpShare rule)
    {
        await using var party = await Party.OpenAsync(new() { Xp = rule });
        var enemy = party.Enemy("lobo", experience: 120);
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "o inimigo ligado na Bia");

        // O host bate, a Bia dá o último golpe e o Caio só olha.
        party[1].Emit(EventTypes.EntityDamaged, "lobo", "jogador");
        await Task.Delay(150, TestContext.Current.CancellationToken);
        party[2].Emit(EventTypes.CoopHit, "lobo", "jogador", ("amount", 25.0), ("cause", "attack"));
        await party.Until(() => party[1].Did(r => r.Life?.EntityId == "lobo" && r.Life.Damage > 0), "o golpe da Bia no host");
        (enemy.Alive, enemy.Health) = (false, 0);

        await party.Until(() => party[2].Did(r => r.Experience?.Amount == 120), "a experiência da Bia");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(rule == XpShare.Fighters, party[1].Did(r => r.Experience is not null));
        Assert.False(party[3].Did(r => r.Experience is not null));
        Assert.Equal(1, party[2].Requests.Count(r => r.Experience is not null));
        Assert.Equal("lobo", party[2].Requests.First(r => r.Experience is not null).Experience.EntityId);
    }

    [Fact]
    public async Task Xp_WithoutAChoice_StillGoesToWhoFought()
    {
        // O jogo divide a experiência, mas não deixa escolher: a regra do host volta ao padrão, e cada um que lutou recebe uma vez.
        await using var party = await Party.OpenAsync(new() { Xp = XpShare.Killer }, new(Experience: false));
        var enemy = party.Enemy("lobo", experience: 400);
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "o inimigo ligado na Bia");
        party[1].Emit(EventTypes.EntityDamaged, "lobo", "jogador");
        await Task.Delay(150, TestContext.Current.CancellationToken);
        party[2].Emit(EventTypes.CoopHit, "lobo", "jogador", ("amount", 25.0), ("cause", "attack"));
        await party.Until(() => party[1].Did(r => r.Life?.EntityId == "lobo" && r.Life.Damage > 0), "o golpe da Bia no host");
        (enemy.Alive, enemy.Health) = (false, 0);

        await party.Until(() => party[1].Did(r => r.Experience?.Amount == 400) && party[2].Did(r => r.Experience?.Amount == 400), "os dois recebem");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal((1, 1, 0), (party[1].Requests.Count(r => r.Experience is not null), party[2].Requests.Count(r => r.Experience is not null), party[3].Requests.Count(r => r.Experience is not null)));
    }

    [Fact]
    public async Task Hits_AndLives_DoNotWaitForABodyBeingMade()
    {
        await using var party = await Party.OpenAsync(new());
        var wolf = party.Enemy("lobo", experience: 0);
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "o inimigo ligado na Bia");

        await party.Until(() => party[2].Requests.Count(r => r.Guard?.EntityId.StartsWith("boneco-", StringComparison.Ordinal) == true) == 2, "os corpos dos amigos");

        // O jogo da Bia demora a criar o que ela não tem, e no fim nem consegue.
        party[2].SlowBirth = new TaskCompletionSource();
        party.Enemy("urso", experience: 0, guests: false, set: (e, _) => e.Extra["record"] = Value.From("0x02"));
        await party.Until(() => party[2].Did(r => r.PuppetSpawn?.Base == "0x02"), "o pedido do corpo");
        party[2].Emit(EventTypes.CoopHit, "lobo", "jogador", ("amount", 25.0), ("cause", "hit"));
        await party.Until(() => party[1].Did(r => r.Life?.EntityId == "lobo" && r.Life.Damage > 0), "o golpe da Bia no host");
        wolf.Health = 75;
        await party.Until(() => party[2].Did(r => r.Life is { Health: 75 }), "a vida nova na Bia");
        Assert.Equal(1, party[2].Requests.Count(r => r.PuppetSpawn?.Base == "0x02"));

        // Nasceu depois de o inimigo sair da lista do host: some.
        Assert.False(party[2].Did(r => r.PuppetRemove is not null));
        party[1].Away = "urso";
        await Task.Delay(4000, TestContext.Current.CancellationToken);
        party[2].SlowBirth.SetResult();
        await party.Until(() => party[2].Did(r => r.PuppetRemove is not null), "o corpo que já não serve");
    }

    [Fact]
    public async Task AProblem_LeavesTheScreen_30SecondsAfterItsLastTime()
    {
        await using var party = await Party.OpenAsync(new());
        string? Shown() => party.Plays[1].View.Problem;
        int Tries() => party[2].Requests.Count(r => r.PuppetSpawn?.Base == "0x02");
        party[2].SlowBirth = new TaskCompletionSource();
        party[2].SlowBirth!.SetException(new ModBridgeException("o jogo está ocupado"));
        party.Enemy("urso", experience: 0, guests: false, set: (e, _) => e.Extra["record"] = Value.From("0x02"));
        await party.Until(() => Shown()?.Contains("ocupado", StringComparison.Ordinal) == true, "o aviso");

        // Continua acontecendo: continua na tela, por mais tempo que passe.
        var before = Tries();
        party.Time.Advance(TimeSpan.FromSeconds(31));
        await party.Until(() => Tries() > before && Shown() is not null, "o aviso, que ainda vale");

        // Passou: fica mais um pouco, para dar tempo de ler, e sai sozinho.
        party[2].SlowBirth = null;
        before = Tries();
        party.Time.Advance(TimeSpan.FromSeconds(4));
        await party.Until(() => Tries() > before, "o corpo, enfim criado");
        party.Time.Advance(TimeSpan.FromSeconds(15));
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Contains("ocupado", Shown(), StringComparison.Ordinal);
        party.Time.Advance(TimeSpan.FromSeconds(16));
        await party.Until(() => Shown() is null, "a tela sem o aviso");
    }

    [Fact]
    public async Task EnemiesThisGameCannotMake_DoNotKeepTheOthersFromBeingBorn()
    {
        await using var party = await Party.OpenAsync(new());

        // Cada tentativa leva mais do que o descanso das que falharam: a primeira já poderia ir de novo.
        party[2].Impossible = "0x02";
        party[2].Failed = () => party.Time.Advance(TimeSpan.FromSeconds(4));
        foreach (var name in new[] { "chefe", "barco", "corvo" })
        {
            party.Enemy(name, experience: 0, guests: false, set: (e, _) => e.Extra["record"] = Value.From("0x02"));
        }

        await party.Until(() => party[2].Requests.Count(r => r.PuppetSpawn?.Base == "0x02") >= 3, "as tentativas");
        party.Enemy("lobo", experience: 0, guests: false, set: (e, _) => e.Extra["record"] = Value.From("0x01"));
        await party.Until(() => party[2].Did(r => r.PuppetSpawn?.Base == "0x01"), "a vez do lobo");
    }

    [Theory]
    [InlineData("0x01", "0x01")]
    [InlineData("", "lobo")]
    public async Task EnemyTheGuestLacks_IsMadeFromItsRecord_OrItsType(string record, string made)
    {
        await using var party = await Party.OpenAsync(new());
        var enemy = party.Enemy("lobo", experience: 0, guests: false);
        enemy.Extra["record"] = Value.From(record);
        await party.Until(() => party[2].Did(r => r.PuppetSpawn?.Base == made), "a cópia do inimigo");
    }

    [Fact]
    public async Task EnemyLoadedLate_TakesThePlaceOfItsCopy()
    {
        await using var party = await Party.OpenAsync(new());
        party[2].Away = "lobo";
        party.Enemy("lobo", experience: 0);
        await party.Until(() => party[2].Did(r => r.PuppetSpawn?.Key == CoopKeys.Enemy(0)), "a cópia, enquanto ele não carrega");
        Assert.False(party[2].Did(r => r.PuppetBind is not null));

        party[2].Away = "";
        await party.Until(() => party[2].Did(r => r.PuppetRemove?.Key == CoopKeys.Enemy(0)), "a cópia sai");
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "o de verdade é o da sala");
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.Equal(1, party[2].Requests.Count(r => r.PuppetSpawn?.Key == CoopKeys.Enemy(0)));
        Assert.Equal(1, party[2].Requests.Count(r => r.PuppetBind?.EntityId == "lobo"));
    }

    [Fact]
    public async Task EnemyOfAQuestHere_KeepsItsCopy_BesideTheOriginal()
    {
        await using var party = await Party.OpenAsync(new());
        party[2].OfAQuest = "lobo";
        party.Enemy("lobo", experience: 0);
        await party.Until(() => party[2].Did(r => r.PuppetSpawn?.Key == CoopKeys.Enemy(0)), "a cópia do que não se liga");
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.False(party[2].Did(r => r.PuppetRemove?.Key == CoopKeys.Enemy(0)), "a cópia fica");
        Assert.Equal(1, party[2].Requests.Count(r => r.PuppetSpawn?.Key == CoopKeys.Enemy(0)));
    }

    [Fact]
    public async Task EnemySeenWhileTheHostLoads_IsLinkedWhenItsMapIsKnown()
    {
        await using var party = await Party.OpenAsync(new());
        ConcurrentQueue<string> told = [];
        party.Plays[1].Trace += told.Enqueue;
        var enemy = party.Enemy("lobo", experience: 0, set: (e, isHost) => e.World = isHost ? "" : e.World);
        await party.Until(() => party[1].Did(r => r.Share?.EntityId == "lobo"), "o inimigo na sala");
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Assert.False(party[2].Did(r => r.PuppetBind?.EntityId == "lobo"));
        party.Time.Advance(TimeSpan.FromSeconds(6));
        await party.Until(() => told.Any(t => t.Contains("lobo (no mapa '')", StringComparison.Ordinal)), "o motivo no registro");
        enemy.World = "mapa";
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "ligado quando o mapa dele aparece");
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    public async Task GateBetweenLoadedMaps_KeepsBodiesAndEnemies_WhoeverCrossesFirst(uint first)
    {
        await using var party = await Party.OpenAsync(new(), new(WholeMap: true));
        party[1].Near = party[2].Near = "depois";
        party.Enemy("lobo", experience: 0);
        party.Enemy("urso", experience: 0, set: (e, _) => e.World = "depois");
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo") && party[2].Did(r => r.PuppetBind?.EntityId == "urso"), "os inimigos dos dois mapas");
        await party.Until(() => party[1].Did(r => r.PuppetSpawn?.Key == CoopKeys.Player(2)) && party[2].Did(r => r.PuppetSpawn?.Key == CoopKeys.Player(1)), "os dois corpos");
        foreach (var who in new[] { first, 3 - first })
        {
            (party[who].World, party[who].Near) = ("depois", "mapa");
            await Task.Delay(1500, TestContext.Current.CancellationToken);
            Assert.False(party[1].Did(r => r.PuppetRemove is not null), $"depois de {who}, no jogo do host");
            Assert.False(party[2].Did(r => r.PuppetRemove is not null), $"depois de {who}, no do convidado");
        }

        // O mapa de trás saiu da memória do convidado: só o que era de lá se solta.
        // O número de cada um depende de qual o host viu primeiro.
        uint KeyOf(string id) => party[2].Requests.First(r => r.PuppetBind?.EntityId == id).PuppetBind.Key;
        var (wolf, bear) = (KeyOf("lobo"), KeyOf("urso"));
        party[2].Near = "";
        await party.Until(() => party[2].Did(r => r.PuppetRemove?.Key == wolf), "o inimigo do mapa que saiu");
        Assert.False(party[2].Did(r => r.PuppetRemove?.Key == bear));
        Assert.False(party[2].Did(r => r.PuppetRemove?.Key == CoopKeys.Player(1)));
    }

    [Fact]
    public async Task EnemyOfAPlaceNotLoadedYet_GetsNoCopy()
    {
        await using var party = await Party.OpenAsync(new(), new(WholeMap: true));
        party[2].Away = "lobo";
        party.Enemy("lobo", experience: 0, set: (e, _) => e.Position = new Vec3(200, 0, 0));
        await party.Until(() => party[1].Did(r => r.Share?.EntityId == "lobo"), "o inimigo na sala");
        await Task.Delay(4000, TestContext.Current.CancellationToken);
        Assert.False(party[2].Did(r => r.PuppetSpawn?.Key == CoopKeys.Enemy(0)));
        party[2].Away = "";
        await party.Until(() => party[2].Did(r => r.PuppetBind?.EntityId == "lobo"), "ligado assim que carrega");
    }

    [Theory]
    [InlineData("0x01", 0, true)]
    [InlineData("0x02", 0, false)]
    [InlineData("0x01", 100, false)]
    public async Task EnemyMadeInTheGame_IsTheSameOnlyWithTheSameRecord_AndNear(string record, double awayM, bool same)
    {
        await using var party = await Party.OpenAsync(new());
        party.Enemy("lobo", experience: 0, set: (e, isHost) =>
        {
            e.Extra["dynamic"] = Value.From(true);
            e.Extra["record"] = Value.From(isHost ? "0x01" : record);
            e.Position = new Vec3(e.Position.X + (isHost ? 0 : awayM), e.Position.Y, e.Position.Z);
        });
        await party.Until(() => party[2].Did(r => r.PuppetBind is not null || r.PuppetSpawn?.Base == "0x01"), "o inimigo na Bia");
        Assert.Equal(same, party[2].Did(r => r.PuppetBind?.EntityId == "lobo"));
    }

    [Fact]
    public async Task Xp_IsLeftToTheGame_WhenItDoesNotInform()
    {
        await using var party = await Party.OpenAsync(new());
        var enemy = party.Enemy("lobo", experience: 0);
        await party.Until(() => party[1].Did(r => r.Share?.EntityId == "lobo"), "o inimigo na sala");
        party[1].Emit(EventTypes.EntityDamaged, "lobo", "jogador");
        (enemy.Alive, enemy.Health) = (false, 0);
        await party.Until(() => party[1].Did(r => r.LootRead?.EntityId == "lobo"), "a morte vista");
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(party.Games, g => g.Did(r => r.Experience is not null));
    }

    [Fact]
    public async Task Rules_AreInTheInvite_AndAChangeReachesEveryone()
    {
        await using var party = await Party.OpenAsync(new() { Loot = LootShare.Raffle });
        await party.Until(() => party.Card?.Options?.Loot == LootShare.Raffle, "as regras no convite");
        await party.Until(() => party.Plays.All(p => p.View.Options.Loot == LootShare.Raffle), "as regras em todos");
        Assert.DoesNotContain(party[2].Notices, t => t.Contains("mudou as regras", StringComparison.Ordinal));

        party.Plays[1].SetOptions(new() { FriendlyFire = true }); // convidado não manda
        party.Plays[0].SetOptions(new() { Loot = LootShare.First, Xp = XpShare.Killer });
        await party.Until(() => party.Card?.Options is { Loot: LootShare.First, Xp: XpShare.Killer }, "as regras novas no convite");
        await party.Until(() => party.Plays.All(p => p.View.Options is { Loot: LootShare.First, FriendlyFire: false }), "as regras novas em todos");
        await party.Until(() => party[2].Notices.Any(t => t.Contains("mudou as regras", StringComparison.Ordinal)), "o aviso");
    }

    [Fact]
    public async Task Hands_AreToldToEveryone_AndDoNotRemakeThePuppet()
    {
        await using var party = await Party.OpenAsync(new());
        party[2].Hands = true;
        await party.Until(() => party.Plays.All(p => p.View.Players.Single(x => x.Id == 2).Hands), "todos sabem que a Bia tem mãos");
        Assert.All(party.Plays, p => Assert.False(p.View.Players.Single(x => x.Id == 3).Hands));
        await party.Until(() => party[1].Did(r => r.PuppetSpawn?.Key == CoopKeys.Player(2)), "o boneco da Bia");
        var spawned = party[1].Requests.Count(r => r.PuppetSpawn?.Key == CoopKeys.Player(2));

        party[2].Hands = false; // tirou o headset
        await party.Until(() => party.Plays.All(p => !p.View.Players.Single(x => x.Id == 2).Hands), "todos sabem que não tem mais");
        Assert.Equal(spawned, party[1].Requests.Count(r => r.PuppetSpawn?.Key == CoopKeys.Player(2)));
    }

    /// <summary>A hora de verdade, que o teste pode adiantar.</summary>
    private sealed class Clock : TimeProvider
    {
        private long _ahead;

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref _ahead));

        public void Advance(TimeSpan by) => Interlocked.Add(ref _ahead, by.Ticks);
    }

    private sealed class Party : IAsyncDisposable
    {
        private readonly List<Channel<CoopUpdate>> _inbox = [];
        private readonly Dictionary<string, EntityState> _enemies = [];

        public List<Game> Games { get; } = [];

        public List<CoopPlay> Plays { get; } = [];

        public CoopRoomCard? Card { get; private set; }

        /// <summary>O que se manda a este convidado se perde: a internet dele caiu.</summary>
        public volatile uint Deaf;

        public Game this[uint peer] => Games[(int)peer - 1];

        public CoopOptions Options { get; private init; } = new();

        public Clock Time { get; } = new();

        /// <summary>O convidado cai: o host o esquece, e o ModBridge dele fecha.</summary>
        public async Task DropAsync(uint peer)
        {
            var room = Room(1);
            room.Peers.Remove(room.Peers.Single(p => p.Id == peer));
            _inbox[0].Writer.TryWrite(new CoopUpdate { Room = room });
            await Plays[(int)peer - 1].DisposeAsync();
            await Until(() => Plays[0].View.Players.All(p => p.Id != peer), "o host soube que saiu");
        }

        /// <summary>E volta, com o ModBridge aberto de novo.</summary>
        public void Return(uint peer)
        {
            var at = (int)peer - 1;
            _inbox[at] = Channel.CreateUnbounded<CoopUpdate>();
            _inbox[0].Writer.TryWrite(new CoopUpdate { Room = Room(1) });
            _inbox[at].Writer.TryWrite(new CoopUpdate { Room = Room(peer) });
            Plays[at] = Play(peer);
            Plays[at].Start();
        }

        /// <summary>A ligação de um convidado com o host cai, ou volta.</summary>
        public void HostReady(uint peer, bool ready)
        {
            var room = Room(peer);
            room.Peers.Single(p => p.Id == 1).Ready = ready;
            _inbox[(int)peer - 1].Writer.TryWrite(new CoopUpdate { Room = room });
        }

        private CoopPlay Play(uint peer) => new(
            this[peer], new Link(this, peer), Room(peer), new CoopSelf { Name = $"J{peer}", Token = $"codigo-de-teste-{peer}" }, Options, clock: Time, saves: this[peer]);

        public static Task<Party> OpenAsync(CoopOptions options, CoopSupport? support = null, params CoopLook[] looks) => OpenAsync(options, support, null, looks);

        /// <param name="before">O que já havia em cada jogo antes de a sala abrir.</param>
        public static async Task<Party> OpenAsync(CoopOptions options, CoopSupport? support, Action<Party>? before, params CoopLook[] looks)
        {
            var party = new Party { Options = options };
            for (uint peer = 1; peer <= 3; peer++)
            {
                party.Games.Add(new Game { About = new("jogo", "2.5", "1.2.3", support ?? new(true, true)), Looks = looks });
                party._inbox.Add(Channel.CreateUnbounded<CoopUpdate>());
                party.Plays.Add(party.Play(peer));
                party._inbox[^1].Writer.TryWrite(new CoopUpdate { Room = Room(peer) });
            }

            before?.Invoke(party);
            party.Plays.ForEach(p => p.Start());
            await party.Until(() => party.Plays.All(p => p.View.InRegion || p.IsHost), "todos na região do host");
            return party;
        }

        /// <summary>Um jogo que só divide o progresso, já lido nos três.</summary>
        public static async Task<Party> OpenProgressAsync(Action<Party>? set = null, bool hostBase = false)
        {
            var party = await OpenAsync(new(), s_onlyProgress with { HostBase = hostBase });
            set?.Invoke(party);
            await party.Until(() => party.Plays.All(p => p.View.Progress!.Ready), "o progresso lido");
            return party;
        }

        public void Loot(string id, params LootItem[] items)
        {
            foreach (var game in Games)
            {
                // Item de missão é do save de cada um: aqui só o host tem.
                game.Contents[id] = game == Games[0] ? items : [.. items.Where(i => !i.Quest)];
                var chest = new WorldObject { Id = id, Kind = ObjectKinds.Container, Name = "Arca", Position = new Vec3(2, 0, 0) };
                chest.Extra["owned"] = Value.From(false);
                chest.Extra["storage"] = Value.From(false);
                game.Objects.Add(chest);
            }
        }

        public EntityState Enemy(string id, double experience, bool guests = true, Action<EntityState, bool>? set = null)
        {
            EntityState? host = null;
            foreach (var game in guests ? Games : Games.Take(1))
            {
                var e = new EntityState { Ref = new EntityRef { Id = id }, Type = "lobo", Name = "Lobo", Position = new Vec3(3, 0, 0), Health = 100, MaxHealth = 100, Alive = true, World = "mapa" };
                e.Tags.Add("hostile");
                if (experience > 0)
                {
                    e.Extra["experience"] = Value.From(experience);
                }

                set?.Invoke(e, host is null);
                host ??= e;
                game.Npcs.Add(e);
            }

            return host!;
        }

        public async Task Until(Func<bool> done, string what)
        {
            for (var i = 0; i < 1000; i++)
            {
                if (done())
                {
                    return;
                }

                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            Assert.Fail($"não aconteceu: {what}. {string.Join(" | ", Plays.Select(p => p.View.Problem))}");
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var play in Plays)
            {
                await play.DisposeAsync();
            }
        }

        private static CoopRoom Room(uint self)
        {
            var room = new CoopRoom { Role = self == 1 ? CoopRole.Host : CoopRole.Guest, SelfPeer = self, MaxPlayers = 8 };
            room.Peers.AddRange(Enumerable.Range(1, 3).Select(n => new CoopPeer { Id = (uint)n, Name = $"J{n}", Self = n == self, Ready = true }));
            return room;
        }

        private sealed class Link(Party party, uint self) : ICoopLink
        {
            public Task SendAsync(uint peer, string topic, ReadOnlyMemory<byte> data, CancellationToken ct)
            {
                Assert.True(self == 1 || peer == 1, "convidado só fala com o host");
                foreach (var to in Enumerable.Range(1, 3).Where(n => n != self && n != party.Deaf && self != party.Deaf && (peer == 0 || n == peer)))
                {
                    party._inbox[to - 1].Writer.TryWrite(new CoopUpdate { Message = new CoopMessage { Peer = self, Topic = topic, Data = ByteString.CopyFrom(data.Span) } });
                }

                return Task.CompletedTask;
            }

            public IAsyncEnumerable<CoopUpdate> WatchAsync(CancellationToken ct) => party._inbox[(int)self - 1].Reader.ReadAllAsync(ct);

            public Task DescribeAsync(ReadOnlyMemory<byte> rules, CancellationToken ct)
            {
                Assert.Equal(1u, self);
                party.Card = CoopRoomCard.Read(new CoopInviteInfo { Rules = ByteString.CopyFrom(rules.Span) });
                return Task.CompletedTask;
            }

            public Task ApproveAsync(uint peer, bool accept, CancellationToken ct) => Task.CompletedTask;

            public Task KickAsync(uint peer, CancellationToken ct) => Task.CompletedTask;

            public Task LeaveAsync(CancellationToken ct) => Task.CompletedTask;
        }
    }

    private sealed partial class Game : ICoopGame
    {
        private readonly CoopAbout _about = null!;

        public required CoopAbout About
        {
            get => Old ? _about with { Support = _about.Support with { Confirmed = false } } : _about;
            init => _about = value;
        }

        public IReadOnlyList<CoopLook> Looks { get; init; } = [];

        private readonly Channel<GameEvent> _events = Channel.CreateUnbounded<GameEvent>();

        public ConcurrentQueue<CoopRequest> Requests { get; } = [];

        public ConcurrentQueue<string> Notices { get; } = [];

        /// <summary>Está na lista, mas já saiu de perto quando a sala o pede.</summary>
        public string Gone { get; set; } = "";

        /// <summary>Já não está na lista.</summary>
        public string Away { get; set; } = "";

        /// <summary>Um personagem de missão deste save: está vivo aqui e não aceita ser ligado.</summary>
        public string OfAQuest { get; set; } = "";

        public ConcurrentBag<EntityState> Npcs { get; } = [];

        public ConcurrentBag<WorldObject> Objects { get; } = [];

        public ConcurrentDictionary<string, LootItem[]> Contents { get; } = [];

        public volatile bool Hands;

        public bool Did(Func<CoopRequest, bool> what) => Requests.Any(what);

        public int Got(string item) => Requests.Where(r => r.LootTake is not null).SelectMany(r => r.LootTake.Items).Where(i => i.Id == item).Sum(i => i.Count);

        public bool Removed(string item) => Did(r => r.LootRemove?.Items.Any(i => i.Id == item) == true);

        public void Open(string id) => Emit(EventTypes.CoopLootRequested, "jogador", id);

        public void Emit(string type, string source, string target, params (string Key, object Value)[] data)
        {
            var e = new Event { Type = type, Source = new EntityRef { Id = source }, Target = new EntityRef { Id = target } };
            foreach (var (key, value) in data)
            {
                e.Data[key] = Value.From(value);
            }

            _events.Writer.TryWrite(new GameEvent(e));
        }

        /// <summary>O jogo só termina de criar um corpo quando isto acabar.</summary>
        public TaskCompletionSource? SlowBirth { get; set; }

        /// <summary>O registro que este jogo não sabe criar, e o que acontece a cada vez que tenta.</summary>
        public string? Impossible { get; set; }

        public Action? Failed { get; set; }

        public async Task<CommandReply> ControlAsync(CoopRequest request, CancellationToken ct)
        {
            Requests.Enqueue(request.Clone());
            if (request.Share is { EntityId.Length: > 0 } share && share.EntityId == Gone)
            {
                throw new ModBridgeNotFoundException("essa entidade não está por perto");
            }

            if (request.PuppetBind is { EntityId.Length: > 0 } bind && bind.EntityId == OfAQuest)
            {
                throw new ModBridgeException("é de uma missão");
            }

            var reply = new CommandReply();
            if (request.PuppetSpawn is { } spawn)
            {
                await (SlowBirth?.Task.WaitAsync(ct) ?? Task.CompletedTask);
                if (spawn.Base.Length > 0 && spawn.Base == Impossible)
                {
                    Failed?.Invoke();
                    throw new ModBridgeException("não sei criar esse personagem");
                }

                reply.Data["entity_id"] = Value.From($"boneco-{spawn.Key}");
            }
            else if (request.LootRead is { } read)
            {
                var list = new ValueList();
                foreach (var item in Contents.GetValueOrDefault(read.EntityId) ?? [])
                {
                    var map = new ValueMap();
                    map.Fields["id"] = Value.From(item.Id);
                    map.Fields["name"] = Value.From(item.Name);
                    map.Fields["count"] = Value.From(item.Count);
                    map.Fields["quest"] = Value.From(item.Quest);
                    map.Fields["money"] = Value.From(item.Money);
                    list.Values.Add(new Value { MapValue = map });
                }

                reply.Data["items"] = new Value { ListValue = list };
            }

            Summon(request, reply);
            Progress(request, reply);
            return reply;
        }

        /// <summary>O mapa da pessoa, e os outros que o jogo dela tem carregados.</summary>
        public string World { get; set; } = "mapa";

        public string Near { get; set; } = "";

        public Task<EntityState> PlayerAsync(CancellationToken ct) => Task.FromResult(new EntityState
        {
            Ref = new EntityRef { Id = "jogador" }, Position = new Vec3(0, 0, 0), World = World, Health = 100, MaxHealth = 100, Alive = true,
            Extra = { ["worlds"] = Value.From(Near) },
        });

        // Uma cópia, como no jogo de verdade: o que muda depois da leitura só aparece na próxima.
        public Task<IReadOnlyList<EntityState>> NpcsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<EntityState>>([.. Npcs.Where(e => e.Ref.Id != Away).Select(e => e.Clone())]);

        public Task<IReadOnlyList<EntityState>> CompanionsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<EntityState>>([]);

        public Task<IReadOnlyList<WorldObject>> LootablesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<WorldObject>>([.. Objects]);

        public Task<WorldState> WorldAsync(CancellationToken ct) => Task.FromResult(WithPlaces(new WorldState { World = "mapa", SaveId = SaveId, DayLengthMs = 86_400_000 }));

        public Task SetTimeAsync(long timeOfDayMs, CancellationToken ct) => Task.CompletedTask;

        public Task SetWeatherAsync(string weather, CancellationToken ct) => Task.CompletedTask;

        public Task TeleportAsync(string? entityId, Vec3 position, float yaw, string world, CancellationToken ct) => Task.CompletedTask;

        public Task DespawnAsync(string entityId, CancellationToken ct) => Task.CompletedTask;

        public Task NoticeAsync(string text, CancellationToken ct)
        {
            Notices.Enqueue(text);
            return Task.CompletedTask;
        }

        public Task VoiceAsync(string entityId, CompanionVoiceChunk chunk, CancellationToken ct) => Task.CompletedTask;

        public Task<bool> HasHandsAsync(CancellationToken ct) => Task.FromResult(Hands);

        public async IAsyncEnumerable<GameEvent> EventsAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var e in _events.Reader.ReadAllAsync(ct))
            {
                yield return e;
            }
        }
    }
}
