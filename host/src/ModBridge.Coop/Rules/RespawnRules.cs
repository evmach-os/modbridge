namespace ModBridge.Coop.Rules;

/// <summary>Quem pode voltar agora, e onde (vazio = onde o jogo dele quiser).</summary>
public sealed record Respawn(IReadOnlyList<uint> Peers, string Place);

/// <summary>
/// Quem morre espera: volta quando um vivo descansa, ao lado dele, ou quando todos morrem, onde o host nascer. Só o host decide.
/// </summary>
public sealed class RespawnRules
{
    /// <summary>Quem perdeu a ligação ainda conta como vivo por este tempo.</summary>
    public static readonly TimeSpan DropTime = TimeSpan.FromSeconds(10);

    /// <summary>Quem está carregando (ou voltando da morte) ainda conta como vivo por este tempo; depois, está no menu.</summary>
    public static readonly TimeSpan LoadTime = TimeSpan.FromSeconds(60);

    private readonly Dictionary<uint, string> _fallen = [];
    private readonly Dictionary<uint, DateTimeOffset> _until = [];

    /// <summary>Quem está morto, esperando.</summary>
    public IReadOnlyCollection<uint> Fallen => _fallen.Keys;

    /// <summary>Morreu. Falso = já se sabia.</summary>
    /// <param name="peer">Quem.</param>
    /// <param name="home">Onde o jogo dele o faria nascer.</param>
    public bool Died(uint peer, string home)
    {
        var news = !_fallen.ContainsKey(peer);
        _fallen[peer] = home;
        return news;
    }

    /// <summary>Está vivo de novo. Falso = não estava esperando.</summary>
    public bool Returned(uint peer) => _fallen.Remove(peer);

    /// <summary>Saiu da sala.</summary>
    public void Forget(uint peer)
    {
        _fallen.Remove(peer);
        _until.Remove(peer);
    }

    /// <summary>Como está cada um da sala agora.</summary>
    /// <param name="peer">Quem.</param>
    /// <param name="connected">Tem ligação.</param>
    /// <param name="playing">Está numa partida, e não no menu nem carregando.</param>
    /// <param name="now">Agora.</param>
    public void See(uint peer, bool connected, bool playing, DateTimeOffset now)
    {
        if (connected && playing)
        {
            _until[peer] = now + LoadTime;
        }
        else if (!connected && _until.TryGetValue(peer, out var until) && until > now + DropTime)
        {
            _until[peer] = now + DropTime;
        }
    }

    /// <summary>Alguém descansou. Nulo = ninguém espera, ou quem descansou está morto.</summary>
    public Respawn? Rested(uint peer, string place) => _fallen.Count == 0 || _fallen.ContainsKey(peer) ? null : Release(place);

    /// <summary>Todos morreram? Nulo = ainda há alguém vivo, ou ninguém espera.</summary>
    public Respawn? Tick(uint host, DateTimeOffset now) =>
        _fallen.Count == 0 || _until.Any(p => p.Value > now && !_fallen.ContainsKey(p.Key)) ? null : Release(_fallen.GetValueOrDefault(host, ""));

    // Quem volta conta como vivo enquanto carrega.
    private Respawn Release(string place)
    {
        var peers = _fallen.Keys.Order().ToList();
        _fallen.Clear();
        return new Respawn(peers, place);
    }
}
