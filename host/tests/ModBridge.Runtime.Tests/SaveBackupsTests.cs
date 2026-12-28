using ModBridge.Runtime;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>Cópia e volta dos saves, só em pastas de mentira.</summary>
public sealed class SaveBackupsTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modbridge-tests", "saves-" + Guid.NewGuid().ToString("N"));

    private string Saves => Path.Combine(_root, "jogo");

    private string Copies => Path.Combine(_root, "copias");

    private string Slot => Path.Combine(Saves, "0110", "DS.sl2");

    public SaveBackupsTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Slot)!);
        File.WriteAllText(Slot, "antes");
        File.WriteAllText(Path.Combine(Saves, "video.cfg"), "não é save");
    }

    [Fact]
    public void Restore_BringsTheSaveBack_AndKeepsWhatWasThere()
    {
        var copy = SaveBackups.Create("jogo", Saves, "*.sl2", Copies, T0);
        Assert.Equal("0110/DS.sl2", Assert.Single(copy.Files).Name);
        File.WriteAllText(Slot, "depois");

        var found = Assert.Single(SaveBackups.List(Copies));
        var before = SaveBackups.Restore(found, Copies, T0.AddHours(1));
        Assert.Equal("antes", File.ReadAllText(Slot));
        Assert.Equal("não é save", File.ReadAllText(Path.Combine(Saves, "video.cfg")));
        Assert.Equal("depois", File.ReadAllText(Path.Combine(before!.Folder, "0110", "DS.sl2")));
        Assert.Equal([before.Folder, copy.Folder], SaveBackups.List(Copies).Select(b => b.Folder));
        Assert.Empty(Directory.EnumerateFiles(Saves, "*.modbridge-tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Create_WithTheGameWriting_StillCopies_AndTwoInTheSameSecondDoNotMix()
    {
        using var game = new FileStream(Slot, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        var a = SaveBackups.Create("jogo", Saves, "*.sl2", Copies, T0);
        var b = SaveBackups.Create("jogo", Saves, "*.sl2", Copies, T0);
        Assert.NotEqual(a.Folder, b.Folder);
    }

    [Fact]
    public void Create_FailsWithoutSaves_OrWithAFileItCannotRead_AndLeavesNothing()
    {
        Assert.Throws<IOException>(() => SaveBackups.Create("jogo", Path.Combine(_root, "nada"), "*", Copies, T0));
        Assert.Throws<IOException>(() => SaveBackups.Create("jogo", Saves, "*.ess", Copies, T0));
        using var locked = new FileStream(Slot, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Throws<IOException>(() => SaveBackups.Create("jogo", Saves, "*.sl2", Copies, T0));
        Assert.Empty(SaveBackups.List(Copies));
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(Copies, "jogo")));
    }

    [Fact]
    public void Restore_ChangesNothing_WhenTheGameIsOpen_TheCopyIsBroken_OrPointsOutside()
    {
        var copy = SaveBackups.Create("jogo", Saves, "*.sl2", Copies, T0);
        File.WriteAllText(Slot, "depois");
        using (new FileStream(Slot, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            Assert.Throws<IOException>(() => SaveBackups.Restore(copy, Copies, T0));
        }

        Assert.Throws<IOException>(() => SaveBackups.Restore(copy with { Files = [new("../fora.txt", copy.Files[0].Sha256)] }, Copies, T0));
        File.WriteAllText(Path.Combine(copy.Folder, "0110", "DS.sl2"), "mexido");
        Assert.Throws<IOException>(() => SaveBackups.Restore(copy, Copies, T0));
        Assert.Equal("depois", File.ReadAllText(Slot));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
