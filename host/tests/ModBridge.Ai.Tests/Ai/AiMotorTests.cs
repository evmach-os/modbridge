using System.Diagnostics;
using System.Globalization;
using ModBridge.Llm;
using ModBridge.Testing;
using Xunit;
using static ModBridge.Ai.Tests.AiLayer.AiTestSupport;

namespace ModBridge.Ai.Tests.AiLayer;

/// <summary>A camada de IA contra o motor falso (sem bridge): envio, decisão, reserva, prazo, limite, votação, roteador, conversa e rastro.</summary>
public sealed class AiMotorTests
{
    /// <summary>Decisão de teste.</summary>
    public sealed record Reacao(string Acao, string? Fala);

    /// <summary>Ação de teste (enum por nome).</summary>
    public enum Acao
    {
        Fugir,
        Lutar,
    }

    /// <summary>Decisão com enum.</summary>
    public sealed record Plano(Acao Acao);

    /// <summary>Voto de teste.</summary>
    public sealed record Voto(string Valor);

    /// <summary>Argumentos da ferramenta de teste.</summary>
    public sealed record SomaArgs(int A, int B);

    [Fact]
    public async Task Ask_ReturnsTheMotorText_AndSendsProfileModelAndSystem()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = _ => new FakeReply("olá, jogador");
        var env = NewEnvironment(Settings(motor.AddressText, Visao with { SystemPrompt = "Você é um guia." }));

        var text = await env.For("visao", NewSource()).AskAsync("Diga oi", "Seja breve.", Ct);

