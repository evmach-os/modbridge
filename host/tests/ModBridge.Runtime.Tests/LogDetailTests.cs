using ModBridge.Runtime.Diagnostics;
using Xunit;

namespace ModBridge.Runtime.Tests;

public sealed class LogDetailTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), $"mb-detalhe-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_home))
        {
            Directory.Delete(_home, recursive: true);
        }
    }

    // O nome do arquivo e o texto são os que o mb-detail lê dentro do jogo.
    [Fact]
    public void TheChoice_IsWrittenAsTheGameReadsIt()
    {
        var detail = new LogDetail(_home);
        Assert.False(detail.On);
        detail.Set(false);
        detail.Set(true);
        Assert.True(detail.On);
        Assert.Equal("detalhado"u8.ToArray(), File.ReadAllBytes(Path.Combine(_home, "registro.txt")));
        detail.Set(false);
        Assert.False(detail.On);
        Assert.Empty(Directory.GetFiles(_home));
    }

    [Fact]
    public void ADetailedReport_TakesMoreOfEachLog()
    {
        Directory.CreateDirectory(_home);
        var log = Path.Combine(_home, "jogo.log");
        File.WriteAllLines(log, Enumerable.Range(0, 50_000).Select(i => $"linha {i}"));
        string Text(bool detailed) => DiagnosticReport.Build([], [("jogo.log", log)], "1", new ReportRedactor([]), detailed)[1].Text;
        Assert.DoesNotContain("linha 1\n", Text(false).ReplaceLineEndings("\n"));
        Assert.Contains("linha 1\n", Text(true).ReplaceLineEndings("\n"));
        Assert.Contains("linha 49999", Text(false));
    }
}
