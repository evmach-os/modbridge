using ModBridge.Scripting;
using System.Text.Json.Nodes;
using Xunit;

namespace ModBridge.Mcp.Tests;

/// <summary><c>verificar_projeto</c> e <c>buscar_documentacao</c>.</summary>
public sealed class VerifyAndDocsTests
{
    [Fact]
    public async Task VerificarProjeto_ReportsCompilerError_WithFileLineColumnAndHint()
    {
        using var project = new TempProject();
        var code = """
            public sealed class MeuMod : ModScript
            {
                public override Task OnStart(ScriptContext ctx)
                {
                    ctx.Log.Info(naoExiste);
                    return Task.CompletedTask;
                }
            }
            """;
        project.Write("Principal/MeuMod.cs", code);
        var (line, column) = McpTest.Find(code, "naoExiste");
        await using var server = project.Server();

        var (isError, result) = await McpTest.CallAsync(server.Protocol, "verificar_projeto");

        Assert.False(isError, result.ToJsonString());
        Assert.False(result["ok"]?.GetValue<bool>());
        Assert.True(result["erros"]?.GetValue<int>() >= 1);
        var diagnostics = Assert.IsType<JsonArray>(result["diagnosticos"]);
        var error = Assert.Single(diagnostics, d => d!["codigo"]?.GetValue<string>() == "CS0103")!;
        Assert.Equal("erro", error["gravidade"]?.GetValue<string>());
        Assert.Equal($"Principal/MeuMod.cs:{line}:{column}", error["local"]?.GetValue<string>());
        Assert.Contains("naoExiste", error["mensagem"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(error["comoResolver"]?.GetValue<string>()));
        Assert.Contains("Corrija", result["proximoPasso"]?.GetValue<string>(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("lua", "return component({\n  onStart = function(ctx)\n    ctx.log.info('oi'\n  end,\n})")]
    [InlineData("typescript", "export default component({\n  onStart(ctx) {\n    ctx.log.info('oi';\n  },\n});")]
    public async Task VerificarProjeto_ReportsScriptErrors(string language, string broken)
    {
        using var project = new TempProject(language: language);
        var file = "Principal/main" + ProjectLanguages.DefaultExtension(language);
        project.Write(file, broken);
        await using var server = project.Server();

        var (_, result) = await McpTest.CallAsync(server.Protocol, "verificar_projeto");
        Assert.False(result["ok"]!.GetValue<bool>());
        var error = Assert.Single(result["diagnosticos"]!.AsArray(), d => d!["codigo"]?.GetValue<string>() == "MB0030")!;
        Assert.StartsWith(file + ":", error["local"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(error["comoResolver"]?.GetValue<string>()));

        project.Write(file, ProjectTemplates.Create(ProjectTemplates.Main, "main", null, language));
        (_, result) = await McpTest.CallAsync(server.Protocol, "verificar_projeto");
        Assert.True(result["ok"]!.GetValue<bool>(), result.ToJsonString());
    }

    [Fact]
    public async Task VerificarProjeto_CleanProject_IsOk_AndMbRulesAreReported()
    {
        using var project = new TempProject();
        project.Write("Principal/MeuMod.cs", """
            public sealed class MeuMod : ModScript
            {
                public override Task OnStart(ScriptContext ctx)
                {
                    ctx.Log.Info("oi");
                    return Task.CompletedTask;
                }
            }
            """);
        await using var server = project.Server();

        var (_, clean) = await McpTest.CallAsync(server.Protocol, "verificar_projeto");
        Assert.True(clean["ok"]?.GetValue<bool>(), clean.ToJsonString());
        Assert.Equal(0, clean["erros"]?.GetValue<int>());

        // Ação síncrona fora de Acoes/Sincronas: regra MB0003 (aviso), com a dica da regra.
        project.Write("Compartilhado/Pular.cs", """
            [Action("pular")]
            public sealed class Pular : ISyncAction
            {
                public void Run(ScriptContext ctx, ActionArgs args) { }
            }
            """);
        var (_, withRule) = await McpTest.CallAsync(server.Protocol, "verificar_projeto");
        Assert.True(withRule["ok"]?.GetValue<bool>()); // aviso não impede de rodar
        var rule = Assert.Single(Assert.IsType<JsonArray>(withRule["diagnosticos"]), d => d!["codigo"]?.GetValue<string>() == "MB0003")!;
        Assert.Equal("aviso", rule["gravidade"]?.GetValue<string>());
        Assert.StartsWith("Compartilhado/Pular.cs:", rule["local"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("Acoes/Sincronas", rule["comoResolver"]?.GetValue<string>(), StringComparison.Ordinal);

        // Sem avisos: só os erros (nenhum).
        var (_, errorsOnly) = await McpTest.CallAsync(server.Protocol, "verificar_projeto", new JsonObject { ["incluir_avisos"] = false });
        Assert.Empty(Assert.IsType<JsonArray>(errorsOnly["diagnosticos"]));
    }

    [Fact]
    public async Task VerificarProjeto_NotAProject_ExplainsWhat()
    {
        var dir = Path.Combine(Path.GetTempPath(), "modbridge-mcp-tests", "nao-e-projeto-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await using var server = new ModBridgeMcpServer(new McpProjectContext(dir));
            var (isError, result) = await McpTest.CallAsync(server.Protocol, "verificar_projeto");
            Assert.True(isError);
            Assert.Contains("modbridge.project.json", result["erro"]?.GetValue<string>(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task BuscarDocumentacao_SearchesProjectAiFolderFirst()
    {
        using var project = new TempProject();
        project.Write(".modbridge/ai/GUIA.md", """
            # Guia do projeto

            ## Eventos

            Classes [OnEvent("tipo")] ficam em Eventos/<tipo>/.

            ## Memória dos personagens

            Use ctx.Memory("Lia") para lembrar fatos entre sessões (palavra-teste: zabumbaxyz).

            ```bash
            # isto não é título (dentro de bloco de código)
            echo lia
            ```
            """);
        project.Write(".modbridge/ai/receitas/memoria.md", """
            # Receita: memória

            Passos para guardar uma lembrança com Remember.
            """);
        await using var server = project.Server();

        var (isError, result) = await McpTest.CallAsync(server.Protocol, "buscar_documentacao", new JsonObject
        {
            ["consulta"] = "memória dos personagens",
            ["maximo"] = 3,
        });

        Assert.False(isError, result.ToJsonString());
        Assert.StartsWith(".modbridge/ai", result["fonte"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(2, result["arquivosPesquisados"]?.GetValue<int>());
        var hits = Assert.IsType<JsonArray>(result["resultados"]);
        var first = Assert.IsType<JsonObject>(hits[0]);
        Assert.Equal("GUIA.md", first["arquivo"]?.GetValue<string>());
        Assert.Contains("Memória dos personagens", first["secao"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("zabumbaxyz", first["trecho"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("echo lia", first["trecho"]?.GetValue<string>(), StringComparison.Ordinal); // "#" no bloco de código não abre seção
        Assert.True(first["linha"]?.GetValue<int>() > 1);

        // Termo raro, sem acento, acha a seção certa; consulta vazia é erro claro.
        var (_, rare) = await McpTest.CallAsync(server.Protocol, "buscar_documentacao", new JsonObject { ["consulta"] = "ZABUMBAXYZ" });
        Assert.Contains("zabumbaxyz", rare["resultados"]?[0]?["trecho"]?.GetValue<string>(), StringComparison.Ordinal);
        var (emptyIsError, empty) = await McpTest.CallAsync(server.Protocol, "buscar_documentacao", new JsonObject());
        Assert.True(emptyIsError);
        Assert.Contains("consulta", empty["erro"]?.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuscarDocumentacao_WithoutAiFolder_UsesEmbeddedDocs()
    {
        Assert.NotEmpty(DocumentationSearch.Embedded);
        Assert.Contains(DocumentationSearch.Embedded, d => d.Name == "docs/SCRIPTS.md");

        using var project = new TempProject();
        await using var server = project.Server();
        var (isError, result) = await McpTest.CallAsync(server.Protocol, "buscar_documentacao", new JsonObject { ["consulta"] = "OnEvent" });

        Assert.False(isError, result.ToJsonString());
        Assert.Contains("embutida", result["fonte"]?.GetValue<string>(), StringComparison.Ordinal);
        var hits = Assert.IsType<JsonArray>(result["resultados"]);
        Assert.NotEmpty(hits);
        Assert.All(hits, h => Assert.StartsWith("docs/", h!["arquivo"]?.GetValue<string>(), StringComparison.Ordinal));
    }

    [Fact]
    public void DocumentationSearch_TermsAndRanking()
    {
        Assert.Equal(new[] { "companion.interact", "companion", "interact" }, DocumentationSearch.Terms("o companion.interact"));
        Assert.Equal(new[] { "acao", "assincrona" }, DocumentationSearch.Terms("Ação assíncrona"));

        var files = new[]
        {
            new DocFile("a.md", "# A\n\n## Outra coisa\n\nmenciona assincrona uma vez.\n"),
            new DocFile("b.md", "# B\n\n## Ação assíncrona\n\nIAsyncAction: ação assíncrona em Acoes/Assincronas.\n"),
        };
        var hits = DocumentationSearch.Search(files, "ação assíncrona", 5);
        Assert.Equal("b.md", hits[0].File);
        Assert.Equal("B › Ação assíncrona", hits[0].Section);
        Assert.Equal(3, hits[0].Line);
    }
}
