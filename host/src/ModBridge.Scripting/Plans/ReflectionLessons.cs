using System.Globalization;
using System.Text;
using ModBridge.Memory;

namespace ModBridge.Scripting;

/// <summary>
/// Lições do nível 4 (NIVEL-4-E-PLANOS §9.2): o campo <c>licao</c> da reflexão vira uma lembrança na memória
/// <b>global</b> do personagem (tipo <c>licao</c>, importância 0,7, origem <c>refletir</c>), no máximo
/// <see cref="Max"/> (as mais velhas saem). Entram no pedido do nível 4 e podem entrar no do nível 3:
/// <code>
/// p.Note("Lições", ReflectionLessons.Describe(ctx.Memory("Parceiro", global: true)));
/// </code>
/// </summary>
public static class ReflectionLessons
{
    /// <summary>Tipo das lembranças.</summary>
    public const string Kind = "licao";

    /// <summary>Origem das lembranças.</summary>
    public const string Source = "refletir";

    /// <summary>Quantas lições ficam (as mais velhas saem).</summary>
    public const int Max = 30;

    /// <summary>Importância das lições.</summary>
    public const double Importance = 0.7;

    /// <summary>Tamanho máximo de uma lição.</summary>
    public const int MaxLength = 300;

    /// <summary>As lições, da mais nova para a mais velha.</summary>
    /// <param name="memory">A memória global do personagem (<c>ctx.Memory(nome, global: true)</c>).</param>
    /// <param name="max">Quantas no máximo.</param>
    public static IReadOnlyList<string> List(CharacterMemory memory, int max = Max)
    {
        ArgumentNullException.ThrowIfNull(memory);
        return Episodes(memory)
            .AsEnumerable()
            .Reverse()
            .Take(Math.Max(0, max))
            .Select(e => e.Text)
            .ToList();
    }

    /// <summary>
    /// <c>"Lições: a; b; c"</c> com as <paramref name="max"/> mais novas (vazio se não há nenhuma), para juntar ao pedido
    /// do nível 3 ou 4.
    /// </summary>
    public static string Describe(CharacterMemory memory, int max = 10)
    {
        var lessons = List(memory, max);
        return lessons.Count == 0 ? string.Empty : "Lições: " + string.Join("; ", lessons.Select(l => l.TrimEnd('.', ';', ' ')));
    }

    /// <summary>
    /// Grava uma lição (a mesma de novo só fica mais nova) e corta para <see cref="Max"/>. Nulo se o texto está vazio.
    /// </summary>
    public static MemoryEpisode? Add(CharacterMemory memory, string? lesson)
    {
        ArgumentNullException.ThrowIfNull(memory);
        var clean = Clean(lesson);
        if (clean.Length == 0)
        {
            return null;
        }

        var key = Normalize(clean);
        foreach (var old in Episodes(memory).Where(e => Normalize(e.Text) == key))
        {
            memory.Forget(old.Id);
        }

        var episode = memory.Remember(clean, kind: Kind, importance: Importance, source: Source);
        var all = Episodes(memory);
        foreach (var extra in all.Take(Math.Max(0, all.Count - Max)))
        {
            memory.Forget(extra.Id);
        }

        return episode;
    }

    /// <summary>As lições guardadas, da mais velha para a mais nova.</summary>
    private static List<MemoryEpisode> Episodes(CharacterMemory memory) =>
        (memory.Snapshot().Episodes ?? [])
            .Where(e => string.Equals(e.Kind, Kind, StringComparison.Ordinal))
            .OrderBy(e => e.Time)
            .ThenBy(e => e.Id)
            .ToList();

    private static string Clean(string? text)
    {
        var clean = (text ?? string.Empty).ReplaceLineEndings(" ").Trim();
        while (clean.Contains("  ", StringComparison.Ordinal))
        {
            clean = clean.Replace("  ", " ", StringComparison.Ordinal);
        }

        return clean.Length <= MaxLength ? clean : clean[..MaxLength].TrimEnd() + "…";
    }

    /// <summary>Para comparar: sem acento, minúsculas, só letras e números.</summary>
    internal static string Normalize(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var space = false;
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                space = false;
            }
            else if (!space && sb.Length > 0)
            {
                sb.Append(' ');
                space = true;
            }
        }

        return sb.ToString().Trim();
    }
}
