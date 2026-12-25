using System.Text.Json;
using ModBridge.Memory;
using ModBridge.Scripting;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Nativos (projetos prontos do app) sem o bridge: catálogo (<see cref="NativeProjects.List"/>), vínculo de um projeto vazio
/// (<c>"nativeRef"</c>), opções sem código (<see cref="ScriptOptions"/>, <c>"optionValues"</c>) e "tornar seu"
/// (<see cref="NativeProjects.Fork"/>), tudo em pastas temporárias com um nativo de teste.
/// </summary>
public sealed class NativeProjectsTests
{
    internal const string NativeId = "parceiro-teste";

    [Fact]
    public void Catalog_ListsOnlyFoldersWithNativeSection_SortedByTitle()
    {
        using var env = new NativeEnv();
        TestUtil.WriteFile(env.NativesRoot, "sem-secao/modbridge.project.json", """{ "formatVersion": 1, "name": "Sem seção" }""");
        TestUtil.WriteFile(env.NativesRoot, "outro/modbridge.project.json", """
            { "formatVersion": 1, "name": "Outro", "native": { "id": "a-outro", "title": "Aaa outro", "version": "1.0" } }
            """);
        TestUtil.WriteFile(env.NativesRoot, "ruim/modbridge.project.json", """{ "name": "x", "native": { "id": "../fora" } }""");

        var list = NativeProjects.List(env.NativesRoot);

        Assert.Equal(new[] { "a-outro", NativeId }, list.Select(n => n.Info.Id).ToArray());
        var native = list[1];
        Assert.Equal("Parceiro de teste", native.Info.Title);
        Assert.Equal("Nativo de teste", native.Info.Description);
        Assert.Equal("0.3.6", native.Info.Version);
        Assert.True(native.Info.RequiresAi);
        Assert.Equal(1, native.FileCount);
        Assert.Equal(Path.Combine(env.NativesRoot, NativeId), native.Directory);
        Assert.Equal(5, native.Options.Count); // o item sem "key" é pulado

        var other = list[0];
        Assert.False(other.Info.RequiresAi);
        Assert.Equal(Path.Combine(env.NativesRoot, "outro"), other.Directory); // id ≠ nome da pasta: achado pela seção

        Assert.NotNull(NativeProjects.Find("PARCEIRO-TESTE", env.NativesRoot));
        Assert.NotNull(NativeProjects.Find("a-outro", env.NativesRoot));
        Assert.Null(NativeProjects.Find("nao-existe", env.NativesRoot));
        Assert.Null(NativeProjects.Find("../fora", env.NativesRoot));
        Assert.Empty(NativeProjects.List(Path.Combine(env.NativesRoot, "pasta-que-nao-existe")));
        Assert.False(NativeProjects.IsValidId("../x"));
        Assert.False(NativeProjects.IsValidId(".oculto"));
        Assert.True(NativeProjects.IsValidId("parceiro-ia"));
    }

    [Fact]
    public void Titles_per_game_come_from_the_manifest()
    {
        using var env = new NativeEnv();
        TestUtil.WriteFile(env.NativesRoot, "por-jogo/modbridge.project.json", """
            { "name": "x", "native": { "id": "por-jogo", "title": "Parceiro", "titles": { "Skyrim": " Companheira ", "minecraft": "Parceiro", "vrchat": 3, "outro": " " } } }
            """);

        var info = NativeProjects.Find("por-jogo", env.NativesRoot)!.Info;

        Assert.Equal("Companheira", info.TitleFor("skyrim"));
        Assert.Equal("Parceiro", info.TitleFor("minecraft"));
        Assert.Equal("Parceiro", info.TitleFor("vrchat")); // valor que não é texto: vale o título geral
        Assert.Equal("Parceiro", info.TitleFor(null));
        Assert.Equal(2, info.Titles.Count);
        Assert.Empty(NativeProjects.Find(NativeId, env.NativesRoot)!.Info.Titles);
    }

