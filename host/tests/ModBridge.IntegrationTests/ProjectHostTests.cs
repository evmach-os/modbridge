using System.Diagnostics;
using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Modo projeto (<see cref="ProjectHost"/>) contra o bridge com o mock.</summary>
[Collection(BridgeCollection.Name)]
public sealed class ProjectHostTests
{
    private readonly BridgeFixture _bridge;

    public ProjectHostTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    /// <summary>
    /// Todos os projetos de <c>host/examples</c> (descobertos + conhecidos): <c>geral/...</c> e os de jogo
    /// (<c>minecraft/...</c>). Os de jogo também precisam rodar contra o mock sem erro de script: o que for do jogo
    /// (tipos, animações) só não tem efeito.
    /// </summary>
    public static TheoryData<string> ExampleNames => Names(n => !n.StartsWith("linguagens/", StringComparison.Ordinal) && !IsOfABigGame(n));

    /// <summary>Os exemplos dos jogos que têm mais deles. Separados para rodarem noutra máquina da CI.</summary>
    public static TheoryData<string> GameExampleNames => Names(IsOfABigGame);

    private static bool IsOfABigGame(string name) => name.Split('/')[0] is "minecraft" or "skyrim" or "vrchat";

    /// <summary>Os exemplos em Lua; os de TypeScript vêm em <see cref="TypeScriptExampleNames"/>. Separados para rodarem em paralelo.</summary>
    public static TheoryData<string> LuaExampleNames => Names(n => n.EndsWith("-Lua", StringComparison.Ordinal));

    /// <summary>Os exemplos em TypeScript.</summary>
    public static TheoryData<string> TypeScriptExampleNames => Names(n => n.EndsWith("-TypeScript", StringComparison.Ordinal));

