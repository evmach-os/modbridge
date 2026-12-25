using System.Collections.Concurrent;
using ModBridge.Llm;
using ModBridge.Testing;
using MotorLlm.Protocolo.V1;
using Xunit;
using static ModBridge.Ai.Tests.LlmClient.LlmTestHelpers;

namespace ModBridge.Ai.Tests.LlmClient;

/// <summary>Modelos, carga, descarga, saúde e <see cref="MotorLlmClient.ModelChanged"/> contra o <see cref="FakeMotor"/>.</summary>
public sealed class LlmModelManagementTests
{
    [Fact]
    public async Task ListModelsAsync_ReportsStateAndCapabilities()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();

        var models = await client.ListModelsAsync(Ct);

        var gemma = Assert.Single(models, m => m.Name == "gemma-4-E2B-it");
        Assert.True(gemma.IsDefault);
        Assert.True(gemma.Image);
        Assert.False(gemma.Audio);
        Assert.Equal("NaVram", gemma.State);
        Assert.True(gemma.IsReady);
        Assert.False(gemma.IsLoading);
        Assert.Equal("gpu:0", gemma.Device);
        Assert.True(gemma.BytesVram > 0);
        Assert.True(gemma.ContextMax > 0);
        var qwen = Assert.Single(models, m => m.Name == "Qwen3.5-0.8B");
        Assert.False(qwen.IsDefault);
        Assert.False(qwen.Image);
        Assert.Equal("NoDisco", qwen.State);
        Assert.False(qwen.IsReady);
        Assert.Equal("gpu:1", qwen.Device);
    }

    [Fact]
    public async Task LoadModelAsync_ReportsProgress_AndRaisesModelChanged()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();
        await client.Session("abre-o-canal").AskAsync("oi", ct: Ct); // os EstadoModelo chegam pelo canal
        var changes = new ConcurrentQueue<LlmModel>();
        client.ModelChanged += (_, m) => changes.Enqueue(m);
        var steps = new List<LlmLoadProgress>();

        var loaded = await client.LoadModelAsync("Qwen3.5-0.8B", "gpu:1", LlmResidency.Vram, new SyncProgress<LlmLoadProgress>(steps.Add), Ct);

        Assert.Equal("Qwen3.5-0.8B", loaded.Name);
        Assert.Equal("NaVram", loaded.State);
        Assert.True(loaded.IsReady);
        Assert.Equal("gpu:1", loaded.Device);
        Assert.True(steps.Count >= 2);
        Assert.Contains(steps, s => s.Model.IsLoading && s.Progress is > 0f and < 1f);
        Assert.Equal("pronto", steps[^1].Stage);
        Assert.Equal(1f, steps[^1].Progress);
        await WaitUntilAsync(() => changes.Any(m => m.Name == "Qwen3.5-0.8B" && m.IsReady), "ModelChanged com o modelo pronto");
        Assert.Contains(changes, m => m.Name == "Qwen3.5-0.8B" && m.IsLoading);
        Assert.Equal("NaVram", Assert.Single(await client.ListModelsAsync(Ct), m => m.Name == "Qwen3.5-0.8B").State);
    }

    [Fact]
    public async Task SubscribingToModelChanged_OpensTheChannel()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();
        Assert.True(await client.CheckAsync(Ct));
        Assert.Equal(0, fake.OpenChannels);
        var changes = new ConcurrentQueue<LlmModel>();

        client.ModelChanged += (_, m) => changes.Enqueue(m);

        await WaitUntilAsync(() => fake.OpenChannels == 1, "o canal abrir para os eventos");
        await client.LoadModelAsync("Qwen3.5-0.8B", ct: Ct);
        await WaitUntilAsync(() => changes.Any(m => m.Name == "Qwen3.5-0.8B" && m.IsReady), "ModelChanged com o modelo pronto");
    }

    [Fact]
    public async Task LoadModelAsync_WithRamResidency_EndsInRam()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();

        var loaded = await client.LoadModelAsync("Qwen3.5-0.8B", residency: LlmResidency.Ram, ct: Ct);

        Assert.Equal("NaRam", loaded.State);
        Assert.True(loaded.IsReady);
    }

    [Fact]
    public async Task UnloadModelAsync_MovesTheModelToDisk_AndErrorsAreTranslated()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();

        await client.UnloadModelAsync("gemma-4-E2B-it", Ct);

        var gemma = Assert.Single(await client.ListModelsAsync(Ct), m => m.Name == "gemma-4-E2B-it");
        Assert.Equal("NoDisco", gemma.State);
        Assert.False(gemma.IsReady);

        var unload = await Assert.ThrowsAsync<LlmException>(() => client.UnloadModelAsync("nao-existe", Ct));
        Assert.Equal(CodigoErro.ModeloInexistente, unload.Code);
        var load = await Assert.ThrowsAsync<LlmException>(() => client.LoadModelAsync("nao-existe", ct: Ct));
        Assert.Equal(CodigoErro.ModeloInexistente, load.Code);
        var device = await Assert.ThrowsAsync<LlmException>(() => client.LoadModelAsync("gemma-4-E2B-it", "gpu:9", ct: Ct));
        Assert.Equal(CodigoErro.PedidoInvalido, device.Code);
    }

    [Fact]
    public async Task ModelInErrorState_IsUnavailable_ButTheMotorIsStillUp()
    {
        await using var fake = await StartFakeAsync();
        fake.Models[1] = fake.Models[1] with { State = "Erro" };
        var client = fake.CreateClient();

        var oneShot = await Assert.ThrowsAsync<LlmException>(() => client.AskAsync("x", model: "Qwen3.5-0.8B", ct: Ct));
        Assert.Equal(CodigoErro.ModeloIndisponivel, oneShot.Code);
        var session = await Assert.ThrowsAsync<LlmException>(() => client.Session("s", model: "Qwen3.5-0.8B").AskAsync("x", ct: Ct));
        Assert.Equal(CodigoErro.ModeloIndisponivel, session.Code);

        Assert.True(await client.CheckAsync(Ct));
        Assert.Equal("ok", await client.AskAsync("y", ct: Ct));
    }

    [Fact]
    public async Task GetHealthAsync_ListsModels_TwoGpus_ClientsAndSessions()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();

        var health = await client.GetHealthAsync(Ct);

        Assert.Equal(1, health.ProtocolVersion);
        Assert.Equal("fake-1.0", health.MotorVersion);
        Assert.Equal(new[] { 0, 1 }, health.Gpus.Select(g => g.Index));
        Assert.All(health.Gpus, g => Assert.True(g.VramTotal > g.VramFree));
        Assert.Contains(health.Models, m => m.Name == "gemma-4-E2B-it" && m.IsDefault);
        Assert.Contains(health.Models, m => m.Name == "Qwen3.5-0.8B");
        Assert.True(health.RamTotal > health.RamFree);
        Assert.True(client.IsAvailable);

        await client.Session("contar").AskAsync("oi", ct: Ct);
        var after = await client.GetHealthAsync(Ct);
        Assert.Equal(1, after.Clients);
        Assert.Equal(1, after.Sessions);
    }
}
