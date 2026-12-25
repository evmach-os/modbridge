using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModBridge.Memory;

namespace ModBridge.Ai;

/// <summary>As ferramentas da memória persistente do personagem (<see cref="WithMemory"/>).</summary>
public sealed partial class GameToolset
{
    /// <summary>Maior mudança de afinidade numa chamada de <c>opiniao</c> (para mais ou para menos).</summary>
    internal const double MaxOpinionChange = 0.3;

    /// <summary>Importância de <c>anotar</c> quando a IA não diz.</summary>
    internal const double DefaultNoteImportance = 0.5;

    /// <summary>A origem dos episódios anotados pela IA (<see cref="MemoryEpisode.Source"/>).</summary>
    internal const string MemorySource = "ia";

    /// <summary>Quantas lembranças <c>lembrar</c> devolve, no máximo.</summary>
    private const int MaxRecalled = 6;

    /// <summary>Esquema de <c>guardar_fato</c>: <c>valor</c> aceita texto, número ou verdadeiro/falso.</summary>
    private const string FactSchema =
        "{\"type\":\"object\",\"properties\":{\"chave\":{\"type\":\"string\"},\"valor\":{\"type\":[\"string\",\"number\",\"boolean\"]}},"
        + "\"required\":[\"chave\",\"valor\"],\"additionalProperties\":false}";

    /// <summary>Os nomes das ferramentas da memória, na ordem em que entram.</summary>
    internal static IReadOnlyList<string> MemoryToolNames { get; } = ["lembrar", "anotar", "guardar_fato", "opiniao"];

    /// <summary>As ferramentas deste conjunto que vieram de <see cref="WithMemory"/> (para a dica do system).</summary>
    private readonly HashSet<string> _memoryTools = new(StringComparer.Ordinal);

    /// <summary>
    /// Soma as ferramentas da memória persistente do personagem: <c>lembrar</c>(consulta, sobre?) — só leitura, vale em
    /// <see cref="DryRun"/> —, <c>anotar</c>(texto, importancia?, sobre?), <c>guardar_fato</c>(chave, valor) e
    /// <c>opiniao</c>(quem, mudanca, motivo) — efeitos: em <see cref="DryRun"/> respondem <c>"simulado: ..."</c> e não
    /// mudam a memória.
    /// </summary>
    /// <remarks>
    /// Não dependem de capacidade da sessão; <see cref="Only"/> e <see cref="Except"/> valem como para as outras.
    /// <c>anotar</c> guarda um episódio com origem <c>"ia"</c> (importância 0 a 1, padrão 0.5); <c>opiniao</c> muda a
    /// afinidade em no máximo ±0.3 por chamada e o motivo vira nota da relação. Nomes copiados do contexto
    /// (<c>Alice #p1</c>, <c>villager "Bob" #v2</c>) ficam só com o nome. Com elas no pedido, o system ganha uma dica
    /// curta ("use anotar para guardar o que for importante..."). Junte também o bloco da memória ao pedido com
    /// <see cref="AiRequest.WithMemory"/>, para a IA já saber o que lembra.
    /// </remarks>
    /// <param name="memory">A memória do personagem (<c>ctx.Memory("Lia")</c>).</param>
    /// <example>
    /// <code>
    /// var lia = ctx.Memory("Lia");
    /// var tools = GameToolset.ForCompanion(ctx.Session, liaId).WithMemory(lia);
    /// var r = await ctx.Ai().Prompt(fala).WithContext().WithMemory(lia, about: jogador).WithGameTools(tools).SendAsync(ct);
    /// </code>
    /// </example>
    public GameToolset WithMemory(CharacterMemory memory)
    {
        ArgumentNullException.ThrowIfNull(memory);
        Define<RecallArgs>(
            "lembrar",
            null,
            "Busca na sua memória o que aconteceu antes: consulta (palavras do assunto; vazio = o mais recente) e sobre (opcional: o nome de quem).",
            (a, _) => Task.FromResult(Recall(memory, a)),
            readOnly: true);
        Define<NoteArgs>(
            "anotar",
            null,
            "Guarda na sua memória algo para lembrar depois, num texto curto. importancia de 0 a 1 (opcional; 0.5 = normal, 1 = nunca esquecer); sobre = o nome de quem (opcional).",
            (a, _) => Task.FromResult(Note(memory, a)));
        Define<FactArgs>(
            "guardar_fato",
            null,
            "Guarda um fato fixo com chave e valor (ex.: chave \"cor_favorita_de_Alice\", valor \"azul\"). A mesma chave troca o valor.",
            (a, _) => Task.FromResult(SaveFact(memory, a)),
            schemaOverride: FactSchema);
        Define<OpinionArgs>(
            "opiniao",
            null,
            "Muda o quanto você gosta de alguém (quem): mudanca de -0.3 a 0.3 (positivo = gosta mais) e o motivo.",
            (a, _) => Task.FromResult(Opinion(memory, a)));
        _memoryTools.UnionWith(MemoryToolNames);
        return this;
    }

