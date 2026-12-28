using System.Collections.Concurrent;
using ModBridge.Ai;
using ModBridge.Memory;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Ambiente sem bridge para os testes dos planos (as habilidades falsas não falam com o jogo).</summary>
internal sealed class PlanTestEnvironment : IScriptEnvironment
{
    public ModBridgeClient Client => throw new NotSupportedException("sem bridge nos testes dos planos");

    public GameSession Session => throw new NotSupportedException("sem sessão nos testes dos planos");

    public AiEnvironment Ai => throw new NotSupportedException("sem IA nos testes dos planos");

    public CharacterMemory GetCharacterMemory(string name, bool global) => throw new NotSupportedException("sem memória nos testes dos planos");
}

/// <summary>Ajudantes dos testes dos planos: tempos curtos, contexto com o controlador, passos e planos.</summary>
internal static class PlanTestKit
{
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    /// <summary>Tempos curtos (o "parado" em 200 ms).</summary>
    public static PlanRunnerOptions Fast { get; } = new()
    {
        DefaultStepTimeout = TimeSpan.FromSeconds(10),
        StallAfter = TimeSpan.FromMilliseconds(200),
        CheckInterval = TimeSpan.FromMilliseconds(20),
        AbandonGrace = TimeSpan.FromMilliseconds(500),
        ReplaceWait = TimeSpan.FromSeconds(2),
        ReflectorTimeout = TimeSpan.FromSeconds(5),
    };

    public static (PlanController Controller, ScriptContext Ctx, IPlans Plans) NewPlans(
        IScriptLog log,
        PlanHistoryStore? history = null,
        PlanRecipeFolder? recipes = null,
        PlanRunnerOptions? options = null)
    {
        var controller = new PlanController(log.ForCategory("planos"), history, recipes, options ?? Fast);
        var ctx = new ScriptContext(
            new PlanTestEnvironment(),
            "teste",
            string.Empty,
            1,
            new ScriptState(),
            log,
            CancellationToken.None,
            null,
            plans: controller);
        return (controller, ctx, ctx.Plans);
    }

    public static PlanStep Step(
        string id,
        string skill,
        IReadOnlyList<string>? skipIf = null,
        IReadOnlyList<string>? doneWhen = null,
        TimeSpan? timeout = null,
        IReadOnlyList<PlanStep>? alternatives = null,
        IReadOnlyDictionary<string, object?>? args = null) =>
        new(id, skill, args ?? new Dictionary<string, object?>(), $"passo {id}", skipIf, doneWhen, timeout, alternatives);

    public static Plan NewPlan(params PlanStep[] steps) => new("teste#1", "Testar", steps, PlanOrigins.Ai);

    public static Task<SkillResult> Ok(ISkillContext s, ActionArgs a, CancellationToken ct) => Task.FromResult(SkillResult.Ok());

    public static async Task<SkillResult> Forever(ISkillContext s, ActionArgs a, CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        return SkillResult.Ok();
    }
}

/// <summary>
/// Runner dos planos (NIVEL-4-E-PLANOS §9.1) com habilidades e condições falsas: pular, sucesso, falha com alternativa,
/// prazo, parado, revisão, ajuste, cancelar, pergunta (WaitingAnswer) e o ponto do nível 4.
/// </summary>
[Collection(TimedCollection.Name)]
public sealed class PlanRunnerTests
{
    private readonly CapturingLog _log = new("planos", echo: false);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SkipIf_AllTrue_SkipsTheStep()
    {
        var (_, _, plans) = PlanTestKit.NewPlans(_log);
        var calls = 0;
        plans.RegisterCondition("tem", (_, arg) => arg == "picareta");
        plans.RegisterSkill("fabricar", "faz um item", (s, a, ct) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(SkillResult.Ok());
        });

        var run = plans.Start("parceiro", PlanTestKit.NewPlan(
            PlanTestKit.Step("picareta", "fabricar", skipIf: ["tem:picareta"]),
            PlanTestKit.Step("mesa", "fabricar", skipIf: ["tem:picareta", "tem:mesa"])));

