using System.Text.Json.Nodes;
using ModBridge.AiFiles;
using ModBridge.Scripting;
using Xunit;

namespace ModBridge.Studio.Tests;

/// <summary>
/// Arquivos de IA dos projetos (ModBridge.AiFiles, proposta ARQUIVOS-IA): geração numa pasta temporária, a seção "Suas
/// instruções" preservada, regerar com outra versão, ponteiro editado não sobrescrito, config MCP com outra entrada,
/// <c>.claude/settings.json</c> (só acrescenta; outras chaves e itens ficam; o que o usuário tirou/negou não volta),
/// <c>"aiFiles": false</c> e a referência da API gerada por reflexão.
/// </summary>
public sealed class AiFilesTests : IDisposable
{
    private const string Exe = @"C:\Programas\ModBridge\ModBridge.exe";
    private static readonly DateTimeOffset s_now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "modbridge-aifiles-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string NewProject(string name = "Projeto de Teste", Action<JsonObject>? manifest = null)
    {
        var dir = Path.Combine(_root, ProjectFolder(name));
        ScriptProject.Create(dir, name, "Um projeto para os testes dos arquivos de IA.");
        if (manifest is not null)
        {
            var path = Path.Combine(dir, ScriptProject.ManifestFileName);
            var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            manifest(json);
            File.WriteAllText(path, json.ToJsonString());
        }

        return dir;
    }

    private static string ProjectFolder(string name) => string.Concat(name.Where(char.IsLetterOrDigit));

    private static AiFilesResult Generate(string dir, string version = "1.0.0", string? hint = null, bool force = false) =>
        AiFilesGenerator.Generate(new AiFilesRequest
        {
            ProjectDirectory = dir,
            ProjectName = "Projeto de Teste",
            ProjectDescription = "Um projeto para os testes dos arquivos de IA.",
            ExePath = Exe,
            Version = version,
            GameHint = hint,
            Force = force,
            Now = s_now,
        });

