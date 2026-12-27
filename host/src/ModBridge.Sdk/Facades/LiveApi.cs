using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Protocolo 1.12: o último estado do jogo, lido da memória deste PC sem esperar a vez do jogo. Serve para o que se lê muitas
/// vezes por segundo (posição, giro, vida). Para os dados completos de alguém (habilidades, por exemplo), use
/// <see cref="GameSession.Player"/> e <see cref="GameSession.Npcs"/>.
/// </summary>
public sealed class LiveApi : SessionApi
{
    /// <summary>Estado mais velho que isto não é devolvido: o jogo parou de publicar.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(1);

    private readonly object _gate = new();
    private StateReader? _reader;
    private string _instance = string.Empty;

    internal LiveApi(GameSession session)
        : base(session)
    {
    }

    /// <summary>
    /// Último estado, ou nulo quando este jogo não publica (shim antigo, outro PC, mundo fechado). Nunca espera.
    /// </summary>
    public LiveState? Read()
    {
        var info = Session.Info;
        if (info.InstanceId.Length == 0)
        {
            return null;
        }

        StateReader reader;
        lock (_gate)
        {
            if (_reader is null || _instance != info.InstanceId)
            {
                _reader?.Dispose();
                _instance = info.InstanceId;
                _reader = new StateReader(StateReader.Prefix + _instance);
            }

            reader = _reader;
        }

        if (!reader.TryRead(TickSnapshot.Parser, out var snapshot, out var validUs) || Age(validUs) > MaxAge)
        {
            return null;
        }

        foreach (var entity in snapshot.Entities)
        {
            Complete(entity.Ref, info);
            Complete(entity.Target, info);
        }

        return new LiveState(snapshot, validUs);
    }

    internal static TimeSpan Age(long us) => TimeSpan.FromMicroseconds(Math.Max(0, ModBridgeClient.UnixTimeMicroseconds() - us));

    // O mesmo que o bridge faz com as referências que o jogo manda só com o id.
    private static void Complete(EntityRef? r, SessionInfo info)
    {
        if (r is null || r.Id.Length == 0)
        {
            return;
        }

        r.Game = r.Game.Length == 0 ? info.Game : r.Game;
        r.Session = r.Session.Length == 0 ? info.Id : r.Session;
    }
}

/// <summary>Um estado do jogo, todo do mesmo instante.</summary>
public sealed class LiveState
{
    private readonly TickSnapshot _snapshot;
    private readonly long _validUs;

    internal LiveState(TickSnapshot snapshot, long validUs)
    {
        _snapshot = snapshot;
        _validUs = validUs;
    }

    /// <summary>Há quanto tempo o jogo conferiu este estado.</summary>
    public TimeSpan Age => LiveApi.Age(_validUs);

    /// <summary>Quando o jogo leu este estado (Unix epoch, µs).</summary>
    public long CapturedUs => _snapshot.CapturedUs;

    /// <summary>Quanto a leitura tomou da thread do jogo (zero = o jogo não informa).</summary>
    public TimeSpan CaptureCost => TimeSpan.FromMicroseconds(_snapshot.CaptureCostUs);

    /// <summary>Jogador, NPCs e companheiros por perto.</summary>
    public IReadOnlyList<EntityState> Entities => _snapshot.Entities;

    /// <summary>Jogador local, ou nulo.</summary>
    public EntityState? Player => _snapshot.Entities.FirstOrDefault(e => e.IsLocal) ?? _snapshot.Entities.FirstOrDefault(e => e.IsPlayer);

    /// <summary>Alguém pelo ID, ou nulo se não está por perto.</summary>
    public EntityState? Get(string id) => _snapshot.Entities.FirstOrDefault(e => e.Id == id);
}
