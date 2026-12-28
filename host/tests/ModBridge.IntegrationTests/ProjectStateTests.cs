using System.IO.Compression;
using System.Text.Json;
using ModBridge.Memory;
using ModBridge.Scripting;
using Xunit;
using NativeEnv = ModBridge.IntegrationTests.NativeProjectsTests.NativeEnv;

namespace ModBridge.IntegrationTests;

/// <summary>Memória, aprendizado e opções entre projetos (<see cref="ProjectStateArchive"/>) e cópias desatualizadas (<see cref="NativeUpdate"/>).</summary>
public sealed class ProjectStateTests
{
    private const string Sqlite = """{ "formatVersion": 1, "name": "NOME", "memory": { "storage": "sqlite" }, "options": [{ "key": "raio", "type": "int", "default": 8, "min": 4, "max": 64 }] }""";

    private static ScriptProject Project(NativeEnv env, string name, bool sqlite = false)
    {
        var project = env.NewProject(name);
        var manifest = Sqlite.Replace("NOME", name, StringComparison.Ordinal);
        File.WriteAllText(project.ManifestPath, sqlite ? manifest : manifest.Replace("\"sqlite\"", "\"json\"", StringComparison.Ordinal));
        Assert.True(project.ReloadManifest());
        Assert.Equal(sqlite ? MemoryStorage.Sqlite : MemoryStorage.Json, project.Manifest.Memory.Storage);
        return project;
    }

    private static async Task FillAsync(ScriptProject project, string owner)
    {
        await using (var store = new MemoryStore(project.CreateMemoryOptions()))
        {
            var world = store.Get("Parceiro", "mundo-1");
            world.SetFact("dono", owner);
            world.SetFact("casa", new { x = 1, y = 64, z = -3.5 });
            world.Remember($"{owner} achou diamante", kind: "acontecimento", about: [owner], importance: 0.8, source: "jogo", gameDay: 4);
            world.Remember($"{owner} disse \"oi\"; respondi \"olá\"", kind: "conversa");
            world.Adjust(owner, 0.5, "dividiu comida");
            world.Met(owner);
            store.Get("Parceiro", MemoryStore.GlobalWorld).SetFact("cor", "azul");
        }

        TestUtil.WriteFile(project.Directory, ".state/state.json", """{ "Partner": { "vezes": 3 } }""");
        TestUtil.WriteFile(project.Directory, ".state/execucao.json", """{ "pid": 1 }""");
        TestUtil.WriteFile(project.Directory, ".state/planos/historico.jsonl", "{\"goal\":\"ferro\"}\n");
        var learning = LearningStores.Open(LearningStores.Root(project.StateDirectory), "Combate Próximo", project.Manifest.Memory.Storage);
        learning.WriteDocument(LearningDocuments.Model, """{ "counters": { "decisions": 340 }, "w": [0.1, -2.25] }""");
        learning.AppendHistory(["{\"id\":1}", "{\"id\":2}"]);
        learning.WriteSnapshot(new LearningSnapshotRecord("p1", "antes", DateTimeOffset.UnixEpoch, 12, true), """{ "id": "p1", "label": "antes" }""", [1, 2, 3]);
        LearningSettings.ReplaceSection(project.ManifestPath, JsonSerializer.SerializeToElement(new { combate = new { training = true } }));
        Assert.True(project.ReloadManifest());
        project.SetOptionValues([new("raio", JsonSerializer.SerializeToElement(32))]);
    }