    [Fact]
    public void Link_EmptyProject_UsesNativeSourcesStateAndSections()
    {
        using var env = new NativeEnv();
        var project = env.NewProject("vinculado");
        Assert.True(NativeProjects.IsEmpty(project));

        var native = NativeProjects.Link(project, NativeId);

        Assert.Equal(NativeId, native.Info.Id);
        Assert.True(project.IsLinked);
        Assert.False(NativeProjects.IsEmpty(project));
        Assert.Null(project.NativeError);
        Assert.Equal(NativeId, project.NativeRef);
        Assert.Equal(native.Directory, project.SourceDirectory);
        var sources = project.GetSourceFiles();
        Assert.Single(sources);
        Assert.StartsWith(native.Directory, sources[0], StringComparison.OrdinalIgnoreCase);
        Assert.Empty(project.GetOwnSourceFiles());

        var state = NativeProjects.StateDirectoryFor(NativeId, env.DataRoot);
        Assert.Equal(Path.Combine(env.DataRoot, NativeId, ".state"), state);
        Assert.Equal(state, project.StateDirectory);
        Assert.StartsWith(state, project.MemoryDirectory, StringComparison.OrdinalIgnoreCase);

        // tickMs, "ai" e "memory" vêm do nativo (o projeto vazio não tem as seções).
        Assert.Equal(40, project.Manifest.TickMs);
        Assert.Equal("rapido", project.Manifest.Ai.DefaultProfile);
        Assert.Equal(MemoryStorage.Sqlite, project.Manifest.Memory.Storage);

        // No disco: só o vínculo (as seções herdadas ficam no nativo, nem depois de gravar de novo).
        project.SaveManifest();
        using (var doc = ReadManifest(project.Directory))
        {
            Assert.Equal(NativeId, doc.RootElement.GetProperty("nativeRef").GetString());
            Assert.False(doc.RootElement.TryGetProperty("ai", out _));
            Assert.False(doc.RootElement.TryGetProperty("memory", out _));
            Assert.Equal("vinculado", doc.RootElement.GetProperty("name").GetString());
        }

        // Relido do disco: o mesmo.
        var again = ScriptProject.Load(project.Directory, env.NativesRoot, env.DataRoot);
        Assert.True(again.IsLinked);
        Assert.Equal(native.Directory, again.SourceDirectory);
        Assert.Equal("rapido", again.Manifest.Ai.DefaultProfile);

        // Desvincular: volta a ser vazio.
        NativeProjects.Unlink(again);
        Assert.False(again.IsLinked);
        Assert.Equal(again.Directory, again.SourceDirectory);
        Assert.Empty(again.GetSourceFiles());
        Assert.Equal(Path.Combine(again.Directory, ".state"), again.StateDirectory);
        Assert.True(NativeProjects.IsEmpty(again));
    }

    [Fact]
    public void Link_RefusesProjectWithCode_AndUnknownNative()
    {
        using var env = new NativeEnv();
        var withCode = env.NewProject("com-codigo");
        TestUtil.WriteFile(withCode.Directory, "Principal/Meu.cs", "public sealed class Meu : ModScript { }");
        var refused = Assert.Throws<InvalidOperationException>(() => NativeProjects.Link(withCode, NativeId));
        Assert.Contains("vazio", refused.Message, StringComparison.Ordinal);
        Assert.False(ScriptProject.Load(withCode.Directory, env.NativesRoot, env.DataRoot).IsLinked);

        var empty = env.NewProject("vazio");
        Assert.Throws<InvalidOperationException>(() => NativeProjects.Link(empty, "nao-existe"));
        Assert.Throws<ArgumentException>(() => NativeProjects.Link(empty, "../fora"));
        Assert.Throws<ArgumentException>(() => empty.SetManifestProperty("nativeRef", JsonSerializer.SerializeToElement(NativeId)));
        Assert.Throws<InvalidOperationException>(() => NativeProjects.Fork(empty));
    }

