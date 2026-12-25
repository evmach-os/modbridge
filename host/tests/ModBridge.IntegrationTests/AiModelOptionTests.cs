using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Scripting;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Opção sem código <c>"type": "ai-model"</c> (sem o bridge): declaração, padrão <c>""</c>, validação, gravação e leitura
/// por <c>ctx.Options</c>; e a compatibilidade com a opção antiga de modelo em <c>choice</c> (valores salvos continuam
/// valendo e viram perfil por <see cref="AiSettings.ProfileForModel"/>).
/// </summary>
public sealed class AiModelOptionTests
{
    private const string AiSection = """
        "ai": {
          "defaultProfile": "gemma-4-E4B-it",
          "profiles": {
            "gemma-4-E4B-it": { "model": "gemma-4-E4B-it", "timeoutMs": 45000, "maxTokens": 160 },
            "gemma-4-E2B-it": { "model": "gemma-4-E2B-it", "timeoutMs": 30000, "maxTokens": 120 }
          }
        }
        """;

    [Fact]
    public void Declaration_TypeAliasesAndDefaultEmpty()
    {
        Assert.Contains(ProjectOptionTypes.AiModel, ProjectOptionTypes.All);
        Assert.Equal("ai-model", ProjectOptionTypes.AiModel);

        using var doc = JsonDocument.Parse("""
            [
              { "key": "modelo", "label": "Modelo de IA", "type": "ai-model", "help": "Vazio = o padrão do ModBridge." },
              { "key": "m2", "type": "AIMODEL", "default": "  gemma-4-E4B-it ", "choices": ["gemma-4-E4B-it", "gemma-4-E2B-it"] },
              { "key": "m3", "type": "modelo-ia", "default": 5 },
              { "key": "m4", "type": "ai_model", "default": "" }
            ]
            """);
        var warnings = new List<string>();
        var definitions = ProjectOptionValues.ParseDefinitions(doc.RootElement, warnings);

        Assert.All(definitions, d => Assert.Equal(ProjectOptionTypes.AiModel, d.Type));
        Assert.Equal("Modelo de IA", definitions[0].Label);
        Assert.Equal("", definitions[0].Default!.Value.GetString());   // sem "default" = "" (o padrão do ModBridge)
        Assert.Equal("gemma-4-E4B-it", definitions[1].Default!.Value.GetString()); // sem espaços nas pontas
        Assert.Equal(new[] { "gemma-4-E4B-it", "gemma-4-E2B-it" }, definitions[1].Choices.Select(c => c.Value).ToArray());
        Assert.Equal("", definitions[2].Default!.Value.GetString());   // padrão inválido (número) = ""
        Assert.Contains("\"m3\"", Assert.Single(warnings), StringComparison.Ordinal);
        Assert.Equal("", definitions[3].Default!.Value.GetString());
    }

