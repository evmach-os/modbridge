using System.Globalization;
using System.Text.RegularExpressions;

namespace ModBridge.Runtime.Speaking;

/// <summary>Números, medidas e siglas por extenso, em pt-BR: a voz lê "20 m" e "NPC" melhor assim. Só para a voz, nunca no texto do jogo.</summary>
internal static partial class SpokenText
{
    private static readonly string[] Units =
    [
        "zero", "um", "dois", "três", "quatro", "cinco", "seis", "sete", "oito", "nove", "dez", "onze", "doze", "treze", "catorze", "quinze",
        "dezesseis", "dezessete", "dezoito", "dezenove",
    ];

    private static readonly string[] Tens = ["", "", "vinte", "trinta", "quarenta", "cinquenta", "sessenta", "setenta", "oitenta", "noventa"];

    private static readonly string[] Hundreds =
        ["", "cento", "duzentos", "trezentos", "quatrocentos", "quinhentos", "seiscentos", "setecentos", "oitocentos", "novecentos"];

    private static readonly Dictionary<char, string> Letters = new()
    {
        ['A'] = "á", ['B'] = "bê", ['C'] = "cê", ['D'] = "dê", ['E'] = "é", ['F'] = "efe", ['G'] = "gê", ['H'] = "agá", ['I'] = "i", ['J'] = "jota",
        ['K'] = "cá", ['L'] = "ele", ['M'] = "eme", ['N'] = "ene", ['O'] = "ó", ['P'] = "pê", ['Q'] = "quê", ['R'] = "erre", ['S'] = "esse",
        ['T'] = "tê", ['U'] = "u", ['V'] = "vê", ['W'] = "dáblio", ['X'] = "xis", ['Y'] = "ípsilon", ['Z'] = "zê",
    };

    /// <summary>Unidade → singular, plural e se é feminina.</summary>
    private static readonly Dictionary<string, (string One, string Many, bool Feminine)> Measures = new(StringComparer.Ordinal)
    {
        ["m"] = ("metro", "metros", false), ["km"] = ("quilômetro", "quilômetros", false), ["kg"] = ("quilo", "quilos", false),
        ["s"] = ("segundo", "segundos", false), ["min"] = ("minuto", "minutos", false), ["h"] = ("hora", "horas", true), ["%"] = ("por cento", "por cento", false),
    };

    public static string Portuguese(string text)
    {
        text = Clock().Replace(text, m => $"{Number(long.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture), true)}"
            + (m.Groups["m"].Value == "00" ? " horas" : $" e {Number(long.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture), false)}"));
        text = Amount().Replace(text, m =>
        {
            var digits = m.Groups["n"].Value.Replace(".", "", StringComparison.Ordinal);
            if (digits.Length > 9)
            {
                return m.Value;
            }

            var value = long.Parse(digits, CultureInfo.InvariantCulture);
            var fraction = m.Groups["f"].Value;
            var unit = m.Groups["u"].Value;
            var next = m.Groups["next"].Value;
            var measure = unit.Length > 0 ? Measures[unit] : default;
            var spoken = (m.Groups["neg"].Success ? "menos " : "") + Number(value, unit.Length > 0 ? measure.Feminine : IsFeminine(next));
            if (fraction.Length > 0)
            {
                // "0,05" → "zero vírgula zero cinco"
                var zeros = fraction.Length - fraction.TrimStart('0').Length;
                spoken += " vírgula " + string.Concat(Enumerable.Repeat("zero ", Math.Min(zeros, fraction.Length - 1)))
                    + Number(long.Parse(fraction, CultureInfo.InvariantCulture), false);
            }

            return spoken + (unit.Length == 0 ? "" : " " + (value == 1 && fraction.Length == 0 ? measure.One : measure.Many));
        });
        return Acronym().Replace(text, m => m.Value is "IA" or "XP" or "HP" or "PV" or "PC" || !m.Value.Any("AEIOU".Contains)
            ? string.Join(' ', m.Value.Select(c => Letters[c]))
            : m.Value);
    }

    /// <summary>"3 tochas" → "três", "2 pedras" → "duas". Na dúvida, masculino.</summary>
    private static bool IsFeminine(string next)
    {
        var word = next.ToLowerInvariant();
        return word is "vez" or "vezes" or "flor" or "flores" or "poções" or "poção" or "missões" or "missão" or "noites" or "noite"
            || ((word.EndsWith('a') || word.EndsWith("as", StringComparison.Ordinal))
                && word is not ("dia" or "dias" or "mapa" or "mapas" or "problema" or "problemas" or "para" or "pra" or "da" or "das" or "na" or "nas" or "a" or "as" or "mas"));
    }

    internal static string Number(long value, bool feminine)
    {
        if (value >= 1_000_000)
        {
            var millions = value / 1_000_000;
            return Join($"{Number(millions, false)} {(millions == 1 ? "milhão" : "milhões")}", value % 1_000_000, feminine);
        }

        if (value >= 1000)
        {
            return Join(value / 1000 == 1 ? "mil" : $"{Number(value / 1000, feminine)} mil", value % 1000, feminine);
        }

        if (value == 100)
        {
            return "cem";
        }

        if (value > 100)
        {
            var hundreds = Hundreds[value / 100];
            hundreds = feminine && value >= 200 ? hundreds[..^2] + "as" : hundreds;
            return value % 100 == 0 ? hundreds : $"{hundreds} e {Number(value % 100, feminine)}";
        }

        if (value >= 20)
        {
            return value % 10 == 0 ? Tens[value / 10] : $"{Tens[value / 10]} e {Number(value % 10, feminine)}";
        }

        return feminine && value == 1 ? "uma" : feminine && value == 2 ? "duas" : Units[value];
    }

    // "mil e cem", "mil e vinte", mas "mil duzentos e dez".
    private static string Join(string head, long rest, bool feminine) =>
        rest == 0 ? head : head + (rest <= 100 || (rest < 1000 && rest % 100 == 0) ? " e " : " ") + Number(rest, feminine);

    [GeneratedRegex(@"(?<![\d:.,])(?<h>[01]?\d|2[0-3]):(?<m>[0-5]\d)(?![\d:])")]
    private static partial Regex Clock();

    [GeneratedRegex(@"(?<![\p{L}\d.,])(?:(?<neg>-)|[x×])?(?<n>\d{1,3}(?:\.\d{3})+|\d+)(?:,(?<f>\d{1,3}))?(?:\s?(?<u>km|kg|min|m|s|h|%)(?![\p{L}\d]))?(?![\p{L}\d])(?=\s+(?<next>\p{L}+))?")]
    private static partial Regex Amount();

    [GeneratedRegex(@"(?<![\p{L}\d])[A-Z]{2,4}(?![\p{L}\d])")]
    private static partial Regex Acronym();
}
