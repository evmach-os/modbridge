using ModBridge.Llm;
using Xunit;

namespace ModBridge.Ai.Tests.RealMotor;

/// <summary>
/// O cliente contra o motor-llm de verdade (o app <c>EvMachMotorLLM.exe</c> aberto, pipe <c>\\.\pipe\motor-llm</c>).
/// Pulados com o motivo quando o motor está fechado. Não carregam nem descarregam modelos (não mexem no estado do app).
/// </summary>
public sealed class RealMotorTests
{
    private const string Gemma = "gemma-4-E2B-it";

    private static readonly LlmParams Deterministic = new() { Temperature = 0, MaxTokens = 24 };

    public enum Humor
    {
        Feliz,
        Triste,
        Neutro,
    }

    public sealed record Avaliacao(Humor Humor, string Motivo);

    /// <summary>Um cliente para o motor real, ou pula o teste se o pipe <c>motor-llm</c> não existe.</summary>
    private static MotorLlmClient RequireMotor()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "o motor-llm roda no Windows (pipe \\\\.\\pipe\\motor-llm).");
        bool exists;
        try
        {
            exists = Directory.EnumerateFiles(@"\\.\pipe\", LlmAddress.DefaultPipeName).Any();
        }
        catch (IOException)
        {
            exists = false;
        }
        Assert.SkipUnless(exists, "motor-llm fechado: abra o EvMachMotorLLM.exe (pipe motor-llm) para rodar estes testes.");
        return MotorLlmClient.Create(LlmAddress.DefaultPipe, new LlmOptions { ClientName = "modbridge-ai-tests" });
    }

    /// <summary>
    /// Pula se o modelo local não está baixado. Quem gera pede sempre o <see cref="Gemma"/> pelo nome: o modelo padrão do
    /// motor pode ser um online, e um teste nunca pode mandar dados para fora nem gastar créditos.
    /// </summary>
    private static async Task RequireGemmaAsync(MotorLlmClient client, CancellationToken ct)
    {
        var model = (await client.ListModelsAsync(ct)).FirstOrDefault(m => m.Name == Gemma);
        Assert.SkipUnless(
            model?.State is "NaVram" or "NaRam" or "NoDisco" or "Carregando",
            $"o modelo {Gemma} não está baixado neste motor-llm (tela Modelos).");
    }

    /// <summary>O token do teste com teto de 2 minutos (o 1º pedido pode carregar o modelo).</summary>
    private static CancellationTokenSource NewTimeout()
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromMinutes(2));
        return cts;
    }

    [Fact]
    public async Task QuickAsk_WithTemperatureZero_Answers()
    {
        await using var client = RequireMotor();
        using var timeout = NewTimeout();
        await RequireGemmaAsync(client, timeout.Token);

        var reply = await client.SendAsync("Responda só com a palavra: olá", parameters: Deterministic, model: Gemma, ct: timeout.Token);

        Assert.False(string.IsNullOrWhiteSpace(reply.Text));
        Assert.Contains(reply.FinishReason, new[] { "fim", "limite", "parada" });
    }

    [Fact]
    public async Task AskJsonAsync_ReturnsATypedValue()
    {
        await using var client = RequireMotor();
        using var timeout = NewTimeout();
        await RequireGemmaAsync(client, timeout.Token);

        var value = await client.AskJsonAsync<Avaliacao>(
            "O jogador acabou de ganhar um prêmio. Classifique o humor dele e explique em poucas palavras.",
            parameters: new LlmParams { Temperature = 0, MaxTokens = 80 },
            model: Gemma,
            ct: timeout.Token);

        Assert.True(Enum.IsDefined(value.Humor));
        Assert.NotNull(value.Motivo);
    }

    [Fact]
    public async Task DescribeImageAsync_SeesASolidColourImage()
    {
        await using var client = RequireMotor();
        using var timeout = NewTimeout();
        await RequireGemmaAsync(client, timeout.Token);
        var pixels = new byte[64 * 64 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            // BGRA: vermelho opaco
            pixels[i] = 0;
            pixels[i + 1] = 0;
            pixels[i + 2] = 255;
            pixels[i + 3] = 255;
        }

        var text = await client.DescribeImageAsync(
            LlmImage.FromBgra(pixels, 64, 64, tokenBudget: 70),
            "Qual é a cor desta imagem? Responda com uma palavra.",
            parameters: Deterministic,
            model: Gemma,
            ct: timeout.Token);

        Assert.False(string.IsNullOrWhiteSpace(text));
    }

    [Fact]
    public async Task GetHealthAsync_ListsGemma()
    {
        await using var client = RequireMotor();
        using var timeout = NewTimeout();

        var health = await client.GetHealthAsync(timeout.Token);

        Assert.True(health.ProtocolVersion >= 1);
        Assert.False(string.IsNullOrEmpty(health.MotorVersion));
        Assert.Contains(health.Models, m => m.Name == Gemma);
        Assert.True(client.IsAvailable);
    }
}
