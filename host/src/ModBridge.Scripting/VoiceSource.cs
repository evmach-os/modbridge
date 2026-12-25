using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Onde a voz está para quem ouve.</summary>
/// <param name="Side">-1 = toda à esquerda, 1 = toda à direita.</param>
/// <param name="Front">1 = à frente, -1 = atrás.</param>
/// <param name="DistanceM">Distância em metros.</param>
public readonly record struct VoicePlace(double Side, double Front, double DistanceM)
{
    /// <summary>
    /// Calcula pela posição e pelo olhar de quem ouve. Os dois tipos de jogo giram o yaw no sentido horário visto de cima, mas
    /// partem de eixos diferentes: com y para cima (Minecraft), yaw 0 olha para +z e 90 para -x; com z para cima (Skyrim),
    /// yaw 0 olha para +y e 90 para +x.
    /// </summary>
    /// <param name="listener">Posição de quem ouve.</param>
    /// <param name="yaw">O olhar, em graus, na convenção do jogo.</param>
    /// <param name="speaker">Posição de quem fala.</param>
    /// <param name="zUp">O jogo usa z para cima (<c>world.query</c>, parâmetro <c>up_axis</c>).</param>
    public static VoicePlace From(Vec3 listener, double yaw, Vec3 speaker, bool zUp)
    {
        ArgumentNullException.ThrowIfNull(listener);
        ArgumentNullException.ThrowIfNull(speaker);
        var (dx, dy, dz) = (speaker.X - listener.X, speaker.Y - listener.Y, speaker.Z - listener.Z);
        var distance = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        if (!double.IsFinite(distance) || !double.IsFinite(yaw) || distance < 1e-6)
        {
            return new VoicePlace(0, 0, 0);
        }

        var (sin, cos) = Math.SinCos(yaw * Math.PI / 180);
        var (side, front) = zUp
            ? ((dx * cos) - (dy * sin), (dx * sin) + (dy * cos))
            : ((-dx * cos) - (dz * sin), (-dx * sin) + (dz * cos));
        return new VoicePlace(side / distance, front / distance, distance);
    }
}

/// <summary>Quem fala no mundo: onde está e, se o jogo souber, por onde a voz toca.</summary>
public interface IVoiceSource
{
    /// <summary>O jogo toca a voz na posição de quem fala.</summary>
    bool PlaysInGame { get; }

    /// <summary>Onde está agora em relação ao dono (nulo = não se sabe).</summary>
    Task<VoicePlace?> LocateAsync(CancellationToken ct);

    /// <summary>Manda um pedaço do som ao jogo. Devolve se o dono vai ouvir por lá e quantos vão ouvir.</summary>
    Task<(bool Owner, int Listeners)> SendAsync(CompanionVoiceChunk chunk, CancellationToken ct);
}

/// <summary>A voz das companheiras daqui, também para os amigos da sala de co-op (§26).</summary>
public static class FriendsVoice
{
    /// <summary>Recebe sessão, companheira e pedaço; devolve quantos amigos vão ouvir. Nulo = sem sala.</summary>
    public static Func<string, string, CompanionVoiceChunk, int>? Relay { get; set; }
}

/// <summary>Uma companheira da sessão.</summary>
internal sealed class CompanionVoiceSource(GameSession session, string companionId) : IVoiceSource
{
    public bool PlaysInGame => session.Capabilities.Has(CapabilityNames.CompanionVoice);

    public async Task<VoicePlace?> LocateAsync(CancellationToken ct)
    {
        if (!session.Capabilities.Has(CapabilityNames.PlayerQuery) || !session.Capabilities.Has(CapabilityNames.CompanionSpawn))
        {
            return null;
        }

        var players = session.Player.GetPlayersAsync(ct);
        var companions = session.Companions.ListAsync(ct);
        await Task.WhenAll(players, companions).ConfigureAwait(false);
        var speaker = (await companions.ConfigureAwait(false)).FirstOrDefault(c => c.Id == companionId);
        var all = await players.ConfigureAwait(false);
        var owner = speaker is not null && speaker.Extra.TryGetValue("owner", out var id) ? id.AsString() : null;
        var listener = all.FirstOrDefault(p => p.Id == owner) ?? all.FirstOrDefault(p => p.IsLocal);
        if (speaker?.Position is null || listener?.Position is null || listener.Rotation is null || speaker.World != listener.World)
        {
            return null;
        }

        var zUp = session.Capabilities.GetParam(CapabilityNames.WorldQuery, "up_axis")?.AsString() == "z";
        return VoicePlace.From(listener.Position, listener.Rotation.Yaw, speaker.Position, zUp);
    }

    public async Task<(bool Owner, int Listeners)> SendAsync(CompanionVoiceChunk chunk, CancellationToken ct)
    {
        var friends = FriendsVoice.Relay?.Invoke(session.Id, companionId, chunk) ?? 0;
        var reply = await session.Companions.SendVoiceAsync(companionId, chunk, ct).ConfigureAwait(false);
        return (reply.Data.TryGetValue("owner", out var owner) && owner.AsBool() == true,
            reply.Data.TryGetValue("listeners", out var count) ? friends + (int)(count.AsDouble() ?? 0) : friends);
    }
}
