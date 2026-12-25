namespace ModBridge.Authoring.Coding;

/// <summary>Uma linha do diff.</summary>
/// <param name="Kind"><c>same</c>, <c>add</c>, <c>del</c> ou <c>gap</c> (linhas iguais omitidas).</param>
/// <param name="OldLine">Linha no texto antigo (nula em <c>add</c>/<c>gap</c>).</param>
/// <param name="NewLine">Linha no texto novo (nula em <c>del</c>/<c>gap</c>).</param>
/// <param name="Text">O texto da linha (em <c>gap</c>, quantas linhas foram omitidas).</param>
public sealed record DiffLine(string Kind, int? OldLine, int? NewLine, string Text);

/// <summary>Diff por linhas (maior subsequência comum, com o começo e o fim iguais cortados antes).</summary>
public static class TextDiff
{
    private const int MaxCells = 4_000_000;

    /// <summary>As diferenças, com <paramref name="context"/> linhas iguais em volta de cada mudança.</summary>
    public static IReadOnlyList<DiffLine> Compute(string? before, string after, int context = 3)
    {
        var a = Lines(before);
        var b = Lines(after);
        var start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start])
        {
            start++;
        }

        var endA = a.Length;
        var endB = b.Length;
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1])
        {
            endA--;
            endB--;
        }

        var all = new List<DiffLine>();
        for (var i = 0; i < start; i++)
        {
            all.Add(new DiffLine("same", i + 1, i + 1, a[i]));
        }

        Middle(a, b, start, endA, endB, all);
        for (var i = 0; endA + i < a.Length; i++)
        {
            all.Add(new DiffLine("same", endA + i + 1, endB + i + 1, a[endA + i]));
        }

        return Collapse(all, context);
    }

    private static void Middle(string[] a, string[] b, int start, int endA, int endB, List<DiffLine> output)
    {
        var n = endA - start;
        var m = endB - start;
        int i = 0, j = 0;
        if ((long)n * m <= MaxCells)
        {
            var lcs = new int[n + 1, m + 1];
            for (var x = n - 1; x >= 0; x--)
            {
                for (var y = m - 1; y >= 0; y--)
                {
                    lcs[x, y] = a[start + x] == b[start + y] ? lcs[x + 1, y + 1] + 1 : Math.Max(lcs[x + 1, y], lcs[x, y + 1]);
                }
            }

            while (i < n && j < m)
            {
                if (a[start + i] == b[start + j])
                {
                    output.Add(new DiffLine("same", start + i + 1, start + j + 1, a[start + i]));
                    i++;
                    j++;
                }
                else if (lcs[i + 1, j] >= lcs[i, j + 1])
                {
                    output.Add(new DiffLine("del", start + i + 1, null, a[start + i++]));
                }
                else
                {
                    output.Add(new DiffLine("add", null, start + j + 1, b[start + j++]));
                }
            }
        }

        // O que sobrou (ou tudo, num arquivo grande demais para a tabela): sai o antigo, entra o novo.
        for (; i < n; i++)
        {
            output.Add(new DiffLine("del", start + i + 1, null, a[start + i]));
        }

        for (; j < m; j++)
        {
            output.Add(new DiffLine("add", null, start + j + 1, b[start + j]));
        }
    }

    private static List<DiffLine> Collapse(List<DiffLine> all, int context)
    {
        var keep = new bool[all.Count];
        for (var i = 0; i < all.Count; i++)
        {
            if (all[i].Kind != "same")
            {
                for (var k = Math.Max(0, i - context); k <= Math.Min(all.Count - 1, i + context); k++)
                {
                    keep[k] = true;
                }
            }
        }

        var result = new List<DiffLine>();
        var hidden = 0;
        for (var i = 0; i <= all.Count; i++)
        {
            if (i < all.Count && !keep[i])
            {
                hidden++;
                continue;
            }

            if (hidden > 0)
            {
                result.Add(new DiffLine("gap", null, null, $"{hidden} linha(s) sem mudança"));
                hidden = 0;
            }

            if (i < all.Count)
            {
                result.Add(all[i]);
            }
        }

        return result.Any(l => l.Kind is "add" or "del") ? result : [];
    }

    private static string[] Lines(string? text) =>
        string.IsNullOrEmpty(text) ? [] : text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
}