    [Fact]
    public void Replace_KeepsAFullCopy_ThenUsesTheNative_WithOptionsAndMemoryOfTheSameOrigin()
    {
        using var env = new NativeEnv();
        var project = env.NewProject("meu");
        NativeProjects.Link(project, NativeId);
        NativeProjects.Fork(project);
        TestUtil.WriteFile(project.Directory, "Principal/Meu.cs", "public sealed class Meu : ModScript { }");
        TestUtil.WriteFile(project.Directory, ".state/memoria/nomes.json", "{\"dono\":1}");
        TestUtil.WriteFile(project.Directory, ".git/HEAD", "ref");
        project = ScriptProject.Load(project.Directory, env.NativesRoot, env.DataRoot);

        Assert.Throws<InvalidOperationException>(() => ProjectReplacement.WithNative(project, "nao-existe"));
        Assert.True(File.Exists(Path.Combine(project.Directory, "Principal", "Meu.cs"))); // recusou antes de mexer

        var result = ProjectReplacement.WithNative(project, NativeId);

        Assert.True(project.IsLinked);
        Assert.Equal("meu", project.Manifest.Name);
        Assert.Null(project.NativeOrigin);
        Assert.Empty(project.GetOwnSourceFiles());
        Assert.True(File.Exists(Path.Combine(project.Directory, ".git", "HEAD"))); // o histórico não é tocado
        Assert.True(result.StateBrought);
        Assert.True(File.Exists(Path.Combine(project.StateDirectory, "memoria", "nomes.json")));

        var old = ScriptProject.Load(result.BackupDirectory, env.NativesRoot, env.DataRoot);
        Assert.False(old.IsLinked);
        Assert.Contains(old.GetOwnSourceFiles(), f => f.EndsWith("Meu.cs", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(old.Directory, ".state", "memoria", "nomes.json")));

        // Outro projeto: o nativo já tem memória nos dados, que não é sobrescrita.
        var other = env.NewProject("outro");
        TestUtil.WriteFile(other.Directory, "Principal/Outro.cs", "public sealed class Outro : ModScript { }");
        TestUtil.WriteFile(other.Directory, ".state/memoria/nomes.json", "{\"dono\":2}");
        var second = ProjectReplacement.WithNative(other, NativeId);
        Assert.False(second.StateBrought);
        Assert.True(second.StateLeftBehind);
        Assert.Contains("1", File.ReadAllText(Path.Combine(other.StateDirectory, "memoria", "nomes.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void Replace_WithACopyOfAnotherProject_KeepsTheName()
    {
        using var env = new NativeEnv();
        var source = env.NewProject("exemplo");
        TestUtil.WriteFile(source.Directory, "Principal/Ex.cs", "public sealed class Ex : ModScript { }");
        var mine = env.NewProject("meu");
        TestUtil.WriteFile(mine.Directory, "Principal/Meu.cs", "public sealed class Meu : ModScript { }");

        var backup = ProjectReplacement.WithCopyOf(mine, source.Directory);

        var now = ScriptProject.Load(mine.Directory, env.NativesRoot, env.DataRoot);
        Assert.Equal("meu", now.Manifest.Name);
        Assert.EndsWith("Ex.cs", Assert.Single(now.GetOwnSourceFiles()), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(backup, "Principal", "Meu.cs")));
    }

    [Fact]
    public void MissingNative_IsReported_AndSourcesFallBackToProject()
    {
        using var env = new NativeEnv();
        var project = env.NewProject("orfao");
        NativeProjects.Link(project, NativeId);

        // O mesmo projeto num "app" sem esse nativo.
        var emptyNatives = Path.Combine(env.Root, "outros-nativos");
        Directory.CreateDirectory(emptyNatives);
        var orphan = ScriptProject.Load(project.Directory, emptyNatives, env.DataRoot);

        Assert.True(orphan.IsLinked);
        Assert.Null(orphan.Native);
        Assert.NotNull(orphan.NativeError);
        Assert.Contains(NativeId, orphan.NativeError, StringComparison.Ordinal);
        Assert.Equal(orphan.Directory, orphan.SourceDirectory);
        Assert.Equal(NativeProjects.StateDirectoryFor(NativeId, env.DataRoot), orphan.StateDirectory); // a memória continua a mesma
    }

    [Fact]
    public void Options_FromNative_ValidateNormalizeSaveAndRead()
    {
        using var env = new NativeEnv();
        var project = env.NewProject("opcoes");
        NativeProjects.Link(project, NativeId);

        var definitions = project.OptionDefinitions;
        Assert.Equal(new[] { "nome", "raio", "fator", "falante", "humor" }, definitions.Select(d => d.Key).ToArray());
        Assert.Equal(new[] { "string", "int", "double", "bool", "choice" }, definitions.Select(d => d.Type).ToArray());
        var raio = definitions[1];
        Assert.Equal((double?)4, raio.Min);
        Assert.Equal((double?)64, raio.Max);
        Assert.Equal("Raio de busca", raio.Label);
        Assert.Equal("fator", definitions[2].Label); // sem label = a chave
        var humor = definitions[4];
        Assert.Equal(new[] { "alegre", "sério", "bravo" }, humor.Choices.Select(c => c.Value).ToArray());
        Assert.Equal("Bravo", humor.Choices[2].Label);

        // Padrões do manifesto do nativo.
        var options = project.Options;
        Assert.Equal("Bia", options.Get<string>("nome"));
        Assert.Equal("Bia", options.Get<string>("NOME"));
        Assert.Equal(16, options.Get<int>("raio"));
        Assert.Equal(16L, options.Get<long>("raio"));
        Assert.Equal(0.5, options.Get<double>("fator"));
        Assert.True(options.Get<bool>("falante"));
        Assert.Equal("alegre", options.Get<string>("humor"));
        Assert.True(options.Has("nome"));
        Assert.False(options.IsSet("nome"));
        Assert.False(options.Has("inexistente"));
        Assert.Equal(7, options.Get("inexistente", 7));
        Assert.Throws<KeyNotFoundException>(() => options.Get<int>("inexistente"));
        Assert.Throws<InvalidCastException>(() => options.Get<int>("nome"));
        Assert.False(options.TryGet<int>("nome", out _));
        var before = project.OptionsFingerprint;

        // Valores em texto são normalizados pelo tipo; choice sem diferença de maiúsculas.
        project.SetOptionValues(Changes(
            ("nome", "Lia"),
            ("raio", "32"),
            ("fator", "1,5"),
            ("falante", "não"),
            ("humor", "BRAVO")));
        options = project.Options;
        Assert.Equal("Lia", options.Get<string>("nome"));
        Assert.Equal(32, options.Get<int>("raio"));
        Assert.Equal(1.5, options.Get<double>("fator"));
        Assert.False(options.Get<bool>("falante"));
        Assert.Equal("bravo", options.Get<string>("humor"));
        Assert.True(options.IsSet("nome"));
        Assert.NotEqual(before, project.OptionsFingerprint);

        using (var doc = ReadManifest(project.Directory))
        {
            var values = doc.RootElement.GetProperty("optionValues");
            Assert.Equal(JsonValueKind.Number, values.GetProperty("raio").ValueKind);
            Assert.Equal(32, values.GetProperty("raio").GetInt32());
            Assert.Equal("bravo", values.GetProperty("humor").GetString());
            Assert.Equal(JsonValueKind.False, values.GetProperty("falante").ValueKind);
            Assert.Equal(NativeId, doc.RootElement.GetProperty("nativeRef").GetString()); // continua vinculado
        }

        // Inválido: nada é gravado.
        Assert.Throws<ArgumentException>(() => project.SetOptionValues(Changes(("raio", "100"))));
        Assert.Throws<ArgumentException>(() => project.SetOptionValues(Changes(("humor", "triste"))));
        Assert.Throws<ArgumentException>(() => project.SetOptionValues(Changes(("desconhecida", "x"))));
        Assert.Throws<ArgumentException>(() => project.SetOptionValues(Changes(("raio", "2,5"))));
        Assert.Equal(32, ScriptProject.Load(project.Directory, env.NativesRoot, env.DataRoot).Options.Get<int>("raio"));

        // Nulo volta ao padrão.
        project.SetOptionValues(new Dictionary<string, JsonElement?> { ["nome"] = null });
        Assert.Equal("Bia", project.Options.Get<string>("nome"));
        Assert.False(project.Options.IsSet("nome"));
        Assert.Equal(32, project.Options.Get<int>("raio"));
    }

    [Fact]
    public void Options_DeclaredInOwnManifest_WithoutNative()
    {
        using var env = new NativeEnv();
        var project = env.NewProject("proprio");
        Assert.Empty(ScriptOptions.Empty.Definitions);
        Assert.False(ScriptOptions.Empty.Has("qualquer"));
        Assert.Empty(project.OptionDefinitions);

        using (var options = JsonDocument.Parse("""[ { "key": "volume", "type": "double", "default": 0.8, "min": 0, "max": 1 } ]"""))
        {
            project.SetManifestProperty(ScriptProject.OptionsProperty, options.RootElement);
        }

        project.SaveManifest();
        var loaded = ScriptProject.Load(project.Directory);
        Assert.Equal("volume", Assert.Single(loaded.OptionDefinitions).Key);
        Assert.Equal(0.8, loaded.Options.Get<double>("volume"));
        loaded.SetOptionValues(Changes(("volume", "0.25")));
        Assert.Equal(0.25, ScriptProject.Load(project.Directory).Options.Get<double>("volume"));
        Assert.Throws<ArgumentException>(() => loaded.SetOptionValues(Changes(("volume", "2"))));
    }

    [Fact]
    public void Fork_CopiesFilesAndState_AndMergesManifest()
    {
        using var env = new NativeEnv();
        var project = env.NewProject("meu-parceiro");
        NativeProjects.Link(project, NativeId);
        project.SetOptionValues(Changes(("nome", "Lia")));

        // Estado/memória do vinculado (pasta de dados) e um arquivo do usuário que já existe no projeto.
        var state = NativeProjects.StateDirectoryFor(NativeId, env.DataRoot);
        TestUtil.WriteFile(state, "state.json", """{ "x": 1 }""");
        TestUtil.WriteFile(state, "memoria/_global/Lia.json", "{}");
        TestUtil.WriteFile(project.Directory, "LEIAME.md", "meu leiame");

        var result = NativeProjects.Fork(project);

        Assert.Equal(NativeId, result.Id);
        Assert.Equal("0.3.6", result.Version);
        Assert.Contains("Principal/NativeProbe.cs", result.Copied);
        Assert.DoesNotContain(ScriptProject.ManifestFileName, result.Copied);
        Assert.Contains("LEIAME.md", result.Skipped);
        Assert.True(result.StateCopied);

        var dir = project.Directory;
        Assert.True(File.Exists(Path.Combine(dir, "Principal", "NativeProbe.cs")));
        Assert.Equal("meu leiame", File.ReadAllText(Path.Combine(dir, "LEIAME.md")));
        Assert.True(File.Exists(Path.Combine(dir, ".state", "state.json")));
        Assert.True(File.Exists(Path.Combine(dir, ".state", "memoria", "_global", "Lia.json")));
        Assert.True(File.Exists(Path.Combine(state, "state.json"))); // copiado, não movido

        // Agora é um projeto comum: código e estado do próprio projeto.
        Assert.False(project.IsLinked);
        Assert.Null(project.Native);
        Assert.Equal(new NativeOrigin(NativeId, "0.3.6"), project.NativeOrigin);
        Assert.Equal(dir, project.SourceDirectory);
        Assert.Equal(Path.Combine(dir, ".state"), project.StateDirectory);
        Assert.All(project.GetSourceFiles(), f => Assert.StartsWith(dir, f, StringComparison.OrdinalIgnoreCase));

        using (var doc = ReadManifest(dir))
        {
            var root = doc.RootElement;
            Assert.False(root.TryGetProperty("nativeRef", out _));
            Assert.False(root.TryGetProperty("native", out _));
            Assert.Equal(NativeId, root.GetProperty("nativeOrigin").GetProperty("id").GetString());
            Assert.Equal("0.3.6", root.GetProperty("nativeOrigin").GetProperty("version").GetString());
            Assert.Equal("meu-parceiro", root.GetProperty("name").GetString());
            Assert.Equal(40, root.GetProperty("tickMs").GetInt32());
            Assert.Equal("rapido", root.GetProperty("ai").GetProperty("defaultProfile").GetString());
            Assert.True(root.TryGetProperty("memory", out _));
            Assert.Equal(JsonValueKind.Array, root.GetProperty("options").ValueKind);
            Assert.True(root.GetProperty("requiresAi").GetBoolean());
            Assert.Equal("Lia", root.GetProperty("optionValues").GetProperty("nome").GetString());
        }

        // Relido: as opções agora vêm do próprio manifesto, com os valores que já tinha.
        var loaded = ScriptProject.Load(dir);
        Assert.False(loaded.IsLinked);
        Assert.Equal("Lia", loaded.Options.Get<string>("nome"));
        Assert.Equal(16, loaded.Options.Get<int>("raio"));
        Assert.Equal(MemoryStorage.Sqlite, loaded.Manifest.Memory.Storage);
        Assert.Throws<InvalidOperationException>(() => NativeProjects.Fork(loaded));
    }

    // ------------------------------------------------------------------ ajudantes

    internal static IEnumerable<KeyValuePair<string, JsonElement?>> Changes(params (string Key, string Value)[] values) =>
        values.Select(v => new KeyValuePair<string, JsonElement?>(v.Key, JsonSerializer.SerializeToElement(v.Value)));

    private static JsonDocument ReadManifest(string directory) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, ScriptProject.ManifestFileName)));

