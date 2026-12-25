using ModBridge.Llm;
using ModBridge.Testing;
using Xunit;
using static ModBridge.Ai.Tests.AiLayer.AiTestSupport;

namespace ModBridge.Ai.Tests.AiLayer;

/// <summary>
/// Modelos online (<c>provedor:modelo</c>, protocolo v3 do motor-llm): o nome, o aceite conferido no motor (sem ele, a
/// reserva local responde; sem reserva, um erro claro) e o provedor/custo no rastro.
/// </summary>
public sealed class AiOnlineModelTests
{
    private const string OnlineModel = "anthropic:claude-haiku-5-5";

    private static AiProfile Nuvem { get; } = new() { Name = "nuvem", Model = OnlineModel, Fallback = ["visao"] };

    [Theory]
    [InlineData("anthropic:claude-haiku-5-5", "anthropic")]
    [InlineData("  OpenRouter:dono/modelo ", "openrouter")]
    [InlineData("zai:glm-5.4", "zai")]
    [InlineData("gemma-4-E2B-it", null)]
    [InlineData("Qwen3.5-0.8B", null)]
    [InlineData(":sem-provedor", null)]
    [InlineData("sem-modelo:", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OnlineProviderOf_ReadsTheProviderPrefix(string? model, string? provider)
    {
        Assert.Equal(provider, AiMotors.OnlineProviderOf(model));
        Assert.Equal(provider is not null, AiMotors.IsOnlineModel(model));
    }

    [Fact]
    public void CallRecord_ShowsProviderAndCost()
    {
        var online = Record(OnlineModel, new LlmMetrics(10, 0, 5, 0, 100, 40, "") { Provider = "anthropic", CostUsd = 0.0012 });
        Assert.Equal("anthropic", online.Provider);
        Assert.True(online.IsOnline);
        Assert.Equal(0.0012, online.CostUsd);

        // falha antes do provedor responder: sem métricas, o provedor sai do nome do modelo
        var failed = Record("openai:gpt-6.2-sol", null);
        Assert.Equal("openai", failed.Provider);
        Assert.Null(failed.CostUsd);

        var local = Record("gemma-4-E2B-it", new LlmMetrics(10, 0, 5, 0, 100, 40, "gpu:0"));
        Assert.Equal("", local.Provider);
        Assert.False(local.IsOnline);
        Assert.Null(local.CostUsd);
    }

    [Fact]
    public async Task OnlineProfile_WithoutConsent_FallsBackToTheLocalReserve()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = _ => new FakeReply("resposta local");
        var env = NewEnvironment(Settings(motor.AddressText, Nuvem, Visao));
        var source = NewSource();

        var result = await env.For("nuvem", source).Prompt("Oi").SendAsync(Ct);

        Assert.Equal("fallback", result.Outcome);
        Assert.Equal("visao", result.Profile);
        Assert.Equal("nuvem", result.FallbackFrom);
        Assert.Equal("gemma-4-E2B-it", motor.Requests[^1].Model);
        Assert.DoesNotContain(motor.Requests, r => r.Model == OnlineModel);
    }

    [Fact]
    public async Task OnlineProfile_WithoutConsent_AndWithoutReserve_ThrowsAClearError()
    {
        await using var motor = await StartMotorAsync();
        var env = NewEnvironment(Settings(motor.AddressText, Nuvem with { Fallback = [] }));

        var error = await Assert.ThrowsAsync<AiOnlineConsentRequiredException>(
            () => env.For("nuvem", NewSource()).Prompt("Oi").SendAsync(Ct));

        Assert.Equal("nuvem", error.Profile);
        Assert.Contains(OnlineModel, error.Message, StringComparison.Ordinal);
        Assert.Contains("aceit", error.Message, StringComparison.Ordinal);
        Assert.IsType<LlmOnlineConsentRequiredException>(error.InnerException);
    }

    [Fact]
    public async Task OnlineProfile_WithConsent_GoesToTheOnlineModel()
    {
        await using var motor = await StartMotorAsync();
        motor.OnlineAccepted = true;
        motor.Models.Add(new FakeModel(OnlineModel, State: "NaVram", Device: ""));
        motor.Responder = _ => new FakeReply("resposta online");
        var env = NewEnvironment(Settings(motor.AddressText, Nuvem, Visao));

        var result = await env.For("nuvem", NewSource()).Prompt("Oi").SendAsync(Ct);

        Assert.Equal("ok", result.Outcome);
        Assert.Equal("nuvem", result.Profile);
        Assert.Equal(OnlineModel, motor.Requests[^1].Model);
    }

    [Fact]
    public async Task Client_TranslatesTheConsentStatus()
    {
        await using var motor = await StartMotorAsync();
        await using var client = motor.CreateClient();

        var error = await Assert.ThrowsAsync<LlmOnlineConsentRequiredException>(
            () => client.SendAsync("Oi", model: OnlineModel, ct: Ct));

        Assert.Equal("consentimento_online", error.Reason);
        Assert.Equal(MotorLlm.Protocolo.V1.CodigoErro.ConsentimentoOnline, error.Code);
    }

    private static AiCallRecord Record(string model, LlmMetrics? metrics) => new(
        1, DateTimeOffset.Now, "teste", "s", "p", model, "ask", "", "", "", 0, null, null, null, [], metrics,
        TimeSpan.Zero, "ok", null, null);
}
