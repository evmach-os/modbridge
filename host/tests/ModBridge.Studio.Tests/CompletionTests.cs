using ModBridge.Sdk;
using ModBridge.Studio.Language;
using Xunit;

namespace ModBridge.Studio.Tests;

/// <summary>Autocomplete, ajuda de assinatura e hover.</summary>
public sealed class CompletionTests
{
    private static readonly string s_memberAccessCode = TestUtil.Code("""
        public sealed class Principal : IModScript
        {
            public Task OnStart(ScriptContext ctx)
            {
                ctx.
                return Task.CompletedTask;
            }
        }
        """);

    [Fact]
    public async Task Completion_ListsScriptContextMembers_WhenEnabled()
    {
        using var service = new LanguageService();
        var path = TestUtil.LoosePath("Principal.cs");
        service.SetDocument(path, s_memberAccessCode);
        var (line, column) = TestUtil.Find(s_memberAccessCode, "ctx.", occurrence: 0, offset: 4);

        var list = await service.GetCompletionsAsync(path, line, column, TestUtil.Ct);

        Assert.True(service.IsCompletionServiceCreated);
        Assert.Contains(list.Items, i => i.Label == "Session" && i.Kind == "Property");
        Assert.Contains(list.Items, i => i.Label == "Log");
        Assert.Contains(list.Items, i => i.Label == "State");
        var session = list.Items.First(i => i.Label == "Session");
        Assert.Equal("Session", session.InsertText);
        Assert.Equal((line, column), (session.ReplaceStartLine, session.ReplaceStartColumn));
        Assert.False(string.IsNullOrEmpty(session.Data));

        var resolved = await service.ResolveCompletionAsync(path, session, TestUtil.Ct);
        Assert.False(string.IsNullOrWhiteSpace(resolved.Detail));
        Assert.Contains("Session", resolved.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Completion_Disabled_ReturnsEmptyAndNeverCreatesTheService()
    {
        using var service = new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
        var path = TestUtil.LoosePath("Principal.cs");
        service.SetDocument(path, s_memberAccessCode);
        var (line, column) = TestUtil.Find(s_memberAccessCode, "ctx.", occurrence: 0, offset: 4);

        var list = await service.GetCompletionsAsync(path, line, column, TestUtil.Ct);
        var signature = await service.GetSignatureHelpAsync(path, line, column, TestUtil.Ct);

        Assert.Empty(list.Items);
        Assert.Null(signature);
        Assert.False(service.CompletionEnabled);
        Assert.False(service.IsCompletionServiceCreated);

        // As outras funções continuam funcionando sem criar o serviço de completion.
        await service.GetSemanticTokensAsync(path, TestUtil.Ct);
        await service.GetDiagnosticsAsync(path, TestUtil.Ct);
        await service.GetHoverAsync(path, line, column - 2, TestUtil.Ct);
        Assert.False(service.IsCompletionServiceCreated);
    }

    [Fact]
    public async Task Completion_Toggle_ReleasesAndRecreatesLazily()
    {
        using var service = new LanguageService();
        var path = TestUtil.LoosePath("Principal.cs");
        service.SetDocument(path, s_memberAccessCode);
        var (line, column) = TestUtil.Find(s_memberAccessCode, "ctx.", occurrence: 0, offset: 4);

        Assert.False(service.IsCompletionServiceCreated);
        Assert.NotEmpty((await service.GetCompletionsAsync(path, line, column, TestUtil.Ct)).Items);
        Assert.True(service.IsCompletionServiceCreated);

        service.CompletionEnabled = false;
        Assert.False(service.IsCompletionServiceCreated);
        Assert.Empty((await service.GetCompletionsAsync(path, line, column, TestUtil.Ct)).Items);
        Assert.False(service.IsCompletionServiceCreated);

        service.CompletionEnabled = true;
        Assert.False(service.IsCompletionServiceCreated);
        Assert.NotEmpty((await service.GetCompletionsAsync(path, line, column, TestUtil.Ct)).Items);
        Assert.True(service.IsCompletionServiceCreated);
    }

    [Fact]
    public async Task SignatureHelp_InsideLogInfo()
    {
        var code = TestUtil.Code("""
            public sealed class Principal : IModScript
            {
                public Task OnStart(ScriptContext ctx)
                {
                    ctx.Log.Info("oi");
                    return Task.CompletedTask;
                }
            }
            """);
        using var service = new LanguageService();
        var path = TestUtil.LoosePath("Assinatura.cs");
        service.SetDocument(path, code);
        var (line, column) = TestUtil.Find(code, "Info(", offset: 5);

        var help = await service.GetSignatureHelpAsync(path, line, column, TestUtil.Ct);

        Assert.NotNull(help);
        Assert.Equal(0, help.ActiveParameter);
        var active = help.Signatures[help.ActiveSignature];
        Assert.Contains("Info", active.Label, StringComparison.Ordinal);
        var parameter = Assert.Single(active.Parameters);
        Assert.Contains("message", parameter.Label, StringComparison.Ordinal);
        Assert.Contains(parameter.Label, active.Label, StringComparison.Ordinal);

        // Fora dos parênteses não há ajuda.
        var (outsideLine, outsideColumn) = TestUtil.Find(code, "return");
        Assert.Null(await service.GetSignatureHelpAsync(path, outsideLine, outsideColumn, TestUtil.Ct));
    }

    [Fact]
    public async Task SignatureHelp_ActiveParameterFollowsCommas()
    {
        var code = TestUtil.Code("""
            public static class Conta
            {
                public static int Soma(int a, int b, int c) => a + b + c;

                public static int Usa() => Soma(1, 2, 3);
            }
            """);
        using var service = new LanguageService();
        var path = TestUtil.LoosePath("Virgulas.cs");
        service.SetDocument(path, code);
        var (line, column) = TestUtil.Find(code, "3)");

        var help = await service.GetSignatureHelpAsync(path, line, column, TestUtil.Ct);

        Assert.NotNull(help);
        Assert.Equal(2, help.ActiveParameter);
        Assert.Equal(3, help.Signatures[help.ActiveSignature].Parameters.Count);
    }

    [Fact]
    public async Task Hover_OnSdkType_ShowsSignatureAndDocumentation()
    {
        var code = TestUtil.Code("""
            public sealed class Principal : IModScript
            {
                public Task OnStart(ScriptContext ctx)
                {
                    GameSession sessao = ctx.Session;
                    ctx.Log.Info(sessao.Id);
                    return Task.CompletedTask;
                }
            }
            """);
        using var service = new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
        var path = TestUtil.LoosePath("Hover.cs");
        service.SetDocument(path, code);
        var (line, column) = TestUtil.Find(code, "GameSession", offset: 3);

        var hover = await service.GetHoverAsync(path, line, column, TestUtil.Ct);

        Assert.NotNull(hover);
        Assert.Contains("class ModBridge.Sdk.GameSession", hover.Markdown, StringComparison.Ordinal);
        Assert.StartsWith("```csharp", hover.Markdown, StringComparison.Ordinal);
        var (startLine, startColumn) = TestUtil.Find(code, "GameSession");
        Assert.Equal((startLine, startColumn), (hover.StartLine, hover.StartColumn));
        Assert.Equal(startColumn + "GameSession".Length, hover.EndColumn);

        // Com o XML de documentação do SDK ao lado da DLL, o resumo aparece.
        var xml = Path.ChangeExtension(typeof(GameSession).Assembly.Location, ".xml");
        if (File.Exists(xml))
        {
            Assert.Contains("sessão de jogo", hover.Markdown, StringComparison.Ordinal);
        }

        // Variável local: prefixo de tipo de símbolo.
        var (localLine, localColumn) = TestUtil.Find(code, "sessao.Id");
        var local = await service.GetHoverAsync(path, localLine, localColumn, TestUtil.Ct);
        Assert.NotNull(local);
        Assert.Contains("(variável local) GameSession sessao", local.Markdown, StringComparison.Ordinal);
        Assert.False(service.IsCompletionServiceCreated);
    }
}
