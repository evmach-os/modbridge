using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ModBridge.AiFiles;

/// <summary>
/// Regras de atualização sem perder o que o usuário escreveu: bloco entre marcadores (<c>AGENTS.md</c>/<c>CLAUDE.md</c>),
/// entrada <c>modbridge</c> das configs MCP (as outras entradas ficam), entradas do ModBridge no <c>.claude/settings.json</c>
/// (só acrescenta; o que o usuário tirou não volta), hash do conteúdo gerado (ponteiros editados não são sobrescritos) e
/// links das receitas reescritos para as skills.
/// </summary>
internal static partial class AiFileMerges
{
    /// <summary>Começo do marcador (seguido da versão: <c>&lt;!-- modbridge:inicio v0.3.6 --&gt;</c>).</summary>
    public const string MarkerStartPrefix = "<!-- modbridge:inicio";

    /// <summary>Fim do bloco gerado.</summary>
    public const string MarkerEnd = "<!-- modbridge:fim -->";

    /// <summary>Título da seção do usuário (fora dos marcadores, nunca tocada).</summary>
    public const string UserSectionHeading = "## Suas instruções";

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

    // ------------------------------------------------------------------ bloco entre marcadores

    /// <summary>O bloco completo, com os marcadores.</summary>
    public static string Block(string version, string content) =>
        $"{MarkerStartPrefix} v{version} -->\n{content.Trim('\n')}\n{MarkerEnd}";

    /// <summary>
    /// Troca (ou insere) o bloco gerado em <paramref name="existing"/>. Sem arquivo: bloco + a seção "Suas instruções"
    /// padrão. Com marcadores: só o que está entre eles muda (antes e depois ficam byte a byte). Arquivo do usuário sem
    /// marcadores: o bloco entra no começo e o texto dele vira a seção "Suas instruções". Marcador de início sem o de
    /// fim: nulo (não mexe; o chamador avisa).
    /// </summary>
    public static string? MergeMarked(string? existing, string block, string defaultUserSection)
    {
        if (string.IsNullOrWhiteSpace(existing))
        {
            return block + "\n\n" + defaultUserSection.Trim('\n') + "\n";
        }

        var crlf = existing.Contains("\r\n", StringComparison.Ordinal);
        var text = existing.ReplaceLineEndings("\n");
        string result;
        var start = StartMarker().Match(text);
        if (start.Success)
        {
            var end = EndMarker().Match(text, start.Index + start.Length);
            if (!end.Success)
            {
                return null;
            }

            result = text[..start.Index] + block + text[(end.Index + end.Length)..];
        }
        else
        {
            var user = text.Trim('\n');
            result = user.Contains(UserSectionHeading, StringComparison.OrdinalIgnoreCase)
                ? block + "\n\n" + user + "\n"
                : block + "\n\n" + UserSectionHeading + "\n\n" + user + "\n";
        }

        return crlf ? result.Replace("\n", "\r\n", StringComparison.Ordinal) : result;
    }

    /// <summary>O texto tem o bloco gerado (marcadores de início e fim)?</summary>
    public static bool HasBlock(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var start = StartMarker().Match(text);
        return start.Success && EndMarker().Match(text, start.Index + start.Length).Success;
    }

    [GeneratedRegex(@"<!--\s*modbridge:inicio[^>]*-->")]
    private static partial Regex StartMarker();

    [GeneratedRegex(@"<!--\s*modbridge:fim\s*-->")]
    private static partial Regex EndMarker();

    // ------------------------------------------------------------------ configs MCP

    /// <summary>
    /// Põe <paramref name="entry"/> em <c>root[serversKey]["modbridge"]</c>, preservando as outras entradas e chaves.
    /// Devolve o JSON novo, ou nulo quando não precisa gravar (já igual) ou não pode (JSON inválido: <paramref name="warning"/>).
    /// </summary>
    public static string? MergeMcpConfig(string? existing, string serversKey, JsonObject entry, out string? warning)
    {
        var root = ParseUserObject(existing, out warning, out var hadComments);
        if (root is null)
        {
            return null;
        }

        JsonObject servers;
        switch (root[serversKey])
        {
            case null:
                servers = new JsonObject();
                root[serversKey] = servers;
                break;
            case JsonObject obj:
                servers = obj;
                break;
            default:
                warning = $"\"{serversKey}\" não é um objeto";
                return null;
        }

        if (servers["modbridge"] is { } current && JsonNode.DeepEquals(current, entry))
        {
            return null;
        }

        servers["modbridge"] = entry.DeepClone();
        if (hadComments)
        {
            warning = "os comentários do arquivo foram perdidos ao atualizar a entrada \"modbridge\"";
        }

        return root.ToJsonString(s_jsonWrite).ReplaceLineEndings("\n") + "\n";
    }