    /// <summary>Pastas temporárias: nativos (com o nativo de teste), dados dos vinculados e projetos.</summary>
    internal sealed class NativeEnv : IDisposable
    {
        public NativeEnv(string? probeScript = null, bool withSections = true)
        {
            Root = TestUtil.NewTempDirectory("nativos");
            NativesRoot = Path.Combine(Root, "app-nativos");
            DataRoot = Path.Combine(Root, "dados-nativos");
            ProjectsRoot = Path.Combine(Root, "projetos");
            Directory.CreateDirectory(ProjectsRoot);
            WriteNative(probeScript, withSections);
        }

        public string Root { get; }

        public string NativesRoot { get; }

        public string DataRoot { get; }

        public string ProjectsRoot { get; }

        public string NativeDirectory => Path.Combine(NativesRoot, NativeId);

        public ScriptProject NewProject(string name)
        {
            ScriptProject.Create(Path.Combine(ProjectsRoot, name), name);
            return ScriptProject.Load(Path.Combine(ProjectsRoot, name), NativesRoot, DataRoot);
        }

        public void Dispose() => TestUtil.TryDelete(Root);

        private void WriteNative(string? probeScript, bool withSections)
        {
            var sections = withSections
                ? """
                  "memory": { "storage": "sqlite" },
                  "ai": { "defaultProfile": "rapido", "profiles": { "rapido": { "model": "Qwen3.5-0.8B" } } },
                  """
                : string.Empty;
            TestUtil.WriteFile(NativesRoot, $"{NativeId}/modbridge.project.json", $$"""
                {
                  "formatVersion": 1,
                  "name": "Parceiro (nativo de teste)",
                  "description": "manifesto",
                  "sdkVersion": "0.1",
                  "tickMs": 40,
                  "session": "",
                  "requiresAi": {{(withSections ? "true" : "false")}},
                  {{sections}}
                  "native": { "id": "{{NativeId}}", "title": "Parceiro de teste", "description": "Nativo de teste", "requiresAi": {{(withSections ? "true" : "false")}}, "version": "0.3.6" },
                  "options": [
                    { "key": "nome", "label": "Nome do parceiro", "type": "string", "default": "Bia", "help": "Como ele se chama." },
                    { "key": "raio", "label": "Raio de busca", "type": "int", "default": 16, "min": 4, "max": 64 },
                    { "key": "fator", "type": "double", "default": 0.5 },
                    { "key": "falante", "type": "bool", "default": true },
                    { "key": "humor", "type": "choice", "default": "alegre", "choices": ["alegre", "sério", { "value": "bravo", "label": "Bravo" }] },
                    { "label": "sem chave" }
                  ]
                }
                """);
            TestUtil.WriteFile(NativesRoot, $"{NativeId}/LEIAME.md", "# Parceiro de teste\n\nNativo usado pelos testes.");
            TestUtil.WriteFile(NativesRoot, $"{NativeId}/Principal/NativeProbe.cs", probeScript ?? """
                public sealed class NativeProbe : ModScript
                {
                    public override Task OnStart(ScriptContext ctx) => Task.CompletedTask;
                }
                """);
        }
    }
}

