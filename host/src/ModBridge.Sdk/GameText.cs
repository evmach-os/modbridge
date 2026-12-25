using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ModBridge.Sdk;

/// <summary>
/// Texto que vem do jogo (nome de missão, objetivo, legenda), pronto para falar, guardar ou mandar à IA: sem as marcas
/// que o jogo troca na tela (<c>&lt;Alias=...&gt;</c>, <c>&lt;Global=...&gt;</c>), sem HTML e sem letra perdida. O nome próprio
/// fica como o jogo escreve.
/// </summary>
public static partial class GameText
{
    // U+FFFD: byte que não era UTF-8 e já se perdeu no caminho.
    private const char Lost = '\uFFFD';

    /// <summary>
    /// O texto limpo; nulo = vazio, ou estragado demais para ler. As marcas não resolvidas pelo jogo viram "alguém", "um
    /// lugar" ou "alguns", conforme o que dizem ser.
    /// </summary>
    public static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var line = Marks().Replace(text, m => Spoken(m.Groups["kind"].Value, m.Groups["what"].Value));
        line = Tags().Replace(line, " ");
        line = Spaces().Replace(line, " ").Trim();
        line = SpaceBeforeMark().Replace(line, "$1");
        return line.Contains(Lost, StringComparison.Ordinal) || !line.Any(char.IsLetterOrDigit) ? null : line;
    }

    /// <summary>
    /// O nome visível de uma coisa do jogo, ou nulo quando ela não tem um: vazio, igual ao identificador
    /// (<paramref name="id"/>) ou com cara de identificador (<c>Skyrim.esm|0x01A2B3</c>, <c>MQ101</c>).
    /// </summary>
    public static string? Title(string? name, string? id = null)
    {
        var title = Clean(name);
        return title is null || string.Equals(title, id?.Trim(), StringComparison.OrdinalIgnoreCase) || Identifier().IsMatch(title) ? null : title;
    }

    /// <summary>Para comparar: sem acento, minúsculas, só letras e números separados por um espaço.</summary>
    public static string Fold(string? text)
    {
        var sb = new StringBuilder();
        foreach (var c in (text ?? string.Empty).Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
            else if (c is not ('\'' or '’') && sb.Length > 0 && sb[^1] != ' ')
            {
                sb.Append(' ');
            }
        }

        // O "ł" polonês não se decompõe em letra + acento.
        return sb.ToString().Trim().Replace('ł', 'l').Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// O item cujo nome mais se parece com <paramref name="wanted"/>: igual, começa com, contém, todas as palavras ou um erro
    /// pequeno de digitação ou de transcrição. Nulo = nenhum parecido.
    /// </summary>
    public static T? BestMatch<T>(IEnumerable<T> items, Func<T, string> name, string? wanted)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(name);
        var key = Fold(wanted);
        if (key.Length == 0)
        {
            return null;
        }

        T? best = null;
        var bestScore = 0.0;
        foreach (var item in items)
        {
            var score = Score(Fold(name(item)), key);
            if (score > bestScore)
            {
                (best, bestScore) = (item, score);
            }
        }

        return best;
    }

    private static double Score(string name, string key)
    {
        if (name.Length == 0)
        {
            return 0;
        }

        if (name == key)
        {
            return 1;
        }

        // Um pedaço muito curto ("a") estaria em todo nome; em escrita sem espaço (japonês), duas letras já dizem algo.
        var enough = key.Length >= (key[0] > '\u2E80' ? 2 : 3);
        if (enough && name.StartsWith(key, StringComparison.Ordinal))
        {
            return 0.95;
        }

        if (enough && name.Contains(key, StringComparison.Ordinal))
        {
            return 0.9;
        }

        var words = key.Split(' ').Where(w => w.Length > 2).ToArray();
        if (words.Length > 0 && words.All(w => name.Contains(w, StringComparison.Ordinal)))
        {
            return 0.85;
        }

        var likeness = 1 - (Distance(name, key) / (double)Math.Max(name.Length, key.Length));
        return likeness >= 0.75 ? likeness * 0.8 : 0;
    }

    // Distância de edição (Levenshtein), numa linha só.
    private static int Distance(string a, string b)
    {
        var row = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            row[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }

        return row[b.Length];
    }

    private static string Spoken(string kind, string what)
    {
        if (kind.StartsWith("Global", StringComparison.OrdinalIgnoreCase))
        {
            return "alguns";
        }

        return Place().IsMatch(what) ? "um lugar" : Thing().IsMatch(what) ? "um item" : "alguém";
    }

    // <Alias=X>, <Alias.ShortName=X>, <Global=X>, <Global.Hour12=X>.
    [GeneratedRegex(@"<\s*(?<kind>(?:Alias|Global)[\w.]*)\s*=\s*(?<what>[^<>]*)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Marks();

    [GeneratedRegex(@"</?[A-Za-z][^<>]*>|\[pagebreak\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    [GeneratedRegex(@" ([.,;:!?])", RegexOptions.CultureInvariant)]
    private static partial Regex SpaceBeforeMark();

    [GeneratedRegex(@"location|dungeon|\bloc|loc\b|hold|city|town|cave|place|camp|house|\binn\b|marker|destination", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Place();

    [GeneratedRegex(@"item|weapon|book|sword|artifact|letter|note|key\b|treasure|object|reward|ingredient|gem", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Thing();

    // "Skyrim.esm|0x01A2B3", "0x01A2B3", "MQ101", "DLC1VQ01_Misc": sem espaço e com jeito de código.
    [GeneratedRegex(@"\.es[mpl]\s*\||^0x[0-9a-f]+$|^(?=\S*[\d_])[A-Z][A-Za-z]*[\d_][\w]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();
}
