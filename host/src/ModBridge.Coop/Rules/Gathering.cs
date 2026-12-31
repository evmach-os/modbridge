namespace ModBridge.Coop.Rules;

/// <summary>
/// "Todos prontos", no host: uma cena que o jogo de alguém segura até a sala inteira chegar (CONTRACTS §26.8). Quem já a viu, ou não a tem,
/// não é esperado; e ninguém espera para sempre.
/// </summary>
public sealed class Gathering
{
    /// <summary>Quanto se espera por quem falta.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(60);

    private readonly Dictionary<string, Scene> _scenes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _begun = new(StringComparer.Ordinal);
    private uint _round;

    /// <summary>Uma cena que espera.</summary>
    public sealed class Scene
    {
        /// <summary>A chave dela no progresso.</summary>
        public required string Key { get; init; }

        /// <summary>Quem chegou primeiro.</summary>
        public required uint By { get; init; }

        /// <summary>Quando ela começa, mesmo que falte alguém.</summary>
        public required DateTimeOffset Until { get; init; }

        internal HashSet<uint> Here { get; } = [];

        internal HashSet<uint> Excused { get; } = [];

        /// <summary>Quem ainda falta, destas pessoas.</summary>
        public IReadOnlyList<uint> Missing(IEnumerable<uint> people) => [.. people.Where(p => !Here.Contains(p) && !Excused.Contains(p))];
    }

    /// <summary>As que esperam agora.</summary>
    public IReadOnlyCollection<Scene> Waiting => _scenes.Values;

    /// <summary>A história voltou a um ponto anterior: as cenas dali acontecem de novo.</summary>
    public void At(uint round)
    {
        if (_round != round)
        {
            _round = round;
            _begun.Clear();
        }
    }

    /// <summary>Esta já começou: quem chega agora não espera ninguém.</summary>
    public bool HasBegun(string key) => _begun.Contains(key);

    /// <summary>Alguém chegou (ou saiu de perto). Devolve a cena, se ela acaba de abrir.</summary>
    public Scene? Told(string key, uint peer, bool ready, DateTimeOffset now)
    {
        if (!_scenes.TryGetValue(key, out var scene))
        {
            if (!ready || _begun.Contains(key) || _scenes.Count >= 32)
            {
                return null;
            }

            _scenes[key] = scene = new Scene { Key = key, By = peer, Until = now + Longest };
            scene.Here.Add(peer);
            return scene;
        }

        if (ready)
        {
            scene.Here.Add(peer);
        }
        else if (scene.Here.Remove(peer) && scene.Here.Count == 0)
        {
            _scenes.Remove(key); // todos desistiram
        }

        return null;
    }

    /// <summary>Esta pessoa não vai chegar: já viu a cena, ou o jogo dela não a tem.</summary>
    public void Excuse(string key, uint peer) => _scenes.GetValueOrDefault(key)?.Excused.Add(peer);

    /// <summary>Saiu da sala. Se voltar, avisa de novo.</summary>
    public void Forget(uint peer)
    {
        foreach (var scene in _scenes.Values.ToList())
        {
            scene.Excused.Remove(peer);
            Told(scene.Key, peer, false, default);
        }
    }

    /// <summary>As que começam agora: chegaram todos os que <paramref name="people"/> diz, ou o tempo acabou.</summary>
    public IReadOnlyList<Scene> Begin(IReadOnlyCollection<uint> people, DateTimeOffset now)
    {
        var all = _scenes.Values.Where(s => s.Missing(people).Count == 0 || now >= s.Until).ToList();
        foreach (var scene in all)
        {
            _scenes.Remove(scene.Key);
            _begun.Add(scene.Key);
        }

        return all;
    }
}