/// <summary>Projeto vinculado a um nativo rodando no <see cref="ProjectHost"/> contra o mock.</summary>
[Collection(BridgeCollection.Name)]
public sealed class NativeProjectHostTests
{
    private readonly BridgeFixture _bridge;

    public NativeProjectHostTests(BridgeFixture bridge)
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

    /// <summary>Lê as opções e conta os inícios no estado (que fica na pasta de dados do vinculado).</summary>
    private const string Probe = """
        public sealed class NativeProbe : ModScript
        {
            public override Task OnStart(ScriptContext ctx)
            {
                var starts = ctx.State.Increment("starts");
                ctx.Log.Info($"nativo:start nome={ctx.Options.Get<string>("nome")} raio={ctx.Options.Get("raio", 0)} tem={ctx.Options.Has("nome")} starts={starts}");
                return Task.CompletedTask;
            }
        }
        """;

    [Fact]
    public async Task LinkedProject_RunsNativeCode_OptionsReload_StateInDataFolder_ThenFork()
    {
        var bridge = Bridge;
        using var env = new NativeProjectsTests.NativeEnv(Probe, withSections: false);
        var project = env.NewProject("vinculado-host");
        NativeProjects.Link(project, NativeProjectsTests.NativeId);
        var log = new CapturingLog("nativo");
        var options = new ProjectHostOptions
        {
            ProjectDirectory = project.Directory,
            NativesDirectory = env.NativesRoot,
            NativesDataDirectory = env.DataRoot,
            WatchForChanges = true,
            PersistState = true,
            Log = log,
        };

        await using (var host = new ProjectHost(bridge.Client, bridge.Session, options))
        {
            var build = await host.StartAsync(Ct);
            Assert.True(build.Success, string.Join(Environment.NewLine, build.Diagnostics));
            var main = Assert.Single(build.Components, c => c.Kind == "main");
            Assert.Equal("NativeProbe", main.Name);
            Assert.StartsWith(env.NativeDirectory, main.File, StringComparison.OrdinalIgnoreCase);
            Assert.True(
                await TestUtil.PollAsync(() => log.Contains("nativo:start nome=Bia raio=16 tem=True starts=1"), TimeSpan.FromSeconds(5), Ct),
                "o código do nativo não rodou com os padrões das opções");

            // Mudou no painel "Opções" (grava o manifesto do projeto): o host recarrega sozinho com os valores novos.
            project.SetOptionValues(NativeProjectsTests.Changes(("nome", "Lia"), ("raio", "24")));
            Assert.True(
                await TestUtil.PollAsync(() => log.Contains("nativo:start nome=Lia raio=24 tem=True starts=2"), TimeSpan.FromSeconds(10), Ct),
                "a mudança das opções não recarregou o projeto");
            await host.StopAsync(Ct);
            Assert.Equal(0, host.ErrorCount);
        }

        var nativeState = NativeProjects.StateDirectoryFor(NativeProjectsTests.NativeId, env.DataRoot);
        Assert.True(File.Exists(Path.Combine(nativeState, "state.json")), "estado do vinculado não salvo na pasta de dados");
        Assert.False(File.Exists(Path.Combine(project.Directory, ".state", "state.json")), "o vinculado não deve gravar estado no projeto");

        // Tornar seu: o mesmo código, agora do projeto, continua do estado e com as opções.
        project.ReloadManifest();
        NativeProjects.Fork(project);
        await using (var own = new ProjectHost(bridge.Client, bridge.Session, new ProjectHostOptions
        {
            ProjectDirectory = project.Directory,
            WatchForChanges = false,
            PersistState = true,
            Log = log,
        }))
        {
            var build = await own.StartAsync(Ct);
            Assert.True(build.Success, string.Join(Environment.NewLine, build.Diagnostics));
            Assert.StartsWith(project.Directory, Assert.Single(build.Components, c => c.Kind == "main").File, StringComparison.OrdinalIgnoreCase);
            Assert.True(
                await TestUtil.PollAsync(() => log.Contains("nativo:start nome=Lia raio=24 tem=True starts=3"), TimeSpan.FromSeconds(5), Ct),
                "o projeto tornado seu não continuou do estado copiado");
            await own.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task LinkedProject_WithoutTheNative_FailsWithMB0020()
    {
        var bridge = Bridge;
        using var env = new NativeProjectsTests.NativeEnv(Probe, withSections: false);
        var project = env.NewProject("sem-nativo");
        NativeProjects.Link(project, NativeProjectsTests.NativeId);
        var emptyNatives = Path.Combine(env.Root, "vazio");
        Directory.CreateDirectory(emptyNatives);
        var log = new CapturingLog("sem-nativo");

        await using var host = new ProjectHost(bridge.Client, bridge.Session, new ProjectHostOptions
        {
            ProjectDirectory = project.Directory,
            NativesDirectory = emptyNatives,
            NativesDataDirectory = env.DataRoot,
            WatchForChanges = false,
            PersistState = false,
            Log = log,
        });
        var build = await host.StartAsync(Ct);

        Assert.False(build.Success);
        var error = Assert.Single(build.Diagnostics, d => d.Id == "MB0020");
        Assert.Equal(ScriptDiagnosticSeverity.Error, error.Severity);
        Assert.Contains(NativeProjectsTests.NativeId, error.Message, StringComparison.Ordinal);
        Assert.Equal(0, host.Version);
    }
}
