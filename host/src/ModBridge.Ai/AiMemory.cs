using System.Globalization;
using System.Text;
using ModBridge.Memory;

namespace ModBridge.Ai;

/// <summary>
/// A IA local na memória persistente dos personagens (<see cref="CharacterMemory"/>): o resumo dos episódios antigos
/// quando a memória passa do teto (<see cref="MemoryOptions.MaxEpisodes"/>). O bloco da memória no pedido é
/// <see cref="AiRequest.WithMemory"/>; as ferramentas, <see cref="GameToolset.WithMemory"/>.
/// </summary>
/// <example>
/// <code>
/// var store = new MemoryStore(new MemoryOptions { Directory = pasta });
/// store.Options.Summarizer = AiMemory.CreateSummarizer(ambienteDeIa);   // sem motor: o store corta os mais antigos
/// </code>
/// </example>
public static class AiMemory
{
    /// <summary>A origem das chamadas de resumo no rastro (<see cref="AiCallRecord.Source"/>).</summary>
    public const string TraceSource = "memória";

    /// <summary>Tamanho máximo do resumo, em caracteres (o que passar é cortado no fim de uma frase).</summary>
    public const int MaxSummaryChars = 1200;

    /// <summary>Teto de tokens da resposta (~1200 caracteres em português, com folga).</summary>
    private const int SummaryTokens = 600;

    /// <summary>Maior trecho de um episódio no pedido.</summary>
    private const int MaxEpisodeChars = 300;

    /// <summary>Teto da lista de episódios no pedido (≈ 3 mil tokens); passou, ficam os mais importantes.</summary>
    private const int MaxEpisodesChars = 12_000;

    /// <summary>O system do resumo (substitui o do perfil: o resumo não fala como o personagem).</summary>
    internal const string SummarySystem =
        "Você resume a memória de longo prazo de um personagem de jogo. Escreva em português do Brasil, na terceira " +
        "pessoa, em texto corrido de até 1200 caracteres. Junte o resumo anterior com os episódios: mantenha nomes de " +
        "pessoas e lugares, combinados, promessas, dívidas, preferências e sentimentos; deixe de fora o que não importa. " +
        "Responda só com o resumo, sem título nem comentários.";

    /// <summary>Prazo mínimo do resumo: a lista de episódios é longa e o resumo roda em segundo plano.</summary>
    private static readonly TimeSpan MinTimeout = TimeSpan.FromMinutes(2);

    private static readonly char[] SentenceEnds = ['.', '!', '?', '…'];

    /// <summary>
    /// Um <see cref="MemorySummarizer"/> que pede ao motor-llm um resumo curto (pt-BR, terceira pessoa, até
    /// <see cref="MaxSummaryChars"/> caracteres, mantendo nomes, lugares e combinados) do resumo anterior + os episódios.
    /// </summary>
    /// <remarks>
    /// Usa o perfil <paramref name="profile"/> (nulo = o padrão do projeto, resolvido a cada resumo), com o system
    /// próprio do resumo, temperatura 0.2, sem raciocínio e prazo de pelo menos 2 minutos. Cada chamada vai ao rastro com
    /// a origem <see cref="TraceSource"/> e a marca <c>resumo de &lt;nome&gt;</c>. Sem motor, perfil desconhecido, prazo,
    /// limite ou resposta vazia → devolve nulo (aviso no log, no máximo 1/min) e o store corta os episódios mais antigos e
    /// menos importantes. Sem episódios → devolve o resumo anterior. Só o cancelamento de quem chamou passa adiante.
    /// </remarks>
    /// <param name="env">O ambiente de IA (motor, perfis, log e rastro).</param>
    /// <param name="profile">O perfil do resumo (nulo = o padrão do projeto).</param>
    public static MemorySummarizer CreateSummarizer(AiEnvironment env, string? profile = null)
    {
        ArgumentNullException.ThrowIfNull(env);
        var name = string.IsNullOrWhiteSpace(profile) ? null : profile.Trim();
        return (character, previous, episodes, ct) => SummarizeAsync(env, name, character, previous, episodes, ct);
    }

