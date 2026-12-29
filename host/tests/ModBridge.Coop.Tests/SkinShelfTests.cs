using Xunit;

namespace ModBridge.Coop.Tests;

public class SkinShelfTests
{
    [Fact]
    public void Keep_TheSameNameChangesIt_AndEachGameHasItsOwn()
    {
        var all = SkinShelf.Keep([], "a", " Rainha ", "a-1:aa");
        all = SkinShelf.Keep(all, "b", "Rainha", "b-1:bb");
        all = SkinShelf.Keep(all, "a", "rainha", "a-1:cc");
        Assert.Equal(("a-1:cc", "b-1:bb"), (SkinShelf.BodyOf(all, "a", "Rainha"), SkinShelf.BodyOf(all, "b", "Rainha")));
        Assert.Equal(2, all.Count);

        // Apagado ou nunca escolhido: o corpo da própria pessoa.
        all = SkinShelf.Drop(all, "a", "Rainha");
        Assert.Equal(("", "", "b-1:bb"), (SkinShelf.BodyOf(all, "a", "Rainha"), SkinShelf.BodyOf(all, "b", null), SkinShelf.BodyOf(all, "b", "Rainha")));
    }

    [Fact]
    public void Keep_RefusesWhatCannotBeShown()
    {
        Assert.Throws<ArgumentException>(() => SkinShelf.Keep([], "a", "  ", "a-1:aa"));
        Assert.Throws<ArgumentException>(() => SkinShelf.Keep([], "a", new string('x', 33), "a-1:aa"));
        Assert.Throws<ArgumentException>(() => SkinShelf.Keep([], "a", "Rainha", ""));
        IReadOnlyList<CoopSkin> full = [.. Enumerable.Range(0, SkinShelf.Most).Select(i => new CoopSkin("a", $"v{i}", "a-1:aa"))];
        Assert.Throws<ArgumentException>(() => SkinShelf.Keep(full, "a", "outro", "a-1:aa"));
        Assert.Equal(SkinShelf.Most, SkinShelf.Keep(full, "a", "v3", "a-1:bb").Count);
    }
}
