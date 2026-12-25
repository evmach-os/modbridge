using System.Globalization;
using ModBridge.Llm;
using ModBridge.Testing;
using Xunit;
using static ModBridge.Ai.Tests.LlmClient.LlmTestHelpers;

namespace ModBridge.Ai.Tests.LlmClient;

/// <summary>Ferramentas (<see cref="LlmToolbox"/>) contra o <see cref="FakeMotor"/>: o modelo pede, o cliente executa e devolve.</summary>
public sealed class LlmToolsTests
{
    public sealed record Soma(int A, int B);

    private const string EchoSchema = "{\"type\":\"object\",\"properties\":{\"texto\":{\"type\":\"string\"}},\"required\":[\"texto\"]}";

    /// <summary>1ª rodada: pede a ferramenta; 2ª (com o resultado): responde com ele.</summary>
    private static FakeReply CallThenAnswer(FakeGenerateRequest r, string tool, string argumentsJson) =>
        r.ToolResults.Count == 0
            ? new FakeReply("", [(tool, argumentsJson)])
            : new FakeReply($"resultado: {r.ToolResults[0].Content}");

    private static LlmToolbox Calculator() =>
        new LlmToolbox().Add<Soma>("somar", "Soma dois números.", s => (s.A + s.B).ToString(CultureInfo.InvariantCulture));

    [Fact]
    public async Task Session_TypedTool_RoundTrip_WithImage()
    {
        await using var fake = await StartFakeAsync();
        fake.Responder = r => CallThenAnswer(r, "somar", "{\"a\":2,\"b\":3}");
        var client = fake.CreateClient();

        var reply = await client.Session("calc").AskWithToolsAsync("quanto é 2+3?", Calculator(), images: [SmallImage()], ct: Ct);

        Assert.Equal("resultado: 5", reply.Text);
        Assert.Equal("fim", reply.FinishReason);
        var requests = fake.Requests;
        Assert.Equal(2, requests.Count);
        Assert.Equal("somar", Assert.Single(requests[0].ToolNames));
        Assert.Equal(1, requests[0].ImageCount);
        Assert.Empty(requests[0].ToolResults);
        var result = Assert.Single(requests[1].ToolResults);
        Assert.Equal("somar", result.Name);
        Assert.Equal("5", result.Content);
        Assert.Empty(requests[1].Texts);
    }

    [Fact]
    public async Task UntypedTool_ReceivesRawJson_AndNamesAreListed()
    {
        await using var fake = await StartFakeAsync();
        fake.Responder = r => CallThenAnswer(r, "eco", "{\"texto\":\"oi\"}");
        var client = fake.CreateClient();
        string? received = null;
        var tools = new LlmToolbox()
            .Add("eco", "Repete o texto.", EchoSchema, (json, _) =>
            {
                received = json;
                return Task.FromResult("ecoado");
            })
            .Add<Soma>("somar", "Soma.", s => (s.A + s.B).ToString(CultureInfo.InvariantCulture));

        Assert.Equal(new[] { "eco", "somar" }, tools.Names);
        Assert.Equal(2, tools.Count);

        var reply = await client.Session("eco").AskWithToolsAsync("repita oi", tools, ct: Ct);

        Assert.Equal("{\"texto\":\"oi\"}", received);
        Assert.Equal("resultado: ecoado", reply.Text);
        Assert.Equal(new[] { "eco", "somar" }, fake.Requests[0].ToolNames);
    }

    [Fact]
    public async Task StopWhen_EndsTheAnswerAfterTheTool_AndKeepsTheResultInTheSession()
    {
        await using var fake = await StartFakeAsync();
        fake.Responder = r => CallThenAnswer(r, "somar", "{\"a\":2,\"b\":3}");
        var client = fake.CreateClient();
        var ran = false;
        var tools = new LlmToolbox { StopWhen = () => ran }.Add<Soma>("somar", "Soma.", s =>
        {
            ran = true;
            return (s.A + s.B).ToString(CultureInfo.InvariantCulture);
        });

        var reply = await client.Session("encomenda").AskWithToolsAsync("quanto é 2+3?", tools, ct: Ct);

        Assert.Equal("somar", Assert.Single(reply.ToolCalls).Name);
        Assert.Equal(string.Empty, reply.Text);
        Assert.Single(fake.Requests); // sem a segunda geração
    }

