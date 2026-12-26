using ModBridge.Studio.Language;
using Xunit;

namespace ModBridge.Studio.Tests;

/// <summary>Diagnósticos do compilador e regras MB0001–MB0006 (STUDIO-CONTRACTS §6).</summary>
public sealed class DiagnosticsTests
{
    private const string Handler = """
        public Task HandleAsync(ScriptContext ctx, GameEvent e) => Task.CompletedTask;
        """;

    [Fact]
    public async Task SyntaxError_HasCorrectLineAndColumn()
    {
        var code = TestUtil.Code("""
            public class C
            {
                public void M()
                {
                    int x = 1
                }
            }
            """);
        using var service = new LanguageService();
        var path = TestUtil.LoosePath("Erro.cs");
        service.SetDocument(path, code);

        var diagnostics = await service.GetDiagnosticsAsync(path, TestUtil.Ct);

        var error = Assert.Single(diagnostics, d => d.Id == "CS1002");
        Assert.Equal("error", error.Severity);
        Assert.Equal(5, error.StartLine);
        Assert.Equal(18, error.StartColumn);
        Assert.Equal(path, error.File, ignoreCase: true);
    }

    /// <summary>Num projeto em Lua ou TypeScript, o painel Problemas mostra o texto do editor, antes de salvar.</summary>
    [Theory]
    [InlineData("lua", ".lua", "return {")]
    [InlineData("typescript", ".ts", "export default {")]
    public async Task ScriptProject_ReportsUnsavedErrors(string language, string extension, string broken)
    {
        var dir = Directory.CreateTempSubdirectory("mb-lang-").FullName;
        try
        {
            ModBridge.Scripting.ScriptProject.Create(dir, "x", null, language);
            var path = Path.Combine(dir, "Principal", "a" + extension);
            using var service = new LanguageService();
            service.OpenProject(dir);

            service.SetDocument(path, "\n" + broken);
            var error = Assert.Single(await service.GetDiagnosticsAsync(path, TestUtil.Ct));
            Assert.Equal(("MB0030", "error"), (error.Id, error.Severity));
            Assert.Contains(await service.GetProjectDiagnosticsAsync(TestUtil.Ct), d => d.File == path);

            service.SetDocument(path, ModBridge.Scripting.ProjectTemplates.Create("main", "a", null, language));
            Assert.Empty(await service.GetProjectDiagnosticsAsync(TestUtil.Ct));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ValidCode_HasNoErrors_AndUsesGlobalUsings()
    {
        var code = TestUtil.Code("""
            public sealed class Principal : IModScript
            {
                public Task OnStart(ScriptContext ctx)
                {
                    var lista = new List<int> { 1, 2, 3 };
                    ctx.Log.Info(lista.Sum().ToString());
                    return Task.CompletedTask;
                }
            }
            """);
        using var service = new LanguageService();
        var path = TestUtil.LoosePath("Principal.cs");
        service.SetDocument(path, code);

        var diagnostics = await service.GetDiagnosticsAsync(path, TestUtil.Ct);

        Assert.DoesNotContain(diagnostics, d => d.Severity == "error");
    }

    [Fact]
    public async Task MB0001_EventFolderRequiresMatchingOnEvent()
    {
        using var project = new TempProject();
        var missing = project.Write("Eventos/entity.died/SemAtributo.cs", $$"""
            public sealed class SemAtributo : IEventHandler
            {
                {{Handler}}
            }
            """);
        var mismatch = project.Write("Eventos/entity.died/OutroTipo.cs", $$"""
            [OnEvent("companion.interact")]
            public sealed class OutroTipo : IEventHandler
            {
                {{Handler}}
            }
            """);
        var ok = project.Write("Eventos/entity.died/Certo.cs", $$"""
            [OnEvent("entity.died")]
            public sealed class Certo : IEventHandler
            {
                {{Handler}}
            }
            """);
        using var service = OpenProject(project);

        Assert.Contains(await service.GetDiagnosticsAsync(missing, TestUtil.Ct), d => d.Id == "MB0001" && d.Severity == "warning");
        var mismatchDiagnostic = Assert.Single(await service.GetDiagnosticsAsync(mismatch, TestUtil.Ct), d => d.Id == "MB0001");
        Assert.Equal(1, mismatchDiagnostic.StartLine);
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(ok, TestUtil.Ct), d => d.Id.StartsWith("MB", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MB0002_UnknownEventType()
    {
        using var project = new TempProject();
        var unknown = project.Write("Eventos/foo.bar/Desconhecido.cs", $$"""
            [OnEvent("foo.bar")]
            public sealed class Desconhecido : IEventHandler
            {
                {{Handler}}
            }
            """);
        var wildcard = project.Write("Eventos/Curinga.cs", $$"""
            [OnEvent("entity.*")]
            public sealed class Curinga : IEventHandler
            {
                {{Handler}}
            }
            """);
        using var service = OpenProject(project);

        var diagnostic = Assert.Single(await service.GetDiagnosticsAsync(unknown, TestUtil.Ct), d => d.Id == "MB0002");
        Assert.Equal("warning", diagnostic.Severity);
        Assert.Equal(TestUtil.Find(File.ReadAllText(unknown), "\"foo.bar\""), (diagnostic.StartLine, diagnostic.StartColumn));
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(wildcard, TestUtil.Ct), d => d.Id.StartsWith("MB", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MB0001_WildcardFolderUsesTodos()
    {
        using var project = new TempProject();
        var ok = project.Write("Eventos/entity.todos/QualquerEntidade.cs", $$"""
            [OnEvent("entity.*")]
            public sealed class QualquerEntidade : IEventHandler
            {
                {{Handler}}
            }
            """);
        // entity.died casa com entity.* (pasta curinga agrupa); companion.interact não casa → MB0001.
        var narrower = project.Write("Eventos/entity.todos/SoMortes.cs", $$"""
            [OnEvent("entity.died")]
            public sealed class SoMortes : IEventHandler
            {
                {{Handler}}
            }
            """);
        var mismatch = project.Write("Eventos/entity.todos/Interacao.cs", $$"""
            [OnEvent("companion.interact")]
            public sealed class Interacao : IEventHandler
            {
                {{Handler}}
            }
            """);
        var all = project.Write("Eventos/todos/Tudo.cs", $$"""
            [OnEvent("*")]
            public sealed class Tudo : IEventHandler
            {
                {{Handler}}
            }
            """);
        using var service = OpenProject(project);

        Assert.DoesNotContain(await service.GetDiagnosticsAsync(ok, TestUtil.Ct), d => d.Id == "MB0001");
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(all, TestUtil.Ct), d => d.Id == "MB0001");
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(narrower, TestUtil.Ct), d => d.Id == "MB0001");
        Assert.Contains(await service.GetDiagnosticsAsync(mismatch, TestUtil.Ct), d => d.Id == "MB0001");
    }

    [Fact]
    public async Task MB0003_ActionOutsideItsFolder()
    {
        using var project = new TempProject();
        var wrong = project.Write("Compartilhado/Pular.cs", """
            [Action("pular")]
            public sealed class Pular : ISyncAction
            {
                public void Run(ScriptContext ctx, ActionArgs args) { }
            }
            """);
        var wrongAsync = project.Write("Acoes/Sincronas/Andar.cs", """
            [Action("andar")]
            public sealed class Andar : IAsyncAction
            {
                public Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct) => Task.CompletedTask;
            }
            """);
        var right = project.Write("Acoes/Sincronas/Abaixar.cs", """
            [Action("abaixar")]
            public sealed class Abaixar : ISyncAction
            {
                public void Run(ScriptContext ctx, ActionArgs args) { }
            }
            """);
        var rightAsync = project.Write("Acoes/Assincronas/Correr.cs", """
            [Action("correr")]
            public sealed class Correr : IAsyncAction
            {
                public Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct) => Task.CompletedTask;
            }
            """);
        using var service = OpenProject(project);

        Assert.Single(await service.GetDiagnosticsAsync(wrong, TestUtil.Ct), d => d.Id == "MB0003");
        Assert.Single(await service.GetDiagnosticsAsync(wrongAsync, TestUtil.Ct), d => d.Id == "MB0003");
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(right, TestUtil.Ct), d => d.Id.StartsWith("MB", StringComparison.Ordinal));
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(rightAsync, TestUtil.Ct), d => d.Id.StartsWith("MB", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MB0004_SyncActionMustNotWait()
    {
        using var project = new TempProject();
        var blocking = project.Write("Acoes/Sincronas/Bloqueia.cs", """
            [Action("bloqueia")]
            public sealed class Bloqueia : ISyncAction
            {
                public void Run(ScriptContext ctx, ActionArgs args)
                {
                    Task.Delay(1).Wait();
                    var n = Task.FromResult(1).Result;
                    Task.Delay(1).GetAwaiter().GetResult();
                    ctx.Log.Info(n.ToString());
                }
            }
            """);
        var awaiting = project.Write("Acoes/Sincronas/Espera.cs", """
            [Action("espera")]
            public sealed class Espera : ISyncAction
            {
                public async void Run(ScriptContext ctx, ActionArgs args)
                {
                    await Task.Delay(1);
                }
            }
            """);
        var fine = project.Write("Acoes/Sincronas/Rapida.cs", """
            [Action("rapida")]
            public sealed class Rapida : ISyncAction
            {
                public void Run(ScriptContext ctx, ActionArgs args)
                {
                    Func<Task> depois = async () => await Task.Delay(1);
                    ctx.Log.Info("ok");
                }
            }
            """);
        using var service = OpenProject(project);

        var blockingDiagnostics = (await service.GetDiagnosticsAsync(blocking, TestUtil.Ct)).Where(d => d.Id == "MB0004").ToList();
        Assert.Equal(3, blockingDiagnostics.Count);
        Assert.All(blockingDiagnostics, d => Assert.Equal("warning", d.Severity));
        Assert.Single(await service.GetDiagnosticsAsync(awaiting, TestUtil.Ct), d => d.Id == "MB0004");
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(fine, TestUtil.Ct), d => d.Id == "MB0004");
    }

    [Fact]
    public async Task MB0005_DuplicateActionNames()
    {
        using var project = new TempProject();
        var first = project.Write("Acoes/Sincronas/PularA.cs", """
            [Action("pular")]
            public sealed class PularA : ISyncAction
            {
                public void Run(ScriptContext ctx, ActionArgs args) { }
            }
            """);
        var second = project.Write("Acoes/Sincronas/PularB.cs", """
            [Action("pular")]
            public sealed class PularB : ISyncAction
            {
                public void Run(ScriptContext ctx, ActionArgs args) { }
            }
            """);
        var other = project.Write("Acoes/Sincronas/Agachar.cs", """
            [Action("agachar")]
            public sealed class Agachar : ISyncAction
            {
                public void Run(ScriptContext ctx, ActionArgs args) { }
            }
            """);
        using var service = OpenProject(project);

        var firstDiagnostic = Assert.Single(await service.GetDiagnosticsAsync(first, TestUtil.Ct), d => d.Id == "MB0005");
        Assert.Equal("error", firstDiagnostic.Severity);
        Assert.Single(await service.GetDiagnosticsAsync(second, TestUtil.Ct), d => d.Id == "MB0005");
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(other, TestUtil.Ct), d => d.Id == "MB0005");

        var projectDiagnostics = await service.GetProjectDiagnosticsAsync(TestUtil.Ct);
        Assert.Equal(2, projectDiagnostics.Count(d => d.Id == "MB0005"));

        // Renomeando no editor (sem salvar), o erro some.
        service.SetDocument(second, File.ReadAllText(second).Replace("\"pular\"", "\"pular2\"", StringComparison.Ordinal));
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(first, TestUtil.Ct), d => d.Id == "MB0005");
    }

    [Fact]
    public async Task MB0006_ComponentIgnoredByRuntime()
    {
        using var project = new TempProject();
        var noAttribute = project.Write("Eventos/entity.died/SemAtributo.cs", $$"""
            public sealed class SemAtributo : IEventHandler
            {
                {{Handler}}
            }
            """);
        var notPublic = project.Write("Eventos/entity.died/Interna.cs", $$"""
            [OnEvent("entity.died")]
            internal sealed class Interna : IEventHandler
            {
                {{Handler}}
            }
            """);
        var abstractConnection = project.Write("Conexoes/Base.cs", """
            public abstract class Base : IConnectionHandler
            {
                public Task OnConnectedAsync(ScriptContext ctx) => Task.CompletedTask;
                public Task OnDisconnectedAsync(ScriptContext ctx, string reason) => Task.CompletedTask;
            }
            """);
        var noActionAttribute = project.Write("Acoes/Sincronas/SemNome.cs", """
            public sealed class SemNome : ISyncAction
            {
                public void Run(ScriptContext ctx, ActionArgs args) { }
            }
            """);
        var fine = project.Write("Conexoes/Conexao.cs", """
            public sealed class Conexao : IConnectionHandler
            {
                public Task OnConnectedAsync(ScriptContext ctx) => Task.CompletedTask;
                public Task OnDisconnectedAsync(ScriptContext ctx, string reason) => Task.CompletedTask;
            }
            """);
        using var service = OpenProject(project);

        foreach (var path in new[] { noAttribute, notPublic, abstractConnection, noActionAttribute })
        {
            var diagnostic = Assert.Single(await service.GetDiagnosticsAsync(path, TestUtil.Ct), d => d.Id == "MB0006");
            Assert.Equal("info", diagnostic.Severity);
        }

        Assert.DoesNotContain(await service.GetDiagnosticsAsync(fine, TestUtil.Ct), d => d.Id.StartsWith("MB", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ProjectFiles_ExcludeBinObjStateAndStudio()
    {
        using var project = new TempProject();
        project.Write("Compartilhado/Ajuda.cs", "public static class Ajuda { public static int Dobro(int x) => x * 2; }");
        project.Write("bin/Debug/Copia.cs", "public static class Ajuda { }");
        project.Write("obj/Gerado.cs", "isto não compila");
        project.Write(".state/Lixo.cs", "isto também não");
        project.Write(".studio/Lixo.cs", "nem isto");
        var user = project.Write("Principal/Usa.cs", """
            public sealed class Usa : IModScript
            {
                public Task OnStart(ScriptContext ctx)
                {
                    ctx.Log.Info(Ajuda.Dobro(2).ToString());
                    return Task.CompletedTask;
                }
            }
            """);
        using var service = OpenProject(project);

        var diagnostics = await service.GetProjectDiagnosticsAsync(TestUtil.Ct);

        Assert.DoesNotContain(diagnostics, d => d.Severity == "error");
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(user, TestUtil.Ct), d => d.Severity == "error");
    }

    private static LanguageService OpenProject(TempProject project)
    {
        var service = new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
        service.OpenProject(project.Root);
        return service;
    }
}
