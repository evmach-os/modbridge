using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModBridge.Scripting;

namespace ModBridge.AiFiles;

/// <summary>
/// Gera e atualiza os arquivos de IA de um projeto (proposta ARQUIVOS-IA §2/§3):
/// <list type="bullet">
/// <item><description><c>AGENTS.md</c> (fonte única) e <c>CLAUDE.md</c>: bloco gerado entre marcadores + a seção "Suas instruções", nunca tocada;</description></item>
/// <item><description>ponteiros (Copilot, Cursor, Grok, Gemini) e as skills do Claude: protegidos por hash (editados = não sobrescritos, vira aviso);</description></item>
/// <item><description>configs MCP (<c>.mcp.json</c>, <c>.vscode/mcp.json</c>, <c>.cursor/mcp.json</c>): só a entrada <c>modbridge</c> muda;</description></item>
/// <item><description><c>.claude/settings.json</c>: só acrescenta <c>"modbridge"</c> em <c>enabledMcpjsonServers</c> e as regras do
/// servidor em <c>permissions.allow</c> (o resto do arquivo fica; o que o usuário tirou ou negou não volta, vira aviso);</description></item>
/// <item><description><c>.modbridge/ai/</c>: GUIA, REFERENCIA-API (reflexão), JOGO, receitas e <c>versao.json</c> — sempre recriados.</description></item>
/// </list>
/// Regera quando muda a versão do ModBridge, o jogo, o caminho do exe, a pasta do projeto ou o vínculo com um nativo
/// (ou com <see cref="AiFilesRequest.Force"/>). Manifesto com <c>"aiFiles": false</c>: não toca em nada.
/// </summary>
public static partial class AiFilesGenerator
{
    /// <summary>Versão do formato do <c>versao.json</c> (2: <c>.claude/settings.json</c> e <c>"claudeSettings"</c>; os projetos
    /// gerados no formato 1 são regerados uma vez, "formato novo").</summary>
    public const int FormatVersion = 2;

    /// <summary>Pasta dos arquivos gerados (relativa ao projeto).</summary>
    public const string AiFolder = ".modbridge/ai";

    /// <summary><c>.modbridge/ai/versao.json</c> (estado da última geração).</summary>
    public const string VersionFile = AiFolder + "/versao.json";

    /// <summary>Chave do manifesto que desliga os arquivos de IA (<c>"aiFiles": false</c>).</summary>
    public const string ManifestEnabledKey = "aiFiles";

    /// <summary>Chave do manifesto com o jogo do projeto (<c>"game": "minecraft"</c>).</summary>
    public const string ManifestGameKey = "game";

    /// <summary>Ponteiros para o <c>AGENTS.md</c> (caminho no projeto → modelo em <c>Modelos/</c>).</summary>
    public static IReadOnlyList<(string Path, string Template)> Pointers { get; } =
    [
        (".github/copilot-instructions.md", "ponteiros/copilot-instructions.md"),
        (".cursor/rules/modbridge.mdc", "ponteiros/cursor-modbridge.mdc"),
        (".grok/rules/modbridge.md", "ponteiros/grok-regra.md"),
        (".grok/GROK.md", "ponteiros/GROK.md"),
        ("GEMINI.md", "ponteiros/GEMINI.md"),
    ];

    /// <summary>Configs MCP (caminho → chave dos servidores, com <c>"type": "stdio"</c>?).</summary>
    public static IReadOnlyList<(string Path, string ServersKey, bool WithType)> McpConfigs { get; } =
    [
        (".mcp.json", "mcpServers", true),
        (".vscode/mcp.json", "servers", true),
        (".cursor/mcp.json", "mcpServers", false),
    ];

    /// <summary>
    /// Configurações do Claude Code no projeto: o ModBridge só acrescenta o servidor <c>modbridge</c> aprovado e as
    /// ferramentas dele liberadas (ver <see cref="ClaudeSettingsEntries"/>).
    /// </summary>
    public const string ClaudeSettingsFile = ".claude/settings.json";

