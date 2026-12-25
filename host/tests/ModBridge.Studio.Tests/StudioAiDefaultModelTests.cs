using ModBridge.Ai;
using ModBridge.Scripting;
using ModBridge.Studio.Settings;
using Xunit;

namespace ModBridge.Studio.Tests;

/// <summary>
/// Coleção em série: <see cref="AiMotors.DefaultModel"/> é do processo. Com <c>DisableParallelization</c>, o xUnit roda
/// esta coleção depois das paralelas, sozinha.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AiDefaultModelCollection
{
    public const string Name = "ia-modelo-padrao";
}

/// <summary>
/// O modelo de IA padrão do Studio até o runtime dos projetos: <c>studio.json</c> (<see cref="SettingsStore"/>,
/// <c>aiDefaultModel</c>) → <see cref="StudioAiDefaults.Apply"/> (o que o <c>AiService</c> faz ao abrir e em
/// <c>settings/update</c>: <see cref="AiMotors.DefaultModel"/>) → o projeto (<see cref="ScriptProject"/>: perfil
/// <c>padrao</c> sem modelo, opção <c>ai-model</c> deixada no padrão) → o perfil que a camada de IA resolve.
/// </summary>
[Collection(AiDefaultModelCollection.Name)]
public sealed class StudioAiDefaultModelTests : IDisposable
{
    private readonly string? _previous = AiMotors.DefaultModel;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "modbridge-studio-tests", "ia-padrao", Guid.NewGuid().ToString("N"));

    public StudioAiDefaultModelTests()
    {
        AiMotors.DefaultModel = null;
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        AiMotors.DefaultModel = _previous;
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void Settings_SaveNormalizeReload_AndValidate()
    {
        var path = Path.Combine(_dir, "studio.json");
        var store = new SettingsStore(path);
        Assert.Equal("", store.Current.AiDefaultModel);

        store.Update(s => s.AiDefaultModel = "  Nemotron-Nano-9B  ");
        Assert.Equal("Nemotron-Nano-9B", store.Current.AiDefaultModel);
        Assert.Contains("\"aiDefaultModel\": \"Nemotron-Nano-9B\"", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal("Nemotron-Nano-9B", new SettingsStore(path).Current.AiDefaultModel);

        // Inválido (studio.json editado à mão) = vazio, o padrão do motor-llm.
        store.Update(s => s.AiDefaultModel = "a\nb");
        Assert.Equal("", store.Current.AiDefaultModel);

        Assert.Null(StudioAiDefaults.Validate("gemma-4-E4B-it"));
        Assert.Null(StudioAiDefaults.Validate(""));
        Assert.Null(StudioAiDefaults.Validate(null));
        Assert.NotNull(StudioAiDefaults.Validate("a\nb"));
        Assert.NotNull(StudioAiDefaults.Validate(new string('x', AiMotors.MaxModelNameLength + 1)));
    }

    [Fact]
    public void DefaultModel_FromStudioSettings_ReachesTheProjectRuntime()
    {
        // studio.json gravado numa sessão anterior do Studio.
        var settingsPath = Path.Combine(_dir, "studio.json");
        new SettingsStore(settingsPath).Update(s => s.AiDefaultModel = "Nemotron-Nano-9B");
        var store = new SettingsStore(settingsPath);

        // Projeto: "padrao" sem modelo (o perfil padrão), um perfil fixo e a opção ai-model deixada no padrão.
        var project = LoadProject("livre", """
            "ai": { "profiles": { "padrao": { "maxTokens": 160 }, "visao": { "model": "gemma-4-E2B-it" } } },
            "options": [ { "key": "modelo", "label": "Modelo de IA", "type": "ai-model" } ]
            """);
        var ai = project.Manifest.Ai;
        Assert.Equal("", ai.Resolve(null).Model); // antes de aplicar: o padrão do motor

        Assert.True(StudioAiDefaults.Apply(store.Current)); // o AiService ao abrir o app
        Assert.Equal("Nemotron-Nano-9B", AiMotors.DefaultModel);
        Assert.False(StudioAiDefaults.Apply(store.Current)); // nada mudou

        Assert.Equal("Nemotron-Nano-9B", ai.Resolve(null).Model);
        Assert.Equal(160, ai.Resolve(null).MaxTokens);
        var fromOption = ai.ProfileForModel(project.Options.Get("modelo", ""));
        Assert.Equal("padrao", fromOption);
        Assert.Equal("Nemotron-Nano-9B", ai.Resolve(fromOption).Model);
        Assert.Equal("gemma-4-E2B-it", ai.Resolve("visao").Model); // perfil com modelo continua o dele

        // Perfil padrão que fixa um modelo (como os nativos): a opção no padrão também segue o Studio.
        var pinned = LoadProject("fixo", """
            "ai": { "defaultProfile": "gemma-4-E4B-it", "profiles": { "gemma-4-E4B-it": { "model": "gemma-4-E4B-it", "timeoutMs": 45000 } } },
            "options": [ { "key": "modelo", "type": "ai-model" } ]
            """);
        var pinnedProfile = pinned.Manifest.Ai.ProfileForModel(pinned.Options.Get("modelo", ""));
        Assert.Equal(AiSettings.DefaultModelProfileName, pinnedProfile);
        Assert.Equal("Nemotron-Nano-9B", pinned.Manifest.Ai.Resolve(pinnedProfile).Model);
        Assert.Equal(TimeSpan.FromSeconds(45), pinned.Manifest.Ai.Resolve(pinnedProfile).Timeout);

        // Trocar no Studio (settings/update → AiService.ApplySettings) vale para os projetos já carregados.
        store.Update(s => s.AiDefaultModel = "gemma-4-E4B-it");
        Assert.True(StudioAiDefaults.Apply(store.Current));
        Assert.Equal("gemma-4-E4B-it", ai.Resolve(fromOption).Model);
        Assert.Equal("gemma-4-E4B-it", pinned.Manifest.Ai.Resolve(pinnedProfile).Model);

        // Vazio no Studio = o padrão do motor-llm (o pedido vai sem modelo).
        store.Update(s => s.AiDefaultModel = "");
        Assert.True(StudioAiDefaults.Apply(store.Current));
        Assert.Null(AiMotors.DefaultModel);
        Assert.Equal("", ai.Resolve(fromOption).Model);
    }

    private ScriptProject LoadProject(string name, string sections)
    {
        var dir = Path.Combine(_dir, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, ScriptProject.ManifestFileName), $$"""
            {
              "formatVersion": 1,
              "name": "{{name}}",
              "description": "",
              "sdkVersion": "0.1",
              "tickMs": 50,
              "session": "",
              {{sections}}
            }
            """);
        return ScriptProject.Load(dir);
    }
}
