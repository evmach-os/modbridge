using ModBridge.Llm;
using ModBridge.Testing;
using Xunit;
using static ModBridge.Ai.Tests.LlmClient.LlmTestHelpers;

namespace ModBridge.Ai.Tests.LlmClient;

/// <summary>JSON tipado, imagem e áudio contra o <see cref="FakeMotor"/>.</summary>
public sealed class LlmJsonAndMediaTests
{
    public enum Acao
    {
        Atacar,
        Fugir,
        Conversar,
    }

    public sealed record Decisao(Acao Acao, string Fala);

    [Fact]
    public async Task AskJsonAsync_ReturnsTypedRecordWithEnum_OneShotAndSession()
    {
        await using var fake = await StartFakeAsync();
        fake.Responder = r => string.IsNullOrEmpty(r.JsonSchema)
            ? new FakeReply("texto livre")
            : new FakeReply("{\"acao\":\"Fugir\",\"fala\":\"Corre!\"}");
        var client = fake.CreateClient();

        var decision = await client.AskJsonAsync<Decisao>("Um zumbi apareceu.", ct: Ct);

        Assert.Equal(new Decisao(Acao.Fugir, "Corre!"), decision);
        var schema = Assert.Single(fake.Requests).JsonSchema;
        Assert.Contains("\"acao\"", schema);
        Assert.Contains("\"fala\"", schema);
        Assert.Contains("Fugir", schema);
        Assert.Equal(LlmJson.SchemaFor<Decisao>(), schema);

        var session = client.Session("decisoes");
        Assert.Equal(Acao.Fugir, (await session.AskJsonAsync<Decisao>("E agora?", ct: Ct)).Acao);
        Assert.Equal(schema, fake.Requests[^1].JsonSchema);
    }

    [Fact]
    public async Task AskJsonAsync_InvalidJson_ThrowsLlmException()
    {
        await using var fake = await StartFakeAsync();
        fake.Responder = _ => new FakeReply("isto não é JSON");
        var client = fake.CreateClient();

        await Assert.ThrowsAsync<LlmException>(() => client.AskJsonAsync<Decisao>("x", ct: Ct));
    }

    [Fact]
    public async Task Image_OnModelWithoutVision_ThrowsMediaNotSupported()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();
        var image = SmallImage();

        await Assert.ThrowsAsync<LlmMediaNotSupportedException>(() => client.DescribeImageAsync(image, model: "Qwen3.5-0.8B", ct: Ct));
        var session = client.Session("sem-visao", model: "Qwen3.5-0.8B");
        await Assert.ThrowsAsync<LlmMediaNotSupportedException>(() => session.AskAboutImageAsync(image, "o que é?", ct: Ct));
        Assert.Empty(fake.Requests);

        // no modelo com visão (o padrão), passa
        Assert.Equal("ok", await client.DescribeImageAsync(image, ct: Ct));
        Assert.Equal(1, Assert.Single(fake.Requests).ImageCount);
    }

    [Fact]
    public async Task Audio_IsNotSupportedByTheDefaultModels()
    {
        await using var fake = await StartFakeAsync();
        var client = fake.CreateClient();

        var wav = LlmAudio.FromWav(TinyWav());
        await Assert.ThrowsAsync<LlmMediaNotSupportedException>(() => client.SendAsync("ouça", audio: [wav], ct: Ct));

        var pcm = LlmAudio.FromPcm(new byte[3200], 16000, 1, LlmSampleFormat.S16Le);
        await Assert.ThrowsAsync<LlmMediaNotSupportedException>(() => client.Session("audio").SendAsync("ouça", audio: [pcm], ct: Ct));

        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task Audio_ReachesAModelThatAcceptsIt()
    {
        await using var fake = await StartFakeAsync(new FakeMotorOptions { Models = [new FakeModel("ouvinte", Audio: true, IsDefault: true)] });
        var client = fake.CreateClient();

        await client.SendAsync("ouça", audio: [LlmAudio.FromWav(TinyWav())], ct: Ct);
        await client.Session("ouvir").SendAsync("e agora?", audio: [LlmAudio.FromPcm(new byte[640], 16000, 1, LlmSampleFormat.F32Le)], ct: Ct);

        var requests = fake.Requests;
        Assert.Equal(2, requests.Count);
        Assert.All(requests, r => Assert.Equal(1, r.AudioCount));
        Assert.All(requests, r => Assert.Equal("ouvinte", r.Model));
    }

    [Fact]
    public void LlmAudio_ValidatesArguments()
    {
        Assert.Throws<ArgumentNullException>(() => LlmAudio.FromWav(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => LlmAudio.FromPcm(new byte[4], 0, 1, LlmSampleFormat.S16Le));
        Assert.Throws<ArgumentOutOfRangeException>(() => LlmAudio.FromPcm(new byte[4], 16000, 0, LlmSampleFormat.S16Le));
    }
}