    private static string Read(string dir, string relative) =>
        File.ReadAllText(Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar)));

    private static bool Exists(string dir, string relative) =>
        File.Exists(Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar)));

    // ------------------------------------------------------------------ geração

    [Fact]
    public void Generate_FollowsTheProjectLanguage()
    {
        foreach (var language in new[] { ProjectLanguages.CSharp, ProjectLanguages.Lua, ProjectLanguages.TypeScript })
        {
            var dir = Path.Combine(_root, language);
            ScriptProject.Create(dir, language, null, language);
            Generate(dir);
            var agents = Read(dir, "AGENTS.md");
            Assert.DoesNotContain("{{", agents, StringComparison.Ordinal);
            Assert.Equal(language != ProjectLanguages.CSharp, agents.Contains("## Este projeto é em " + ProjectLanguages.DisplayName(language), StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Generate_CreatesAllFiles()
    {
        var dir = NewProject();
        var result = Generate(dir);

        Assert.Equal(AiFilesStatus.Generated, result.Status);
        Assert.Equal("primeira vez", result.Reason);
        Assert.Empty(result.Kept);

        var agents = Read(dir, "AGENTS.md");
        Assert.StartsWith("<!-- modbridge:inicio v1.0.0 -->", agents, StringComparison.Ordinal);
        Assert.Contains("<!-- modbridge:fim -->", agents, StringComparison.Ordinal);
        Assert.Contains("## Suas instruções", agents, StringComparison.Ordinal);
        Assert.Contains("Projeto de Teste", agents, StringComparison.Ordinal);
        Assert.Contains("`Eventos/`", agents, StringComparison.Ordinal);
        Assert.DoesNotContain("{{", agents, StringComparison.Ordinal);

        var claude = Read(dir, "CLAUDE.md");
        Assert.Contains("@AGENTS.md", claude, StringComparison.Ordinal);
        Assert.Contains("## Suas instruções", claude, StringComparison.Ordinal);

        Assert.Contains("AGENTS.md", Read(dir, ".github/copilot-instructions.md"), StringComparison.Ordinal);
        var cursor = Read(dir, ".cursor/rules/modbridge.mdc");
        Assert.StartsWith("---\n", cursor, StringComparison.Ordinal);
        Assert.Contains("alwaysApply: true", cursor, StringComparison.Ordinal);
        Assert.Contains("AGENTS.md", Read(dir, ".grok/rules/modbridge.md"), StringComparison.Ordinal);
        Assert.Contains("AGENTS.md", Read(dir, ".grok/GROK.md"), StringComparison.Ordinal);
        Assert.Contains("@./AGENTS.md", Read(dir, "GEMINI.md"), StringComparison.Ordinal);

        foreach (var file in new[] { "GUIA.md", "REFERENCIA-API.md", "JOGO.md", "versao.json" })
        {
            Assert.True(Exists(dir, ".modbridge/ai/" + file), file);
        }

        foreach (var recipe in AiRecipes.All)
        {
            Assert.True(Exists(dir, $".modbridge/ai/receitas/{recipe.Id}.md"), recipe.Id);
            var skill = Read(dir, $".claude/skills/{recipe.Id}/SKILL.md");
            Assert.StartsWith($"---\nname: {recipe.Id}\ndescription: \"", skill, StringComparison.Ordinal);
            Assert.DoesNotContain("](../GUIA.md)", skill, StringComparison.Ordinal); // links reescritos para a pasta da skill
        }

        var state = JsonNode.Parse(Read(dir, ".modbridge/ai/versao.json"))!;
        Assert.Equal("1.0.0", (string?)state["modbridge"]);
        Assert.Equal(GameGuide.Generic, (string?)state["jogo"]);
        Assert.Equal(Exe, (string?)state["exe"]);
        Assert.Equal("2026-12-20T12:00:00Z", (string?)state["geradoEm"]);
        Assert.NotNull(state["arquivos"]!["GEMINI.md"]);

        AssertMcpEntry(Read(dir, ".mcp.json"), "mcpServers", dir, withType: true);
        AssertMcpEntry(Read(dir, ".vscode/mcp.json"), "servers", dir, withType: true);
        AssertMcpEntry(Read(dir, ".cursor/mcp.json"), "mcpServers", dir, withType: false);

        // Mesma versão, nada mudou: em dia, nada gravado.
        var again = Generate(dir);
        Assert.Equal(AiFilesStatus.UpToDate, again.Status);
        Assert.Empty(again.Written);
    }

    private static void AssertMcpEntry(string json, string key, string dir, bool withType)
    {
        var entry = JsonNode.Parse(json)![key]!["modbridge"]!;
        Assert.Equal(Exe, (string?)entry["command"]);
        var args = string.Join("|", entry["args"]!.AsArray().Select(a => (string?)a));
        Assert.Equal("mcp|--project|" + Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)), args);
        Assert.Equal(withType ? "stdio" : null, (string?)entry["type"]);
    }

    [Fact]
    public void Generate_KeepsUserInstructions()
    {
        var dir = NewProject();
        Generate(dir);
        const string Mine = "- Responda sempre em português.\n- Não mexa no Principal/.";
        File.AppendAllText(Path.Combine(dir, "AGENTS.md"), "\n" + Mine + "\n");
        File.AppendAllText(Path.Combine(dir, "CLAUDE.md"), "\nUse frases curtas.\n");

        var result = Generate(dir, version: "1.0.1");

        Assert.Equal(AiFilesStatus.Generated, result.Status);
        var agents = Read(dir, "AGENTS.md");
        Assert.StartsWith("<!-- modbridge:inicio v1.0.1 -->", agents, StringComparison.Ordinal);
        Assert.EndsWith(Mine + "\n", agents, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(agents, "<!-- modbridge:inicio"));
        Assert.Contains("Use frases curtas.", Read(dir, "CLAUDE.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_ExistingAgentsWithoutMarkers_BecomesUserSection()
    {
        var dir = NewProject();
        File.WriteAllText(Path.Combine(dir, "AGENTS.md"), "# Minhas regras\n\nUse tabs.\n");

        Generate(dir);

        var agents = Read(dir, "AGENTS.md");
        Assert.StartsWith("<!-- modbridge:inicio v1.0.0 -->", agents, StringComparison.Ordinal);
        var userIndex = agents.IndexOf("## Suas instruções", StringComparison.Ordinal);
        Assert.True(userIndex > agents.IndexOf("<!-- modbridge:fim -->", StringComparison.Ordinal));
        Assert.Contains("# Minhas regras\n\nUse tabs.", agents[userIndex..], StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_NewVersion_RegeneratesGeneratedParts()
    {
        var dir = NewProject();
        Generate(dir, version: "1.0.0");

        var result = Generate(dir, version: "1.0.1");

        Assert.Equal(AiFilesStatus.Generated, result.Status);
        Assert.Contains("1.0.0 → 1.0.1", result.Reason, StringComparison.Ordinal);
        Assert.StartsWith("<!-- modbridge:inicio v1.0.1 -->", Read(dir, "AGENTS.md"), StringComparison.Ordinal);
        Assert.Contains("1.0.1", Read(dir, ".github/copilot-instructions.md"), StringComparison.Ordinal);
        Assert.StartsWith("# Referência da API do ModBridge 1.0.1", Read(dir, ".modbridge/ai/REFERENCIA-API.md"), StringComparison.Ordinal);
        Assert.Equal("1.0.1", (string?)JsonNode.Parse(Read(dir, ".modbridge/ai/versao.json"))!["modbridge"]);

        // Força (comando "Atualizar arquivos de IA") sem mudança: gera de novo, sem regravar o que é igual.
        var forced = Generate(dir, version: "1.0.1", force: true);
        Assert.Equal(AiFilesStatus.Generated, forced.Status);
        Assert.DoesNotContain("AGENTS.md", forced.Written);
    }

    [Fact]
    public void Generate_EditedPointer_IsNotOverwritten()
    {
        var dir = NewProject();
        Generate(dir, version: "1.0.0");
        const string Edited = "# Meu Gemini\n\nLeia o AGENTS.md e responda em inglês.\n";
        File.WriteAllText(Path.Combine(dir, "GEMINI.md"), Edited);
        var skillPath = Path.Combine(dir, ".claude", "skills", "novo-evento", "SKILL.md");
        File.AppendAllText(skillPath, "\nMinha nota.\n");

        var result = Generate(dir, version: "1.0.1");

        Assert.Equal(Edited, Read(dir, "GEMINI.md"));
        Assert.EndsWith("Minha nota.\n", File.ReadAllText(skillPath), StringComparison.Ordinal);
        Assert.Contains("GEMINI.md", result.Kept);
        Assert.Contains(".claude/skills/novo-evento/SKILL.md", result.Kept);
        Assert.Contains(result.Warnings, w => w.StartsWith("GEMINI.md foi editado", StringComparison.Ordinal));
        // Os não editados recebem a versão nova.
        Assert.Contains("1.0.1", Read(dir, ".grok/GROK.md"), StringComparison.Ordinal);

        // Continua protegido nas próximas gerações.
        var next = Generate(dir, version: "1.0.2");
        Assert.Equal(Edited, Read(dir, "GEMINI.md"));
        Assert.Contains("GEMINI.md", next.Kept);
    }

    [Fact]
    public void Generate_ForeignPointer_IsKept()
    {
        var dir = NewProject();
        Directory.CreateDirectory(Path.Combine(dir, ".github"));
        File.WriteAllText(Path.Combine(dir, ".github", "copilot-instructions.md"), "Minhas instruções do Copilot.\n");

        var result = Generate(dir);

        Assert.Equal("Minhas instruções do Copilot.\n", Read(dir, ".github/copilot-instructions.md"));
        Assert.Contains(".github/copilot-instructions.md", result.Kept);
    }

    [Fact]
    public void Generate_McpConfig_KeepsOtherEntries()
    {
        var dir = NewProject();
        File.WriteAllText(Path.Combine(dir, ".mcp.json"), """
            {
              "mcpServers": {
                "outro": { "command": "outro.exe", "args": ["--x"] },
                "modbridge": { "command": "antigo.exe" }
              },
              "extra": 1
            }
            """);

        Generate(dir);

        var json = JsonNode.Parse(Read(dir, ".mcp.json"))!;
        Assert.Equal("outro.exe", (string?)json["mcpServers"]!["outro"]!["command"]);
        Assert.Equal("--x", (string?)json["mcpServers"]!["outro"]!["args"]![0]);
        Assert.Equal(1, (int)json["extra"]!);
        AssertMcpEntry(Read(dir, ".mcp.json"), "mcpServers", dir, withType: true);
    }

    [Fact]
    public void Generate_InvalidMcpConfig_IsNotTouched()
    {
        var dir = NewProject();
        File.WriteAllText(Path.Combine(dir, ".mcp.json"), "{ isto não é json");

        var result = Generate(dir);

        Assert.Equal("{ isto não é json", Read(dir, ".mcp.json"));
        Assert.Contains(".mcp.json", result.Kept);
    }

    [Fact]
    public void Generate_AiFilesFalse_DoesNothing()
    {
        var dir = NewProject(manifest: m => m["aiFiles"] = false);

        var result = Generate(dir, force: true);

        Assert.Equal(AiFilesStatus.Disabled, result.Status);
        Assert.False(AiFilesGenerator.IsEnabled(dir));
        Assert.False(Exists(dir, "AGENTS.md"));
        Assert.False(Exists(dir, "CLAUDE.md"));
        Assert.False(Directory.Exists(Path.Combine(dir, ".modbridge")));
        Assert.False(Exists(dir, ".mcp.json"));
        Assert.False(Exists(dir, ".claude/settings.json"));
        Assert.False(Directory.Exists(Path.Combine(dir, ".claude")));
    }

    [Fact]
    public void Generate_AiFilesFalse_KeepsExistingClaudeSettings()
    {
        const string Mine = "{ \"model\": \"claude-opus-5-5\" }";
        var dir = NewProject(manifest: m => m["aiFiles"] = false);
        Directory.CreateDirectory(Path.Combine(dir, ".claude"));
        File.WriteAllText(Path.Combine(dir, ".claude", "settings.json"), Mine);

        var result = Generate(dir, force: true);

        Assert.Equal(AiFilesStatus.Disabled, result.Status);
        Assert.Equal(Mine, Read(dir, ".claude/settings.json"));
    }

    // ------------------------------------------------------------------ .claude/settings.json

    private static string[] Strings(JsonNode? array) => array!.AsArray().Select(n => (string?)n ?? string.Empty).ToArray();

    [Fact]
    public void Generate_ClaudeSettings_CreatedWithOnlyModBridgeMcp()
    {
        var dir = NewProject();

        var result = Generate(dir);

        Assert.Contains(".claude/settings.json", result.Written);
        var json = JsonNode.Parse(Read(dir, ".claude/settings.json"))!.AsObject();
        Assert.Equal(["enabledMcpjsonServers", "permissions"], json.Select(p => p.Key).ToArray());
        Assert.Equal(["modbridge"], Strings(json["enabledMcpjsonServers"]));
        var permissions = json["permissions"]!.AsObject();
        Assert.Equal(["allow"], permissions.Select(p => p.Key).ToArray()); // nada de deny/ask/defaultMode
        Assert.Equal(["mcp__modbridge", "mcp__modbridge__*"], Strings(permissions["allow"])); // nada de Bash nem outras ferramentas

        var state = JsonNode.Parse(Read(dir, ".modbridge/ai/versao.json"))!;
        Assert.Equal(AiFilesGenerator.FormatVersion, (int)state["formato"]!);
        Assert.Equal(
            ["enabledMcpjsonServers/modbridge", "permissions.allow/mcp__modbridge", "permissions.allow/mcp__modbridge__*"],
            Strings(state["claudeSettings"]));

        // Forçado sem mudança: o arquivo já tem tudo, não é regravado.
        var again = Generate(dir, force: true);
        Assert.DoesNotContain(".claude/settings.json", again.Written);
        Assert.DoesNotContain(".claude/settings.json", again.Kept);
    }

    [Fact]
    public void Generate_ClaudeSettings_KeepsOtherKeysAndListItems()
    {
        var dir = NewProject();
        Directory.CreateDirectory(Path.Combine(dir, ".claude"));
        File.WriteAllText(Path.Combine(dir, ".claude", "settings.json"), """
            {
              "model": "claude-opus-5-5",
              "enabledMcpjsonServers": ["memoria"],
              "permissions": {
                "allow": ["Bash(npm run lint)", "mcp__modbridge"],
                "deny": ["Read(./.env)"],
                "defaultMode": "acceptEdits"
              },
              "hooks": { "Stop": [] }
            }
            """);

        var result = Generate(dir);

        Assert.Contains(".claude/settings.json", result.Written);
        Assert.DoesNotContain(".claude/settings.json", result.Kept);
        var json = JsonNode.Parse(Read(dir, ".claude/settings.json"))!;
        Assert.Equal("claude-opus-5-5", (string?)json["model"]);
        Assert.Equal(["memoria", "modbridge"], Strings(json["enabledMcpjsonServers"]));
        Assert.Equal(["Bash(npm run lint)", "mcp__modbridge", "mcp__modbridge__*"], Strings(json["permissions"]!["allow"])); // sem duplicar
        Assert.Equal(["Read(./.env)"], Strings(json["permissions"]!["deny"]));
        Assert.Equal("acceptEdits", (string?)json["permissions"]!["defaultMode"]);
        Assert.Empty(json["hooks"]!["Stop"]!.AsArray());

        // De novo (versão nova): nada a acrescentar, nada duplicado.
        var next = Generate(dir, version: "1.0.1");
        Assert.DoesNotContain(".claude/settings.json", next.Written);
        Assert.Equal(["memoria", "modbridge"], Strings(JsonNode.Parse(Read(dir, ".claude/settings.json"))!["enabledMcpjsonServers"]));
    }

    [Fact]
    public void Generate_ClaudeSettings_UserRemovalIsRespected()
    {
        var dir = NewProject();
        Generate(dir, version: "1.0.0");
        var path = Path.Combine(dir, ".claude", "settings.json");
        var edited = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        edited["permissions"]!["allow"] = new JsonArray("Bash(git status)"); // o usuário tirou as regras do ModBridge
        File.WriteAllText(path, edited.ToJsonString());

        var result = Generate(dir, version: "1.0.1");

        var json = JsonNode.Parse(Read(dir, ".claude/settings.json"))!;
        Assert.Equal(["Bash(git status)"], Strings(json["permissions"]!["allow"]));
        Assert.Equal(["modbridge"], Strings(json["enabledMcpjsonServers"]));
        Assert.Contains(".claude/settings.json", result.Kept);
        Assert.Contains(result.Warnings, w => w.StartsWith(".claude/settings.json foi editado", StringComparison.Ordinal)
                                              && w.Contains("mcp__modbridge", StringComparison.Ordinal));

        // Continua respeitado nas próximas gerações.
        Generate(dir, version: "1.0.2");
        Assert.Equal(["Bash(git status)"], Strings(JsonNode.Parse(Read(dir, ".claude/settings.json"))!["permissions"]!["allow"]));

        // Apagado: volta inteiro.
        File.Delete(path);
        var recreated = Generate(dir, version: "1.0.2", force: true);
        Assert.Contains(".claude/settings.json", recreated.Written);
        Assert.Equal(["mcp__modbridge", "mcp__modbridge__*"], Strings(JsonNode.Parse(Read(dir, ".claude/settings.json"))!["permissions"]!["allow"]));
    }

    [Fact]
    public void Generate_ClaudeSettings_DisabledOrDeniedServerIsRespected()
    {
        const string Mine = """
            {
              "disabledMcpjsonServers": ["modbridge"],
              "permissions": { "deny": ["mcp__modbridge__*"] }
            }
            """;
        var dir = NewProject();
        Directory.CreateDirectory(Path.Combine(dir, ".claude"));
        File.WriteAllText(Path.Combine(dir, ".claude", "settings.json"), Mine);

        var result = Generate(dir);

        Assert.Equal(Mine, Read(dir, ".claude/settings.json")); // nada a acrescentar: o arquivo nem é regravado
        Assert.Contains(".claude/settings.json", result.Kept);
        Assert.Contains(result.Warnings, w => w.Contains("disabledMcpjsonServers", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, w => w.Contains("permissions.deny", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("{ isto não é json")]
    [InlineData("""{ "permissions": ["mcp__modbridge"] }""")]
    [InlineData("""{ "enabledMcpjsonServers": "modbridge" }""")]
    public void Generate_ClaudeSettings_InvalidIsNotTouched(string mine)
    {
        var dir = NewProject();
        Directory.CreateDirectory(Path.Combine(dir, ".claude"));
        File.WriteAllText(Path.Combine(dir, ".claude", "settings.json"), mine);

        var result = Generate(dir);

        Assert.Equal(mine, Read(dir, ".claude/settings.json"));
        Assert.Contains(".claude/settings.json", result.Kept);
        Assert.Contains(result.Warnings, w => w.StartsWith(".claude/settings.json: ", StringComparison.Ordinal));
    }

    [Fact]
    public void Generate_OldFormat_AddsClaudeSettings()
    {
        var dir = NewProject();
        Generate(dir);
        File.Delete(Path.Combine(dir, ".claude", "settings.json"));
        var versionPath = Path.Combine(dir, ".modbridge", "ai", "versao.json");
        var state = JsonNode.Parse(File.ReadAllText(versionPath))!.AsObject();
        state["formato"] = 1;
        state.Remove("claudeSettings");
        File.WriteAllText(versionPath, state.ToJsonString());

        var result = Generate(dir);

        Assert.Equal(AiFilesStatus.Generated, result.Status);
        Assert.Equal("formato novo", result.Reason);
        Assert.Equal(["modbridge"], Strings(JsonNode.Parse(Read(dir, ".claude/settings.json"))!["enabledMcpjsonServers"]));
    }

    [Fact]
    public void MergeClaudeSettings_KeepsCommentsWarningAndAddsEntries()
    {
        var merge = AiFileMerges.MergeClaudeSettings(
            "{\n  // meu comentário\n  \"permissions\": { \"allow\": [\"Read\"] },\n}",
            new HashSet<string>(StringComparer.Ordinal));

        Assert.Null(merge.Error);
        Assert.True(merge.LostComments);
        Assert.Empty(merge.Skipped);
        Assert.Equal(3, merge.Ensured.Count);
        var json = JsonNode.Parse(merge.Json!)!;
        Assert.Equal(["Read", "mcp__modbridge", "mcp__modbridge__*"], Strings(json["permissions"]!["allow"]));
        Assert.Equal(["modbridge"], Strings(json["enabledMcpjsonServers"]));
    }

    // ------------------------------------------------------------------ jogo

    [Fact]
    public void Generate_GameHintAndManifest()
    {
        var dir = NewProject();
        var result = Generate(dir, hint: "minecraft");
        Assert.Equal(GameGuide.Minecraft, result.Game);
        var jogo = Read(dir, ".modbridge/ai/JOGO.md");
        Assert.StartsWith("# Jogo do projeto: Minecraft", jogo, StringComparison.Ordinal);
        Assert.Contains("`player.chat`", jogo, StringComparison.Ordinal);
        Assert.Contains("MobKinds.Hostil", jogo, StringComparison.Ordinal);
        Assert.Contains("CapabilityNames.PlayerChat", jogo, StringComparison.Ordinal);

        // A dica fica gravada (sem a dica, continua Minecraft)...
        Assert.Equal(AiFilesStatus.UpToDate, Generate(dir).Status);

        // ...até o manifesto dizer outro jogo.
        var path = Path.Combine(dir, ScriptProject.ManifestFileName);
        var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json["game"] = "vrchat";
        File.WriteAllText(path, json.ToJsonString());
        var changed = Generate(dir);
        Assert.Equal("vrchat", changed.Game);
        Assert.Contains("minecraft → vrchat", changed.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("MobKinds.Hostil", Read(dir, ".modbridge/ai/JOGO.md"), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ referência da API

    [Fact]
    public void ApiReference_HasPublicApiWithDocs()
    {
        var reference = ApiReference.Generate("0.0.0-teste");

        Assert.StartsWith("# Referência da API do ModBridge 0.0.0-teste", reference, StringComparison.Ordinal);
        Assert.Contains("CompanionApi.BreakBlockAsync", reference, StringComparison.Ordinal);
        Assert.Contains("ReflexBrain", reference, StringComparison.Ordinal);
        Assert.Contains("ScriptContext.Session", reference, StringComparison.Ordinal);
        Assert.Contains("MemoryStore", reference, StringComparison.Ordinal);
        Assert.Contains("AiRequest", reference, StringComparison.Ordinal);
        Assert.Contains("public Task<CommandReply> BreakBlockAsync(", reference, StringComparison.Ordinal);
        Assert.Contains("VoxelWorker", reference, StringComparison.Ordinal); // ModBridge.Voxels entra na referência (1.8)
        Assert.Contains("`EntityState`", reference, StringComparison.Ordinal); // apêndice do protocolo
        // Os XML docs vieram embutidos (o texto da documentação está lá, não só as assinaturas).
        Assert.DoesNotContain("Sem o XML doc de", reference, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ regras de mesclagem

    [Fact]
    public void MergeMarked_StartWithoutEnd_IsRefused()
    {
        var merged = AiFileMerges.MergeMarked("<!-- modbridge:inicio v1 -->\nmeu texto", AiFileMerges.Block("2", "novo"), "## Suas instruções\n");
        Assert.Null(merged);
    }

    [Fact]
    public void MergeMarked_KeepsCrLfAndTextAround()
    {
        var existing = "Antes\r\n<!-- modbridge:inicio v1 -->\r\nvelho\r\n<!-- modbridge:fim -->\r\nDepois\r\n";
        var merged = AiFileMerges.MergeMarked(existing, AiFileMerges.Block("2", "novo"), "## Suas instruções\n");
        Assert.Equal("Antes\r\n<!-- modbridge:inicio v2 -->\r\nnovo\r\n<!-- modbridge:fim -->\r\nDepois\r\n", merged);
    }
}
