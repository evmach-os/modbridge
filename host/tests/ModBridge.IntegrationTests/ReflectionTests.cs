using System.Collections.Concurrent;
using ModBridge.Ai;
using ModBridge.Memory;
using ModBridge.Scripting;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// O nível 4 "Refletir" (NIVEL-4-E-PLANOS §9.2) com o <see cref="FakeMotor"/> e o runner de planos de verdade: cada
/// veredito aplicado, a validação (habilidade desconhecida, troca de objetivo), as lições, o registro, a falha de passo
/// (decisão devolvida ao runner), o gatilho "ordem" e "sem IA, não reflete".
/// </summary>
[Collection(TimedCollection.Name)]
public sealed class ReflectionTests : IAsyncLifetime
{
    private const string Agent = "parceiro";
    private const string Goal = "Conseguir 3 de ferro";

    private readonly string _dir = TestUtil.NewTempDirectory("refletir");
    private readonly CapturingLog _log = new("refletir", echo: false);
    private readonly ConcurrentQueue<ReflectionSpeech> _spoken = new();
    private readonly TaskCompletionSource _hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private PlanController _controller = null!;
    private IPlans _plans = null!;
    private MemoryStore _memory = null!;
    private int _mineFailures;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        var session = ReflectionTestSessions.Create();
        _controller = new PlanController(_log);
        var ctx = ScriptContext.CreateStandalone(session.Client, session, "refletir-teste", _log);
        _plans = new ContextPlans(_controller, ctx);
        _plans.RegisterSkill("esperar", "espera o teste liberar", async (_, _, ct) =>
        {
            await _hold.Task.WaitAsync(ct);
            return SkillResult.Ok();
        });
        _plans.RegisterSkill("obter", "obtém um item (atalho do mod)", (_, _, _) => Task.FromResult(SkillResult.Ok()));
        _plans.RegisterSkill("minerar", "minera blocos", (_, _, _) =>
            Task.FromResult(Interlocked.Decrement(ref _mineFailures) >= 0 ? SkillResult.Fail("sem ferro por perto") : SkillResult.Ok()));
        _memory = new MemoryStore(new MemoryOptions { Directory = Path.Combine(_dir, "memoria"), AutosaveDelay = TimeSpan.Zero });
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _hold.TrySetResult();
        await _controller.CloseAsync(TimeSpan.FromSeconds(2));
        await _memory.DisposeAsync();
        TestUtil.TryDelete(_dir);
    }

    // ------------------------------------------------------------------ vereditos

    [Fact]
    public async Task Continue_ChangesNothing_AndIsLogged()
    {
        await using var motor = await StartMotorAsync(Reply("""{ "veredito": "seguir", "motivo": "indo bem", "fala": "nada", "ajuste": null, "plano": null, "licao": null }"""));
        await using var engine = NewEngine(motor.AddressText);
        var run = await StartHeldPlanAsync();

        var outcome = await engine.ReflectNowAsync(run, ReflectionTriggers.Periodic, ct: Ct);

        Assert.NotNull(outcome);
        Assert.Equal(ReflectionVerdicts.Continue, outcome.Verdict.Verdict);
        Assert.Null(outcome.Record.Said);   // seguir não fala
        Assert.Empty(run.Revisions);
        Assert.Equal(PlanStatus.Running, run.Status);
        var record = Assert.Single(ReflectionLog.Read(_dir));
        Assert.Equal(ReflectionTriggers.Periodic, record.Trigger);
        Assert.Equal("seguir", record.Verdict);
        Assert.Equal("indo bem", record.Reason);
        Assert.True(record.Valid);
        Assert.False(record.Applied);
        Assert.Equal(run.RunId, record.RunId);
        Assert.Equal(Goal, record.Goal);

        // O pedido: conversa própria, esquema com as habilidades, blocos com o plano, o pedido, o estado e as habilidades.
        var request = Assert.Single(motor.Requests);
        Assert.Equal("session", request.Kind);
        Assert.Contains("refletir:" + Agent, request.SessionId, StringComparison.Ordinal);
        Assert.Contains("\"veredito\"", request.JsonSchema, StringComparison.Ordinal);
        Assert.Contains("\"minerar\"", request.JsonSchema, StringComparison.Ordinal);
        Assert.Contains("traz 3 ferros", request.Text, StringComparison.Ordinal);
        Assert.Contains("Steve", request.Text, StringComparison.Ordinal);
        Assert.Contains("[agora] p1", request.Text, StringComparison.Ordinal);
        Assert.Contains("[falta] p2", request.Text, StringComparison.Ordinal);
        Assert.Contains("mochila: vazia", request.Text, StringComparison.Ordinal);
        Assert.Contains("- minerar: minera blocos", request.Text, StringComparison.Ordinal);
        Assert.Contains("nível 4", request.System, StringComparison.Ordinal);
        Assert.True(request.MaxTokens >= 1500, $"o teto da fala ({request.MaxTokens}) cortaria o JSON");
    }

    [Fact]
    public async Task Reinforce_OutsideAFailure_ChangesNothing()
    {
        await using var motor = await StartMotorAsync(Reply("""{ "veredito": "reforcar", "motivo": "insistir", "fala": null, "ajuste": null, "plano": null, "licao": null }"""));
        await using var engine = NewEngine(motor.AddressText);
        var run = await StartHeldPlanAsync();

        var outcome = await engine.ReflectNowAsync(run, ct: Ct);

        Assert.Equal(ReflectionVerdicts.Reinforce, outcome!.Verdict.Verdict);
        Assert.Empty(run.Revisions);
        Assert.Empty(_spoken);
    }

    [Fact]
    public async Task Adjust_ChangesTheStepArgs_AndSpeaks()
    {
        await using var motor = await StartMotorAsync(Reply("""
            { "veredito": "ajustar", "motivo": "o ferro está mais fundo", "fala": "Vou cavar mais fundo.",
              "ajuste": { "passo": "p2", "args": { "profundidade": 12 } }, "plano": null, "licao": null }
            """));
        await using var engine = NewEngine(motor.AddressText);
        var run = await StartHeldPlanAsync();

        var outcome = await engine.ReflectNowAsync(run, ct: Ct);

        Assert.Equal(ReflectionVerdicts.Adjust, outcome!.Verdict.Verdict);
        Assert.True(outcome.Record.Applied);
        var revision = Assert.Single(run.Revisions);
        Assert.Equal(PlanRevisionKinds.Adjust, revision.Verdict);
        Assert.Equal("p2", revision.StepId);
        Assert.Equal("Vou cavar mais fundo.", revision.Said);
        Assert.True(run.Plan.Steps.Single(s => s.Id == "p2").Args.ContainsKey("profundidade"));
        Assert.True(run.Plan.Steps.Single(s => s.Id == "p2").Args.ContainsKey("bloco"));   // juntados aos atuais
        await AssertSpokenAsync("Vou cavar mais fundo.", ReflectionVerdicts.Adjust);
    }

    [Fact]
    public async Task Replan_SameGoal_RevisesTheRemainingSteps()
    {
        await using var motor = await StartMotorAsync(Reply("""
            { "veredito": "replanejar", "motivo": "o atalho do mod é mais rápido", "fala": "Vou pelo atalho.", "ajuste": null,
              "plano": { "objetivo": "conseguir 3 ferros", "passos": [
                { "id": "q1", "habilidade": "obter", "args": { "item": "iron_ingot", "quantidade": 3 }, "descricao": "Obter ferro", "pular_se": [], "pronto_quando": [] } ] },
              "licao": null }
            """));
        await using var engine = NewEngine(motor.AddressText);
        var run = await StartHeldPlanAsync();

        var outcome = await engine.ReflectNowAsync(run, ct: Ct);

        Assert.Equal(ReflectionVerdicts.Replan, outcome!.Verdict.Verdict);
        var revision = Assert.Single(run.Revisions, r => r.Verdict == PlanRevisionKinds.Replan);
        Assert.Equal("Vou pelo atalho.", revision.Said);
        Assert.Equal(PlanOrigins.Reflection, run.Plan.Origin);
        Assert.Equal(Goal, run.Plan.Goal);   // o objetivo não muda
        Assert.Contains(run.Plan.Steps, s => s is { Id: "q1", Skill: "obter" });
        Assert.Equal(PlanStatus.Succeeded, await run.Completion.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        await AssertSpokenAsync("Vou pelo atalho.", ReflectionVerdicts.Replan);
    }

    [Fact]
    public async Task GiveUp_CancelsThePlan_AndSpeaks()
    {
        await using var motor = await StartMotorAsync(Reply("""{ "veredito": "desistir", "motivo": "não há ferro aqui", "fala": "Não achei ferro, desisto.", "ajuste": null, "plano": null, "licao": null }"""));
        await using var engine = NewEngine(motor.AddressText);
        var run = await StartHeldPlanAsync();

        var outcome = await engine.ReflectNowAsync(run, ct: Ct);

        Assert.Equal(ReflectionVerdicts.GiveUp, outcome!.Verdict.Verdict);
        Assert.Equal(PlanStatus.Cancelled, await run.Completion.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.Contains("desistiu", run.EndReason, StringComparison.Ordinal);
        await AssertSpokenAsync("Não achei ferro, desisto.", ReflectionVerdicts.GiveUp);
    }

    [Fact]
    public async Task Ask_PutsThePlanInWaitingAnswer_AndTheQuestionGoesThroughTheEvent()
    {
        await using var motor = await StartMotorAsync(Reply("""{ "veredito": "perguntar", "motivo": "está escurecendo", "fala": "Posso voltar amanhã?", "ajuste": null, "plano": null, "licao": null }"""));
        await using var engine = NewEngine(motor.AddressText);
        var questions = new ConcurrentQueue<string>();
        _plans.Changed += e =>
        {
            if (e.Kind == PlanEventKind.WaitingAnswer)
            {
                questions.Enqueue(e.Detail ?? string.Empty);
            }
        };
        var run = await StartHeldPlanAsync();

        var outcome = await engine.ReflectNowAsync(run, ct: Ct);

        Assert.Equal(ReflectionVerdicts.Ask, outcome!.Verdict.Verdict);
        Assert.Equal(PlanStatus.WaitingAnswer, run.Status);
        Assert.Equal("Posso voltar amanhã?", run.Question);
        Assert.Equal("Posso voltar amanhã?", Assert.Single(questions));
        await Task.Delay(100, Ct);
        Assert.Empty(_spoken);   // a pergunta não passa pelo OnReflectionSaidAsync (nada de falar duas vezes)
        Assert.True(run.Answer(false));
        Assert.Equal(PlanStatus.Running, run.Status);
    }

    // ------------------------------------------------------------------ validação

    [Fact]
    public async Task Validation_UnknownSkill_BecomesContinue()
    {
        await using var motor = await StartMotorAsync(Reply("""
            { "veredito": "replanejar", "motivo": "voando é mais rápido", "fala": "Vou voando.", "ajuste": null,
              "plano": { "objetivo": "Conseguir 3 de ferro", "passos": [
                { "id": "v1", "habilidade": "voar", "args": {}, "descricao": "Voar", "pular_se": [], "pronto_quando": [] } ] },
              "licao": null }
            """));
        await using var engine = NewEngine(motor.AddressText);
        var run = await StartHeldPlanAsync();

        var outcome = await engine.ReflectNowAsync(run, ct: Ct);

        Assert.Equal(ReflectionVerdicts.Continue, outcome!.Verdict.Verdict);
        Assert.Equal(ReflectionVerdicts.Replan, outcome.Verdict.Original);
        Assert.Contains("voar", outcome.Verdict.Note, StringComparison.Ordinal);
        Assert.False(outcome.Record.Valid);
        Assert.Empty(run.Revisions);
        Assert.Empty(_spoken);
        Assert.Equal(PlanStatus.Running, run.Status);
    }

    [Fact]
    public async Task Validation_ReplanWithAnotherGoal_BecomesAsk_WithTheProposal()
    {
        await using var motor = await StartMotorAsync(Reply("""
            { "veredito": "replanejar", "motivo": "melhor fazer um abrigo", "fala": null, "ajuste": null,
              "plano": { "objetivo": "Construir um abrigo", "passos": [
                { "id": "a1", "habilidade": "obter", "args": { "item": "dirt" }, "descricao": "Obter terra", "pular_se": [], "pronto_quando": [] } ] },
              "licao": null }
            """));
        await using var engine = NewEngine(motor.AddressText);
        var run = await StartHeldPlanAsync();

        var outcome = await engine.ReflectNowAsync(run, ct: Ct);

        Assert.Equal(ReflectionVerdicts.Ask, outcome!.Verdict.Verdict);
        Assert.Equal(ReflectionVerdicts.Replan, outcome.Verdict.Original);
        Assert.Equal(PlanStatus.WaitingAnswer, run.Status);
        Assert.Contains("Construir um abrigo", run.Question, StringComparison.Ordinal);
        var ask = Assert.Single(run.Revisions, r => r.Verdict == PlanRevisionKinds.Ask);
        Assert.Equal("Construir um abrigo", ask.Plan?.Goal);
        Assert.Equal(Goal, run.Plan.Goal);   // nada mudou sem o "sim"
        var record = Assert.Single(ReflectionLog.Read(_dir));
        Assert.Equal("perguntar", record.Verdict);
        Assert.Equal("replanejar", record.Original);
    }

    [Fact]
    public async Task Validation_AdjustAClosedStep_OrBadJson_BecomesContinue()
    {
        var replies = new Queue<string>(
        [
            """{ "veredito": "ajustar", "motivo": "x", "fala": "y", "ajuste": { "passo": "nao-existe", "args": {} }, "plano": null, "licao": null }""",
            "isto não é json",
        ]);
        await using var motor = await StartMotorAsync(_ => new FakeReply(replies.Count > 0 ? replies.Dequeue() : "{}"));
        await using var engine = NewEngine(motor.AddressText);
        var run = await StartHeldPlanAsync();

        var first = await engine.ReflectNowAsync(run, ct: Ct);
        var second = await engine.ReflectNowAsync(run, ct: Ct);

        Assert.Equal(ReflectionVerdicts.Continue, first!.Verdict.Verdict);
        Assert.False(first.Record.Valid);
        Assert.Equal(ReflectionVerdicts.Continue, second!.Verdict.Verdict);
        Assert.False(second.Record.Valid);
        Assert.Empty(run.Revisions);
    }

    [Theory]
    [InlineData("Conseguir 3 de ferro", "conseguir 3 ferros", true)]
    [InlineData("Conseguir 3 de ferro", "Conseguir três de ferro", false)]
    [InlineData("Conseguir 3 de ferro", "Conseguir 5 de ferro", false)]
    [InlineData("Fazer 8 tochas", "fazer 8 tochas", true)]
    [InlineData("Fazer 8 tochas", "Construir um abrigo", false)]
    [InlineData("Fazer 8 tochas", null, true)]
    public void SameGoal_IgnoresCasePluralAndStopWords(string current, string? proposed, bool same) =>
        Assert.Equal(same, ReflectionPrompt.SameGoal(current, proposed));

    // ------------------------------------------------------------------ lições

    [Fact]
    public async Task Lesson_GoesToTheGlobalMemory_AndIntoTheNextRequest()
    {
        await using var motor = await StartMotorAsync(Reply("""{ "veredito": "seguir", "motivo": "ok", "fala": null, "ajuste": null, "plano": null, "licao": "Para ferro, primeiro garantir uma picareta de pedra." }"""));
        await using var engine = NewEngine(motor.AddressText, new ReflectionOptions { MinInterval = TimeSpan.Zero, Character = "Parceiro" });
        var run = await StartHeldPlanAsync();

        var outcome = await engine.ReflectNowAsync(run, ct: Ct);
        await engine.ReflectNowAsync(run, ct: Ct);

        Assert.Equal("Para ferro, primeiro garantir uma picareta de pedra.", outcome!.Record.Lesson);
        var memory = _memory.Get("Parceiro", MemoryStore.GlobalWorld);
        var lesson = Assert.Single(memory.Snapshot().Episodes, e => e.Kind == ReflectionLessons.Kind);   // a mesma de novo não repete
        Assert.Equal(ReflectionLessons.Importance, lesson.Importance);
        Assert.Equal(ReflectionLessons.Source, lesson.Source);
        Assert.Equal("Lições: Para ferro, primeiro garantir uma picareta de pedra", ReflectionLessons.Describe(memory));
        Assert.Contains("[Lições]", motor.Requests[^1].Text, StringComparison.Ordinal);
        Assert.Contains("picareta de pedra", motor.Requests[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Lessons_KeepAtMost30_TheOldestLeave()
    {
        var memory = _memory.Get("Parceiro", MemoryStore.GlobalWorld);
        for (var i = 1; i <= 35; i++)
        {
            ReflectionLessons.Add(memory, $"lição número {i}");
        }

        var lessons = ReflectionLessons.List(memory);
        Assert.Equal(ReflectionLessons.Max, lessons.Count);
        Assert.Equal("lição número 35", lessons[0]);
        Assert.DoesNotContain("lição número 5", lessons);
        Assert.Contains("lição número 6", lessons);
        Assert.Null(ReflectionLessons.Add(memory, "   "));
    }

    // ------------------------------------------------------------------ falha, gatilhos, sem IA

    [Fact]
    public async Task FailedStep_OldMode_TheDecisionGoesBackToTheRunner()
    {
        await using var motor = await StartMotorAsync(Reply("""
            { "veredito": "replanejar", "motivo": "minerar falhou; o mod tem atalho", "fala": "Vou pegar pelo atalho.", "ajuste": null,
              "plano": { "objetivo": "Conseguir 3 de ferro", "passos": [
                { "id": "q1", "habilidade": "obter", "args": { "item": "iron_ingot" }, "descricao": "Obter ferro", "pular_se": [], "pronto_quando": [] } ] },
              "licao": "Sem ferro por perto, use o atalho do mod." }
            """));

        // ThinkWhileActing = false: o runner espera a decisão parado e aplica (o modo antigo).
        await using var engine = NewEngine(motor.AddressText, new ReflectionOptions { MinInterval = TimeSpan.Zero, AfterFight = false, ThinkWhileActing = false });
        _controller.Reflector = engine;
        _mineFailures = 1;

        var run = _plans.Start(Agent, new Plan("", Goal, [Step("p1", "minerar", ("bloco", "iron_ore"))], PlanOrigins.Ai));

        Assert.Equal(PlanStatus.Succeeded, await run.Completion.WaitAsync(TimeSpan.FromSeconds(15), Ct));
        Assert.Contains(run.Revisions, r => r.Verdict == PlanRevisionKinds.Replan && r.Said == "Vou pegar pelo atalho.");
        Assert.Contains(run.History, h => h is { StepId: "q1", Status: PlanStepStatus.Succeeded });
        var record = Assert.Single(ReflectionLog.Read(_dir));
        Assert.Equal(ReflectionTriggers.Failed, record.Trigger);
        Assert.Equal("replanejar", record.Verdict);
        Assert.Contains("sem ferro por perto", motor.Requests[0].Text, StringComparison.Ordinal);
        await AssertSpokenAsync("Vou pegar pelo atalho.", ReflectionVerdicts.Replan);
    }

    [Fact]
    public async Task FailedStep_ThinkWhileActing_RetriesWhileThinking_AndSwitches()
    {
        var digs = 0;
        var retrying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _plans.RegisterSkill("cavar", "cava atrás de ferro", async (_, _, ct) =>
        {
            if (Interlocked.Increment(ref digs) == 1)
            {
                return SkillResult.Fail("sem ferro por perto");
            }

            retrying.TrySetResult(); // a tentativa provisória, enquanto a IA pensa
            await Task.Delay(Timeout.Infinite, ct);
            return SkillResult.Ok();
        });

        // A IA só responde depois que ele já voltou a cavar: prova que o runner não ficou parado esperando.
        await using var motor = await StartMotorAsync(_ =>
        {
            retrying.Task.Wait(TimeSpan.FromSeconds(10));
            return new FakeReply("""
                { "veredito": "replanejar", "motivo": "cavar falhou; o mod tem atalho", "fala": "Vou pegar pelo atalho.", "ajuste": null,
                  "plano": { "objetivo": "Conseguir 3 de ferro", "passos": [
                    { "id": "q1", "habilidade": "obter", "args": { "item": "iron_ingot" }, "descricao": "Obter ferro", "pular_se": [], "pronto_quando": [] } ] },
                  "licao": null }
                """);
        });
        await using var engine = NewEngine(motor.AddressText);
        Assert.True(engine.ThinkWhileActing); // o padrão
        _controller.Reflector = engine;

        var run = _plans.Start(Agent, new Plan("", Goal, [Step("p1", "cavar", ("bloco", "iron_ore"))], PlanOrigins.Ai));

        Assert.Equal(PlanStatus.Succeeded, await run.Completion.WaitAsync(TimeSpan.FromSeconds(15), Ct));
        Assert.True(retrying.Task.IsCompleted);
        Assert.Equal(
            new[] { ("p1", PlanStepStatus.Failed), ("p1", PlanStepStatus.Cancelled), ("q1", PlanStepStatus.Succeeded) },
            run.History.Select(h => (h.StepId, h.Status)));
        Assert.Contains(run.Revisions, r => r.Verdict == PlanRevisionKinds.Replan && r.Said == "Vou pegar pelo atalho.");
        Assert.Contains("tentando esse passo de novo", motor.Requests[0].Text, StringComparison.Ordinal);

        // A fala e o registro saem quando o runner aplica.
        Assert.True(await TestUtil.PollAsync(() => ReflectionLog.Read(_dir).Count > 0, TimeSpan.FromSeconds(5), Ct));
        var record = Assert.Single(ReflectionLog.Read(_dir));
        Assert.Equal(ReflectionTriggers.Failed, record.Trigger);
        Assert.True(record.Applied);
        Assert.Null(record.Error);
        await AssertSpokenAsync("Vou pegar pelo atalho.", ReflectionVerdicts.Replan);
    }

    [Fact]
    public async Task Timed_StaleDecision_IsDiscarded_WithoutSpeech()
    {
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _plans.RegisterSkill("segurar", "espera o teste", async (_, _, ct) =>
        {
            holding.TrySetResult();
            await release.Task.WaitAsync(ct);
            return SkillResult.Ok();
        });

        // Enquanto a IA pensa (sobre p1), o plano anda para p2; a decisão chega velha.
        await using var motor = await StartMotorAsync(_ =>
        {
            _hold.TrySetResult();
            holding.Task.Wait(TimeSpan.FromSeconds(10));
            return new FakeReply("""
                { "veredito": "replanejar", "motivo": "o atalho do mod é mais rápido", "fala": "Vou pelo atalho.", "ajuste": null,
                  "plano": { "objetivo": "Conseguir 3 de ferro", "passos": [
                    { "id": "q1", "habilidade": "obter", "args": { "item": "iron_ingot" }, "descricao": "Obter ferro", "pular_se": [], "pronto_quando": [] } ] },
                  "licao": null }
                """);
        });
        await using var engine = NewEngine(motor.AddressText);
        var run = _plans.Start(
            Agent,
            new Plan("", Goal, [Step("p1", "esperar"), Step("p2", "segurar")], PlanOrigins.Ai),
            new PlanStartOptions(Order: "traz 3 ferros", OrderFrom: "Steve"));
        Assert.True(await TestUtil.PollAsync(() => run.CurrentStep?.Id == "p1", TimeSpan.FromSeconds(5), Ct));

        var outcome = await engine.ReflectNowAsync(run, ct: Ct);

        Assert.Equal(ReflectionVerdicts.Replan, outcome!.Verdict.Verdict);
        Assert.False(outcome.Record.Applied);
        Assert.Contains("passou daquele passo", outcome.Record.Error, StringComparison.Ordinal);
        Assert.Empty(run.Revisions);
        Assert.Equal(new[] { "p1", "p2" }, run.Plan.Steps.Select(s => s.Id));
        Assert.Equal("p2", run.CurrentStep?.Id);   // nada foi interrompido
        await Task.Delay(100, Ct);
        Assert.Empty(_spoken);   // decisão descartada não é dita
        release.TrySetResult();
        Assert.Equal(PlanStatus.Succeeded, await run.Completion.WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    [Fact]
    public async Task AfterOrder_ReflectsOnce_ByItself()
    {
        await using var motor = await StartMotorAsync(Reply("""{ "veredito": "seguir", "motivo": "começou", "fala": null, "ajuste": null, "plano": null, "licao": null }"""));
        await using var engine = NewEngine(
            motor.AddressText,
            new ReflectionOptions { AfterOrder = TimeSpan.FromMilliseconds(200), LongTaskEvery = TimeSpan.Zero, StallAfter = TimeSpan.FromMinutes(5), AfterFight = false, MinInterval = TimeSpan.Zero });
        engine.Start();

        var run = await StartHeldPlanAsync();

        Assert.True(await TestUtil.PollAsync(() => ReflectionLog.Read(_dir).Count > 0, TimeSpan.FromSeconds(10), Ct), string.Join("\n", _log.Messages));
        await Task.Delay(500, Ct);
        var record = Assert.Single(ReflectionLog.Read(_dir));
        Assert.Equal(ReflectionTriggers.AfterOrder, record.Trigger);
        Assert.Equal(run.RunId, record.RunId);
    }

    // ------------------------------------------------------------------ a conversa vem antes (YieldToConversation)

    [Fact]
    public async Task Conversation_CancelsTheReflectionInFlight_InTheMotorToo_AndRedoesItAfter()
    {
        await using var motor = await StartMotorAsync(Reply("""{ "veredito": "seguir", "motivo": "indo bem", "fala": null, "ajuste": null, "plano": null, "licao": null }"""));
        motor.ReplyDelay = TimeSpan.FromSeconds(30); // a reflexão fica "pensando" no motor
        await using var engine = NewEngine(motor.AddressText);
        var run = await StartHeldPlanAsync();

        var reflecting = engine.ReflectNowAsync(run, ct: Ct);
        Assert.True(await TestUtil.PollAsync(() => motor.Requests.Count == 1, TimeSpan.FromSeconds(10), Ct), "a reflexão não chegou ao motor");

        // O chat acordou o cérebro: a reflexão larga o motor (o Cancelar chega a ele) e espera a conversa terminar.
        engine.Conversation(true);
        Assert.True(await TestUtil.PollAsync(() => motor.CancelCount >= 1, TimeSpan.FromSeconds(10), Ct), "o cancelamento não chegou ao motor");
        motor.ReplyDelay = TimeSpan.Zero;
        await Task.Delay(300, Ct);
        Assert.False(reflecting.IsCompleted);
        Assert.Single(motor.Requests); // nada de pedir de novo no meio da conversa

        // Fim do ciclo do chat: a reflexão é refeita (e só a refeita vai para o registro).
        engine.Conversation(false);
        var outcome = await reflecting.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.NotNull(outcome);
        Assert.Equal(ReflectionVerdicts.Continue, outcome.Verdict.Verdict);
        Assert.Equal(2, motor.Requests.Count);
        Assert.Single(ReflectionLog.Read(_dir));
    }

    [Fact]
    public async Task Conversation_HoldsTheTimedTriggers_UntilItEnds()
    {
        await using var motor = await StartMotorAsync(Reply("""{ "veredito": "seguir", "motivo": "começou", "fala": null, "ajuste": null, "plano": null, "licao": null }"""));
        await using var engine = NewEngine(
            motor.AddressText,
            new ReflectionOptions { AfterOrder = TimeSpan.FromMilliseconds(200), LongTaskEvery = TimeSpan.Zero, StallAfter = TimeSpan.FromMinutes(5), AfterFight = false, MinInterval = TimeSpan.Zero });
        engine.Conversation(true); // o dono está conversando com o cérebro
        engine.Start();
        var run = await StartHeldPlanAsync();

        await Task.Delay(800, Ct);
        Assert.Empty(motor.Requests); // o "ordem" venceu, mas a conversa vem antes

        engine.Conversation(false);
        Assert.True(await TestUtil.PollAsync(() => ReflectionLog.Read(_dir).Count > 0, TimeSpan.FromSeconds(10), Ct), string.Join("\n", _log.Messages));
        var record = Assert.Single(ReflectionLog.Read(_dir));
        Assert.Equal(ReflectionTriggers.AfterOrder, record.Trigger);
        Assert.Equal(run.RunId, record.RunId);
    }

    [Fact]
    public async Task YieldToConversation_False_TheReflectionKeepsTheMotor()
    {
        await using var motor = await StartMotorAsync(Reply("""{ "veredito": "seguir", "motivo": "indo bem", "fala": null, "ajuste": null, "plano": null, "licao": null }"""));
        motor.ReplyDelay = TimeSpan.FromMilliseconds(600);
        await using var engine = NewEngine(motor.AddressText, new ReflectionOptions { MinInterval = TimeSpan.Zero, AfterFight = false, YieldToConversation = false });
        var run = await StartHeldPlanAsync();

        var reflecting = engine.ReflectNowAsync(run, ct: Ct);
        Assert.True(await TestUtil.PollAsync(() => motor.Requests.Count == 1, TimeSpan.FromSeconds(10), Ct));
        engine.Conversation(true);

        Assert.NotNull(await reflecting.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.Equal(0, motor.CancelCount);
        Assert.Single(motor.Requests);
    }

    [Fact]
    public async Task PlanWithoutReflect_IsLeftAlone()
    {
        await using var motor = await StartMotorAsync(Reply("""{ "veredito": "desistir", "motivo": "x", "fala": "y", "ajuste": null, "plano": null, "licao": null }"""));
        await using var engine = NewEngine(motor.AddressText);
        var run = _plans.Start(Agent, HeldPlan(), new PlanStartOptions(Order: "traz 3 ferros", Reflect: false));
        Assert.True(await TestUtil.PollAsync(() => run.CurrentStep?.Id == "p1", TimeSpan.FromSeconds(5), Ct));

        Assert.Null(await engine.ReflectNowAsync(run, ct: Ct));
        Assert.Null(await engine.OnFailedAsync(run, new PlanStepRecord(0, "p1", "esperar", "x", PlanStepStatus.Failed, DateTimeOffset.UtcNow, TimeSpan.Zero, "falhou"), Ct));
        Assert.Empty(motor.Requests);
        Assert.Equal(PlanStatus.Running, run.Status);
    }

    [Fact]
    public async Task NoAi_MotorClosed_DoesNotReflect()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "o endereço de teste é um named pipe.");
        await using var engine = NewEngine("pipe://mb-tests-sem-motor-" + Guid.NewGuid().ToString("N"));
        _controller.Reflector = engine;
        var run = await StartHeldPlanAsync();

        Assert.Null(await engine.ReflectNowAsync(run, ct: Ct));
        Assert.Null(await engine.OnFailedAsync(run, new PlanStepRecord(0, "p1", "esperar", "x", PlanStepStatus.Failed, DateTimeOffset.UtcNow, TimeSpan.Zero, "falhou"), Ct));
        Assert.Empty(ReflectionLog.Read(_dir));
        Assert.Empty(run.Revisions);
        Assert.Equal(PlanStatus.Running, run.Status);
    }

    [Fact]
    public async Task NoAi_ModelLoading_DoesNotReflect()
    {
        await using var motor = await StartMotorAsync(
            Reply("""{ "veredito": "desistir", "motivo": "x", "fala": "y", "ajuste": null, "plano": null, "licao": null }"""),
            [new FakeModel("gemma-4-E2B-it", IsDefault: true, State: "Carregando")]);
        await using var engine = NewEngine(motor.AddressText);
        var run = await StartHeldPlanAsync();

        Assert.Null(await engine.ReflectNowAsync(run, ct: Ct));
        Assert.Empty(motor.Requests);
        Assert.Empty(ReflectionLog.Read(_dir));
        Assert.Equal(PlanStatus.Running, run.Status);
    }

    // ------------------------------------------------------------------ ajudantes

    private ReflectionEngine NewEngine(string motorAddress, ReflectionOptions? options = null)
    {
        var session = ReflectionTestSessions.Create();
        var settings = new AiSettings
        {
            Address = motorAddress,
            Profiles = new Dictionary<string, AiProfile>(StringComparer.Ordinal) { [AiSettings.DefaultProfileName] = new AiProfile { MaxTokens = 160 } },
        };
        var env = new AiEnvironment(session.Client, session, settings);
        return new ReflectionEngine(
            options ?? new ReflectionOptions { MinInterval = TimeSpan.Zero, AfterFight = false },
            new ReflectionHost
            {
                Plans = _plans,
                Controller = _controller,
                Ai = () => env,
                Log = _log,
                Brain = "parceiro",
                SystemPrompt = () => "Você é o parceiro do jogador.",
                Describe = () => "mochila: vazia; dia",
                SayAsync = (speech, _) =>
                {
                    _spoken.Enqueue(speech);
                    return Task.CompletedTask;
                },
                Memory = name => _memory.Get(name, MemoryStore.GlobalWorld),
                StateDirectory = _dir,
                Tick = TimeSpan.FromMilliseconds(50),
            });
    }

    /// <summary>Um plano com pedido cujo 1º passo fica rodando até o fim do teste.</summary>
    private async Task<PlanRun> StartHeldPlanAsync()
    {
        var run = _plans.Start(Agent, HeldPlan(), new PlanStartOptions(Order: "traz 3 ferros", OrderFrom: "Steve", Said: "Já vou!"));
        Assert.True(await TestUtil.PollAsync(() => run.CurrentStep?.Id == "p1", TimeSpan.FromSeconds(5), Ct), "o passo p1 não começou");
        return run;
    }

    private static Plan HeldPlan() => new(
        string.Empty,
        Goal,
        [Step("p1", "esperar"), Step("p2", "minerar", ("bloco", "iron_ore"))],
        PlanOrigins.Ai);

    private static PlanStep Step(string id, string skill, params (string Key, object? Value)[] args) =>
        new(id, skill, args.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal), $"{skill} ({id})");

    private async Task AssertSpokenAsync(string text, string verdict)
    {
        Assert.True(await TestUtil.PollAsync(() => !_spoken.IsEmpty, TimeSpan.FromSeconds(5), Ct), "nada foi dito");
        var speech = Assert.Single(_spoken);
        Assert.Equal(text, speech.Text);
        Assert.Equal(verdict, speech.Verdict);
        Assert.Equal(Agent, speech.Agent);
    }

    private static Func<FakeGenerateRequest, FakeReply> Reply(string json) => _ => new FakeReply(json);

    private static async Task<FakeMotor> StartMotorAsync(Func<FakeGenerateRequest, FakeReply> responder, IReadOnlyList<FakeModel>? models = null)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "o FakeMotor usa named pipe (Kestrel no Windows).");
        return await FakeMotor.StartAsync(new FakeMotorOptions { Responder = responder, Models = models });
    }
}
