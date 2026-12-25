using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModBridge.Scripting;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>
/// "Abrir com IA" (proposta ARQUIVOS-IA §6): acha as ferramentas de IA instaladas (no PATH do processo, no PATH do usuário e
/// da máquina lidos do registro — pega instalações feitas com o Studio aberto — e nas pastas de instalação conhecidas) e
/// abre a escolhida na pasta do projeto. CLIs (<c>claude</c>, <c>codex</c>, <c>gemini</c>, <c>grok</c>) abrem num terminal
/// (Windows Terminal se houver, senão <c>cmd</c>) por um pequeno <c>.cmd</c> temporário; editores (<c>code</c>,
/// <c>cursor</c>) abrem com a pasta. O pedido inicial vai como argumento só nas CLIs que aceitam com certeza
/// (<c>claude "pedido"</c>, <c>codex "pedido"</c>, <c>gemini -i "pedido"</c>); nas outras o front-end copia o pedido para a
/// área de transferência e avisa. Sempre com a pasta do projeto como diretório de trabalho (<c>wt -d</c>,
/// <c>WorkingDirectory</c> e <c>cd /d</c> no <c>.cmd</c>): é dela que o Claude Code lê o <c>CLAUDE.md</c>, o <c>.mcp.json</c>
/// e o <c>.claude/settings.json</c>.
/// <para>
/// Abrir sozinho ao abrir um projeto: <c>"aiTools": { "autoOpen": "claude" }</c> no manifesto (ou <c>"none"</c>) ou, sem
/// isso, a preferência global (<c>AutoOpenAiTool</c> do <c>studio.json</c>). Esta instância lembra o que já abriu em cada
/// projeto nesta sessão do Studio (<see cref="TryMarkOpened"/>): na reabertura o front-end pergunta antes.
/// </para>
/// </summary>
internal sealed class AiToolsService
{
    /// <summary>Como a ferramenta recebe o pedido inicial.</summary>
    private enum PromptMode
    {
        /// <summary>Não recebe (o front-end copia o pedido).</summary>
        None,

        /// <summary><c>ferramenta "pedido"</c> (sessão interativa que já começa com o pedido).</summary>
        Positional,

        /// <summary><c>ferramenta -i "pedido"</c> (Gemini CLI: executa o pedido e continua interativo).</summary>
        InteractiveFlag,
    }

    private sealed record ToolSpec(
        string Id,
        string Name,
        string Kind,
        string Command,
        PromptMode Prompt,
        string InstallUrl,
        string Description,
        Func<IEnumerable<string>> ExtraDirectories);

    /// <summary>Tamanho máximo do pedido passado na linha de comando (o resto vai pela área de transferência).</summary>
    private const int MaxPromptLength = 2000;

    private static readonly ToolSpec[] s_tools =
    [
        new("claude", "Claude Code", "cli", "claude", PromptMode.Positional,
            "https://code.claude.com/docs/en/setup",
            "Agente da Anthropic no terminal. Lê o CLAUDE.md (que importa o AGENTS.md), as skills em .claude/skills e o MCP em .mcp.json.",
            () => [Home(".local", "bin"), AppData("npm")]),
        new("code", "VS Code + GitHub Copilot", "editor", "code", PromptMode.None,
            "https://code.visualstudio.com/docs/copilot/setup",
            "Editor com o Copilot. Lê .github/copilot-instructions.md e o AGENTS.md; o MCP fica em .vscode/mcp.json.",
            () => [LocalAppData("Programs", "Microsoft VS Code", "bin"), ProgramFiles("Microsoft VS Code", "bin")]),
        new("cursor", "Cursor", "editor", "cursor", PromptMode.None,
            "https://cursor.com/downloads",
            "Editor com IA. Lê .cursor/rules/modbridge.mdc e o AGENTS.md; o MCP fica em .cursor/mcp.json.",
            () => [LocalAppData("Programs", "cursor", "resources", "app", "bin")]),
        new("grok", "Grok", "cli", "grok", PromptMode.None,
            "https://x.ai/",
            "CLI do Grok (xAI ou comunitária). Lê o AGENTS.md e .grok/ (regras e GROK.md).",
            () => [AppData("npm"), Home(".local", "bin")]),
        new("gemini", "Gemini CLI", "cli", "gemini", PromptMode.InteractiveFlag,
            "https://github.com/google-gemini/gemini-cli",
            "Agente do Google no terminal. Lê o GEMINI.md (que importa o AGENTS.md).",
            () => [AppData("npm")]),
        new("codex", "Codex CLI", "cli", "codex", PromptMode.Positional,
            "https://github.com/openai/codex",
            "Agente da OpenAI no terminal. Lê o AGENTS.md.",
            () => [AppData("npm"), Home(".local", "bin")]),
    ];

