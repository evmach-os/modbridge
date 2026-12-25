using System.Globalization;

namespace ModBridge.Installers;

/// <summary>
/// Comparação simples de versões em texto (<c>0.20.1</c>, <c>0.1.0+build.3</c>, <c>1.2.0-SNAPSHOT</c>):
/// compara as partes numéricas iniciais; com números iguais, uma versão sem sufixo de pré-lançamento
/// (<c>-algo</c>) vence uma com sufixo.
/// </summary>
internal static class VersionText
{
    /// <summary>Lê as partes numéricas do começo (para no primeiro trecho não numérico).</summary>
    public static bool TryParseNumbers(string? text, out int[] parts)
    {
        parts = [];
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var core = text.Trim();
        if (core.StartsWith('v') || core.StartsWith('V'))
        {
            core = core[1..];
        }

        var cut = core.IndexOfAny(['-', '+', ' ']);
        if (cut >= 0)
        {
            core = core[..cut];
        }

        var list = new List<int>();
        foreach (var piece in core.Split('.'))
        {
            if (!int.TryParse(piece, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                break;
            }

            list.Add(n);
        }

        if (list.Count == 0)
        {
            return false;
        }

        parts = [.. list];
        return true;
    }

    /// <summary>
    /// Compara duas versões. Texto que não começa com número fica abaixo de qualquer versão numérica;
    /// dois textos não numéricos comparam como texto (ordinal, sem caixa).
    /// </summary>
    public static int Compare(string? a, string? b)
    {
        var okA = TryParseNumbers(a, out var pa);
        var okB = TryParseNumbers(b, out var pb);
        if (!okA || !okB)
        {
            if (okA)
            {
                return 1;
            }

            if (okB)
            {
                return -1;
            }

            return string.Compare(a ?? string.Empty, b ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        var len = Math.Max(pa.Length, pb.Length);
        for (var i = 0; i < len; i++)
        {
            var x = i < pa.Length ? pa[i] : 0;
            var y = i < pb.Length ? pb[i] : 0;
            if (x != y)
            {
                return x.CompareTo(y);
            }
        }

        var preA = IsPreRelease(a!);
        var preB = IsPreRelease(b!);
        if (preA != preB)
        {
            return preA ? -1 : 1;
        }

        return 0;
    }

    /// <summary><paramref name="version"/> é pelo menos <paramref name="minimum"/>?</summary>
    public static bool AtLeast(string? version, string minimum) => Compare(version, minimum) >= 0;

    private static bool IsPreRelease(string text)
    {
        var t = text.Trim();
        var plus = t.IndexOf('+');
        if (plus >= 0)
        {
            t = t[..plus];
        }

        return t.Contains('-');
    }
}