    [Fact]
    public async Task UnknownTool_ResultTellsTheModel()
    {
        await using var fake = await StartFakeAsync();
        fake.Responder = r => CallThenAnswer(r, "voar", "{}");
        var client = fake.CreateClient();

        var reply = await client.Session("voar").AskWithToolsAsync("voe", Calculator(), ct: Ct);

        Assert.StartsWith("resultado: erro: a ferramenta \"voar\" não existe", reply.Text);
    }

    [Fact]
    public void UntypedTool_InvalidSchema_Throws()
    {
        Assert.Throws<ArgumentException>(() => new LlmToolbox().Add("x", "y", "{não é json", (_, _) => Task.FromResult("")));
    }

    [Fact]
    public async Task ClientAskWithToolsAsync_UsesATemporarySession_AndClosesIt()
    {
        await using var fake = await StartFakeAsync();
        fake.Responder = r => CallThenAnswer(r, "somar", "{\"a\":1,\"b\":1}");
        var client = fake.CreateClient();

        var reply = await client.AskWithToolsAsync("1+1?", Calculator(), system: "Calcule.", model: "Qwen3.5-0.8B", ct: Ct);

        Assert.Equal("resultado: 2", reply.Text);
        var requests = fake.Requests;
        Assert.Equal(2, requests.Count);
        Assert.All(requests, r => Assert.Equal("session", r.Kind));
        var sessionId = requests[0].SessionId;
        Assert.StartsWith("ferramentas-", sessionId);
        Assert.Equal(sessionId, requests[1].SessionId);
        Assert.Equal("Qwen3.5-0.8B", requests[0].Model);
        Assert.Equal("Calcule.", requests[0].System);
        await WaitUntilAsync(() => fake.OpenSessions.Count == 0, "a sessão temporária fechar");

        // cada chamada usa uma sessão nova
        await client.AskWithToolsAsync("1+1?", Calculator(), ct: Ct);
        Assert.NotEqual(sessionId, fake.Requests[^1].SessionId);
        await WaitUntilAsync(() => fake.OpenSessions.Count == 0, "a segunda sessão temporária fechar");
    }

    [Fact]
    public async Task ClientAskWithToolsAsync_ClosesTheTemporarySession_OnFailure()
    {
        await using var fake = await StartFakeAsync();
        fake.Responder = _ => throw new InvalidOperationException("falha simulada");
        var client = fake.CreateClient();

        await Assert.ThrowsAsync<LlmException>(() => client.AskWithToolsAsync("x", Calculator(), ct: Ct));

        Assert.Single(fake.Requests);
        await WaitUntilAsync(() => fake.OpenSessions.Count == 0, "a sessão temporária fechar depois da falha");
    }

    [Fact]
    public async Task ClientAskWithToolsAsync_ClosesTheTemporarySession_OnCancel()
    {
        await using var fake = await StartFakeAsync(new FakeMotorOptions { ReplyDelay = TimeSpan.FromSeconds(30) });
        var client = fake.CreateClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var ask = client.AskWithToolsAsync("x", Calculator(), ct: cts.Token);
        await WaitUntilAsync(() => fake.Requests.Count == 1, "o pedido chegar ao motor");
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ask);
        await WaitUntilAsync(() => fake.OpenSessions.Count == 0, "a sessão temporária fechar depois do cancelamento");
    }
}

/// <summary>Chamada de ferramenta escrita como texto pelo modelo (sem os marcadores) — vista no jogo real com o Gemma 4 E2B.</summary>
public sealed class LlmTextToolCallTests
{
    private sealed record MoveToArgs(double X, double Y, double Z, double? Speed);

    private sealed record SayArgs(string Text);

    private static LlmToolbox Box(List<string> log) => new LlmToolbox()
        .Add<MoveToArgs>("andar_ate", "Anda até um ponto.", (a, _) => { log.Add(FormattableString.Invariant($"andar {a.X} {a.Y} {a.Z} {a.Speed}")); return Task.FromResult("ok"); })
        .Add<SayArgs>("falar", "Fala.", (a, _) => { log.Add("falar " + a.Text); return Task.FromResult("ok"); });