    /// <summary>Chave do manifesto com as preferências do "Abrir com IA" (<c>"aiTools": { "autoOpen": "claude" }</c>).</summary>
    public const string ManifestKey = "aiTools";

    /// <summary>Ferramenta aberta sozinha ao abrir o projeto, dentro de <see cref="ManifestKey"/>.</summary>
    public const string AutoOpenKey = "autoOpen";

    /// <summary>"Nenhuma ferramenta" (no manifesto: o projeto não abre nada sozinho, mesmo com a preferência global).</summary>
    public const string NoTool = "none";

    // Projeto (pasta normalizada) + ferramenta já abertos nesta sessão do Studio.
    private readonly ConcurrentDictionary<string, byte> _opened = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ids das ferramentas conhecidas, na ordem do diálogo.</summary>
    public static IReadOnlyList<string> KnownIds { get; } = s_tools.Select(t => t.Id).ToArray();

    /// <summary>É o id de uma ferramenta conhecida?</summary>
    public static bool IsKnown(string? id)
    {
        var wanted = (id ?? string.Empty).Trim();
        return wanted.Length > 0 && s_tools.Any(t => string.Equals(t.Id, wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Escolha de ferramenta normalizada: nulo para vazio; <see cref="NoTool"/> para <c>none</c>/<c>nenhuma</c>; senão o id em
    /// minúsculas (sem conferir se é conhecido).
    /// </summary>
    public static string? NormalizeChoice(string? text)
    {
        var value = (text ?? string.Empty).Trim().ToLowerInvariant();
        return value.Length == 0 ? null : value is NoTool or "nenhuma" or "nenhum" ? NoTool : value;
    }

    /// <summary>
    /// O <c>"aiTools.autoOpen"</c> do manifesto: id da ferramenta, <see cref="NoTool"/> (<c>"none"</c>, <c>""</c> ou
    /// <c>false</c>) ou nulo (o projeto não define: vale a preferência global).
    /// </summary>
    public static string? ReadAutoOpen(ScriptProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.GetManifestProperty(ManifestKey) is not { ValueKind: JsonValueKind.Object } section)
        {
            return null;
        }

        foreach (var property in section.EnumerateObject())
        {
            if (string.Equals(property.Name, AutoOpenKey, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value.ValueKind switch
                {
                    JsonValueKind.String => NormalizeChoice(property.Value.GetString()) ?? NoTool,
                    JsonValueKind.False => NoTool,
                    _ => null,
                };
            }
        }

        return null;
    }

    /// <summary>
    /// A seção <see cref="ManifestKey"/> com <c>autoOpen</c> trocado (<paramref name="value"/> nulo = tira a chave), mantendo as
    /// outras chaves da seção. Seção vazia = nulo (a propriedade sai do manifesto).
    /// </summary>
    public static JsonElement? WithAutoOpen(JsonElement? section, string? value)
    {
        var obj = section is { ValueKind: JsonValueKind.Object } current
            ? JsonNode.Parse(current.GetRawText()) as JsonObject ?? new JsonObject()
            : new JsonObject();
        var key = obj.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, AutoOpenKey, StringComparison.OrdinalIgnoreCase));
        if (value is null)
        {
            if (key is not null)
            {
                obj.Remove(key);
            }
        }
        else
        {
            obj[key ?? AutoOpenKey] = value;
        }

        if (obj.Count == 0)
        {
            return null;
        }

        using var document = JsonDocument.Parse(obj.ToJsonString());
        return document.RootElement.Clone();
    }

    /// <summary>Uma ferramenta conhecida, com o que foi encontrado nesta máquina (nulo = id desconhecido).</summary>
    public AiToolDto? Describe(string id)
    {
        var wanted = (id ?? string.Empty).Trim();
        var tool = s_tools.FirstOrDefault(t => string.Equals(t.Id, wanted, StringComparison.OrdinalIgnoreCase));
        if (tool is null)
        {
            return null;
        }

        var path = Find(tool.Command, SearchDirectories().Concat(SafeDirs(tool.ExtraDirectories)));
        return new AiToolDto(tool.Id, tool.Name, tool.Kind, path is not null, path, tool.Prompt != PromptMode.None, tool.InstallUrl, tool.Description);
    }

    /// <summary>Anota que <paramref name="id"/> foi aberta no projeto; falso = já tinha sido aberta nesta sessão do Studio.</summary>
    public bool TryMarkOpened(string projectDirectory, string id) => _opened.TryAdd(OpenedKey(projectDirectory, id), 0);

    /// <summary>Esquece a anotação (a abertura falhou).</summary>
    public void UnmarkOpened(string projectDirectory, string id) => _opened.TryRemove(OpenedKey(projectDirectory, id), out _);

    private static string OpenedKey(string projectDirectory, string id)
    {
        string dir;
        try
        {
            dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            dir = projectDirectory;
        }

        return dir + "|" + id.Trim().ToLowerInvariant();
    }

    /// <summary>As ferramentas conhecidas, com o que foi encontrado nesta máquina.</summary>
    public AiToolsListDto List(string? projectDirectory, bool aiFilesEnabled)
    {
        var search = SearchDirectories();
        var tools = s_tools
            .Select(t =>
            {
                var path = Find(t.Command, search.Concat(SafeDirs(t.ExtraDirectories)));
                return new AiToolDto(t.Id, t.Name, t.Kind, path is not null, path, t.Prompt != PromptMode.None, t.InstallUrl, t.Description);
            })
            .ToList();
        var terminal = Find("wt", search.Concat([LocalAppData("Microsoft", "WindowsApps")])) is not null ? "wt" : "cmd";
        return new AiToolsListDto(tools, terminal, projectDirectory, aiFilesEnabled);
    }

    /// <summary>Abre a ferramenta <paramref name="id"/> na pasta do projeto, com o pedido inicial quando ela aceita.</summary>
    /// <exception cref="StudioException">Ferramenta desconhecida, não instalada ou não foi possível abrir.</exception>
    public AiToolOpenResultDto Open(string id, string projectDirectory, string projectName, string? prompt)
    {
        var tool = s_tools.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase))
                   ?? throw new StudioException($"Ferramenta de IA desconhecida: {id}.");
        if (!Directory.Exists(projectDirectory))
        {
            throw new StudioException($"A pasta do projeto não existe: {projectDirectory}");
        }

