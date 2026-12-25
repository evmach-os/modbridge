using System.Diagnostics;
using ModBridge.Llm;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>
/// <see cref="AiStatusMonitor"/> contra o FakeMotor (servidor motorllm.v1 em named pipe) e com um endereço sem motor;
/// mais a lógica pura do resumo (IA-CONTRACTS §5).
/// </summary>
public sealed class AiStatusMonitorTests
{
    private const string Gemma = "gemma-4-E2B-it";
    private const string Qwen = "Qwen3.5-0.8B";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Monitor sem laço rápido: os testes consultam com <see cref="AiStatusMonitor.RefreshAsync"/>.</summary>
    private static AiStatusMonitor NewMonitor(string address, bool enabled = true, TimeSpan? poll = null) =>
        new(new AiStatusMonitorOptions
        {
            Address = address,
            Enabled = enabled,
            PollInterval = poll ?? TimeSpan.FromMinutes(5),
        });

    [Fact]
    public async Task FakeMotor_Available_WithModelsAndGpus_SummaryMentionsDefaultModel()
    {
        await using var motor = await FakeMotor.StartAsync();
        await using var monitor = NewMonitor(motor.AddressText);

        await monitor.StartAsync(Ct);

        var s = monitor.Current;
        Assert.True(s.Enabled);
        Assert.True(s.Available);
        Assert.Equal(motor.AddressText, s.Address);
        Assert.Equal(Gemma, s.DefaultModel);
        Assert.Contains(s.Models, m => m.Name == Gemma && m.IsDefault && m.IsReady);
        Assert.Contains(s.Models, m => m.Name == Qwen && m.State == "NoDisco" && !m.IsReady);
        Assert.False(string.IsNullOrWhiteSpace(s.MotorVersion));
        Assert.NotEmpty(s.Gpus); // o FakeMotor informa duas placas falsas
        Assert.All(s.Gpus, g => Assert.True(g.VramFree <= g.VramTotal, $"VRAM livre maior que a total na placa {g.Index}"));
        Assert.StartsWith($"IA: pronta — {Gemma} na VRAM", s.Summary);
        Assert.Contains("gpu:0", s.Summary);

        // Nada mudou: consultar de novo não dispara Changed.
        var changes = 0;
        monitor.Changed += (_, _) => Interlocked.Increment(ref changes);
        await monitor.RefreshAsync(Ct);
        await monitor.RefreshAsync(Ct);
        Assert.Equal(0, Volatile.Read(ref changes));
    }

    [Fact]
    public async Task FakeMotor_Changed_FiresWhenModelLoads()
    {
        await using var motor = await FakeMotor.StartAsync();
        await using var monitor = NewMonitor(motor.AddressText);
        await monitor.StartAsync(Ct);
        Assert.Contains(monitor.Current.Models, m => m.Name == Qwen && !m.IsReady);

        var loaded = new TaskCompletionSource<AiStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.Changed += (_, status) =>
        {
            if (status.Models.Any(m => m.Name == Qwen && m.IsReady))
            {
                loaded.TrySetResult(status);
            }
        };

        await using (var client = motor.CreateClient())
        {
            var model = await client.LoadModelAsync(Qwen, ct: Ct);
            Assert.True(model.IsReady);
        }

        await monitor.RefreshAsync(Ct);
        var status = await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.True(status.Available);
        Assert.Equal(Gemma, status.DefaultModel);
        Assert.Contains(status.Models, m => m.Name == Qwen && m.IsReady);
    }

    [Fact]
    public async Task UnreachableAddress_IsClosed_Quickly()
    {
        var address = $"pipe://mb-teste-sem-motor-{Guid.NewGuid():N}";
        await using var monitor = NewMonitor(address);

        var watch = Stopwatch.StartNew();
        await monitor.StartAsync(Ct);
        watch.Stop();

        var s = monitor.Current;
        Assert.True(s.Enabled);
        Assert.False(s.Available);
        Assert.Equal("IA: motor-llm fechado", s.Summary);
        Assert.Equal(AiStatus.ClosedSummary, s.Summary);
        Assert.Empty(s.Models);
        Assert.Empty(s.Gpus);
        Assert.Null(s.MotorVersion);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"a consulta demorou {watch.Elapsed.TotalSeconds:0.0} s");
    }

    [Fact]
    public async Task Disabled_MakesNoRequests_UntilEnabled()
    {
        await using var motor = await FakeMotor.StartAsync();
        await using var monitor = NewMonitor(motor.AddressText, enabled: false, poll: TimeSpan.FromMilliseconds(50));
        var changes = 0;
        monitor.Changed += (_, _) => Interlocked.Increment(ref changes);

        await monitor.StartAsync(Ct);
        await Task.Delay(300, Ct); // várias voltas do laço
        await monitor.RefreshAsync(Ct);

        // O motor está no ar: Available falso (sem modelos) prova que ninguém perguntou nada a ele.
        var s = monitor.Current;
        Assert.False(s.Enabled);
        Assert.False(s.Available);
        Assert.Equal("IA: desligada", s.Summary);
        Assert.Empty(s.Models);
        Assert.Equal(0, Volatile.Read(ref changes));
        Assert.Empty(motor.Requests);
        Assert.Empty(motor.OpenSessions);

        // Religado: volta a consultar.
        monitor.Enabled = true;
        await monitor.RefreshAsync(Ct);
        Assert.True(monitor.Current.Enabled);
        Assert.True(monitor.Current.Available);
        Assert.True(Volatile.Read(ref changes) >= 1);

        // Desligado de novo: "desligada" na hora.
        monitor.Enabled = false;
        Assert.Equal("IA: desligada", monitor.Current.Summary);
        Assert.False(monitor.Current.Available);
    }

    // ------------------------------------------------------------------ lógica pura

    private static LlmModel Model(string name, string state, string device, bool isDefault = false, float progress = 0) =>
        new(name, state, device, isDefault, Image: true, Json: true, Tools: true, Thinking: false) { Progress = progress };

    [Fact]
    public void Summary_Loading_ShowsPercent()
    {
        var summary = AiStatusMonitor.Summarize([Model(Gemma, "NaVram", "gpu:0", isDefault: true), Model(Qwen, "Carregando", "gpu:1", progress: 0.4f)]);
        Assert.Equal($"IA: carregando {Qwen} (40%)", summary);
    }

    [Fact]
    public void Summary_Ready_PrefersDefaultModel()
    {
        Assert.Equal(
            $"IA: pronta — {Gemma} na VRAM (gpu:0)",
            AiStatusMonitor.Summarize([Model(Qwen, "NaVram", "gpu:1"), Model(Gemma, "NaVram", "gpu:0", isDefault: true)]));
        Assert.Equal(
            $"IA: pronta — {Qwen} na RAM (cpu)",
            AiStatusMonitor.Summarize([Model(Gemma, "NoDisco", "gpu:0", isDefault: true), Model(Qwen, "NaRam", "cpu")]));
    }

    [Fact]
    public void Summary_NothingLoaded()
    {
        Assert.Equal(
            "IA: motor-llm aberto, nenhum modelo carregado",
            AiStatusMonitor.Summarize([Model(Gemma, "NoDisco", "gpu:0", isDefault: true)]));
    }

    [Theory]
    [InlineData(0f, 0)]
    [InlineData(0.4f, 40)]
    [InlineData(1f, 100)]
    [InlineData(40f, 40)]
    [InlineData(-1f, 0)]
    public void Percent_AcceptsFractionOrPercent(float progress, int expected) =>
        Assert.Equal(expected, AiStatusMonitor.Percent(progress));
}