        Assert.Equal("olá, jogador", text);
        var request = motor.Requests[^1];
        Assert.Equal("oneshot", request.Kind);
        Assert.Equal("gemma-4-E2B-it", request.Model);
        Assert.Equal("Você é um guia.\n\nSeja breve.", request.System);
        Assert.Equal("Diga oi", request.Text);
    }

    [Fact]
    public async Task SendAsync_FillsTheResult_AndTheTrace()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = _ => new FakeReply("resposta", Thinking: "pensei");
        var env = NewEnvironment(Settings(motor.AddressText, Visao));
        var source = NewSource();

        var result = await env.For("visao", source).Prompt("Oi").Tag("marca").SendAsync(Ct);

        Assert.Equal("resposta", result.Text);
        Assert.Equal("pensei", result.Thinking);
        Assert.Equal("visao", result.Profile);
        Assert.Equal("gemma-4-E2B-it", result.Model);
        Assert.Equal("ok", result.Outcome);
        Assert.Null(result.FallbackFrom);
        Assert.True(result.TraceId > 0);

        var record = Assert.Single(TraceOf(source));
        Assert.Equal(result.TraceId, record.Id);
        Assert.Equal("ask", record.Kind);
        Assert.Equal("ok", record.Outcome);
        Assert.Equal("resposta", record.Response);
        Assert.Equal("Oi", record.Prompt);
        Assert.Equal("marca", record.Tag);
        Assert.Equal(env.Session.Id, record.SessionId);
    }

    [Fact]
    public async Task Decide_ReturnsTheTypedDecision_WithTheSchema()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = r => r.JsonSchema.Contains("acao", StringComparison.Ordinal)
            ? new FakeReply("""{"acao":"Fugir","fala":"socorro"}""")
            : new FakeReply("sem esquema");
        var env = NewEnvironment(Settings(motor.AddressText, Visao));

        var decision = await env.For("visao").DecideAsync<Reacao>("Fugir ou lutar?", ct: Ct);

        Assert.Equal(new Reacao("Fugir", "socorro"), decision);
        Assert.False(string.IsNullOrEmpty(motor.Requests[^1].JsonSchema));
    }

    [Fact]
    public async Task Decide_IsNotCutByTheSpeechLimitOfTheProfile()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = r => new FakeReply(string.IsNullOrEmpty(r.JsonSchema) ? "oi" : """{"acao":"Lutar"}""");
        var env = NewEnvironment(Settings(motor.AddressText, Visao with { MaxTokens = 160 }));

        await env.For("visao").DecideAsync<Reacao>("Fugir ou lutar?", ct: Ct);
        Assert.Equal(1500, motor.Requests[^1].MaxTokens);
        await env.For("visao").Prompt("E agora?").MaxTokens(300).DecideAsync<Reacao>(Ct); // o pedido disse: vale o dele
        Assert.Equal(300, motor.Requests[^1].MaxTokens);
        await env.For("visao").AskAsync("Oi", ct: Ct); // a fala continua curta
        Assert.Equal(160, motor.Requests[^1].MaxTokens);
    }

    [Fact]
    public async Task Decide_ReadsEnumsByName()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = _ => new FakeReply("""{"acao":"Lutar"}""");
        var env = NewEnvironment(Settings(motor.AddressText, Visao));

        var plan = await env.For("visao").Prompt("E agora?").DecideAsync<Plano>(Ct);

        Assert.Equal(Acao.Lutar, plan.Acao);
    }

    [Fact]
    public async Task Decide_InvalidJson_ThrowsAiException_AndOrDefaultFallsBack()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = _ => new FakeReply("isto não é JSON");
        var env = NewEnvironment(Settings(motor.AddressText, Visao));

        await Assert.ThrowsAsync<AiException>(() => env.For("visao").Prompt("E agora?").DecideAsync<Reacao>(Ct));

        var fallback = await env.For("visao").Prompt("E agora?").DecideOrDefaultAsync(new Reacao("Ignorar", null), Ct);
        Assert.Equal("Ignorar", fallback.Acao);
    }

    [Fact]
    public async Task ModelWithoutImage_FallsBackToTheNextProfile()
    {
        await using var motor = await StartMotorAsync();
        var env = NewEnvironment(Settings(motor.AddressText, Visao, Rapido));
        var source = NewSource();

        var result = await env.For("rapido", source).Prompt("O que tem na imagem?").WithImage(TinyPng).SendAsync(Ct);

        Assert.Equal("fallback", result.Outcome);
        Assert.Equal("visao", result.Profile);
        Assert.Equal("rapido", result.FallbackFrom);
        var request = motor.Requests[^1];
        Assert.Equal("gemma-4-E2B-it", request.Model);
        Assert.Equal(1, request.ImageCount);
        Assert.Equal("fallback", Assert.Single(TraceOf(source)).Outcome);
    }

    [Fact]
    public async Task ModelWithoutImage_AndNoFallback_ThrowsNotSupported()
    {
        await using var motor = await StartMotorAsync();
        var texto = new AiProfile { Name = "texto", Model = "Qwen3.5-0.8B" };
        var env = NewEnvironment(Settings(motor.AddressText, texto));

        var ex = await Assert.ThrowsAsync<AiNotSupportedException>(
            () => env.For("texto").Prompt("Veja").WithImage(TinyPng).AskAsync(Ct));

        Assert.Contains("imagem", ex.Message);
        Assert.Empty(motor.Requests);
    }

    [Fact]
    public async Task UnknownModel_FallsBack()
    {
        await using var motor = await StartMotorAsync();
        var sumido = new AiProfile { Name = "sumido", Model = "modelo-que-nao-existe", Fallback = ["visao"] };
        var env = NewEnvironment(Settings(motor.AddressText, sumido, Visao));

        var result = await env.For("sumido").Prompt("Oi").SendAsync(Ct);

        Assert.Equal("visao", result.Profile);
        Assert.Equal("fallback", result.Outcome);
    }

    [Fact]
    public async Task ClosedMotor_ThrowsUnavailable_AndOrDefaultReturnsTheFallback()
    {
        var log = new CapturingAiLog();
        var env = NewEnvironment(Settings(MissingMotorAddress(), Visao), log);
        var source = NewSource();

        Assert.False(await env.For("visao").IsAvailableAsync(Ct));
        await Assert.ThrowsAsync<AiUnavailableException>(() => env.For("visao", source).AskAsync("Oi", ct: Ct));

        var text = await env.For("visao", source).AskOrDefaultAsync("Oi", "frase pronta", ct: Ct);
        Assert.Equal("frase pronta", text);
        Assert.Single(log.Warnings);

        var trace = TraceOf(source);
        Assert.Equal(2, trace.Count);
        Assert.All(trace, r => Assert.Equal("unavailable", r.Outcome));
    }

    [Fact]
    public async Task Timeout_CancelsAndThrowsAiTimeout()
    {
        await using var motor = await StartMotorAsync(new FakeMotorOptions { ReplyDelay = TimeSpan.FromSeconds(5) });
        var lento = Visao with { Timeout = TimeSpan.FromMilliseconds(300) };
        var env = NewEnvironment(Settings(motor.AddressText, lento));
        var source = NewSource();
        var sw = Stopwatch.StartNew();

        await Assert.ThrowsAsync<AiTimeoutException>(() => env.For("visao", source).AskAsync("Oi", ct: Ct));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4), $"deveria desistir no prazo; levou {sw.Elapsed}");
        Assert.Equal("timeout", Assert.Single(TraceOf(source)).Outcome);
    }

    [Fact]
    public async Task Timeout_FromTheRequest_OverridesTheProfile()
    {
        await using var motor = await StartMotorAsync(new FakeMotorOptions { ReplyDelay = TimeSpan.FromSeconds(5) });
        var env = NewEnvironment(Settings(motor.AddressText, Visao));

        await Assert.ThrowsAsync<AiTimeoutException>(
            () => env.For("visao").Prompt("Oi").Timeout(TimeSpan.FromMilliseconds(200)).AskAsync(Ct));
    }

    [Fact]
    public async Task CallerCancellation_PassesThrough()
    {
        await using var motor = await StartMotorAsync(new FakeMotorOptions { ReplyDelay = TimeSpan.FromSeconds(5) });
        var env = NewEnvironment(Settings(motor.AddressText, Visao));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(200);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => env.For("visao").AskOrDefaultAsync("Oi", "reserva", ct: cts.Token));
    }

    [Fact]
    public async Task RateLimit_PerProfile()
    {
        await using var motor = await StartMotorAsync();
        var limitado = Visao with { MaxCallsPerMinute = 2 };
        var env = NewEnvironment(Settings(motor.AddressText, limitado));
        var source = NewSource();

        await env.For("visao", source).AskAsync("1", ct: Ct);
        await env.For("visao", source).AskAsync("2", ct: Ct);
        await Assert.ThrowsAsync<AiRateLimitedException>(() => env.For("visao", source).AskAsync("3", ct: Ct));

        Assert.Equal(2, motor.Requests.Count);
        Assert.Equal("rateLimited", TraceOf(source)[^1].Outcome);
    }

    [Fact]
    public async Task Vote_MajorityWins()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = r => new FakeReply(r.Model == "gemma-4-E2B-it" ? """{"valor":"sim"}""" : """{"valor":"não"}""");
        var a = new AiProfile { Name = "a", Model = "gemma-4-E2B-it" };
        var b = new AiProfile { Name = "b", Model = "Qwen3.5-0.8B" };
        var c = new AiProfile { Name = "c", Model = "gemma-4-E2B-it" };
        var env = NewEnvironment(Settings(motor.AddressText, a, b, c));

        var vote = await env.For().Prompt("Atacar?").VoteAsync<Voto>(["a", "b", "c"], Ct);

        Assert.Equal("sim", vote.Winner.Valor);
        Assert.Equal(3, vote.Ballots.Count);
        Assert.All(vote.Ballots, x => Assert.True(x.Ok));
        Assert.Equal(2.0 / 3, vote.Agreement, 3);
        Assert.Equal(3, motor.Requests.Count);
    }

    [Fact]
    public async Task Vote_Tie_FollowsTheListOrder()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = r => new FakeReply(r.Model == "gemma-4-E2B-it" ? """{"valor":"sim"}""" : """{"valor":"não"}""");
        var a = new AiProfile { Name = "a", Model = "gemma-4-E2B-it" };
        var b = new AiProfile { Name = "b", Model = "Qwen3.5-0.8B" };
        var env = NewEnvironment(Settings(motor.AddressText, a, b));

        var first = await env.For().Prompt("Atacar?").VoteAsync<Voto>(["b", "a"], Ct);
        var second = await env.For().Prompt("Atacar?").VoteAsync<Voto>(["a", "b"], Ct);

        Assert.Equal("não", first.Winner.Valor);
        Assert.Equal("sim", second.Winner.Valor);
        Assert.Equal(0.5, first.Agreement, 3);
    }

    [Fact]
    public async Task Vote_FailedProfile_CountsAsBallotWithError()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = _ => new FakeReply("""{"valor":"sim"}""");
        var quebrado = new AiProfile { Name = "quebrado", Model = "modelo-que-nao-existe" };
        var env = NewEnvironment(Settings(motor.AddressText, quebrado, Visao));

        var vote = await env.For().Prompt("Atacar?").VoteAsync<Voto>(["quebrado", "visao"], Ct);

        Assert.Equal("sim", vote.Winner.Valor);
        Assert.False(vote.Ballots[0].Ok);
        Assert.NotNull(vote.Ballots[0].Error);
        Assert.True(vote.Ballots[1].Ok);
        Assert.Equal(0.5, vote.Agreement, 3);
    }

    [Fact]
    public async Task Vote_AllFailed_Throws()
    {
        var env = NewEnvironment(Settings(MissingMotorAddress(), Visao));

        await Assert.ThrowsAsync<AiUnavailableException>(() => env.For().Prompt("Atacar?").VoteAsync<Voto>(["visao"], Ct));
    }

    [Fact]
    public async Task Route_ClassifierPicksTheRoute_AndTheWholeRequestGoesThere()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = r => r.JsonSchema.Contains("rota", StringComparison.Ordinal)
            ? new FakeReply("""{"rota":"visao"}""")
            : new FakeReply("resposta da " + r.Model);
        var memory = new EventMemory();
        memory.Note("Nota do contexto.");
        var env = NewEnvironment(Settings(motor.AddressText, Visao, Rapido), memory: memory);
        var routes = new Dictionary<string, string> { ["visao"] = "visao", ["conversa"] = "rapido" };

        var result = await env.For().Prompt("O que tem na tela?").WithContext(GameContext.Notes).RouteAsync("rapido", routes, Ct);

        Assert.Equal("visao", result.RouteLabel);
        Assert.Equal("visao", result.Profile);
        Assert.Equal("resposta da gemma-4-E2B-it", result.Text);
        var classifier = motor.Requests[0];
        Assert.Equal("Qwen3.5-0.8B", classifier.Model);
        Assert.Equal("O que tem na tela?", classifier.Text);
        Assert.Contains("Nota do contexto.", motor.Requests[^1].Text);
    }

    [Fact]
    public async Task Route_ClassifierFailure_UsesTheFirstRoute()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = r => r.JsonSchema.Contains("rota", StringComparison.Ordinal) ? new FakeReply("lixo") : new FakeReply("ok");
        var env = NewEnvironment(Settings(motor.AddressText, Visao, Rapido));
        var routes = new Dictionary<string, string> { ["conversa"] = "rapido", ["visao"] = "visao" };

        var result = await env.For().Prompt("Oi").RouteAsync("visao", routes, Ct);

        Assert.Equal("conversa", result.RouteLabel);
    }

    [Fact]
    public async Task Conversation_OverTheTokenCeiling_RestartsFromTheSystem()
    {
        // Visto no jogo: a conversa de um cérebro com print a cada ciclo chegou a 28 mil tokens (5–10 s por ciclo).
        await using var motor = await StartMotorAsync();
        var log = new CapturingAiLog();
        var env = NewEnvironment(Settings(motor.AddressText, Visao with { ConversationTokens = 10 }), log);
        var conversation = env.For("visao").Conversation("longa");
        var expected = $"mb:{env.Session.Id}:longa";

        await conversation.AskAsync("uma mensagem comprida o bastante para passar do teto de quarenta tokens da conversa, de propósito, com folga, mais de cento e sessenta caracteres", Ct);

        await WaitUntilAsync(() => !motor.OpenSessions.Contains(expected), "a conversa passar do teto e fechar");
        Assert.Contains(log.Lines, l => l.Message.Contains("teto 10", StringComparison.Ordinal));

        // Reabre do zero e responde. Não dá para olhar OpenSessions aqui: com teto 10, esta resposta também passa dele e a
        // sessão fecha de novo em seguida.
        await conversation.AskAsync("e agora?", Ct);
        Assert.Contains(motor.Requests, r => r.SessionId == expected && r.Texts.Contains("e agora?"));
    }

    [Fact]
    public async Task Conversation_OverTheTokenCeiling_IsCompacted_AndTheSummaryOpensTheNextSession()
    {
        // Antes a conversa só recomeçava do system e os assuntos se perdiam; agora as trocas viram um resumo curto que
        // entra no system da sessão nova.
        await using var motor = await StartMotorAsync();
        var log = new CapturingAiLog();
        var env = NewEnvironment(Settings(motor.AddressText, Visao with { ConversationTokens = 10 }), log);
        motor.Responder = r => r.Texts.Any(t => t.Contains("novo resumo da conversa", StringComparison.Ordinal))
            ? new FakeReply("Pedro pediu para minerar ferro; o parceiro combinou de esperar na casa.")
            : new FakeReply("Combinado!");
        var conversation = env.For("visao").Conversation("parceiro");
        var expected = $"mb:{env.Session.Id}:parceiro";

        await conversation.AskAsync("uma mensagem comprida o bastante para passar do teto de tokens da conversa, de propósito: minera ferro e me espera na casa", Ct);
        await WaitUntilAsync(() => log.Lines.Any(l => l.Message.Contains("compactada", StringComparison.Ordinal)), "a conversa ser compactada");

        await conversation.AskAsync("e agora?", Ct);
        var last = motor.Requests.Last(r => r.SessionId == expected);
        Assert.Contains("[Resumo da conversa até agora]", last.System);
        Assert.Contains("minerar ferro", last.System);
        // com teto 10, cada mensagem passa do teto: a primeira compactação resume a primeira troca
        var compaction = motor.Requests.First(r => r.Texts.Any(t => t.Contains("novo resumo da conversa", StringComparison.Ordinal)));
        Assert.Contains(compaction.Texts, t => t.Contains("minera ferro", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Preload_UsesTheMotorsDevice_AndWarnsWhenTheProfileAsksForAnother()
    {
        // O motor gera sempre na placa configurada nele (o pedido não escolhe): pré-carregar em outra placa criaria uma
        // cópia que nenhum pedido usa — visto no jogo real com o Qwen (uma cópia na gpu:1 e outra na gpu:0).
        await using var motor = await StartMotorAsync();
        var log = new CapturingAiLog();
        var env = NewEnvironment(Settings(motor.AddressText, Visao, Rapido with { Device = "gpu:0", Preload = true }), log);

        await env.PreloadAsync(Ct);

        var qwen = (await motor.CreateClient().ListModelsAsync(Ct)).First(m => m.Name == "Qwen3.5-0.8B");
        Assert.True(qwen.IsReady, qwen.State);
        Assert.Equal("gpu:1", qwen.Device);   // a placa do motor, não a do perfil
        Assert.Contains(log.Warnings, w => w.Contains("tela Modelos", StringComparison.Ordinal));
    }

    [Fact]
    public void ConversationTokens_RoundTripsInTheManifest()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""{ "profiles": { "visao": { "model": "m", "conversationTokens": 0 } } }""");
        var settings = AiSettings.Parse(doc.RootElement);
        Assert.Equal(0, settings.Resolve("visao").ConversationTokens);
        Assert.Equal(8192, settings.Resolve(null).ConversationTokens);
    }

    [Fact]
    public async Task Conversation_UsesTheNamedSession_AndResetClosesIt()
    {
        await using var motor = await StartMotorAsync();
        var env = NewEnvironment(Settings(motor.AddressText, Visao));
        var conversation = env.For("visao").Conversation("npc-bob", "Você é o Bob.");
        var expected = $"mb:{env.Session.Id}:npc-bob";

        await conversation.AskAsync("oi", Ct);
        await conversation.AskAsync("tudo bem?", Ct);

        Assert.Equal(2, motor.Requests.Count);
        Assert.All(motor.Requests, r =>
        {
            Assert.Equal("session", r.Kind);
            Assert.Equal(expected, r.SessionId);
        });
        Assert.Equal("tudo bem?", motor.Requests[^1].Text);
        Assert.Contains("Você é o Bob.", motor.Requests[^1].System);
        Assert.Contains(expected, motor.OpenSessions);

        await conversation.ResetAsync(Ct);
        await WaitUntilAsync(() => !motor.OpenSessions.Contains(expected), "a sessão da conversa fechar");
    }

    [Fact]
    public async Task Conversation_DecideKeepsTheImage()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = _ => new FakeReply("""{"acao":"Fugir","fala":null}""");
        var env = NewEnvironment(Settings(motor.AddressText, Visao));

        var decision = await env.For("visao").Request().InConversation("cena").WithImage(TinyPng).Prompt("E agora?").DecideAsync<Reacao>(Ct);

        Assert.Equal("Fugir", decision.Acao);
        var request = motor.Requests[^1];
        Assert.Equal("session", request.Kind);
        Assert.Equal(1, request.ImageCount);
        Assert.False(string.IsNullOrEmpty(request.JsonSchema));
    }

    [Fact]
    public async Task GameTools_CustomTool_IsCalledAndRecorded()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = r => r.ToolResults.Count == 0
            ? new FakeReply("", [("somar", """{"a":2,"b":3}""")])
            : new FakeReply("resultado " + r.ToolResults[0].Content);
        var env = NewEnvironment(Settings(motor.AddressText, Visao));
        var source = NewSource();
        var tools = GameToolset.Empty(env.Session)
            .Add<SomaArgs>("somar", "Soma dois números.", (a, _) => Task.FromResult((a.A + a.B).ToString(CultureInfo.InvariantCulture)));

        var result = await env.For("visao", source).Prompt("Quanto é 2 + 3?").WithGameTools(tools).SendAsync(Ct);

        Assert.Equal("resultado 5", result.Text);
        var call = Assert.Single(result.ToolCalls);
        Assert.Equal("somar", call.Name);
        Assert.Equal("5", call.Result);
        Assert.True(call.Executed);
        Assert.Contains("somar", motor.Requests[0].ToolNames);
        var record = Assert.Single(TraceOf(source));
        Assert.Equal("tools", record.Kind);
        Assert.Single(record.ToolCalls);
    }

    [Fact]
    public async Task GameTools_DryRun_DoesNotRunTheTool()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = r => r.ToolResults.Count == 0
            ? new FakeReply("", [("somar", """{"a":2,"b":3}""")])
            : new FakeReply(r.ToolResults[0].Content);
        var env = NewEnvironment(Settings(motor.AddressText, Visao));
        var ran = false;
        var tools = GameToolset.Empty(env.Session)
            .Add<SomaArgs>("somar", "Soma dois números.", (a, _) =>
            {
                ran = true;
                return Task.FromResult("5");
            });
        tools.DryRun = true;

        var result = await env.For("visao").Prompt("Quanto é 2 + 3?").WithGameTools(tools).SendAsync(Ct);

        Assert.False(ran);
        Assert.StartsWith("simulado: somar", result.Text);
        Assert.False(Assert.Single(result.ToolCalls).Executed);
    }

    [Fact]
    public async Task Screen_WithoutMediaScreen_GoesWithoutImage_AndWarns()
    {
        await using var motor = await StartMotorAsync();
        var log = new CapturingAiLog();
        var env = NewEnvironment(Settings(motor.AddressText, Visao), log);

        await env.For("visao").LookAsync("O que tem na tela?", ct: Ct);

        var request = motor.Requests[^1];
        Assert.Equal(0, request.ImageCount);
        Assert.Contains("[Tela]\nindisponível: a sessão não tem media.screen", request.Text);
        Assert.Contains(log.Warnings, w => w.Contains("print da tela indisponível", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stream_YieldsDeltas_AndTheFinalReply()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = _ => new FakeReply("uma resposta em pedaços");
        var env = NewEnvironment(Settings(motor.AddressText, Visao));
        var source = NewSource();

        var deltas = new List<LlmDelta>();
        await foreach (var d in env.For("visao", source).Prompt("Conte").StreamAsync(Ct))
        {
            deltas.Add(d);
        }

        Assert.NotNull(deltas[^1].Final);
        Assert.Equal("uma resposta em pedaços", deltas[^1].Final!.Text);
        Assert.Equal("uma resposta em pedaços", string.Concat(deltas.Where(d => !d.IsThinking).Select(d => d.Text)));
        var record = Assert.Single(TraceOf(source));
        Assert.Equal("stream", record.Kind);
        Assert.Equal("ok", record.Outcome);
    }

    [Fact]
    public async Task Preload_LoadsTheProfilesModels()
    {
        await using var motor = await StartMotorAsync();
        var env = NewEnvironment(Settings(motor.AddressText, Rapido with { Preload = true }));

        await env.PreloadAsync(Ct);

        var models = await env.GetModelsAsync(refresh: true, Ct);
        Assert.True(models.Single(m => m.Name == "Qwen3.5-0.8B").IsReady);
    }

    [Fact]
    public async Task BrainSource_IsTracedAsBrain()
    {
        await using var motor = await StartMotorAsync();
        var env = NewEnvironment(Settings(motor.AddressText, Visao));
        var source = "cérebro:" + Guid.NewGuid().ToString("N");

        await env.For("visao", source).AskAsync("Decida", ct: Ct);

        Assert.Equal("brain", Assert.Single(TraceOf(source)).Kind);
    }

    [Fact]
    public async Task TraceDisabledInSettings_RecordsNothing()
    {
        await using var motor = await StartMotorAsync();
        var env = NewEnvironment(Settings(motor.AddressText, Visao) with { Trace = false });
        var source = NewSource();

        var result = await env.For("visao", source).Prompt("Oi").SendAsync(Ct);

        Assert.Equal(0, result.TraceId);
        Assert.Empty(TraceOf(source));
    }
}