    private static TheoryData<string> Names(Func<string, bool> filter)
    {
        var data = new TheoryData<string>();
        foreach (var name in TestUtil.AllExampleProjects().Where(filter))
        {
            data.Add(name);
        }

        return data;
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
    public async Task Discovery_FindsAllComponentKinds_AndIgnoresInvalidClasses()
    {
        var bridge = Bridge;
        var dir = NewProject("discovery");
        var log = new CapturingLog("discovery");
        try
        {
            TestUtil.WriteFile(dir, "Compartilhado/Helpers.cs", """
                public static class Helpers
                {
                    public static string Tag(string text) => "[" + text + "]";
                }
                """);
            TestUtil.WriteFile(dir, "Principal/MainProbe.cs", """
                public sealed class MainProbe : ModScript
                {
                    public override Task OnStart(ScriptContext ctx)
                    {
                        ctx.Log.Info("main:start " + Helpers.Tag("ok"));
                        return Task.CompletedTask;
                    }
                }

                public abstract class BaseScript : ModScript
                {
                }

                internal sealed class HiddenScript : ModScript
                {
                }
                """);
            TestUtil.WriteFile(dir, "Eventos/entity.todos/AnyEntity.cs", """
                [OnEvent("entity.*")]
                [OnEvent("companion.interact", EntityId = "alvo")]
                public sealed class AnyEntity : IEventHandler
                {
                    public Task HandleAsync(ScriptContext ctx, GameEvent e) => Task.CompletedTask;
                }
                """);
            TestUtil.WriteFile(dir, "Eventos/semtipo/NoAttribute.cs", """
                public sealed class NoAttribute : IEventHandler
                {
                    public Task HandleAsync(ScriptContext ctx, GameEvent e) => Task.CompletedTask;
                }
                """);
            TestUtil.WriteFile(dir, "Acoes/Sincronas/SyncProbe.cs", """
                [Action("sync-probe", Description = "teste síncrono")]
                public sealed class SyncProbe : ISyncAction
                {
                    public void Run(ScriptContext ctx, ActionArgs args) => ctx.Log.Info($"sync:{args.Get("n", 0)}");
                }
                """);
            TestUtil.WriteFile(dir, "Acoes/Assincronas/AsyncProbe.cs", """
                [Action("async-probe", Concurrency = ActionConcurrency.Queue)]
                public sealed class AsyncProbe : IAsyncAction
                {
                    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
                    {
                        await Task.Delay(10, ct);
                        ctx.Log.Info("async:fim");
                    }
                }
                """);
            TestUtil.WriteFile(dir, "Conexoes/ConnProbe.cs", """
                public sealed class ConnProbe : IConnectionHandler
                {
                    public Task OnConnectedAsync(ScriptContext ctx)
                    {
                        ctx.Log.Info("conn:connected");
                        return Task.CompletedTask;
                    }

                    public Task OnDisconnectedAsync(ScriptContext ctx, string reason)
                    {
                        ctx.Log.Info("conn:disconnected:" + reason);
                        return Task.CompletedTask;
                    }
                }
                """);

            await using var host = NewHost(bridge, dir, log);
            var build = await host.StartAsync(Ct);

            Assert.True(build.Success, Describe(build));
            Assert.Equal(1, build.Version);
            Assert.Equal(1, host.Version);
            var components = build.Components;
            Assert.Contains(components, c => c is { Kind: "main", Name: "MainProbe" });
            Assert.Contains(components, c => c is { Kind: "event", Name: "AnyEntity", EventType: "entity.*" });
            Assert.Contains(components, c => c is { Kind: "event", Name: "AnyEntity", EventType: "companion.interact" });
            Assert.Contains(components, c => c is { Kind: "sync-action", Name: "sync-probe", TypeName: "SyncProbe" });
            Assert.Contains(components, c => c is { Kind: "async-action", Name: "async-probe" });
            Assert.Contains(components, c => c is { Kind: "connection", Name: "ConnProbe" });
            Assert.DoesNotContain(components, c => c.Name is "NoAttribute" or "BaseScript" or "HiddenScript");
            Assert.All(components, c => Assert.EndsWith(".cs", c.File, StringComparison.OrdinalIgnoreCase));

            var ignored = Assert.Single(build.Diagnostics, d => d.Id == "MB0006" && d.Message.Contains("NoAttribute", StringComparison.Ordinal));
            Assert.Equal(ScriptDiagnosticSeverity.Warning, ignored.Severity);
            Assert.EndsWith("NoAttribute.cs", ignored.FilePath, StringComparison.OrdinalIgnoreCase);
            Assert.True(ignored.Line >= 1);
            Assert.Contains(build.Diagnostics, d => d.Id == "MB0006" && d.Message.Contains("HiddenScript", StringComparison.Ordinal));

            var actions = host.ListActions();
            Assert.Equal(2, actions.Count);
            var sync = Assert.Single(actions, a => a.Name == "sync-probe");
            Assert.Equal("sync", sync.Kind);
            Assert.Equal("teste síncrono", sync.Description);
            Assert.EndsWith("SyncProbe.cs", sync.File, StringComparison.OrdinalIgnoreCase);
            var asyncAction = Assert.Single(actions, a => a.Name == "async-probe");
            Assert.Equal("async", asyncAction.Kind);
            Assert.Equal(ActionConcurrency.Queue, asyncAction.Concurrency);

            Assert.True(await TestUtil.PollAsync(() => log.Contains("main:start [ok]"), TimeSpan.FromSeconds(5), Ct), "OnStart não rodou");
            Assert.True(await TestUtil.PollAsync(() => log.Contains("conn:connected"), TimeSpan.FromSeconds(5), Ct), "OnConnectedAsync não rodou");

            // Ação síncrona pelo "Executar ação": roda na hora e devolve tarefa concluída.
            var run = host.RunActionAsync("sync-probe", ActionArgs.Of(("n", 5)), Ct);
            Assert.True(run.IsCompletedSuccessfully);
            Assert.True(log.Contains("sync:5"));
            await host.RunActionAsync("async-probe", null, Ct);
            Assert.True(log.Contains("async:fim"));

            await host.StopAsync(Ct);
            Assert.True(log.Contains("conn:disconnected:shutdown"), "OnDisconnectedAsync(shutdown) não rodou");
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task CompileError_KeepsPreviousVersionRunning_AndRecovers()
    {
        var bridge = Bridge;
        var dir = NewProject("broken");
        var file = TestUtil.WriteFile(dir, "Principal/Probe.cs", ProbeScript("ok"));
        var log = new CapturingLog("broken");
        var builds = new List<ProjectBuildResult>();
        try
        {
            await using var host = NewHost(bridge, dir, log);
            host.Built += (_, b) =>
            {
                lock (builds)
                {
                    builds.Add(b);
                }
            };
            Assert.True((await host.StartAsync(Ct)).Success);

            using var run = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var ticks = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(20), 0, run.Token);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("marker:ok"), TimeSpan.FromSeconds(5), Ct), "v1 não rodou");

            // Erro de compilação (CS): a v1 continua.
            await File.WriteAllTextAsync(file, "public sealed class Probe : ModScript { quebrado }", Ct);
            var failed = await host.ReloadAsync(Ct);
            Assert.False(failed.Success);
            Assert.Equal(1, failed.Version);
            Assert.Equal(1, host.Version);
            Assert.Contains(failed.Diagnostics, d => d.Severity == ScriptDiagnosticSeverity.Error
                                                    && d.Id.StartsWith("CS", StringComparison.Ordinal)
                                                    && (d.FilePath ?? string.Empty).EndsWith("Probe.cs", StringComparison.OrdinalIgnoreCase)
                                                    && d.Line == 1);
            Assert.Contains(failed.Components, c => c.Name == "Probe");
            Assert.Same(failed, host.LastBuild);
            var before = TestUtil.CountMessages(log, "marker:ok");
            Assert.True(
                await TestUtil.PollAsync(() => TestUtil.CountMessages(log, "marker:ok") > before + 3, TimeSpan.FromSeconds(5), Ct),
                "a v1 deveria continuar rodando depois do erro de compilação");

            // Erro de carga (MB): duas ações com o mesmo nome. A v1 continua.
            await File.WriteAllTextAsync(file, ProbeScript("dup") + """

                [Action("igual")]
                public sealed class First : ISyncAction { public void Run(ScriptContext ctx, ActionArgs args) { } }

                [Action("igual")]
                public sealed class Second : ISyncAction { public void Run(ScriptContext ctx, ActionArgs args) { } }
                """, Ct);
            var duplicate = await host.ReloadAsync(Ct);
            Assert.False(duplicate.Success);
            Assert.Contains(duplicate.Diagnostics, d => d.Id == "MB0005" && d.Severity == ScriptDiagnosticSeverity.Error);
            Assert.Equal(1, host.Version);
            Assert.False(log.Contains("marker:dup"));

            // Corrigido: entra a v2.
            await File.WriteAllTextAsync(file, ProbeScript("fixed"), Ct);
            var fixedBuild = await host.ReloadAsync(Ct);
            Assert.True(fixedBuild.Success, Describe(fixedBuild));
            Assert.Equal(2, fixedBuild.Version);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("marker:fixed"), TimeSpan.FromSeconds(5), Ct), "v2 não rodou");

