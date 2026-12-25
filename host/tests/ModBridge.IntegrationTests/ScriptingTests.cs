using System.Diagnostics;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Scripts reais (exemplos, hot reload, descarga de ALC) contra o bridge com o mock.</summary>
[Collection(BridgeCollection.Name)]
public sealed class ScriptingTests
{
    private readonly BridgeFixture _bridge;

    public ScriptingTests(BridgeFixture bridge)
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
    public async Task ExampleScripts_RunAgainstMock_WithoutErrors()
    {
        var bridge = Bridge;
        var source = TestUtil.ExampleScriptsDirectory;
        Assert.True(Directory.Exists(source), $"scripts de exemplo não copiados para {source}");
        var dir = TestUtil.NewTempDirectory("examples");
        TestUtil.CopyDirectory(source, dir);
        var log = new CapturingLog("examples");
        var errors = new List<string>();
        try
        {
            await using var host = new ScriptHost(bridge.Client, bridge.Session, new ScriptHostOptions
            {
                ScriptsDirectory = dir,
                WatchForChanges = false,
                Log = log,
            });
            host.ScriptError += (_, e) =>
            {
                lock (errors)
                {
                    errors.Add($"{e.Script} {e.Phase}: {e.ExceptionType}: {e.Message}");
                }
            };

            await host.StartAsync(Ct);
            var names = host.LoadedScripts.Select(s => s.Name).ToList();
            Assert.Contains("ProtagonistDemo", names);
            Assert.Contains("CompanionDemo", names);
            Assert.Contains("WorldDemo", names);

            using var run = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var pump = host.PumpEventsAsync(null, null, run.Token);
            await host.RunTickLoopAsync(TimeSpan.FromMilliseconds(50), maxTicks: 100, Ct);
            run.Cancel();
            await pump;
            await host.StopAsync(Ct);

            Assert.True(
                host.ErrorCount == 0,
                $"erros de script: {host.ErrorCount}{Environment.NewLine}{string.Join(Environment.NewLine, errors)}"
                + $"{Environment.NewLine}{string.Join(Environment.NewLine, log.Errors)}");
            Assert.True(log.Contains("ProtagonistDemo v1"), "o ProtagonistDemo deveria ter logado o início");
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task HotReload_NewBehaviorUnderOneSecond_AndStateCarriesOver()
    {
        var bridge = Bridge;
        var dir = TestUtil.NewTempDirectory("hot");
        var file = Path.Combine(dir, "Probe.cs");
        var log = new CapturingLog("hot");
        try
        {
            await File.WriteAllTextAsync(file, ProbeScript("v1"), Ct);
            await using var host = new ScriptHost(bridge.Client, bridge.Session, new ScriptHostOptions
            {
                ScriptsDirectory = dir,
                WatchForChanges = true,
                Log = log,
            });
            await host.StartAsync(Ct);

            using var run = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var ticks = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(50), 0, run.Token);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("marker:v1"), TimeSpan.FromSeconds(5), Ct), "v1 não rodou");

            // Aquece o caminho de recarga (o primeiro Emit depois da carga inicial ainda JITa partes do Roslyn).
            await File.WriteAllTextAsync(file, ProbeScript("warm"), Ct);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("marker:warm"), TimeSpan.FromSeconds(10), Ct), "recarga de aquecimento não aconteceu");

            var reloaded = new TaskCompletionSource<ScriptLoadedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.ScriptLoaded += (_, e) =>
            {
                if (e.Version >= 3)
                {
                    reloaded.TrySetResult(e);
                }
            };

            var sw = Stopwatch.StartNew();
            await File.WriteAllTextAsync(file, ProbeScript("v2"), Ct);
            var sawV2 = await TestUtil.PollAsync(() => log.Contains("marker:v2"), TimeSpan.FromSeconds(5), Ct, TimeSpan.FromMilliseconds(5));
            sw.Stop();

            Assert.True(sawV2, "v2 não entrou no ar");
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"salvar → novo comportamento levou {sw.Elapsed.TotalMilliseconds:0} ms (meta < 1000 ms)");
            var info = await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(2), Ct);
            Assert.True(info.IsReload);
            Assert.True(log.Contains("starts=3"), "o estado (contador de inícios) deveria ter passado pelas recargas");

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
    public async Task CompileError_KeepsPreviousVersionRunning()
    {
        var bridge = Bridge;
        var dir = TestUtil.NewTempDirectory("broken");
        var file = Path.Combine(dir, "Probe.cs");
        var log = new CapturingLog("broken");
        try
        {
            await File.WriteAllTextAsync(file, ProbeScript("ok"), Ct);
            await using var host = new ScriptHost(bridge.Client, bridge.Session, new ScriptHostOptions
            {
                ScriptsDirectory = dir,
                WatchForChanges = false,
                Log = log,
            });
            var failures = new List<ScriptCompileFailedEventArgs>();
            host.CompileFailed += (_, e) => failures.Add(e);
            await host.StartAsync(Ct);

            await File.WriteAllTextAsync(file, "public sealed class Probe : IModScript { quebrado }", Ct);
            var swapped = await host.ReloadAsync(file, ct: Ct);

            Assert.False(swapped);
            var failure = Assert.Single(failures);
            Assert.Contains(failure.Diagnostics, d => d.Severity == ScriptDiagnosticSeverity.Error && d.Line == 1 && d.Column > 1);
            Assert.Equal(1, Assert.Single(host.LoadedScripts).Version);

            host.Tick();
            Assert.True(await TestUtil.PollAsync(() => log.Contains("marker:ok"), TimeSpan.FromSeconds(5), Ct));
            await host.StopAsync(Ct);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact(Timeout = 300_000)]
    public async Task HundredReloads_UnloadAllContexts_AndMemoryStaysBounded()
    {
        // Ct é TestContext.Current.CancellationToken; referência direta para o analisador (xUnit1069).
        var timeoutToken = TestContext.Current.CancellationToken;
        timeoutToken.ThrowIfCancellationRequested();
        var bridge = Bridge;
        var dir = TestUtil.NewTempDirectory("reload100");
        var file = Path.Combine(dir, "Probe.cs");
        var log = new CapturingLog("reload100", echo: false);
        try
        {
            await File.WriteAllTextAsync(file, ProbeScript("0"), Ct);
            var host = new ScriptHost(bridge.Client, bridge.Session, new ScriptHostOptions
            {
                ScriptsDirectory = dir,
                WatchForChanges = false,
                Log = log,
            });
            await host.StartAsync(Ct);

            long baseline = 0;
            for (var i = 1; i <= 100; i++)
            {
                await File.WriteAllTextAsync(file, ProbeScript(i.ToString(System.Globalization.CultureInfo.InvariantCulture)), Ct);
                Assert.True(await host.ReloadAsync(file, ct: Ct), $"recarga {i} falhou");
                host.Tick();
                await Task.Delay(5, Ct);
                if (i == 10)
                {
                    await UnloadVerifier.WaitForUnloadAsync(host.GetUnloadedContexts(), TimeSpan.FromSeconds(5), Ct);
                    baseline = GC.GetTotalMemory(forceFullCollection: true);
                }
            }

            Assert.Equal(100, host.ReloadCount);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("starts=101"), TimeSpan.FromSeconds(5), Ct), "o estado deveria ter passado pelas 100 recargas");
            await host.StopAsync(Ct);
            await host.DisposeAsync();

            var contexts = host.GetUnloadedContexts();
            Assert.Equal(101, contexts.Count);
            var alive = await UnloadVerifier.WaitForUnloadAsync(contexts, TimeSpan.FromSeconds(30), Ct);
            Assert.True(alive == 0, $"{alive} de {contexts.Count} AssemblyLoadContexts continuam vivos (vazamento no hot reload)");

            var after = GC.GetTotalMemory(forceFullCollection: true);
            var growthMb = (after - baseline) / (1024.0 * 1024.0);
            Assert.True(growthMb < 64, $"memória cresceu {growthMb:0.0} MB entre a recarga 10 e o fim");
            Assert.Equal(0, host.ErrorCount);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    /// <summary>Script mínimo: loga o marcador a cada tick e conta os inícios no estado.</summary>
    private static string ProbeScript(string marker) => $$"""
        using ModBridge.Scripting;

        public sealed class Probe : IModScript
        {
            private const string Marker = "{{marker}}";

            public Task OnStart(ScriptContext ctx)
            {
                var starts = ctx.State.Increment("starts");
                ctx.Log.Info($"probe start {Marker} starts={starts}");
                return Task.CompletedTask;
            }

            public Task OnTick(ScriptContext ctx)
            {
                if (ctx.Time.Every("marker", TimeSpan.FromMilliseconds(40)))
                {
                    ctx.Log.Info($"marker:{Marker}");
                }

                ctx.State.Set("last_tick", ctx.Time.TickCount);
                return Task.CompletedTask;
            }
        }
        """;
}
