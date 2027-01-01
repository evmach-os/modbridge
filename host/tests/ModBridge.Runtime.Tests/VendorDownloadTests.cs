using System.Text;
using ModBridge.Runtime.Updates;
using Xunit;

namespace ModBridge.Runtime.Tests;

public sealed class VendorDownloadTests : IDisposable
{
    private const string Raw = "/raw/fabricante/arquivos/v1.2.3/";
    private static readonly byte[] s_license = Encoding.UTF8.GetBytes("licença");
    private static readonly byte[] s_one = [1, 2, 3, 4];
    private static readonly byte[] s_two = [5, 6, 7];

    private readonly LocalServer _server = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mb-fabricante-" + Guid.NewGuid().ToString("N"));

    public VendorDownloadTests()
    {
        _server.Files[Raw + "LICENSE.txt"] = s_license;
        _server.Files[Raw + "bin/um.dll"] = s_one;
        _server.Files[Raw + "bin/dois.dll"] = s_two;
    }

    public void Dispose()
    {
        _server.Dispose();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private VendorDownload New() => new(new("Fabricante", "fabricante/arquivos", "1.2.3", "bin/"),
        [new("um.dll", s_one.Length, LocalServer.Sha(s_one)), new("dois.dll", s_two.Length, LocalServer.Sha(s_two))], _server.Address);

    [Fact]
    public async Task OnlyWhatIsMissing_ComesFromTheMaker_AfterTheLicense()
    {
        using var maker = New();
        var (text, sha) = await maker.LicenseAsync(TestUtil.Ct);
        Assert.Equal("licença", text);
        Assert.Equal(s_two.Length, maker.SizeOf(["dois.dll"]));

        await maker.BringAsync(_folder, ["dois.dll"], sha, TestUtil.Ct);

        Assert.Equal(["dois.dll"], Directory.GetFiles(_folder).Select(Path.GetFileName));
        Assert.Equal(s_two, File.ReadAllBytes(Path.Combine(_folder, "dois.dll")));
        Assert.Equal("ModBridge", _server.UserAgent);
    }

    [Fact]
    public async Task WithoutTheLicenseAccepted_NothingIsDownloaded()
    {
        using var maker = New();
        await Assert.ThrowsAsync<UpdateException>(() => maker.BringAsync(_folder, ["um.dll"], "", TestUtil.Ct));
        Assert.DoesNotContain(_server.Asked, a => a.EndsWith(".dll", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFileThatIsNotTheOneWeChecked_IsThrownAway_AndTheOldOneStays()
    {
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "um.dll");
        File.WriteAllText(file, "o de antes");
        _server.Files[Raw + "bin/um.dll"] = [9, 9, 9, 9];
        using var maker = New();

        await Assert.ThrowsAsync<UpdateException>(() => maker.BringAsync(_folder, ["um.dll"], LocalServer.Sha(s_license), TestUtil.Ct));

        Assert.Equal("o de antes", File.ReadAllText(file));
        Assert.Single(Directory.GetFiles(_folder));
    }
}
