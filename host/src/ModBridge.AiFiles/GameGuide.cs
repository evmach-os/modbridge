using System.Reflection;
using System.Text;
using ModBridge.Installers;
using ModBridge.Scripting;
using ModBridge.Sdk;

namespace ModBridge.AiFiles;

/// <summary>
/// <c>.modbridge/ai/JOGO.md</c>: o guia do jogo do projeto (<c>docs/jogos/&lt;jogo&gt;/README.md</c>, embutido) + o catálogo de
/// eventos (<see cref="EventCatalog"/>) + as capacidades (<see cref="CapabilityNames"/>, <c>MediaCapabilities</c>) +
/// <see cref="ItemKinds"/>/<see cref="MobKinds"/> quando se conhecem as criaturas do jogo. Também escolhe o jogo de um projeto.
/// </summary>
public static class GameGuide
{
    /// <summary>Id usado quando o projeto não é de um jogo específico.</summary>
    public const string Generic = "geral";

    // Palavras que, no código (.cs), indicam o jogo (além do próprio id).
    private static IEnumerable<KeyValuePair<string, IReadOnlyList<string>>> Keywords =>
        Connectors.All.Where(c => c.Words.Count > 0).Select(c => KeyValuePair.Create(c.Game, c.Words))
            .Concat(KnownGames.Where(g => Connectors.Find(g) is null).Select(g => KeyValuePair.Create<string, IReadOnlyList<string>>(g, [g, DisplayName(g)])));

    // Jogo de que o ModBridge conhece as criaturas: o JOGO.md ganha as categorias.
    private static bool KnowsCreatures(string gameId) => GameKnowledge.For(gameId) is { Creatures.Hostile.Count: > 0 };

    private static readonly string[] s_skipDirectories = ["bin", "obj", ".state", ".studio", ".modbridge", ".git", ".vs", ".vscode", ".claude", ".cursor", ".grok", ".github", "node_modules"];

    /// <summary>Jogos com guia embutido (o nome curto de cada um).</summary>
    public static IReadOnlyList<string> KnownGames => AiResources.GameIds();

    /// <summary>Id normalizado de um jogo conhecido (ou <see cref="Generic"/>); nulo se não reconhece.</summary>
    public static string? Normalize(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var value = id.Trim().ToLowerInvariant().Replace(" ", string.Empty, StringComparison.Ordinal);
        if (value is Generic or "generico" or "genérico" or "qualquer")
        {
            return Generic;
        }

        if (KnownGames.Contains(value, StringComparer.Ordinal))
        {
            return value;
        }

        foreach (var (game, words) in Keywords)
        {
            if (KnownGames.Contains(game, StringComparer.Ordinal)
                && words.Any(w => string.Equals(w, value, StringComparison.OrdinalIgnoreCase)))
            {
                return game;
            }
        }

        return null;
    }

    /// <summary>Nome do jogo para mostrar (título do guia: "Minecraft — como rodar" → "Minecraft").</summary>
    public static string DisplayName(string gameId)
    {
        if (gameId == Generic)
        {
            return "Genérico (qualquer jogo)";
        }

        var guide = AiResources.GameGuide(gameId);
        var title = guide?.Split('\n').FirstOrDefault(l => l.StartsWith("# ", StringComparison.Ordinal))?[2..].Trim();
        if (string.IsNullOrEmpty(title))
        {
            return gameId;
        }

        var dash = title.IndexOf(" — ", StringComparison.Ordinal);
        return dash > 0 ? title[..dash].Trim() : title;
    }

