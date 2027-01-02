namespace ModBridge.Coop.Rules;

/// <summary>
/// De que jogo a sala é, visto deste computador. Ela não fica presa ao jogo com que foi aberta: passa a ser do último que a pessoa abriu, e
/// ninguém precisa fechá-la para trocar.
/// </summary>
/// <param name="game">O jogo com que se abriu a sala, ou com que se entrou nela.</param>
/// <param name="plays">Se há co-op para este jogo aqui.</param>
public sealed class RoomGame(string game, Func<string, bool> plays)
{
    private HashSet<string>? _seen;

    /// <summary>O jogo de agora.</summary>
    public string Game { get; private set; } = game;

    /// <summary>Olha o que está aberto. Devolve a sessão do jogo da sala (nula = fechado).</summary>
    /// <param name="open">As sessões abertas, da mais velha para a mais nova.</param>
    /// <param name="hosts">O jogo de quem hospeda; nulo = é este computador, ou ainda não se sabe.</param>
    public string? Look(IReadOnlyList<(string Id, string Game)> open, string? hosts)
    {
        ArgumentNullException.ThrowIfNull(open);
        // O que já estava aberto na entrada não conta: vale o jogo que a pessoa escolheu para a sala.
        if (_seen is not null && open.LastOrDefault(s => !_seen.Contains(s.Id) && plays(s.Game)) is { Id: not null } opened)
        {
            Game = opened.Game;
        }

        _seen = [.. open.Select(s => s.Id)];
        // Com o jogo fechado aqui, o próximo a abrir é o de quem hospeda.
        if (!string.IsNullOrEmpty(hosts) && hosts != Game && plays(hosts) && open.All(s => s.Game != Game))
        {
            Game = hosts;
        }

        return open.LastOrDefault(s => s.Game == Game).Id;
    }
}