        var search = SearchDirectories().Concat(SafeDirs(tool.ExtraDirectories)).ToList();
        var path = Find(tool.Command, search)
                   ?? throw new StudioException($"{tool.Name} não foi encontrado no PATH. Instale ({tool.InstallUrl}) e tente de novo.");

        var text = CleanPrompt(prompt);
        var passPrompt = text.Length > 0 && tool.Prompt != PromptMode.None && text.Length <= MaxPromptLength;
        try
        {
            if (tool.Kind == "editor")
            {
                StartEditor(path, projectDirectory);
            }
            else
            {
                var args = !passPrompt
                    ? string.Empty
                    : tool.Prompt == PromptMode.InteractiveFlag ? "-i " + BatchQuote(text) : BatchQuote(text);
                StartInTerminal(tool, path, args, projectDirectory, projectName, search);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            StudioDiagnostics.Write("abrir com IA: " + tool.Id, ex);
            throw new StudioException($"Não foi possível abrir {tool.Name}: {ex.Message}");
        }

        var where = tool.Kind == "editor" ? "na pasta do projeto" : "num terminal na pasta do projeto";
        var message = $"{tool.Name} aberto {where}.";
        if (text.Length > 0 && !passPrompt)
        {
            message += tool.Prompt == PromptMode.None
                ? " Esta ferramenta não recebe o pedido na abertura: ele foi copiado — cole no chat dela."
                : " O pedido é longo demais para a linha de comando: ele foi copiado — cole na ferramenta.";
        }

        return new AiToolOpenResultDto(tool.Id, tool.Name, passPrompt, text.Length > 0 && !passPrompt, message);
    }

