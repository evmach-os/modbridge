using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ModBridge.Memory;

/// <summary>Texto da memória: palavras para busca (sem acento, sem maiúsculas, sem palavras vazias) e formatação pt-BR.</summary>
internal static class MemoryText
{
    /// <summary>Palavras vazias do português (já sem acento), ignoradas na busca.</summary>
    private static readonly HashSet<string> s_stopWords = new(StringComparer.Ordinal)
    {
        "a", "o", "as", "os", "um", "uma", "uns", "umas",
        "de", "do", "da", "dos", "das", "dum", "duma", "em", "no", "na", "nos", "nas", "num", "numa",
        "por", "pelo", "pela", "pelos", "pelas", "para", "pra", "pro", "pras", "pros", "com", "sem", "sob", "sobre",
        "ate", "apos", "entre", "contra", "desde", "ao", "aos",
        "e", "ou", "mas", "nem", "que", "se", "porque", "pois", "como", "quando", "onde", "qual", "quais", "quem",
        "eu", "tu", "ele", "ela", "vos", "eles", "elas", "voce", "voces", "me", "te", "lhe", "lhes", "mim", "ti", "comigo",
        "meu", "minha", "meus", "minhas", "teu", "tua", "teus", "tuas", "seu", "sua", "seus", "suas",
        "nosso", "nossa", "nossos", "nossas", "dele", "dela", "deles", "delas",
        "isso", "isto", "aquilo", "esse", "essa", "esses", "essas", "este", "esta", "estes", "estas",
        "aquele", "aquela", "aqueles", "aquelas",
        "foi", "era", "ser", "sao", "sou", "estar", "estava", "estao", "estou", "ter", "tem", "tinha", "tenho", "ha", "houve",
        "vai", "vou", "fui", "fez", "faz",
        "nao", "sim", "ja", "muito", "muita", "muitos", "muitas", "mais", "menos", "tao", "entao", "tambem", "so", "ainda",
        "la", "ai", "aqui", "ali", "cada", "todo", "toda", "todos", "todas", "tudo", "nada", "algo", "algum", "alguma",
        "outro", "outra", "bem", "agora", "hoje",
        "lembra", "lembro", "lembrar", "lembrou", "lembrava", "sabe", "sei", "acha", "acho",
    };

    /// <summary>Minúsculas, sem acentos (ç → c, ã → a...).</summary>
    public static string Normalize(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Palavras normalizadas (letras e dígitos; ignora palavras de uma letra que não sejam números).</summary>
    public static List<string> Tokens(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        var normalized = Normalize(text);
        var start = -1;
        for (var i = 0; i <= normalized.Length; i++)
        {
            var isWord = i < normalized.Length && char.IsLetterOrDigit(normalized[i]);
            if (isWord)
            {
                if (start < 0)
                {
                    start = i;
                }

                continue;
            }

            if (start >= 0)
            {
                var token = normalized[start..i];
                if (token.Length >= 2 || char.IsDigit(token[0]))
                {
                    result.Add(token);
                }

                start = -1;
            }
        }

        return result;
    }

    /// <summary>Palavras de busca: <see cref="Tokens"/> sem as palavras vazias, sem repetição.</summary>
    public static List<string> Keywords(string? text)
    {
        var result = new List<string>();
        foreach (var token in Tokens(text))
        {
            if (!s_stopWords.Contains(token) && !result.Contains(token))
            {
                result.Add(token);
            }
        }

        return result;
    }

    /// <summary>
    /// Quanto do texto casa com as palavras da busca (0 a 1): palavra igual vale 1; mesma raiz (ex.: <c>pedra</c> ×
    /// <c>pedras</c>, <c>construir</c> × <c>construiu</c>) vale 0,8.
    /// </summary>
    public static double Relevance(IReadOnlyList<string> keywords, IReadOnlyList<string> tokens)
    {
        if (keywords.Count == 0 || tokens.Count == 0)
        {
            return 0;
        }

        double sum = 0;
        foreach (var keyword in keywords)
        {
            double best = 0;
            foreach (var token in tokens)
            {
                if (string.Equals(keyword, token, StringComparison.Ordinal))
                {
                    best = 1;
                    break;
                }

                if (best < 0.8 && SameRoot(keyword, token))
                {
                    best = 0.8;
                }
            }

            sum += best;
        }

        return sum / keywords.Count;
    }

    /// <summary>Raiz parecida: as duas com 4+ letras e prefixo comum de pelo menos max(4, menor − 2).</summary>
    public static bool SameRoot(string a, string b)
    {
        if (a.Length < 4 || b.Length < 4)
        {
            return false;
        }

        var shorter = Math.Min(a.Length, b.Length);
        var common = 0;
        while (common < shorter && a[common] == b[common])
        {
            common++;
        }

        return common >= Math.Max(4, shorter - 2);
    }

    /// <summary>Texto opcional limpo (nulo se vazio).</summary>
    public static string? CleanOptional(string? value, int maxLength = 200)
    {
        var clean = value?.Trim();
        if (string.IsNullOrEmpty(clean))
        {
            return null;
        }

        return clean.Length > maxLength ? clean[..maxLength] : clean;
    }

    /// <summary>Lista de nomes limpa: sem vazios, sem repetição (maiúsculas não contam), no máximo 16.</summary>
    public static IReadOnlyList<string> CleanList(IEnumerable<string>? values)
    {
        if (values is null)
        {
            return [];
        }

        var result = new List<string>();
        foreach (var value in values)
        {
            var clean = CleanOptional(value, MemoryNames.MaxLength);
            if (clean is not null && !result.Contains(clean, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(clean);
                if (result.Count >= 16)
                {
                    break;
                }
            }
        }

        return result.ToArray();
    }

    /// <summary>Corta com reticências.</summary>
    public static string Truncate(string text, int max) =>
        text.Length <= max ? text : string.Concat(text.AsSpan(0, Math.Max(0, max - 1)).TrimEnd(), "…");

    /// <summary>Data curta no fuso local: <c>20/12 14:30</c>.</summary>
    public static string ShortDate(DateTimeOffset time, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(time, zone).ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Afinidade com sinal e vírgula: <c>+0,40</c>, <c>-0,25</c>, <c>0,00</c>.</summary>
    public static string Affinity(double value) =>
        value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture).Replace('.', ',');

    /// <summary>Afinidade em palavras.</summary>
    public static string Feeling(double affinity) => affinity switch
    {
        >= 0.6 => "gosta muito",
        >= 0.2 => "gosta",
        > -0.2 => "neutro",
        > -0.6 => "não gosta",
        _ => "detesta",
    };

    /// <summary>"nenhum encontro", "1 encontro", "3 encontros".</summary>
    public static string Meetings(int count) => count switch
    {
        <= 0 => "nenhum encontro",
        1 => "1 encontro",
        _ => count.ToString(CultureInfo.InvariantCulture) + " encontros",
    };

    /// <summary>Valor de um fato para texto: texto puro, número, sim/não, ou JSON compacto (cortado).</summary>
    public static string FormatValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => Truncate(value.GetString() ?? string.Empty, 160),
        JsonValueKind.True => "sim",
        JsonValueKind.False => "não",
        JsonValueKind.Null or JsonValueKind.Undefined => "(vazio)",
        _ => Truncate(value.GetRawText(), 160),
    };
}
