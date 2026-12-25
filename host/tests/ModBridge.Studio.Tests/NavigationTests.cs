using ModBridge.Scripting;
using ModBridge.Studio.Language;
using Xunit;

namespace ModBridge.Studio.Tests;

/// <summary>Navegação: definição, referências, implementações e documentos de metadados (STUDIO-CONTRACTS §3.1).</summary>
public sealed class NavigationTests
{
    private const string LogCode = """
        public sealed class Principal : IModScript
        {
            public Task OnStart(ScriptContext ctx)
            {
                ctx.Log.Info("oi");
                return Task.CompletedTask;
            }
        }
        """;

    private const string UtilCode = """
        public static class Util
        {
            public static int Dobro(int x) => x * 2;
        }
        """;

    private const string BrainMembers = """
            protected override void Perceive(Perception p, BrainCycle cycle) => p.Prompt("decida");

            protected override Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct) =>
                Task.CompletedTask;
        """;

    // ------------------------------------------------------------------ definição

    [Fact]
    public async Task Definition_MethodInAnotherFile()
    {
        using var project = new TempProject();
        var (utilPath, utilText) = Write(project, "Compartilhado/Util.cs", UtilCode);
        var (usoPath, usoText) = Write(project, "Principal/Uso.cs", """
            public static class Uso
            {
                public static int Calcula() => Util.Dobro(21);
            }
            """);
        using var service = OpenProject(project);
        var (line, column) = TestUtil.Find(usoText, "Dobro(");

        var target = Assert.Single(await service.GetDefinitionsAsync(usoPath, line, column, TestUtil.Ct));

        AssertTarget(target, utilPath, utilText, "Dobro(", "Dobro");

        // Cursor logo depois do nome também vale.
        var after = Assert.Single(await service.GetDefinitionsAsync(usoPath, line, column + "Dobro".Length, TestUtil.Ct));
        Assert.Equal(target, after);
    }

    [Fact]
    public async Task Definition_LocalVariable_GoesToDeclaration_AndVarGoesToTheType()
    {
        var code = TestUtil.Code("""
            public static class Conta
            {
                public static int Soma()
                {
                    var total = 1;
                    total += 2;
                    return total;
                }
            }
            """);
        using var service = NewService();
        var path = TestUtil.LoosePath("Conta.cs");
        service.SetDocument(path, code);
        var (line, column) = TestUtil.Find(code, "total;");

        var target = Assert.Single(await service.GetDefinitionsAsync(path, line, column, TestUtil.Ct));

        AssertTarget(target, path, code, "total = 1", "total");

        // "var" e "int" levam ao tipo (de metadados).
        var (varLine, varColumn) = TestUtil.Find(code, "var total");
        var type = Assert.Single(await service.GetDefinitionsAsync(path, varLine, varColumn, TestUtil.Ct));
        Assert.True(type.IsMetadata);
        var document = await service.GetMetadataDocumentAsync(type.Path, TestUtil.Ct);
        Assert.NotNull(document);
        Assert.Equal("Int32 [metadados]", document.Title);
        Assert.Equal("Int32", TextAt(document.Text, type));

        var (intLine, intColumn) = TestUtil.Find(code, "int Soma");
        Assert.Equal(type, Assert.Single(await service.GetDefinitionsAsync(path, intLine, intColumn, TestUtil.Ct)));
    }

    [Fact]
    public async Task Definition_PartialClass_HasOneTargetPerPart()
    {
        using var project = new TempProject();
        var (parte1, texto1) = Write(project, "Compartilhado/Parte1.cs", """
            public partial class Pedaco
            {
                public int A() => 1;
            }
            """);
        var (parte2, texto2) = Write(project, "Compartilhado/Parte2.cs", """
            public partial class Pedaco
            {
                public int B() => A() + 1;
            }
            """);
        var (uso, usoTexto) = Write(project, "Principal/Uso.cs", """
            public static class Uso
            {
                public static Pedaco Cria() => new Pedaco();
            }
            """);
        using var service = OpenProject(project);
        var (line, column) = TestUtil.Find(usoTexto, "Pedaco Cria");

        var targets = await service.GetDefinitionsAsync(uso, line, column, TestUtil.Ct);

        Assert.Equal(2, targets.Count);
        AssertTarget(targets[0], parte1, texto1, "Pedaco", "Pedaco");
        AssertTarget(targets[1], parte2, texto2, "Pedaco", "Pedaco");

        // "new Pedaco()" (construtor implícito) leva ao tipo também.
        var (newLine, newColumn) = TestUtil.Find(usoTexto, "Pedaco()");
        Assert.Equal(targets, await service.GetDefinitionsAsync(uso, newLine, newColumn, TestUtil.Ct));
    }

