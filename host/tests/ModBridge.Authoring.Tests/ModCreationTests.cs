using System.Collections.Concurrent;
using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Authoring.Agents;
using ModBridge.Authoring.Coding;
using ModBridge.Scripting;
using ModBridge.Sdk;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.Authoring.Tests;

/// <summary>"Criar mod": conversa e cartão, aviso de segurança, versões e montagem do projeto (sem jogo).</summary>
public sealed class ModCreationTests : IDisposable
{
    private static readonly ModExample s_trader = new("minecraft/20-Vendedor", "minecraft", "Vendedor noturno", "Um vendedor que aparece de noite", "x");
    private static readonly ModExample s_skyrim = new("skyrim/01-Clima", "skyrim", "Vendedor do clima", "Vendedor de noite no Skyrim", "x");

    private readonly string _base = Directory.CreateTempSubdirectory("mb-criar-").FullName;
    private readonly ConcurrentQueue<AgentStep> _steps = new();

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_base, recursive: true);

    private static AgentModelChoice Choice(FakeMotor motor) => new(new AiProfile { Name = "teste" }, null, motor.AddressText);

    private static FakeReply Call(string tool, object args) => new(string.Empty, [(tool, JsonSerializer.Serialize(args))]);

    private static object Card(string game, params string[] capabilities) => new
    {
        nome = "Vendedor",
        jogo = game,
        resumo = "Vende de noite.",
        faz = new[] { "aparece à noite" },
        capacidades = capabilities,
        testes = new[] { new { tipo = "hora", valor = "noite" }, new { tipo = "comando", valor = "x" } },
    };

    private ModPlanner Planner() => new([s_trader, s_skyrim], GameAbilities.Bundled, _steps.Enqueue);

    // ------------------------------------------------------------------ conversa

    [Fact]
    public async Task Fourth_question_is_refused_and_the_card_comes()
    {
        var turn = 0;
        await using var motor = await FakeMotor.StartAsync(new FakeMotorOptions
        {
            // Pergunta e texto, três vezes; na quarta a ferramenta recusa e o modelo manda o cartão.
            Responder = _ => (turn++) switch
            {
                0 or 2 or 4 or 6 => Call("perguntar", new { pergunta = "Qual?", opcoes = new[] { "A", "B" } }),
                1 or 3 or 5 => new FakeReply("Aguardo."),
                7 => Call("propor_mod", Card("minecraft", CapabilityNames.WorldSpawn)),
                _ => new FakeReply("Pronto."),
            },
        });
        await using var planner = Planner();

        var plan = await planner.StartAsync("um vendedor que aparece de noite", null, Choice(motor), Ct);
        for (var i = 1; i <= ModPlanner.MaxQuestions; i++)
        {
            Assert.Equal(i, plan.Question!.Number);
            plan = await planner.AnswerAsync("A", Ct);
        }

        Assert.Null(plan.Question);
        Assert.NotNull(plan.Card);
    }

    [Fact]
    public async Task Missing_capabilities_become_limits_and_the_example_is_of_the_same_game()
    {
        var turn = 0;
        await using var motor = await FakeMotor.StartAsync(new FakeMotorOptions
        {
            Responder = _ => turn++ == 0 ? Call("propor_mod", Card("minecraft", CapabilityNames.WorldSpawn, CapabilityNames.EventsQuest)) : new FakeReply("Pronto."),
        });
        await using var planner = Planner();

        var card = (await planner.StartAsync("um vendedor que aparece de noite", "minecraft", Choice(motor), Ct)).Card!;

        Assert.Equal([CapabilityNames.WorldSpawn], card.Capabilities);
        Assert.Contains(card.CannotDo, l => l.Why.Contains(CapabilityNames.EventsQuest, StringComparison.Ordinal));
        Assert.Equal(s_trader.Id, card.ExampleId);
        Assert.Equal([new ModTest("hora", "noite")], card.Tests); // o teste que não existe sai
        Assert.True(card.CanBuild);
    }

    [Fact]
    public async Task A_game_without_mod_cannot_be_built()
    {
        var turn = 0;
        await using var motor = await FakeMotor.StartAsync(new FakeMotorOptions
        {
            Responder = _ => turn++ == 0 ? Call("propor_mod", Card("bg3", CapabilityNames.WorldSpawn)) : new FakeReply("Pronto."),
        });
        await using var planner = Planner();

        Assert.False((await planner.StartAsync("um vendedor", "bg3", Choice(motor), Ct)).Card!.CanBuild);
    }

    [Fact]
    public void Every_capability_has_a_description() =>
        Assert.All(CapabilityNames.All, c => Assert.NotEqual(c, GameAbilities.Describe(c)));

    // ------------------------------------------------------------------ segurança

    [Theory]
    [InlineData("class A { void B() { System.IO.File.Delete(\"x\"); } }", "arquivos")]
    [InlineData("using IO = System.IO; class A { void B() => IO.File.Delete(\"x\"); }", "arquivos")]
    [InlineData("using System.IO; class A { void B() => \\u0046ile.Delete(\"x\"); }", "arquivos")]
    [InlineData("class A { System.Net.Http.HttpClient B = new(); }", "rede")]
    [InlineData("class A { void B() => System.Diagnostics.Process.Start(\"x\"); }", "processos")]
    [InlineData("class A { void B() => Environment.Exit(1); }", "processos")]
    [InlineData("class A { object? B() => Microsoft.Win32.Registry.CurrentUser; }", "registro")]
    [InlineData("class A { [DllImport(\"user32\")] static extern int B(); }", "codigo-nativo")]
    [InlineData("class A { object? B() => Type.GetType(\"System.IO.File\"); }", "codigo-dinamico")]
    [InlineData("class A {\n#if MODBRIDGE\n void B() => System.IO.File.Delete(\"x\");\n#endif\n}", "arquivos")]
    public void Flags_code_that_touches_the_computer(string code, string category) =>
        Assert.Contains(CodeSafety.Scan([("A.cs", code)]).Findings, f => f.Category == category);

    [Theory]
    [InlineData("class A { // File.Delete\n string B = \"File.Delete\"; }")]
    [InlineData("class A { void Process() { } void B() => Process(); }")]
    [InlineData("class A { string B(dynamic e) => e.File; }")]
    [InlineData("class A { string B() => System.IO.Path.Combine(\"a\", \"b\"); }")]
    public void Does_not_flag_harmless_code(string code) => Assert.False(CodeSafety.Scan([("A.cs", code)]).NeedsConsent);

    [Fact]
    public void Consent_is_lost_when_the_flagged_file_changes()
    {
        const string code = "class A { void B() => System.IO.File.Delete(\"x\"); }";
        var before = CodeSafety.Scan([("A.cs", code), ("B.cs", "class B { }")]);

        Assert.Equal(before.Signature, CodeSafety.Scan([("A.cs", code), ("B.cs", "class B { int C; }")]).Signature);
        Assert.NotEqual(before.Signature, CodeSafety.Scan([("A.cs", code.Replace("\"x\"", "\"y\"", StringComparison.Ordinal))]).Signature);
    }

    // ------------------------------------------------------------------ versões e montagem

    [Fact]
    public void Restore_keeps_what_was_there_and_never_touches_the_manifest()
    {
        var project = ScriptProject.Create(Path.Combine(_base, "Versoes"), "Versoes");
        var main = Path.Combine(project.Directory, "Principal", "Main.cs");
        var extra = Path.Combine(project.Directory, "Compartilhado", "Extra.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(main)!);
        Directory.CreateDirectory(Path.GetDirectoryName(extra)!);
        File.WriteAllText(main, "// 1\r\n");
        var versions = new ModVersions(new ProjectSandbox(project.Directory), new DiskProjectWriter());
        versions.Save("um");
        File.WriteAllText(main, "// 2\r\n");
        File.WriteAllText(extra, "// novo\r\n");
        var manifest = File.ReadAllText(project.ManifestPath);
        Assert.Null(versions.Current());

        versions.Restore(1);

        Assert.Equal("// 1\r\n", File.ReadAllText(main));
        Assert.False(File.Exists(extra));
        Assert.Equal(manifest, File.ReadAllText(project.ManifestPath));
        Assert.Equal(1, versions.Current()!.Number);

        versions.Restore(2); // a guardada antes de voltar
        Assert.Equal("// 2\r\n", File.ReadAllText(main));
        Assert.True(File.Exists(extra));
        Assert.Equal(2, versions.List().Count);
    }

    [Fact]
    public void Creates_from_an_example_without_its_state_and_with_the_game()
    {
        var example = ScriptProject.Create(Path.Combine(_base, "Exemplo"), "Exemplo");
        File.WriteAllText(Path.Combine(example.Directory, "Nota.md"), "oi");
        Directory.CreateDirectory(Path.Combine(example.Directory, ".state"));
        File.WriteAllText(Path.Combine(example.Directory, ".state", "x.json"), "{}");
        var card = new ModCard("Meu mod", "minecraft", "Minecraft", "Resumo", ["faz"], [], [], [], "minecraft/x", "Exemplo", true, false);
        var target = Directory.CreateDirectory(Path.Combine(_base, "destino")).FullName;

        var first = ModProjectFactory.Create(card, target, "Meu mod", example.Directory);
        var second = ModProjectFactory.Create(card, target, "Meu mod", null);

        Assert.Equal("Meu mod", ScriptProject.Load(first).Manifest.Name);
        Assert.Equal("minecraft", ScriptProject.Load(first).GetManifestProperty("game")!.Value.GetString());
        Assert.True(File.Exists(Path.Combine(first, "Nota.md")));
        Assert.False(Directory.Exists(Path.Combine(first, ".state")));
        Assert.EndsWith("(2)", second, StringComparison.Ordinal);
        Assert.Single(ScriptProject.Load(second).GetSourceFiles());

        foreach (var (language, extension) in new[] { ("lua", ".lua"), ("typescript", ".ts") })
        {
            var project = ScriptProject.Load(ModProjectFactory.Create(card, target, "Meu mod", null, language));
            Assert.Equal(language, project.Language);
            Assert.EndsWith(extension, Assert.Single(project.GetSourceFiles()), StringComparison.Ordinal);
            Assert.Contains("Main" + extension, ModProjectFactory.BuildPrompt(card with { ExampleId = null }, "x", language), StringComparison.Ordinal);

            // A IA lê a descrição da API, mas não a muda.
            var sandbox = new ProjectSandbox(project.Directory);
            Assert.Contains(sandbox.ListDocs(), d => d.Contains("modbridge", StringComparison.Ordinal));
            Assert.ThrowsAny<Exception>(() => sandbox.ResolveWrite(".modbridge/types/modbridge" + (language == "lua" ? ".lua" : ".d.ts")));
        }
    }
}
