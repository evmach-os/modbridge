using ModBridge.Coop.Rules;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Coop.Tests;

public sealed partial class PlayTests
{
    [Fact]
    public async Task Look_EachPlayerGetsTheirOwn_AndCanChangeIt()
    {
        await using var party = await Party.OpenAsync(new(), null, new CoopLook("heroi", "Herói"), new("policial-1", "Policial 1"), new("policial-2", "Policial 2"));
        static uint Player(uint peer) => CoopKeys.Player(peer);
        string? Seen(uint by, uint who) => party[by].Requests.LastOrDefault(r => r.PuppetSpawn?.Key == Player(who))?.PuppetSpawn.Appearance;
        string? Worn(uint who) => party[who].Requests.LastOrDefault(r => r.Share?.Key == Player(who))?.Share.Appearance;

        await party.Until(() => (Seen(1, 2), Seen(3, 2), Seen(1, 3), Seen(2, 1)) == ("policial-1", "policial-1", "policial-2", "heroi"), "cada um com a sua");
        await party.Until(() => (Worn(1), Worn(2), Worn(3)) == ("heroi", "policial-1", "policial-2"), "cada um se vê igual");

        party.Plays[1].Wear("heroi"); // já é do host
        party.Plays[2].Wear("policial-1"); // já é da Bia, que escolhe antes
        await party.Until(() => (Worn(2), Worn(3)) == ("policial-1", "policial-2"), "ninguém repete");
        party.Plays[0].Wear("policial-2");
        await party.Until(() => (Worn(1), Worn(2), Seen(2, 1), Seen(3, 2)) == ("policial-2", "heroi", "policial-2", "heroi"), "a troca chega a todos");
        Assert.True(party[2].Did(r => r.PuppetRemove?.Key == Player(1)));
    }

    [Fact]
    public async Task Body_FriendsSeeTheOneThePersonMade_AndItsNewClothes()
    {
        await using var party = await Party.OpenAsync(new());
        var ana = CoopKeys.Player(1);
        string? Born() => party[2].Requests.LastOrDefault(r => r.PuppetSpawn?.Key == ana)?.PuppetSpawn.Body;
        string? Dressed() => party[2].Requests.LastOrDefault(r => r.PuppetEquip?.Key == ana && r.PuppetEquip.Body.Length > 0)?.PuppetEquip.Body;

        party[1].Emit(EventTypes.CoopBody, "jogador", "", ("body", (object)"jogo-1:aa"));
        await party.Until(() => Dressed() == "jogo-1:aa" || Born() == "jogo-1:aa", "o corpo chega aos amigos");
        party[1].Emit(EventTypes.CoopBody, "jogador", "", ("body", (object)"jogo-1:bb"));
        await party.Until(() => Dressed() == "jogo-1:bb", "a roupa nova também");
        Assert.False(party[2].Did(r => r.PuppetRemove?.Key == ana));

        party.Plays[0].UseSkin("jogo-1:cc");
        await party.Until(() => Dressed() == "jogo-1:cc", "a skin fica no lugar do corpo");
        party.Plays[0].UseSkin("");
        await party.Until(() => Dressed() == "jogo-1:bb", "e sai");

        party[1].Emit(EventTypes.CoopBody, "jogador", "", ("body", (object)"<ruim>"));
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.False(party[2].Did(r => r.PuppetEquip?.Body.Contains('<', StringComparison.Ordinal) == true));
    }
}
