using System.Text.Json;
using ModBridge.Scripting;
using ModBridge.Studio.Services;
using Xunit;

namespace ModBridge.Studio.Tests;

/// <summary>"IA deste projeto": lê e troca a escolha no manifesto, sem perder perfis e com a cópia do arquivo de antes.</summary>
public sealed class AiManifestTests : IDisposable
{
    private const string WithProfiles = """
        {
          "formatVersion": 1, "name": "Mod", "campoMeu": { "a": 1 },
          "ai": {
            "defaultProfile": "parceiro", "address": "pipe://meu-motor", "trace": false,
            "profiles": {
              "parceiro": { "model": "gemma-4-E4B-it", "system": "Você é a Nova.", "timeoutMs": 45000, "fallback": ["visao"] },
              "visao": { "model": "gemma-4-E2B-it", "imageTokens": 280, "maxCallsPerMinute": 6 }
            }
          }
        }
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "modbridge-studio-tests", "ia-projeto", Guid.NewGuid().ToString("N"));

    private string ManifestPath => Path.Combine(_dir, ScriptProject.ManifestFileName);

    private string BackupPath => Path.Combine(_dir, ".studio", AiManifest.BackupFileName);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private ScriptProject Open(string manifest)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(ManifestPath, manifest);
        return ScriptProject.Load(_dir);
    }

    [Fact]
    public void Profile_IsTheProjectChoice_AndReadingWritesNothing()
    {
        var ai = AiManifest.Read(Open(WithProfiles));

        Assert.Equal(("gemma-4-E4B-it", "profile", null), (ai.Model, ai.Source, ai.OptionKey));
        Assert.Equal([new ProjectAiProfileDto("visao", "gemma-4-E2B-it")], ai.Others);
        Assert.Equal(WithProfiles, File.ReadAllText(ManifestPath));
        Assert.False(File.Exists(BackupPath));
    }

    [Fact]
    public void Save_ChangesOnlyTheDefaultProfile_AndKeepsTheOldFile()
    {
        var project = Open(WithProfiles);
        AiManifest.Save(project, "anthropic:claude-haiku-5-5");

        Assert.Equal("anthropic:claude-haiku-5-5", AiManifest.Read(ScriptProject.Load(_dir)).Model);
        var ai = project.Manifest.Ai;
        Assert.Equal(("parceiro", "pipe://meu-motor", false), (ai.DefaultProfile, ai.Address, ai.Trace));
        Assert.Equal("Você é a Nova.", ai.Profiles["parceiro"].SystemPrompt);
        Assert.Equal(TimeSpan.FromSeconds(45), ai.Profiles["parceiro"].Timeout);
        Assert.Equal(["visao"], ai.Profiles["parceiro"].Fallback);
        Assert.Equal(("gemma-4-E2B-it", 280, 6), (ai.Profiles["visao"].Model, ai.Profiles["visao"].ImageTokens, ai.Profiles["visao"].MaxCallsPerMinute));
        using var json = JsonDocument.Parse(File.ReadAllText(ManifestPath));
        Assert.Equal(1, json.RootElement.GetProperty("campoMeu").GetProperty("a").GetInt32());
        Assert.Equal(WithProfiles, File.ReadAllText(BackupPath));

        // A segunda troca não mexe na cópia: ela é sempre o arquivo original.
        AiManifest.Save(project, "");
        Assert.Equal("", AiManifest.Read(project).Model);
        Assert.Equal(WithProfiles, File.ReadAllText(BackupPath));
    }

    [Fact]
    public void Save_SameValue_WritesNothing()
    {
        AiManifest.Save(Open(WithProfiles), " gemma-4-E4B-it ");
        Assert.Equal(WithProfiles, File.ReadAllText(ManifestPath));
        Assert.False(File.Exists(BackupPath));
    }

    [Fact]
    public void ProjectWithoutAi_StartsAtTheDefault_AndCanChoose()
    {
        var project = Open("""{ "formatVersion": 1, "name": "Mod" }""");
        Assert.Equal("", AiManifest.Read(project).Model);
        Assert.Empty(AiManifest.Read(project).Others);

        AiManifest.Save(project, "gemma-4-E2B-it");
        Assert.Equal("gemma-4-E2B-it", ScriptProject.Load(_dir).Manifest.Ai.Resolve(null).Model);
    }

    [Fact]
    public void ModelOption_Wins_AndOldProfileNamesStillWork()
    {
        const string Manifest = """
            {
              "formatVersion": 1, "name": "Mod",
              "options": [{ "key": "modelo", "label": "Modelo de IA", "type": "ai-model" }],
              "optionValues": { "modelo": "rapido" },
              "ai": { "defaultProfile": "parceiro", "profiles": { "parceiro": {}, "rapido": { "model": "gemma-4-E2B-it" } } }
            }
            """;
        var project = Open(Manifest);
        var ai = AiManifest.Read(project);
        Assert.Equal(("gemma-4-E2B-it", "option", "modelo"), (ai.Model, ai.Source, ai.OptionKey));

        AiManifest.Save(project, "nemotron");
        Assert.Equal("nemotron", project.OptionValues["modelo"].GetString());
        Assert.Equal("gemma-4-E2B-it", project.Manifest.Ai.Profiles["rapido"].Model);
        Assert.Equal(Manifest, File.ReadAllText(BackupPath));

        AiManifest.Save(project, null);
        Assert.False(project.OptionValues.ContainsKey("modelo"));
        Assert.Equal("", AiManifest.Read(project).Model);
    }

    [Fact]
    public void Save_RefusesAHugeName() =>
        Assert.Throws<InvalidDataException>(() => AiManifest.Save(Open(WithProfiles), new string('a', 201)));
}
