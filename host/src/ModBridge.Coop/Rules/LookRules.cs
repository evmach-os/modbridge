namespace ModBridge.Coop.Rules;

/// <summary>Uma aparência que o jogo oferece aos jogadores da sala.</summary>
/// <param name="Id">O mesmo em todos os computadores. Uma de mod começa com <c>mod:</c>.</param>
/// <param name="Name">O nome para mostrar.</param>
public sealed record CoopLook(string Id, string Name);

/// <summary>
/// Quem usa qual aparência. A primeira da lista do jogo é a de quem ele conta a história: fica com o host, a menos que ele escolha outra.
/// Aí ela vai para quem a pediu, ou para o primeiro que não escolheu: alguém é o herói.
/// Ninguém repete enquanto houver uma livre.
/// </summary>
public static class LookRules
{
    /// <summary>Quantas um jogo pode oferecer.</summary>
    public const int Max = 64;

    /// <summary>Distribui. O jogador de número menor escolhe antes; o host é o primeiro.</summary>
    /// <param name="offered">As do jogo do host, na ordem dele.</param>
    /// <param name="wanted">O que cada jogador pediu (vazio = tanto faz).</param>
    public static IReadOnlyDictionary<uint, string> Share(IReadOnlyList<CoopLook> offered, IReadOnlyDictionary<uint, string> wanted)
    {
        ArgumentNullException.ThrowIfNull(offered);
        ArgumentNullException.ThrowIfNull(wanted);
        Dictionary<uint, string> given = [];
        if (offered.Count == 0)
        {
            return given;
        }

        var hero = offered[0].Id;
        var free = !wanted.Values.Contains(hero);
        var turn = 1;
        foreach (var (peer, asked) in wanted.OrderBy(w => w.Key))
        {
            var host = peer == CoopKeys.Host;
            var valid = offered.Any(l => l.Id == asked) && !given.ContainsValue(asked);
            if (valid)
            {
                given[peer] = asked;
            }
            else if (host || (free && offered.Count > 1 && given.ContainsKey(CoopKeys.Host) && !given.ContainsValue(hero)))
            {
                given[peer] = hero;
            }
            else
            {
                // Acabaram: repete, em roda, a dos outros.
                given[peer] = offered.Skip(1).FirstOrDefault(l => !given.ContainsValue(l.Id))?.Id
                    ?? offered[offered.Count == 1 ? 0 : 1 + (turn++ % (offered.Count - 1))].Id;
            }
        }

        return given;
    }
}
