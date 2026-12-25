using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;

namespace ModBridge.Mcp;

/// <summary>Um arquivo de documentação (Markdown) para a busca.</summary>
/// <param name="Name">Nome mostrado (ex.: <c>GUIA.md</c>, <c>receitas/novo-evento.md</c>, <c>docs/SCRIPTS.md</c>).</param>
/// <param name="Text">Conteúdo.</param>
public sealed record DocFile(string Name, string Text);

/// <summary>Um trecho encontrado.</summary>
/// <param name="File">Arquivo.</param>
/// <param name="Section">Caminho dos títulos (ex.: <c>7. Catálogo de eventos › companion.interact</c>).</param>
/// <param name="Line">Linha do título da seção (1-based).</param>
/// <param name="Score">Relevância.</param>
/// <param name="Excerpt">Trecho.</param>
public sealed record DocHit(string File, string Section, int Line, double Score, string Excerpt);

/// <summary>
/// <c>buscar_documentacao</c>: busca por palavras (sem acento, sem diferenciar maiúsculas) nas seções Markdown de
/// <c>.modbridge/ai/</c> do projeto (guia, referência da API, jogo, receitas) ou, sem essa pasta, na documentação
/// embutida no ModBridge (os guias de <c>docs/</c>). Seção = um título e o texto até o próximo título.
/// </summary>
public static class DocumentationSearch
{
    /// <summary>Tamanho máximo de um trecho devolvido.</summary>
    public const int MaxExcerptChars = 900;

    private const int MaxFiles = 400;
    private const long MaxBytes = 16 * 1024 * 1024;

    private static readonly HashSet<string> s_stopWords = new(StringComparer.Ordinal)
    {
        "a", "o", "as", "os", "de", "da", "do", "das", "dos", "e", "em", "no", "na", "nos", "nas", "um", "uma", "uns",
        "umas", "para", "pra", "por", "com", "sem", "que", "como", "ao", "aos", "se", "ou", "mais", "eu", "ele", "isso",
        "qual", "quais", "onde", "quando", "the", "of", "to", "and", "in", "is", "how", "what",
    };

