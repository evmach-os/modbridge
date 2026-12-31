using System.Reflection;
using System.Text.Json;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Modo projeto sem o bridge: manifesto, pastas, modelos, catálogo de eventos, argumentos e compilação.</summary>
public sealed class ProjectModeUnitTests
{
    [Fact]
    public void ScriptProject_CreateLoadSave_RoundTrip()
    {
        var dir = TestUtil.NewTempDirectory("project-create");
        try
        {
            var project = ScriptProject.Create(dir, "Meu projeto", "descrição");

            Assert.True(ScriptProject.IsProject(dir));
            Assert.Equal(Path.GetFullPath(dir), project.Directory);
            foreach (var folder in ScriptProject.StandardFolders)
            {
                Assert.True(Directory.Exists(project.GetFolderPath(folder.RelativePath)), $"pasta {folder.RelativePath} não criada");
            }

            Assert.Equal(
                new[] { "main", "events", "sync-actions", "async-actions", "brains", "reflexes", "plans", "connections", "shared" },
                ScriptProject.StandardFolders.Select(f => f.Kind).ToArray());

            using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, ScriptProject.ManifestFileName))))
            {
                var root = doc.RootElement;
                Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());
                Assert.Equal("Meu projeto", root.GetProperty("name").GetString());
                Assert.Equal("descrição", root.GetProperty("description").GetString());
                Assert.Equal("0.1", root.GetProperty("sdkVersion").GetString());
                Assert.Equal(50, root.GetProperty("tickMs").GetInt32());
                Assert.Equal(string.Empty, root.GetProperty("session").GetString());
            }

            project.Manifest = project.Manifest with { TickMs = 100, Session = "mock-1" };
            project.SaveManifest();
            var loaded = ScriptProject.Load(dir);
            Assert.Equal(100, loaded.Manifest.TickMs);
            Assert.Equal("mock-1", loaded.Manifest.Session);
            Assert.Equal("Meu projeto", loaded.Manifest.Name);

            Assert.Throws<InvalidOperationException>(() => ScriptProject.Create(dir, "de novo"));
            var notProject = TestUtil.NewTempDirectory("not-project");
            try
            {
                Assert.False(ScriptProject.IsProject(notProject));
                Assert.Throws<FileNotFoundException>(() => ScriptProject.Load(notProject));
            }
            finally
            {
                TestUtil.TryDelete(notProject);
            }
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public void ScriptProject_Load_FillsMissingFieldsWithDefaults()
    {
        var dir = TestUtil.NewTempDirectory("project-defaults");
        try
        {
            File.WriteAllText(Path.Combine(dir, ScriptProject.ManifestFileName), "{ \"name\": \"Mínimo\", /* comentário */ }");
            var manifest = ScriptProject.Load(dir).Manifest;
            Assert.Equal(1, manifest.FormatVersion);
            Assert.Equal("Mínimo", manifest.Name);
            Assert.Equal(string.Empty, manifest.Description);
            Assert.Equal("0.1", manifest.SdkVersion);
            Assert.Equal(50, manifest.TickMs);
            Assert.Equal(string.Empty, manifest.Session);

            File.WriteAllText(Path.Combine(dir, ScriptProject.ManifestFileName), "{ isto não é json");
            Assert.Throws<InvalidDataException>(() => ScriptProject.Load(dir));
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public void GetSourceFiles_ExcludesBinObjStateStudio()
    {
        var dir = TestUtil.NewTempDirectory("project-files");
        try
        {
            var project = ScriptProject.Create(dir, "Arquivos");
            var expected = new[]
            {
                TestUtil.WriteFile(dir, "Principal/A.cs", "// a"),
                TestUtil.WriteFile(dir, "Eventos/entity.todos/B.cs", "// b"),
                TestUtil.WriteFile(dir, "Compartilhado/Sub/C.cs", "// c"),
            };
            TestUtil.WriteFile(dir, "bin/X.cs", "// x");
            TestUtil.WriteFile(dir, "obj/Debug/Y.cs", "// y");
            TestUtil.WriteFile(dir, ".state/Z.cs", "// z");
            TestUtil.WriteFile(dir, ".studio/W.cs", "// w");
            TestUtil.WriteFile(dir, "Compartilhado/bin/V.cs", "// v");
            TestUtil.WriteFile(dir, "Principal/LEIAME.md", "texto");

            var files = project.GetSourceFiles();

            Assert.Equal(
                expected.Select(p => Path.GetFullPath(p)).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray(),
                files.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray());
            Assert.True(ScriptProject.IsExcludedPath(dir, Path.Combine(dir, "obj", "Debug", "Y.cs")));
            Assert.True(ScriptProject.IsExcludedPath(dir, Path.Combine(dir, ".state", "state.json")));
            Assert.False(ScriptProject.IsExcludedPath(dir, Path.Combine(dir, "Principal", "A.cs")));
            Assert.True(ScriptProject.IsExcludedPath(dir, Path.Combine(Path.GetTempPath(), "fora.cs")));
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public void EventFolderNames_UseTodosForWildcards()
    {
        Assert.Equal("companion.interact", ScriptProject.EventFolderName("companion.interact"));
        Assert.Equal("entity.todos", ScriptProject.EventFolderName("entity.*"));
        Assert.Equal("todos", ScriptProject.EventFolderName("*"));
        Assert.Equal("entity.*", ScriptProject.EventTypeFromFolder("entity.todos"));
        Assert.Equal("*", ScriptProject.EventTypeFromFolder("todos"));
        Assert.Equal("entity.died", ScriptProject.EventTypeFromFolder("entity.died"));
        foreach (var info in EventCatalog.All)
        {
            Assert.Equal(info.Type, ScriptProject.EventTypeFromFolder(ScriptProject.EventFolderName(info.Type)));
        }

        Assert.Equal("Eventos/entity.todos", ProjectTemplates.FolderFor(ProjectTemplates.Event, "entity.*"));
        Assert.Equal("Eventos/todos", ProjectTemplates.FolderFor(ProjectTemplates.Event));
        Assert.Equal("Acoes/Assincronas", ProjectTemplates.FolderFor(ProjectTemplates.AsyncAction));
        Assert.Equal("Cerebros", ProjectTemplates.FolderFor(ProjectTemplates.Brain));
    }

    [Fact]
    public void Templates_AllKinds_CompileTogether_WithoutWarnings()
    {
        var dir = TestUtil.NewTempDirectory("templates");
        try
        {
            var project = ScriptProject.Create(dir, "Modelos");
            var templates = new (string Kind, string ClassName, string? EventType)[]
            {
                (ProjectTemplates.Main, "MainProbe", null),
                (ProjectTemplates.Event, "OnInteract", "companion.interact"),
                (ProjectTemplates.Event, "OnAnyEntity", "entity.*"),
                (ProjectTemplates.Event, "OnEverything", null),
                (ProjectTemplates.Event, "OnCustom", "meu.evento"),
                (ProjectTemplates.SyncAction, "LightUp", null),
                (ProjectTemplates.AsyncAction, "LongWalk", null),
                (ProjectTemplates.Brain, "GuardaDoPortao", null),
                (ProjectTemplates.Connection, "GameConnection", null),
                (ProjectTemplates.Shared, "Helpers", null),
            };
            foreach (var (kind, className, eventType) in templates)
            {
                var text = ProjectTemplates.Create(kind, className, eventType);
                Assert.Contains(className, text, StringComparison.Ordinal);
                TestUtil.WriteFile(dir, $"{ProjectTemplates.FolderFor(kind, eventType)}/{className}.cs", text);
            }

            var sources = project.GetSourceFiles().Select(p => new ScriptSourceFile(p, File.ReadAllText(p))).ToList();
            Assert.Equal(templates.Length, sources.Count);

            var result = new ScriptCompiler().CompileFiles(sources);

            var diagnostics = string.Join(Environment.NewLine, result.Diagnostics);
            Assert.True(result.Success, diagnostics);
            Assert.True(result.WarningCount == 0, diagnostics);
            var location = Assert.Contains("LightUp", result.TypeLocations);
            Assert.EndsWith("LightUp.cs", location.FilePath, StringComparison.OrdinalIgnoreCase);
            Assert.True(location.Line > 1);

            var sync = ProjectTemplates.Create(ProjectTemplates.SyncAction, "AcenderLuzes");
            Assert.Contains("[Action(\"acender-luzes\"", sync, StringComparison.Ordinal);
            var evt = ProjectTemplates.Create(ProjectTemplates.Event, "X", "companion.interact");
            Assert.Contains("[OnEvent(\"companion.interact\")]", evt, StringComparison.Ordinal);
            Assert.Contains("hand, item, sneaking", evt, StringComparison.Ordinal);
            var brain = ProjectTemplates.Create(ProjectTemplates.Brain, "GuardaDoPortao");
            Assert.Contains("[Brain(\"guarda-do-portao\"", brain, StringComparison.Ordinal);
            Assert.Contains("Brain<GuardaDoPortao.Decisao>", brain, StringComparison.Ordinal);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public void Templates_RejectInvalidInput()
    {
        Assert.Throws<ArgumentException>(() => ProjectTemplates.Create("nao-existe", "Classe"));
        Assert.Throws<ArgumentException>(() => ProjectTemplates.Create(ProjectTemplates.Main, "class"));
        Assert.Throws<ArgumentException>(() => ProjectTemplates.Create(ProjectTemplates.Main, "1Classe"));
        Assert.Throws<ArgumentException>(() => ProjectTemplates.Create(ProjectTemplates.Main, "Com Espaço"));
        Assert.Equal("acender-luzes", ProjectTemplates.ToActionName("AcenderLuzes"));
        Assert.Equal("http-server", ProjectTemplates.ToActionName("HTTPServer"));
        Assert.Equal("patrulhar", ProjectTemplates.ToActionName("Patrulhar"));
        Assert.Equal(8, ProjectTemplates.Kinds.Count);
    }

    [Fact]
    public void EventCatalog_CoversEveryEventType_WithContractCapabilities()
    {
        // Tipos genéricos (EventTypes) + ferramentas de mídia (MediaEventTypes, sem o curinga "media.*").
        var constants = new[] { typeof(EventTypes), typeof(MediaEventTypes) }
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Where(v => !v.EndsWith('*'))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        // 1.6: companion.task_progress, healed, shutdown, rebooted; 1.7: player.task_progress, task_finished;
        // 1.9: companion.control_released/restored, downed, recovered, lost, dialogue.line, quest.updated, location.changed
        // 0.5: player.voice e hearing.speech (a escuta, sem capacidade do jogo).
        // 1.11: os oito coop.*; mais coop.message (mensagens do mod, criado pelo host).
        // 1.13: vr.gesture; 1.14: vr.rule; 1.15: coop.progress, coop.body, coop.fell, coop.rested, coop.returned, coop.difficulty, coop.apart, coop.menu e coop.stray.
        Assert.Equal(58, constants.Count);
        foreach (var type in constants)
        {
            var info = EventCatalog.Find(type);
            Assert.NotNull(info);
            Assert.False(string.IsNullOrWhiteSpace(info.Description));
        }

        // 1.8: + os eventos sintéticos do host (host.work_finished, host.work_progress), que não vêm do jogo.
        var hostEvents = new[] { ModBridge.Voxels.VoxelJobs.FinishedEvent, ModBridge.Voxels.VoxelJobs.ProgressEvent };
        Assert.All(hostEvents, t => Assert.NotNull(EventCatalog.Find(t)));
        Assert.Equal(constants.Count + hostEvents.Length, EventCatalog.All.Count);
        Assert.Null(EventCatalog.Find("session.opened")!.Capability);
        Assert.Null(EventCatalog.Find("entity.updated")!.Capability);
        Assert.Equal("events.entity", EventCatalog.Find("entity.died")!.Capability);
        Assert.Equal("events.entity", EventCatalog.Find("player.chat")!.Capability);
        Assert.Equal("perception.hearing", EventCatalog.Find("sound.played")!.Capability);
        Assert.Equal("events.perception", EventCatalog.Find("perception.changed")!.Capability);
        Assert.Equal("events.companion", EventCatalog.Find("companion.action_finished")!.Capability);
        Assert.Equal("events.companion", EventCatalog.Find("companion.control_released")!.Capability);
        Assert.Equal("events.dialogue", EventCatalog.Find("dialogue.line")!.Capability);
        Assert.Equal("events.quest", EventCatalog.Find("quest.updated")!.Capability);
        Assert.Equal("events.location", EventCatalog.Find("location.changed")!.Capability);
        Assert.Equal("vr.gesture", EventCatalog.Find("vr.gesture")!.Capability);
        Assert.Equal("coop.progress", EventCatalog.Find("coop.progress")!.Capability);
        Assert.Equal("coop.pose", EventCatalog.Find("coop.door")!.Capability);
        Assert.Equal("coop.combat", EventCatalog.Find("coop.fell")!.Capability);
        Assert.Equal(new[] { "place" }, EventCatalog.Find("coop.rested")!.DataKeys.ToArray());
        Assert.Equal(new[] { "amount", "cause" }, EventCatalog.Find("entity.damaged")!.DataKeys.ToArray());
        Assert.Equal("entity", EventCatalog.Find("entity.spawned")!.Payload);
        Assert.Equal("perception", EventCatalog.Find("perception.changed")!.Payload);

        Assert.True(EventCatalog.Matches("entity.*", "entity.died"));
        Assert.False(EventCatalog.Matches("entity.*", "player.chat"));
        Assert.True(EventCatalog.Matches("*", "player.chat"));
        Assert.True(EventCatalog.Matches("player.chat", "player.chat"));
        Assert.False(EventCatalog.Matches(string.Empty, "player.chat"));

        Assert.True(EventCatalog.IsKnown("entity.died"));
        Assert.True(EventCatalog.IsKnown("entity.*"));
        Assert.True(EventCatalog.IsKnown("*"));
        Assert.False(EventCatalog.IsKnown("entity.dead"));
        Assert.False(EventCatalog.IsKnown("nada.*"));

        var companionOnly = EventCatalog.ForCapabilities([CapabilityNames.EventsCompanion]).Select(i => i.Type).ToList();
        Assert.Contains("companion.interact", companionOnly);
        Assert.Contains("session.opened", companionOnly);
        Assert.Contains("entity.updated", companionOnly);
        Assert.DoesNotContain("entity.died", companionOnly);
        Assert.Equal(EventCatalog.All.Count, EventCatalog.ForCapabilities(CapabilityNames.All).Count);
    }

    [Fact]
    public void ActionArgs_GetConvertsValues()
    {
        var args = ActionArgs.Of(("n", 3L), ("texto", "olá"), ("d", 2.5), ("b", true), ("modo", "Queue"));
        Assert.Equal(5, args.Count);
        Assert.Equal(3, args.Get("n", 0));
        Assert.Equal(3.0, args.Get("n", 0.0));
        Assert.Equal("3", args.Get("n", string.Empty));
        Assert.Equal("olá", args.Get("texto", string.Empty));
        Assert.Equal(2.5, args.Get("d", 0.0));
        Assert.True(args.Get("b", false));
        Assert.Equal(ActionConcurrency.Queue, args.Get("modo", ActionConcurrency.Replace));
        Assert.Equal(7, args.Get("ausente", 7));
        Assert.Equal(0, args.Get("texto", 0));

        var json = ActionArgs.FromJson("{\"n\": 4, \"s\": \"x\", \"lista\": [1, 2], \"nada\": null}");
        Assert.Equal(4, json.Get("n", 0));
        Assert.Equal(4L, json.Get("n", 0L));
        Assert.Equal("4", json.Get("n", string.Empty));
        Assert.Equal("x", json.Get("s", string.Empty));
        Assert.Equal(new[] { 1, 2 }, json.Get("lista", Array.Empty<int>()));
        Assert.Equal(9, json.Get("nada", 9));
        Assert.True(json.ContainsKey("nada"));

        Assert.Same(ActionArgs.Empty, ActionArgs.FromJson("  "));
        Assert.Throws<ArgumentException>(() => ActionArgs.FromJson("[1, 2]"));
        Assert.Single(ActionArgs.Empty.With("a", 1));
    }

    /// <summary>Todos os projetos de <c>host/examples</c> (descobertos + conhecidos), ex.: <c>geral/01-OlaMundo</c>.</summary>
    public static TheoryData<string> ExampleProjects
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var name in TestUtil.AllExampleProjects())
            {
                data.Add(name);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ExampleProjects))]
    public void Example_CompilesWithoutErrors(string example)
    {
        var dir = TestUtil.ExamplePath(example);
        Assert.True(ScriptProject.IsProject(dir), $"{example} não é um projeto (não foi copiado para {dir}?)");
        Assert.True(File.Exists(Path.Combine(dir, "LEIAME.md")), $"{example} sem LEIAME.md");

        var project = ScriptProject.Load(dir);
        Assert.False(string.IsNullOrWhiteSpace(project.Manifest.Name));
        var sources = project.GetSourceFiles().Select(p => new ScriptSourceFile(p, File.ReadAllText(p))).ToList();
        Assert.NotEmpty(sources);

        if (project.Language != ProjectLanguages.CSharp)
        {
            Assert.Empty(ScriptProjectCheck.Check(project, sources.ToDictionary(s => s.Path, s => s.Text)));
            return;
        }

        var result = new ScriptCompiler().CompileFiles(sources);
        var diagnostics = $"{example}:{Environment.NewLine}{string.Join(Environment.NewLine, result.Diagnostics)}";
        Assert.True(result.Success, diagnostics);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == ScriptDiagnosticSeverity.Error);
    }

    [Fact]
    public void Examples_FollowTheGroupLayout()
    {
        var root = TestUtil.ExamplesDirectory;
        Assert.True(Directory.Exists(root), $"exemplos não copiados para {root}");
        Assert.True(File.Exists(Path.Combine(root, "LEIAME.md")), "host/examples/LEIAME.md (explica a organização) não foi copiado");

        // Só grupos conhecidos na raiz: um grupo novo precisa entrar nas listas de TestUtil (e ganhar testes).
        string[] knownGroups = [.. TestUtil.ExampleGroups, .. TestUtil.SeparatelyTestedExampleGroups];
        foreach (var groupDir in Directory.GetDirectories(root))
        {
            var group = Path.GetFileName(groupDir);
            Assert.True(
                knownGroups.Contains(group, StringComparer.Ordinal),
                $"host/examples/{group}: grupo desconhecido (acrescente em TestUtil.ExampleGroups ou SeparatelyTestedExampleGroups)");
        }

        // A lista de conhecidos dos testes genéricos está em dia com o que existe nos grupos deles.
        var discovered = TestUtil.DiscoverExampleProjects();
        Assert.Equal(
            TestUtil.ExampleProjectNames.OrderBy(n => n, StringComparer.Ordinal).ToArray(),
            discovered.ToArray());

        // Todo projeto (de qualquer grupo) está em <grupo>/<exemplo>; os de um jogo dizem se servem a outros jogos
        // (marcador explicado em host/examples/LEIAME.md).
        foreach (var example in TestUtil.DiscoverExampleProjects(knownGroups))
        {
            var parts = example.Split('/');
            Assert.True(parts.Length == 2, $"{example}: exemplos ficam em <grupo>/<exemplo> (geral/, midia/ ou a pasta do jogo)");
            if (TestUtil.NonGameExampleGroups.Contains(parts[0], StringComparer.Ordinal))
            {
                continue;
            }

            var readme = File.ReadAllText(Path.Combine(TestUtil.ExamplePath(example), "LEIAME.md"));
            Assert.Contains("Compatível com outros jogos:", readme, StringComparison.Ordinal);
        }

        Assert.Contains(discovered, e => e.StartsWith("geral/", StringComparison.Ordinal));
        Assert.Contains(discovered, e => e.StartsWith("minecraft/", StringComparison.Ordinal));
        foreach (var group in TestUtil.PlaceholderExampleGroups)
        {
            Assert.True(File.Exists(Path.Combine(root, group, "LEIAME.md")), $"host/examples/{group}/LEIAME.md não foi copiado");
        }
    }
}
