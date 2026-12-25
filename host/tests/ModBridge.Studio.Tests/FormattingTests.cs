using ModBridge.Studio.Language;
using Xunit;

namespace ModBridge.Studio.Tests;

/// <summary>Formatação (documento, trecho e ao digitar).</summary>
public sealed class FormattingTests
{
    [Fact]
    public async Task FormatDocument_FixesIndentationAndSpacing()
    {
        var code = TestUtil.Code("""
            public class C
            {
            public void M()
            {
            int x=1;
                    if(x>0){
            x++;
            }
            }
            }
            """);
        var expected = TestUtil.Code("""
            public class C
            {
                public void M()
                {
                    int x = 1;
                    if (x > 0)
                    {
                        x++;
                    }
                }
            }
            """);
        using var service = new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
        var path = TestUtil.LoosePath("Formatar.cs");
        service.SetDocument(path, code);

        var edits = await service.FormatDocumentAsync(path, TestUtil.Ct);

        Assert.NotEmpty(edits);
        Assert.Equal(expected, TestUtil.ApplyEdits(code, edits));

        // Já formatado: nenhuma edição.
        service.SetDocument(path, expected);
        Assert.Empty(await service.FormatDocumentAsync(path, TestUtil.Ct));
    }

    [Fact]
    public async Task FormatRange_OnlyTouchesTheRange()
    {
        var code = TestUtil.Code("""
            public class C
            {
                public void A()
                {
            int a=1;
                }

                public void B()
                {
            int b=2;
                }
            }
            """);
        using var service = new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
        var path = TestUtil.LoosePath("Trecho.cs");
        service.SetDocument(path, code);

        var (line, _) = TestUtil.Find(code, "int a=1;");
        var edits = await service.FormatRangeAsync(path, line, 1, line, 9, TestUtil.Ct);
        var result = TestUtil.ApplyEdits(code, edits);

        Assert.Contains("        int a = 1;", result, StringComparison.Ordinal);
        Assert.Contains("\nint b=2;", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FormatOnType_CloseBrace_FormatsTheBlockOwner()
    {
        var code = TestUtil.Code("""
            public class C
            {
                public void M()
                {
                    if (true)
                    {
            int x=1;
                    }
                }
            }
            """);
        using var service = new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
        var path = TestUtil.LoosePath("Chave.cs");
        service.SetDocument(path, code);

        // Cursor logo depois do "}" que fecha o if (linha 8).
        var (line, column) = TestUtil.Find(code, "}", occurrence: 0);
        Assert.Equal(8, line);
        var edits = await service.FormatOnTypeAsync(path, line, column + 1, '}', TestUtil.Ct);
        var result = TestUtil.ApplyEdits(code, edits);

        Assert.Equal("            int x = 1;", result.Split('\n')[6]);
        // O resto do documento não muda.
        Assert.Equal(code.Split('\n').Length, result.Split('\n').Length);
    }

    [Fact]
    public async Task FormatOnType_Semicolon_FormatsTheStatement()
    {
        var code = TestUtil.Code("""
            public class C
            {
                public void M()
                {
                    int  y=2+3;
                }
            }
            """);
        using var service = new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
        var path = TestUtil.LoosePath("PontoVirgula.cs");
        service.SetDocument(path, code);

        var (line, column) = TestUtil.Find(code, ";");
        var edits = await service.FormatOnTypeAsync(path, line, column + 1, ';', TestUtil.Ct);

        Assert.Equal("        int y = 2 + 3;", TestUtil.ApplyEdits(code, edits).Split('\n')[4]);
    }

    [Fact]
    public async Task FormatOnType_OtherCharacter_DoesNothing()
    {
        var code = TestUtil.Code("public class C { int  x=1; }");
        using var service = new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
        var path = TestUtil.LoosePath("Nada.cs");
        service.SetDocument(path, code);

        Assert.Empty(await service.FormatOnTypeAsync(path, 1, 10, 'a', TestUtil.Ct));
    }
}
