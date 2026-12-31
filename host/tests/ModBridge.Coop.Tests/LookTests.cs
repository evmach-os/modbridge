using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Coop.Tests;

/// <summary>A aparência de cada jogador.</summary>
public sealed class LookTests
{
    private static readonly CoopLook[] s_looks = [new("heroi", "Herói"), new("policial-1", "Policial 1"), new("policial-2", "Policial 2")];

    private static string Given(params string[] wanted) =>
        string.Join(' ', LookRules.Share(s_looks, wanted.Select((w, i) => (w, i)).ToDictionary(x => (uint)x.i + 1, x => x.w)).OrderBy(g => g.Key).Select(g => g.Value));

    [Fact]
    public void NobodyLooksLikeTheHost_NorLikeEachOther()
    {
        Assert.Equal("heroi policial-1 policial-2", Given("", "", ""));
        Assert.Equal("heroi policial-2 policial-1", Given("", "policial-2", "policial-2"));
        Assert.Equal("heroi policial-1", Given("", "heroi"));
        Assert.Equal("policial-1 heroi policial-2", Given("policial-1", "heroi", ""));
        // O host cedeu a do herói e ninguém a pediu: alguém fica com ela.
        Assert.Equal("policial-1 heroi policial-2", Given("policial-1", "", ""));
        // Uma que este jogo não tem.
        Assert.Equal("heroi policial-1", Given("mod:nada", "mod:nada"));
        // Mais gente que aparências: repete, mas nunca a do host.
        Assert.DoesNotContain("heroi", Given("", "", "", "", "")["heroi".Length..]);
        Assert.Empty(LookRules.Share([], new Dictionary<uint, string> { [1] = "" }));
        Assert.Equal("a", LookRules.Share([new("a", "A")], new Dictionary<uint, string> { [2] = "" })[2]);
    }

    [Fact]
    public void Offered_IsWhatTheGameDeclares_WithoutRubbish()
    {
        static Value Look(string id, string name)
        {
            var map = new ValueMap();
            map.Fields["id"] = Value.From(id);
            map.Fields["name"] = Value.From(name);
            return new Value { MapValue = map };
        }

        var list = new ValueList { Values = { Look("a", "A"), Look("a", "de novo"), Look("", "sem id"), Look("b", new string('x', 65)), Value.From("solto") } };
        var capability = new Capability { Name = CapabilityNames.CoopPuppet };
        capability.Params["looks"] = new Value { ListValue = list };
        Assert.Equal([new("a", "A")], SessionGame.Offered(new CapabilitySet([capability])));
        Assert.Empty(SessionGame.Offered(new CapabilitySet([])));
    }
}