    /// <summary>
    /// Jogo pelo código do projeto: o jogo cujas palavras aparecem em mais arquivos <c>.cs</c> (pelo menos 2 e mais que
    /// qualquer outro). Nulo = não dá para dizer (projeto genérico ou vazio).
    /// </summary>
    public static string? DetectFromCode(string directory, int maxFiles = 400)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return null;
        }

        var scores = new Dictionary<string, int>(StringComparer.Ordinal);
        var known = KnownGames;
        var keywords = Keywords.ToList();
        var files = 0;
        foreach (var file in EnumerateCode(directory))
        {
            if (++files > maxFiles)
            {
                break;
            }

            string text;
            try
            {
                var info = new FileInfo(file);
                if (info.Length > 512 * 1024)
                {
                    continue;
                }

                text = File.ReadAllText(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var (game, words) in keywords)
            {
                if (known.Contains(game, StringComparer.Ordinal)
                    && words.Any(w => text.Contains(w, w.Any(char.IsUpper) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)))
                {
                    scores[game] = scores.GetValueOrDefault(game) + 1;
                }
            }
        }

        var ranked = scores.OrderByDescending(p => p.Value).ToList();
        if (ranked.Count == 0 || ranked[0].Value < 2 || (ranked.Count > 1 && ranked[1].Value == ranked[0].Value))
        {
            return null;
        }

        return ranked[0].Key;
    }

    private static IEnumerable<string> EnumerateCode(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            string[] files;
            string[] dirs;
            try
            {
                files = [.. Directory.GetFiles(dir).Where(f => ProjectLanguages.OfFile(f) is not null)];
                dirs = Directory.GetDirectories(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                yield return file;
            }

            foreach (var sub in dirs.OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                if (!s_skipDirectories.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase))
                {
                    pending.Push(sub);
                }
            }
        }
    }

    // ------------------------------------------------------------------ JOGO.md

    /// <summary>Monta o <c>JOGO.md</c> do jogo <paramref name="gameId"/>.</summary>
    /// <param name="gameId">Id do jogo (ou <see cref="Generic"/>).</param>
    /// <param name="version">Versão do ModBridge.</param>
    /// <param name="chosenBy">Por que este jogo (texto curto, ex.: "a chave \"game\" do manifesto").</param>
    public static string Build(string gameId, string version, string chosenBy)
    {
        var name = DisplayName(gameId);
        var sb = new StringBuilder();
        sb.Append("# Jogo do projeto: ").Append(name).Append("\n\n");
        sb.Append("> Gerado pelo ModBridge Studio ").Append(version).Append(". Não edite: é recriado quando o ModBridge atualiza.\n");
        sb.Append("> Jogo escolhido por: ").Append(chosenBy).Append(". Para trocar, ponha `\"game\": \"<id>\"` no `modbridge.project.json`\n");
        sb.Append("> (ids: ").Append(string.Join(", ", KnownGames.Append(Generic).Select(g => "`" + g + "`")))
            .Append(") e reabra o projeto no Studio (ou use \"Atualizar arquivos de IA\").\n\n");
        sb.Append("Conteúdo: [1. Guia do jogo](#1-guia-do-jogo) · [2. Catálogo de eventos](#2-catálogo-de-eventos) · ")
            .Append("[3. Capacidades](#3-capacidades)");
        if (KnowsCreatures(gameId))
        {
            sb.Append(" · [4. Categorias de item](#4-categorias-de-item-itemkinds) · [5. Categorias de criatura](#5-categorias-de-criatura-mobkinds)");
        }

        sb.Append("\n\n");

        // 1. Guia
        sb.Append("## 1. Guia do jogo\n\n");
        var guide = gameId == Generic ? AiResources.GamesIndex() : AiResources.GameGuide(gameId);
        if (gameId == Generic)
        {
            sb.Append("Este projeto não é de um jogo específico: use só a API genérica, confira as capacidades antes de usar\n");
            sb.Append("(`ctx.Session.Capabilities`, `listar_capacidades` no MCP) e degrade com um aviso no log quando faltar alguma.\n");
            sb.Append("Ele roda no jogo simulado (`rodar_projeto` com `mock = true`) e em qualquer jogo com as capacidades usadas.\n\n");
        }

        if (guide is not null)
        {
            sb.Append("> Texto do guia do jogo que acompanha o ModBridge. Links relativos apontam para a documentação do repositório do\n");
            sb.Append("> ModBridge e podem não existir neste projeto: o que importa para programar está aqui, no `GUIA.md` e na\n");
            sb.Append("> `REFERENCIA-API.md`.\n\n");
            sb.Append(ShiftHeadings(guide)).Append("\n\n");
        }

        // 2. Eventos
        sb.Append("## 2. Catálogo de eventos\n\n");
        sb.Append("Tipos de evento que o ModBridge conhece (`[OnEvent(\"tipo\")]`, pasta `Eventos/<tipo>/`; curingas como `entity.*` usam\n");
        sb.Append("`todos` no nome da pasta: `Eventos/entity.todos/`). O jogo só envia os eventos das capacidades que declara: confira\n");
        sb.Append("com `listar_eventos` / `listar_capacidades` no MCP (com o jogo conectado) ou na seção 3. `source`/`target` chegam em\n");
        sb.Append("`e.SourceId`/`e.TargetId`; as chaves de `data` são lidas com `e.GetString(\"chave\")`, `e.GetDouble(...)`, etc.\n\n");
        sb.Append("| Tipo | Capacidade | source | target | data | Payload | O que aconteceu |\n|---|---|---|---|---|---|---|\n");
        foreach (var info in EventCatalog.All)
        {
            sb.Append("| `").Append(info.Type).Append("` | ")
                .Append(info.Capability is null ? "—" : "`" + info.Capability + "`").Append(" | ")
                .Append(Cell(Or(info.Source))).Append(" | ")
                .Append(Cell(Or(info.Target))).Append(" | ")
                .Append(info.DataKeys.Count == 0 ? "—" : string.Join(", ", info.DataKeys.Select(k => "`" + k + "`"))).Append(" | ")
                .Append(info.Payload is null ? "—" : info.Payload == "entity" ? "`e.Entity`" : info.Payload == "perception" ? "`e.Perception`" : info.Payload)
                .Append(" | ")
                .Append(Cell(info.Description)).Append(" |\n");
        }

        sb.Append('\n');

        // 3. Capacidades
        var docs = XmlDocs.Load([typeof(CapabilityNames).Assembly]);
        sb.Append("## 3. Capacidades\n\n");
        sb.Append("Cada sessão declara as capacidades que o jogo tem; usar algo sem a capacidade falha (ou não tem efeito). Confira\n");
        sb.Append("antes (`ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat)`, por exemplo; veja `CapabilitySet` na\n");
        sb.Append("`REFERENCIA-API.md`) e avise no log quando faltar. O guia do jogo (seção 1) diz quais ele declara.\n\n");
        sb.Append("| Constante | Nome | Descrição |\n|---|---|---|\n");
        AppendConstants(sb, typeof(CapabilityNames), docs);
        if (typeof(CapabilityNames).Assembly.GetType("ModBridge.Sdk.MediaCapabilities") is { } media)
        {
            AppendConstants(sb, media, docs);
        }

        sb.Append('\n');

        if (KnowsCreatures(gameId))
        {
            sb.Append("## 4. Categorias de item (ItemKinds)\n\n");
            sb.Append("Categorias genéricas de item (`InventoryItem.kinds`); o jogo marca todas as que souber. Use com\n");
            sb.Append("`InventoryItem.Is`, `InventoryState.FindInHotbar`, `Has` e `CountOf`.\n\n");
            sb.Append("| Constante | Valor | Descrição |\n|---|---|---|\n");
            AppendConstants(sb, typeof(ItemKinds), docs);
            sb.Append('\n');

            sb.Append("## 5. Categorias de criatura (MobKinds)\n\n");
            sb.Append("`MobKinds.Category(\"").Append(GameKnowledge.For(gameId)!.Id(GameKnowledge.For(gameId)!.Creatures.Hostile[0])).Append("\")` diz o que uma criatura é para quem precisa reagir (métodos e detalhes na\n");
            sb.Append("`REFERENCIA-API.md`).\n\n");
            sb.Append("| Constante | Valor | Descrição |\n|---|---|---|\n");
            AppendConstants(sb, typeof(MobKinds), docs);
            sb.Append('\n');
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    private static void AppendConstants(StringBuilder sb, Type type, XmlDocs docs)
    {
        var owner = CSharpSignatures.DisplayName(type);
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static)
                     .Where(f => f.IsLiteral && f.FieldType == typeof(string))
                     .OrderBy(f => f.MetadataToken))
        {
            var value = field.GetRawConstantValue() as string ?? string.Empty;
            var summary = XmlDocs.Section(docs.Get(XmlDocs.MemberId(field)), "summary");
            sb.Append("| `").Append(owner).Append('.').Append(field.Name).Append("` | `").Append(value).Append("` | ")
                .Append(Cell(string.Join(" ", summary.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()))))
                .Append(" |\n");
        }
    }

    /// <summary>Tira o título (H1) e desce um nível os outros títulos (fora dos blocos de código).</summary>
    private static string ShiftHeadings(string markdown)
    {
        var sb = new StringBuilder();
        var inCode = false;
        var skippedTitle = false;
        foreach (var line in markdown.Split('\n'))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCode = !inCode;
                sb.Append(line).Append('\n');
                continue;
            }

            if (!inCode && line.StartsWith('#'))
            {
                if (!skippedTitle && line.StartsWith("# ", StringComparison.Ordinal))
                {
                    skippedTitle = true;
                    continue;
                }

                sb.Append('#').Append(line).Append('\n');
                continue;
            }

            sb.Append(line).Append('\n');
        }

        return sb.ToString().Trim();
    }

    private static string Or(string text) => string.IsNullOrWhiteSpace(text) ? "—" : text;

    private static string Cell(string text) => text.Replace("|", "\\|").Replace("\n", " ");
}
