using System.Collections.Concurrent;
using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Authoring.Agents;
using ModBridge.Authoring.Coding;
using ModBridge.Scripting;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.Authoring.Tests;

/// <summary>A IA de programação contra o motor falso (gRPC de verdade, respostas do teste).</summary>
public sealed class CodingAgentTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("mb-codigo-").FullName;
    private readonly ScriptProject _project;
    private readonly ConcurrentQueue<AgentStep> _steps = new();

    public CodingAgentTests()
    {
        _project = ScriptProject.Create(Path.Combine(_base, "Teste"), "Teste");
        File.WriteAllText(Main, "using ModBridge.Scripting;\r\n\r\npublic sealed class Main : ModScript\r\n{\r\n}\r\n");
    }

    private string Main
    {
        get
        {
            var folder = Path.Combine(_project.Directory, "Principal");
            Directory.CreateDirectory(folder);
            return Path.Combine(folder, "Main.cs");
        }
    }

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_base, recursive: true);

    private CodingAgent Agent() => new(_project, new EditSession(new ProjectSandbox(_project.Directory), new DiskProjectWriter()), _steps.Enqueue);

    private static AgentModelChoice Choice(FakeMotor motor, string? model = null) => new(new AiProfile { Name = "teste" }, model, motor.AddressText);

    private static FakeReply Call(string tool, object args) => new(string.Empty, [(tool, JsonSerializer.Serialize(args))]);

    [Fact]
    public async Task Edits_compiles_fixes_applies_and_undoes()
    {
        var step = 0;
        await using var motor = await FakeMotor.StartAsync(new FakeMotorOptions
        {
            Responder = r => step++ switch
            {
                0 => Call("ler_arquivo", new { caminho = "Principal/Main.cs" }),
                1 => Call("escrever_arquivo", new { caminho = "Compartilhado/Util.cs", conteudo = "public static class Util\n{\n    public static int Dobro(int x) => y * 2;\n}\n" }),
                2 => new FakeReply("Pronto."), // não compila: o host devolve o erro
                3 => Call("editar_arquivo", new { caminho = "Compartilhado/Util.cs", trecho_antigo = "y * 2", trecho_novo = "x * 2" }),
                _ => new FakeReply("Corrigido."),
            },
        });
        await using var agent = Agent();

        var result = await agent.RunAsync("crie um Util com Dobro", Choice(motor), Ct);

        Assert.Equal("Corrigido.", result.Reply);
        Assert.Empty(result.Build!.Errors);
        var change = Assert.Single(result.Changes);
        Assert.True(change.IsNew);
        Assert.Equal(4, change.Added);
        Assert.Contains(motor.Requests, r => r.Text.Contains("CS0103", StringComparison.Ordinal));
        Assert.Contains(motor.Requests, r => r.ToolResults.Any(t => t.Content.Contains("class Main", StringComparison.Ordinal)));
        var util = Path.Combine(_project.Directory, "Compartilhado", "Util.cs");
        Assert.False(File.Exists(util)); // proposta: nada no disco antes de aplicar

        agent.Edits.Apply("teste");
        Assert.Contains("x * 2", File.ReadAllText(util), StringComparison.Ordinal);
        agent.Edits.Undo();
        Assert.False(File.Exists(util));
    }

    [Fact]
    public async Task Tool_call_that_leaves_the_project_gets_an_error_and_reads_nothing()
    {
        File.WriteAllText(Path.Combine(_base, "segredo.txt"), "SENHA-SECRETA");
        var step = 0;
        await using var motor = await FakeMotor.StartAsync(new FakeMotorOptions
        {
            Responder = r => step++ switch
            {
                0 => Call("ler_arquivo", new { caminho = "../segredo.txt" }),
                1 => Call("escrever_arquivo", new { caminho = "../invasao.cs", conteudo = "x" }),
                _ => new FakeReply("ok"),
            },
        });
        await using var agent = Agent();

        var result = await agent.RunAsync("leia", Choice(motor), Ct);

        Assert.Empty(result.Changes);
        Assert.False(File.Exists(Path.Combine(_base, "invasao.cs")));
        Assert.All(motor.Requests, r => Assert.DoesNotContain("SENHA-SECRETA", string.Join('\n', r.ToolResults.Select(t => t.Content)), StringComparison.Ordinal));
        Assert.Equal(2, _steps.Count(s => s is { Kind: "tool", Ok: false }));
    }

    [Theory]
    [InlineData("anthropic:claude-haiku-5-5")]
    [InlineData("openrouter:dono/modelo")]
    public async Task Online_model_without_consent_sends_nothing(string model)
    {
        await using var motor = await FakeMotor.StartAsync();
        await using var agent = Agent();

        await Assert.ThrowsAsync<OnlineConsentException>(() => agent.RunAsync("oi", Choice(motor, model), Ct));

        Assert.Empty(motor.Requests);
        Assert.Empty(motor.OpenSessions);
    }

    [Fact]
    public async Task Apply_and_undo_refuse_files_changed_outside()
    {
        await using var agent = Agent();
        var edits = agent.Edits;
        edits.Replace("Principal/Main.cs", "class Main", "class Principal");
        var original = File.ReadAllText(Main);
        File.WriteAllText(Main, original + "// editado por fora\r\n");
        Assert.Throws<AuthoringException>(() => edits.Apply("x"));
        Assert.Contains("editado por fora", File.ReadAllText(Main), StringComparison.Ordinal);

        File.WriteAllText(Main, original);
        edits.Apply("x");
        Assert.Contains("\r\n", File.ReadAllText(Main), StringComparison.Ordinal);
        File.AppendAllText(Main, "// depois");
        Assert.Throws<AuthoringException>(() => edits.Undo());
        File.WriteAllText(Main, original.Replace("class Main", "class Principal", StringComparison.Ordinal));
        edits.Undo();
        Assert.Equal(original, File.ReadAllText(Main));
    }

    [Fact]
    public void Diff_shows_only_the_change_with_context()
    {
        var before = string.Join('\n', Enumerable.Range(1, 40).Select(i => $"linha {i}"));
        var lines = TextDiff.Compute(before, before.Replace("linha 20\n", "linha 20b\nnova\n", StringComparison.Ordinal));

        Assert.Equal(["gap", "same", "same", "same", "del", "add", "add", "same", "same", "same", "gap"], lines.Select(l => l.Kind));
        Assert.Empty(TextDiff.Compute(before, before));
    }
}
