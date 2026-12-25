using System.Diagnostics;
using ModBridge.Llm;
using ModBridge.Testing;
using MotorLlm.Protocolo.V1;
using Xunit;
using static ModBridge.Ai.Tests.LlmClient.LlmTestHelpers;

namespace ModBridge.Ai.Tests.LlmClient;

/// <summary>Conexão, disponibilidade e pergunta avulsa do <see cref="MotorLlmClient"/> contra o <see cref="FakeMotor"/>.</summary>
public sealed class MotorLlmClientTests
{
    [Fact]
    public async Task CheckAsync_IsTrueWithFakeMotor()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();

        Assert.True(await client.CheckAsync(Ct));
        Assert.True(client.IsAvailable);
        Assert.Equal(fake.AddressText, client.Address?.ToString());
        Assert.StartsWith("pipe://mb-fake-motor-", fake.AddressText);
    }

    [Fact]
    public async Task MissingPipe_IsUnavailableAndFailsFast()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "a checagem rápida do pipe ausente é do Windows.");
        await using var client = MotorLlmClient.Create(LlmAddress.Pipe($"mb-inexistente-{Guid.NewGuid():N}"));

        var watch = Stopwatch.StartNew();
        Assert.False(await client.CheckAsync(Ct));
        watch.Stop();

        Assert.False(client.IsAvailable);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1.5), $"pipe ausente demorou {watch.ElapsedMilliseconds} ms");
        await Assert.ThrowsAsync<LlmUnavailableException>(() => client.AskAsync("oi", ct: Ct));
        await Assert.ThrowsAsync<LlmUnavailableException>(() => client.Session("s").AskAsync("oi", ct: Ct));
        await Assert.ThrowsAsync<LlmUnavailableException>(() => client.GetHealthAsync(Ct));
    }

    [Fact]
    public async Task AskAsync_OneShot_ReturnsResponderText_AndRecordsTheRequest()
    {
        await using var fake = await StartFakeAsync();
        fake.Responder = r => new FakeReply($"eco: {r.Text}");
        var client = fake.CreateClient();

        var text = await client.AskAsync("olá", system: "Seja breve.", ct: Ct);

        Assert.Equal("eco: olá", text);
        var request = Assert.Single(fake.Requests);
        Assert.Equal("oneshot", request.Kind);
        Assert.Equal("", request.SessionId);
        Assert.Equal("Seja breve.", request.System);
        Assert.Equal("olá", Assert.Single(request.Texts));
        Assert.Equal("gemma-4-E2B-it", request.Model); // sem modelo: o padrão do motor
        Assert.Equal(0, request.ImageCount);
        Assert.Equal("", request.JsonSchema);
    }

    [Fact]
    public async Task DefaultResponder_AnswersOk()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();

        var reply = await client.SendAsync("qualquer coisa", ct: Ct);

        Assert.Equal("ok", reply.Text);
        Assert.Equal("fim", reply.FinishReason);
        Assert.Empty(reply.ToolCalls);
        Assert.Equal("gpu:0", reply.Metrics.Device);
    }

    [Fact]
    public async Task ModelPerRequest_ReachesTheMotor_AndOptionsModelIsTheFallback()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();
        var withOptions = fake.CreateClient(new LlmOptions { Model = "Qwen3.5-0.8B" });

        await client.AskAsync("a", model: "Qwen3.5-0.8B", ct: Ct);
        await client.AskAsync("b", ct: Ct);
        await withOptions.AskAsync("c", ct: Ct);
        await withOptions.AskAsync("d", model: "gemma-4-E2B-it", ct: Ct);
        await withOptions.AskJsonAsync<Dictionary<string, string>>("e", model: "gemma-4-E2B-it", ct: Ct);

        Assert.Equal(
            new[] { "Qwen3.5-0.8B", "gemma-4-E2B-it", "Qwen3.5-0.8B", "gemma-4-E2B-it", "gemma-4-E2B-it" },
            fake.Requests.Select(r => r.Model));
    }

    [Fact]
    public async Task UnknownModel_ThrowsModeloInexistente_InOneShotAndSession()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();

        var oneShot = await Assert.ThrowsAsync<LlmException>(() => client.AskAsync("x", model: "nao-existe", ct: Ct));
        Assert.Equal(CodigoErro.ModeloInexistente, oneShot.Code);

        var session = await Assert.ThrowsAsync<LlmException>(() => client.Session("s", model: "nao-existe").AskAsync("x", ct: Ct));
        Assert.Equal(CodigoErro.ModeloInexistente, session.Code);

        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task StreamAsync_YieldsPiecesThenTheFinalReply()
    {
        await using var fake = await StartFakeAsync();
        fake.Responder = _ => new FakeReply("uma resposta comprida em pedaços", Thinking: "pensando");
        var client = fake.CreateClient();

        var deltas = new List<LlmDelta>();
        await foreach (var d in client.StreamAsync("conte", ct: Ct))
        {
            deltas.Add(d);
        }

        var final = deltas[^1].Final;
        Assert.NotNull(final);
        Assert.Equal("uma resposta comprida em pedaços", final.Text);
        Assert.Equal("pensando", final.Thinking);
        Assert.Equal("fim", final.FinishReason);
        Assert.True(deltas.Count(d => !d.IsThinking && d.Final is null) > 1, "o texto deveria vir em mais de um pedaço");
        Assert.Equal(final.Text, string.Concat(deltas.Where(d => !d.IsThinking).Select(d => d.Text)));
        Assert.Equal("pensando", string.Concat(deltas.Where(d => d.IsThinking).Select(d => d.Text)));
    }

    [Fact]
    public async Task ParamsReachTheMotor()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();

        await client.AskAsync("x", parameters: new LlmParams { MaxTokens = 40, Temperature = 0, Think = false }, ct: Ct);

        var request = Assert.Single(fake.Requests);
        Assert.Equal(40, request.MaxTokens);
        Assert.Equal(0f, request.Temperature);
        Assert.False(request.Think);
    }
}
