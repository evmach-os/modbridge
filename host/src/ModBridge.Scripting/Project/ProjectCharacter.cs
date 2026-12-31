using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModBridge.Scripting;

/// <summary>
/// A seção opcional <c>"character"</c> do manifesto: que opções do projeto escolhem a pessoa que anda com o jogador num jogo. O Studio as mostra
/// numa tela própria, com um retrato para cada uma, no lugar da lista comum.
/// </summary>
/// <param name="Game">O jogo em que essa pessoa aparece.</param>
/// <param name="Title">O título da tela.</param>
/// <param name="Hint">O que se escolhe nela.</param>
/// <param name="Look">A opção da aparência (<c>choice</c>).</param>
/// <param name="Speech">A opção do jeito de falar (<c>choice</c>), se houver.</param>
/// <param name="Switches">As opções de ligar e desligar, na ordem.</param>
/// <param name="Note">Uma frase no fim da tela.</param>
/// <param name="People">Cada valor de <paramref name="Look"/> e o retrato dele.</param>
public sealed partial record ProjectCharacter(
    string Game, string Title, string Hint, string Look, string? Speech, IReadOnlyList<string> Switches, string Note, IReadOnlyDictionary<string, ProjectPortrait> People)
{
    /// <summary>Lê a seção; nulo = não há, ou está errada (o projeto continua valendo, com as opções na lista comum).</summary>
    internal static ProjectCharacter? Parse(JsonElement? section)
    {
        if (section is not { ValueKind: JsonValueKind.Object } from
            || Text(from, "game") is not { } game || Text(from, "title") is not { } title || Text(from, "look") is not { } look
            || !ProjectOptionValues.TryGetProperty(from, "people", out var list) || list.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var people = new Dictionary<string, ProjectPortrait>(StringComparer.Ordinal);
        foreach (var one in list.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object))
        {
            // O retrato vira desenho na tela: só cores e traços, nada mais.
            if (Text(one.Value, "name") is { } name && Text(one.Value, "coat") is { } coat && Text(one.Value, "hair") is { } hair && Text(one.Value, "path") is { } path
                && Color().IsMatch(coat) && Color().IsMatch(hair) && Strokes().IsMatch(path))
            {
                people[one.Name] = new ProjectPortrait(name, coat, hair, path, ProjectOptionValues.TryGetProperty(one.Value, "ours", out var ours) && ours.ValueKind == JsonValueKind.True);
            }
        }

        var switches = ProjectOptionValues.TryGetProperty(from, "switches", out var keys) && keys.ValueKind == JsonValueKind.Array
            ? keys.EnumerateArray().Where(k => k.ValueKind == JsonValueKind.String).Select(k => k.GetString()!).ToList()
            : [];
        return people.Count == 0 ? null
            : new ProjectCharacter(game, title, Text(from, "hint") ?? string.Empty, look, Text(from, "speech"), switches, Text(from, "note") ?? string.Empty, people);
    }

    private static string? Text(JsonElement from, string name) => ProjectOptionValues.GetString(from, name)?.Trim() is { Length: > 0 } text ? text : null;

    [GeneratedRegex(@"\A#[0-9a-fA-F]{6}\z")]
    private static partial Regex Color();

    [GeneratedRegex(@"\A[MmLlHhVvCcSsQqTtAaZz0-9 .,-]+\z")]
    private static partial Regex Strokes();
}

/// <summary>O retrato de uma pessoa.</summary>
/// <param name="Name">Como ela se chama na tela.</param>
/// <param name="Coat">A cor da roupa.</param>
/// <param name="Hair">A cor do cabelo.</param>
/// <param name="Path">O traço do cabelo (o <c>d</c> de um desenho SVG, em 200 por 200).</param>
/// <param name="Ours">O modelo é do ModBridge, e entra no jogo com o mod.</param>
public sealed record ProjectPortrait(string Name, string Coat, string Hair, string Path, bool Ours);