    // ------------------------------------------------------------------ abrir

    private static void StartEditor(string toolPath, string directory)
    {
        ProcessStartInfo info;
        if (toolPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            info = new ProcessStartInfo(toolPath) { UseShellExecute = false, WorkingDirectory = directory };
            info.ArgumentList.Add(directory);
        }
        else
        {
            // code.cmd / cursor.cmd: pelo cmd, sem janela ("/s": tira só as aspas de fora).
            info = new ProcessStartInfo("cmd.exe", $"/d /s /c \"\"{toolPath}\" \"{directory}\"\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = directory,
            };
        }

        info.Environment["PATH"] = MergedPath();
        using var _ = Process.Start(info);
    }

    private static void StartInTerminal(ToolSpec tool, string toolPath, string args, string directory, string projectName, IReadOnlyList<string> search)
    {
        var launcher = WriteLauncher(tool, toolPath, args, directory, projectName);
        var wt = Find("wt", search.Concat([LocalAppData("Microsoft", "WindowsApps")]));
        ProcessStartInfo info;
        if (wt is not null)
        {
            info = new ProcessStartInfo(wt) { UseShellExecute = false, WorkingDirectory = directory };
            info.ArgumentList.Add("-d");
            info.ArgumentList.Add(directory);
            info.ArgumentList.Add("--title");
            info.ArgumentList.Add(tool.Name);
            info.ArgumentList.Add("cmd.exe");
            info.ArgumentList.Add("/k");
            info.ArgumentList.Add(launcher);
            info.Environment["PATH"] = MergedPath();
        }
        else
        {
            info = new ProcessStartInfo("cmd.exe", $"/k \"{launcher}\"")
            {
                UseShellExecute = true,
                WorkingDirectory = directory,
            };
        }

        using var _ = Process.Start(info);
    }