    private static readonly Lazy<IReadOnlyList<DocFile>> s_embedded = new(LoadEmbedded, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Documentação embutida no assembly (recursos <c>docs/...</c>).</summary>
    public static IReadOnlyList<DocFile> Embedded => s_embedded.Value;

    /// <summary>Os <c>.md</c> de uma pasta (recursivo), com o nome relativo a ela.</summary>
    public static IReadOnlyList<DocFile> LoadFolder(string directory)
    {
        var files = new List<DocFile>();
        if (!Directory.Exists(directory))
        {
            return files;
        }

        long total = 0;
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.md", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
            {
                if (files.Count >= MaxFiles || total > MaxBytes)
                {
                    break;
                }

                try
                {
                    var text = File.ReadAllText(path, Encoding.UTF8);
                    total += text.Length;
                    files.Add(new DocFile(Path.GetRelativePath(directory, path).Replace('\\', '/'), text));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return files;
    }

    /// <summary>Busca e devolve os <paramref name="max"/> trechos mais relevantes.</summary>
    public static IReadOnlyList<DocHit> Search(IEnumerable<DocFile> files, string query, int max)
    {
        ArgumentNullException.ThrowIfNull(files);
        var terms = Terms(query);
        if (terms.Count == 0 || max <= 0)
        {
            return [];
        }

        var sections = files.SelectMany(Split).ToList();
        if (sections.Count == 0)
        {
            return [];
        }

        // Frequência de documento (em quantas seções cada termo aparece) para pesar termos raros.
        var df = terms.ToDictionary(t => t, t => sections.Count(s => s.Normalized.Contains(t, StringComparison.Ordinal)), StringComparer.Ordinal);
        var phrase = Normalize(query).Trim();
        var hits = new List<(Section Section, double Score, string Rarest)>();
        foreach (var section in sections)
        {
            double score = 0;
            var matched = 0;
            string? rarest = null;
            var rarestDf = int.MaxValue;
            foreach (var term in terms)
            {
                var count = CountOccurrences(section.Normalized, term, 20);
                if (count == 0)
                {
                    continue;
                }

                matched++;
                var idf = Math.Log(1 + ((double)sections.Count / (1 + df[term])));
                score += (1 + Math.Log(count)) * idf;
                if (section.NormalizedHeading.Contains(term, StringComparison.Ordinal))
                {
                    score += 3 * idf;
                }

                if (df[term] < rarestDf)
                {
                    rarestDf = df[term];
                    rarest = term;
                }
            }

            if (matched == 0 || rarest is null)
            {
                continue;
            }

            score *= 0.4 + (0.6 * matched / terms.Count);
            if (terms.Count > 1 && phrase.Length > 3 && section.Normalized.Contains(phrase, StringComparison.Ordinal))
            {
                score += 5;
            }

            hits.Add((section, score, rarest));
        }

        return hits
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.Section.File, StringComparer.OrdinalIgnoreCase)
            .ThenBy(h => h.Section.Line)
            .Take(max)
            .Select(h => new DocHit(h.Section.File, h.Section.Path, h.Section.Line, Math.Round(h.Score, 2), Excerpt(h.Section, h.Rarest)))
            .ToList();
    }

    /// <summary>Resultado da ferramenta.</summary>
    public static JsonObject ToJson(string source, string query, IReadOnlyList<DocHit> hits, int filesSearched)
    {
        var list = new JsonArray();
        foreach (var hit in hits)
        {
            list.Add(new JsonObject
            {
                ["arquivo"] = hit.File,
                ["secao"] = hit.Section,
                ["linha"] = hit.Line,
                ["trecho"] = hit.Excerpt,
            });
        }

        var result = new JsonObject
        {
            ["consulta"] = query,
            ["fonte"] = source,
            ["arquivosPesquisados"] = filesSearched,
            ["resultados"] = list,
        };
        if (hits.Count == 0)
        {
            result["dica"] = "Nada encontrado: tente outras palavras (nome do tipo/método, do evento ou da pasta), em português ou como está no código.";
        }

        return result;
    }

    /// <summary>Minúsculas e sem acentos.</summary>
    public static string Normalize(string text)
    {
        var decomposed = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch);
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Termos da consulta: palavras (mantém <c>.</c>, <c>_</c> e <c>!</c> dentro), sem palavras vazias; com as partes de nomes pontuados.</summary>
    public static IReadOnlyList<string> Terms(string query)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(query))
        {
            return result;
        }

        var current = new StringBuilder();
        void Flush()
        {
            var word = current.ToString().Trim('.', '_', '!');
            current.Clear();
            if (word.Length < 2 || s_stopWords.Contains(word))
            {
                return;
            }

            if (!result.Contains(word))
            {
                result.Add(word);
            }

            if (word.Contains('.', StringComparison.Ordinal))
            {
                foreach (var part in word.Split('.', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (part.Length >= 3 && !s_stopWords.Contains(part) && !result.Contains(part))
                    {
                        result.Add(part);
                    }
                }
            }
        }

        foreach (var ch in Normalize(query))
        {
            if (char.IsLetterOrDigit(ch) || ch is '.' or '_' or '!')
            {
                current.Append(ch);
            }
            else
            {
                Flush();
            }
        }

        Flush();
        return result.Take(12).ToList();
    }

    private static int CountOccurrences(string text, string term, int cap)
    {
        var count = 0;
        var index = 0;
        while (count < cap && (index = text.IndexOf(term, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += term.Length;
        }

        return count;
    }

    private static IEnumerable<Section> Split(DocFile file)
    {
        var lines = file.Text.ReplaceLineEndings("\n").Split('\n');
        var headings = new string?[7];
        var inFence = false;
        var start = 0;
        string path = file.Name;
        var headingLine = 1;
        for (var i = 0; i <= lines.Length; i++)
        {
            var atEnd = i == lines.Length;
            var line = atEnd ? string.Empty : lines[i];
            var trimmed = line.TrimStart();
            if (!atEnd && (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal)))
            {
                inFence = !inFence;
            }

            var level = !atEnd && !inFence ? HeadingLevel(line) : 0;
            if (atEnd || level > 0)
            {
                if (i > start)
                {
                    var body = string.Join('\n', lines, start, i - start).Trim();
                    if (body.Length > 0)
                    {
                        yield return new Section(file.Name, path, headingLine, body, Normalize(body), Normalize(path));
                    }
                }

                if (atEnd)
                {
                    yield break;
                }

                headings[level] = line.TrimStart('#', ' ').Trim();
                for (var l = level + 1; l < headings.Length; l++)
                {
                    headings[l] = null;
                }

                path = string.Join(" › ", headings.Where(h => !string.IsNullOrEmpty(h)));
                start = i;
                headingLine = i + 1;
            }
        }
    }

    private static int HeadingLevel(string line)
    {
        var level = 0;
        while (level < line.Length && line[level] == '#')
        {
            level++;
        }

        return level is >= 1 and <= 6 && level < line.Length && line[level] == ' ' ? level : 0;
    }

    private static string Excerpt(Section section, string rarest)
    {
        var body = section.Body;
        if (body.Length <= MaxExcerptChars)
        {
            return body;
        }

        // Janela em volta da primeira linha com o termo mais raro (o título fica no campo "secao").
        var lines = body.Split('\n');
        var hitLine = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            if (Normalize(lines[i]).Contains(rarest, StringComparison.Ordinal))
            {
                hitLine = i;
                break;
            }
        }

        var from = Math.Max(0, hitLine - 2);
        var sb = new StringBuilder();
        if (from > 0)
        {
            sb.Append("…\n");
        }

        for (var i = from; i < lines.Length && sb.Length < MaxExcerptChars; i++)
        {
            sb.Append(lines[i]).Append('\n');
        }

        var text = sb.ToString().TrimEnd();
        return text.Length > MaxExcerptChars ? text[..MaxExcerptChars].TrimEnd() + " …" : text;
    }

    private static IReadOnlyList<DocFile> LoadEmbedded()
    {
        var assembly = typeof(DocumentationSearch).Assembly;
        var files = new List<DocFile>();
        foreach (var name in assembly.GetManifestResourceNames().Order(StringComparer.OrdinalIgnoreCase))
        {
            var normalized = name.Replace('\\', '/');
            if (!normalized.StartsWith("docs/", StringComparison.Ordinal) || !normalized.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null)
            {
                continue;
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            files.Add(new DocFile(normalized, reader.ReadToEnd()));
        }

        return files;
    }

    private sealed record Section(string File, string Path, int Line, string Body, string Normalized, string NormalizedHeading);
}
