namespace ModBridge.Coop;

/// <summary>Um visual que a pessoa guardou de um personagem dela, para aparecer assim para os amigos.</summary>
/// <param name="Game">O jogo de onde veio: só vale nele.</param>
/// <param name="Name">O nome que a pessoa deu.</param>
/// <param name="Body">O texto de <see cref="CoopPlay.Body"/>.</param>
public sealed record CoopSkin(string Game, string Name, string Body);

/// <summary>Os visuais guardados (§26.6). A pessoa continua se vendo como é; quem muda é o corpo que os amigos recebem.</summary>
public static class SkinShelf
{
    /// <summary>Quantos cabem, por jogo.</summary>
    public const int Most = 20;

    /// <summary>Guarda com este nome; o mesmo nome troca o visual.</summary>
    /// <exception cref="ArgumentException">Sem nome, sem corpo, ou já há muitos: a mensagem é para a pessoa.</exception>
    public static IReadOnlyList<CoopSkin> Keep(IReadOnlyList<CoopSkin> all, string game, string name, string body)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(name);
        name = name.Trim();
        if (name.Length is 0 or > 32 || name.Any(char.IsControl))
        {
            throw new ArgumentException("Dê um nome de até 32 letras ao visual.");
        }

        if (string.IsNullOrEmpty(body))
        {
            throw new ArgumentException("O jogo ainda não contou como é o seu personagem. Entre na partida e tente de novo.");
        }

        var rest = Drop(all, game, name);
        return rest.Count(s => s.Game == game) < Most ? [.. rest, new CoopSkin(game, name, body)]
            : throw new ArgumentException($"Cabem {Most} visuais por jogo. Apague um antes.");
    }

    public static IReadOnlyList<CoopSkin> Drop(IReadOnlyList<CoopSkin> all, string game, string name) => [.. all.Where(s => !Is(s, game, name))];

    /// <summary>O corpo do visual escolhido; vazio = o da própria pessoa, também se o visual já não existe.</summary>
    public static string BodyOf(IReadOnlyList<CoopSkin> all, string game, string? name) => all.FirstOrDefault(s => Is(s, game, name))?.Body ?? "";

    private static bool Is(CoopSkin skin, string game, string? name) => skin.Game == game && string.Equals(skin.Name, name, StringComparison.OrdinalIgnoreCase);
}
