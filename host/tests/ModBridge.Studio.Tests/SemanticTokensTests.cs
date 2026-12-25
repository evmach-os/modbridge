using ModBridge.Studio.Language;
using Xunit;

namespace ModBridge.Studio.Tests;

/// <summary>Cores: só pela classificação do Roslyn (palavras contextuais só onde são palavra-chave).</summary>
public sealed class SemanticTokensTests
{
    [Fact]
    public void Legend_FollowsContract()
    {
        string[] expected =
        [
            "keyword", "controlKeyword", "namespace", "class", "record", "struct", "interface", "enum", "enumMember",
            "delegate", "typeParameter", "method", "extensionMethod", "property", "field", "event", "parameter",
            "variable", "constant", "label", "string", "stringEscape", "number", "comment", "xmlDoc", "operator",
            "preprocessor", "excluded",
        ];
        Assert.Equal(expected, LanguageService.TokenTypes.ToArray());
        Assert.Equal(new[] { "static" }, LanguageService.TokenModifiers.ToArray());
    }

    [Fact]
    public async Task Var_IsKeywordOnlyWhereItIsTheImplicitType()
    {
        var code = TestUtil.Code("""
            public static class Exemplo
            {
                public static int Implicito()
                {
                    var x = 1;
                    return x;
                }

                public static int ComoNome()
                {
                    int var = 2;
                    return var;
                }
            }
            """);
        var tokens = await ClassifyAsync(code);

        Assert.Equal("keyword", TestUtil.TokenAt(tokens, TestUtil.Find(code, "var x"))?.Type);
        Assert.Equal("variable", TestUtil.TokenAt(tokens, TestUtil.Find(code, "var = 2"))?.Type);
        Assert.Equal("variable", TestUtil.TokenAt(tokens, TestUtil.Find(code, "var;"))?.Type);
        Assert.Equal("variable", TestUtil.TokenAt(tokens, TestUtil.Find(code, "x = 1"))?.Type);
    }

    [Fact]
    public async Task AsyncAwait_AreKeywordsOnlyInsideAsyncCode()
    {
        var code = TestUtil.Code("""
            public static class Exemplo
            {
                public static async Task Esperar()
                {
                    await Task.Delay(1);
                }

                public static int ComoNomes()
                {
                    int async = 1;
                    int await = 2;
                    return async + await;
                }
            }
            """);
        var tokens = await ClassifyAsync(code);

        Assert.Equal("keyword", TestUtil.TokenAt(tokens, TestUtil.Find(code, "async Task"))?.Type);
        Assert.Contains(TestUtil.TokenAt(tokens, TestUtil.Find(code, "await Task"))?.Type, new[] { "keyword", "controlKeyword" });
        Assert.Equal("variable", TestUtil.TokenAt(tokens, TestUtil.Find(code, "async = 1"))?.Type);
        Assert.Equal("variable", TestUtil.TokenAt(tokens, TestUtil.Find(code, "await = 2"))?.Type);
        Assert.Equal("variable", TestUtil.TokenAt(tokens, TestUtil.Find(code, "async + await"))?.Type);

        // Task.Delay: método estático (modificador "static" vem do span aditivo do Roslyn).
        var delay = TestUtil.TokenAt(tokens, TestUtil.Find(code, "Delay"));
        Assert.NotNull(delay);
        Assert.Equal("method", delay.Type);
        Assert.True(delay.IsStatic);
        Assert.Equal("class", TestUtil.TokenAt(tokens, TestUtil.Find(code, "Task.Delay"))?.Type);
    }

    [Fact]
    public async Task Record_IsKeywordInDeclarationAndRecordTypeInUse()
    {
        var code = TestUtil.Code("""
            public record Pessoa(string Nome);

            public static class Uso
            {
                public static string Criar()
                {
                    var record = new Pessoa("Ana");
                    return record.Nome;
                }
            }
            """);
        var tokens = await ClassifyAsync(code);

        Assert.Equal("keyword", TestUtil.TokenAt(tokens, TestUtil.Find(code, "record Pessoa"))?.Type);
        Assert.Equal("record", TestUtil.TokenAt(tokens, TestUtil.Find(code, "Pessoa(\"Ana\")"))?.Type);
        Assert.Equal("variable", TestUtil.TokenAt(tokens, TestUtil.Find(code, "record = new"))?.Type);
        Assert.Equal("property", TestUtil.TokenAt(tokens, TestUtil.Find(code, "Nome;"))?.Type);
        Assert.Equal("string", TestUtil.TokenAt(tokens, TestUtil.Find(code, "\"Ana\""))?.Type);
    }

    [Fact]
    public async Task MultiLineComment_IsSplitPerLine_AndEscapesInsideStrings()
    {
        var code = TestUtil.Code("""
            /* linha um
               linha dois */
            public static class Texto
            {
                public const string Valor = "a\tb";
            }
            """);
        var tokens = await ClassifyAsync(code);

        var comments = tokens.Where(t => t.Type == "comment").ToList();
        Assert.Contains(comments, t => t.Line == 1 && t.Text == "/* linha um");
        Assert.Contains(comments, t => t.Line == 2 && t.Text.EndsWith("linha dois */", StringComparison.Ordinal));

        var escape = TestUtil.TokenAt(tokens, TestUtil.Find(code, "\\t"));
        Assert.NotNull(escape);
        Assert.Equal("stringEscape", escape.Type);
        Assert.Equal("string", TestUtil.TokenAt(tokens, TestUtil.Find(code, "\"a"))?.Type);
        Assert.Equal("constant", TestUtil.TokenAt(tokens, TestUtil.Find(code, "Valor"))?.Type);
    }

    private static async Task<IReadOnlyList<DecodedToken>> ClassifyAsync(string code)
    {
        using var service = new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
        var path = TestUtil.LoosePath("Cores.cs");
        service.SetDocument(path, code);
        var data = await service.GetSemanticTokensAsync(path, TestUtil.Ct);
        Assert.NotEmpty(data);
        return TestUtil.Decode(data, code);
    }
}