    private static string Memories(ScriptProject project) =>
        JsonSerializer.Serialize(MemoryArchive.Read(project.CreateMemoryOptions()).OrderBy(m => m.World, StringComparer.Ordinal));

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Ida_e_volta_entre_projetos_nao_perde_nada(bool fromSqlite, bool toSqlite)
    {
        using var env = new NativeEnv();
        var (from, to) = (Project(env, "de", fromSqlite), Project(env, "para", toSqlite));
        await FillAsync(from, "Ana");
        var file = Path.Combine(env.Root, "ana" + ProjectStateArchive.Extension);
        var summary = ProjectStateArchive.Export(from, file);

        Assert.Equal((3, 1, 1, 1, 340L, 1), (summary.Facts, summary.Relationships, summary.Episodes, summary.Conversations, summary.Decisions, summary.Options));
        Assert.Equal(summary, ProjectStateArchive.Inspect(file));
        Assert.Null(ProjectStateArchive.Import(to, file, merge: false)); // estava vazio: nada a guardar

        Assert.Equal(Memories(from), Memories(to));
        Assert.Equal(32, to.OptionValues["raio"].GetInt32());
        Assert.True(to.GetManifestProperty("learning")!.Value.GetProperty("combate").GetProperty("training").GetBoolean());
        Assert.True(File.Exists(Path.Combine(to.StateDirectory, "state.json")));
        Assert.True(File.Exists(Path.Combine(to.StateDirectory, "planos", "historico.jsonl")));
        Assert.False(File.Exists(Path.Combine(to.StateDirectory, "execucao.json")));
        var learning = LearningStores.Open(LearningStores.Root(to.StateDirectory), "Combate Próximo", to.Manifest.Memory.Storage);
        Assert.Equal(["{\"id\":1}", "{\"id\":2}"], learning.ReadHistory());
        Assert.Equal([1, 2, 3], learning.ReadSnapshot("p1")!.Value.Motor);

        // De volta ao primeiro, trocando tudo: continua idêntico.
        var original = Memories(from);
        var back = Path.Combine(env.Root, "volta" + ProjectStateArchive.Extension);
        ProjectStateArchive.Export(to, back);
        Assert.NotNull(ProjectStateArchive.Import(from, back, merge: false));
        Assert.Equal(original, Memories(from));
    }

    [Fact]
    public async Task Juntar_mantem_as_duas_e_repetir_nao_duplica()
    {
        using var env = new NativeEnv();
        var (a, b) = (Project(env, "a"), Project(env, "b", sqlite: true));
        await FillAsync(a, "Ana");
        await Task.Delay(20, TestContext.Current.CancellationToken); // a memória de b é a mais nova
        await FillAsync(b, "Beto");
        var file = Path.Combine(env.Root, "b" + ProjectStateArchive.Extension);
        ProjectStateArchive.Export(b, file);

        ProjectStateArchive.Import(a, file);
        var once = Memories(a);
        ProjectStateArchive.Import(a, file);

        Assert.Equal(once, Memories(a));
        var world = MemoryArchive.Read(a.CreateMemoryOptions()).Single(m => m.World == "mundo-1");
        Assert.Equal("Beto", world.Facts["dono"].GetString()); // dois valores: o mais recente
        Assert.Equal(4, world.Episodes.Count);
        Assert.Equal([1L, 2L, 3L, 4L], world.Episodes.Select(e => e.Id));
        Assert.Equal(["Ana", "Beto"], world.Relationships.Select(r => r.Who).Order());
    }