    /// <summary>
    /// A dica que o pedido soma ao system quando este conjunto tem ferramentas da memória disponíveis (só cita as que
    /// sobraram de <see cref="Only"/>/<see cref="Except"/>); nula = nenhuma.
    /// </summary>
    internal string? MemoryHint()
    {
        if (_memoryTools.Count == 0)
        {
            return null;
        }

        var names = Available().Select(t => t.Name).Where(_memoryTools.Contains).ToHashSet(StringComparer.Ordinal);
        var parts = new List<string>();
        if (names.Contains("anotar"))
        {
            parts.Add("use anotar para guardar o que for importante (nomes, combinados, promessas, gostos)");
        }

        if (names.Contains("guardar_fato"))
        {
            parts.Add("guardar_fato para um dado fixo");
        }

        if (names.Contains("opiniao"))
        {
            parts.Add("opiniao quando alguém mudar o que você sente por ele");
        }

        if (names.Contains("lembrar"))
        {
            parts.Add("lembrar para buscar algo do passado que não está no contexto");
        }

        return parts.Count == 0 ? null : "Você tem memória entre as conversas: " + string.Join("; ", parts) + ".";
    }

    // ─── execução ─────────────────────────────────────────────────────────────────────────────

    /// <summary><c>lembrar</c>: a relação com <c>sobre</c> (se houver) e as lembranças da consulta.</summary>
    private static string Recall(CharacterMemory memory, RecallArgs a)
    {
        var query = Blank(a.Query);
        var about = CleanWho(a.About);
        var lines = new List<string>();
        if (about is not null && DescribeRelationship(memory.About(about)) is { } relation)
        {
            lines.Add(relation);
        }

        var episodes = memory.Recall(query, about, MaxRecalled);
        if (episodes.Count == 0 && about is not null && query is not null)
        {
            // ninguém marcou o episódio com a pessoa: vale a busca só pelas palavras
            episodes = memory.Recall(query, null, MaxRecalled);
        }

        var now = DateTimeOffset.UtcNow;
        lines.AddRange(episodes.Select(e => DescribeEpisode(e, now)));
        if (lines.Count == 0)
        {
            return about is null ? "nada encontrado na memória" : $"nada encontrado na memória sobre {about}";
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary><c>anotar</c>: um episódio com origem <c>"ia"</c>.</summary>
    private static string Note(CharacterMemory memory, NoteArgs a)
    {
        var text = Blank(a.Text);
        if (text is null)
        {
            return "erro: informe texto";
        }

        var importance = a.Importance is { } i && double.IsFinite(i) ? Math.Clamp(i, 0, 1) : DefaultNoteImportance;
        var about = SplitNames(a.About);
        memory.Remember(text, about: about.Count > 0 ? about : null, importance: importance, source: MemorySource);
        return about.Count == 0 ? "ok: anotado" : $"ok: anotado (sobre {string.Join(", ", about)})";
    }

    /// <summary><c>guardar_fato</c>: texto, número, verdadeiro/falso (ou objeto/lista, se o modelo mandar).</summary>
    private static string SaveFact(CharacterMemory memory, FactArgs a)
    {
        var key = Blank(a.Key);
        if (key is null)
        {
            return "erro: informe chave";
        }

        object? value;
        string shown;
        switch (a.Value.ValueKind)
        {
            case JsonValueKind.String:
            {
                var text = Blank(a.Value.GetString());
                if (text is null)
                {
                    return "erro: informe valor";
                }

                value = text;
                shown = $"\"{text}\"";
                break;
            }

            case JsonValueKind.Number:
            {
                value = a.Value.TryGetInt64(out var whole) ? whole : a.Value.GetDouble();
                shown = a.Value.GetRawText();
                break;
            }

            case JsonValueKind.True:
            case JsonValueKind.False:
            {
                var flag = a.Value.GetBoolean();
                value = flag;
                shown = flag ? "verdadeiro" : "falso";
                break;
            }

            case JsonValueKind.Object:
            case JsonValueKind.Array:
            {
                value = a.Value.Clone();
                shown = Compact(a.Value.GetRawText());
                break;
            }

            default:
                return "erro: informe valor";
        }

        memory.SetFact(key, value);
        return $"ok: {key} = {shown}";
    }

    /// <summary><c>opiniao</c>: afinidade ± até <see cref="MaxOpinionChange"/>; o motivo vira nota da relação.</summary>
    private static string Opinion(CharacterMemory memory, OpinionArgs a)
    {
        var who = CleanWho(a.Who);
        if (who is null)
        {
            return "erro: informe quem";
        }

        if (!double.IsFinite(a.Change))
        {
            return "erro: mudanca deve ser um número de -0.3 a 0.3";
        }

        var delta = Math.Clamp(a.Change, -MaxOpinionChange, MaxOpinionChange);
        var relation = memory.Adjust(who, delta, Blank(a.Reason));
        var limited = delta != a.Change ? " (mudança limitada a ±0.3)" : "";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"ok: {who} — {Feeling(relation.Affinity)} (afinidade {relation.Affinity:0.00}, {delta:+0.00;-0.00;0.00}){limited}");
    }

    // ─── texto ────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// O nome de quem, como a IA escreveu: o contexto mostra <c>Alice #p1</c> e <c>villager "Bob" #v2</c> e o modelo
    /// copia o trecho; fica o nome (<c>Alice</c>, <c>Bob</c>), ou o id quando só há o id. Vazio = nulo.
    /// </summary>
    internal static string? CleanWho(string? text)
    {
        var who = Blank(text);
        if (who is null)
        {
            return null;
        }

        var hash = who.LastIndexOf('#');
        if (hash >= 0)
        {
            var name = who[..hash].Trim();
            who = name.Length > 0 ? name : who[(hash + 1)..].Trim();
        }

        var open = who.IndexOf('"');
        var close = open >= 0 ? who.IndexOf('"', open + 1) : -1;
        if (close > open + 1)
        {
            who = who[(open + 1)..close];
        }

        return Blank(who.Trim().Trim('"', '\''));
    }

    /// <summary>Os nomes de <c>sobre</c> (separados por vírgula ou ponto e vírgula), limpos e sem repetir.</summary>
    private static List<string> SplitNames(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(CleanWho)
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

    /// <summary>Ex.: <c>- [há 2 dias, dia 12 do jogo] Alice prometeu trazer madeira. (sobre Alice)</c>.</summary>
    private static string DescribeEpisode(MemoryEpisode e, DateTimeOffset now)
    {
        var sb = new StringBuilder("- [").Append(Ago(now - e.Time));
        if (e.GameDay is { } day)
        {
            sb.Append(", dia ").Append(day.ToString(CultureInfo.InvariantCulture)).Append(" do jogo");
        }

        sb.Append("] ").Append(e.Text.Trim());
        if (e.About is { Count: > 0 } about)
        {
            sb.Append(" (sobre ").Append(string.Join(", ", about)).Append(')');
        }

        return sb.ToString();
    }

    /// <summary>Ex.: <c>Alice: gosta (afinidade 0.35), 3 encontros; ajudou na mina</c>; nula = relação ainda vazia.</summary>
    private static string? DescribeRelationship(Relationship r)
    {
        var notes = r.Notes ?? [];
        if (r.Meetings <= 0 && Math.Abs(r.Affinity) < 1e-9 && notes.Count == 0)
        {
            return null;
        }

        var meetings = r.Meetings == 1 ? "1 encontro" : string.Create(CultureInfo.InvariantCulture, $"{r.Meetings} encontros");
        var text = string.Create(CultureInfo.InvariantCulture, $"{r.Who}: {Feeling(r.Affinity)} (afinidade {r.Affinity:0.00}), {meetings}");
        return notes.Count == 0 ? text : text + "; " + string.Join("; ", notes);
    }

    /// <summary>A afinidade (−1 a 1) em palavras.</summary>
    internal static string Feeling(double affinity) => affinity switch
    {
        >= 0.6 => "gosta muito",
        >= 0.2 => "gosta",
        > -0.2 => "indiferente",
        > -0.6 => "não gosta",
        _ => "detesta",
    };

    /// <summary>Há quanto tempo, curto (<c>agora há pouco</c>, <c>há 5 min</c>, <c>há 3 h</c>, <c>há 2 dias</c>).</summary>
    private static string Ago(TimeSpan t)
    {
        if (t < TimeSpan.FromMinutes(1))
        {
            return "agora há pouco";
        }

        if (t < TimeSpan.FromHours(1))
        {
            return string.Create(CultureInfo.InvariantCulture, $"há {(int)t.TotalMinutes} min");
        }

        if (t < TimeSpan.FromDays(1))
        {
            return string.Create(CultureInfo.InvariantCulture, $"há {(int)t.TotalHours} h");
        }

        var days = (int)t.TotalDays;
        return days == 1 ? "há 1 dia" : string.Create(CultureInfo.InvariantCulture, $"há {days} dias");
    }

    // ─── argumentos ───────────────────────────────────────────────────────────────────────────

    /// <summary>Argumentos de <c>lembrar</c>.</summary>
    /// <param name="Query">Palavras do assunto (JSON <c>consulta</c>; vazio = as lembranças mais recentes).</param>
    /// <param name="About">Só as lembranças sobre esta pessoa (JSON <c>sobre</c>; nulo = todas).</param>
    public sealed record RecallArgs(
        [property: JsonPropertyName("consulta")] string Query,
        [property: JsonPropertyName("sobre")] string? About);

    /// <summary>Argumentos de <c>anotar</c>.</summary>
    /// <param name="Text">O que guardar (JSON <c>texto</c>).</param>
    /// <param name="Importance">De 0 a 1 (JSON <c>importancia</c>; nulo = 0.5).</param>
    /// <param name="About">Sobre quem (JSON <c>sobre</c>; vários separados por vírgula; nulo = ninguém em especial).</param>
    public sealed record NoteArgs(
        [property: JsonPropertyName("texto")] string Text,
        [property: JsonPropertyName("importancia")] double? Importance,
        [property: JsonPropertyName("sobre")] string? About);

    /// <summary>Argumentos de <c>guardar_fato</c>.</summary>
    /// <param name="Key">A chave (JSON <c>chave</c>; sem diferenciar maiúsculas).</param>
    /// <param name="Value">O valor (JSON <c>valor</c>): texto, número ou verdadeiro/falso.</param>
    public sealed record FactArgs(
        [property: JsonPropertyName("chave")] string Key,
        [property: JsonPropertyName("valor")] JsonElement Value);

    /// <summary>Argumentos de <c>opiniao</c>.</summary>
    /// <param name="Who">De quem (JSON <c>quem</c>; nome ou id, como nas relações).</param>
    /// <param name="Change">Quanto muda a afinidade (JSON <c>mudanca</c>; limitada a −0.3..0.3).</param>
    /// <param name="Reason">Por quê (JSON <c>motivo</c>; vira nota da relação).</param>
    public sealed record OpinionArgs(
        [property: JsonPropertyName("quem")] string Who,
        [property: JsonPropertyName("mudanca")] double Change,
        [property: JsonPropertyName("motivo")] string Reason);
}