    [Theory]
    [InlineData("andar_ate{speed:1,x:\"-26.0\",y:64.0,z:13.5}")]
    [InlineData("call:andar_ate{x:-26,y:64,z:13.5,speed:1}")]
    [InlineData("<|tool_call>call:andar_ate{x:<|\"|>-26<|\"|>,y:64,z:13.5,speed:1}<tool_call|>")]
    [InlineData("- andar_ate{\"x\": -26, \"y\": 64, \"z\": 13.5, \"speed\": 1}")]
    [InlineData("`andar_ate{x:-26.0,y:64,z:13.5,speed:\"1\"}`")]
    public async Task RecognizesTextCalls_AndFixesTypesBySchema(string text)
    {
        var log = new List<string>();
        var box = Box(log);
        Assert.True(box.TryParseTextCall(text, out var call));
        Assert.Equal("andar_ate", call.Name);
        Assert.StartsWith("texto-", call.Id, StringComparison.Ordinal);
        await box.InvokeAsync(call, CancellationToken.None);
        Assert.Equal(["andar -26 64 13.5 1"], log);
    }

    [Theory]
    [InlineData("Vamos andar até o rio!")]
    [InlineData("andar_ate")]
    [InlineData("nadar{x:1}")]
    [InlineData("Eu vou usar andar_ate{x:1,y:2,z:3} agora")]
    [InlineData("")]
    public void IgnoresSpeechAndUnknownTools(string text) =>
        Assert.False(Box([]).TryParseTextCall(text, out _));

    [Fact]
    public async Task SessionLoop_ExecutesATextCall_InsteadOfReturningItAsSpeech()
    {
        await using var fake = await FakeMotor.StartAsync();
        fake.Responder = _ => new FakeReply("andar_ate{x:\"1\",y:2,z:3}");
        var log = new List<string>();
        var reply = await fake.CreateClient().Session("texto-ferramenta").AskWithToolsAsync("anda", Box(log), ct: CancellationToken.None);
        Assert.Equal("", reply.Text);
        Assert.Equal("ferramenta-texto", reply.FinishReason);
        Assert.Single(reply.ToolCalls);
        Assert.Equal(["andar 1 2 3 "], log);
    }
}

/// <summary>Formas de função vistas no jogo real (Gemma 4 E2B): parênteses, texto posicional e o nome sozinho.</summary>
public sealed class LlmTextToolCallFormsTests
{
    private sealed record SayArgs(string Text);

    private sealed record NoArgs;

    private sealed record MoveToArgs(double X, double Y, double Z);

    private static LlmToolbox Box(List<string> log) => new LlmToolbox()
        .Add<SayArgs>("falar", "Fala.", (a, _) => { log.Add("falar " + a.Text); return Task.FromResult("ok"); })
        .Add<NoArgs>("parar", "Para.", (_, _) => { log.Add("parar"); return Task.FromResult("ok"); })
        .Add<MoveToArgs>("andar_ate", "Anda.", (a, _) => { log.Add(FormattableString.Invariant($"andar {a.X} {a.Y} {a.Z}")); return Task.FromResult("ok"); });

    [Theory]
    [InlineData("falar(\"Oi para todo mundo!\")", "falar Oi para todo mundo!")]
    [InlineData("falar('Oi!')", "falar Oi!")]
    [InlineData("parar", "parar")]
    [InlineData("parar()", "parar")]
    [InlineData("andar_ate(x=1, y=2, z=3)", "andar 1 2 3")]
    [InlineData("andar_ate(x: \"1\", y: 2, z: 3)", "andar 1 2 3")]
    public async Task ParenthesesAndBareName(string text, string expected)
    {
        var log = new List<string>();
        var box = Box(log);
        Assert.True(box.TryParseTextCall(text, out var call), text);
        await box.InvokeAsync(call, TestContext.Current.CancellationToken);
        Assert.Equal([expected], log);
    }

    [Theory]
    [InlineData("falar", true)]
    [InlineData("andar_ate", true)]
    [InlineData("falar()", true)]
    [InlineData("Vou falar com ele", false)]
    [InlineData("parar de andar", false)]
    public void BareToolName(string text, bool bare) => Assert.Equal(bare, Box([]).IsBareToolName(text));