    /// <summary>O resumo pela IA; nulo quando a IA não resumiu (o store corta).</summary>
    private static async Task<string?> SummarizeAsync(
        AiEnvironment env,
        string? profile,
        string character,
        string? previous,
        IReadOnlyList<MemoryEpisode> episodes,
        CancellationToken ct)
    {
        var who = string.IsNullOrWhiteSpace(character) ? "o personagem" : character.Trim();
        var before = string.IsNullOrWhiteSpace(previous) ? null : previous.Trim();
        if (episodes is null || episodes.Count == 0)
        {
            return before;
        }

        try
        {
            var client = env.For(profile, TraceSource);
            var chosen = Choose(episodes, out var omitted);
            var list = string.Join("\n", chosen.Select(Line));
            if (omitted > 0)
            {
                list += string.Create(CultureInfo.InvariantCulture, $"\n(+{omitted} episódios menos importantes ficaram de fora)");
            }

            var request = client.Request()
                .WithSystem(SummarySystem)
                .WithContext("Personagem", who)
                .WithContext("Resumo anterior", before ?? "(nenhum)")
                .WithContext("Episódios, do mais antigo ao mais novo", list)
                .Prompt($"Escreva o novo resumo da memória de {who}, na terceira pessoa, em até {MaxSummaryChars} caracteres.")
                .MaxTokens(SummaryTokens)
                .Temperature(0.2f)
                .Think(false)
                .Tag("resumo de " + who);
            if (LongerTimeout(client) is { } timeout)
            {
                request.Timeout(timeout);
            }

            var summary = Clean(await request.AskAsync(ct).ConfigureAwait(false));
            if (summary.Length == 0)
            {
                env.WarnThrottled(TraceSource, "resumo", $"Memória: a IA devolveu um resumo vazio para {who}; os episódios mais antigos serão cortados.");
                return null;
            }

            env.Log.Debug($"Memória: {episodes.Count} episódios antigos de {who} resumidos pela IA ({summary.Length} caracteres).");
            return summary;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            env.WarnThrottled(
                TraceSource,
                "resumo",
                $"Memória: a IA não resumiu os episódios antigos de {who} ({e.Message}); os mais antigos e menos importantes serão cortados.");
            return null;
        }
    }

    /// <summary>O prazo do perfil, aumentado para <see cref="MinTimeout"/> quando é menor (nulo = deixar o do perfil).</summary>
    private static TimeSpan? LongerTimeout(AiClient client)
    {
        try
        {
            var timeout = client.Profile.Timeout;
            var limited = timeout > TimeSpan.Zero && timeout != System.Threading.Timeout.InfiniteTimeSpan;
            return limited && timeout < MinTimeout ? MinTimeout : null;
        }
        catch (AiException)
        {
            // perfil desconhecido: o envio falha com a mensagem certa (e vai ao rastro)
            return null;
        }
    }

    /// <summary>
    /// Os episódios que cabem no pedido (<see cref="MaxEpisodesChars"/>): todos, se couberem; senão os mais importantes
    /// (e, entre iguais, os mais novos). Sempre em ordem cronológica.
    /// </summary>
    internal static List<MemoryEpisode> Choose(IReadOnlyList<MemoryEpisode> episodes, out int omitted)
    {
        var ordered = episodes.OrderBy(e => e.Time).ThenBy(e => e.Id).ToList();
        if (ordered.Sum(e => Line(e).Length + 1) <= MaxEpisodesChars)
        {
            omitted = 0;
            return ordered;
        }

        var kept = new List<MemoryEpisode>();
        var used = 0;
        foreach (var e in ordered.OrderByDescending(e => e.Importance).ThenByDescending(e => e.Time))
        {
            var length = Line(e).Length + 1;
            if (used + length > MaxEpisodesChars)
            {
                continue;
            }

            kept.Add(e);
            used += length;
        }

        omitted = ordered.Count - kept.Count;
        return kept.OrderBy(e => e.Time).ThenBy(e => e.Id).ToList();
    }

    /// <summary>Ex.: <c>- [01/12/2026 14:30, dia 12 do jogo, sobre Alice, importância 0.8] Alice prometeu madeira.</c></summary>
    internal static string Line(MemoryEpisode e)
    {
        var sb = new StringBuilder("- [")
            .Append(e.Time.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));
        if (e.GameDay is { } day)
        {
            sb.Append(", dia ").Append(day.ToString(CultureInfo.InvariantCulture)).Append(" do jogo");
        }

        if (e.About is { Count: > 0 } about)
        {
            sb.Append(", sobre ").Append(string.Join(", ", about));
        }

        sb.Append(", importância ").Append(e.Importance.ToString("0.0#", CultureInfo.InvariantCulture)).Append("] ");
        var text = (e.Text ?? "").ReplaceLineEndings(" ").Trim();
        sb.Append(text.Length <= MaxEpisodeChars ? text : text[..(MaxEpisodeChars - 1)].TrimEnd() + "…");
        return sb.ToString();
    }

    /// <summary>
    /// A resposta limpa: sem rótulo ("Resumo:") nem aspas em volta, e com até <see cref="MaxSummaryChars"/> caracteres
    /// (corta no fim da última frase que cabe; sem frase, corta e termina em "…").
    /// </summary>
    internal static string Clean(string? text)
    {
        var s = (text ?? "").Trim();
        foreach (var label in new[] { "**Resumo:**", "Novo resumo:", "Resumo:" })
        {
            if (s.StartsWith(label, StringComparison.OrdinalIgnoreCase))
            {
                s = s[label.Length..].Trim();
                break;
            }
        }

        s = s.Trim('"', '“', '”').Trim();
        if (s.Length <= MaxSummaryChars)
        {
            return s;
        }

        var limit = MaxSummaryChars - 1;
        var end = s.LastIndexOfAny(SentenceEnds, limit - 1);
        return end >= MaxSummaryChars / 2 ? s[..(end + 1)] : s[..limit].TrimEnd() + "…";
    }
}