    [Fact]
    public async Task Sem_as_conversas_nada_do_que_foi_dito_vai_no_arquivo()
    {
        using var env = new NativeEnv();
        var project = Project(env, "de");
        await FillAsync(project, "Ana");
        var file = Path.Combine(env.Root, "x" + ProjectStateArchive.Extension);

        var summary = ProjectStateArchive.Export(project, file, new ProjectStateParts(Conversations: false));

        Assert.Equal((1, 0), (summary.Episodes, summary.Conversations));
        using var zip = ZipFile.OpenRead(file);
        Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("planos", StringComparison.Ordinal));
        foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(".json", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(entry.Open());
            Assert.DoesNotContain("respondi", await reader.ReadToEndAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Trocar_so_uma_parte_deixa_o_resto_e_desfazer_volta_tudo()
    {
        using var env = new NativeEnv();
        var (a, b) = (Project(env, "a"), Project(env, "b"));
        await FillAsync(a, "Ana");
        await FillAsync(b, "Beto");
        var file = Path.Combine(env.Root, "b" + ProjectStateArchive.Extension);
        ProjectStateArchive.Export(b, file);
        var before = Memories(a);

        ProjectStateArchive.Import(a, file, new ProjectStateParts(Conversations: false, Learning: false, Options: false), merge: false);

        var world = MemoryArchive.Read(a.CreateMemoryOptions()).Single(m => m.World == "mundo-1");
        Assert.Equal("Beto", world.Facts["dono"].GetString());
        Assert.Contains(world.Episodes, e => e.Text.StartsWith("Ana disse", StringComparison.Ordinal));
        Assert.DoesNotContain(world.Episodes, e => e.Text.StartsWith("Beto disse", StringComparison.Ordinal));

        Assert.True(ProjectStateArchive.Undo(a));
        Assert.Equal(before, Memories(a));
        Assert.True(ProjectStateArchive.Undo(a)); // desfazer de novo refaz
        Assert.Equal("Beto", MemoryArchive.Read(a.CreateMemoryOptions()).Single(m => m.World == "mundo-1").Facts["dono"].GetString());
    }

    [Fact]
    public async Task Arquivo_de_outra_coisa_e_recusado_sem_mexer_em_nada()
    {
        using var env = new NativeEnv();
        var project = Project(env, "a");
        await FillAsync(project, "Ana");
        var before = Memories(project);
        var text = Path.Combine(env.Root, "nota.txt");
        File.WriteAllText(text, "oi");
        var zip = Path.Combine(env.Root, "outro.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            archive.CreateEntry("leia.txt");
        }

        Assert.Throws<InvalidDataException>(() => ProjectStateArchive.Import(project, text));
        Assert.Throws<InvalidDataException>(() => ProjectStateArchive.Inspect(zip));
        Assert.Equal(before, Memories(project));
        Assert.Empty(ProjectStateArchive.Copies(project));
    }

    [Fact]
    public async Task Substituir_leva_so_o_que_a_pessoa_escolheu()
    {
        using var env = new NativeEnv();
        var project = Project(env, "meu");
        await FillAsync(project, "Ana");

        var result = ProjectReplacement.WithNative(project, NativeProjectsTests.NativeId, new ProjectStateParts(Learning: false));

        Assert.True(result.StateBrought);
        Assert.Equal("Ana", MemoryArchive.Read(project.CreateMemoryOptions()).Single(m => m.World == "mundo-1").Facts["dono"].GetString());
        Assert.Equal(32, project.OptionValues["raio"].GetInt32());
        Assert.Empty(LearningStores.ListNames(LearningStores.Root(project.StateDirectory)));
    }

    // ------------------------------------------------------------------ cópia desatualizada

    private static void Native(NativeEnv env, string version, params (string Path, string Text)[] files)
    {
        var root = Path.Combine(env.NativesRoot, "copiavel");
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        TestUtil.WriteFile(root, "modbridge.project.json", $$"""
            { "formatVersion": 1, "name": "x", "native": { "id": "copiavel", "title": "Copiável", "version": "{{version}}" },
              "options": [{ "key": "raio", "type": "int", "default": {{(version == "1.0" ? 8 : 16)}} }{{(version == "1.0" ? "" : ", { \"key\": \"novo\", \"type\": \"bool\" }")}}] }
            """);
        foreach (var (path, text) in files)
        {
            TestUtil.WriteFile(root, path, text);
        }
    }

    private static ScriptProject Forked(NativeEnv env)
    {
        Native(env, "1.0", ("Principal/A.cs", "// a1\n"), ("Principal/B.cs", "// b1\n"), ("Principal/C.cs", "// c1\n"), ("Principal/Velho.cs", "// v\n"));
        var project = env.NewProject("copia");
        NativeProjects.Link(project, "copiavel");
        NativeProjects.Fork(project);
        TestUtil.WriteFile(project.Directory, "Principal/B.cs", "// b meu\n");
        TestUtil.WriteFile(project.Directory, "Principal/C.cs", "// c meu\n");
        Assert.Null(NativeUpdate.NewerVersion(project));
        Native(env, "1.1", ("Principal/A.cs", "// a2\r\n"), ("Principal/B.cs", "// b2\n"), ("Principal/C.cs", "// c1\r\n"), ("Principal/Novo.cs", "// n\n"));
        return project;
    }

    [Fact]
    public void Copia_desatualizada_diz_quem_mudou_cada_arquivo_e_atualiza_so_o_escolhido()
    {
        using var env = new NativeEnv();
        var project = Forked(env);

        Assert.Equal("1.1", NativeUpdate.NewerVersion(project));
        var plan = NativeUpdate.Compare(project);
        Assert.True(plan.HasBase);
        Assert.Contains("\"original\"", JsonSerializer.Serialize(plan), StringComparison.Ordinal); // a página lê por nome
        Assert.Equal(
            [("Principal/A.cs", NativeFileChange.Original), ("Principal/B.cs", NativeFileChange.Both), ("Principal/C.cs", NativeFileChange.Mine),
             ("Principal/Novo.cs", NativeFileChange.Original), ("Principal/Velho.cs", NativeFileChange.Original)],
            plan.Files.Select(f => (f.Path, f.Change)));
        Assert.Equal(("// b meu\n", "// b2\n"), NativeUpdate.ReadBoth(project, "Principal/B.cs"));
        Assert.Throws<ArgumentException>(() => NativeUpdate.ReadBoth(project, "../fora.txt"));

        var result = NativeUpdate.Apply(project, plan.Files.Select(f => f.Path).ToList());

        string Text(string path) => File.ReadAllText(Path.Combine(project.Directory, path)).Trim();
        Assert.Equal("// a2", Text("Principal/A.cs"));
        Assert.Equal("// b2", Text("Principal/B.cs"));
        Assert.Equal("// b meu", Text("Principal/B.cs.meu"));
        Assert.Equal("// c meu", Text("Principal/C.cs"));
        Assert.False(File.Exists(Path.Combine(project.Directory, "Principal", "Velho.cs")));
        Assert.Equal(["Principal/B.cs.meu"], result.KeptAside);
        Assert.Equal("// b meu", File.ReadAllText(Path.Combine(result.BackupDirectory, "Principal", "B.cs")).Trim());
        Assert.Equal(["raio", "novo"], project.OptionDefinitions.Select(o => o.Key));
        Assert.Equal(16, project.OptionDefinitions[0].Default?.GetInt32());
        Assert.Null(NativeUpdate.NewerVersion(project));
        Assert.Equal([("Principal/C.cs", NativeFileChange.Mine)], NativeUpdate.Compare(project).Files.Select(f => (f.Path, f.Change)));
    }

    [Fact]
    public void Copia_antiga_usa_a_versao_guardada_com_o_app_e_sem_ela_nao_supoe_nada()
    {
        using var env = new NativeEnv();
        var project = Forked(env);
        var origin = Path.Combine(project.Directory, ".studio", "origem.zip");
        var versions = Directory.CreateDirectory(Path.Combine(env.NativesRoot, ".versoes")).FullName;
        File.Move(origin, Path.Combine(versions, "copiavel-1.0.zip"));

        Assert.True(NativeUpdate.Compare(project).HasBase);
        Assert.DoesNotContain(NativeProjects.List(env.NativesRoot), n => n.Info.Id == ".versoes");

        Directory.Delete(versions, recursive: true);
        var plan = NativeUpdate.Compare(project);
        Assert.False(plan.HasBase);
        Assert.All(plan.Files, f => Assert.Equal(NativeFileChange.Unknown, f.Change));

        var result = NativeUpdate.Apply(project, []);
        Assert.Empty(result.Updated);
        Assert.Equal("// a1", File.ReadAllText(Path.Combine(project.Directory, "Principal", "A.cs")).Trim());
    }
}
