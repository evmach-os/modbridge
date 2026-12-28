using System.Text.Json;
using ModBridge.Scripting;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Os nativos que vêm com o app (<c>host/nativos/&lt;id&gt;</c>: "Parceiro com IA" e "Parceiro sem IA"), sem o bridge:
/// estão no catálogo, compilam sem erros (como os exemplos em <c>Example_CompilesWithoutErrors</c>), têm LEIAME e a
/// seção <c>"native"</c> e as opções combinadas.
/// </summary>
public sealed class BuiltInNativesTests
{
    /// <summary>Os nativos do app, em ordem de id.</summary>
    public static IReadOnlyList<string> NativeIds { get; } = ["parceiro", "parceiro-ia"];

    public static TheoryData<string> Natives
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var id in NativeIds)
            {
                data.Add(id);
            }

            return data;
        }
    }

    /// <summary>
    /// A pasta dos nativos: a cópia na saída do teste (<c>nativos/</c>, como <c>examples/</c>) ou, sem ela, a de
    /// <c>host/nativos</c> subindo a partir da saída.
    /// </summary>
    public static string NativesDirectory
    {
        get
        {
            var copied = Path.Combine(AppContext.BaseDirectory, NativeProjects.FolderName);
            if (Directory.Exists(copied))
            {
                return copied;
            }

            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "host", NativeProjects.FolderName);
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
            }

            return copied;
        }
    }

    [Fact]
    public void Catalog_HasExactlyTheBuiltInNatives()
    {
        Assert.True(Directory.Exists(NativesDirectory), $"nativos não encontrados em {NativesDirectory}");
        var list = NativeProjects.List(NativesDirectory);
        Assert.Equal(NativeIds.ToArray(), list.Select(n => n.Info.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());
        foreach (var native in list)
        {
            Assert.Equal(native.Info.Id == "parceiro-ia" ? "0.4.1" : "0.3.8", native.Info.Version);
            Assert.False(string.IsNullOrWhiteSpace(native.Info.Title), $"{native.Info.Id}: sem título");
            Assert.False(string.IsNullOrWhiteSpace(native.Info.Description), $"{native.Info.Id}: sem descrição");
            Assert.Equal(native.Info.Id, Path.GetFileName(native.Directory));
        }

        Assert.True(list.Single(n => n.Info.Id == "parceiro-ia").Info.RequiresAi, "parceiro-ia precisa de IA");
        Assert.False(list.Single(n => n.Info.Id == "parceiro").Info.RequiresAi, "parceiro não precisa de IA");
    }

    [Theory]
    [MemberData(nameof(Natives))]
    public void Native_CompilesWithoutErrors(string id)
    {
        var dir = Path.Combine(NativesDirectory, id);
        Assert.True(ScriptProject.IsProject(dir), $"{id} não é um projeto (não foi copiado para {dir}?)");
        Assert.True(File.Exists(Path.Combine(dir, "LEIAME.md")), $"{id} sem LEIAME.md");

        var project = ScriptProject.Load(dir);
        Assert.False(string.IsNullOrWhiteSpace(project.Manifest.Name));
        var sources = project.GetSourceFiles().Select(p => new ScriptSourceFile(p, File.ReadAllText(p))).ToList();
        Assert.NotEmpty(sources);

        var result = new ScriptCompiler().CompileFiles(sources);
        var diagnostics = $"{id}:{Environment.NewLine}{string.Join(Environment.NewLine, result.Diagnostics)}";
        Assert.True(result.Success, diagnostics);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == ScriptDiagnosticSeverity.Error);
    }

    [Theory]
    [MemberData(nameof(Natives))]
    public void Native_DeclaresTheAgreedOptions(string id)
    {
        var native = NativeProjects.List(NativesDirectory).Single(n => n.Info.Id == id);
        var options = native.Options.ToDictionary(o => o.Key, StringComparer.Ordinal);
        string[] expected = id == "parceiro-ia"
            ? ["nome", "cor", "modelo", "vozPersonagem", "distanciaSeguir", "iniciativa", "objetivo", "alcance", "ficarDepois", "autonomoComOutros", "reflexao", "reflexos", "treinoReflexos", "diasLugares", "voz", "verTela", "verTelaOnline", "cyberpunkAparencia", "cyberpunkFala", "cyberpunkCenas", "cyberpunkSurpresas", "cyberpunkCombate", "jogo"]
            : ["nome", "cor", "vozPersonagem", "distanciaSeguir", "reflexos", "treinoReflexos", "diasLugares", "cyberpunkAparencia", "cyberpunkCenas", "cyberpunkCombate", "jogo"];
        Assert.Equal(expected, native.Options.Select(o => o.Key).ToArray());
        Assert.Equal(ProjectOptionTypes.AiVoice, options["vozPersonagem"].Type);

        Assert.Equal(ProjectOptionTypes.String, options["nome"].Type);
        Assert.Equal(string.Empty, options["nome"].Default?.GetString());

        // A cor do corpo (Compartilhado/PartnerColors.cs): "auto" e a paleta inteira do SDK.
        Assert.Equal(ProjectOptionTypes.Choice, options["cor"].Type);
        Assert.Equal("auto", options["cor"].Default?.GetString());
        string[] colors = ["auto", .. ModBridge.Sdk.CompanionSkins.All];
        Assert.Equal(colors, options["cor"].Choices.Select(c => c.Value).ToArray());
        Assert.Equal(ProjectOptionTypes.Double, options["distanciaSeguir"].Type);
        Assert.Equal(4.5, options["distanciaSeguir"].Default?.GetDouble());
        Assert.Equal(ProjectOptionTypes.Bool, options["reflexos"].Type);
        Assert.Equal(JsonValueKind.True, options["reflexos"].Default?.ValueKind);
        Assert.Equal(ProjectOptionTypes.Bool, options["treinoReflexos"].Type);
        Assert.Equal(JsonValueKind.False, options["treinoReflexos"].Default?.ValueKind);
        Assert.Equal(ProjectOptionTypes.Int, options["diasLugares"].Type); // lugares lembrados perdem peso (PartnerMemory)
        Assert.Equal(5, options["diasLugares"].Default?.GetInt32());

        // MULTI-JOGO (Compartilhado/PartnerGame.cs): o perfil do jogo — auto (pelo jogo e pelas capacidades) ou fixo.
        Assert.Equal(ProjectOptionTypes.Choice, options["jogo"].Type);
        Assert.Equal("auto", options["jogo"].Default?.GetString());
        Assert.Equal(new[] { "auto", "minecraft", "skyrim", "cyberpunk", "generico" }, options["jogo"].Choices.Select(c => c.Value).ToArray());
        if (id == "parceiro-ia")
        {
            // A iniciativa (0.4.0) substituiu a "autonomia"; com outros jogadores, só age sozinho se o dono ligar.
            Assert.Equal(ProjectOptionTypes.Choice, options["iniciativa"].Type);
            Assert.Equal("ajuda de vez em quando", options["iniciativa"].Default?.GetString());
            Assert.Equal(new[] { "só quando peço", "ajuda de vez em quando", "autônomo" }, options["iniciativa"].Choices.Select(c => c.Value).ToArray());
            // Privacidade: ver a tela só perguntando, e nunca por um modelo online sem o dono ligar.
            Assert.Equal("perguntar", options["verTela"].Default?.GetString());
            Assert.Equal(JsonValueKind.False, options["verTelaOnline"].Default?.ValueKind);
            Assert.Equal(ProjectOptionTypes.String, options["objetivo"].Type);
            Assert.Equal(64, options["alcance"].Default?.GetInt32());
            Assert.Equal(60, options["ficarDepois"].Default?.GetInt32());
            Assert.Equal(JsonValueKind.False, options["autonomoComOutros"].Default?.ValueKind);
            Assert.Equal(ProjectOptionTypes.Bool, options["reflexao"].Type); // nível 4 (refletir sobre os planos)
            Assert.Equal(JsonValueKind.True, options["reflexao"].Default?.ValueKind);
            // Qualquer modelo do motor (tipo ai-model); vazio = o modelo de IA padrão do ModBridge.
            Assert.Equal(ProjectOptionTypes.AiModel, options["modelo"].Type);
            Assert.Equal(string.Empty, options["modelo"].Default?.GetString());
            Assert.Contains(options["modelo"].Choices, c => c.Value == "gemma-4-E4B-it"); // sugestões

            // As sugestões continuam sendo perfis do manifesto (valores salvos antigos valem pelo nome), e o perfil
            // padrão NÃO fixa modelo: segue o modelo padrão do ModBridge.
            var project = ScriptProject.Load(native.Directory);
            foreach (var choice in options["modelo"].Choices)
            {
                Assert.True(project.Manifest.Ai.Profiles.ContainsKey(choice.Value), $"modelo \"{choice.Value}\" sem perfil em \"ai.profiles\"");
            }

            Assert.Equal("parceiro", project.Manifest.Ai.DefaultProfile);
            Assert.True(string.IsNullOrEmpty(project.Manifest.Ai.Profiles["parceiro"].Model));
        }
    }

    /// <summary>
    /// As receitas de plano dos nativos, POR JOGO (<c>Planos/&lt;jogo&gt;/*.json</c>, NIVEL-4-E-PLANOS §9.5 e
    /// PLANO-SKYRIM §9): as combinadas de cada jogo, válidas, com os <c>{arg}</c> trocados, só com as habilidades que o
    /// perfil daquele jogo registra (Compartilhado/PartnerSkills.cs e Jogos/Skyrim/PartnerSkills.Skyrim.cs), ids únicos,
    /// nenhuma receita solta direto em <c>Planos/</c> e iguais nos dois nativos.
    /// </summary>
    [Theory]
    [MemberData(nameof(Natives))]
    public void Native_HasTheAgreedRecipes(string id)
    {
        var byGame = new Dictionary<string, (string[] Recipes, string[] Skills)>
        {
            ["minecraft"] = (
                ["abrigo_noturno", "fazer_tochas", "obter_carvao", "obter_ferro", "obter_madeira", "obter_pedra"],
                ["obter", "conseguir", "minerar", "fabricar", "colocar", "procurar", "cavar_escada", "ir_ate", "seguir", "entregar", "equipar", "esperar", "falar"]),
            ["skyrim"] = (
                ["abrir_passagem", "curar_dono", "saquear_e_voltar", "vasculhar_bau", "vigiar_acampamento"],
                ["seguir", "esperar", "vaguear", "ir_ate", "interagir", "saquear_corpo", "usar_habilidade", "curar_jogador",
                 "mudar_aparencia", "entregar", "equipar", "falar", "minerar_veio", "forjar", "acender_tocha", "abrir_fechadura"]),
        };
        var root = Path.Combine(NativesDirectory, id, PlanRecipeFolder.FolderName);
        Assert.True(Directory.Exists(root), $"{id} sem a pasta {PlanRecipeFolder.FolderName}/");
        Assert.Empty(Directory.GetFiles(root, "*.json")); // toda receita é de um jogo
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (game, (recipes, skills)) in byGame)
        {
            var folder = Path.Combine(root, game);
            var files = Directory.GetFiles(folder, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToList();
            Assert.Equal(recipes, files.Select(f => Path.GetFileNameWithoutExtension(f)).ToArray());
            foreach (var file in files)
            {
                var recipe = JsonPlanRecipe.Load(file, readOnly: true);
                Assert.True(recipe.Error is null, $"{id}/{game}/{Path.GetFileName(file)}: {recipe.Error}");
                Assert.Equal(Path.GetFileNameWithoutExtension(file), recipe.Name);
                Assert.True(names.Add(recipe.Name), $"receita repetida entre os jogos: {recipe.Name}");

                var plan = recipe.Build(ActionArgs.Of(("quantidade", 5), ("carvao", 2), ("alvo", "mock:chest"), ("segundos", 30)), recipe.Name + "#teste");
                Assert.NotEmpty(plan.Steps);
                Assert.DoesNotContain("{", plan.Goal, StringComparison.Ordinal);
                var all = plan.Steps.SelectMany(s => new[] { s }.Concat(s.Alternatives ?? [])).ToList();
                foreach (var step in all)
                {
                    Assert.Contains(step.Skill, skills);
                    Assert.False(string.IsNullOrWhiteSpace(step.Description), $"{recipe.Name}/{step.Id}: sem descrição");
                    foreach (var condition in (step.SkipIf ?? []).Concat(step.DoneWhen ?? []))
                    {
                        Assert.DoesNotContain("{", condition, StringComparison.Ordinal);
                    }
                }

                Assert.Equal(all.Count, all.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count());

                // Os dois nativos têm as mesmas receitas.
                var twin = Path.Combine(NativesDirectory, id == "parceiro" ? "parceiro-ia" : "parceiro", PlanRecipeFolder.FolderName, game, Path.GetFileName(file));
                Assert.Equal(File.ReadAllText(twin), File.ReadAllText(file));
            }
        }
    }

    /// <summary>
    /// MULTI-JOGO: o núcleo e o módulo do Skyrim são os MESMOS arquivos nos dois nativos (só a versão com IA tem o
    /// cérebro e o SkyrimMind), e o manifesto dá o título de cada jogo (<c>native.titles</c>).
    /// </summary>
    [Fact]
    public void Natives_ShareTheMultiGameCore()
    {
        string[] shared =
        [
            "Compartilhado/PartnerGame.cs", "Compartilhado/PartnerControl.cs", "Compartilhado/PartnerChronicle.cs",
            "Compartilhado/PartnerSpoken.cs", "Compartilhado/PartnerObjects.cs", "Compartilhado/PartnerClock.cs",
            "Eventos/entity.died/OnFoeDefeated.cs", "Eventos/player.voice/OnPlayerVoice.cs", "Eventos/hearing.speech/OnHearingSpeech.cs",
            "Compartilhado/PartnerSkills.cs", "Compartilhado/PartnerPlans.cs", "Compartilhado/PartnerPower.cs", "Compartilhado/PartnerMood.cs", "Compartilhado/PartnerSpeech.cs",
            "Compartilhado/Jogos/Skyrim/SkyrimActs.cs", "Compartilhado/Jogos/Skyrim/SkyrimCommands.cs",
            "Compartilhado/Jogos/Skyrim/PartnerSkills.Skyrim.cs", "Compartilhado/Jogos/Cyberpunk/CyberpunkScenes.cs",
            "Eventos/companion.control_released/OnPartnerControlReleased.cs",
            "Eventos/companion.control_restored/OnPartnerControlRestored.cs",
            "Eventos/companion.downed/OnPartnerDowned.cs", "Eventos/companion.recovered/OnPartnerRecovered.cs",
            "Eventos/companion.lost/OnPartnerLost.cs", "Eventos/dialogue.line/OnDialogueLine.cs",
            "Eventos/quest.updated/OnQuestUpdated.cs", "Eventos/location.changed/OnLocationChanged.cs",
        ];
        foreach (var file in shared)
        {
            var a = Path.Combine(NativesDirectory, "parceiro", file.Replace('/', Path.DirectorySeparatorChar));
            var b = Path.Combine(NativesDirectory, "parceiro-ia", file.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(a) && File.Exists(b), $"faltou {file} em um dos nativos");
            Assert.Equal(File.ReadAllText(b), File.ReadAllText(a));
        }

        Assert.True(File.Exists(Path.Combine(NativesDirectory, "parceiro-ia", "Compartilhado", "Jogos", "Skyrim", "SkyrimMind.cs")));
        foreach (var (id, skyrim) in new[] { ("parceiro", "Companheira sem IA"), ("parceiro-ia", "Companheira com IA") })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(NativesDirectory, id, ScriptProject.ManifestFileName)),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
            Assert.Equal(skyrim, doc.RootElement.GetProperty("native").GetProperty("titles").GetProperty("skyrim").GetString());
        }
    }
}