        Assert.Equal(PlanStatus.Succeeded, await Finish(run));
        Assert.Equal(1, calls);
        Assert.Equal(new[] { PlanStepStatus.Skipped, PlanStepStatus.Succeeded }, run.History.Select(h => h.Status));
        Assert.Contains("pular_se", run.History[0].Reason);
        Assert.Equal(2, run.CurrentIndex);
        Assert.Null(plans.Active("parceiro"));
    }

    [Fact]
    public async Task Success_WithDoneWhen_AndEvents()
    {
        var (_, _, plans) = PlanTestKit.NewPlans(_log);
        var events = new ConcurrentQueue<PlanEvent>();
        plans.Changed += e => events.Enqueue(e);
        plans.RegisterCondition("tem", (_, arg) => arg == "raw_iron>=3");
        plans.RegisterSkill("minerar", "minera", (s, a, ct) =>
            Task.FromResult(SkillResult.Ok("minerou", new Dictionary<string, object?> { ["obtidos"] = 3 })));

        var run = plans.Start("parceiro", PlanTestKit.NewPlan(PlanTestKit.Step("ferro", "minerar", doneWhen: ["tem:raw_iron>=3"])));

        Assert.Equal(PlanStatus.Succeeded, await Finish(run));
        var record = Assert.Single(run.History);
        Assert.Equal(PlanStepStatus.Succeeded, record.Status);
        Assert.Equal(3, record.Data?["obtidos"]);
        Assert.Equal(PlanEventKind.Started, events.First().Kind);
        Assert.Equal(PlanEventKind.Finished, events.Last().Kind);
        Assert.Contains(events, e => e.Kind == PlanEventKind.StepStarted && e.Step?.Id == "ferro");
        Assert.Contains(events, e => e.Kind == PlanEventKind.StepSucceeded && e.Record?.StepId == "ferro");
    }

    [Fact]
    public async Task DoneWhen_DecidesOverTheSkillResult()
    {
        var (_, _, plans) = PlanTestKit.NewPlans(_log);
        plans.RegisterCondition("tem", (_, arg) => arg == "ferro");
        plans.RegisterSkill("ok", "sempre dá certo", PlanTestKit.Ok);
        plans.RegisterSkill("falha", "sempre falha", (s, a, ct) => Task.FromResult(SkillResult.Fail("deu ruim")));

        var notDone = plans.Start("a", PlanTestKit.NewPlan(PlanTestKit.Step("x", "ok", doneWhen: ["tem:ouro"])));
        Assert.Equal(PlanStatus.Failed, await Finish(notDone));
        Assert.Contains("pronto_quando não confere: tem:ouro", notDone.EndReason);

        var alreadyDone = plans.Start("b", PlanTestKit.NewPlan(PlanTestKit.Step("y", "falha", doneWhen: ["tem:ferro"])));
        Assert.Equal(PlanStatus.Succeeded, await Finish(alreadyDone));
        Assert.Contains("pronto_quando já confere", alreadyDone.History[0].Reason);
    }

    [Fact]
    public async Task Failure_TriesTheAlternatives_InOrder()
    {
        var (_, _, plans) = PlanTestKit.NewPlans(_log);
        var executed = new ConcurrentQueue<string>();
        plans.RegisterSkill("fabricar", "faz", (s, a, ct) =>
        {
            executed.Enqueue(s.Step.Id);
            return Task.FromResult(SkillResult.Fail("sem mesa"));
        });
        plans.RegisterSkill("obter", "obtém pelo mod", (s, a, ct) =>
        {
            executed.Enqueue(s.Step.Id);
            return Task.FromResult(SkillResult.Ok());
        });

        var run = plans.Start("parceiro", PlanTestKit.NewPlan(PlanTestKit.Step(
            "picareta",
            "fabricar",
            alternatives: [PlanTestKit.Step("picareta_b", "fabricar"), PlanTestKit.Step("picareta_mod", "obter")])));

        Assert.Equal(PlanStatus.Succeeded, await Finish(run));
        Assert.Equal(new[] { "picareta", "picareta_b", "picareta_mod" }, executed);
        var record = Assert.Single(run.History);
        Assert.Equal(PlanStepStatus.Succeeded, record.Status);
        Assert.Equal("picareta_mod", record.Alternative);
    }

    [Fact]
    public async Task AllAlternativesFail_WithoutReflector_PlanFails()
    {
        var (_, _, plans) = PlanTestKit.NewPlans(_log);
        plans.RegisterSkill("fabricar", "faz", (s, a, ct) => Task.FromResult(SkillResult.Fail("sem mesa")));

        var run = plans.Start("parceiro", PlanTestKit.NewPlan(
            PlanTestKit.Step("picareta", "fabricar", alternatives: [PlanTestKit.Step("outra", "fabricar"), PlanTestKit.Step("nada", "nao_existe")]),
            PlanTestKit.Step("depois", "fabricar")));

        Assert.Equal(PlanStatus.Failed, await Finish(run));
        Assert.Contains("sem mesa", run.EndReason);
        Assert.Contains("alternativa 'outra'", run.EndReason);
        Assert.Contains("habilidade desconhecida: 'nao_existe'", run.EndReason);
        Assert.Single(run.History);
        Assert.Equal(0, run.CurrentIndex);
    }

    [Fact]
    public async Task Timeout_CancelsTheSkill_AndFails()
    {
        var (_, _, plans) = PlanTestKit.NewPlans(_log);
        var sawCancel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        plans.RegisterSkill("minerar", "minera", async (s, a, ct) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                sawCancel.TrySetResult();
                throw;
            }

            return SkillResult.Ok();
        });

        var run = plans.Start("parceiro", PlanTestKit.NewPlan(PlanTestKit.Step("ferro", "minerar", timeout: TimeSpan.FromMilliseconds(200))));

        Assert.Equal(PlanStatus.Failed, await Finish(run));
        await sawCancel.Task.WaitAsync(PlanTestKit.Wait, Ct);
        Assert.Contains("prazo esgotado", run.EndReason);
        Assert.Equal(PlanStepStatus.Failed, Assert.Single(run.History).Status);
    }

    [Fact]
    public async Task Stalled_WithoutReport_ButNotWhileReporting()
    {
        // "Parado" em 1,5 s (não nos 200 ms do Fast): com a máquina carregada, o intervalo de 60 ms entre avisos estica.
        var (_, _, plans) = PlanTestKit.NewPlans(_log, options: PlanTestKit.Fast with { StallAfter = TimeSpan.FromMilliseconds(1500) });
        var events = new ConcurrentQueue<PlanEvent>();
        plans.Changed += e => events.Enqueue(e);
        plans.RegisterSkill("esperar", "espera calado", async (s, a, ct) =>
        {
            await Task.Delay(2500, ct);
            return SkillResult.Ok();
        });
        plans.RegisterSkill("andar", "anda avisando", async (s, a, ct) =>
        {
            for (var i = 0; i < 6; i++)
            {
                s.Report($"andando {i}", i / 6.0);
                await Task.Delay(400, ct); // 2,4 s no total: mais que o limite, mas avisando
            }

            return SkillResult.Ok();
        });

        var run = plans.Start("jogador", PlanTestKit.NewPlan(PlanTestKit.Step("calado", "esperar"), PlanTestKit.Step("avisando", "andar")));

        Assert.Equal(PlanStatus.Succeeded, await Finish(run));
        Assert.Equal("jogador", run.Agent);
        var stalled = events.Where(e => e.Kind == PlanEventKind.Stalled).ToList();
        Assert.Single(stalled); // o "parado" não cancela, e só avisa uma vez sem andamento
        Assert.Equal("calado", stalled[0].Step?.Id);
        Assert.Contains(events, e => e.Kind == PlanEventKind.StepProgress && e.Step?.Id == "avisando" && e.Progress is > 0);
        Assert.Equal("andando 5", run.History[1].Detail);
        Assert.Equal(5 / 6.0, run.History[1].Progress!.Value, 6);
    }

    [Fact]
    public async Task Revise_InterruptsTheRunningStep_AndKeepsWhatWasDone()
    {
        var (_, _, plans) = PlanTestKit.NewPlans(_log);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executed = new ConcurrentQueue<string>();
        plans.RegisterSkill("longo", "demora", async (s, a, ct) =>
        {
            executed.Enqueue(s.Step.Id);
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return SkillResult.Ok();
        });
        plans.RegisterSkill("rapido", "na hora", (s, a, ct) =>
        {
            executed.Enqueue(s.Step.Id);
            return Task.FromResult(SkillResult.Ok());
        });

        var run = plans.Start("parceiro", PlanTestKit.NewPlan(
            PlanTestKit.Step("a", "rapido"),
            PlanTestKit.Step("b", "longo"),
            PlanTestKit.Step("c", "rapido")));
        await started.Task.WaitAsync(PlanTestKit.Wait, Ct);

        run.Revise(new Plan(string.Empty, string.Empty, [PlanTestKit.Step("a", "rapido"), PlanTestKit.Step("d", "rapido")], string.Empty), "achou outro caminho", "Vou por outro caminho.");

        Assert.Equal(PlanStatus.Succeeded, await Finish(run));
        Assert.Equal(new[] { "a", "b", "a_2", "d" }, executed);
        Assert.Equal(new[] { "a", "a_2", "d" }, run.Plan.Steps.Select(s => s.Id));
        Assert.Equal("Testar", run.Plan.Goal); // replanejar não muda o objetivo
        Assert.Equal(PlanOrigins.Reflection, run.Plan.Origin);
        var revision = Assert.Single(run.Revisions);
        Assert.Equal(PlanRevisionKinds.Replan, revision.Verdict);
        Assert.Equal("Vou por outro caminho.", revision.Said);
        var interrupted = run.History.Single(h => h.StepId == "b");
        Assert.Equal(PlanStepStatus.Cancelled, interrupted.Status);
        Assert.Contains("interrompido", interrupted.Reason);
    }

    [Fact]
    public async Task Adjust_FromTheReflector_RerunsTheStepWithNewArgs()
    {
        var (controller, _, plans) = PlanTestKit.NewPlans(_log);
        plans.RegisterSkill("minerar", "minera N", (s, a, ct) =>
            Task.FromResult(a.Get("quantidade", 0) > 2 ? SkillResult.Fail("não cabe tudo") : SkillResult.Ok()));
        var reflector = new FakeReflector((_, failed) => new ReflectionDecision(
            ReflectionVerdicts.Adjust,
            "pedir menos",
            "Vou pegar só 1.",
            AdjustArgs: new Dictionary<string, object?> { ["Quantidade"] = 1 }));
        controller.Reflector = reflector;

        var run = plans.Start("parceiro", PlanTestKit.NewPlan(
            PlanTestKit.Step("ferro", "minerar", args: new Dictionary<string, object?> { ["quantidade"] = 3, ["item"] = "iron_ore" })));

        Assert.Equal(PlanStatus.Succeeded, await Finish(run));
        Assert.Equal(1, reflector.Calls);
        Assert.Equal(1, run.Plan.Steps[0].Args["quantidade"]); // mesmo nome sem diferenciar maiúsculas = troca
        Assert.Equal("iron_ore", run.Plan.Steps[0].Args["item"]);
        Assert.Equal(new[] { PlanStepStatus.Failed, PlanStepStatus.Succeeded }, run.History.Select(h => h.Status));
        Assert.Equal(PlanRevisionKinds.Adjust, Assert.Single(run.Revisions).Verdict);
    }

    [Fact]
    public async Task Reflector_GiveUp_And_Limit()
    {
        var (controller, _, plans) = PlanTestKit.NewPlans(_log);
        plans.RegisterSkill("falha", "sempre falha", (s, a, ct) => Task.FromResult(SkillResult.Fail("deu ruim")));

        controller.Reflector = new FakeReflector((_, _) => new ReflectionDecision(ReflectionVerdicts.GiveUp, "não tem como"));
        var gaveUp = plans.Start("a", PlanTestKit.NewPlan(PlanTestKit.Step("x", "falha")));
        Assert.Equal(PlanStatus.Failed, await Finish(gaveUp));
        Assert.Equal("desistiu: não tem como", gaveUp.EndReason);
        Assert.Equal(PlanRevisionKinds.GiveUp, Assert.Single(gaveUp.Revisions).Verdict);

        // "reforcar" sem fim: o runner chama o nível 4 no máximo 3 vezes pelo mesmo passo.
        var insist = new FakeReflector((_, _) => new ReflectionDecision(ReflectionVerdicts.Reinforce, "tenta de novo"));
        controller.Reflector = insist;
        var run = plans.Start("b", PlanTestKit.NewPlan(PlanTestKit.Step("y", "falha")));
        Assert.Equal(PlanStatus.Failed, await Finish(run));
        Assert.Equal(PlanTestKit.Fast.MaxReflectionsPerStep, insist.Calls);
        Assert.Equal(PlanTestKit.Fast.MaxReflectionsPerStep + 1, run.History.Count);

        // Reflect = false: o nível 4 não é chamado.
        var ignored = new FakeReflector((_, _) => new ReflectionDecision(ReflectionVerdicts.Reinforce, "tenta de novo"));
        controller.Reflector = ignored;
        var noReflect = plans.Start("c", PlanTestKit.NewPlan(PlanTestKit.Step("z", "falha")), new PlanStartOptions(Reflect: false));
        Assert.Equal(PlanStatus.Failed, await Finish(noReflect));
        Assert.Equal(0, ignored.Calls);
    }

    [Fact]
    public async Task Ask_WaitingAnswer_Yes_AppliesTheProposal()
    {
        var (controller, _, plans) = PlanTestKit.NewPlans(_log);
        var attempts = 0;
        plans.RegisterSkill("minerar", "minera", (s, a, ct) =>
            Task.FromResult(Interlocked.Increment(ref attempts) == 1 ? SkillResult.Fail("sem ferro aqui") : SkillResult.Ok()));
        plans.RegisterSkill("procurar", "procura", PlanTestKit.Ok);
        controller.Reflector = new FakeReflector((_, _) => new ReflectionDecision(
            ReflectionVerdicts.Ask,
            "trocar de caverna",
            "Não achei ferro aqui. Posso procurar em outra caverna?",
            Plan: new Plan(string.Empty, string.Empty, [PlanTestKit.Step("procurar", "procurar"), PlanTestKit.Step("minerar_de_novo", "minerar")], PlanOrigins.Reflection)));

        var run = plans.Start(
            "parceiro",
            PlanTestKit.NewPlan(PlanTestKit.Step("minerar", "minerar")),
            new PlanStartOptions(Order: "pega ferro pra mim", OrderFrom: "Steve", Said: "Deixa comigo!"));

        Assert.True(await TestUtil.PollAsync(() => run.Status == PlanStatus.WaitingAnswer, PlanTestKit.Wait, Ct));
        Assert.Equal("Não achei ferro aqui. Posso procurar em outra caverna?", run.Question);
        Assert.Equal("pega ferro pra mim", run.Order);
        Assert.Equal("Steve", run.OrderFrom);
        Assert.True(run.Answer(true));
        Assert.False(run.Answer(true)); // nada mais pendente

        Assert.Equal(PlanStatus.Succeeded, await Finish(run));
        Assert.Equal(new[] { "procurar", "minerar_de_novo" }, run.Plan.Steps.Select(s => s.Id));
        Assert.Equal(
            new[] { PlanRevisionKinds.Ask, PlanRevisionKinds.Answer, PlanRevisionKinds.Replan },
            run.Revisions.Select(r => r.Verdict));
        Assert.Null(run.Question);
    }

    [Fact]
    public async Task Ask_WaitingAnswer_No_Fails()
    {
        var (controller, _, plans) = PlanTestKit.NewPlans(_log);
        plans.RegisterSkill("falha", "sempre falha", (s, a, ct) => Task.FromResult(SkillResult.Fail("deu ruim")));
        controller.Reflector = new FakeReflector((_, _) => new ReflectionDecision(ReflectionVerdicts.Ask, "mudar o objetivo", "Posso fazer outra coisa?"));

        var run = plans.Start("parceiro", PlanTestKit.NewPlan(PlanTestKit.Step("x", "falha")));
        Assert.True(await TestUtil.PollAsync(() => run.Status == PlanStatus.WaitingAnswer, PlanTestKit.Wait, Ct));
        Assert.True(run.Answer(false));

        Assert.Equal(PlanStatus.Failed, await Finish(run));
        Assert.Contains("a resposta foi não", run.EndReason);
    }

    [Fact]
    public async Task Ask_FromOutside_WaitsBeforeTheNextStep()
    {
        var (_, _, plans) = PlanTestKit.NewPlans(_log);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executed = new ConcurrentQueue<string>();
        plans.RegisterSkill("segura", "espera o teste", async (s, a, ct) =>
        {
            executed.Enqueue(s.Step.Id);
            await release.Task.WaitAsync(ct);
            return SkillResult.Ok();
        });
        plans.RegisterSkill("rapido", "na hora", (s, a, ct) =>
        {
            executed.Enqueue(s.Step.Id);
            return Task.FromResult(SkillResult.Ok());
        });

        var run = plans.Start("parceiro", PlanTestKit.NewPlan(PlanTestKit.Step("a", "segura"), PlanTestKit.Step("b", "rapido")));
        Assert.True(await TestUtil.PollAsync(() => executed.Contains("a"), PlanTestKit.Wait, Ct));
        Assert.True(run.Ask("Quer que eu pare de minerar?", "o dono está longe"));
        Assert.False(run.Ask("outra?", "duas ao mesmo tempo"));
        Assert.Equal(PlanStatus.WaitingAnswer, run.Status);

        release.TrySetResult();
        await Task.Delay(150, Ct);
        Assert.DoesNotContain("b", executed); // o próximo passo espera a resposta

        Assert.True(run.Answer(false)); // não, numa pergunta de fora = segue como estava
        Assert.Equal(PlanStatus.Succeeded, await Finish(run));
        Assert.Equal(new[] { "a", "b" }, executed);
    }

    [Fact]
    public async Task Cancel_StopsTheStep()
    {
        var (_, _, plans) = PlanTestKit.NewPlans(_log);
        var token = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        plans.RegisterSkill("longo", "demora", async (s, a, ct) =>
        {
            token.TrySetResult(ct);
            await Task.Delay(Timeout.Infinite, ct);
            return SkillResult.Ok();
        });

        var run = plans.Start("parceiro", PlanTestKit.NewPlan(PlanTestKit.Step("a", "longo"), PlanTestKit.Step("b", "longo")));
        var stepToken = await token.Task.WaitAsync(PlanTestKit.Wait, Ct);
        Assert.Same(run, plans.Active("parceiro"));
        Assert.Same(run, Assert.Single(plans.ActiveRuns));

        run.Cancel("o dono mandou parar");

        Assert.Equal(PlanStatus.Cancelled, await Finish(run));
        Assert.True(stepToken.IsCancellationRequested);
        Assert.Equal("o dono mandou parar", run.EndReason);
        Assert.Null(plans.Active("parceiro"));
        Assert.Equal(PlanStepStatus.Cancelled, Assert.Single(run.History).Status);
    }

    [Fact]
    public async Task NewPlan_ForTheSameAgent_CancelsTheOld()
    {
        var (_, _, plans) = PlanTestKit.NewPlans(_log);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        plans.RegisterSkill("longo", "demora", async (s, a, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return SkillResult.Ok();
        });
        plans.RegisterSkill("rapido", "na hora", PlanTestKit.Ok);

        var first = plans.Start("Parceiro", PlanTestKit.NewPlan(PlanTestKit.Step("a", "longo")));
        await started.Task.WaitAsync(PlanTestKit.Wait, Ct);
        var other = plans.Start("jogador", PlanTestKit.NewPlan(PlanTestKit.Step("x", "rapido")));
        var second = plans.Start("parceiro", PlanTestKit.NewPlan(PlanTestKit.Step("b", "rapido")));

        Assert.Equal(PlanStatus.Cancelled, await Finish(first));
        Assert.Equal(PlanStatus.Succeeded, await Finish(second));
        Assert.Equal(PlanStatus.Succeeded, await Finish(other));
        Assert.Contains("substituído", first.EndReason);
    }

    [Fact]
    public async Task Conditions_UnknownIsFalse_NegationAndArgs()
    {
        var (controller, _, plans) = PlanTestKit.NewPlans(_log);
        var args = new ConcurrentQueue<string?>();
        plans.RegisterCondition("vida", (_, arg) =>
        {
            args.Enqueue(arg);
            return true;
        });
        plans.RegisterCondition("noite", (_, _) => false);
        plans.RegisterCondition("quebra", (_, _) => throw new InvalidOperationException("sem sessão"));

        Assert.True(controller.Evaluate("vida>=50"));
        Assert.True(controller.Evaluate("vida: >=50 "));
        Assert.True(controller.Evaluate("!noite"));
        Assert.False(controller.Evaluate("noite"));
        Assert.False(controller.Evaluate("nao_registrada:abc"));
        Assert.False(controller.Evaluate("!nao_registrada"));
        Assert.False(controller.Evaluate("quebra"));
        Assert.True(controller.Evaluate("  "));
        Assert.Equal(new[] { ">=50", ">=50" }, args);
        Assert.Throws<ArgumentException>(() => plans.RegisterCondition("tem:x", (_, _) => true));

        plans.RegisterSkill("ok", "ok", PlanTestKit.Ok);
        var run = plans.Start("parceiro", PlanTestKit.NewPlan(PlanTestKit.Step("a", "ok", skipIf: ["desconhecida"])));
        Assert.Equal(PlanStatus.Succeeded, await Finish(run));
        Assert.Equal(PlanStepStatus.Succeeded, run.History[0].Status); // desconhecida = falsa: não pulou
        Assert.True(_log.Contains("condição desconhecida: 'desconhecida'"));
    }

    [Fact]
    public async Task Normalize_IdsAndDefaults_AndEmptyPlan()
    {
        var (_, _, plans) = PlanTestKit.NewPlans(_log);
        plans.RegisterSkill("ok", "ok", PlanTestKit.Ok);
        var run = plans.Start("parceiro", new Plan(
            string.Empty,
            string.Empty,
            [
                new PlanStep("a", "ok", null!, string.Empty),
                new PlanStep("a", "ok", new Dictionary<string, object?>(), "segundo", Timeout: TimeSpan.Zero),
                new PlanStep(string.Empty, "OK", new Dictionary<string, object?>(), "terceiro"),
            ],
            string.Empty));

        Assert.Equal(PlanStatus.Succeeded, await Finish(run));
        Assert.Equal(new[] { "a", "a_2", "passo3" }, run.Plan.Steps.Select(s => s.Id));
        Assert.Equal("ok", run.Plan.Steps[0].Description);
        Assert.Null(run.Plan.Steps[1].Timeout);
        Assert.Equal(PlanOrigins.Ai, run.Plan.Origin);
        Assert.StartsWith("plano#", run.Plan.Id, StringComparison.Ordinal);
        Assert.Equal(new[] { "ok" }, plans.Skills.Select(s => s.Name));

        var empty = plans.Start("vazio", new Plan("v", "Nada", [], PlanOrigins.Ai));
        Assert.Equal(PlanStatus.Failed, await Finish(empty));
        Assert.Equal("plano sem passos", empty.EndReason);
    }

    [Fact]
    public async Task SkillErrors_AndUnknownSkill_AreFailures()
    {
        var (_, _, plans) = PlanTestKit.NewPlans(_log);
        plans.RegisterSkill("explode", "lança", (s, a, ct) => throw new InvalidOperationException("bug da habilidade"));

        var run = plans.Start("parceiro", PlanTestKit.NewPlan(PlanTestKit.Step("a", "explode")));
        Assert.Equal(PlanStatus.Failed, await Finish(run));
        Assert.Contains("erro: bug da habilidade", run.EndReason);
        Assert.NotEmpty(_log.Errors); // vira erro de script (ctx.ReportError)

        var unknown = plans.Start("outro", PlanTestKit.NewPlan(PlanTestKit.Step("b", "nao_existe")));
        Assert.Equal(PlanStatus.Failed, await Finish(unknown));
        Assert.Contains("habilidade desconhecida", unknown.EndReason);
    }

    [Fact]
    public async Task StandaloneContext_HasPlans_CancelledWhenTheScriptStops()
    {
        using var stop = new CancellationTokenSource();
        var ctx = new ScriptContext(new PlanTestEnvironment(), "avulso", string.Empty, 1, new ScriptState(), _log, stop.Token, null);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ctx.Plans.RegisterSkill("longo", "demora", async (s, a, ct) =>
        {
            Assert.Same(ctx, s.Ctx);
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return SkillResult.Ok();
        });

        var run = ctx.Plans.Start("parceiro", PlanTestKit.NewPlan(PlanTestKit.Step("a", "longo")));
        await started.Task.WaitAsync(PlanTestKit.Wait, Ct);
        Assert.Same(ctx.PlansController, ctx.PlansController);
        stop.Cancel();

        Assert.Equal(PlanStatus.Cancelled, await Finish(run));
        Assert.Equal("o script parou", run.EndReason);
    }

    [Fact]
    public async Task Close_CancelsRuns_AndRefusesNewOnes()
    {
        var (controller, _, plans) = PlanTestKit.NewPlans(_log);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        plans.RegisterSkill("longo", "demora", async (s, a, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return SkillResult.Ok();
        });

        var run = plans.Start("parceiro", PlanTestKit.NewPlan(PlanTestKit.Step("a", "longo")));
        await started.Task.WaitAsync(PlanTestKit.Wait, Ct);
        await controller.CloseAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PlanStatus.Cancelled, run.Status);
        Assert.Contains("recarregado", run.EndReason);
        Assert.Empty(plans.Skills);
        Assert.Throws<InvalidOperationException>(() => plans.Start("parceiro", PlanTestKit.NewPlan(PlanTestKit.Step("b", "longo"))));
    }

    // ------------------------------------------------------------------ pensar enquanto age (o nível 4 não para o passo)

    [Fact]
    public async Task ThinkWhileActing_FailedStep_KeepsActing_AndADifferentDecisionSwitches()
    {
        var (controller, _, plans) = PlanTestKit.NewPlans(_log);
        var attempts = 0;
        var retrying = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        plans.RegisterSkill("minerar", "minera", async (s, a, ct) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                return SkillResult.Fail("sem ferro por perto");
            }

            retrying.TrySetResult(ct); // a tentativa provisória, com o nível 4 ainda pensando
            await Task.Delay(Timeout.Infinite, ct);
            return SkillResult.Ok();
        });
        plans.RegisterSkill("obter", "atalho do mod", PlanTestKit.Ok);
        var reflector = new SlowReflector();
        controller.Reflector = reflector;

        var run = plans.Start("jogador", PlanTestKit.NewPlan(PlanTestKit.Step("ferro", "minerar")));

        // Não espera a IA: o passo que falhou roda de novo na hora.
        var retryToken = await retrying.Task.WaitAsync(PlanTestKit.Wait, Ct);
        Assert.Equal(1, reflector.Calls);
        Assert.Equal(PlanStatus.Running, run.Status);
        Assert.Equal("ferro", run.CurrentStep?.Id);

        // A decisão chega e muda o caminho: a tentativa provisória é interrompida e o plano segue pelo novo.
        reflector.Decide(new ReflectionDecision(
            ReflectionVerdicts.Replan,
            "usar o atalho",
            "Vou pelo atalho.",
            Plan: new Plan(string.Empty, string.Empty, [PlanTestKit.Step("atalho", "obter")], PlanOrigins.Reflection)));

        Assert.Equal(PlanStatus.Succeeded, await Finish(run));
        Assert.True(retryToken.IsCancellationRequested);
        Assert.Equal(new[] { PlanStepStatus.Failed, PlanStepStatus.Cancelled, PlanStepStatus.Succeeded }, run.History.Select(h => h.Status));
        Assert.Contains("interrompido", run.History[1].Reason);
        Assert.Equal("atalho", run.History[2].StepId);
        var revision = Assert.Single(run.Revisions);
        Assert.Equal(PlanRevisionKinds.Replan, revision.Verdict);
        Assert.Equal("Vou pelo atalho.", revision.Said);
        Assert.Equal((true, (string?)null), await reflector.SettledAsync());
    }

    [Theory]
    [InlineData(ReflectionVerdicts.Reinforce)]
    [InlineData(ReflectionVerdicts.Adjust)]
    public async Task ThinkWhileActing_SameDecision_DoesNotInterrupt(string verdict)
    {
        var (controller, _, plans) = PlanTestKit.NewPlans(_log);
        var attempts = 0;
        var retrying = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        plans.RegisterSkill("minerar", "minera", async (s, a, ct) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                return SkillResult.Fail("sem ferro por perto");
            }

            retrying.TrySetResult(ct);
            await release.Task.WaitAsync(ct);
            return SkillResult.Ok();
        });
        var reflector = new SlowReflector();
        controller.Reflector = reflector;

        var run = plans.Start("jogador", PlanTestKit.NewPlan(
            PlanTestKit.Step("ferro", "minerar", args: new Dictionary<string, object?> { ["quantidade"] = 3 })));
        var retryToken = await retrying.Task.WaitAsync(PlanTestKit.Wait, Ct);

        // "reforçar" = tentar de novo, e ele já está tentando; um "ajustar" com os mesmos argumentos também não muda nada.
        reflector.Decide(verdict == ReflectionVerdicts.Reinforce
            ? new ReflectionDecision(ReflectionVerdicts.Reinforce, "insistir")
            : new ReflectionDecision(ReflectionVerdicts.Adjust, "três mesmo", AdjustArgs: new Dictionary<string, object?> { ["Quantidade"] = 3 }));

        Assert.Equal((true, (string?)null), await reflector.SettledAsync());
        Assert.False(retryToken.IsCancellationRequested);
        Assert.Equal(verdict, Assert.Single(run.Revisions).Verdict);
        Assert.Equal(PlanStatus.Running, run.Status);

        release.TrySetResult();
        Assert.Equal(PlanStatus.Succeeded, await Finish(run));
        Assert.Equal(2, attempts);
        Assert.Equal(new[] { PlanStepStatus.Failed, PlanStepStatus.Succeeded }, run.History.Select(h => h.Status));
        Assert.Equal(3, run.Plan.Steps[0].Args["quantidade"]);
    }

    [Fact]
    public async Task ThinkWhileActing_StaleDecision_IsDiscarded()
    {
        var (controller, _, plans) = PlanTestKit.NewPlans(_log);
        var cuts = 0;
        var holding = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        plans.RegisterSkill("cortar", "corta uma árvore", (s, a, ct) =>
            Task.FromResult(Interlocked.Increment(ref cuts) == 1 ? SkillResult.Fail("sem árvore por perto") : SkillResult.Ok()));
        plans.RegisterSkill("segurar", "espera o teste", async (s, a, ct) =>
        {
            holding.TrySetResult(ct);
            await release.Task.WaitAsync(ct);
            return SkillResult.Ok();
        });
        var reflector = new SlowReflector();
        controller.Reflector = reflector;

        var run = plans.Start("jogador", PlanTestKit.NewPlan(PlanTestKit.Step("a", "cortar"), PlanTestKit.Step("b", "segurar")));

        // A tentativa provisória de "a" deu certo antes de a IA responder: o plano já está em "b".
        var holdToken = await holding.Task.WaitAsync(PlanTestKit.Wait, Ct);
        Assert.Equal(1, run.CurrentIndex);

        // A decisão sobre "a" chega velha: descartada — "b" não é interrompido e o plano não muda.
        reflector.Decide(new ReflectionDecision(
            ReflectionVerdicts.Replan,
            "outro caminho",
            "Vou por outro caminho.",
            Plan: new Plan(string.Empty, string.Empty, [PlanTestKit.Step("c", "cortar")], PlanOrigins.Reflection)));

        var (applied, error) = await reflector.SettledAsync();
        Assert.False(applied);
        Assert.Contains("passou daquele passo", error);
        Assert.False(holdToken.IsCancellationRequested);
        Assert.Empty(run.Revisions);
        Assert.Equal(new[] { "a", "b" }, run.Plan.Steps.Select(s => s.Id));
        Assert.True(_log.Contains("descartada"));

        release.TrySetResult();
        Assert.Equal(PlanStatus.Succeeded, await Finish(run));
        Assert.Equal(2, cuts);
    }

    [Fact]
    public async Task ThinkWhileActing_FailsAgainBeforeTheDecision_PlanFailsWithoutWaiting()
    {
        var (controller, _, plans) = PlanTestKit.NewPlans(_log);
        plans.RegisterSkill("falha", "sempre falha", (s, a, ct) => Task.FromResult(SkillResult.Fail("deu ruim")));
        var reflector = new SlowReflector();
        controller.Reflector = reflector;

        var run = plans.Start("jogador", PlanTestKit.NewPlan(PlanTestKit.Step("x", "falha")));

        // A nova tentativa também falhou com a IA ainda pensando: o plano falha (o padrão sem IA), sem esperar.
        Assert.Equal(PlanStatus.Failed, await Finish(run));
        Assert.Equal(1, reflector.Calls);
        Assert.Equal(2, run.History.Count);
        Assert.Contains("deu ruim", run.EndReason);

        // A decisão que chega depois não mexe em nada.
        reflector.Decide(new ReflectionDecision(ReflectionVerdicts.Reinforce, "insistir"));
        var (applied, error) = await reflector.SettledAsync();
        Assert.False(applied);
        Assert.Contains("terminou", error);
        Assert.Empty(run.Revisions);
    }

    [Fact]
    public async Task ThinkWhileActing_GiveUp_StopsTheRetry_AndFails()
    {
        var (controller, _, plans) = PlanTestKit.NewPlans(_log);
        var attempts = 0;
        var retrying = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        plans.RegisterSkill("minerar", "minera", async (s, a, ct) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                return SkillResult.Fail("sem ferro por perto");
            }

            retrying.TrySetResult(ct);
            await Task.Delay(Timeout.Infinite, ct);
            return SkillResult.Ok();
        });
        var reflector = new SlowReflector();
        controller.Reflector = reflector;

        var run = plans.Start("jogador", PlanTestKit.NewPlan(PlanTestKit.Step("ferro", "minerar"), PlanTestKit.Step("depois", "minerar")));
        var retryToken = await retrying.Task.WaitAsync(PlanTestKit.Wait, Ct);
        reflector.Decide(new ReflectionDecision(ReflectionVerdicts.GiveUp, "não há ferro aqui", "Não tem ferro aqui."));

        Assert.Equal(PlanStatus.Failed, await Finish(run));
        Assert.Equal("desistiu: não há ferro aqui", run.EndReason);
        Assert.True(retryToken.IsCancellationRequested);
        Assert.Equal(PlanRevisionKinds.GiveUp, Assert.Single(run.Revisions).Verdict);
        Assert.Equal(0, run.CurrentIndex);
        Assert.Equal((true, (string?)null), await reflector.SettledAsync());
    }

    [Fact]
    public async Task OldMode_WaitsForTheDecision_WithoutActing()
    {
        var (controller, _, plans) = PlanTestKit.NewPlans(_log);
        var attempts = 0;
        plans.RegisterSkill("minerar", "minera", (s, a, ct) =>
            Task.FromResult(Interlocked.Increment(ref attempts) == 1 ? SkillResult.Fail("sem ferro por perto") : SkillResult.Ok()));
        var reflector = new SlowReflector(thinkWhileActing: false);
        controller.Reflector = reflector;

        var run = plans.Start("jogador", PlanTestKit.NewPlan(PlanTestKit.Step("ferro", "minerar")));

        // ThinkWhileActing = false: nada roda enquanto a IA pensa.
        Assert.True(await TestUtil.PollAsync(() => reflector.Calls == 1, PlanTestKit.Wait, Ct));
        await Task.Delay(200, Ct);
        Assert.Equal(1, attempts);
        Assert.Equal(PlanStatus.Running, run.Status);

        reflector.Decide(new ReflectionDecision(ReflectionVerdicts.Reinforce, "tenta de novo"));
        Assert.Equal(PlanStatus.Succeeded, await Finish(run));
        Assert.Equal(2, attempts);
        Assert.Equal(PlanRevisionKinds.Reinforce, Assert.Single(run.Revisions).Verdict);
    }

    private static async Task<PlanStatus> Finish(PlanRun run) => await run.Completion.WaitAsync(PlanTestKit.Wait, Ct);

    /// <summary>Nível 4 falso: decide na hora e conta as chamadas (pensando enquanto age, salvo <paramref name="thinkWhileActing"/>).</summary>
    private sealed class FakeReflector(Func<PlanRun, PlanStepRecord, ReflectionDecision?> decide, bool thinkWhileActing = true) : IPlanReflector
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public bool ThinkWhileActing => thinkWhileActing;

        public Task<ReflectionDecision?> OnFailedAsync(PlanRun run, PlanStepRecord failed, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(decide(run, failed));
        }
    }

    /// <summary>Nível 4 falso que pensa devagar: cada falha espera o teste chamar <see cref="Decide"/>.</summary>
    private sealed class SlowReflector(bool thinkWhileActing = true) : IPlanReflector
    {
        private readonly ConcurrentQueue<TaskCompletionSource<ReflectionDecision?>> _thinking = new();
        private readonly TaskCompletionSource<(bool Applied, string? Error)> _settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public bool ThinkWhileActing => thinkWhileActing;

        public Task<ReflectionDecision?> OnFailedAsync(PlanRun run, PlanStepRecord failed, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            var thinking = new TaskCompletionSource<ReflectionDecision?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _thinking.Enqueue(thinking);
            return thinking.Task;
        }

        /// <summary>A decisão da reflexão mais antiga ainda pensando (o runner avisa em <see cref="SettledAsync"/>).</summary>
        public void Decide(ReflectionDecision decision)
        {
            Assert.True(_thinking.TryDequeue(out var thinking), "nenhuma reflexão pensando");
            thinking.TrySetResult(decision with { Settle = (applied, error) => _settled.TrySetResult((applied, error)) });
        }

        /// <summary>O que o runner disse da primeira decisão: aplicada?, e por que não.</summary>
        public Task<(bool Applied, string? Error)> SettledAsync() => _settled.Task.WaitAsync(PlanTestKit.Wait, Ct);
    }
}
