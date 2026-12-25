using ModBridge.Scripting;
using ModBridge.Studio.Language;
using Xunit;

namespace ModBridge.Studio.Tests;

/// <summary>
/// Regras dos reflexos (<c>[Reflex]</c> : <c>ReflexBrain&lt;TSense&gt;</c>, pasta <c>Reflexos/</c>) com os códigos dos
/// cérebros: MB0007 (fora da pasta), MB0005 (nome repetido, sem diferenciar maiúsculas), MB0006 (ignorada), o grupo e o
/// modelo de arquivo.
/// </summary>
public sealed class ReflexDiagnosticsTests
{
    private const string Body = """
            public sealed class S
            {
            }

            protected override void Configure(ReflexBuilder<S> r, ScriptContext ctx) =>
                r.Perception(Perception<S>.Create((c, ct) => Task.FromResult<S?>(null)));
        """;

    [Fact]
    public void ProjectLayout_HasReflexesGroup_AfterBrains()
    {
        Assert.Contains(ScriptProject.StandardFolders, f => f is { RelativePath: "Reflexos", Kind: "reflexes", DisplayName: "Reflexos" });
        var kinds = ScriptProject.StandardFolders.Select(f => f.Kind).ToList();
        Assert.Equal(kinds.IndexOf("brains") + 1, kinds.IndexOf("reflexes"));

        Assert.Equal("reflexes", ProjectLayout.ReflexesGroup);
        Assert.Equal("reflexes", ProjectLayout.GetGroup(["Reflexos"]));
        Assert.Equal("reflexes", ProjectLayout.GetGroup(["reflexos", "Combate"]));
        Assert.Equal("brains", ProjectLayout.GetGroup(["Cerebros"]));
        Assert.True(ProjectLayout.IsInReflexesFolder(["Reflexos"]));
        Assert.True(ProjectLayout.IsInReflexesFolder(["Reflexos", "Combate"]));
        Assert.False(ProjectLayout.IsInReflexesFolder(["Cerebros"]));
    }

    [Fact]
    public async Task ReflexTemplate_CompilesCleanly_InReflexos()
    {
        using var project = new TempProject();
        Assert.Contains(ProjectTemplates.Reflex, ProjectTemplates.Kinds);
        Assert.Equal("Reflexos", ProjectTemplates.FolderFor(ProjectTemplates.Reflex));
        var text = ProjectTemplates.Create(ProjectTemplates.Reflex, "ParceiroCombate");
        Assert.Contains("[Reflex(\"parceiro-combate\", TickMs = 150)]", text, StringComparison.Ordinal);
        Assert.Contains("public sealed class ParceiroCombate : ReflexBrain<ParceiroCombate.Sentido>", text, StringComparison.Ordinal);
        var path = project.Write($"{ProjectTemplates.FolderFor(ProjectTemplates.Reflex)}/ParceiroCombate.cs", text);
        using var service = OpenProject(project);

        var diagnostics = await service.GetDiagnosticsAsync(path, TestUtil.Ct);

        Assert.True(diagnostics.Count == 0, string.Join(Environment.NewLine, diagnostics.Select(d => $"{d.Id} {d.Severity} {d.StartLine}:{d.StartColumn} {d.Message}")));
    }

    [Fact]
    public async Task MB0007_ReflexOutsideReflexos()
    {
        using var project = new TempProject();
        var outside = project.Write("Principal/Fora.cs", $$"""
            [Reflex("fora")]
            public sealed class Fora : ReflexBrain<Fora.S>
            {
            {{Body}}
            }
            """);
        var inside = project.Write("Reflexos/Dentro.cs", $$"""
            [Reflex("dentro")]
            public sealed class Dentro : ReflexBrain<Dentro.S>
            {
            {{Body}}
            }
            """);
        using var service = OpenProject(project);

        var folder = Assert.Single(await service.GetDiagnosticsAsync(outside, TestUtil.Ct), d => d.Id == "MB0007");
        Assert.Equal("warning", folder.Severity);
        Assert.Contains("Reflexos/", folder.Message, StringComparison.Ordinal);
        Assert.Equal(TestUtil.Find(File.ReadAllText(outside), "class Fora", offset: 6), (folder.StartLine, folder.StartColumn));
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(inside, TestUtil.Ct), d => d.Id.StartsWith("MB", StringComparison.Ordinal));

        // Avulso (sem projeto): regra de pasta não se aplica.
        using var loose = new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
        var loosePath = TestUtil.LoosePath("Fora.cs");
        loose.SetDocument(loosePath, File.ReadAllText(outside));
        Assert.DoesNotContain(await loose.GetDiagnosticsAsync(loosePath, TestUtil.Ct), d => d.Id == "MB0007");
    }

    [Fact]
    public async Task MB0006_ReflexIgnoredByRuntime()
    {
        using var project = new TempProject();
        var noAttribute = project.Write("Reflexos/SemAtributo.cs", $$"""
            public sealed class SemAtributo : ReflexBrain<SemAtributo.S>
            {
            {{Body}}
            }
            """);
        var notAReflex = project.Write("Reflexos/NaoReflexo.cs", """
            [Reflex("nao-reflexo")]
            public sealed class NaoReflexo
            {
            }
            """);
        var notPublic = project.Write("Reflexos/Interno.cs", $$"""
            [Reflex("interno")]
            internal sealed class Interno : ReflexBrain<Interno.S>
            {
            {{Body}}
            }
            """);

        using var service = OpenProject(project);

        foreach (var path in new[] { noAttribute, notAReflex, notPublic })
        {
            var diagnostic = Assert.Single(await service.GetDiagnosticsAsync(path, TestUtil.Ct), d => d.Id == "MB0006");
            Assert.Equal("info", diagnostic.Severity);
        }
    }

    [Fact]
    public async Task MB0005_DuplicateReflexNames_IgnoringCase_AndNotAgainstBrains()
    {
        using var project = new TempProject();
        var first = project.Write("Reflexos/A.cs", $$"""
            [Reflex("parceiro")]
            public sealed class A : ReflexBrain<A.S>
            {
            {{Body}}
            }
            """);
        var second = project.Write("Reflexos/B.cs", $$"""
            [Reflex("Parceiro")]
            public sealed class B : ReflexBrain<B.S>
            {
            {{Body}}
            }
            """);
        var brain = project.Write("Cerebros/Parceiro.cs", """
            [Brain("parceiro")]
            public sealed class ParceiroCerebro : Brain
            {
                protected override void Perceive(Perception p, BrainCycle cycle) => p.Prompt("decida");

                protected override Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct) =>
                    Task.CompletedTask;
            }
            """);
        using var service = OpenProject(project);

        var firstDiagnostic = Assert.Single(await service.GetDiagnosticsAsync(first, TestUtil.Ct), d => d.Id == "MB0005");
        Assert.Equal("error", firstDiagnostic.Severity);
        Assert.Contains("Reflexo", firstDiagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("B.cs", firstDiagnostic.Message, StringComparison.Ordinal);
        Assert.Single(await service.GetDiagnosticsAsync(second, TestUtil.Ct), d => d.Id == "MB0005");
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(brain, TestUtil.Ct), d => d.Id == "MB0005");

        service.SetDocument(second, File.ReadAllText(second).Replace("\"Parceiro\"", "\"outro\"", StringComparison.Ordinal));
        Assert.DoesNotContain(await service.GetDiagnosticsAsync(first, TestUtil.Ct), d => d.Id == "MB0005");
    }

    private static LanguageService OpenProject(TempProject project)
    {
        var service = new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
        service.OpenProject(project.Root);
        return service;
    }
}