    /// <summary>
    /// Lê um JSON do usuário (aceita comentários e vírgula sobrando). Vazio/nulo = objeto novo. Devolve nulo quando não
    /// dá para mexer (<paramref name="error"/>: não é objeto ou JSON inválido); <paramref name="hadComments"/>: tinha
    /// comentários (que se perdem ao regravar).
    /// </summary>
    private static JsonObject? ParseUserObject(string? existing, out string? error, out bool hadComments)
    {
        error = null;
        hadComments = false;
        if (string.IsNullOrWhiteSpace(existing))
        {
            return new JsonObject();
        }

        JsonObject root;
        try
        {
            if (JsonNode.Parse(existing, documentOptions: s_jsonRead) is not JsonObject obj)
            {
                error = "não é um objeto JSON";
                return null;
            }

            root = obj;
        }
        catch (JsonException ex)
        {
            error = "JSON inválido (" + ex.Message + ")";
            return null;
        }

        try
        {
            using var _ = JsonDocument.Parse(existing, new JsonDocumentOptions { AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            hadComments = true;
        }

        return root;
    }

    // ------------------------------------------------------------------ .claude/settings.json

    /// <summary>Nome do servidor MCP do ModBridge nas configs (<c>.mcp.json</c> e companhia).</summary>
    public const string McpServerName = "modbridge";

    /// <summary>
    /// O que o ModBridge garante no <c>.claude/settings.json</c>, como <c>lista/valor</c>: o servidor <c>modbridge</c> do
    /// <c>.mcp.json</c> aprovado (<c>enabledMcpjsonServers</c>) e todas as ferramentas dele liberadas
    /// (<c>permissions.allow</c>, nas duas formas que o Claude Code aceita para "o servidor inteiro":
    /// <c>mcp__modbridge</c> e <c>mcp__modbridge__*</c>). Nada de Bash nem de outras ferramentas.
    /// </summary>
    public static IReadOnlyList<(string List, string Value)> ClaudeSettingsEntries { get; } =
    [
        ("enabledMcpjsonServers", McpServerName),
        ("permissions.allow", "mcp__" + McpServerName),
        ("permissions.allow", "mcp__" + McpServerName + "__*"),
    ];

    /// <summary>Como uma entrada é anotada no <c>versao.json</c> (<c>permissions.allow/mcp__modbridge</c>).</summary>
    public static string ClaudeEntryId(string list, string value) => list + "/" + value;

    /// <summary>
    /// Acrescenta as <see cref="ClaudeSettingsEntries"/> ao <c>.claude/settings.json</c> sem tirar nem duplicar nada (as
    /// outras chaves e os outros itens das listas ficam como estão). Não acrescenta o que o usuário decidiu: a entrada que
    /// ele tirou depois de o ModBridge a ter garantido (está em <paramref name="previouslyEnsured"/>), o servidor em
    /// <c>disabledMcpjsonServers</c> e a liberação com o servidor inteiro em <c>permissions.deny</c>/<c>ask</c>. Arquivo
    /// sem conteúdo (ou apagado) = criado do zero, com tudo.
    /// </summary>
    public static ClaudeSettingsMerge MergeClaudeSettings(string? existing, IReadOnlySet<string> previouslyEnsured)
    {
        ArgumentNullException.ThrowIfNull(previouslyEnsured);
        var root = ParseUserObject(existing, out var error, out var hadComments);
        if (root is null)
        {
            return new ClaudeSettingsMerge(null, error, [], [], false);
        }

        // Formato errado em qualquer lista gerenciada: não mexe em nada (o usuário corrige).
        foreach (var list in ClaudeSettingsEntries.Select(e => e.List).Distinct(StringComparer.Ordinal))
        {
            FindList(root, list, create: false, out var shapeError);
            if (shapeError is not null)
            {
                return new ClaudeSettingsMerge(null, shapeError, [], [], false);
            }
        }

        var fresh = string.IsNullOrWhiteSpace(existing);
        var ensured = new List<string>();
        var skipped = new List<string>();
        var changed = false;
        foreach (var (list, value) in ClaudeSettingsEntries)
        {
            var id = ClaudeEntryId(list, value);
            var array = FindList(root, list, create: false, out _);
            if (ListContains(array, value))
            {
                ensured.Add(id);
                continue;
            }

            if (!fresh && previouslyEnsured.Contains(id))
            {
                ensured.Add(id); // continua anotada: o ModBridge não a recoloca nas próximas vezes
                skipped.Add($"\"{value}\" foi tirado de \"{list}\" e não foi recolocado");
                continue;
            }

            if (BlockedBy(root, list) is { } blocker)
            {
                skipped.Add($"\"{value}\" não foi acrescentado a \"{list}\" porque o servidor \"{McpServerName}\" está em \"{blocker}\"");
                continue;
            }

            FindList(root, list, create: true, out _)!.Add((JsonNode?)JsonValue.Create(value));
            ensured.Add(id);
            changed = true;
        }

        var json = changed ? root.ToJsonString(s_jsonWrite).ReplaceLineEndings("\n") + "\n" : null;
        return new ClaudeSettingsMerge(json, null, ensured, skipped, changed && hadComments);
    }

    /// <summary>O usuário recusou o servidor ou as ferramentas dele? Devolve a lista que diz isso.</summary>
    private static string? BlockedBy(JsonObject root, string list)
    {
        if (list == "enabledMcpjsonServers")
        {
            return ListContains(FindList(root, "disabledMcpjsonServers", create: false, out _), McpServerName) ? "disabledMcpjsonServers" : null;
        }

        foreach (var other in new[] { "permissions.deny", "permissions.ask" })
        {
            var rules = FindList(root, other, create: false, out _);
            if (ListContains(rules, "mcp__" + McpServerName) || ListContains(rules, "mcp__" + McpServerName + "__*"))
            {
                return other;
            }
        }

        return null;
    }

    /// <summary>
    /// A lista em <paramref name="path"/> (<c>chave</c> ou <c>objeto.chave</c>); <paramref name="create"/> cria o que faltar.
    /// Caminho com outro tipo no meio: nulo e <paramref name="error"/>.
    /// </summary>
    private static JsonArray? FindList(JsonObject root, string path, bool create, out string? error)
    {
        error = null;
        var parts = path.Split('.');
        var current = root;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (current[parts[i]])
            {
                case JsonObject obj:
                    current = obj;
                    break;
                case null when create:
                {
                    var created = new JsonObject();
                    current[parts[i]] = created;
                    current = created;
                    break;
                }

                case null:
                    return null;
                default:
                    error = $"\"{string.Join('.', parts.Take(i + 1))}\" não é um objeto";
                    return null;
            }
        }

        switch (current[parts[^1]])
        {
            case JsonArray array:
                return array;
            case null when create:
            {
                var created = new JsonArray();
                current[parts[^1]] = created;
                return created;
            }

            case null:
                return null;
            default:
                error = $"\"{path}\" não é uma lista";
                return null;
        }
    }

    private static bool ListContains(JsonArray? list, string value) =>
        list is not null
        && list.Any(n => n is JsonValue v && v.TryGetValue(out string? s) && string.Equals(s, value, StringComparison.Ordinal));

    // ------------------------------------------------------------------ hash

    /// <summary>SHA-256 (hex minúsculo) do texto com quebras de linha normalizadas (CRLF do git não conta como edição).</summary>
    public static string Hash(string text)
    {
        var normalized = text.ReplaceLineEndings("\n").TrimEnd('\n', ' ', '\t');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    /// <summary>Hash curto de um caminho (para saber se o projeto mudou de pasta sem gravar o caminho).</summary>
    public static string PathHash(string path)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToLowerInvariant();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
    }

    // ------------------------------------------------------------------ links das receitas nas skills

    /// <summary>
    /// Reescreve links relativos escritos para <paramref name="fromFolder"/> (ex.: <c>.modbridge/ai/receitas</c>) para
    /// valerem em <paramref name="toFolder"/> (ex.: <c>.claude/skills/novo-evento</c>). Links absolutos e âncoras ficam.
    /// </summary>
    public static string RebaseLinks(string markdown, string fromFolder, string toFolder)
    {
        var upToRoot = string.Concat(Enumerable.Repeat("../", toFolder.Trim('/').Split('/').Length));
        return RelativeLink().Replace(markdown, match =>
        {
            var target = match.Groups["target"].Value;
            var anchor = string.Empty;
            var hash = target.IndexOf('#');
            if (hash >= 0)
            {
                anchor = target[hash..];
                target = target[..hash];
            }

            if (target.Length == 0)
            {
                return match.Value;
            }

            var parts = new List<string>(fromFolder.Trim('/').Split('/'));
            foreach (var segment in target.Split('/'))
            {
                if (segment == "..")
                {
                    if (parts.Count > 0)
                    {
                        parts.RemoveAt(parts.Count - 1);
                    }
                }
                else if (segment is not ("." or ""))
                {
                    parts.Add(segment);
                }
            }

            return "](" + upToRoot + string.Join("/", parts) + anchor + ")";
        });
    }

    [GeneratedRegex(@"\]\((?<target>(?![a-zA-Z][a-zA-Z0-9+.-]*:)(?!#)(?!/)[^)\s]+)\)")]
    private static partial Regex RelativeLink();
}

/// <summary>Resultado de <see cref="AiFileMerges.MergeClaudeSettings"/>.</summary>
/// <param name="Json">JSON novo para gravar (nulo = nada mudou, ou não dá para mexer: ver <paramref name="Error"/>).</param>
/// <param name="Error">O arquivo não pode ser mesclado (JSON inválido, <c>permissions</c> que não é objeto...): nada muda.</param>
/// <param name="Ensured">Entradas (<c>lista/valor</c>) a anotar no <c>versao.json</c>: as que estão no arquivo e as que o
/// usuário tirou (para não voltarem).</param>
/// <param name="Skipped">O que não foi acrescentado por decisão do usuário (texto para o aviso).</param>
/// <param name="LostComments">O arquivo tinha comentários, que se perderam ao regravar.</param>
internal sealed record ClaudeSettingsMerge(
    string? Json,
    string? Error,
    IReadOnlyList<string> Ensured,
    IReadOnlyList<string> Skipped,
    bool LostComments);
