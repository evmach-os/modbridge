using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Coop.Tests;

public sealed class RespawnRulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private static RespawnRules Room(params uint[] peers)
    {
        var rules = new RespawnRules();
        foreach (var peer in peers)
        {
            rules.See(peer, true, true, T0);
        }

        return rules;
    }

    [Fact]
    public void WhoDies_WaitsForSomeoneAliveToRest()
    {
        var rules = Room(1, 2, 3);
        Assert.Null(rules.Rested(1, "a"));
        Assert.True(rules.Died(2, "casa"));
        Assert.False(rules.Died(2, "casa"));
        Assert.Null(rules.Tick(1, T0.AddSeconds(30)));
        Assert.Null(rules.Rested(2, "a"));
        rules.Died(1, "casa do host");
        var back = rules.Rested(3, "fogueira")!;
        Assert.Equal([1u, 2u], back.Peers);
        Assert.Equal("fogueira", back.Place);
        Assert.Empty(rules.Fallen);
    }

    [Fact]
    public void AllDead_GoWhereTheHostGoes()
    {
        var rules = Room(1, 2);
        rules.Died(2, "dela");
        rules.Died(1, "dele");
        var back = rules.Tick(1, T0)!;
        Assert.Equal((2, "dele"), (back.Peers.Count, back.Place));
        Assert.Null(rules.Tick(1, T0));

        // Quem está voltando já conta como vivo.
        rules.Died(1, "dele");
        Assert.Null(rules.Tick(1, T0.AddSeconds(5)));
    }

    [Fact]
    public void WhoLeavesDropsOrSitsInTheMenu_DoesNotHoldTheDead()
    {
        var rules = Room(1, 2);
        rules.Died(1, "a");
        rules.See(2, false, true, T0);
        Assert.Null(rules.Tick(1, T0.AddSeconds(9)));
        Assert.NotNull(rules.Tick(1, T0.AddSeconds(11)));

        rules = Room(1, 2);
        rules.Died(1, "a");
        rules.See(2, true, false, T0.AddSeconds(1));
        Assert.Null(rules.Tick(1, T0.AddSeconds(50)));
        Assert.NotNull(rules.Tick(1, T0.AddSeconds(61)));

        rules = Room(1, 2);
        rules.Died(1, "a");
        rules.Forget(2);
        Assert.Equal([1u], rules.Tick(1, T0)!.Peers);

        // O host saiu do jogo: cada um onde o jogo quiser.
        rules = Room(2);
        rules.Died(2, "a");
        Assert.Equal("", rules.Tick(1, T0)!.Place);
    }
}

public sealed partial class PlayTests
{
    private static Task<Party> OpenRespawnAsync() => Party.OpenAsync(new(), new(Respawn: true));

    private static string? BackAt(Game game) => game.Requests.LastOrDefault(r => r.Respawn is { Release: true })?.Respawn.Place;

    [Fact]
    public async Task Dead_WaitUntilAFriendRests()
    {
        await using var party = await OpenRespawnAsync();
        await party.Until(() => party.Games.All(g => g.Did(r => r.Respawn is { Hold: true })), "os três esperam");
        party[2].Emit(EventTypes.CoopFell, "jogador", "", ("place", "casa2"));
        await party.Until(() => party[3].Did(r => r.Respawn?.Fallen.Contains(CoopKeys.Player(2)) == true), "o Caio soube");
        await party.Until(() => party[1].Notices.Any(t => t.StartsWith("J2 morreu", StringComparison.Ordinal)), "o aviso");
        await Task.Delay(600, TestContext.Current.CancellationToken);
        Assert.Null(BackAt(party[2]));

        party[3].Emit(EventTypes.CoopRested, "jogador", "", ("place", "fogueira9"));
        await party.Until(() => BackAt(party[2]) == "fogueira9", "a Bia volta na fogueira do Caio");
        Assert.Equal((null, null), (BackAt(party[1]), BackAt(party[3])));
        await party.Until(() => party[3].Requests.Last(r => r.Respawn is not null).Respawn.Fallen.Count == 0, "ninguém mais está morto");
    }

    [Fact]
    public async Task AllDead_ComeBackWhereTheHostDoes()
    {
        await using var party = await OpenRespawnAsync();
        foreach (var peer in new uint[] { 3, 1, 2 })
        {
            Assert.All(party.Games, g => Assert.Null(BackAt(g)));
            party[peer].Emit(EventTypes.CoopFell, "jogador", "", ("place", $"casa{peer}"));
            await Task.Delay(peer == 2 ? 0 : 400, TestContext.Current.CancellationToken);
        }

        await party.Until(() => party.Games.All(g => BackAt(g) == "casa1"), "todos onde o host nasce");
    }

    [Fact]
    public async Task Dead_WhoIsLeftAlone_ComesBack()
    {
        await using var party = await OpenRespawnAsync();
        party[1].Emit(EventTypes.CoopFell, "jogador", "", ("place", "casa1"));
        party[3].Emit(EventTypes.CoopFell, "jogador", "", ("place", "casa3"));
        await party.Until(() => party[2].Did(r => r.Respawn?.Fallen.Count == 2), "a Bia soube dos dois");
        Assert.Null(BackAt(party[1]));
        await party.DropAsync(2);
        await party.Until(() => BackAt(party[1]) == "casa1" && BackAt(party[3]) == "casa1", "os dois voltam sem a Bia");
        Assert.True(party[2].Did(r => r.Reset is not null), "quem sai fica com o jogo de sempre");
    }

    [Fact]
    public async Task Dead_InAGameWithoutThis_NothingChanges()
    {
        await using var party = await Party.OpenAsync(new());
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.All(party.Games, g => Assert.False(g.Did(r => r.Respawn is not null)));
    }
}