    /// <summary>
    /// <c>.cmd</c> temporário que entra na pasta e chama a ferramenta (UTF-8 com <c>chcp 65001</c>: o pedido pode ter
    /// acentos). Assim o terminal recebe um caminho só, sem as regras de aspas do <c>wt</c>/<c>cmd /k</c> no pedido.
    /// </summary>
    private static string WriteLauncher(ToolSpec tool, string toolPath, string args, string directory, string projectName)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ModBridge", "abrir-com-ia");
        Directory.CreateDirectory(folder);
        CleanOldLaunchers(folder);
        var file = Path.Combine(folder, $"{tool.Id}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.cmd");
        var title = BatchText($"{tool.Name} - {projectName}");
        var sb = new StringBuilder()
            .Append("@echo off\r\n")
            .Append("chcp 65001 >nul\r\n")
            .Append("title ").Append(title).Append("\r\n")
            .Append("cd /d \"").Append(directory).Append("\"\r\n")
            .Append("echo ModBridge: ").Append(BatchText(tool.Name)).Append(" na pasta do projeto ").Append(BatchText(projectName)).Append(".\r\n")
            .Append("echo.\r\n")
            // Último comando e sem "call" (o call dobraria ^ e % do pedido): a ferramenta assume o terminal.
            .Append('"').Append(toolPath).Append('"').Append(args.Length > 0 ? " " + args : string.Empty).Append("\r\n");
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
        return file;
    }

    private static void CleanOldLaunchers(string folder)
    {
        try
        {
            foreach (var old in Directory.GetFiles(folder, "*.cmd"))
            {
                if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-1))
                {
                    File.Delete(old);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // ------------------------------------------------------------------ texto do pedido

    /// <summary>Uma linha, sem aspas duplas (viram simples) nem caracteres de controle.</summary>
    private static string CleanPrompt(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(prompt.Length);
        var lastSpace = false;
        foreach (var ch in prompt.Trim())
        {
            var c = ch == '"' ? '\'' : char.IsControl(ch) ? ' ' : ch;
            if (c == ' ')
            {
                if (lastSpace)
                {
                    continue;
                }

                lastSpace = true;
            }
            else
            {
                lastSpace = false;
            }

            sb.Append(c);
        }

        return sb.ToString().Trim();
    }

    /// <summary>Argumento entre aspas num <c>.cmd</c>: dentro das aspas, &amp; | &lt; &gt; ^ são literais; só o % precisa dobrar.</summary>
    private static string BatchQuote(string text) => "\"" + text.Replace("%", "%%", StringComparison.Ordinal) + "\"";

    /// <summary>Texto fora de aspas num <c>.cmd</c> (echo/title): escapa os especiais com ^ e dobra o %.</summary>
    private static string BatchText(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '%':
                    sb.Append("%%");
                    break;
                case '^' or '&' or '|' or '<' or '>' or '(' or ')':
                    sb.Append('^').Append(ch);
                    break;
                case '"':
                    sb.Append('\'');
                    break;
                default:
                    sb.Append(char.IsControl(ch) ? ' ' : ch);
                    break;
            }
        }

        return sb.ToString();
    }

    // ------------------------------------------------------------------ PATH

    /// <summary>PATH do processo + do usuário + da máquina (registro), sem repetir, na ordem.</summary>
    private static List<string> SearchDirectories()
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
        {
            string? value;
            try
            {
                value = Environment.GetEnvironmentVariable("PATH", target);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or ArgumentException)
            {
                continue;
            }

            foreach (var raw in (value ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var dir = Environment.ExpandEnvironmentVariables(raw.Trim('"'));
                if (dir.Length > 0 && seen.Add(dir))
                {
                    result.Add(dir);
                }
            }
        }

        return result;
    }

    private static string MergedPath() => string.Join(';', SearchDirectories());

    private static string? Find(string command, IEnumerable<string> directories)
    {
        var extensions = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(e => e.StartsWith('.'))
            .ToList();
        if (!extensions.Any(e => e.Equals(".exe", StringComparison.OrdinalIgnoreCase)))
        {
            extensions.Add(".exe");
        }

        foreach (var dir in directories)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                continue;
            }

            foreach (var ext in extensions)
            {
                try
                {
                    var candidate = Path.Combine(dir, command + ext.ToLowerInvariant());
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
                {
                    break;
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> SafeDirs(Func<IEnumerable<string>> dirs)
    {
        try
        {
            return dirs().Where(d => !string.IsNullOrEmpty(d)).ToList();
        }
        catch (Exception ex) when (ex is ArgumentException or PlatformNotSupportedException)
        {
            return [];
        }
    }

    private static string Home(params string[] parts) => Under(Environment.SpecialFolder.UserProfile, parts);

    private static string AppData(params string[] parts) => Under(Environment.SpecialFolder.ApplicationData, parts);

    private static string LocalAppData(params string[] parts) => Under(Environment.SpecialFolder.LocalApplicationData, parts);

    private static string ProgramFiles(params string[] parts) => Under(Environment.SpecialFolder.ProgramFiles, parts);

    private static string Under(Environment.SpecialFolder folder, string[] parts)
    {
        var root = Environment.GetFolderPath(folder);
        return string.IsNullOrEmpty(root) ? string.Empty : Path.Combine([root, .. parts]);
    }
}
