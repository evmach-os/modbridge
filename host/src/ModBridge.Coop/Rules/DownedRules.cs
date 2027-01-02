namespace ModBridge.Coop.Rules;

/// <summary>O que aconteceu com um caído.</summary>
public enum DownedEnd
{
    /// <summary>Um amigo levantou.</summary>
    Raised,

    /// <summary>Acabou o tempo, ou todos caíram.</summary>
    Lost,
}

/// <summary>Quedas: quem está caído, quem ajuda, quando levanta ou desiste. Só o host decide.</summary>
public sealed class DownedRules
{
    /// <summary>Quanto tempo o amigo fica ao lado para levantar.</summary>
    public static readonly TimeSpan HelpTime = TimeSpan.FromSeconds(4);

    /// <summary>De quão perto.</summary>
    public const double HelpM = 4;

    /// <summary>Com quanto da vida volta.</summary>
    public const double HealthAfter = 0.3;

    private sealed record Fall(DateTimeOffset Until, uint Helper, DateTimeOffset HelpedSince);

    private readonly Dictionary<uint, Fall> _down = [];

    /// <summary>Está caído?</summary>
    public bool IsDown(uint peer) => _down.ContainsKey(peer);

    /// <summary>Quem está caído e quantos segundos faltam.</summary>
    public IReadOnlyDictionary<uint, int> Seconds(DateTimeOffset now) =>
        _down.ToDictionary(d => d.Key, d => Math.Max(0, (int)Math.Ceiling((d.Value.Until - now).TotalSeconds)));

    /// <summary>Caiu. Falso = já estava.</summary>
    public bool Fell(uint peer, CoopOptions options, DateTimeOffset now) =>
        _down.TryAdd(peer, new Fall(now + TimeSpan.FromSeconds(options.FallenSeconds), 0, default));

    /// <summary>Começa a ajudar. Devolve por que não, ou nulo.</summary>
    public string? Help(uint helper, uint peer, double distance, DateTimeOffset now)
    {
        if (!_down.TryGetValue(peer, out var fall) || helper == peer)
        {
            return "Esse amigo não está caído.";
        }

        if (IsDown(helper))
        {
            return "Você também está caído.";
        }

        if (!(distance <= HelpM))
        {
            return "Chegue mais perto para ajudar.";
        }

        if (fall.Helper != 0 && fall.Helper != helper)
        {
            return "Já estão ajudando.";
        }

        if (fall.Helper == 0)
        {
            _down[peer] = fall with { Helper = helper, HelpedSince = now };
        }

        return null;
    }

    /// <summary>Passa o tempo.</summary>
    /// <param name="distance">Distância entre dois participantes, em metros.</param>
    /// <param name="players">Quem está jogando na sala.</param>
    /// <param name="now">Agora.</param>
    public IReadOnlyList<(uint Peer, DownedEnd End, uint Helper)> Tick(Func<uint, uint, double> distance, IReadOnlyCollection<uint> players, DateTimeOffset now)
    {
        List<(uint, DownedEnd, uint)> ended = [];
        if (_down.Count > 0 && players.Count > 0 && players.All(IsDown))
        {
            ended.AddRange(_down.Keys.Select(p => (p, DownedEnd.Lost, 0u)));
            _down.Clear();
            return ended;
        }

        foreach (var (peer, fall) in _down.ToList())
        {
            if (fall.Helper != 0 && (IsDown(fall.Helper) || !players.Contains(fall.Helper) || !(distance(fall.Helper, peer) <= HelpM + 1)))
            {
                _down[peer] = fall with { Helper = 0 }; // afastou: começa de novo
            }
            else if (fall.Helper != 0 && now - fall.HelpedSince >= HelpTime)
            {
                _down.Remove(peer);
                ended.Add((peer, DownedEnd.Raised, fall.Helper));
            }
            else if (fall.Helper == 0 && now >= fall.Until)
            {
                _down.Remove(peer);
                ended.Add((peer, DownedEnd.Lost, 0));
            }
        }

        return ended;
    }

    /// <summary>Saiu da sala.</summary>
    public void Forget(uint peer) => _down.Remove(peer);
}
