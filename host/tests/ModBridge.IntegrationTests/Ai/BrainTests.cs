using System.Collections.Concurrent;
using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Cérebros (<c>[Brain]</c>, IA-CONTRACTS §4.1/§4.2) no <see cref="ProjectHost"/> contra o bridge com o mock e o
/// <see cref="FakeMotor"/> (motor-llm falso em named pipe; o endereço vai na seção <c>ai</c> do manifesto).
/// </summary>
[Collection(BridgeCollection.Name)]
public sealed class BrainTests
{
    private const string TextReply = "resposta-do-motor";
    private const string JsonReply = """{"acao":"pular","fala":"oi"}""";

    private readonly BridgeFixture _bridge;

    public BrainTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    private BridgeFixture Bridge
    {
        get
        {
            _bridge.SkipIfUnavailable();
            return _bridge;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Brain_IsDiscovered_AsComponentKindBrain()
    {
        var bridge = Bridge;
        await using var motor = await StartMotorAsync();
        var dir = NewProject("discovery", motor.AddressText);
        var log = new CapturingLog("brain-discovery", echo: false);
        try
        {
            TestUtil.WriteFile(dir, "Cerebros/Eco.cs", TextBrain("eco", "EveryMs = 0, WakeOn = [\"player.chat\", \"nao.existe\"], Profile = \"rapido\", Description = \"ecoa\""));
            TestUtil.WriteFile(dir, "Cerebros/SemAtributo.cs", """
                public sealed class SemAtributo : Brain
                {
                    protected override void Perceive(Perception p, BrainCycle cycle) { }
                    protected override Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct) => Task.CompletedTask;
                }
                """);

            await using var host = NewHost(bridge, dir, log);
            var build = await host.StartAsync(Ct);

            Assert.True(build.Success, Describe(build));
            var component = Assert.Single(build.Components, c => c.Kind == ProjectComponentKinds.Brain);
            Assert.Equal("eco", component.Name);
            Assert.Equal("Eco", component.TypeName);
            Assert.EndsWith("Eco.cs", component.File, StringComparison.OrdinalIgnoreCase);
            Assert.Null(component.EventType);
            Assert.DoesNotContain(build.Components, c => c.Name == "SemAtributo");
            Assert.Contains(build.Diagnostics, d => d.Id == "MB0006" && d.Message.Contains("SemAtributo", StringComparison.Ordinal));
            Assert.Contains(build.Diagnostics, d => d.Id == "MB0009" && d.Message.Contains("nao.existe", StringComparison.Ordinal));

            var info = Assert.Single(host.ListBrains());
            Assert.Equal("eco", info.Name);
            Assert.Equal("Eco", info.TypeName);
            Assert.Equal("rapido", info.Profile);
            Assert.Equal(0, info.EveryMs);
            Assert.Equal(new[] { "player.chat", "nao.existe" }, info.WakeOn.ToArray());
            Assert.Equal("ecoa", info.Description);
            Assert.True(info.Running);
            Assert.False(info.DryRun);

            // Nomes de cérebro repetidos = erro de carga (como ações); a versão anterior continua.
            TestUtil.WriteFile(dir, "Cerebros/Eco2.cs", TextBrain("eco", "EveryMs = 0", className: "Eco2"));
            var duplicate = await host.ReloadAsync(Ct);
            Assert.False(duplicate.Success);
            Assert.Contains(duplicate.Diagnostics, d => d.Id == "MB0005" && d.Severity == ScriptDiagnosticSeverity.Error);
            Assert.Equal(1, host.Version);
            Assert.Single(host.ListBrains());

            await host.StopAsync(Ct);
            Assert.Empty(host.ListBrains());
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task TimerCycles_CallTheMotor_AndAct()
    {
        var bridge = Bridge;
        await using var motor = await StartMotorAsync();
        var dir = NewProject("timer", motor.AddressText);
        var log = new CapturingLog("brain-timer", echo: false);
        var cycles = new ConcurrentQueue<BrainCycleInfo>();
        try
        {
            TestUtil.WriteFile(dir, "Cerebros/Eco.cs", TextBrain("eco", "EveryMs = 150, MaxCallsPerMinute = 0"));
            await using var host = NewHost(bridge, dir, log);
            host.BrainCycleCompleted += (_, c) => cycles.Enqueue(c);
            Assert.True((await host.StartAsync(Ct)).Success);

            Assert.True(
                await TestUtil.PollAsync(() => cycles.Count(c => c.Outcome == BrainOutcomes.Acted) >= 3, TimeSpan.FromSeconds(10), Ct),
                Summary(cycles, log));

            var all = cycles.ToArray();
            Assert.Equal(BrainTriggerKinds.Start, all[0].TriggerKind);
            Assert.Contains(all, c => c.TriggerKind == BrainTriggerKinds.Timer);
            Assert.All(all.Where(c => c.Outcome == BrainOutcomes.Acted), c =>
            {
                Assert.Equal("eco", c.Brain);
                Assert.Equal(TextReply, c.Decision);
            });
            Assert.True(log.Contains($"agiu:{TextReply}:start"), Summary(cycles, log));
            Assert.True(log.Contains($"agiu:{TextReply}:timer"), Summary(cycles, log));

            var requests = motor.Requests;
            Assert.True(requests.Count >= 3);
            var first = requests[0];
            Assert.Contains("system-do-eco", first.System, StringComparison.Ordinal);
            var text = string.Join("\n", first.Texts);
            Assert.Contains("prompt-do-eco", text, StringComparison.Ordinal);
            Assert.Contains("nota-do-eco", text, StringComparison.Ordinal);

            var brain = Assert.Single(host.ListBrains());
            Assert.True(brain.Cycles >= 3);
            Assert.Equal(TextReply, brain.LastDecision);
            Assert.NotNull(brain.LastCycleAt);

            await host.StopAsync(Ct);
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task WakeOnEvent_TriggersACycle()
    {
        var bridge = Bridge;
        await using var motor = await StartMotorAsync();
        var dir = NewProject("wakeon", motor.AddressText);
        var log = new CapturingLog("brain-wakeon", echo: false);
        var cycles = new ConcurrentQueue<BrainCycleInfo>();
        try
        {
            TestUtil.WriteFile(dir, "Cerebros/Ouvinte.cs", TextBrain("ouvinte", "EveryMs = 0, WakeOn = [\"player.*\"], MaxCallsPerMinute = 0", className: "Ouvinte"));
            await using var host = NewHost(bridge, dir, log);
            host.BrainCycleCompleted += (_, c) => cycles.Enqueue(c);
            Assert.True((await host.StartAsync(Ct)).Success);
            Assert.True(await TestUtil.PollAsync(() => cycles.Count >= 1, TimeSpan.FromSeconds(10), Ct), Summary(cycles, log));

            // Sem timer: nada acontece até o evento.
            await Task.Delay(400, Ct);
            Assert.Single(cycles);

            host.DispatchEvent(Chat(bridge.Session.Id, "olá cérebro"));
            Assert.True(
                await TestUtil.PollAsync(() => cycles.Any(c => c.TriggerKind == BrainTriggerKinds.Event), TimeSpan.FromSeconds(10), Ct),
                Summary(cycles, log));
            var byEvent = cycles.First(c => c.TriggerKind == BrainTriggerKinds.Event);
            Assert.Equal(EventTypes.PlayerChat, byEvent.EventType);
            Assert.Equal(BrainOutcomes.Acted, byEvent.Outcome);
            Assert.True(log.Contains($"agiu:{TextReply}:event"));

            // Evento de outro tipo não acorda.
            var before = cycles.Count;
            host.DispatchEvent(Spawned(bridge.Session.Id));
            await Task.Delay(400, Ct);
            Assert.Equal(before, cycles.Count);

            await host.StopAsync(Ct);
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task TriggersDuringACycle_ArePending_NotQueued()
    {
        var bridge = Bridge;
        await using var motor = await StartMotorAsync();
        motor.ReplyDelay = TimeSpan.FromMilliseconds(800);
        var dir = NewProject("pending", motor.AddressText);
        var log = new CapturingLog("brain-pending", echo: false);
        var cycles = new ConcurrentQueue<BrainCycleInfo>();
        try
        {
            TestUtil.WriteFile(dir, "Cerebros/Lento.cs", TextBrain("lento", "EveryMs = 0, MaxCallsPerMinute = 0", className: "Lento"));
            await using var host = NewHost(bridge, dir, log);
            host.BrainCycleCompleted += (_, c) => cycles.Enqueue(c);
            Assert.True((await host.StartAsync(Ct)).Success);

            // O ciclo de início está pensando: dez "acordar" viram um só pendente.
            Assert.True(await TestUtil.PollAsync(() => motor.Requests.Count >= 1, TimeSpan.FromSeconds(10), Ct), Summary(cycles, log));
            for (var i = 0; i < 10; i++)
            {
                host.ControlBrain("lento", BrainControlActions.Wake);
            }

            Assert.True(await TestUtil.PollAsync(() => cycles.Count >= 2, TimeSpan.FromSeconds(10), Ct), Summary(cycles, log));
            await Task.Delay(1500, Ct);

            Assert.Equal(2, motor.Requests.Count);
            var all = cycles.ToArray();
            Assert.Equal(2, all.Length);
            Assert.Equal(BrainTriggerKinds.Start, all[0].TriggerKind);
            Assert.Equal(BrainTriggerKinds.Manual, all[1].TriggerKind);
            Assert.All(all, c => Assert.Equal(BrainOutcomes.Acted, c.Outcome));

            await host.StopAsync(Ct);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task PendingEvent_IsNotReplacedByAManualWake()
    {
        // Visto no CI: chat seguido de Wake (ação acordar-lia) — o manual apagava o evento pendente e o ciclo rodava como
        // "manual" (o Fallback do exemplo só responde a evento). Precedência: evento > manual > timer.
        var bridge = Bridge;
        await using var motor = await StartMotorAsync();
        motor.ReplyDelay = TimeSpan.FromMilliseconds(900);
        var dir = NewProject("pending-precedence", motor.AddressText);
        var log = new CapturingLog("brain-precedence", echo: false);
        var cycles = new ConcurrentQueue<BrainCycleInfo>();
        try
        {
            TestUtil.WriteFile(dir, "Cerebros/Ouvinte.cs", TextBrain("ouvinte", "EveryMs = 0, WakeOn = [\"player.chat\"], MaxCallsPerMinute = 0", className: "Ouvinte"));
            await using var host = NewHost(bridge, dir, log);
            host.BrainCycleCompleted += (_, c) => cycles.Enqueue(c);
            Assert.True((await host.StartAsync(Ct)).Success);
            Assert.True(await TestUtil.PollAsync(() => cycles.Count >= 1, TimeSpan.FromSeconds(10), Ct), Summary(cycles, log));

            // um ciclo manual pensando (0,9 s); chega um chat (interrompe e fica pendente) e, logo depois, outro Wake
            host.ControlBrain("ouvinte", BrainControlActions.Wake);
            await Task.Delay(250, Ct);
            host.DispatchEvent(Chat(bridge.Session.Id, "chegou antes do acordar"));
            host.ControlBrain("ouvinte", BrainControlActions.Wake);

            Assert.True(
                await TestUtil.PollAsync(() => cycles.Any(c => c.TriggerKind == BrainTriggerKinds.Event && c.Outcome == BrainOutcomes.Acted), TimeSpan.FromSeconds(10), Ct),
                Summary(cycles, log));
            await host.StopAsync(Ct);
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task ShouldWake_False_IgnoresTheEvent_WithoutInterruptingTheThinking()
    {
        // Visto no jogo: WakeOn entity.damaged acordava com o dano de qualquer bicho e cancelava a votação.
        var bridge = Bridge;
        await using var motor = await StartMotorAsync();
        motor.ReplyDelay = TimeSpan.FromMilliseconds(1200);
        var dir = NewProject("shouldwake", motor.AddressText);
        var log = new CapturingLog("brain-shouldwake", echo: false);
        var cycles = new ConcurrentQueue<BrainCycleInfo>();
        try
        {
            TestUtil.WriteFile(dir, "Cerebros/Seletivo.cs", """
                [Brain("seletivo", EveryMs = 0, WakeOn = ["player.chat"], MaxCallsPerMinute = 0)]
                public sealed class Seletivo : Brain
                {
                    protected override void Perceive(Perception p, BrainCycle cycle) => p.Prompt("?");

                    // só a mensagem que pede atenção acorda o cérebro
                    protected override bool ShouldWake(ScriptContext ctx, GameEvent e) =>
                        e.Data.TryGetValue("message", out var m) && m.StringValue.Contains("atenção");

                    protected override Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
                    {
                        ctx.Log.Info("agiu:" + cycle.Trigger.Kind);
                        return Task.CompletedTask;
                    }
                }
                """);
            await using var host = NewHost(bridge, dir, log);
            host.BrainCycleCompleted += (_, c) => cycles.Enqueue(c);
            Assert.True((await host.StartAsync(Ct)).Success);

            // o ciclo de início está pensando (1,2 s): um chat que não passa no filtro não o interrompe
            await Task.Delay(300, Ct);
            host.DispatchEvent(Chat(bridge.Session.Id, "conversa à toa"));
            Assert.True(await TestUtil.PollAsync(() => cycles.Count >= 1, TimeSpan.FromSeconds(10), Ct), Summary(cycles, log));
            Assert.Equal(BrainOutcomes.Acted, cycles.First().Outcome);
            await Task.Delay(600, Ct);
            Assert.Single(cycles);

            host.DispatchEvent(Chat(bridge.Session.Id, "atenção, Seletivo"));
            Assert.True(await TestUtil.PollAsync(() => cycles.Any(c => c.TriggerKind == BrainTriggerKinds.Event), TimeSpan.FromSeconds(10), Ct), Summary(cycles, log));
            Assert.Equal(0, motor.CancelCount);

            await host.StopAsync(Ct);
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task WakeOnEvent_WhileThinking_CancelsTheCall_AndStartsANewCycle()
    {
        var bridge = Bridge;
        await using var motor = await StartMotorAsync();
        motor.ReplyDelay = TimeSpan.FromMilliseconds(2000);
        var dir = NewProject("preempt", motor.AddressText);
        var log = new CapturingLog("brain-preempt", echo: false);
        var cycles = new ConcurrentQueue<BrainCycleInfo>();
        try
        {
            TestUtil.WriteFile(dir, "Cerebros/Ouvinte.cs", TextBrain("ouvinte", "EveryMs = 0, WakeOn = [\"player.chat\"], MaxCallsPerMinute = 0", className: "Ouvinte"));
            await using var host = NewHost(bridge, dir, log);
            host.BrainCycleCompleted += (_, c) => cycles.Enqueue(c);
            Assert.True((await host.StartAsync(Ct)).Success);

            Assert.True(await TestUtil.PollAsync(() => motor.Requests.Count >= 1, TimeSpan.FromSeconds(10), Ct), Summary(cycles, log));
            host.DispatchEvent(Chat(bridge.Session.Id, "pare e me escute"));

            Assert.True(
                await TestUtil.PollAsync(() => cycles.Any(c => c.Outcome == BrainOutcomes.Cancelled), TimeSpan.FromSeconds(5), Ct),
                Summary(cycles, log));
            var cancelled = cycles.First(c => c.Outcome == BrainOutcomes.Cancelled);
            Assert.Equal(1, cancelled.Number);
            Assert.Equal(BrainTriggerKinds.Start, cancelled.TriggerKind);
            Assert.True(cancelled.ThinkTime < TimeSpan.FromMilliseconds(1900), $"a chamada deveria ter sido cancelada antes da resposta ({cancelled.ThinkTime})");
            Assert.True(await TestUtil.PollAsync(() => motor.CancelCount >= 1, TimeSpan.FromSeconds(5), Ct), "o motor não recebeu o cancelamento");

            Assert.True(
                await TestUtil.PollAsync(
                    () => cycles.Any(c => c.TriggerKind == BrainTriggerKinds.Event && c.Outcome == BrainOutcomes.Acted),
                    TimeSpan.FromSeconds(10),
                    Ct),
                Summary(cycles, log));
            Assert.Equal(2, motor.Requests.Count);

            await host.StopAsync(Ct);
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task MaxCallsPerMinute_LimitsTheAi_WithRateLimitedOutcome()
    {
        var bridge = Bridge;
        await using var motor = await StartMotorAsync();
        var dir = NewProject("rate", motor.AddressText);
        var log = new CapturingLog("brain-rate", echo: false);
        var cycles = new ConcurrentQueue<BrainCycleInfo>();
        try
        {
            TestUtil.WriteFile(dir, "Cerebros/Limitado.cs", TextBrain("limitado", "EveryMs = 100, MaxCallsPerMinute = 2", className: "Limitado"));
            await using var host = NewHost(bridge, dir, log);
            host.BrainCycleCompleted += (_, c) => cycles.Enqueue(c);
            Assert.True((await host.StartAsync(Ct)).Success);

            Assert.True(
                await TestUtil.PollAsync(() => cycles.Count(c => c.Outcome == BrainOutcomes.RateLimited) >= 3, TimeSpan.FromSeconds(10), Ct),
                Summary(cycles, log));
            await host.StopAsync(Ct);

            Assert.Equal(2, cycles.Count(c => c.Outcome == BrainOutcomes.Acted));
            Assert.Equal(2, motor.Requests.Count);
            Assert.All(cycles.Where(c => c.Outcome == BrainOutcomes.RateLimited), c => Assert.Null(c.Decision));
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task MotorAbsent_UsesFallback_OrDoesNotAct()
    {
        var bridge = Bridge;
        var missing = $"pipe://mb-motor-ausente-{Guid.NewGuid():N}";
        var dir = NewProject("absent", missing);
        var log = new CapturingLog("brain-absent", echo: false);
        var cycles = new ConcurrentQueue<BrainCycleInfo>();
        try
        {
            TestUtil.WriteFile(dir, "Cerebros/Tatico.cs", TypedBrain("tatico", "EveryMs = 150, MaxCallsPerMinute = 0", withFallback: true));
            TestUtil.WriteFile(dir, "Cerebros/Calado.cs", TextBrain("calado", "EveryMs = 150, MaxCallsPerMinute = 0", className: "Calado"));
            await using var host = NewHost(bridge, dir, log);
            host.BrainCycleCompleted += (_, c) => cycles.Enqueue(c);
            Assert.True((await host.StartAsync(Ct)).Success);

            Assert.True(
                await TestUtil.PollAsync(
                    () => cycles.Count(c => c is { Brain: "tatico", Outcome: BrainOutcomes.Fallback }) >= 3
                          && cycles.Count(c => c is { Brain: "calado", Outcome: BrainOutcomes.NoAction }) >= 3,
                    TimeSpan.FromSeconds(15),
                    Ct),
                Summary(cycles, log));
            await host.StopAsync(Ct);

            Assert.True(log.Contains("agiu:recuar:"), Summary(cycles, log));
            Assert.False(log.Contains("agiu:" + TextReply));
            var fallback = cycles.First(c => c is { Brain: "tatico", Outcome: BrainOutcomes.Fallback });
            Assert.NotNull(fallback.Error);
            Assert.Contains("recuar", fallback.Decision, StringComparison.Ordinal);

            // Aviso no máximo 1 vez por minuto (por cérebro).
            Assert.Equal(1, TestUtil.CountMessages(log, "cérebro 'tatico': a IA não respondeu"));
            Assert.Equal(1, TestUtil.CountMessages(log, "cérebro 'calado': a IA não respondeu"));
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task DryRun_DecidesButDoesNotAct_UntilTurnedOff()
    {
        var bridge = Bridge;
        await using var motor = await StartMotorAsync();
        var dir = NewProject("dryrun", motor.AddressText);
        var log = new CapturingLog("brain-dryrun", echo: false);
        var cycles = new ConcurrentQueue<BrainCycleInfo>();
        try
        {
            TestUtil.WriteFile(dir, "Cerebros/Sonhador.cs", TextBrain("sonhador", "EveryMs = 150, DryRun = true, MaxCallsPerMinute = 0", className: "Sonhador"));
            await using var host = NewHost(bridge, dir, log);
            host.BrainCycleCompleted += (_, c) => cycles.Enqueue(c);
            Assert.True((await host.StartAsync(Ct)).Success);

            Assert.True(
                await TestUtil.PollAsync(() => cycles.Count(c => c.Outcome == BrainOutcomes.DryRun) >= 2, TimeSpan.FromSeconds(10), Ct),
                Summary(cycles, log));
            Assert.False(log.Contains("agiu:"), "DryRun não deveria chamar ActAsync");
            Assert.All(cycles.Where(c => c.Outcome == BrainOutcomes.DryRun), c => Assert.Equal(TextReply, c.Decision));
            Assert.True(Assert.Single(host.ListBrains()).DryRun);
            Assert.True(motor.Requests.Count >= 2);

            host.ControlBrain("sonhador", BrainControlActions.DryRunOff);
            Assert.False(Assert.Single(host.ListBrains()).DryRun);
            Assert.True(
                await TestUtil.PollAsync(() => cycles.Any(c => c.Outcome == BrainOutcomes.Acted), TimeSpan.FromSeconds(10), Ct),
                Summary(cycles, log));
            Assert.True(log.Contains("agiu:" + TextReply));

            await host.StopAsync(Ct);
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task TypedDecision_IsDeserialized_AndReportedAsJson()
    {
        var bridge = Bridge;
        await using var motor = await StartMotorAsync();
        var dir = NewProject("typed", motor.AddressText);
        var log = new CapturingLog("brain-typed", echo: false);
        var cycles = new ConcurrentQueue<BrainCycleInfo>();
        try
        {
            TestUtil.WriteFile(dir, "Cerebros/Tatico.cs", TypedBrain("tatico", "EveryMs = 200, MaxCallsPerMinute = 0", withFallback: false));
            await using var host = NewHost(bridge, dir, log);
            host.BrainCycleCompleted += (_, c) => cycles.Enqueue(c);
            Assert.True((await host.StartAsync(Ct)).Success);

            Assert.True(
                await TestUtil.PollAsync(() => cycles.Any(c => c.Outcome == BrainOutcomes.Acted), TimeSpan.FromSeconds(10), Ct),
                Summary(cycles, log));
            Assert.True(log.Contains("agiu:pular:oi"), Summary(cycles, log));

            var acted = cycles.First(c => c.Outcome == BrainOutcomes.Acted);
            using (var json = JsonDocument.Parse(acted.Decision!))
            {
                Assert.Equal("pular", json.RootElement.GetProperty("acao").GetString());
                Assert.Equal("oi", json.RootElement.GetProperty("fala").GetString());
            }

            // A decisão tipada pede JSON no esquema do record.
            Assert.Contains(motor.Requests, r => !string.IsNullOrEmpty(r.JsonSchema) && r.JsonSchema.Contains("acao", StringComparison.Ordinal));

            await host.StopAsync(Ct);
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task ControlBrain_StartStopWake_AndCtxBrains()
    {
        var bridge = Bridge;
        await using var motor = await StartMotorAsync();
        var dir = NewProject("control", motor.AddressText);
        var log = new CapturingLog("brain-control", echo: false);
        var cycles = new ConcurrentQueue<BrainCycleInfo>();
        try
        {
            TestUtil.WriteFile(dir, "Cerebros/Manual.cs", """
                [Brain("manual", EveryMs = 0, StartEnabled = false, MaxCallsPerMinute = 0)]
                public sealed class Manual : Brain
                {
                    protected override Task OnStartAsync(ScriptContext ctx, CancellationToken ct)
                    {
                        ctx.Log.Info("manual:start inicios=" + ctx.State.Increment("inicios"));
                        return Task.CompletedTask;
                    }

                    protected override Task OnStopAsync(ScriptContext ctx)
                    {
                        ctx.Log.Info("manual:stop");
                        return Task.CompletedTask;
                    }

                    protected override void Perceive(Perception p, BrainCycle cycle) => p.Prompt("manual " + cycle.Trigger.Reason);

                    protected override Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
                    {
                        ctx.Log.Info($"agiu:{cycle.Trigger.Kind}:{cycle.Trigger.Reason}");
                        return Task.CompletedTask;
                    }
                }
                """);
            TestUtil.WriteFile(dir, "Acoes/Sincronas/Acordar.cs", """
                [Action("acordar")]
                public sealed class Acordar : ISyncAction
                {
                    public void Run(ScriptContext ctx, ActionArgs args)
                    {
                        ctx.Log.Info("lista:" + string.Join(",", ctx.Brains.List().Select(b => b.Name)) + " rodando=" + ctx.Brains.IsRunning("manual"));
                        ctx.Brains.Wake("manual", "pela-acao");
                    }
                }
                """);
            await using var host = NewHost(bridge, dir, log);
            host.BrainCycleCompleted += (_, c) => cycles.Enqueue(c);
            Assert.True((await host.StartAsync(Ct)).Success);

            await Task.Delay(400, Ct);
            Assert.False(Assert.Single(host.ListBrains()).Running);
            Assert.Empty(cycles);

            host.ControlBrain("manual", BrainControlActions.Start);
            Assert.True(Assert.Single(host.ListBrains()).Running);
            Assert.True(await TestUtil.PollAsync(() => cycles.Count >= 1 && log.Contains("manual:start inicios=1"), TimeSpan.FromSeconds(10), Ct), Summary(cycles, log));
            Assert.Equal(BrainTriggerKinds.Start, cycles.First().TriggerKind);

            host.ControlBrain("manual", BrainControlActions.Wake);
            Assert.True(await TestUtil.PollAsync(() => cycles.Count(c => c.TriggerKind == BrainTriggerKinds.Manual) >= 1, TimeSpan.FromSeconds(10), Ct), Summary(cycles, log));

            // ctx.Brains a partir de outro componente.
            await host.RunActionAsync("acordar", null, Ct);
            Assert.True(log.Contains("lista:manual rodando=True"), Summary(cycles, log));
            Assert.True(await TestUtil.PollAsync(() => log.Contains("agiu:manual:pela-acao"), TimeSpan.FromSeconds(10), Ct), Summary(cycles, log));

            host.ControlBrain("manual", BrainControlActions.Stop);
            Assert.False(Assert.Single(host.ListBrains()).Running);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("manual:stop"), TimeSpan.FromSeconds(5), Ct), Summary(cycles, log));
            var stoppedAt = cycles.Count;
            host.ControlBrain("manual", BrainControlActions.Wake);
            await Task.Delay(300, Ct);
            Assert.Equal(stoppedAt, cycles.Count);

            // De novo: OnStartAsync roda outra vez (o estado é o mesmo componente).
            host.ControlBrain("manual", "START");
            Assert.True(await TestUtil.PollAsync(() => log.Contains("manual:start inicios=2"), TimeSpan.FromSeconds(10), Ct), Summary(cycles, log));

            host.ControlBrain("manual", BrainControlActions.DryRunOn);
            Assert.True(Assert.Single(host.ListBrains()).DryRun);
            Assert.Throws<ArgumentException>(() => host.ControlBrain("manual", "explodir"));
            Assert.Throws<KeyNotFoundException>(() => host.ControlBrain("nao-existe", BrainControlActions.Start));

            await host.StopAsync(Ct);
            Assert.Equal(2, TestUtil.CountMessages(log, "manual:stop"));
            Assert.Throws<InvalidOperationException>(() => host.ControlBrain("manual", BrainControlActions.Start));
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task ScriptErrors_InPerceiveAndActAsync_AreReported()
    {
        var bridge = Bridge;
        await using var motor = await StartMotorAsync();
        var dir = NewProject("errors", motor.AddressText);
        var log = new CapturingLog("brain-errors", echo: false);
        var cycles = new ConcurrentQueue<BrainCycleInfo>();
        var errors = new ConcurrentQueue<ScriptErrorEventArgs>();
        try
        {
            TestUtil.WriteFile(dir, "Cerebros/Quebrado.cs", """
                [Brain("quebrado", EveryMs = 100, MaxCallsPerMinute = 0)]
                public sealed class Quebrado : Brain
                {
                    protected override void Perceive(Perception p, BrainCycle cycle)
                    {
                        if (cycle.Number % 2 == 1)
                        {
                            throw new InvalidOperationException("percepcao-quebrada");
                        }

                        p.Prompt("ok");
                    }

                    protected override Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct) =>
                        throw new InvalidOperationException("acao-quebrada");
                }
                """);
            await using var host = NewHost(bridge, dir, log);
            host.BrainCycleCompleted += (_, c) => cycles.Enqueue(c);
            host.ScriptError += (_, e) => errors.Enqueue(e);
            Assert.True((await host.StartAsync(Ct)).Success);

            Assert.True(
                await TestUtil.PollAsync(() => errors.Any(e => e.Message == "percepcao-quebrada") && errors.Any(e => e.Message == "acao-quebrada"), TimeSpan.FromSeconds(10), Ct),
                Summary(cycles, log));
            await host.StopAsync(Ct);

            Assert.All(cycles.Where(c => c.Outcome != BrainOutcomes.Cancelled), c => Assert.Equal(BrainOutcomes.Error, c.Outcome));
            Assert.Contains(errors, e => e.Script == "Quebrado" && e.Phase.Contains("Perceive", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Script == "Quebrado" && e.Phase.Contains("ActAsync", StringComparison.Ordinal));
            Assert.True(host.ErrorCount >= 2);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public Task HotReload_WithATextBrainRunning_UnloadsOldContexts() => HotReloadUnloadsAsync(typed: false);

    /// <summary>
    /// Decisão tipada: o tipo do script passa pelo esquema e pela desserialização (camada de IA e cliente do motor) —
    /// nada pode guardar o tipo depois da chamada (regra de hot reload do IA-CONTRACTS).
    /// </summary>
    [Fact]
    public Task HotReload_WithATypedBrainRunning_UnloadsOldContexts() => HotReloadUnloadsAsync(typed: true);

    [Fact]
    public void Manifest_AiSection_IsOptional_AndRoundTrips()
    {
        var dir = TestUtil.NewTempDirectory("brain-manifest");
        try
        {
            var project = ScriptProject.Create(dir, "Manifesto");
            Assert.True(Directory.Exists(project.GetFolderPath("Cerebros")));
            Assert.Contains(ScriptProject.StandardFolders, f => f is { RelativePath: "Cerebros", Kind: "brains" });

            // Sem a seção: o arquivo continua sem "ai" e o manifesto usa o padrão.
            using (var doc = JsonDocument.Parse(File.ReadAllText(project.ManifestPath)))
            {
                Assert.False(doc.RootElement.TryGetProperty("ai", out _));
                Assert.Equal(1, doc.RootElement.GetProperty("formatVersion").GetInt32());
            }

            Assert.Same(AiSettings.Default, project.Manifest.Ai);
            project.Manifest = project.Manifest with { TickMs = 80 };
            project.SaveManifest();
            using (var doc = JsonDocument.Parse(File.ReadAllText(project.ManifestPath)))
            {
                Assert.False(doc.RootElement.TryGetProperty("ai", out _));
            }

            // Com a seção: lida, preservada ao salvar outras mudanças e relida igual.
            File.WriteAllText(project.ManifestPath, """
                {
                  "formatVersion": 1,
                  "name": "Manifesto",
                  "description": "com ia",
                  "sdkVersion": "0.1",
                  "tickMs": 50,
                  "session": "",
                  "ai": {
                    "defaultProfile": "visao",
                    "trace": true,
                    "profiles": {
                      "visao": { "model": "gemma-4-E2B-it", "device": "gpu:0", "preload": true, "maxTokens": 120 },
                      "rapido": { "model": "Qwen3.5-0.8B", "maxTokens": 40, "fallback": ["visao"] }
                    }
                  }
                }
                """);
            var loaded = ScriptProject.Load(dir);
            Assert.Equal("visao", loaded.Manifest.Ai.DefaultProfile);
            Assert.True(loaded.Manifest.Ai.Profiles.ContainsKey("visao"));
            Assert.True(loaded.Manifest.Ai.Profiles.ContainsKey("rapido"));
            Assert.Equal("Qwen3.5-0.8B", loaded.Manifest.Ai.Profiles["rapido"].Model);

            loaded.Manifest = loaded.Manifest with { Description = "editado" };
            loaded.SaveManifest();
            using (var doc = JsonDocument.Parse(File.ReadAllText(loaded.ManifestPath)))
            {
                Assert.Equal("editado", doc.RootElement.GetProperty("description").GetString());
                var ai = doc.RootElement.GetProperty("ai");
                Assert.Equal(JsonValueKind.Object, ai.ValueKind);
            }

            var again = ScriptProject.Load(dir);
            Assert.Equal("visao", again.Manifest.Ai.DefaultProfile);
            Assert.Equal("Qwen3.5-0.8B", again.Manifest.Ai.Profiles["rapido"].Model);
            Assert.Equal(1, again.Manifest.FormatVersion);

            // Seção que não é objeto: manifesto inválido (mensagem em pt-BR).
            File.WriteAllText(again.ManifestPath, """{ "formatVersion": 1, "name": "x", "ai": 5 }""");
            var invalid = Assert.Throws<InvalidDataException>(() => ScriptProject.Load(dir));
            Assert.Contains("ai", invalid.Message, StringComparison.Ordinal);
            Assert.False(again.ReloadManifest());
            Assert.Equal("visao", again.Manifest.Ai.DefaultProfile);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    // ------------------------------------------------------------------ ajudantes

    private async Task HotReloadUnloadsAsync(bool typed)
    {
        var bridge = Bridge;
        await using var motor = await StartMotorAsync();
        var dir = NewProject(typed ? "unload-typed" : "unload-text", motor.AddressText);
        var log = new CapturingLog("brain-unload", echo: false);
        var cycles = new ConcurrentQueue<BrainCycleInfo>();
        try
        {
            string Source(int i) => typed
                ? TypedBrain("pensador", "EveryMs = 30, WakeOn = [\"player.chat\"], MaxCallsPerMinute = 0", withFallback: true, marker: i.ToString(System.Globalization.CultureInfo.InvariantCulture))
                : TextBrain("pensador", "EveryMs = 30, WakeOn = [\"player.chat\"], MaxCallsPerMinute = 0", marker: i.ToString(System.Globalization.CultureInfo.InvariantCulture));

            TestUtil.WriteFile(dir, "Cerebros/Pensador.cs", Source(0));
            var host = NewHost(bridge, dir, log);
            host.BrainCycleCompleted += (_, c) => cycles.Enqueue(c);
            Assert.True((await host.StartAsync(Ct)).Success);
            Assert.True(await TestUtil.PollAsync(() => cycles.Count(c => c.Outcome == BrainOutcomes.Acted) >= 1, TimeSpan.FromSeconds(10), Ct), Summary(cycles, log));

            const int reloads = 8;
            for (var i = 1; i <= reloads; i++)
            {
                TestUtil.WriteFile(dir, "Cerebros/Pensador.cs", Source(i));
                var build = await host.ReloadAsync(Ct);
                Assert.True(build.Success, Describe(build));
                host.DispatchEvent(Chat(bridge.Session.Id, "recarga " + i));
                var before = cycles.Count;
                Assert.True(await TestUtil.PollAsync(() => cycles.Count > before, TimeSpan.FromSeconds(10), Ct), Summary(cycles, log));
            }

            Assert.Equal(reloads, host.ReloadCount);
            await host.StopAsync(Ct);
            await host.DisposeAsync();

            var contexts = host.GetUnloadedContexts();
            Assert.Equal(reloads + 1, contexts.Count);
            var alive = await UnloadVerifier.WaitForUnloadAsync(contexts, TimeSpan.FromSeconds(30), Ct);
            Assert.True(alive == 0, $"{alive} de {contexts.Count} AssemblyLoadContexts continuam vivos (vazamento com cérebro {(typed ? "tipado" : "de texto")})");
            Assert.True(motor.Requests.Count > reloads);
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    private static async Task<FakeMotor> StartMotorAsync()
    {
        var motor = await FakeMotor.StartAsync();
        motor.Responder = r => new FakeReply(string.IsNullOrEmpty(r.JsonSchema) ? TextReply : JsonReply);
        return motor;
    }

    /// <summary>Projeto novo com a seção <c>ai</c> apontando para o motor (perfil extra <c>rapido</c>).</summary>
    private static string NewProject(string name, string motorAddress)
    {
        var dir = TestUtil.NewTempDirectory("brain-" + name);
        var project = ScriptProject.Create(dir, name);
        var address = JsonSerializer.Serialize(motorAddress);
        File.WriteAllText(project.ManifestPath, $$"""
            {
              "formatVersion": 1,
              "name": "{{name}}",
              "description": "",
              "sdkVersion": "0.1",
              "tickMs": 50,
              "session": "",
              "ai": {
                "address": {{address}},
                "trace": true,
                "profiles": {
                  "rapido": { "model": "Qwen3.5-0.8B", "maxTokens": 40 }
                }
              }
            }
            """);
        return dir;
    }

    private static ProjectHost NewHost(BridgeFixture bridge, string dir, CapturingLog log) =>
        new(bridge.Client, bridge.Session, new ProjectHostOptions
        {
            ProjectDirectory = dir,
            WatchForChanges = false,
            PersistState = false,
            Log = log,
        });

    /// <summary>Cérebro de texto: system/nota/prompt marcados; ActAsync loga <c>agiu:&lt;decisão&gt;:&lt;gatilho&gt;</c>.</summary>
    private static string TextBrain(string name, string options, string className = "Eco", string marker = "") => $$"""
        [Brain("{{name}}", {{options}})]
        public sealed class {{className}} : Brain
        {
            private const string Marker = "{{marker}}";

            protected override string SystemPrompt => "system-do-eco" + Marker;

            protected override void Perceive(Perception p, BrainCycle cycle) =>
                p.Note("Missão", "nota-do-eco").Prompt("prompt-do-eco " + cycle.Number);

            protected override Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
            {
                ctx.Log.Info($"agiu:{decision}:{cycle.Trigger.Kind}");
                return Task.CompletedTask;
            }
        }
        """;

    /// <summary>Cérebro tipado (<c>Decisao(Acao, Fala)</c>); com Fallback = <c>recuar</c>.</summary>
    private static string TypedBrain(string name, string options, bool withFallback, string marker = "")
    {
        var fallback = withFallback
            ? "protected override Decisao? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error) => new Decisao(\"recuar\", null);"
            : string.Empty;
        return $$"""
            [Brain("{{name}}", {{options}})]
            public sealed class Tatico : Brain<Tatico.Decisao>
            {
                private const string Marker = "{{marker}}";

                public sealed record Decisao(string Acao, string? Fala);

                protected override string SystemPrompt => "Responda só com a decisão." + Marker;

                protected override void Perceive(Perception p, BrainCycle cycle) =>
                    p.Facts(new { ciclo = cycle.Number, gatilho = cycle.Trigger.Kind }).Prompt("decida");

                {{fallback}}

                protected override Task ActAsync(Decisao d, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
                {
                    ctx.Log.Info($"agiu:{d.Acao}:{d.Fala}");
                    return Task.CompletedTask;
                }
            }
            """;
    }

    private static GameEvent Chat(string session, string message) =>
        new(new Event
        {
            Type = EventTypes.PlayerChat,
            Session = session,
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Source = new EntityRef { Id = "jogador-teste" },
            Data = { ["message"] = new Value { StringValue = message } },
        });

    private static GameEvent Spawned(string session) =>
        new(new Event
        {
            Type = EventTypes.EntitySpawned,
            Session = session,
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Source = new EntityRef { Id = "zumbi-teste" },
        });

    private static string Describe(ProjectBuildResult build) =>
        $"v{build.Version} sucesso={build.Success}{Environment.NewLine}{string.Join(Environment.NewLine, build.Diagnostics)}";

    private static string Summary(IEnumerable<BrainCycleInfo> cycles, CapturingLog log) =>
        "ciclos: " + string.Join("; ", cycles.Select(c => $"{c.Brain}#{c.Number} {c.TriggerKind} → {c.Outcome} {c.Error}"))
        + Environment.NewLine + string.Join(Environment.NewLine, log.Messages.TakeLast(40));
}
