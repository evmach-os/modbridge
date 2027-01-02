using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Coop.Tests;

/// <summary>A vida dos inimigos e a dificuldade do host, em cada jogo.</summary>
public sealed partial class PlayTests
{
    private static readonly CoopSupport s_terms = new(FoeHealth: true, Difficulty: true, Target: true);

    [Fact]
    public async Task Terms_EveryGameGetsTheSame_AndTheGuestsPlayAtTheHostsDifficulty()
    {
        await using var party = await Party.OpenAsync(new(), s_terms);
        CoopTerms? Last(uint peer) => party[peer].Requests.LastOrDefault(r => r.Terms is not null)?.Terms;
        await party.Until(() => party.Games.All(g => g.Requests.LastOrDefault(r => r.Terms is not null)?.Terms is { FoeHealth: 1.2, BossHealth: 1.8, Players: 3, Target: CoopTarget.Balanced, Hard: false }), "a vida em cada jogo");

        party[2].Emit(EventTypes.CoopDifficulty, "", "", ("difficulty", "assisted"));
        party[1].Emit(EventTypes.CoopDifficulty, "", "", ("difficulty", "hardcore"));
        await party.Until(() => Last(2)!.Difficulty == "hardcore" && Last(3)!.Difficulty == "hardcore", "a dificuldade do host nos convidados");
        Assert.Equal("", Last(1)!.Difficulty);
        await party.Until(() => party[2].Notices.Any(t => t.Contains("dificuldade do host", StringComparison.Ordinal)), "o aviso à Bia");

        party[1].Emit(EventTypes.CoopDifficulty, "", "", ("difficulty", "professional"));
        await party.Until(() => Last(2)!.Difficulty == "professional", "o host mudou");

        party.Plays[0].SetOptions(new() { Level = FightLevel.Hard, Target = FoeTarget.Nearest });
        await party.Until(() => party.Games.All(g => g.Requests.Last(r => r.Terms is not null).Terms is { FoeHealth: 1.3, BossHealth: 2.2, Hard: true, Target: CoopTarget.Nearest }), "a luta difícil");

        party.Plays[0].SetOptions(new() { FoeLife = 1.5 });
        await party.Until(() => Last(1)!.FoeHealth == 1.5 && Last(3)!.FoeHealth == 1.5, "a regra nova");
    }

    [Fact]
    public async Task Terms_WhoComesLate_AlsoGetsTheDifficulty_AndTheHostAloneIsAlone()
    {
        await using var party = await Party.OpenAsync(new(), s_terms);
        party[1].Emit(EventTypes.CoopDifficulty, "", "", ("difficulty", "hardcore"));
        await party.Until(() => party[3].Did(r => r.Terms?.Difficulty == "hardcore"), "a dificuldade no Caio");
        await party.DropAsync(3);
        await party.Until(() => party[1].Requests.Last(r => r.Terms is not null).Terms.Players == 2, "são dois agora");
        Assert.True(party[3].Requests.Last(r => r.Terms is not null || r.Reset is not null).Reset is not null, "sair desfaz tudo");

        party.Return(3);
        await party.Until(() => party[3].Requests.Last(r => r.Terms is not null || r.Reset is not null).Terms?.Difficulty == "hardcore", "quem volta recebe de novo");
    }

    [Fact]
    public async Task Terms_AGameThatDoesNotKnowThem_IsNeverAsked()
    {
        await using var party = await Party.OpenAsync(new());
        party[1].Emit(EventTypes.CoopDifficulty, "", "", ("difficulty", "hardcore"));
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.All(party.Games, g => Assert.False(g.Did(r => r.Terms is not null)));
    }
}
