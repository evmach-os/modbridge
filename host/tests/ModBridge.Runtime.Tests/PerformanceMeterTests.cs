using System.Collections.Concurrent;
using System.Text.Json;
using Xunit;

namespace ModBridge.Runtime.Tests;

public sealed class PerformanceMeterTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "modbridge-desempenho-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void The_register_is_on_until_someone_turns_it_off()
    {
        var files = new PerformanceFiles(_folder);
        Assert.True(files.RegisterOn);
        files.RegisterOn = false;
        Assert.False(files.RegisterOn);
        Assert.True(File.Exists(Path.Combine(_folder, "registro-desligado")));
        files.RegisterOn = true;
        Assert.True(files.RegisterOn);
    }

    [Fact]
    public void The_register_of_the_day_is_read_while_the_bridge_writes_it()
    {
        Directory.CreateDirectory(_folder);
        var files = new PerformanceFiles(_folder);
        var day = new DateTime(2026, 12, 9);
        Assert.Null(files.ReadRegister(day));
        using var writing = new FileStream(Path.Combine(_folder, "quadros-lentos-2026-12-09.csv"), FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        writing.Write("tipo;hora\n"u8);
        writing.Flush();
        Assert.Equal("tipo;hora\n", files.ReadRegister(day));
    }

    [Fact]
    public void The_newest_measure_comes_first_and_a_broken_one_is_left_out()
    {
        var measures = Path.Combine(_folder, "medidas");
        Directory.CreateDirectory(measures);
        File.WriteAllText(Path.Combine(measures, "2026-12-01-100000.json"), """{"seconds":1}""");
        File.WriteAllText(Path.Combine(measures, "2026-12-02-100000.json"), """{"seconds":2}""");
        File.WriteAllText(Path.Combine(measures, "2026-12-03-100000.json"), "{");
        var files = new PerformanceFiles(_folder);
        Assert.Equal(["2026-12-02-100000", "2026-12-01-100000"], files.Kept().Select(k => k.Id));
        files.Forget("2026-12-01-100000");
        Assert.Equal(2, Assert.Single(files.Kept()).Result.GetProperty("seconds").GetInt32());
    }

    [Theory]
    [InlineData("")]
    [InlineData("..\\..\\studio")]
    [InlineData("../studio")]
    [InlineData("C:studio")]
    public void Only_a_measure_can_be_forgotten(string id) => Assert.Throws<ArgumentException>(() => new PerformanceFiles(_folder).Forget(id));

    [Fact]
    public async Task Without_the_program_it_says_so()
    {
        using var meter = new PerformanceMeter((_, _) => { }, (_, _) => { }, Path.Combine(_folder, "nao-existe.exe"));
        await Assert.ThrowsAsync<FileNotFoundException>(() => meter.StartAsync(recording: false, TestContext.Current.CancellationToken));
        Assert.False(meter.Active);
    }

    /// <summary>Com o <c>modbridge.exe</c> de verdade: a gravação toma o lugar do ao vivo, sair da tela não a para, e só ela traz resultado.</summary>
    [Fact]
    public async Task A_recording_takes_over_and_ends_with_its_result()
    {
        Assert.SkipWhen(BridgeLocator.FindCliExe() is null, "modbridge.exe não compilado");
        var ct = TestContext.Current.CancellationToken;
        var lines = new ConcurrentQueue<(string Kind, bool Recording)>();
        var ended = new ConcurrentQueue<(bool Recording, string? Error)>();
        using var meter = new PerformanceMeter((line, recording) => lines.Enqueue((line.GetProperty("kind").GetString()!, recording)), (r, e) => ended.Enqueue((r, e)), home: _folder);
        await meter.StartAsync(recording: false, ct);
        await Until(() => lines.Contains(("now", false)), ct);
        await meter.StartAsync(recording: true, ct);
        Assert.True(meter.Recording);
        Assert.Empty(ended);
        await meter.StopAsync(onlyLive: true);
        Assert.True(meter.Recording);
        await Until(() => lines.Contains(("now", true)), ct);
        await meter.StopAsync();
        Assert.False(meter.Active);
        Assert.Equal([(true, null)], ended);
        Assert.Contains(("result", true), lines);
        Assert.DoesNotContain(("result", false), lines);
        Assert.Single(new PerformanceFiles(Path.Combine(_folder, "desempenho")).Kept());
    }

    private static async Task Until(Func<bool> done, CancellationToken ct)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(100, ct);
        }

        Assert.True(done());
    }
}
