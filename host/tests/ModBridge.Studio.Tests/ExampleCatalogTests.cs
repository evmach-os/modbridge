using ModBridge.Studio.Services;
using Xunit;

namespace ModBridge.Studio.Tests;

/// <summary>
/// Galeria de exemplos (<see cref="ExampleCatalog"/>, compilado do código do Studio): versões do mesmo exemplo (mesmo
/// número na mesma categoria) num cartão só, "sem IA" / "com IA", e quem exige a IA local (categoria <c>ia</c> ou
/// <c>"requiresAi": true</c> no manifesto).
/// </summary>
public sealed class ExampleCatalogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modbridge-studio-tests", "exemplos", Guid.NewGuid().ToString("N"));

    public ExampleCatalogTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Limpeza de temporário: melhor esforço.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void Versions_SameNumberInSameGroup_BecomeOneCard()
    {
        Example("minecraft/05-AcaoReacao", "Ação e reação");
        Example("minecraft/06-MemoriaDoParceiro", "Memória do parceiro", summary: "O parceiro lembra de você.");
        Example("minecraft/06-MemoriaDoParceiroIA", "Memória do parceiro (IA)", requiresAi: true, files: 3);

        var cards = ExampleCatalog.Load(_root);

        Assert.Equal(2, cards.Count);
        var memory = Assert.Single(cards, c => c.Default.Project.Id == "minecraft/06-MemoriaDoParceiro");
        Assert.Equal("complexo", memory.Level);
        Assert.Equal("minecraft", memory.Group);
        Assert.Equal("Minecraft", memory.GroupName);
        Assert.Collection(
            memory.Versions,
            v =>
            {
                Assert.Equal("minecraft/06-MemoriaDoParceiro", v.Project.Id);
                Assert.Equal(ExampleCatalog.WithoutAiLabel, v.Label);
                Assert.False(v.Project.RequiresAi);
                Assert.Equal("Memória do parceiro", v.Project.Name);
                Assert.Equal("O parceiro lembra de você.", v.Project.Summary);
            },
            v =>
            {
                Assert.Equal("minecraft/06-MemoriaDoParceiroIA", v.Project.Id);
                Assert.Equal(ExampleCatalog.WithAiLabel, v.Label);
                Assert.True(v.Project.RequiresAi);
                Assert.Equal(3, v.Project.FileCount);
            });

        var single = Assert.Single(cards, c => c.Default.Project.Id == "minecraft/05-AcaoReacao");
        Assert.Single(single.Versions);
        Assert.Equal("complexo", single.Level);
    }

    [Fact]
    public void Versions_WithAiFolderFirstAlphabetically_StillListWithoutAiFirst()
    {
        // "06-AIA..." vem antes de "06-B..." pelo nome, mas a versão sem IA é a padrão do cartão.
        Example("vrchat/06-AGuiaIA", "Guia (IA)", requiresAi: true);
        Example("vrchat/06-Guia", "Guia");

        var card = Assert.Single(ExampleCatalog.Load(_root));

        Assert.Equal("vrchat/06-Guia", card.Default.Project.Id);
        Assert.Equal(new[] { ExampleCatalog.WithoutAiLabel, ExampleCatalog.WithAiLabel }, card.Versions.Select(v => v.Label));
    }

    [Fact]
    public void SameNumber_InDifferentGroups_AreSeparateCards()
    {
        Example("geral/06-GuardaPatrulha", "Guarda");
        Example("minecraft/06-MemoriaDoParceiro", "Memória");

        var cards = ExampleCatalog.Load(_root);

        Assert.Equal(2, cards.Count);
        Assert.All(cards, c => Assert.Single(c.Versions));
    }

    [Fact]
    public void TwoVersionsWithoutAi_AreLabelledByFolder()
    {
        Example("geral/07-ColetaSimples", "Coleta");
        Example("geral/07-ColetaComBau", "Coleta com baú");

        var card = Assert.Single(ExampleCatalog.Load(_root));

        Assert.Equal(new[] { "ColetaComBau", "ColetaSimples" }, card.Versions.Select(v => v.Label));
    }

    [Fact]
    public void LanguageVersions_JoinTheCSharpCard()
    {
        Example("geral/01-OlaMundo", "Olá");
        Example("ia/04-Cerebro", "Cérebro");
        Example("linguagens/01-OlaMundo-Lua", "Olá (Lua)", language: "lua");
        Example("linguagens/01-OlaMundo-TypeScript", "Olá (TypeScript)", language: "typescript");
        Example("linguagens/09-Cerebro-Lua", "Cérebro (Lua)", requiresAi: true, language: "lua");
        Example("linguagens/10-Recados-Lua", "Recados (Lua)", language: "lua");

        var cards = ExampleCatalog.Load(_root).ToDictionary(c => c.Default.Project.Id);

        Assert.Equal(3, cards.Count);
        Assert.Equal(["csharp", "lua", "typescript"], cards["geral/01-OlaMundo"].Versions.Select(v => v.Project.Language));
        Assert.All(cards["geral/01-OlaMundo"].Versions, v => Assert.Equal(ExampleCatalog.WithoutAiLabel, v.Label));
        Assert.Equal("ia", cards["ia/04-Cerebro"].Group);
        Assert.Equal(2, cards["ia/04-Cerebro"].Versions.Count);
        Assert.Equal("geral", cards["linguagens/10-Recados-Lua"].Group);
    }

    /// <summary>Os exemplos do ModBridge: cada um aparece uma vez só, com as linguagens dele dentro do cartão.</summary>
    [Fact]
    public void ShippedExamples_AppearOnceEach()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "examples", "linguagens")))
        {
            root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("host/examples");
        }

        var cards = ExampleCatalog.Load(Path.Combine(root, "examples"));
        int With(string language) => cards.Count(c => c.Versions.Any(v => v.Project.Language == language));

        Assert.Equal((42, 40, 13, 13), (cards.Count, With("csharp"), With("lua"), With("typescript")));
        Assert.DoesNotContain(cards, c => c.Group == ExampleCatalog.LanguagesGroup);
    }

    [Fact]
    public void FoldersWithoutNumber_AreNeverGrouped()
    {
        Example("geral/Avulso", "Avulso");
        Example("geral/AvulsoIA", "Avulso (IA)", requiresAi: true);

        var cards = ExampleCatalog.Load(_root);

        Assert.Equal(2, cards.Count);
        Assert.All(cards, c => Assert.Single(c.Versions));
    }

    [Fact]
    public void RequiresAi_ByAiGroupOrManifestFlag()
    {
        Example("ia/01-OQueEstouVendo", "O que estou vendo");
        Example("minecraft/06-MemoriaDoParceiroIA", "Memória (IA)", requiresAi: true);
        Example("minecraft/01-Movimentacao", "Movimentação");
        var withComments = Example("geral/01-OlaMundo", "Olá");
        File.WriteAllText(Path.Combine(withComments, "modbridge.project.json"), """
            {
              // comentário e vírgula sobrando são aceitos, como no resto do manifesto
              "formatVersion": 1, "name": "Olá", "description": "", "sdkVersion": "0.1", "tickMs": 50, "session": "",
              "requiresAi": false,
            }
            """);

        var projects = ExampleCatalog.Scan(_root).ToDictionary(p => p.Id);

        Assert.True(projects["ia/01-OQueEstouVendo"].RequiresAi);
        Assert.True(projects["minecraft/06-MemoriaDoParceiroIA"].RequiresAi);
        Assert.False(projects["minecraft/01-Movimentacao"].RequiresAi);
        Assert.False(projects["geral/01-OlaMundo"].RequiresAi);
        Assert.True(ExampleCatalog.RequiresAi("IA", Path.Combine(_root, "minecraft", "01-Movimentacao")));
        Assert.False(ExampleCatalog.RequiresAi("minecraft", Path.Combine(_root, "minecraft", "01-Movimentacao")));
    }

    [Fact]
    public void Games_ComeFromTheGroupOrTheManifest()
    {
        Example("minecraft/01-Guarda", "Guarda");
        Example("geral/01-Ola", "Olá");
        var vr = Example("geral/02-Gestos", "Gestos");
        var manifest = Path.Combine(vr, "modbridge.project.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).TrimEnd().TrimEnd('}').TrimEnd() + ", \"games\": [\"Cyberpunk\", 3, \"\"] }");

        var games = ExampleCatalog.Load(_root).ToDictionary(c => c.Default.Project.Id, c => c.Games);

        Assert.Equal(["minecraft"], games["minecraft/01-Guarda"]);
        Assert.Empty(games["geral/01-Ola"]);
        Assert.Equal(["cyberpunk"], games["geral/02-Gestos"]);
    }

    [Fact]
    public void ReadRequiresAi_InvalidOrMissingManifest_IsFalse()
    {
        var dir = Path.Combine(_root, "quebrado");
        Directory.CreateDirectory(dir);
        Assert.False(ExampleCatalog.ReadRequiresAi(dir));

        File.WriteAllText(Path.Combine(dir, "modbridge.project.json"), "{ isto não é json");
        Assert.False(ExampleCatalog.ReadRequiresAi(dir));

        File.WriteAllText(Path.Combine(dir, "modbridge.project.json"), """{ "requiresAi": "sim" }""");
        Assert.False(ExampleCatalog.ReadRequiresAi(dir));

        File.WriteAllText(Path.Combine(dir, "modbridge.project.json"), """{ "requiresAi": true }""");
        Assert.True(ExampleCatalog.ReadRequiresAi(dir));
    }

    [Fact]
    public void Cards_FollowGroupOrderThenNumber()
    {
        Example("ia/02-NpcQueConversa", "NPC");
        Example("minecraft/02-NpcGuarda", "Guarda");
        Example("geral/02-DiaENoite", "Dia");
        Example("geral/01-OlaMundo", "Olá");
        Example("midia/01-Prints", "Prints");

        var ids = ExampleCatalog.Load(_root).Select(c => c.Default.Project.Id).ToList();

        Assert.Equal(new[] { "geral/01-OlaMundo", "geral/02-DiaENoite", "minecraft/02-NpcGuarda", "midia/01-Prints", "ia/02-NpcQueConversa" }, ids);
    }

    [Theory]
    [InlineData("geral", "05-Contador", "simples")]
    [InlineData("geral", "06-Guarda", "complexo")]
    [InlineData("minecraft", "03-PensarEReagir", "simples")]
    [InlineData("minecraft", "06-MemoriaDoParceiroIA", "complexo")]
    [InlineData("ia", "04-CompanheiroComCerebro", "complexo")]
    [InlineData("midia", "03-Replay", "simples")]
    public void Level_ComesFromTheNumber(string group, string folder, string level)
    {
        Assert.Equal(level, ExampleCatalog.LevelOf(group, folder, string.Empty));
    }

    /// <summary>Cria <c>&lt;raiz&gt;/&lt;id&gt;</c> com manifesto, LEIAME e <paramref name="files"/> arquivos .cs.</summary>
    private string Example(string id, string name, bool requiresAi = false, string? summary = null, int files = 1, string language = "csharp")
    {
        var dir = Path.Combine(_root, id.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.Combine(dir, "Principal"));
        var flag = requiresAi ? """, "requiresAi": true""" : string.Empty;
        File.WriteAllText(
            Path.Combine(dir, "modbridge.project.json"),
            $$"""{ "formatVersion": 1, "name": "{{name}}", "description": "", "sdkVersion": "0.1", "tickMs": 50, "session": "", "language": "{{language}}"{{flag}} }""");
        File.WriteAllText(Path.Combine(dir, "LEIAME.md"), $"# {name}\n\n{summary ?? "Resumo."}\n\nMais texto.\n");
        for (var i = 0; i < files; i++)
        {
            File.WriteAllText(Path.Combine(dir, "Principal", $"Script{i}.cs"), "// vazio\n");
        }

        return dir;
    }
}