    [Fact]
    public async Task Definition_ModBridgeApi_OpensMetadataDocumentAtTheMemberName()
    {
        using var project = new TempProject();
        var (principal, texto) = Write(project, "Principal/Principal.cs", LogCode);
        using var service = OpenProject(project);
        var (line, column) = TestUtil.Find(texto, "Log.Info");

        var target = Assert.Single(await service.GetDefinitionsAsync(principal, line, column, TestUtil.Ct));

        Assert.True(target.IsMetadata);
        Assert.True(LanguageService.IsMetadataPath(target.Path));
        Assert.StartsWith(LanguageService.MetadataRoot + Path.DirectorySeparatorChar, target.Path, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            Path.Combine(LanguageService.MetadataRoot, "ModBridge.Scripting", "ModBridge.Scripting.ScriptContext.cs"),
            target.Path,
            ignoreCase: true);
        Assert.False(File.Exists(target.Path));

        var document = await service.GetMetadataDocumentAsync(target.Path, TestUtil.Ct);
        Assert.NotNull(document);
        Assert.Equal(target.Path, document.Path, ignoreCase: true);
        Assert.Equal("ScriptContext [metadados]", document.Title);
        Assert.StartsWith("#region Assembly ModBridge.Scripting, Version=", document.Text, StringComparison.Ordinal);
        Assert.Contains("namespace ModBridge.Scripting\n{", document.Text, StringComparison.Ordinal);
        Assert.Contains("public sealed class ScriptContext", document.Text, StringComparison.Ordinal);
        Assert.Contains("public IScriptLog Log { get; }", document.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("_environment", document.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("internal ", document.Text, StringComparison.Ordinal);
        Assert.Equal("Log", TextAt(document.Text, target));

        // Com o XML de documentação ao lado da DLL, os comentários viram ///.
        if (File.Exists(Path.ChangeExtension(typeof(ScriptContext).Assembly.Location, ".xml")))
        {
            Assert.Contains("    /// <summary>", document.Text, StringComparison.Ordinal);
        }

        // Membro de interface (com implementação padrão): sem "public"/"virtual" e sem corpo.
        var (infoLine, infoColumn) = TestUtil.Find(texto, "Info(");
        var info = Assert.Single(await service.GetDefinitionsAsync(principal, infoLine, infoColumn, TestUtil.Ct));
        Assert.True(info.IsMetadata);
        Assert.EndsWith("ModBridge.Scripting.IScriptLog.cs", info.Path, StringComparison.OrdinalIgnoreCase);
        var logDocument = await service.GetMetadataDocumentAsync(info.Path, TestUtil.Ct);
        Assert.NotNull(logDocument);
        Assert.Equal("IScriptLog [metadados]", logDocument.Title);
        Assert.Contains("public interface IScriptLog", logDocument.Text, StringComparison.Ordinal);
        Assert.Contains("        void Info(string message);\n", logDocument.Text, StringComparison.Ordinal);
        Assert.Equal("Info", TextAt(logDocument.Text, info));
    }

    [Fact]
    public async Task Definition_ListOfInt_OpensGenericClassFromMetadata()
    {
        var code = TestUtil.Code("""
            public static class Listas
            {
                public static int Conta()
                {
                    List<int> lista = new();
                    lista.Add(1);
                    return lista.Count;
                }
            }
            """);
        using var service = NewService();
        var path = TestUtil.LoosePath("Listas.cs");
        service.SetDocument(path, code);
        var (line, column) = TestUtil.Find(code, "List<int>");

        var target = Assert.Single(await service.GetDefinitionsAsync(path, line, column, TestUtil.Ct));

        Assert.True(target.IsMetadata);
        Assert.EndsWith("System.Collections.Generic.List`1.cs", target.Path, StringComparison.Ordinal);
        var document = await service.GetMetadataDocumentAsync(target.Path, TestUtil.Ct);
        Assert.NotNull(document);
        Assert.Equal("List<T> [metadados]", document.Title);
        Assert.Contains("namespace System.Collections.Generic", document.Text, StringComparison.Ordinal);
        Assert.Contains("class List<T>", document.Text, StringComparison.Ordinal);
        Assert.Equal("List", TextAt(document.Text, target));

        // Membros do mesmo tipo: o mesmo documento, no nome do membro.
        var (addLine, addColumn) = TestUtil.Find(code, "Add(");
        var add = Assert.Single(await service.GetDefinitionsAsync(path, addLine, addColumn, TestUtil.Ct));
        Assert.Equal(target.Path, add.Path);
        Assert.Equal("Add", TextAt(document.Text, add));

        var (countLine, countColumn) = TestUtil.Find(code, "Count;");
        var count = Assert.Single(await service.GetDefinitionsAsync(path, countLine, countColumn, TestUtil.Ct));
        Assert.Equal(target.Path, count.Path);
        Assert.Equal("Count", TextAt(document.Text, count));
    }

    [Fact]
    public async Task Definition_InsideMetadataDocument_GoesToOtherTypeOrToTheLocalDeclaration()
    {
        using var service = NewService();
        var path = TestUtil.LoosePath("Principal.cs");
        var code = TestUtil.Code(LogCode);
        service.SetDocument(path, code);
        var (line, column) = TestUtil.Find(code, "Log.Info");
        var target = Assert.Single(await service.GetDefinitionsAsync(path, line, column, TestUtil.Ct));
        var document = await service.GetMetadataDocumentAsync(target.Path, TestUtil.Ct);
        Assert.NotNull(document);

        // F12 no tipo da propriedade, dentro da aba de metadados: o documento do outro tipo.
        var (typeLine, typeColumn) = TestUtil.Find(document.Text, "IScriptLog Log");
        var other = Assert.Single(await service.GetDefinitionsAsync(target.Path, typeLine, typeColumn, TestUtil.Ct));
        Assert.True(other.IsMetadata);
        Assert.EndsWith("ModBridge.Scripting.IScriptLog.cs", other.Path, StringComparison.OrdinalIgnoreCase);
        var logDocument = await service.GetMetadataDocumentAsync(other.Path, TestUtil.Ct);
        Assert.NotNull(logDocument);
        Assert.Equal("IScriptLog", TextAt(logDocument.Text, other));

        // Parâmetro dentro do documento de metadados: a declaração no próprio documento.
        var (parameterLine, parameterColumn) = TestUtil.Find(logDocument.Text, "string message);", offset: "string ".Length);
        var parameter = Assert.Single(await service.GetDefinitionsAsync(other.Path, parameterLine, parameterColumn, TestUtil.Ct));
        Assert.True(parameter.IsMetadata);
        Assert.Equal(other.Path, parameter.Path, ignoreCase: true);
        Assert.Equal((parameterLine, parameterColumn), (parameter.StartLine, parameter.StartColumn));
        Assert.Equal("message", TextAt(logDocument.Text, parameter));
    }

    [Fact]
    public async Task MetadataDocument_HasColorsAndHover_ButNoDiagnosticsOrFormatting()
    {
        using var project = new TempProject();
        var (principal, texto) = Write(project, "Principal/Principal.cs", LogCode);
        using var service = OpenProject(project);
        var (line, column) = TestUtil.Find(texto, "Log.Info");
        var target = Assert.Single(await service.GetDefinitionsAsync(principal, line, column, TestUtil.Ct));
        var document = await service.GetMetadataDocumentAsync(target.Path, TestUtil.Ct);
        Assert.NotNull(document);

        var data = await service.GetSemanticTokensAsync(target.Path, TestUtil.Ct);
        Assert.NotEmpty(data);
        var tokens = TestUtil.Decode(data, document.Text);
        Assert.Equal("class", TestUtil.TokenAt(tokens, TestUtil.Find(document.Text, "class ScriptContext", offset: "class ".Length))?.Type);

        var (logLine, logColumn) = TestUtil.Find(document.Text, "Log { get; }");
        var hover = await service.GetHoverAsync(target.Path, logLine, logColumn, TestUtil.Ct);
        Assert.NotNull(hover);
        Assert.Contains("ScriptContext.Log", hover.Markdown, StringComparison.Ordinal);

        // Sem corpo não é erro para o usuário: diagnósticos e formatação não veem a aba de metadados.
        Assert.Empty(await service.GetDiagnosticsAsync(target.Path, TestUtil.Ct));
        Assert.Empty(await service.FormatDocumentAsync(target.Path, TestUtil.Ct));
        Assert.DoesNotContain(await service.GetProjectDiagnosticsAsync(TestUtil.Ct), d => LanguageService.IsMetadataPath(d.File));
    }

    // ------------------------------------------------------------------ referências

    [Fact]
    public async Task References_MethodUsedInTwoFiles_WithAndWithoutDeclaration()
    {
        using var project = new TempProject();
        var (utilPath, utilText) = Write(project, "Compartilhado/Util.cs", UtilCode);
        var (aPath, aText) = Write(project, "Principal/A.cs", """
            public static class A
            {
                public static int Um() => Util.Dobro(1);
            }
            """);
        var (bPath, bText) = Write(project, "Principal/B.cs", """
            public static class B
            {
                public static int Dois() => Util.Dobro(2) + Util.Dobro(3);
            }
            """);
        using var service = OpenProject(project);
        var (line, column) = TestUtil.Find(aText, "Dobro(");

        var withoutDeclaration = await service.GetReferencesAsync(aPath, line, column, includeDeclaration: false, TestUtil.Ct);

        Assert.Equal(3, withoutDeclaration.Count);
        AssertTarget(withoutDeclaration[0], aPath, aText, "Dobro(", "Dobro");
        AssertTarget(withoutDeclaration[1], bPath, bText, "Dobro(", "Dobro");
        AssertTarget(withoutDeclaration[2], bPath, bText, "Dobro(", "Dobro", occurrence: 1);

        var withDeclaration = await service.GetReferencesAsync(aPath, line, column, includeDeclaration: true, TestUtil.Ct);

        Assert.Equal(4, withDeclaration.Count);
        AssertTarget(withDeclaration[0], utilPath, utilText, "Dobro(", "Dobro");
        Assert.Equal(withoutDeclaration.ToList(), withDeclaration.Skip(1).ToList());

        // A partir da declaração, o mesmo resultado.
        var (declarationLine, declarationColumn) = TestUtil.Find(utilText, "Dobro(");
        Assert.Equal(
            withDeclaration.ToList(),
            (await service.GetReferencesAsync(utilPath, declarationLine, declarationColumn, includeDeclaration: true, TestUtil.Ct)).ToList());
    }

    [Fact]
    public async Task References_PropertyWithAccessors_DoesNotListGetAndSet()
    {
        using var project = new TempProject();
        var (statePath, stateText) = Write(project, "Compartilhado/Estado.cs", """
            public static class Estado
            {
                private static string? _codigo;

                public static string? Codigo
                {
                    get { return _codigo; }
                    set { _codigo = value; }
                }
            }
            """);
        var (aPath, aText) = Write(project, "Principal/A.cs", """
            public static class A
            {
                public static void Usar() { Estado.Codigo = "x"; _ = Estado.Codigo; }
            }
            """);
        using var service = OpenProject(project);
        var (line, column) = TestUtil.Find(stateText, "Codigo");

        var references = await service.GetReferencesAsync(statePath, line, column, includeDeclaration: true, TestUtil.Ct);

        // A declaração da propriedade e os dois usos; os acessores get/set (cascata do Roslyn) ficam de fora.
        Assert.Equal(3, references.Count);
        // Ordem: por caminho (Compartilhado\Estado.cs antes de Principal\A.cs), depois linha e coluna.
        AssertTarget(references[0], statePath, stateText, "Codigo", "Codigo");
        AssertTarget(references[1], aPath, aText, "Codigo", "Codigo");
        AssertTarget(references[2], aPath, aText, "Codigo", "Codigo", occurrence: 1);
    }

    [Fact]
    public async Task References_ApiMember_OnlyUserCode_EvenAfterOpeningMetadataDocuments()
    {
        using var project = new TempProject();
        var (aPath, aText) = Write(project, "Principal/A.cs", LogCode);
        var (bPath, bText) = Write(project, "Principal/B.cs", """
            public sealed class Segundo : IModScript
            {
                public Task OnStart(ScriptContext ctx)
                {
                    ctx.Log.Info("um");
                    ctx.Log.Info("dois");
                    return Task.CompletedTask;
                }
            }
            """);
        using var service = OpenProject(project);
        var (line, column) = TestUtil.Find(aText, "Info(");

        var before = await service.GetReferencesAsync(aPath, line, column, includeDeclaration: true, TestUtil.Ct);

        Assert.Equal(3, before.Count);
        Assert.All(before, t => Assert.False(t.IsMetadata));
        Assert.All(before, t => Assert.False(LanguageService.IsMetadataPath(t.Path)));
        AssertTarget(before[0], aPath, aText, "Info(", "Info");
        AssertTarget(before[1], bPath, bText, "Info(", "Info");
        AssertTarget(before[2], bPath, bText, "Info(", "Info", occurrence: 1);

        // Abre os documentos de metadados de IScriptLog e ScriptContext: as referências continuam só do usuário.
        var definition = Assert.Single(await service.GetDefinitionsAsync(aPath, line, column, TestUtil.Ct));
        Assert.True(definition.IsMetadata);
        var (logLine, logColumn) = TestUtil.Find(aText, "Log.Info");
        Assert.True(Assert.Single(await service.GetDefinitionsAsync(aPath, logLine, logColumn, TestUtil.Ct)).IsMetadata);

        var after = await service.GetReferencesAsync(aPath, line, column, includeDeclaration: true, TestUtil.Ct);
        Assert.Equal(before.ToList(), after.ToList());

        // Shift+F12 dentro da aba de metadados (no nome do membro) também lista só o código do usuário.
        var fromMetadata = await service.GetReferencesAsync(
            definition.Path, definition.StartLine, definition.StartColumn, includeDeclaration: true, TestUtil.Ct);
        Assert.Equal(before.ToList(), fromMetadata.ToList());
    }

    // ------------------------------------------------------------------ implementações

    [Fact]
    public async Task Implementations_InterfaceVirtualAndDerivedClasses()
    {
        using var project = new TempProject();
        var (path, text) = Write(project, "Compartilhado/Formas.cs", """
            public interface IForma
            {
                double Area();
            }

            public sealed class Quadrado : IForma
            {
                public double Area() => 4;
            }

            public sealed class Circulo : IForma
            {
                public double Area() => 3.14;
            }

            public abstract class Animal
            {
                public virtual string Som() => "...";
            }

            public class Cachorro : Animal
            {
                public override string Som() => "au";
            }

            public sealed class Filhote : Cachorro
            {
                public override string Som() => "ai";
            }
            """);
        using var service = OpenProject(project);

        // Interface → quem implementa.
        var (interfaceLine, interfaceColumn) = TestUtil.Find(text, "IForma");
        var types = await service.GetImplementationsAsync(path, interfaceLine, interfaceColumn, TestUtil.Ct);
        Assert.Equal(2, types.Count);
        AssertTarget(types[0], path, text, "Quadrado :", "Quadrado");
        AssertTarget(types[1], path, text, "Circulo :", "Circulo");

        // Membro de interface → as implementações.
        var (areaLine, areaColumn) = TestUtil.Find(text, "Area()");
        var areas = await service.GetImplementationsAsync(path, areaLine, areaColumn, TestUtil.Ct);
        Assert.Equal(2, areas.Count);
        AssertTarget(areas[0], path, text, "Area()", "Area", occurrence: 1);
        AssertTarget(areas[1], path, text, "Area()", "Area", occurrence: 2);

        // Virtual → ele mesmo (tem corpo) + os overrides (a cadeia toda).
        var (somLine, somColumn) = TestUtil.Find(text, "Som()");
        var sons = await service.GetImplementationsAsync(path, somLine, somColumn, TestUtil.Ct);
        Assert.Equal(3, sons.Count);
        AssertTarget(sons[0], path, text, "Som()", "Som");
        AssertTarget(sons[1], path, text, "Som()", "Som", occurrence: 1);
        AssertTarget(sons[2], path, text, "Som()", "Som", occurrence: 2);

        // Classe abstrata → só as derivadas (transitivo); classe concreta → ela + as derivadas.
        var (animalLine, animalColumn) = TestUtil.Find(text, "Animal");
        var animals = await service.GetImplementationsAsync(path, animalLine, animalColumn, TestUtil.Ct);
        Assert.Equal(2, animals.Count);
        AssertTarget(animals[0], path, text, "Cachorro :", "Cachorro");
        AssertTarget(animals[1], path, text, "Filhote :", "Filhote");

        var (dogLine, dogColumn) = TestUtil.Find(text, "Cachorro :");
        Assert.Equal(animals, await service.GetImplementationsAsync(path, dogLine, dogColumn, TestUtil.Ct));

        // Classe selada: só ela mesma.
        var (quadradoLine, quadradoColumn) = TestUtil.Find(text, "Quadrado :");
        var self = Assert.Single(await service.GetImplementationsAsync(path, quadradoLine, quadradoColumn, TestUtil.Ct));
        AssertTarget(self, path, text, "Quadrado :", "Quadrado");
    }

    [Fact]
    public async Task Implementations_BrainBase_ListsTheUserBrains()
    {
        using var project = new TempProject();
        var (guardaPath, guardaText) = Write(project, "Cerebros/Guarda.cs", $$"""
            [Brain("guarda")]
            public sealed class Guarda : Brain
            {
            {{BrainMembers}}
            }
            """);
        var (vigiaPath, vigiaText) = Write(project, "Cerebros/Vigia.cs", $$"""
            [Brain("vigia")]
            public sealed class Vigia : Brain<string>
            {
            {{BrainMembers}}
            }
            """);
        using var service = OpenProject(project);

        // Ctrl+F12 em Brain<T> (aqui Brain<string>): os cérebros do usuário, inclusive os que passam por Brain.
        var (line, column) = TestUtil.Find(vigiaText, "Brain<string>");
        var brains = await service.GetImplementationsAsync(vigiaPath, line, column, TestUtil.Ct);
        Assert.Equal(2, brains.Count);
        AssertTarget(brains[0], guardaPath, guardaText, "Guarda :", "Guarda");
        AssertTarget(brains[1], vigiaPath, vigiaText, "Vigia :", "Vigia");

        // Brain (decisão em texto): só o que deriva dele.
        var (baseLine, baseColumn) = TestUtil.Find(guardaText, ": Brain", offset: 2);
        var direct = Assert.Single(await service.GetImplementationsAsync(guardaPath, baseLine, baseColumn, TestUtil.Ct));
        AssertTarget(direct, guardaPath, guardaText, "Guarda :", "Guarda");

        // Dentro da aba de metadados de Brain<T>: Ctrl+F12 no membro abstrato lista os overrides do usuário.
        var definition = Assert.Single(await service.GetDefinitionsAsync(vigiaPath, line, column, TestUtil.Ct));
        Assert.True(definition.IsMetadata);
        var document = await service.GetMetadataDocumentAsync(definition.Path, TestUtil.Ct);
        Assert.NotNull(document);
        Assert.Equal("Brain<TDecision> [metadados]", document.Title);
        Assert.Contains("public abstract class Brain<TDecision>", document.Text, StringComparison.Ordinal);
        var (perceiveLine, perceiveColumn) = TestUtil.Find(document.Text, "void Perceive(", offset: "void ".Length);
        var overrides = await service.GetImplementationsAsync(definition.Path, perceiveLine, perceiveColumn, TestUtil.Ct);
        Assert.Equal(2, overrides.Count);
        AssertTarget(overrides[0], guardaPath, guardaText, "Perceive(", "Perceive");
        AssertTarget(overrides[1], vigiaPath, vigiaText, "Perceive(", "Perceive");
    }

    // ------------------------------------------------------------------ ciclo de vida e casos de borda

    [Fact]
    public async Task OpenAndCloseProject_DiscardMetadataDocuments_ButThePathRegeneratesThem()
    {
        using var project = new TempProject();
        var (principal, texto) = Write(project, "Principal/Principal.cs", LogCode);
        using var service = OpenProject(project);
        var (line, column) = TestUtil.Find(texto, "Log.Info");
        var target = Assert.Single(await service.GetDefinitionsAsync(principal, line, column, TestUtil.Ct));
        Assert.NotEmpty(await service.GetSemanticTokensAsync(target.Path, TestUtil.Ct));

        service.CloseProject();
        Assert.Empty(await service.GetSemanticTokensAsync(target.Path, TestUtil.Ct));
        Assert.Null(await service.GetHoverAsync(target.Path, target.StartLine, target.StartColumn, TestUtil.Ct));

        var regenerated = await service.GetMetadataDocumentAsync(target.Path, TestUtil.Ct);
        Assert.NotNull(regenerated);
        Assert.Contains("public sealed class ScriptContext", regenerated.Text, StringComparison.Ordinal);
        Assert.NotEmpty(await service.GetSemanticTokensAsync(target.Path, TestUtil.Ct));

        service.OpenProject(project.Root);
        Assert.Empty(await service.GetSemanticTokensAsync(target.Path, TestUtil.Ct));

        var again = await service.GetMetadataDocumentAsync(target.Path, TestUtil.Ct);
        Assert.NotNull(again);
        Assert.Equal(regenerated.Text, again.Text);

        // F12 de novo cai no mesmo lugar (o texto gerado é determinístico).
        Assert.Equal(target, Assert.Single(await service.GetDefinitionsAsync(principal, line, column, TestUtil.Ct)));
    }

    [Fact]
    public async Task UnknownFile_OrNothingUnderTheCursor_ReturnsEmpty()
    {
        using var service = NewService();
        var unknown = TestUtil.LoosePath("NaoExiste.cs");

        Assert.Empty(await service.GetDefinitionsAsync(unknown, 1, 1, TestUtil.Ct));
        Assert.Empty(await service.GetImplementationsAsync(unknown, 1, 1, TestUtil.Ct));
        Assert.Empty(await service.GetReferencesAsync(unknown, 1, 1, includeDeclaration: true, TestUtil.Ct));
        Assert.Null(await service.GetMetadataDocumentAsync(unknown, TestUtil.Ct));
        Assert.Null(await service.GetMetadataDocumentAsync(Path.Combine(LanguageService.MetadataRoot, "Nada", "Nada.Tipo.cs"), TestUtil.Ct));
        Assert.Null(await service.GetMetadataDocumentAsync(
            Path.Combine(LanguageService.MetadataRoot, "ModBridge.Scripting", "ModBridge.Scripting.NaoExiste.cs"), TestUtil.Ct));

        // Namespace, palavra-chave e espaço em branco: nada a navegar.
        var code = TestUtil.Code("""
            namespace Exemplo.Teste;

            public static class Vazio
            {
                public static void Nada()
                {
                    return;
                }
            }
            """);
        var path = TestUtil.LoosePath("Vazio.cs");
        service.SetDocument(path, code);
        var (namespaceLine, namespaceColumn) = TestUtil.Find(code, "Teste");
        Assert.Empty(await service.GetDefinitionsAsync(path, namespaceLine, namespaceColumn, TestUtil.Ct));
        var (returnLine, returnColumn) = TestUtil.Find(code, "return");
        Assert.Empty(await service.GetDefinitionsAsync(path, returnLine, returnColumn, TestUtil.Ct));
        Assert.Empty(await service.GetReferencesAsync(path, returnLine, returnColumn, includeDeclaration: true, TestUtil.Ct));
        Assert.Empty(await service.GetImplementationsAsync(path, returnLine, returnColumn, TestUtil.Ct));
        Assert.Empty(await service.GetDefinitionsAsync(path, 2, 1, TestUtil.Ct));
    }

    [Fact]
    public async Task DocumentChanges_WithMetadataPath_AreIgnored()
    {
        using var service = NewService();

        // Sem projeto aberto qualquer .cs entraria como avulso — menos um caminho de metadados.
        var fake = Path.Combine(LanguageService.MetadataRoot, "Falso", "Falso.Tipo.cs");
        Assert.True(LanguageService.IsMetadataPath(fake));
        Assert.False(LanguageService.IsMetadataPath(TestUtil.LoosePath("Normal.cs")));
        Assert.False(LanguageService.IsMetadataPath(LanguageService.MetadataRoot));
        service.SetDocument(fake, "public class Tipo { }");
        Assert.Empty(await service.GetSemanticTokensAsync(fake, TestUtil.Ct));
        Assert.Empty(await service.GetDiagnosticsAsync(fake, TestUtil.Ct));
        Assert.Null(await service.GetMetadataDocumentAsync(fake, TestUtil.Ct));

        // Um documento de metadados de verdade também não muda nem sai com SetDocument/RemoveDocument/RenameDocument.
        var path = TestUtil.LoosePath("Principal.cs");
        var code = TestUtil.Code(LogCode);
        service.SetDocument(path, code);
        var (line, column) = TestUtil.Find(code, "Log.Info");
        var target = Assert.Single(await service.GetDefinitionsAsync(path, line, column, TestUtil.Ct));
        var original = await service.GetMetadataDocumentAsync(target.Path, TestUtil.Ct);
        Assert.NotNull(original);

        service.SetDocument(target.Path, "// apagado");
        service.RemoveDocument(target.Path);
        service.RenameDocument(target.Path, TestUtil.LoosePath("Outro.cs"));

        var still = await service.GetMetadataDocumentAsync(target.Path, TestUtil.Ct);
        Assert.NotNull(still);
        Assert.Equal(original.Text, still.Text);
        Assert.NotEmpty(await service.GetSemanticTokensAsync(target.Path, TestUtil.Ct));
    }

    // ------------------------------------------------------------------ utilitários

    private static LanguageService NewService() =>
        new(new LanguageServiceOptions { CompletionEnabled = false });

    private static LanguageService OpenProject(TempProject project)
    {
        var service = NewService();
        service.OpenProject(project.Root);
        return service;
    }

    /// <summary>Escreve o arquivo no projeto e devolve o caminho completo e o texto gravado (com <c>\n</c>).</summary>
    private static (string Path, string Text) Write(TempProject project, string relativePath, string text)
    {
        var path = project.Write(relativePath, text);
        return (path, File.ReadAllText(path));
    }

    /// <summary>
    /// O destino é o nome <paramref name="name"/>, que começa na <paramref name="occurrence"/>-ésima ocorrência de
    /// <paramref name="marker"/> no arquivo.
    /// </summary>
    private static void AssertTarget(NavigationTarget target, string path, string text, string marker, string name, int occurrence = 0)
    {
        var (line, column) = TestUtil.Find(text, marker, occurrence);
        Assert.Equal(path, target.Path, ignoreCase: true);
        Assert.False(target.IsMetadata);
        Assert.Equal((line, column), (target.StartLine, target.StartColumn));
        Assert.Equal((line, column + name.Length), (target.EndLine, target.EndColumn));
    }

    /// <summary>Trecho do texto coberto pelo destino (numa linha só).</summary>
    private static string TextAt(string text, NavigationTarget target)
    {
        Assert.Equal(target.StartLine, target.EndLine);
        var line = text.Split('\n')[target.StartLine - 1];
        return line[(target.StartColumn - 1)..(target.EndColumn - 1)];
    }
}
