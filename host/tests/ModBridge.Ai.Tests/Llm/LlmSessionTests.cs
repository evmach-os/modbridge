using ModBridge.Llm;
using ModBridge.Testing;
using MotorLlm.Protocolo.V1;
using Xunit;
using static ModBridge.Ai.Tests.LlmClient.LlmTestHelpers;

namespace ModBridge.Ai.Tests.LlmClient;

/// <summary>Sessões (<see cref="LlmSession"/>, <see cref="LlmLiveSession"/>) contra o <see cref="FakeMotor"/>.</summary>
public sealed class LlmSessionTests
{
    [Fact]
    public async Task Session_IsReusedAcrossAsks_AndKeepsItsModel()
    {
        await using var fake = await StartFakeAsync();
        fake.Responder = r => new FakeReply($"{r.SessionId}:{r.Text}");
        var client = fake.CreateClient();

        var npc = client.Session("npc-guarda", system: "Você é o guarda.", model: "Qwen3.5-0.8B");
        Assert.Equal("Qwen3.5-0.8B", npc.Model);
        Assert.Equal("npc-guarda:oi", await npc.AskAsync("oi", ct: Ct));
        Assert.Equal("npc-guarda:tudo bem?", await npc.AskAsync("tudo bem?", ct: Ct));
        Assert.Same(npc, client.Session("npc-guarda", system: "Você é o guarda.", model: "Qwen3.5-0.8B"));

        Assert.Equal("npc-guarda", Assert.Single(fake.OpenSessions));
        var requests = fake.Requests;
        Assert.Equal(2, requests.Count);
        Assert.All(requests, r =>
        {
            Assert.Equal("session", r.Kind);
            Assert.Equal("npc-guarda", r.SessionId);
            Assert.Equal("Qwen3.5-0.8B", r.Model);
            Assert.Equal("Você é o guarda.", r.System);
        });
        // na sessão, cada pedido manda só a mensagem nova
        Assert.Equal("tudo bem?", Assert.Single(requests[1].Texts));
    }

    [Fact]
    public async Task Session_ModelChange_ReopensWithTheNewModel()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();

        var first = client.Session("conversa", model: "Qwen3.5-0.8B");
        await first.AskAsync("1", ct: Ct);
        var second = client.Session("conversa", model: "gemma-4-E2B-it");
        Assert.Same(first, second);
        Assert.Equal("gemma-4-E2B-it", second.Model);
        await second.AskAsync("2", ct: Ct);
        var byDefault = client.Session("conversa"); // sem modelo = LlmOptions.Model ("" = o padrão do motor)
        Assert.Equal("", byDefault.Model);
        await byDefault.AskAsync("3", ct: Ct);

        Assert.Equal(new[] { "Qwen3.5-0.8B", "gemma-4-E2B-it", "gemma-4-E2B-it" }, fake.Requests.Select(r => r.Model));
    }

    [Fact]
    public async Task LiveSession_UsesItsModel()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();

        var live = client.Live("tela", new LlmLiveOptions { MaxFrames = 4, TokensPerFrame = 70 }, model: "gemma-4-E2B-it");
        Assert.Equal("gemma-4-E2B-it", live.Model);
        Assert.True(await live.PushFrameAsync(SmallImage(), ct: Ct));
        Assert.Equal("ok", await live.AskAsync("o que há na tela?", ct: Ct));

        var request = Assert.Single(fake.Requests);
        Assert.Equal("tela", request.SessionId);
        Assert.Equal("gemma-4-E2B-it", request.Model);
    }

    [Fact]
    public async Task PriorityAndReplace_ReachTheMotor()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();

        var session = client.Session("prioridades");
        await session.AskAsync("a", new LlmParams { Priority = 7, Replace = true }, Ct);
        await session.AskAsync("b", ct: Ct);
        await client.AskAsync("c", parameters: new LlmParams { Priority = 3, Replace = true }, ct: Ct);
        await client.Session("padroes", defaults: new LlmParams { Priority = 2 }).AskAsync("d", ct: Ct);

        var r = fake.Requests;
        Assert.Equal(4, r.Count);
        Assert.Equal(7, r[0].Priority);
        Assert.True(r[0].Replace);
        Assert.Equal(0, r[1].Priority);
        Assert.False(r[1].Replace);
        Assert.Equal(3, r[2].Priority);
        Assert.False(r[2].Replace); // pergunta avulsa: substituir não existe
        Assert.Equal(2, r[3].Priority);
    }

    [Fact]
    public async Task Replace_CancelsTheGenerationInProgress()
    {
        await using var fake = await StartFakeAsync(new FakeMotorOptions { ReplyDelay = TimeSpan.FromSeconds(30) });
        var client = fake.CreateClient();
        var session = client.Session("substituir");

        var first = session.AskAsync("primeira", ct: Ct);
        await WaitUntilAsync(() => fake.Requests.Count == 1, "a primeira geração chegar ao motor");
        fake.ReplyDelay = TimeSpan.Zero;

        Assert.Equal("ok", await session.AskAsync("segunda", new LlmParams { Replace = true }, Ct));

        var error = await Assert.ThrowsAsync<LlmException>(() => first);
        Assert.Equal(CodigoErro.Cancelado, error.Code);
        // O motor cancela a geração em curso ao receber "substituir" (é isso que vale). O Cancelar que o cliente também
        // manda é só uma garantia e pode chegar depois da primeira já encerrada — no CI chegou: não é esperado aqui.
        Assert.True(fake.Requests[1].Replace);
    }

    [Fact]
    public async Task CloseAsync_ClosesTheSessionInTheMotor()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();

        var session = client.Session("fechar");
        await session.AskAsync("oi", ct: Ct);
        Assert.Contains("fechar", fake.OpenSessions);

        await session.CloseAsync(Ct);

        await WaitUntilAsync(() => !fake.OpenSessions.Contains("fechar"), "a sessão fechar no motor");
    }

    [Fact]
    public async Task SessionLostInTheMotor_IsReopenedByName()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();

        var session = client.Session("reabrir", system: "sys");
        await session.AskAsync("1", ct: Ct);
        await client.UnloadModelAsync("gemma-4-E2B-it", Ct); // o motor fecha as sessões do modelo
        Assert.Empty(fake.OpenSessions);

        Assert.Equal("ok", await session.AskAsync("2", ct: Ct));

        Assert.Contains("reabrir", fake.OpenSessions);
        var requests = fake.Requests;
        Assert.Equal(2, requests.Count);
        Assert.Equal("sys", requests[1].System);
    }

    [Fact]
    public async Task SessionSend_WithImages_AndJsonSchemaInParams()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();
        var schema = LlmJson.SchemaFor<Dictionary<string, int>>();

        var reply = await client.Session("visao").SendAsync("decida", new LlmParams { JsonSchema = schema }, [SmallImage(), SmallImage()], ct: Ct);

        Assert.Equal("{}", reply.Text); // o Responder padrão responde "{}" quando há esquema
        var request = Assert.Single(fake.Requests);
        Assert.Equal(2, request.ImageCount);
        Assert.Equal(schema, request.JsonSchema);
    }
}