    [Fact]
    public void BareNameOfToolWithRequiredArgs_IsNotACall() => Assert.False(Box([]).TryParseTextCall("falar", out _));
}

/// <summary>Nome e argumentos separados por espaço (visto no Gemma 4 E2B): "falar Oi pessoal", "seguir Lia 1.5".</summary>
public sealed class LlmSpacedToolCallTests
{
    private sealed record SayArgs(string Text);

    private sealed record FollowArgs(string? TargetId, double? Distance);

    private sealed record NoArgs;

    private static LlmToolbox Box(List<string> log) => new LlmToolbox()
        .Add<SayArgs>("falar", "Fala.", (a, _) => { log.Add("falar " + a.Text); return Task.FromResult("ok"); })
        .Add<FollowArgs>("seguir", "Segue.", (a, _) => { log.Add(FormattableString.Invariant($"seguir {a.TargetId} {a.Distance}")); return Task.FromResult("ok"); })
        .Add<NoArgs>("parar", "Para.", (_, _) => { log.Add("parar"); return Task.FromResult("ok"); });

    [Theory]
    [InlineData("falar Oi pessoal", "falar Oi pessoal")]
    [InlineData("falar Oi pessoal!", "falar Oi pessoal!")]
    [InlineData("seguir Lia 1.5", "seguir Lia 1.5")]
    [InlineData("seguir Dana", "seguir Dana ")]
    public async Task Recognized(string text, string expected)
    {
        var log = new List<string>();
        var box = Box(log);
        Assert.True(box.TryParseTextCall(text, out var call), text);
        await box.InvokeAsync(call, TestContext.Current.CancellationToken);
        Assert.Equal([expected], log);
    }

    [Theory]
    [InlineData("seguir em frente")]       // "frente" não é número: continua fala
    [InlineData("parar de andar")]         // parar não tem argumentos
    [InlineData("seguir Dana 2 rápido")]   // palavras demais
    [InlineData("Vamos seguir juntos")]
    public void StaysSpeech(string text) => Assert.False(Box([]).TryParseTextCall(text, out _), text);
}

/// <summary>
/// Objeto com chaves E valores sem aspas, visto no Gemma 4 E2B com o parceiro do Minecraft: "mudar_modo{modo:ficar}".
/// Antes, a recuperação só punha aspas nas chaves, o JSON continuava inválido e o personagem falava o código.
/// </summary>
public sealed class LlmBareValueToolCallTests
{
    private sealed record ModeArgs(string Modo);

    private sealed record PlaceArgs(string Lugar, bool? Rapido);

    private sealed record MoveToArgs(double X, double Y, double Z);

    private static LlmToolbox Box(List<string> log) => new LlmToolbox()
        .Add<ModeArgs>("mudar_modo", "Muda o modo.", (a, _) => { log.Add("modo " + a.Modo); return Task.FromResult("ok"); })
        .Add<PlaceArgs>("ir_para_lugar", "Vai a um lugar.", (a, _) => { log.Add($"lugar {a.Lugar} {a.Rapido}"); return Task.FromResult("ok"); })
        .Add<MoveToArgs>("andar_ate", "Anda.", (a, _) => { log.Add(FormattableString.Invariant($"andar {a.X} {a.Y} {a.Z}")); return Task.FromResult("ok"); });

    [Theory]
    [InlineData("mudar_modo{modo:ficar}", "modo ficar")]
    [InlineData("mudar_modo{ modo: coletar }", "modo coletar")]
    [InlineData("mudar_modo{\"modo\": seguir}", "modo seguir")]
    [InlineData("ir_para_lugar{lugar: casa da praia, rapido: true}", "lugar casa da praia True")]
    [InlineData("ir_para_lugar{lugar:'casa', rapido:false}", "lugar casa False")]
    [InlineData("andar_ate{x: 1, y: 64, z: -3.5}", "andar 1 64 -3.5")]
    [InlineData("call:mudar_modo{modo:ficar}", "modo ficar")]
    public async Task UnquotedValues_AreRecognized(string text, string expected)
    {
        var log = new List<string>();
        var box = Box(log);
        Assert.True(box.TryParseTextCall(text, out var call), text);
        await box.InvokeAsync(call, TestContext.Current.CancellationToken);
        Assert.Equal([expected], log);
    }

