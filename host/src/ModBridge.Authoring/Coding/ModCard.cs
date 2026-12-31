using System.Globalization;
using System.Text;
using ModBridge.Installers;

namespace ModBridge.Authoring.Coding;

/// <summary>Uma coisa pedida que não dá para fazer naquele jogo.</summary>
public sealed record ModLimit(string What, string Why);

/// <summary>Um passo do ensaio no jogo simulado.</summary>
/// <param name="Kind"><c>chat</c> (o jogador escreve), <c>hora</c> (<c>dia</c>/<c>noite</c>) ou <c>clima</c> (<c>clear</c>/<c>rain</c>/<c>thunder</c>).</param>
/// <param name="Value">O texto, a hora ou o clima.</param>
public sealed record ModTest(string Kind, string Value);

/// <summary>Uma pergunta da IA antes do cartão.</summary>
public sealed record ModQuestion(string Text, IReadOnlyList<string> Options, int Number, int Max);

/// <summary>O cartão: o que o mod faz, em qual jogo e o que não dá para fazer ali.</summary>
/// <param name="Name">Nome do mod (e da pasta).</param>
/// <param name="Capabilities">Capacidades que ele usa, já conferidas contra o jogo.</param>
/// <param name="Tests">O que o ensaio faz no jogo simulado.</param>
/// <param name="ExampleId">Exemplo de onde ele parte (nulo = projeto vazio).</param>
/// <param name="CanBuild">Dá para montar (o jogo é suportado e sobrou algo a fazer).</param>
/// <param name="Live">As capacidades vieram do jogo conectado agora.</param>
public sealed record ModCard(
    string Name,
    string Game,
    string GameTitle,
    string Summary,
    IReadOnlyList<string> Does,
    IReadOnlyList<ModLimit> CannotDo,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<ModTest> Tests,
    string? ExampleId,
    string? ExampleName,
    bool CanBuild,
    bool Live);

/// <summary>Um exemplo de onde um mod pode partir.</summary>
/// <param name="Id"><c>grupo/pasta</c>.</param>
/// <param name="Group">O jogo, ou <c>geral</c>, <c>ia</c>, <c>midia</c>.</param>
public sealed record ModExample(string Id, string Group, string Name, string Description, string Directory);

/// <summary>Escolhe o exemplo mais parecido quando a IA não escolheu um válido.</summary>
public static class ModExamplePicker
{
    private static readonly HashSet<string> s_common = new(StringComparer.Ordinal)
    {
        "para", "quando", "quero", "como", "mais", "seja", "cada", "pelo", "pela", "este", "esta", "isso", "jogo", "jogador", "projeto",
        "exemplo", "acao", "acoes", "principal",
    };

    /// <summary>O exemplo serve para este jogo? (o dele, ou um que vale para qualquer jogo)</summary>
    public static bool Fits(ModExample example, string game) =>
        example.Group.Equals(game, StringComparison.OrdinalIgnoreCase) || example.Group.ToLowerInvariant() is "geral" or "ia" or "midia";

    /// <summary>O exemplo com mais palavras em comum com o pedido; nulo se nenhum se parece (projeto vazio).</summary>
    public static ModExample? Pick(string request, string game, IEnumerable<ModExample> examples)
    {
        var wanted = Words(request);
        return examples
            .Where(e => Fits(e, game))
            .Select(e => (Example: e, Score: 2 * Words(e.Name + " " + e.Description).Count(wanted.Contains) + (e.Group.Equals(game, StringComparison.OrdinalIgnoreCase) ? 1 : 0)))
            .Where(s => s.Score >= 4)
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.Example.Id, StringComparer.Ordinal)
            .Select(s => s.Example)
            .FirstOrDefault();
    }

    /// <summary>Palavras sem acento, cortadas em 5 letras (vendedor/vendedora, noite/noites).</summary>
    private static HashSet<string> Words(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                plain.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
            }
        }

        return plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 4 && !s_common.Contains(w) && !Connectors.All.Any(c => c.Game == w || c.Words.Contains(w, StringComparer.OrdinalIgnoreCase)))
            .Select(w => w[..Math.Min(5, w.Length)])
            .ToHashSet(StringComparer.Ordinal);
    }
}
