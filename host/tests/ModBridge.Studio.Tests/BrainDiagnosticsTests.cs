using ModBridge.Scripting;
using ModBridge.Studio.Language;
using Xunit;

namespace ModBridge.Studio.Tests;

/// <summary>Regras dos cérebros de IA (IA-CONTRACTS §6): MB0007–MB0010, MB0005/MB0006 ampliadas, grupo e modelo.</summary>
public sealed class BrainDiagnosticsTests
{
    private const string Members = """
            protected override void Perceive(Perception p, BrainCycle cycle) => p.Prompt("decida");

            protected override Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct) =>
                Task.CompletedTask;
        """;

    private const string Manifest = """
        {
          "formatVersion": 1,
          "name": "Teste",
          "description": "",
          "sdkVersion": "0.1",
          "tickMs": 50,
          "session": "",
          "ai": {
            "defaultProfile": "visao",
            "profiles": {
              "visao": { "model": "gemma-4-E2B-it" },
              "rapido": { "model": "Qwen3.5-0.8B" }
            }
          }
        }
        """;

    [Fact]
    public async Task MB0007_BrainOutsideCerebros()
    {
        using var project = new TempProject();
        var outside = project.Write("Principal/Fora.cs", $$"""
            [Brain("fora")]
            public sealed class Fora : Brain
            {
            {{Members}}
            }
            """);
        var inside = project.Write("Cerebros/Dentro.cs", $$"""
            [Brain("dentro")]
            public sealed class Dentro : Brain
            {
            {{Members}}
            }
            """);
        var nested = project.Write("Cerebros/Guardas/Sub.cs", $$"""
            [Brain("sub")]
            public sealed class Sub : Brain
            {
            {{Members}}
            }
            """);
        using var service = OpenProject(project);

        var diagnostic = Assert.Single(await service.GetDiagnosticsAsync(outside, TestUtil.Ct), d => d.Id == "MB0007");
        Assert.Equal("warning", diagnostic.Severity);
        var text = File.ReadAllText(outside);
        Assert.Equal(TestUtil.Find(text, "Fora :"), (diagnostic.StartLine, diagnostic.StartColumn));
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(inside, TestUtil.Ct), d => d.Id.StartsWith("MB", StringComparison.Ordinal));
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(nested, TestUtil.Ct), d => d.Id == "MB0007");

        // Avulso (sem projeto): regra de pasta não se aplica.
        using var loose = new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
        var loosePath = TestUtil.LoosePath("Fora.cs");
        loose.SetDocument(loosePath, File.ReadAllText(outside));
        Assert.DoesNotContain(await loose.GetDiagnosticsAsync(loosePath, TestUtil.Ct), d => d.Id == "MB0007");
    }

    [Fact]
    public async Task MB0008_UnknownAiProfile_FromTheManifest()
    {
        using var project = new TempProject();
        var manifestPath = project.Write("modbridge.project.json", Manifest);
        var code = TestUtil.Code($$"""
            [Brain("a", Profile = "visao")]
            public sealed class A : Brain
            {
                protected override void Perceive(Perception p, BrainCycle cycle) =>
                    p.Profile("padrao").Vote("rapido", "sumido").Prompt("decida");

                protected override Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct) =>
                    ctx.Ai("outro").AskAsync("oi", ct: ct);
            }

            [Brain("b", Profile = "naoexiste")]
            public sealed class B : Brain
            {
            {{Members}}
            }
            """);
        var path = project.Write("Cerebros/Perfis.cs", code);
        using var service = OpenProject(project);

        var diagnostics = (await service.GetDiagnosticsAsync(path, TestUtil.Ct)).Where(d => d.Id == "MB0008").ToList();
        Assert.Equal(3, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal("warning", d.Severity));
        Assert.Contains(diagnostics, d => (d.StartLine, d.StartColumn) == TestUtil.Find(code, "\"sumido\""));
        Assert.Contains(diagnostics, d => (d.StartLine, d.StartColumn) == TestUtil.Find(code, "\"outro\""));
        Assert.Contains(diagnostics, d => (d.StartLine, d.StartColumn) == TestUtil.Find(code, "\"naoexiste\""));
        Assert.Contains(diagnostics, d => d.Message.Contains("visao", StringComparison.Ordinal) && d.Message.Contains("padrao", StringComparison.Ordinal));

        // O manifesto aberto no editor (sem salvar) passa a valer.
        service.SetDocument(manifestPath, Manifest.Replace("\"rapido\":", "\"outro\": { \"model\": \"x\" }, \"sumido\": { \"model\": \"y\" }, \"rapido\":", StringComparison.Ordinal));
        var afterEdit = (await service.GetDiagnosticsAsync(path, TestUtil.Ct)).Where(d => d.Id == "MB0008").ToList();
        var remaining = Assert.Single(afterEdit);
        Assert.Equal(TestUtil.Find(code, "\"naoexiste\""), (remaining.StartLine, remaining.StartColumn));

        // Projeto sem a seção "ai": só "padrao" vale (visao, rapido, sumido, outro e naoexiste avisam).
        using var plain = new TempProject();
        var plainPath = plain.Write("Cerebros/Perfis.cs", code);
        using var plainService = OpenProject(plain);
        Assert.Equal(5, (await plainService.GetDiagnosticsAsync(plainPath, TestUtil.Ct)).Count(d => d.Id == "MB0008"));

        // Avulso: sem manifesto, perfis desconhecidos (regra desligada).
        using var loose = new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
        var loosePath = TestUtil.LoosePath("Perfis.cs");
        loose.SetDocument(loosePath, code);
        Assert.DoesNotContain(await loose.GetDiagnosticsAsync(loosePath, TestUtil.Ct), d => d.Id == "MB0008");
    }

    [Fact]
    public async Task MB0008_ModelProfiles_AreAlwaysKnown()
    {
        // "modelo:<nome>" é um perfil por modelo (ctx.Ai().ProfileForModel), criado na hora: não está em ai.profiles.
        using var project = new TempProject();
        project.Write("modbridge.project.json", Manifest);
        var code = TestUtil.Code("""
            public sealed class Modelos : ModScript
            {
                public override async Task OnStart(ScriptContext ctx)
                {
                    await ctx.Ai("modelo:Nemotron-Nano-9B").AskAsync("oi");
                    await ctx.Ai("modelo:padrao").AskAsync("oi");
                    await ctx.Ai("modelo:").AskAsync("oi");
                }
            }
            """);
        var path = project.Write("Principal/Modelos.cs", code);
        using var service = OpenProject(project);

        var diagnostic = Assert.Single(await service.GetDiagnosticsAsync(path, TestUtil.Ct), d => d.Id == "MB0008");
        Assert.Equal(TestUtil.Find(code, "\"modelo:\""), (diagnostic.StartLine, diagnostic.StartColumn));
    }

    [Fact]
    public async Task MB0009_WakeOnWithUnknownEventType()
    {
        using var project = new TempProject();
        var code = TestUtil.Code($$"""
            [Brain("a", WakeOn = ["player.chat", "nao.existe", "entity.*"])]
            public sealed class A : Brain
            {
            {{Members}}
            }

            [Brain("b", WakeOn = new[] { "outro.desconhecido" })]
            public sealed class B : Brain
            {
            {{Members}}
            }
            """);
        var path = project.Write("Cerebros/Eventos.cs", code);
        using var service = OpenProject(project);

        var diagnostics = (await service.GetDiagnosticsAsync(path, TestUtil.Ct)).Where(d => d.Id == "MB0009").ToList();
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal("warning", d.Severity));
        Assert.Contains(diagnostics, d => (d.StartLine, d.StartColumn) == TestUtil.Find(code, "\"nao.existe\""));
        Assert.Contains(diagnostics, d => (d.StartLine, d.StartColumn) == TestUtil.Find(code, "\"outro.desconhecido\""));
    }

    [Fact]
    public async Task MB0010_ToolsIgnoredWithTypedDecision()
    {
        using var project = new TempProject();
        var code = TestUtil.Code("""
            [Brain("tipado")]
            public sealed class Tipado : Brain<Tipado.Decisao>
            {
                public sealed record Decisao(string Acao);

                protected override GameToolset? Tools(ScriptContext ctx) => GameToolset.Empty(ctx.Session);

                protected override void Perceive(Perception p, BrainCycle cycle) => p.Prompt("decida");

                protected override Task ActAsync(Decisao d, ScriptContext ctx, BrainCycle cycle, CancellationToken ct) =>
                    Task.CompletedTask;
            }

            [Brain("texto")]
            public sealed class Texto : Brain
            {
                protected override GameToolset? Tools(ScriptContext ctx) => GameToolset.Empty(ctx.Session);

                protected override void Perceive(Perception p, BrainCycle cycle) => p.Prompt("use as ferramentas");

                protected override Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct) =>
                    Task.CompletedTask;
            }
            """);
        var path = project.Write("Cerebros/Ferramentas.cs", code);
        using var service = OpenProject(project);

        var diagnostics = await service.GetDiagnosticsAsync(path, TestUtil.Ct);
        Assert.DoesNotContain(diagnostics, d => d.Severity == "error");
        var diagnostic = Assert.Single(diagnostics, d => d.Id == "MB0010");
        Assert.Equal("warning", diagnostic.Severity);
        Assert.Equal(TestUtil.Find(code, "Tools(ScriptContext"), (diagnostic.StartLine, diagnostic.StartColumn));
    }

    [Fact]
    public async Task MB0005_DuplicateBrainNames_AcrossFiles()
    {
        using var project = new TempProject();
        var first = project.Write("Cerebros/GuardaA.cs", $$"""
            [Brain("guarda")]
            public sealed class GuardaA : Brain
            {
            {{Members}}
            }
            """);
        var second = project.Write("Cerebros/GuardaB.cs", $$"""
            [Brain("guarda")]
            public sealed class GuardaB : Brain
            {
            {{Members}}
            }
            """);

        // Ação e cérebro com o mesmo nome não conflitam (tipos diferentes).
        var action = project.Write("Acoes/Sincronas/Guarda.cs", """
            [Action("guarda")]
            public sealed class Guarda : ISyncAction
            {
                public void Run(ScriptContext ctx, ActionArgs args) { }
            }
            """);
        using var service = OpenProject(project);

        var firstDiagnostic = Assert.Single(await service.GetDiagnosticsAsync(first, TestUtil.Ct), d => d.Id == "MB0005");
        Assert.Equal("error", firstDiagnostic.Severity);
        Assert.Contains("GuardaB.cs", firstDiagnostic.Message, StringComparison.Ordinal);
        Assert.Single(await service.GetDiagnosticsAsync(second, TestUtil.Ct), d => d.Id == "MB0005");
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(action, TestUtil.Ct), d => d.Id == "MB0005");
        Assert.Equal(2, (await service.GetProjectDiagnosticsAsync(TestUtil.Ct)).Count(d => d.Id == "MB0005"));

        service.SetDocument(second, File.ReadAllText(second).Replace("\"guarda\"", "\"guarda2\"", StringComparison.Ordinal));
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(first, TestUtil.Ct), d => d.Id == "MB0005");
    }

    [Fact]
    public async Task MB0006_BrainIgnoredByRuntime()
    {
        using var project = new TempProject();
        var noAttribute = project.Write("Cerebros/SemAtributo.cs", $$"""
            public sealed class SemAtributo : Brain
            {
            {{Members}}
            }
            """);
        var notPublic = project.Write("Cerebros/Interno.cs", $$"""
            [Brain("interno")]
            internal sealed class Interno : Brain
            {
            {{Members}}
            }
            """);
        var abstractBrain = project.Write("Cerebros/Base.cs", """
            public abstract class BaseCerebro : Brain
            {
                protected override void Perceive(Perception p, BrainCycle cycle) => p.Prompt("decida");
            }
            """);
        var notABrain = project.Write("Cerebros/NaoCerebro.cs", """
            [Brain("nao-cerebro")]
            public sealed class NaoCerebro
            {
            }
            """);
        var fine = project.Write("Cerebros/Certo.cs", $$"""
            [Brain("certo", EveryMs = 1000, WakeOn = ["player.chat"])]
            public sealed class Certo : Brain
            {
            {{Members}}
            }
            """);
        using var service = OpenProject(project);

        foreach (var path in new[] { noAttribute, notPublic, abstractBrain, notABrain })
        {
            var diagnostic = Assert.Single(await service.GetDiagnosticsAsync(path, TestUtil.Ct), d => d.Id == "MB0006");
            Assert.Equal("info", diagnostic.Severity);
        }

        Assert.DoesNotContain(await service.GetDiagnosticsAsync(fine, TestUtil.Ct), d => d.Id.StartsWith("MB", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BrainTemplate_CompilesCleanly_InCerebros()
    {
        using var project = new TempProject();
        Assert.Contains(ProjectTemplates.Brain, ProjectTemplates.Kinds);
        Assert.Equal("Cerebros", ProjectTemplates.FolderFor(ProjectTemplates.Brain));
        var text = ProjectTemplates.Create(ProjectTemplates.Brain, "GuardaDoPortao");
        Assert.Contains("[Brain(\"guarda-do-portao\", EveryMs = 3000, WakeOn = [\"player.chat\"])]", text, StringComparison.Ordinal);
        Assert.Contains("public sealed class GuardaDoPortao : Brain<GuardaDoPortao.Decisao>", text, StringComparison.Ordinal);
        var path = project.Write($"{ProjectTemplates.FolderFor(ProjectTemplates.Brain)}/GuardaDoPortao.cs", text);
        using var service = OpenProject(project);

        var diagnostics = await service.GetDiagnosticsAsync(path, TestUtil.Ct);

        Assert.True(diagnostics.Count == 0, string.Join(Environment.NewLine, diagnostics.Select(d => $"{d.Id} {d.Severity} {d.StartLine}:{d.StartColumn} {d.Message}")));
        Assert.DoesNotContain(await service.GetProjectDiagnosticsAsync(TestUtil.Ct), d => d.Severity is "error" or "warning");
    }

    [Fact]
    public void ProjectLayout_HasBrainsGroup()
    {
        Assert.Contains(ScriptProject.StandardFolders, f => f is { RelativePath: "Cerebros", Kind: "brains", DisplayName: "Cérebros" });
        var kinds = ScriptProject.StandardFolders.Select(f => f.Kind).ToList();
        Assert.Equal(kinds.IndexOf("async-actions") + 1, kinds.IndexOf("brains"));

        Assert.Equal("brains", ProjectLayout.BrainsGroup);
        Assert.Equal("brains", ProjectLayout.GetGroup(["Cerebros"]));
        Assert.Equal("brains", ProjectLayout.GetGroup(["cerebros", "Sub"]));
        Assert.Equal("sync-actions", ProjectLayout.GetGroup(["Acoes", "Sincronas"]));
        Assert.Equal("events", ProjectLayout.GetGroup(["Eventos", "entity.died"]));
        Assert.Null(ProjectLayout.GetGroup(["Acoes"]));
        Assert.Null(ProjectLayout.GetGroup([]));
        Assert.Null(ProjectLayout.GetGroup(null));
        Assert.True(ProjectLayout.IsInBrainsFolder(["Cerebros"]));
        Assert.True(ProjectLayout.IsInBrainsFolder(["Cerebros", "Guardas"]));
        Assert.False(ProjectLayout.IsInBrainsFolder(["Principal"]));
    }

    [Fact]
    public async Task AiApis_AreAvailableInScripts_WithTheDefaultUsings()
    {
        using var project = new TempProject();
        var code = TestUtil.Code("""
            public sealed class UsaIa : IModScript
            {
                public async Task OnStart(ScriptContext ctx)
                {
                    MotorLlmClient motor = ctx.Llm();
                    AiClient ia = ctx.Ai();
                    EventMemory memoria = ctx.AiMemory();
                    memoria.Note("teste");
                    var texto = await ia.AskOrDefaultAsync("oi", "sem motor", ct: ctx.CancellationToken);
                    ctx.Log.Info(texto + motor.GetType().Name);
                    ctx.Brains.Wake("nenhum");
                }
            }
            """);
        var path = project.Write("Principal/UsaIa.cs", code);
        using var service = OpenProject(project);

        var diagnostics = await service.GetDiagnosticsAsync(path, TestUtil.Ct);

        Assert.DoesNotContain(diagnostics, d => d.Severity == "error");
    }

    private static LanguageService OpenProject(TempProject project)
    {
        var service = new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
        service.OpenProject(project.Root);
        return service;
    }
}
