using System.Text.Json;
using ModBridge.Memory;
using ModBridge.Scripting;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Memória de personagem (<c>ctx.Memory</c>) nos hosts, contra o bridge com o mock: grava, para, reabre e lê de volta;
/// sobrevive ao hot reload (mesmas instâncias, sem segurar o assembly antigo); SQLite pelo manifesto; modo antigo.
/// </summary>
[Collection(BridgeCollection.Name)]
public sealed class MemoryProjectTests
{
    // O mock informa o save_id "mock-world" (protocolo 1.3); um bridge antigo cai no padrão "mock-padrao".
    private static readonly string[] s_mockWorlds = ["mock-world", "mock-padrao"];

    private readonly BridgeFixture _bridge;

    public MemoryProjectTests(BridgeFixture bridge)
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
    public async Task Memory_WrittenByScript_SurvivesStopAndRestart()
    {
        var bridge = Bridge;
        var dir = NewProject("memoria");
        var log = new CapturingLog("memoria");
        try
        {
            TestUtil.WriteFile(dir, "Principal/Lembrar.cs", """
                public sealed class Lembrar : ModScript
                {
                    public override Task OnStart(ScriptContext ctx)
                    {
                        var lia = ctx.Memory("Lia");
                        var inicios = lia.GetFact("inicios", 0) + 1;
                        lia.SetFact("inicios", inicios);
                        lia.Remember($"comecei pela vez {inicios}", kind: "inicio", about: ["Steve"]);
                        lia.Adjust("Steve", 0.1, "me ajudou");
                        lia.Met("Steve");
                        var global = ctx.Memory("Lia", global: true);
                        global.SetFact("visto", true);
                        ctx.Log.Info($"lia:inicios={inicios} global={global.IsGlobal} mesma={ReferenceEquals(lia, ctx.Memory("LIA"))}");
                        return Task.CompletedTask;
                    }
                }
                """);

            string world;
            await using (var host = NewHost(bridge, dir, log))
            {
                Assert.Null(host.Memory);
                Assert.True((await host.StartAsync(Ct)).Success);
                Assert.True(await TestUtil.PollAsync(() => log.Contains("lia:inicios=1 global=True mesma=True"), TimeSpan.FromSeconds(5), Ct));
                Assert.NotNull(host.Memory);
                world = host.MemoryWorld;
                Assert.Contains(world, s_mockWorlds);
                await host.StopAsync(Ct);
                Assert.Equal(0, host.ErrorCount);
            }

            var memoryDirectory = Path.Combine(dir, ".state", "memoria");
            var files = Directory.EnumerateFiles(memoryDirectory, "*.json", SearchOption.AllDirectories).ToList();
            Assert.Equal(2, files.Count);
            Assert.Contains(files, f => Path.GetFileName(Path.GetDirectoryName(f)) == MemoryStore.GlobalWorld);
            Assert.Contains(files, f => Path.GetFileName(Path.GetDirectoryName(f)) == world);

            // Parar → Executar de novo (outro host): continua de onde parou.
            await using (var again = NewHost(bridge, dir, log))
            {
                Assert.True((await again.StartAsync(Ct)).Success);
                Assert.True(await TestUtil.PollAsync(() => log.Contains("lia:inicios=2"), TimeSpan.FromSeconds(5), Ct), "memória não lida do disco");
                var store = again.Memory!;
                var list = await store.ListAsync(Ct);
                Assert.Contains(list, i => i is { Name: "Lia", IsGlobal: true, Facts: 1 });
                var info = Assert.Single(list, i => i is { Name: "Lia", IsGlobal: false });
                Assert.Equal(world, info.World);
                Assert.Equal(2, info.Episodes);

                var snapshot = await store.GetSnapshotAsync(world, "Lia", Ct);
                Assert.NotNull(snapshot);
                var steve = Assert.Single(snapshot.Relationships);
                Assert.Equal(0.2, steve.Affinity, 6);
                Assert.Equal(2, steve.Meetings);
                Assert.Equal(["me ajudou", "me ajudou"], steve.Notes);
                Assert.Equal(2, snapshot.Facts["inicios"].GetInt32());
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
    public async Task Memory_SurvivesHotReload_SameInstances_AndDoesNotHoldOldVersions()
    {
        var timeoutToken = TestContext.Current.CancellationToken;
        timeoutToken.ThrowIfCancellationRequested();
        var bridge = Bridge;
        var dir = NewProject("memoria-reload");
        var log = new CapturingLog("memoria-reload");
        try
        {
            TestUtil.WriteFile(dir, "Principal/Probe.cs", ProbeScript("0"));
            var host = NewHost(bridge, dir, log);
            Assert.True((await host.StartAsync(Ct)).Success);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("memoria:0:1:casa=3"), TimeSpan.FromSeconds(5), Ct));
            var store = host.Memory!;
            var world = host.MemoryWorld;
            var lia = store.Get("Lia", world);

            const int reloads = 3;
            for (var i = 1; i <= reloads; i++)
            {
                TestUtil.WriteFile(dir, "Principal/Probe.cs", ProbeScript(i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                Assert.True((await host.ReloadAsync(Ct)).Success);
                Assert.True(
                    await TestUtil.PollAsync(() => log.Contains($"memoria:{i}:{i + 1}:casa=3"), TimeSpan.FromSeconds(5), Ct),
                    $"a memória não passou pela recarga {i}");
                Assert.Same(store, host.Memory);
                Assert.Same(lia, store.Get("lia", world));

                if (i == 1)
                {
                    // Gravou na recarga (antes da versão nova começar).
                    await using var reader = new MemoryStore(new MemoryOptions { Directory = Path.Combine(dir, ".state", "memoria") });
                    var snapshot = await reader.GetSnapshotAsync(world, "Lia", Ct);
                    Assert.NotNull(snapshot);
                    Assert.True(snapshot.Episodes.Count >= 1);
                }
            }

            await host.StopAsync(Ct);
            Assert.Equal(reloads + 1, lia.EpisodeCount);
            await using (var reader = new MemoryStore(new MemoryOptions { Directory = Path.Combine(dir, ".state", "memoria") }))
            {
                Assert.Equal(reloads + 1, (await reader.GetSnapshotAsync(world, "Lia", Ct))!.Episodes.Count);
            }

            await host.DisposeAsync();
            Assert.Null(host.Memory);
            Assert.Equal(0, host.ErrorCount);

            // Os fatos com tipos do script viraram JSON: nada segura as versões antigas.
            var contexts = host.GetUnloadedContexts();
            Assert.Equal(reloads + 1, contexts.Count);
            var alive = await UnloadVerifier.WaitForUnloadAsync(contexts, TimeSpan.FromSeconds(30), Ct);
            Assert.True(alive == 0, $"{alive} de {contexts.Count} AssemblyLoadContexts continuam vivos (vazamento pela memória)");
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task Memory_SqliteFromManifest_RoundTrips()
    {
        var bridge = Bridge;
        var dir = NewProject("memoria-sqlite");
        var log = new CapturingLog("memoria-sqlite");
        try
        {
            File.WriteAllText(Path.Combine(dir, ScriptProject.ManifestFileName), """
                {
                  "formatVersion": 1,
                  "name": "memoria-sqlite",
                  "description": "",
                  "sdkVersion": "0.1",
                  "tickMs": 50,
                  "session": "",
                  "memory": { "storage": "sqlite", "autosaveSeconds": 0.2, "maxEpisodes": 50 }
                }
                """);
            TestUtil.WriteFile(dir, "Principal/Guardar.cs", """
                public sealed class Guardar : ModScript
                {
                    public override Task OnStart(ScriptContext ctx)
                    {
                        var lia = ctx.Memory("Lia");
                        lia.Remember("guardado no SQLite");
                        ctx.Log.Info($"sqlite:{lia.EpisodeCount}");
                        return Task.CompletedTask;
                    }
                }
                """);

            await using (var host = NewHost(bridge, dir, log))
            {
                Assert.True((await host.StartAsync(Ct)).Success);
                Assert.True(await TestUtil.PollAsync(() => log.Contains("sqlite:1"), TimeSpan.FromSeconds(5), Ct));
                var options = host.Memory!.Options;
                Assert.Equal(MemoryStorage.Sqlite, options.Storage);
                Assert.Equal(50, options.MaxEpisodes);
                Assert.Equal(25, options.KeepAfterCompaction);
                Assert.Equal(TimeSpan.FromSeconds(0.2), options.AutosaveDelay);
                Assert.Equal(Path.Combine(dir, ".state", "memoria.db"), host.Memory.Location);
                await host.StopAsync(Ct);
            }

            Assert.True(File.Exists(Path.Combine(dir, ".state", "memoria.db")));
            Assert.False(Directory.Exists(Path.Combine(dir, ".state", "memoria")), "no SQLite não há arquivos JSON");

            await using (var again = NewHost(bridge, dir, log))
            {
                Assert.True((await again.StartAsync(Ct)).Success);
                Assert.True(await TestUtil.PollAsync(() => log.Contains("sqlite:2"), TimeSpan.FromSeconds(5), Ct), "memória não lida do SQLite");
                await again.StopAsync(Ct);
                Assert.Equal(0, again.ErrorCount);
            }
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task ScriptHost_Memory_PersistsUnderScriptsState()
    {
        var bridge = Bridge;
        var dir = TestUtil.NewTempDirectory("scripts-memoria");
        var log = new CapturingLog("scripts-memoria");
        try
        {
            File.WriteAllText(Path.Combine(dir, "Lembra.cs"), """
                public sealed class Lembra : ModScript
                {
                    public override Task OnStart(ScriptContext ctx)
                    {
                        var lia = ctx.Memory("Lia");
                        lia.Remember("modo antigo");
                        ctx.Log.Info($"solto:{lia.EpisodeCount}");
                        return Task.CompletedTask;
                    }
                }
                """);

            for (var run = 1; run <= 2; run++)
            {
                await using var host = new ScriptHost(bridge.Client, bridge.Session, new ScriptHostOptions
                {
                    ScriptsDirectory = dir,
                    WatchForChanges = false,
                    Log = log,
                });
                await host.StartAsync(Ct);
                var expected = $"solto:{run}";
                Assert.True(await TestUtil.PollAsync(() => log.Contains(expected), TimeSpan.FromSeconds(5), Ct), $"esperava {expected}");
                Assert.Contains(host.MemoryWorld, s_mockWorlds);
                await host.StopAsync(Ct);
                Assert.Equal(0, host.ErrorCount);
            }

            Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(dir, ".state", "memoria"), "*.json", SearchOption.AllDirectories));
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    // ------------------------------------------------------------------ ajudantes

    internal static string NewProject(string name)
    {
        var dir = TestUtil.NewTempDirectory("project-" + name);
        ScriptProject.Create(dir, name);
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

    /// <summary>Principal que lembra a versão e grava um fato com um record do próprio script.</summary>
    private static string ProbeScript(string marker) => $$"""
        public sealed record Casa(int X, int Y);

        public sealed class Probe : ModScript
        {
            private const string Marker = "{{marker}}";

            public override Task OnStart(ScriptContext ctx)
            {
                var lia = ctx.Memory("Lia");
                lia.Remember("versão " + Marker);
                lia.SetFact("casa", new Casa(1, 2));
                var casa = lia.GetFact<Casa>("casa");
                ctx.Log.Info($"memoria:{Marker}:{lia.EpisodeCount}:casa={casa!.X + casa.Y}");
                return Task.CompletedTask;
            }
        }
        """;
}

/// <summary>Seção <c>"memory"</c> do manifesto (sem bridge).</summary>
public sealed class MemoryManifestTests
{
    [Fact]
    public void MemorySection_IsParsed_KeptOnSave_AndBecomesStoreOptions()
    {
        var dir = MemoryProjectTests.NewProject("manifesto-memoria");
        try
        {
            var manifestPath = Path.Combine(dir, ScriptProject.ManifestFileName);
            File.WriteAllText(manifestPath, """
                {
                  "formatVersion": 1,
                  "name": "manifesto-memoria",
                  "description": "",
                  "sdkVersion": "0.1",
                  "tickMs": 50,
                  "session": "",
                  "Memory": { "storage": "SQLite", "autosaveSeconds": 1.5, "maxEpisodes": 40 },
                  "requiresAi": true,
                  "extra": { "a": 1 }
                }
                """);

            var project = ScriptProject.Load(dir);
            var memory = project.Manifest.Memory;
            Assert.Equal(MemoryStorage.Sqlite, memory.Storage);
            Assert.Equal(1.5, memory.AutosaveSeconds);
            Assert.Equal(40, memory.MaxEpisodes);
            Assert.Equal(20, memory.KeepAfterCompaction);

            var options = project.CreateMemoryOptions();
            Assert.Equal(Path.Combine(project.Directory, ".state", "memoria"), options.Directory);
            Assert.Equal(Path.Combine(project.Directory, ".state", "memoria.db"), options.DatabasePath);
            Assert.Equal(TimeSpan.FromSeconds(1.5), options.AutosaveDelay);
            Assert.Equal(MemoryStorage.Sqlite, options.Storage);

            // Salvar o manifesto (ex.: mudar o tick no Studio) mantém a memória e o que o host não conhece.
            project.Manifest = project.Manifest with { TickMs = 100 };
            project.SaveManifest();
            using (var doc = JsonDocument.Parse(File.ReadAllText(manifestPath)))
            {
                var root = doc.RootElement;
                Assert.Equal(100, root.GetProperty("tickMs").GetInt32());
                Assert.Equal("sqlite", root.GetProperty("memory").GetProperty("storage").GetString());
                Assert.Equal(40, root.GetProperty("memory").GetProperty("maxEpisodes").GetInt32());
                Assert.True(root.GetProperty("requiresAi").GetBoolean());
                Assert.Equal(1, root.GetProperty("extra").GetProperty("a").GetInt32());
            }

            Assert.Equal(MemoryStorage.Sqlite, ScriptProject.Load(dir).Manifest.Memory.Storage);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public void NoMemorySection_UsesDefaults_AndIsOnlyWrittenWhenChanged()
    {
        var dir = MemoryProjectTests.NewProject("manifesto-padrao");
        try
        {
            var project = ScriptProject.Load(dir);
            Assert.Equal(ProjectMemorySettings.Default, project.Manifest.Memory);
            Assert.Equal(MemoryStorage.Json, project.Manifest.Memory.Storage);
            Assert.Equal(3.0, project.Manifest.Memory.AutosaveSeconds);
            Assert.Equal(300, project.Manifest.Memory.MaxEpisodes);

            project.SaveManifest();
            Assert.DoesNotContain("\"memory\"", File.ReadAllText(project.ManifestPath), StringComparison.Ordinal);

            project.Manifest = project.Manifest with { Memory = new ProjectMemorySettings { Storage = MemoryStorage.Sqlite } };
            project.SaveManifest();
            var reloaded = ScriptProject.Load(dir);
            Assert.Equal(MemoryStorage.Sqlite, reloaded.Manifest.Memory.Storage);
            Assert.Equal(300, reloaded.Manifest.Memory.MaxEpisodes);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Theory]
    [InlineData("{ \"storage\": \"xml\" }")]
    [InlineData("{ \"maxEpisodes\": 0 }")]
    [InlineData("{ \"autosaveSeconds\": -1 }")]
    [InlineData("3")]
    public void InvalidMemorySection_FailsToLoad(string section)
    {
        var dir = MemoryProjectTests.NewProject("manifesto-invalido");
        try
        {
            File.WriteAllText(
                Path.Combine(dir, ScriptProject.ManifestFileName),
                "{ \"formatVersion\": 1, \"name\": \"x\", \"memory\": " + section + " }");
            var ex = Assert.Throws<InvalidDataException>(() => ScriptProject.Load(dir));
            Assert.Contains("memory", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public void NewProject_HasGitIgnoreForState()
    {
        var dir = MemoryProjectTests.NewProject("gitignore");
        try
        {
            var gitignore = Path.Combine(dir, ".gitignore");
            Assert.True(File.Exists(gitignore));
            Assert.Contains(".state/", File.ReadAllText(gitignore), StringComparison.Ordinal);
            Assert.Empty(ScriptProject.Load(dir).GetSourceFiles());
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }
}