    [Fact]
    public void Voice_DefaultsToEmpty_AndTakesAnyName()
    {
        using var doc = JsonDocument.Parse("""[ { "key": "voz", "type": "ai-voice" }, { "key": "v2", "type": "voz", "default": " Lucy " }, { "key": "v3", "type": "ai-voice", "default": 5 } ]""");
        var warnings = new List<string>();
        var definitions = ProjectOptionValues.ParseDefinitions(doc.RootElement, warnings);
        Assert.All(definitions, d => Assert.Equal(ProjectOptionTypes.AiVoice, d.Type));
        Assert.Equal(["", "Lucy", ""], definitions.Select(d => d.Default!.Value.GetString()));
        Assert.Contains("\"v3\"", Assert.Single(warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void Normalize_AcceptsAnyModelNameAndEmpty_RejectsNonTextAndBadNames()
    {
        var option = new ProjectOption(
            "modelo", "Modelo", ProjectOptionTypes.AiModel, null,
            [new ProjectOptionChoice("gemma-4-E4B-it", "gemma-4-E4B-it")], "");

        Assert.Equal("Nemotron-Nano", Normalize(option, "\"  Nemotron-Nano  \""));  // fora das sugestões: vale
        Assert.Equal("gemma-4-E4B-it", Normalize(option, "\"gemma-4-E4B-it\""));
        Assert.Equal("", Normalize(option, "\"\""));                              // "" = o padrão do ModBridge
        Assert.Equal("", Normalize(option, "\"   \""));

        foreach (var invalid in new[] { "5", "true", "{ \"a\": 1 }", "[\"x\"]", "\"a\\nb\"", $"\"{new string('x', 201)}\"" })
        {
            using var doc = JsonDocument.Parse(invalid);
            Assert.False(option.TryNormalize(doc.RootElement, out _, out var error), invalid);
            Assert.False(string.IsNullOrEmpty(error));
        }
    }

    [Fact]
    public void Project_SavesAndReadsTheModel_EmptyMeansDefault_NullGoesBackToDefault()
    {
        var dir = TestUtil.NewTempDirectory("ai-model");
        try
        {
            WriteManifest(dir, """[ { "key": "modelo", "label": "Modelo de IA", "type": "ai-model" } ]""", optionValues: null);
            var project = ScriptProject.Load(dir);

            var definition = Assert.Single(project.OptionDefinitions);
            Assert.Equal(ProjectOptionTypes.AiModel, definition.Type);
            Assert.Equal("", project.Options.Get<string>("modelo"));
            Assert.True(project.Options.Has("modelo"));
            Assert.False(project.Options.IsSet("modelo"));
            // "" com o perfil padrão fixo (gemma-4-E4B-it) = o perfil que segue o modelo padrão do ModBridge.
            Assert.Equal(AiSettings.DefaultModelProfileName, project.Manifest.Ai.ProfileForModel(project.Options.Get("modelo", "")));

            // Qualquer nome de modelo (o motor pode estar fechado), sem espaços nas pontas.
            project.SetOptionValues(Change("modelo", " Nemotron-Nano-9B "));
            Assert.Equal("Nemotron-Nano-9B", project.Options.Get<string>("modelo"));
            Assert.True(project.Options.IsSet("modelo"));
            using (var doc = JsonDocument.Parse(File.ReadAllText(project.ManifestPath)))
            {
                Assert.Equal("Nemotron-Nano-9B", doc.RootElement.GetProperty("optionValues").GetProperty("modelo").GetString());
            }

            var reloaded = ScriptProject.Load(dir);
            Assert.Equal("Nemotron-Nano-9B", reloaded.Options.Get<string>("modelo"));
            var profile = reloaded.Manifest.Ai.ProfileForModel(reloaded.Options.Get("modelo", ""));
            Assert.Equal("modelo:Nemotron-Nano-9B", profile);
            Assert.Equal("Nemotron-Nano-9B", reloaded.Manifest.Ai.Resolve(profile).Model);
            Assert.Equal(TimeSpan.FromSeconds(45), reloaded.Manifest.Ai.Resolve(profile).Timeout); // limites do perfil padrão

            // "" salvo = "Padrão do ModBridge" escolhido de propósito; nulo volta ao padrão declarado.
            project.SetOptionValues(Change("modelo", ""));
            Assert.Equal("", project.Options.Get<string>("modelo"));
            Assert.True(project.Options.IsSet("modelo"));
            project.SetOptionValues(new Dictionary<string, JsonElement?> { ["modelo"] = null });
            Assert.False(project.Options.IsSet("modelo"));
            Assert.Equal("", project.Options.Get<string>("modelo"));

            // Inválido: nada gravado.
            Assert.Throws<ArgumentException>(() => project.SetOptionValues(
                new Dictionary<string, JsonElement?> { ["modelo"] = JsonSerializer.SerializeToElement(5) }));
            Assert.Throws<ArgumentException>(() => project.SetOptionValues(Change("modelo", "a\nb")));
            Assert.False(ScriptProject.Load(dir).Options.IsSet("modelo"));
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public void OldChoiceModelOption_SavedValuesKeepWorking_AndSurviveTheSwitchToAiModel()
    {
        var dir = TestUtil.NewTempDirectory("ai-model-choice");
        try
        {
            // Como o manifesto antigo dos nativos: "modelo" era um choice com os nomes dos perfis (= nomes dos modelos).
            const string choiceOption = """
                [ { "key": "modelo", "type": "choice", "default": "gemma-4-E4B-it", "choices": ["gemma-4-E4B-it", "gemma-4-E2B-it"] } ]
                """;
            WriteManifest(dir, choiceOption, optionValues: """{ "modelo": "gemma-4-E2B-it" }""");
            var project = ScriptProject.Load(dir);

            Assert.Equal(ProjectOptionTypes.Choice, Assert.Single(project.OptionDefinitions).Type);
            var saved = project.Options.Get<string>("modelo");
            Assert.Equal("gemma-4-E2B-it", saved);
            var profile = project.Manifest.Ai.ProfileForModel(saved);
            Assert.Equal("gemma-4-E2B-it", profile); // o perfil com esse nome
            Assert.Equal("gemma-4-E2B-it", project.Manifest.Ai.Resolve(profile).Model);
            Assert.Throws<ArgumentException>(() => project.SetOptionValues(Change("modelo", "Nemotron-Nano"))); // choice: só a lista

            // A mesma chave passa a ser ai-model: o valor salvo continua valendo e qualquer modelo passa a ser aceito.
            WriteManifest(dir, """[ { "key": "modelo", "type": "ai-model" } ]""", optionValues: """{ "modelo": "gemma-4-E2B-it" }""");
            var migrated = ScriptProject.Load(dir);
            Assert.Equal(ProjectOptionTypes.AiModel, Assert.Single(migrated.OptionDefinitions).Type);
            Assert.Equal("gemma-4-E2B-it", migrated.Options.Get<string>("modelo"));
            Assert.Equal("gemma-4-E2B-it", migrated.Manifest.Ai.ProfileForModel(migrated.Options.Get("modelo", "")));
            migrated.SetOptionValues(Change("modelo", "Nemotron-Nano"));
            Assert.Equal("Nemotron-Nano", migrated.Options.Get<string>("modelo"));
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    private static string? Normalize(ProjectOption option, string json)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.True(option.TryNormalize(doc.RootElement, out var normalized, out var error), error);
        return normalized.GetString();
    }

    private static IEnumerable<KeyValuePair<string, JsonElement?>> Change(string key, string value) =>
        [new KeyValuePair<string, JsonElement?>(key, JsonSerializer.SerializeToElement(value))];

    private static void WriteManifest(string dir, string options, string? optionValues) =>
        File.WriteAllText(Path.Combine(dir, ScriptProject.ManifestFileName), $$"""
            {
              "formatVersion": 1,
              "name": "Modelo de IA",
              "description": "",
              "sdkVersion": "0.1",
              "tickMs": 50,
              "session": "",
              {{AiSection}},
              "options": {{options}}{{(optionValues is null ? "" : ",\n  \"optionValues\": " + optionValues)}}
            }
            """);
}