    /// <summary>
    /// As entradas que o ModBridge garante no <see cref="ClaudeSettingsFile"/>: (<c>enabledMcpjsonServers</c>,
    /// <c>modbridge</c>), (<c>permissions.allow</c>, <c>mcp__modbridge</c>) e (<c>permissions.allow</c>,
    /// <c>mcp__modbridge__*</c>).
    /// </summary>
    public static IReadOnlyList<(string List, string Value)> ClaudeSettingsEntries => AiFileMerges.ClaudeSettingsEntries;

    private static readonly object s_gate = new();

    private static readonly JsonDocumentOptions s_jsonRead = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions s_jsonWrite = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly UTF8Encoding s_utf8 = new(false);

    /// <summary>Versão do ModBridge deste assembly (ex.: <c>0.3.6</c>).</summary>
    public static string CurrentVersion { get; } = typeof(AiFilesGenerator).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>O projeto quer os arquivos de IA? (<c>"aiFiles": false</c> no manifesto desliga; sem a chave = sim.)</summary>
    public static bool IsEnabled(string projectDirectory) => ReadManifest(projectDirectory).Enabled;

    /// <summary>Cria/atualiza os arquivos de IA do projeto. Erros de um arquivo viram aviso; os outros continuam.</summary>
    public static AiFilesResult Generate(AiFilesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ProjectDirectory);
        lock (s_gate)
        {
            return GenerateCore(request);
        }
    }

    private static AiFilesResult GenerateCore(AiFilesRequest request)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.ProjectDirectory));
        var version = string.IsNullOrWhiteSpace(request.Version) ? CurrentVersion : request.Version.Trim();
        var manifest = ReadManifest(root);
        var warnings = new List<string>();
        if (manifest.Error is not null)
        {
            warnings.Add(manifest.Error);
        }

        var previous = ReadState(root);
        var (game, origin) = ResolveGame(request, manifest, previous, warnings);
        var gameName = GameGuide.DisplayName(game);
        if (!manifest.Enabled)
        {
            return new AiFilesResult(AiFilesStatus.Disabled, game, gameName, string.Empty, [], [], warnings);
        }

        var exe = string.IsNullOrWhiteSpace(request.ExePath) ? null : Path.GetFullPath(request.ExePath.Trim().Trim('"'));
        var state = new AiFilesState(
            FormatVersion,
            version,
            game,
            origin,
            Blank(request.NativeRef),
            Blank(request.NativeOrigin),
            exe,
            AiFileMerges.PathHash(root),
            (request.Now ?? DateTimeOffset.UtcNow).ToUniversalTime(),
            new SortedDictionary<string, string>(StringComparer.Ordinal),
            new SortedSet<string>(StringComparer.Ordinal));

        var reason = ChangeReason(previous, state, root);
        if (reason is null && !request.Force)
        {
            return new AiFilesResult(AiFilesStatus.UpToDate, game, gameName, string.Empty, [], [], warnings);
        }

        reason ??= "atualização pedida";
        var writer = new ProjectWriter(root, previous?.Files ?? new SortedDictionary<string, string>(StringComparer.Ordinal), state.Files, warnings);
        var values = Placeholders(request, version, game, gameName, origin);

        // 1. .modbridge/ai/** (sempre recriados)
        writer.Generated(AiFolder + "/GUIA.md", Fill(AiResources.Template("ai/GUIA.md") ?? MissingGuide, values));
        writer.Generated(AiFolder + "/REFERENCIA-API.md", ApiReference.Generate(version));
        writer.Generated(AiFolder + "/JOGO.md", GameGuide.Build(game, version, OriginText(origin)));
        var recipes = new List<(AiRecipe Recipe, string Body)>();
        foreach (var recipe in AiRecipes.All)
        {
            var body = AiResources.Template("receitas/" + recipe.Id + ".md");
            if (body is null)
            {
                warnings.Add($"Receita \"{recipe.Id}\" não encontrada nesta versão do ModBridge (pulada).");
                continue;
            }

            body = Fill(body, values);
            recipes.Add((recipe, body));
            writer.Generated(AiFolder + "/receitas/" + recipe.Id + ".md", RecipeHeader(recipe, version) + body.TrimStart('\n'));
        }

        writer.RemoveStale(AiFolder + "/receitas", recipes.Select(r => r.Recipe.Id + ".md"));

        // 2. AGENTS.md / CLAUDE.md (bloco entre marcadores; "Suas instruções" intacta)
        var userSection = AiResources.RequiredTemplate("SUAS-INSTRUCOES.md");
        writer.Marked("AGENTS.md", AiFileMerges.Block(version, Fill(AiResources.RequiredTemplate("AGENTS.md"), values)), userSection);
        writer.Marked("CLAUDE.md", AiFileMerges.Block(version, Fill(AiResources.RequiredTemplate("CLAUDE.md"), values)), userSection);

        // 3. Ponteiros e skills (protegidos por hash)
        foreach (var (path, template) in Pointers)
        {
            writer.Pointer(path, Fill(AiResources.RequiredTemplate(template), values));
        }

        foreach (var (recipe, body) in recipes)
        {
            var folder = ".claude/skills/" + recipe.Id;
            writer.Pointer(folder + "/SKILL.md", SkillText(recipe, version, AiFileMerges.RebaseLinks(body, AiFolder + "/receitas", folder)));
        }

        // 4. Configs MCP (só a entrada "modbridge")
        if (exe is null)
        {
            warnings.Add("Caminho do ModBridge desconhecido: as configs MCP (.mcp.json, .vscode/mcp.json, .cursor/mcp.json) não foram atualizadas.");
        }
        else
        {
            foreach (var (path, key, withType) in McpConfigs)
            {
                writer.McpConfig(path, key, McpEntry(exe, root, withType));
            }
        }

        // 4b. .claude/settings.json (só acrescenta: servidor "modbridge" aprovado e as ferramentas dele liberadas)
        writer.ClaudeSettings(ClaudeSettingsFile, previous?.ClaudeSettings ?? new SortedSet<string>(StringComparer.Ordinal), state.ClaudeSettings);

        // 5. versao.json (por último: só fica "em dia" se chegou até aqui)
        writer.Generated(VersionFile, StateJson(state), track: false);

        return new AiFilesResult(AiFilesStatus.Generated, game, gameName, reason, writer.Written, writer.Kept, warnings);
    }

    // ------------------------------------------------------------------ jogo

    private static (string Game, string Origin) ResolveGame(
        AiFilesRequest request,
        ManifestInfo manifest,
        AiFilesState? previous,
        List<string> warnings)
    {
        if (manifest.Game is not null)
        {
            var fromManifest = GameGuide.Normalize(manifest.Game);
            if (fromManifest is not null)
            {
                return (fromManifest, "manifesto");
            }

            warnings.Add($"Jogo desconhecido em \"{ManifestGameKey}\" no manifesto: \"{manifest.Game}\" (conhecidos: {string.Join(", ", GameGuide.KnownGames.Append(GameGuide.Generic))}).");
        }

        if (GameGuide.Normalize(request.GameHint) is { } hint && hint != GameGuide.Generic)
        {
            return (hint, "exemplo");
        }

        if (previous is { Origin: "exemplo" } && GameGuide.Normalize(previous.Game) is { } sticky)
        {
            return (sticky, "exemplo");
        }

        var source = string.IsNullOrWhiteSpace(request.SourceDirectory) ? request.ProjectDirectory : request.SourceDirectory;
        if (GameGuide.DetectFromCode(source) is { } detected)
        {
            return (detected, "codigo");
        }

        return (GameGuide.Generic, "padrao");
    }

    private static string OriginText(string origin) => origin switch
    {
        "manifesto" => $"a chave \"{ManifestGameKey}\" do manifesto",
        "exemplo" => "o exemplo de onde o projeto foi copiado",
        "codigo" => "o código do projeto",
        _ => "nenhum jogo específico encontrado no código (padrão)",
    };

    // ------------------------------------------------------------------ quando regerar

    private static string? ChangeReason(AiFilesState? previous, AiFilesState current, string root)
    {
        if (previous is null)
        {
            return "primeira vez";
        }

        if (previous.Format != current.Format)
        {
            return "formato novo";
        }

        if (!string.Equals(previous.Version, current.Version, StringComparison.Ordinal))
        {
            return $"ModBridge {previous.Version} → {current.Version}";
        }

        if (!string.Equals(previous.Game, current.Game, StringComparison.Ordinal))
        {
            return $"jogo {previous.Game} → {current.Game}";
        }

        if (!string.Equals(previous.Exe, current.Exe, StringComparison.OrdinalIgnoreCase))
        {
            return "caminho do ModBridge mudou";
        }

        if (!string.Equals(previous.Folder, current.Folder, StringComparison.Ordinal))
        {
            return "o projeto mudou de pasta";
        }

        if (!string.Equals(previous.NativeRef, current.NativeRef, StringComparison.Ordinal)
            || !string.Equals(previous.NativeOrigin, current.NativeOrigin, StringComparison.Ordinal))
        {
            return "vínculo com o nativo mudou";
        }

        foreach (var required in new[] { AiFolder + "/GUIA.md", AiFolder + "/REFERENCIA-API.md", AiFolder + "/JOGO.md" })
        {
            if (!File.Exists(ToFull(root, required)))
            {
                return "arquivos gerados faltando";
            }
        }

        foreach (var marked in new[] { "AGENTS.md", "CLAUDE.md" })
        {
            var path = ToFull(root, marked);
            if (!File.Exists(path) || !AiFileMerges.HasBlock(TryRead(path)))
            {
                return marked + " sem o bloco do ModBridge";
            }
        }

        return null;
    }

    // ------------------------------------------------------------------ textos

    private const string MissingGuide = "# Guia do ModBridge {{versao}}\n\n(O guia não veio nesta versão do ModBridge. Use a REFERENCIA-API.md e o JOGO.md.)\n";

    private static Dictionary<string, string> Placeholders(AiFilesRequest request, string version, string game, string gameName, string origin)
    {
        var name = string.IsNullOrWhiteSpace(request.ProjectName) ? Path.GetFileName(request.ProjectDirectory) : request.ProjectName.Trim();
        var description = string.IsNullOrWhiteSpace(request.ProjectDescription) ? "(sem descrição no manifesto)" : OneLine(request.ProjectDescription);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["versao"] = version,
            ["projeto"] = OneLine(name),
            ["descricao"] = description,
            ["jogo"] = gameName,
            ["jogoId"] = game,
            ["jogoOrigem"] = OriginText(origin),
            ["situacao"] = Situation(request),
            ["linguagem"] = ProjectLanguages.DisplayName(LanguageOf(request)),
            ["scripts"] = ScriptRules(LanguageOf(request)),
            ["pastas"] = FoldersList(),
            ["receitas"] = RecipesList(),
            ["skills"] = string.Join(", ", AiRecipes.All.Select(r => "`/" + r.Id + "`")),
        };
    }

    private static string LanguageOf(AiFilesRequest request)
    {
        try
        {
            return ScriptProject.Load(request.ProjectDirectory).Language;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return ProjectLanguages.CSharp;
        }
    }

    /// <summary>O que muda em Lua e TypeScript (a documentação restante descreve a mesma API em C#).</summary>
    private static string ScriptRules(string language)
    {
        if (language == ProjectLanguages.CSharp)
        {
            return string.Empty;
        }

        var lua = language == ProjectLanguages.Lua;
        return $"""

            ## Este projeto é em {ProjectLanguages.DisplayName(language)}

            A documentação daqui para baixo mostra a API em C#. Em {ProjectLanguages.DisplayName(language)} ela é a mesma, com estas diferenças:

            - A API exata está em `.modbridge/types/{(lua ? "modbridge.lua" : "modbridge.d.ts")}`: procure ali antes de usar um nome.
            - Nomes em camelCase e sem `Async` no fim: `ctx.Session.Player.GetPlayersAsync()` vira `{(lua ? "ctx.session.player.getPlayers()" : "await ctx.session.player.getPlayers()")}`.
            - Cada arquivo {(lua ? "devolve (`return`)" : "exporta (`export default`)")} um componente: `component(...)` com os campos `onStart`/`onTick`/`onStop`, `event`, `action`,
              `brain`, `reflex` ou `onConnected`; ou os atalhos `event(tipo, função)` e `action(nome, função)`. Não há atributos nem classes.
            - Toda função recebe `ctx` primeiro. Duração é em milissegundos; opções são um objeto; o cancelamento é automático.
            - Código comum fica em `Compartilhado/` e entra com `{(lua ? "require(\"Compartilhado.nome\")" : "import { x } from \"../Compartilhado/nome\"")}`.
            - Só existe a API do ModBridge: nada de arquivos, rede, processos{(lua ? ", `io`, `os` ou LuaRocks" : ", npm, Node, DOM ou `fetch`")}. Um projeto usa uma linguagem só.

            """;
    }

    private static string Situation(AiFilesRequest request)
    {
        var nativeRef = Blank(request.NativeRef);
        if (nativeRef is not null)
        {
            var title = string.IsNullOrWhiteSpace(request.NativeTitle) ? nativeRef : request.NativeTitle.Trim();
            return $"**Este projeto USA o nativo \"{title}\"** (`\"nativeRef\": \"{nativeRef}\"` no manifesto): o código é do nativo e fica "
                   + "na pasta do ModBridge (só leitura; ele se atualiza junto com o ModBridge). Esta pasta guarda o manifesto, as opções "
                   + "(`optionValues`) e estes arquivos. Sem tornar o projeto do usuário, só dá para ajustar as opções (painel Opções do "
                   + "Studio ou `optionValues` no manifesto). Para mudar o código, peça ao usuário para usar **\"Tornar este projeto seu\"** "
                   + "no Studio: o código é copiado para cá e o projeto passa a ser editável (e deixa de atualizar sozinho).";
        }

        var origin = Blank(request.NativeOrigin);
        return origin is not null
            ? $"Este projeto veio do nativo `{origin}` (\"tornado seu\", `\"nativeOrigin\"` no manifesto): o código está nesta pasta e é do "
              + "usuário; ele não se atualiza mais sozinho com o ModBridge."
            : "O código deste projeto está nesta pasta e é do usuário.";
    }

    private static string FoldersList()
    {
        var sb = new StringBuilder();
        foreach (var folder in ScriptProject.StandardFolders)
        {
            sb.Append("- `").Append(folder.RelativePath).Append("/` — **").Append(folder.DisplayName).Append("**: ")
                .Append(folder.Description).Append('\n');
        }

        return sb.ToString().TrimEnd('\n');
    }

    private static string RecipesList()
    {
        var sb = new StringBuilder();
        foreach (var recipe in AiRecipes.All)
        {
            sb.Append("- `.modbridge/ai/receitas/").Append(recipe.Id).Append(".md` — **").Append(recipe.Title).Append("**: ")
                .Append(recipe.Description).Append('\n');
        }

        return sb.ToString().TrimEnd('\n');
    }

    private static string RecipeHeader(AiRecipe recipe, string version) =>
        $"<!-- Receita \"{recipe.Id}\" do ModBridge {version}. Gerada pelo ModBridge Studio: não edite (é recriada quando o ModBridge atualiza). -->\n\n";

    private static string SkillText(AiRecipe recipe, string version, string body) =>
        "---\n"
        + "name: " + recipe.Id + "\n"
        + "description: " + YamlScalar(recipe.Description + " (Receita do ModBridge " + version + ".)") + "\n"
        + "---\n\n"
        + "<!-- Skill gerada pelo ModBridge Studio a partir de .modbridge/ai/receitas/" + recipe.Id + ".md. Se você editar este arquivo, "
        + "o ModBridge não o sobrescreve mais (apague-o para receber a versão nova). -->\n\n"
        + body.TrimStart('\n');

    private static string YamlScalar(string text) => "\"" + OneLine(text).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static JsonObject McpEntry(string exe, string root, bool withType)
    {
        var entry = new JsonObject();
        if (withType)
        {
            entry["type"] = "stdio";
        }

        entry["command"] = exe;
        entry["args"] = new JsonArray("mcp", "--project", root);
        return entry;
    }

    private static string Fill(string template, IReadOnlyDictionary<string, string> values) =>
        PlaceholderRegex().Replace(template, m => values.TryGetValue(m.Groups[1].Value, out var value) ? value : m.Value);

    [GeneratedRegex(@"\{\{(\w+)\}\}")]
    private static partial Regex PlaceholderRegex();

    private static string OneLine(string text) => string.Join(" ", text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // ------------------------------------------------------------------ manifesto e versao.json

    private sealed record ManifestInfo(bool Enabled, string? Game, string? Error);

    private static ManifestInfo ReadManifest(string root)
    {
        var path = Path.Combine(root, ScriptProject.ManifestFileName);
        var text = TryRead(path);
        if (text is null)
        {
            return new ManifestInfo(true, null, null);
        }

        try
        {
            using var document = JsonDocument.Parse(text, s_jsonRead);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new ManifestInfo(true, null, null);
            }

            var enabled = true;
            string? game = null;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, ManifestEnabledKey, StringComparison.OrdinalIgnoreCase))
                {
                    enabled = property.Value.ValueKind != JsonValueKind.False;
                }
                else if (string.Equals(property.Name, ManifestGameKey, StringComparison.OrdinalIgnoreCase)
                         && property.Value.ValueKind == JsonValueKind.String)
                {
                    game = Blank(property.Value.GetString());
                }
            }

            return new ManifestInfo(enabled, game, null);
        }
        catch (JsonException)
        {
            // Manifesto inválido: o Studio já avisa; aqui só não dá para ler "aiFiles"/"game".
            return new ManifestInfo(true, null, $"O {ScriptProject.ManifestFileName} não é um JSON válido: \"{ManifestEnabledKey}\" e \"{ManifestGameKey}\" não foram lidos.");
        }
    }

    /// <summary>Estado da última geração (<c>versao.json</c>).</summary>
    /// <param name="Format">Versão do formato do arquivo.</param>
    /// <param name="Version">Versão do ModBridge que gerou.</param>
    /// <param name="Game">Jogo do projeto.</param>
    /// <param name="Origin">De onde veio o projeto (novo, exemplo, nativo...).</param>
    /// <param name="NativeRef">Nativo vinculado, se houver.</param>
    /// <param name="NativeOrigin">Nativo de origem de um projeto "tornado seu".</param>
    /// <param name="Exe">Caminho do ModBridge usado nas configs MCP.</param>
    /// <param name="Folder">Pasta do projeto na geração.</param>
    /// <param name="GeneratedAt">Quando foi gerado.</param>
    /// <param name="Files">Arquivo → hash do que o ModBridge gravou (<c>"arquivos"</c>).</param>
    /// <param name="ClaudeSettings">Entradas (<c>lista/valor</c>) que o ModBridge garantiu no <c>.claude/settings.json</c>
    /// (<c>"claudeSettings"</c>): a que sumir depois disso foi tirada pelo usuário e não volta.</param>
    private sealed record AiFilesState(
        int Format,
        string Version,
        string Game,
        string Origin,
        string? NativeRef,
        string? NativeOrigin,
        string? Exe,
        string Folder,
        DateTimeOffset GeneratedAt,
        SortedDictionary<string, string> Files,
        SortedSet<string> ClaudeSettings);

    private static AiFilesState? ReadState(string root)
    {
        var text = TryRead(ToFull(root, VersionFile));
        if (text is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text, s_jsonRead);
            var e = document.RootElement;
            if (e.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (e.TryGetProperty("arquivos", out var list) && list.ValueKind == JsonValueKind.Object)
            {
                foreach (var file in list.EnumerateObject())
                {
                    if (file.Value.ValueKind == JsonValueKind.String && file.Value.GetString() is { Length: > 0 } hash)
                    {
                        files[file.Name] = hash;
                    }
                }
            }

            var claude = new SortedSet<string>(StringComparer.Ordinal);
            if (e.TryGetProperty("claudeSettings", out var entries) && entries.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in entries.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } id)
                    {
                        claude.Add(id);
                    }
                }
            }

            return new AiFilesState(
                e.TryGetProperty("formato", out var f) && f.TryGetInt32(out var format) ? format : 0,
                Str(e, "modbridge") ?? string.Empty,
                Str(e, "jogo") ?? string.Empty,
                Str(e, "jogoOrigem") ?? string.Empty,
                Str(e, "nativo"),
                Str(e, "nativoOrigem"),
                Str(e, "exe"),
                Str(e, "pasta") ?? string.Empty,
                e.TryGetProperty("geradoEm", out var at) && at.TryGetDateTimeOffset(out var generatedAt) ? generatedAt : DateTimeOffset.MinValue,
                files,
                claude);
        }
        catch (JsonException)
        {
            return null;
        }

        static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? Blank(value.GetString()) : null;
    }

    private static string StateJson(AiFilesState state)
    {
        var files = new JsonObject();
        foreach (var (path, hash) in state.Files)
        {
            files[path] = hash;
        }

        var claude = new JsonArray();
        foreach (var id in state.ClaudeSettings)
        {
            claude.Add((JsonNode?)JsonValue.Create(id));
        }

        var json = new JsonObject
        {
            ["formato"] = state.Format,
            ["modbridge"] = state.Version,
            ["jogo"] = state.Game,
            ["jogoOrigem"] = state.Origin,
            ["nativo"] = state.NativeRef,
            ["nativoOrigem"] = state.NativeOrigin,
            ["exe"] = state.Exe,
            ["pasta"] = state.Folder,
            ["geradoEm"] = state.GeneratedAt.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
            ["arquivos"] = files,
            ["claudeSettings"] = claude,
        };
        return json.ToJsonString(s_jsonWrite).ReplaceLineEndings("\n") + "\n";
    }

    // ------------------------------------------------------------------ arquivos

    private static string ToFull(string root, string relative) =>
        Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    private static string? TryRead(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Grava no projeto aplicando as regras de cada tipo de arquivo e anota o que fez.</summary>
    private sealed class ProjectWriter(
        string root,
        IReadOnlyDictionary<string, string> previousHashes,
        SortedDictionary<string, string> hashes,
        List<string> warnings)
    {
        public List<string> Written { get; } = [];

        public List<string> Kept { get; } = [];

        /// <summary>Arquivo 100% gerado: grava se o conteúdo mudou.</summary>
        public void Generated(string relative, string content, bool track = true)
        {
            WriteIfChanged(relative, content);
            if (track)
            {
                hashes[relative] = AiFileMerges.Hash(content);
            }
        }

        /// <summary>Arquivo com bloco entre marcadores (<c>AGENTS.md</c>, <c>CLAUDE.md</c>).</summary>
        public void Marked(string relative, string block, string defaultUserSection)
        {
            var existing = TryRead(ToFull(root, relative));
            var merged = AiFileMerges.MergeMarked(existing, block, defaultUserSection);
            if (merged is null)
            {
                warnings.Add($"{relative}: tem \"{AiFileMerges.MarkerStartPrefix} ...\" sem \"{AiFileMerges.MarkerEnd}\". Não foi alterado: "
                              + "conserte os marcadores (ou apague-os) e use \"Atualizar arquivos de IA\".");
                Kept.Add(relative);
                return;
            }

            WriteIfChanged(relative, merged);
            hashes[relative] = AiFileMerges.Hash(block);
        }

        /// <summary>Ponteiro/skill: só sobrescreve o que o ModBridge gravou e o usuário não mexeu (hash igual ao anotado).</summary>
        public void Pointer(string relative, string content)
        {
            var newHash = AiFileMerges.Hash(content);
            var existing = TryRead(ToFull(root, relative));
            if (existing is null || AiFileMerges.Hash(existing) == newHash)
            {
                if (existing is null)
                {
                    WriteIfChanged(relative, content);
                }

                hashes[relative] = newHash;
                return;
            }

            if (previousHashes.TryGetValue(relative, out var recorded))
            {
                if (AiFileMerges.Hash(existing) == recorded)
                {
                    WriteIfChanged(relative, content);
                    hashes[relative] = newHash;
                    return;
                }

                hashes[relative] = recorded; // continua "editado" nas próximas vezes
                warnings.Add($"{relative} foi editado: não foi sobrescrito. Para receber a versão nova, apague-o e use \"Atualizar arquivos de IA\".");
            }
            else
            {
                warnings.Add($"{relative} já existia (não foi criado pelo ModBridge): não foi alterado. Para usar o do ModBridge, apague-o e use \"Atualizar arquivos de IA\" (ou aponte nele para o AGENTS.md).");
            }

            Kept.Add(relative);
        }

        /// <summary>Config MCP: só a entrada <c>modbridge</c>.</summary>
        public void McpConfig(string relative, string serversKey, JsonObject entry)
        {
            var existing = TryRead(ToFull(root, relative));
            var merged = AiFileMerges.MergeMcpConfig(existing, serversKey, entry, out var warning);
            if (merged is null)
            {
                if (warning is not null)
                {
                    warnings.Add($"{relative}: {warning}. A entrada \"modbridge\" não foi atualizada.");
                    Kept.Add(relative);
                }

                return;
            }

            if (warning is not null)
            {
                warnings.Add($"{relative}: {warning}.");
            }

            WriteIfChanged(relative, merged);
        }

        /// <summary>
        /// <c>.claude/settings.json</c>: acrescenta as entradas do ModBridge sem tirar nem duplicar nada. O que o usuário
        /// tirou (estava em <paramref name="previouslyEnsured"/>) ou bloqueou (<c>disabledMcpjsonServers</c>,
        /// <c>permissions.deny</c>/<c>ask</c>) não volta: vira aviso e o arquivo entra em <see cref="Kept"/>.
        /// </summary>
        public void ClaudeSettings(string relative, IReadOnlySet<string> previouslyEnsured, ISet<string> ensured)
        {
            var merge = AiFileMerges.MergeClaudeSettings(TryRead(ToFull(root, relative)), previouslyEnsured);
            if (merge.Error is not null)
            {
                warnings.Add($"{relative}: {merge.Error}. As entradas do ModBridge (\"enabledMcpjsonServers\" e \"permissions.allow\") não foram atualizadas.");
                Kept.Add(relative);
                ensured.UnionWith(previouslyEnsured); // continua respeitando o que o usuário tirou
                return;
            }

            if (merge.Json is not null && !WriteIfChanged(relative, merge.Json))
            {
                // Não gravou (o aviso já foi dado): não anota como garantido o que não chegou ao arquivo.
                ensured.UnionWith(previouslyEnsured);
                return;
            }

            if (merge.LostComments)
            {
                warnings.Add($"{relative}: os comentários do arquivo foram perdidos ao acrescentar as entradas do ModBridge (o Claude Code não aceita comentários nesse arquivo).");
            }

            ensured.UnionWith(merge.Ensured);
            if (merge.Skipped.Count > 0)
            {
                warnings.Add($"{relative} foi editado: {string.Join("; ", merge.Skipped)}. O ModBridge respeita a sua escolha; "
                              + "para liberar o MCP do ModBridge no Claude Code, recoloque à mão (ou apague o arquivo e use \"Atualizar arquivos de IA\").");
                Kept.Add(relative);
            }
        }

        /// <summary>Apaga os <c>.md</c> de uma pasta 100% gerada que não fazem mais parte da versão atual.</summary>
        public void RemoveStale(string folder, IEnumerable<string> keep)
        {
            var dir = ToFull(root, folder);
            if (!Directory.Exists(dir))
            {
                return;
            }

            var keepSet = new HashSet<string>(keep, StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var file in Directory.GetFiles(dir, "*.md"))
                {
                    if (!keepSet.Contains(Path.GetFileName(file)))
                    {
                        File.Delete(file);
                        Written.Add(folder + "/" + Path.GetFileName(file) + " (removido)");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{folder}: não foi possível limpar receitas antigas ({ex.Message}).");
            }
        }

        private bool WriteIfChanged(string relative, string content)
        {
            if (_failures >= MaxFailures)
            {
                return false; // pasta sem permissão de escrita (ou disco cheio): não insiste arquivo por arquivo
            }

            var path = ToFull(root, relative);
            try
            {
                if (TryRead(path) is { } current && string.Equals(current, content, StringComparison.Ordinal))
                {
                    return false;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content, s_utf8);
                Written.Add(relative);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{relative}: não foi possível gravar ({ex.Message}).");
                if (++_failures == MaxFailures)
                {
                    warnings.Add("Vários arquivos de IA não puderam ser gravados (a pasta do projeto aceita gravação?): os outros foram pulados.");
                }

                return false;
            }
        }

        private const int MaxFailures = 3;

        private int _failures;
    }
}