    [Theory]
    [InlineData("mudar_modo{modo:ficar}", true)]
    [InlineData("andar_ate{x: um lugar}", true)]
    [InlineData("ir_para_lugar(", true)]
    [InlineData("outra_coisa{a:b}", false)]
    [InlineData("Vou mudar o modo para ficar", false)]
    [InlineData("mudar modo", false)]
    public void LooksLikeToolCall(string text, bool expected) => Assert.Equal(expected, Box([]).LooksLikeToolCall(text));

    [Theory]
    [InlineData("mudar_modo(modo: coletar) Beleza, vamos coletar o que tivermos.", "modo coletar", "Beleza, vamos coletar o que tivermos.")]
    [InlineData("Beleza, já vou! mudar_modo{modo:seguir}", "modo seguir", "Beleza, já vou!")]
    [InlineData("- mudar_modo(modo: ficar) -", "modo ficar", "")]
    [InlineData("Indo! ir_para_lugar(lugar: \"casa\") Te espero lá.", "lugar casa ", "Indo! Te espero lá.")]
    public async Task CallInsideSpeech_RunsTheCall_AndKeepsTheRestAsSpeech(string text, string expectedCall, string expectedSpeech)
    {
        var log = new List<string>();
        var box = Box(log);
        Assert.False(box.TryParseTextCall(text, out _), "o texto inteiro não é só a chamada");
        Assert.True(box.TryExtractTextCalls(text, out var calls, out var speech), text);
        foreach (var call in calls)
        {
            await box.InvokeAsync(call, TestContext.Current.CancellationToken);
        }

        Assert.Equal([expectedCall], log);
        Assert.Equal(expectedSpeech, speech);
    }

    [Theory]
    [InlineData("Vou pra casa agora mesmo, não se preocupe.")]
    [InlineData("Posso mudar de modo (se você quiser) depois.")]
    [InlineData("outra_coisa(a: 1) e mais nada")]
    public void SpeechWithoutKnownCalls_IsNotTouched(string text) =>
        Assert.False(Box([]).TryExtractTextCalls(text, out _, out _));

    [Fact]
    public async Task SessionLoop_RunsTheCallInsideSpeech_AndSpeaksTheRest()
    {
        await using var fake = await FakeMotor.StartAsync();
        fake.Responder = _ => new FakeReply("mudar_modo(modo: coletar) Beleza, vamos coletar!");
        var log = new List<string>();
        var reply = await fake.CreateClient().Session("fala-com-chamada").AskWithToolsAsync("coleta", Box(log), ct: CancellationToken.None);
        Assert.Equal("Beleza, vamos coletar!", reply.Text);
        Assert.Equal("ferramenta-texto", reply.FinishReason);
        Assert.Single(reply.ToolCalls);
        Assert.Equal(["modo coletar"], log);
    }

    [Fact]
    public async Task SessionLoop_ExecutesTheUnquotedCall_InsteadOfSpeakingIt()
    {
        await using var fake = await FakeMotor.StartAsync();
        fake.Responder = _ => new FakeReply("mudar_modo{modo:ficar}");
        var log = new List<string>();
        var reply = await fake.CreateClient().Session("texto-sem-aspas").AskWithToolsAsync("fica aí", Box(log), ct: CancellationToken.None);
        Assert.Equal("", reply.Text);
        Assert.Equal("ferramenta-texto", reply.FinishReason);
        Assert.Equal(["modo ficar"], log);
    }

    [Fact]
    public async Task SessionLoop_NeverSpeaksAnUnreadableCallShape()
    {
        await using var fake = await FakeMotor.StartAsync();
        fake.Responder = _ => new FakeReply("ir_para_lugar(lugar=");
        var log = new List<string>();
        var reply = await fake.CreateClient().Session("texto-ilegivel").AskWithToolsAsync("vai", Box(log), ct: CancellationToken.None);
        Assert.Equal("", reply.Text);
        Assert.Equal("ferramenta-incompleta", reply.FinishReason);
        Assert.Empty(log);
    }
}
