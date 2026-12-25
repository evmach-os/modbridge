using ModBridge.Llm;
using ModBridge.Testing;
using Xunit;
using static ModBridge.Ai.Tests.LlmClient.LlmTestHelpers;

namespace ModBridge.Ai.Tests.LlmClient;

/// <summary>Cancelamento e queda do motor contra o <see cref="FakeMotor"/>.</summary>
public sealed class LlmCancellationTests
{
    [Fact]
    public async Task CancellingASessionAsk_SendsCancelToTheMotor_AndTheSessionStaysUsable()
    {
        await using var fake = await StartFakeAsync(new FakeMotorOptions { ReplyDelay = TimeSpan.FromSeconds(30) });
        var client = fake.CreateClient();
        var session = client.Session("cancelar");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var ask = session.AskAsync("demora", ct: cts.Token);
        await WaitUntilAsync(() => fake.Requests.Count == 1, "o pedido chegar ao motor");
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ask);
        await WaitUntilAsync(() => fake.CancelCount == 1, "o Cancelar chegar ao motor");

        fake.ReplyDelay = TimeSpan.Zero;
        Assert.Equal("ok", await session.AskAsync("agora rápido", ct: Ct));
    }

    [Fact]
    public async Task CancellingAJsonSessionAsk_SendsCancelToTheMotor()
    {
        // Pedido com esquema JSON numa sessão (o do nível 4): a leitura cancelada não pode engolir o Cancelar.
        await using var fake = await StartFakeAsync(new FakeMotorOptions { ReplyDelay = TimeSpan.FromSeconds(30) });
        var client = fake.CreateClient();
        var session = client.Session("cancelar-json");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var ask = session.SendAsync("demora", parameters: new LlmParams { JsonSchema = """{"type":"object"}""" }, ct: cts.Token);
        await WaitUntilAsync(() => fake.Requests.Count == 1, "o pedido chegar ao motor");
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ask);
        await WaitUntilAsync(() => fake.CancelCount == 1, "o Cancelar chegar ao motor");
    }

    [Fact]
    public async Task CancellingAOneShotAsk_CancelsTheCallInTheMotor()
    {
        await using var fake = await StartFakeAsync(new FakeMotorOptions { ReplyDelay = TimeSpan.FromSeconds(30) });
        var client = fake.CreateClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var ask = client.AskAsync("demora", ct: cts.Token);
        await WaitUntilAsync(() => fake.Requests.Count == 1, "o pedido chegar ao motor");
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ask);
        await WaitUntilAsync(() => fake.CancelCount == 1, "o cancelamento da chamada chegar ao motor");
    }

    [Fact]
    public async Task MotorStopping_FailsInFlightRequestsAsUnavailable()
    {
        await using var fake = await StartFakeAsync(new FakeMotorOptions { ReplyDelay = TimeSpan.FromSeconds(30) });
        var client = fake.CreateClient(new LlmOptions { ConnectTimeout = TimeSpan.FromMilliseconds(500) });

        var inSession = client.Session("queda").AskAsync("demora", ct: Ct);
        var oneShot = client.AskAsync("demora também", ct: Ct);
        await WaitUntilAsync(() => fake.Requests.Count == 2, "os dois pedidos chegarem ao motor");

        await fake.StopAsync();

        await Assert.ThrowsAsync<LlmUnavailableException>(() => inSession);
        await Assert.ThrowsAsync<LlmUnavailableException>(() => oneShot);
        // motor fechado: o próximo pedido falha com a mesma exceção e a disponibilidade vira false
        await Assert.ThrowsAsync<LlmUnavailableException>(() => client.AskAsync("de novo", ct: Ct));
        await Assert.ThrowsAsync<LlmUnavailableException>(() => client.Session("queda").AskAsync("de novo", ct: Ct));
        Assert.False(await client.CheckAsync(Ct));
        Assert.Equal(2, fake.Requests.Count); // o estado continua legível depois de parar
    }
}