            run.Cancel();
            await ticks;
            await host.StopAsync(Ct);
            lock (builds)
            {
                Assert.Equal(4, builds.Count);
                Assert.Equal(new[] { true, false, false, true }, builds.Select(b => b.Success).ToArray());
            }

            Assert.Equal(2, host.ErrorCount); // as duas compilações que falharam
            Assert.Equal(1, host.ReloadCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task HotReload_OnSave_BuildsNewVersion()
    {
        var bridge = Bridge;
        var dir = NewProject("hot");
        var file = TestUtil.WriteFile(dir, "Principal/Probe.cs", ProbeScript("v1"));
        var log = new CapturingLog("hot");
        try
        {
            await using var host = NewHost(bridge, dir, log, watch: true);
            var reloaded = new TaskCompletionSource<ProjectBuildResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.Built += (_, b) =>
            {
                if (b is { Success: true, Version: >= 2 })
                {
                    reloaded.TrySetResult(b);
                }
            };
            Assert.True((await host.StartAsync(Ct)).Success);

            using var run = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var ticks = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(20), 0, run.Token);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("marker:v1"), TimeSpan.FromSeconds(5), Ct));

            var sw = Stopwatch.StartNew();
            await File.WriteAllTextAsync(file, ProbeScript("v2"), Ct);
            var build = await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
            Assert.Equal(2, build.Version);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("marker:v2"), TimeSpan.FromSeconds(5), Ct), "v2 não rodou");
            sw.Stop();
            Assert.True(log.Contains("starts=2"), "o estado deveria ter passado para a v2");

            run.Cancel();
            await ticks;
            await host.StopAsync(Ct);
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task ActionConcurrency_ReplaceQueueParallelSkip()
    {
        var bridge = Bridge;
        var dir = NewProject("concurrency");
        var log = new CapturingLog("concurrency");
        try
        {
            TestUtil.WriteFile(dir, "Compartilhado/Slow.cs", """
                public static class Slow
                {
                    public static async Task RunAsync(ScriptContext ctx, string name, ActionArgs args, CancellationToken ct)
                    {
                        var n = args.Get("n", 0);
                        ctx.Log.Info($"{name}:{n}:inicio");
                        try
                        {
                            await Task.Delay(args.Get("ms", 400), ct);
                            ctx.Log.Info($"{name}:{n}:fim");
                        }
                        catch (OperationCanceledException)
                        {
                            ctx.Log.Info($"{name}:{n}:cancelado");
                            throw;
                        }
                    }
                }
                """);
            TestUtil.WriteFile(dir, "Acoes/Assincronas/Actions.cs", """
                [Action("replace", Concurrency = ActionConcurrency.Replace)]
                public sealed class ReplaceAction : IAsyncAction
                {
                    public Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct) => Slow.RunAsync(ctx, "replace", args, ct);
                }

                [Action("queue", Concurrency = ActionConcurrency.Queue)]
                public sealed class QueueAction : IAsyncAction
                {
                    public Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct) => Slow.RunAsync(ctx, "queue", args, ct);
                }

                [Action("parallel", Concurrency = ActionConcurrency.Parallel)]
                public sealed class ParallelAction : IAsyncAction
                {
                    public Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct) => Slow.RunAsync(ctx, "parallel", args, ct);
                }

                [Action("skip", Concurrency = ActionConcurrency.Skip)]
                public sealed class SkipAction : IAsyncAction
                {
                    public Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct) => Slow.RunAsync(ctx, "skip", args, ct);
                }
                """);

            await using var host = NewHost(bridge, dir, log);
            Assert.True((await host.StartAsync(Ct)).Success);
            var limit = TimeSpan.FromSeconds(10);

            // Replace: a segunda cancela a primeira.
            var r1 = host.RunActionAsync("replace", ActionArgs.Of(("n", 1)), Ct);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("replace:1:inicio"), limit, Ct));
            var r2 = host.RunActionAsync("replace", ActionArgs.Of(("n", 2)), Ct);
            await Task.WhenAll(r1, r2).WaitAsync(limit, Ct);
            Assert.True(log.Contains("replace:1:cancelado"));
            Assert.False(log.Contains("replace:1:fim"));
            Assert.True(log.Contains("replace:2:fim"));

            // Queue: em ordem, sem sobreposição.
            var q1 = host.RunActionAsync("queue", ActionArgs.Of(("n", 1)), Ct);
            var q2 = host.RunActionAsync("queue", ActionArgs.Of(("n", 2)), Ct);
            var q3 = host.RunActionAsync("queue", ActionArgs.Of(("n", 3), ("ms", 50)), Ct);
            await Task.WhenAll(q1, q2, q3).WaitAsync(limit, Ct);
            Assert.True(TestUtil.IndexOfMessage(log, "queue:1:fim") < TestUtil.IndexOfMessage(log, "queue:2:inicio"));
            Assert.True(TestUtil.IndexOfMessage(log, "queue:2:fim") < TestUtil.IndexOfMessage(log, "queue:3:inicio"));
            Assert.True(log.Contains("queue:3:fim"));

            // Parallel: as duas rodam juntas.
            var p1 = host.RunActionAsync("parallel", ActionArgs.Of(("n", 1)), Ct);
            var p2 = host.RunActionAsync("parallel", ActionArgs.Of(("n", 2)), Ct);
            await Task.WhenAll(p1, p2).WaitAsync(limit, Ct);
            Assert.True(TestUtil.IndexOfMessage(log, "parallel:2:inicio") < TestUtil.IndexOfMessage(log, "parallel:1:fim"));
            Assert.True(TestUtil.IndexOfMessage(log, "parallel:1:inicio") < TestUtil.IndexOfMessage(log, "parallel:2:fim"));

            // Skip: a segunda é ignorada enquanto a primeira roda.
            var s1 = host.RunActionAsync("skip", ActionArgs.Of(("n", 1)), Ct);
            var s2 = host.RunActionAsync("skip", ActionArgs.Of(("n", 2)), Ct);
            Assert.True(s2.IsCompleted, "a chamada ignorada devolve tarefa concluída");
            await Task.WhenAll(s1, s2).WaitAsync(limit, Ct);
            Assert.True(log.Contains("skip:1:fim"));
            Assert.False(log.Contains("skip:2:inicio"));

            // Cancelamento pelo token de quem chamou.
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var c1 = host.RunActionAsync("replace", ActionArgs.Of(("n", 3), ("ms", 30_000)), cancel.Token);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("replace:3:inicio"), limit, Ct));
            cancel.Cancel();
            await c1.WaitAsync(limit, Ct);
            Assert.True(log.Contains("replace:3:cancelado"));

            // Ação longa em andamento é cancelada ao parar.
            var longRun = host.RunActionAsync("parallel", ActionArgs.Of(("n", 9), ("ms", 60_000)), Ct);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("parallel:9:inicio"), limit, Ct));
            await host.StopAsync(Ct);
            Assert.True(longRun.IsCompleted);
            Assert.True(log.Contains("parallel:9:cancelado"));

            await Assert.ThrowsAsync<InvalidOperationException>(() => host.RunActionAsync("replace", null, Ct));
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task AsyncAction_RunsToCompletion_WithGameCalls_AndUnknownActionThrows()
    {
        var bridge = Bridge;
        var dir = NewProject("async-action");
        var log = new CapturingLog("async-action");
        try
        {
            TestUtil.WriteFile(dir, "Acoes/Assincronas/ReadWorld.cs", """
                [Action("ler-mundo", Description = "lê o mundo duas vezes")]
                public sealed class ReadWorld : IAsyncAction
                {
                    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
                    {
                        var first = await ctx.Session.World.GetAsync(ct: ct);
                        await Task.Delay(100, ct);
                        var second = await ctx.Session.World.GetAsync(ct: ct);
                        var reads = ctx.State.Increment("leituras", 2);
                        ctx.Log.Info($"mundo:{first.World}:{second.World}:leituras={reads}:fim:{args.Get("n", 0)}");
                    }
                }
                """);
            TestUtil.WriteFile(dir, "Principal/Caller.cs", """
                public sealed class Caller : ModScript
                {
                    public override async Task OnStart(ScriptContext ctx)
                    {
                        await ctx.Actions.RunAsync("ler-mundo", ActionArgs.Of(("n", 1)), ctx.CancellationToken);
                        ctx.Log.Info($"caller:depois:{ctx.Actions.IsRunning("ler-mundo")}");
                        try
                        {
                            ctx.Actions.Run("nao-existe");
                        }
                        catch (KeyNotFoundException)
                        {
                            ctx.Log.Info("caller:nao-existe");
                        }
                    }
                }
                """);

            await using var host = NewHost(bridge, dir, log);
            Assert.True((await host.StartAsync(Ct)).Success);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("caller:depois:False"), TimeSpan.FromSeconds(10), Ct), "o principal deveria esperar a ação");
            Assert.True(log.Contains("leituras=2:fim:1"));
            Assert.True(log.Contains("caller:nao-existe"));

            await host.RunActionAsync("ler-mundo", ActionArgs.FromJson("{\"n\": 7}"), Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.True(log.Contains("leituras=4:fim:7"));

            await Assert.ThrowsAsync<KeyNotFoundException>(() => host.RunActionAsync("nao-existe", null, Ct));
            await host.StopAsync(Ct);
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task Fire_And_ActionErrors_AreReportedAsScriptErrors()
    {
        var bridge = Bridge;
        var dir = NewProject("errors");
        var log = new CapturingLog("errors");
        var errors = new List<ScriptErrorEventArgs>();
        try
        {
            TestUtil.WriteFile(dir, "Acoes/Sincronas/Failing.cs", """
                [Action("fire-falha")]
                public sealed class FireFails : ISyncAction
                {
                    public void Run(ScriptContext ctx, ActionArgs args) =>
                        ctx.Fire(() => ctx.Session.Npcs.GetAsync("npc-que-nao-existe", ctx.CancellationToken), "npc inexistente");
                }

                [Action("lanca")]
                public sealed class Throws : ISyncAction
                {
                    public void Run(ScriptContext ctx, ActionArgs args) => throw new InvalidOperationException("boom na ação");
                }
                """);

            await using var host = NewHost(bridge, dir, log);
            host.ScriptError += (_, e) =>
            {
                lock (errors)
                {
                    errors.Add(e);
                }
            };
            Assert.True((await host.StartAsync(Ct)).Success);

            await host.RunActionAsync("fire-falha", null, Ct);
            Assert.True(
                await TestUtil.PollAsync(() => { lock (errors) { return errors.Any(e => e.Phase == "Fire(npc inexistente)"); } }, TimeSpan.FromSeconds(10), Ct),
                "o erro do ctx.Fire deveria virar ScriptError");

            await host.RunActionAsync("lanca", null, Ct);
            lock (errors)
            {
                var thrown = Assert.Single(errors, e => e.Message == "boom na ação");
                Assert.Equal("Throws", thrown.Script);
                Assert.Equal("ação 'lanca'", thrown.Phase);
                Assert.Contains("Failing.cs", thrown.Details, StringComparison.OrdinalIgnoreCase);
            }

            await host.StopAsync(Ct);
            Assert.Equal(2, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task EventHandlers_ReceiveMockEvents_AndRespectEntityIdFilter()
    {
        var bridge = Bridge;
        var dir = NewProject("events");
        var log = new CapturingLog("events");
        try
        {
            TestUtil.WriteFile(dir, "Eventos/entity.spawned/Spawned.cs", """
                [OnEvent("entity.spawned")]
                public sealed class Spawned : IEventHandler
                {
                    public Task HandleAsync(ScriptContext ctx, GameEvent e)
                    {
                        var count = ctx.State.Increment("vistos");
                        ctx.Log.Info($"spawned:{e.SourceId}:{e.Entity?.Name}:{count}");
                        return Task.CompletedTask;
                    }
                }
                """);
            TestUtil.WriteFile(dir, "Eventos/companion.interact/Filtered.cs", """
                [OnEvent("companion.interact", EntityId = "alvo-certo")]
                public sealed class Filtered : IEventHandler
                {
                    public Task HandleAsync(ScriptContext ctx, GameEvent e)
                    {
                        ctx.Log.Info($"filtered:{e.TargetId}");
                        return Task.CompletedTask;
                    }
                }
                """);

            await using var host = NewHost(bridge, dir, log);
            Assert.True((await host.StartAsync(Ct)).Success);
            using var run = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var pump = host.PumpEventsAsync(run.Token);

            // A assinatura abre em segundo plano: cria companheiros até o handler ver um.
            var companions = bridge.Session.Companions;
            var seen = false;
            var sw = Stopwatch.StartNew();
            while (!seen && sw.Elapsed < TimeSpan.FromSeconds(15))
            {
                var spawned = await companions.SpawnAsync(name: "Evento projeto", ct: Ct);
                await companions.DespawnAsync(spawned.Id, Ct);
                seen = await TestUtil.PollAsync(() => log.Contains($"spawned:{spawned.Id}:Evento projeto"), TimeSpan.FromMilliseconds(700), Ct);
            }

            Assert.True(seen, "o handler de entity.spawned não recebeu o evento do mock");

            // Filtro por EntityId (eventos sintéticos entregues direto).
            host.DispatchEvent(Interact(bridge.Session.Id, "outro"));
            host.DispatchEvent(Interact(bridge.Session.Id, "alvo-certo"));
            Assert.True(await TestUtil.PollAsync(() => log.Contains("filtered:alvo-certo"), TimeSpan.FromSeconds(5), Ct));
            Assert.False(log.Contains("filtered:outro"));

            // Evento de outra sessão é ignorado.
            host.DispatchEvent(Interact("outra-sessao-1", "alvo-certo"));
            await Task.Delay(200, Ct);
            Assert.Equal(1, TestUtil.CountMessages(log, "filtered:alvo-certo"));

            run.Cancel();
            await pump;
            await host.StopAsync(Ct);
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task State_SurvivesReloads_AndRestarts()
    {
        var bridge = Bridge;
        var dir = NewProject("state");
        var log = new CapturingLog("state");
        try
        {
            TestUtil.WriteFile(dir, "Principal/Counter.cs", """
                public sealed class Counter : ModScript
                {
                    public override Task OnStart(ScriptContext ctx)
                    {
                        ctx.Log.Info($"counter:starts={ctx.State.Increment("starts")}");
                        return Task.CompletedTask;
                    }
                }
                """);
            TestUtil.WriteFile(dir, "Acoes/Sincronas/Count.cs", """
                [Action("contar")]
                public sealed class Count : ISyncAction
                {
                    public void Run(ScriptContext ctx, ActionArgs args) => ctx.Log.Info($"count:runs={ctx.State.Increment("runs")}");
                }
                """);

            var options = new ProjectHostOptions
            {
                ProjectDirectory = dir,
                WatchForChanges = false,
                PersistState = true,
                Log = log,
            };
            await using (var host = new ProjectHost(bridge.Client, bridge.Session, options))
            {
                Assert.True((await host.StartAsync(Ct)).Success);
                Assert.True(await TestUtil.PollAsync(() => log.Contains("counter:starts=1"), TimeSpan.FromSeconds(5), Ct));
                await host.RunActionAsync("contar", null, Ct);
                Assert.True(log.Contains("count:runs=1"));

                for (var i = 0; i < 3; i++)
                {
                    Assert.True((await host.ReloadAsync(Ct)).Success);
                }

                Assert.Equal(4, host.Version);
                Assert.True(await TestUtil.PollAsync(() => log.Contains("counter:starts=4"), TimeSpan.FromSeconds(5), Ct), "estado do principal perdido na recarga");
                await host.RunActionAsync("contar", null, Ct);
                Assert.True(log.Contains("count:runs=2"), "estado da ação perdido na recarga");
                await host.StopAsync(Ct);
            }

            Assert.True(File.Exists(Path.Combine(dir, ".state", "state.json")), "estado não salvo em .state/state.json");

            // Um host novo (Parar → Executar no Studio) continua de onde parou.
            await using (var again = new ProjectHost(bridge.Client, bridge.Session, options))
            {
                Assert.True((await again.StartAsync(Ct)).Success);
                Assert.True(await TestUtil.PollAsync(() => log.Contains("counter:starts=5"), TimeSpan.FromSeconds(5), Ct), "estado não restaurado do disco");
                await again.RunActionAsync("contar", null, Ct);
                Assert.True(log.Contains("count:runs=3"));
                await again.StopAsync(Ct);
                Assert.Equal(0, again.ErrorCount);
            }
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact(Timeout = 300_000)]
    public async Task Reloads_UnloadAllContexts()
    {
        // Referência direta ao token para o analisador (xUnit1069).
        var timeoutToken = TestContext.Current.CancellationToken;
        timeoutToken.ThrowIfCancellationRequested();
        var bridge = Bridge;
        var dir = NewProject("unload");
        var log = new CapturingLog("unload", echo: false);
        try
        {
            TestUtil.WriteFile(dir, "Principal/Probe.cs", ProbeScript("0"));
            TestUtil.WriteFile(dir, "Eventos/todos/All.cs", """
                [OnEvent("*")]
                public sealed class All : IEventHandler
                {
                    public Task HandleAsync(ScriptContext ctx, GameEvent e)
                    {
                        ctx.State.Increment("eventos");
                        return Task.CompletedTask;
                    }
                }
                """);
            TestUtil.WriteFile(dir, "Acoes/Assincronas/Forever.cs", """
                [Action("para-sempre")]
                public sealed class Forever : IAsyncAction
                {
                    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
                    {
                        ctx.Fire(() => ctx.Session.World.GetAsync(ct: ct), "ler mundo");
                        await Task.Delay(Timeout.Infinite, ct);
                    }
                }
                """);
            TestUtil.WriteFile(dir, "Conexoes/Conn.cs", """
                public sealed class Conn : IConnectionHandler
                {
                    public Task OnConnectedAsync(ScriptContext ctx)
                    {
                        ctx.Actions.Run("para-sempre");
                        return Task.CompletedTask;
                    }

                    public Task OnDisconnectedAsync(ScriptContext ctx, string reason) => Task.CompletedTask;
                }
                """);

            var host = NewHost(bridge, dir, log);
            Assert.True((await host.StartAsync(Ct)).Success);
            const int reloads = 20;
            for (var i = 1; i <= reloads; i++)
            {
                TestUtil.WriteFile(dir, "Principal/Probe.cs", ProbeScript(i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                var build = await host.ReloadAsync(Ct);
                Assert.True(build.Success, Describe(build));
                host.Tick();
                host.DispatchEvent(Interact(bridge.Session.Id, "x"));
                await Task.Delay(10, Ct);
            }

            Assert.Equal(reloads, host.ReloadCount);
            Assert.True(await TestUtil.PollAsync(() => log.Contains($"starts={reloads + 1}"), TimeSpan.FromSeconds(5), Ct), "o estado deveria ter passado pelas recargas");
            await host.StopAsync(Ct);
            await host.DisposeAsync();

            var contexts = host.GetUnloadedContexts();
            Assert.Equal(reloads + 1, contexts.Count);
            var alive = await UnloadVerifier.WaitForUnloadAsync(contexts, TimeSpan.FromSeconds(30), Ct);
            Assert.True(alive == 0, $"{alive} de {contexts.Count} AssemblyLoadContexts continuam vivos (vazamento no modo projeto)");
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Theory]
    [MemberData(nameof(GameExampleNames))]
    public Task GameExample_RunsAgainstMock(string name) => Example_BuildsAndRunsAgainstMock_WithoutErrors(name);

    [Theory]
    [MemberData(nameof(LuaExampleNames))]
    public Task LuaExample_RunsAgainstMock(string name) => Example_BuildsAndRunsAgainstMock_WithoutErrors(name);

    [Theory]
    [MemberData(nameof(TypeScriptExampleNames))]
    public Task TypeScriptExample_RunsAgainstMock(string name) => Example_BuildsAndRunsAgainstMock_WithoutErrors(name);

    [Theory]
    [MemberData(nameof(ExampleNames))]
    public async Task Example_BuildsAndRunsAgainstMock_WithoutErrors(string name)
    {
        var bridge = Bridge;
        var source = TestUtil.ExamplePath(name);
        Assert.True(ScriptProject.IsProject(source), $"exemplo não copiado para {source}");
        var dir = TestUtil.NewTempDirectory("example-" + name.Replace('/', '-'));
        TestUtil.CopyDirectory(source, dir);
        var log = new CapturingLog(name);
        var errors = new List<string>();

        // Versões "com IA" (manifesto com "requiresAi": true) rodam aqui SEM o motor-llm, como em Ai/ExamplesAiTests:
        // o resultado não depende de o motor estar aberto na máquina (a coleção do bridge roda em série; restaura no fim).
        var previousMotor = ModBridge.Ai.AiMotors.DefaultAddress;
        if (RequiresAi(source))
        {
            ModBridge.Ai.AiMotors.DefaultAddress = "pipe://mb-sem-motor-" + Guid.NewGuid().ToString("N");
        }

        var before = (await bridge.Session.Companions.ListAsync(Ct)).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        try
        {
            await using var host = NewHost(bridge, dir, log);
            host.ScriptError += (_, e) =>
            {
                lock (errors)
                {
                    errors.Add($"{e.Script} {e.Phase}: {e.ExceptionType}: {e.Message}");
                }
            };

            var build = await host.StartAsync(Ct);
            Assert.True(build.Success, Describe(build));
            Assert.DoesNotContain(build.Diagnostics, d => d.Severity == ScriptDiagnosticSeverity.Error);
            var kinds = build.Components.Select(c => c.Kind).Distinct().ToHashSet();
            foreach (var expected in ExpectedKinds(name))
            {
                Assert.Contains(expected, kinds);
            }

            using var run = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var pump = host.PumpEventsAsync(run.Token);
            var ticks = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(host.Project.Manifest.TickMs), 0, run.Token);

            // "Executar ação" sem argumentos em todas as ações síncronas (precisam funcionar só com os padrões).
            await Task.Delay(1500, Ct);
            foreach (var action in host.ListActions().Where(a => a.Kind == "sync"))
            {
                await host.RunActionAsync(action.Name, null, Ct);
            }

            await Task.Delay(2500, Ct);
            run.Cancel();
            await ticks;
            await pump;
            await host.StopAsync(Ct);

            Assert.True(
                host.ErrorCount == 0,
                $"{name}: {host.ErrorCount} erro(s) de script{Environment.NewLine}{string.Join(Environment.NewLine, errors)}"
                + $"{Environment.NewLine}{string.Join(Environment.NewLine, log.Errors)}");
        }
        finally
        {
            ModBridge.Ai.AiMotors.DefaultAddress = previousMotor;
            TestUtil.TryDelete(dir);

            // No perfil do Skyrim a companheira fica no mundo ao parar: sem isto, o próximo teste a reencontraria.
            foreach (var companion in (await bridge.Session.Companions.ListAsync(Ct)).Where(c => !before.Contains(c.Id)))
            {
                try
                {
                    await bridge.Session.Companions.DespawnAsync(companion.Id, Ct);
                }
                catch (ModBridgeException)
                {
                    // já saiu sozinha
                }
            }
        }
    }

    /// <summary>
    /// Player IA (Minecraft 05): os impactos de ócio do reflexo ("parado" e "abrigo_noite", Compartilhado/PlayerIdle.cs)
    /// estão com a conta certa — a noite inteira fechado no abrigo pesa menos que levar 2 corações, mas ainda é negativa;
    /// parado à toa é sempre negativo, pior que o abrigo, e 5 min parado pesam mais que 2 corações.
    /// </summary>
    [Fact]
    public async Task PlayerIA_IdleImpacts_NightInShelterCostsLessThanTwoHearts()
    {
        const string name = "minecraft/05-PlayerIA";
        var source = TestUtil.ExamplePath(name);
        Assert.True(ScriptProject.IsProject(source), $"exemplo não copiado para {source}");
        var dir = TestUtil.NewTempDirectory("example-playeria-impactos");
        TestUtil.CopyDirectory(source, dir);
        var log = new CapturingLog(name);
        var previousMotor = ModBridge.Ai.AiMotors.DefaultAddress;
        ModBridge.Ai.AiMotors.DefaultAddress = "pipe://mb-sem-motor-" + Guid.NewGuid().ToString("N");
        try
        {
            await using var host = NewHost(Bridge, dir, log);
            var build = await host.StartAsync(Ct);
            Assert.True(build.Success, Describe(build));

            using var run = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var pump = host.PumpEventsAsync(run.Token);
            var ticks = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(host.Project.Manifest.TickMs), 0, run.Token);

            // Antes de o reflexo subir, o aprendizado só conhece o impacto "manual": espera os do Player IA.
            IReadOnlyList<LearningImpactInfo> impacts = [];
            Assert.True(
                await TestUtil.PollAsync(() => (impacts = ImpactsOf(host, "jogador-combate")).Any(i => i.Id == "parado"), TimeSpan.FromSeconds(20), Ct),
                "os impactos do reflexo jogador-combate não apareceram: " + string.Join(", ", impacts.Select(i => i.Id)));
            run.Cancel();
            await ticks;
            await pump;
            var hurt = impacts.Single(i => i.Id == "eu_ferido");
            var idle = impacts.Single(i => i.Id == "parado");
            var shelter = impacts.Single(i => i.Id == "abrigo_noite");

            // Levar dano: −0,5 por ponto de vida = −1 por coração → 2 corações (4 pontos) = −2.
            Assert.True(hurt.PerAmount);
            var twoHearts = 4 * hurt.DefaultValue;
            Assert.Equal(-2, twoHearts, 6);

            // O escuro do Minecraft: do entardecer (11 800 ticks) ao amanhecer (23 000), a 20 ticks/s = 560 s (≈ 9,3 min).
            const double darkSeconds = (23000 - 11800) / 20.0;
            var wholeNight = shelter.DefaultValue * darkSeconds;
            Assert.True(wholeNight > twoHearts && wholeNight < 0, $"a noite no abrigo soma {wholeNight:0.###} (precisa ficar entre −2 e 0)");
            Assert.True(shelter.DefaultValue * 600 > twoHearts, "mesmo 10 min de escuro no abrigo precisam pesar menos que 2 corações");

            // Parado à toa: negativo, pior que o abrigo; 1 min já pesa, 5 min pesam mais que 2 corações.
            Assert.True(idle.DefaultValue < shelter.DefaultValue, "parado à toa tem de pesar mais que a noite no abrigo");
            Assert.True(idle.DefaultValue * 60 < 0);
            Assert.True(idle.DefaultValue * 300 < twoHearts, $"5 min parado somam {idle.DefaultValue * 300:0.###} (precisa passar de −2)");
            Assert.True(idle.Enabled && shelter.Enabled);

            await host.StopAsync(Ct);
        }
        finally
        {
            ModBridge.Ai.AiMotors.DefaultAddress = previousMotor;
            TestUtil.TryDelete(dir);
        }
    }

    // ------------------------------------------------------------------ ajudantes

    /// <summary>Os impactos de um reflexo do projeto (vazio enquanto ele não aparece no aprendizado).</summary>
    private static IReadOnlyList<LearningImpactInfo> ImpactsOf(ProjectHost host, string reflex)
    {
        try
        {
            return host.Learning?.Impacts(reflex) ?? [];
        }
        catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>O manifesto do exemplo tem <c>"requiresAi": true</c> (versão "com IA" de um exemplo de jogo)?</summary>
    private static bool RequiresAi(string projectDirectory)
    {
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(projectDirectory, ScriptProject.ManifestFileName)));
        return json.RootElement.TryGetProperty("requiresAi", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.True;
    }

    private static string NewProject(string name)
    {
        var dir = TestUtil.NewTempDirectory("project-" + name);
        ScriptProject.Create(dir, name);
        return dir;
    }

    private static ProjectHost NewHost(BridgeFixture bridge, string dir, CapturingLog log, bool watch = false) =>
        new(bridge.Client, bridge.Session, new ProjectHostOptions
        {
            ProjectDirectory = dir,
            WatchForChanges = watch,
            PersistState = false,
            Log = log,
        });

    private static GameEvent Interact(string session, string targetId) =>
        new(new Event
        {
            Type = EventTypes.CompanionInteract,
            Session = session,
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Source = new EntityRef { Id = "jogador-teste" },
            Target = new EntityRef { Id = targetId },
        });

    private static string Describe(ProjectBuildResult build) =>
        $"v{build.Version} sucesso={build.Success}{Environment.NewLine}{string.Join(Environment.NewLine, build.Diagnostics)}";

    private static string[] ExpectedKinds(string example) => example switch
    {
        "geral/01-OlaMundo" => ["main"],
        "geral/02-DiaENoite" => ["main", "sync-action"],
        "geral/03-OuvirSons" => ["event"],
        "geral/04-CompanheiroAmigo" => ["main", "event"],
        "geral/05-ContadorDeQuedas" => ["event"],
        "geral/06-GuardaPatrulha" => ["connection", "async-action", "sync-action", "event"],
        "geral/07-AssistenteDeColeta" => ["main", "async-action", "event"],
        "geral/08-ArenaDeOndas" => ["main", "event", "sync-action", "async-action", "connection"],
        "geral/09-GestosNoVr" => ["event"],
        "geral/10-RegrasNoVr" => ["main", "event"],
        "cyberpunk/02-MeusGestosNoVr" => ["main", "event"],
        // As mesmas peças do exemplo em C#.
        _ when example.StartsWith("linguagens/0", StringComparison.Ordinal) && example[12] != '9' =>
            ExpectedKinds("geral/" + example["linguagens/".Length..example.LastIndexOf('-')]),
        _ when example.StartsWith("linguagens/09", StringComparison.Ordinal) => ["main", "brain"],
        _ when example.StartsWith("linguagens/13", StringComparison.Ordinal) => ["main", "event"],
        _ when example.StartsWith("linguagens/1", StringComparison.Ordinal) => ["event"],
        "minecraft/01-Movimentacao" => ["main", "async-action"],
        "minecraft/02-NpcGuarda" => ["main", "connection", "async-action", "sync-action"],
        "minecraft/03-PensarEReagir" => ["main", "event"],
        "minecraft/04-SegundoPlayer" => ["main", "connection", "async-action", "sync-action", "event"],
        "minecraft/05-AcaoReacao" => ["main", "connection", "async-action", "sync-action", "event"],
        "minecraft/05-PlayerIA" => ["main", "connection", "sync-action", "event", "brain", "reflex"],
        "minecraft/06-MemoriaDoParceiro" => ["main", "connection", "async-action", "sync-action", "event"],
        "minecraft/06-MemoriaDoParceiroIA" => ["main", "connection", "async-action", "sync-action", "event", "brain"],
        "skyrim/01-EsperarEAcampar" => ["main", "event"],
        "skyrim/02-PortasEBaus" => ["main", "async-action", "sync-action", "event"],
        "skyrim/03-MagiaDeCura" => ["main", "event"],
        "skyrim/04-CompanheiraDeAventura" => ["main", "connection", "async-action", "sync-action", "event"],
        "skyrim/05-AcaoReacao" => ["main", "sync-action", "event"],
        "skyrim/05-PlayerIA" => ["main", "sync-action", "event", "brain"],
        "skyrim/06-MemoriaDaCompanheira" => ["main", "connection", "async-action", "sync-action", "event"],
        "skyrim/06-MemoriaDaCompanheiraIA" => ["main", "connection", "async-action", "sync-action", "event", "brain"],
        _ => [],
    };

    /// <summary>Principal mínimo: loga o marcador a cada tick e conta os inícios no estado.</summary>
    private static string ProbeScript(string marker) => $$"""
        public sealed class Probe : ModScript
        {
            private const string Marker = "{{marker}}";

            public override Task OnStart(ScriptContext ctx)
            {
                var starts = ctx.State.Increment("starts");
                ctx.Log.Info($"probe start {Marker} starts={starts}");
                return Task.CompletedTask;
            }

            public override Task OnTick(ScriptContext ctx)
            {
                if (ctx.Time.Every("marker", TimeSpan.FromMilliseconds(30)))
                {
                    ctx.Log.Info($"marker:{Marker}");
                }

                return Task.CompletedTask;
            }
        }
        """;
}
