using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

/// <summary>O jogo deste computador, no que o co-op usa.</summary>
public interface ICoopGame
{
    /// <summary>O jogo, as versões e as regras que valem nele.</summary>
    CoopAbout About { get; }

    /// <summary>As aparências que o jogo oferece aos jogadores; a primeira é a de quem conta a história. Vazio = não troca.</summary>
    IReadOnlyList<CoopLook> Looks => [];

    /// <summary>Uma primitiva (§26.3).</summary>
    Task<CommandReply> ControlAsync(CoopRequest request, CancellationToken ct);

    /// <summary>O jogador daqui.</summary>
    Task<EntityState> PlayerAsync(CancellationToken ct);

    /// <summary>Os personagens por perto.</summary>
    Task<IReadOnlyList<EntityState>> NpcsAsync(CancellationToken ct);

    /// <summary>As companheiras daqui.</summary>
    Task<IReadOnlyList<EntityState>> CompanionsAsync(CancellationToken ct);

    /// <summary>Corpos e baús por perto.</summary>
    Task<IReadOnlyList<WorldObject>> LootablesAsync(CancellationToken ct);

    /// <summary>Hora, clima e lugar.</summary>
    Task<WorldState> WorldAsync(CancellationToken ct);

    /// <summary>Acerta a hora.</summary>
    Task SetTimeAsync(long timeOfDayMs, CancellationToken ct);

    /// <summary>Acerta o clima.</summary>
    Task SetWeatherAsync(string weather, CancellationToken ct);

    /// <summary>Leva uma entidade (nulo = o jogador).</summary>
    Task TeleportAsync(string? entityId, Vec3 position, float yaw, string world, CancellationToken ct);

    /// <summary>Tira do mundo um objeto real.</summary>
    Task DespawnAsync(string entityId, CancellationToken ct);

    /// <summary>Mostra um aviso no jogo.</summary>
    Task NoticeAsync(string text, CancellationToken ct);

    /// <summary>Toca um pedaço de voz numa entidade.</summary>
    Task VoiceAsync(string entityId, CompanionVoiceChunk chunk, CancellationToken ct);

    /// <summary>O jogador daqui está em VR, com as mãos no jogo? Sem VR não é erro: é falso.</summary>
    Task<bool> HasHandsAsync(CancellationToken ct);

    /// <summary>Os eventos do jogo.</summary>
    IAsyncEnumerable<GameEvent> EventsAsync(CancellationToken ct);
}

/// <summary>A sala, no que o co-op usa.</summary>
public interface ICoopLink
{
    /// <summary>Manda (0 = todos os outros).</summary>
    Task SendAsync(uint peer, string topic, ReadOnlyMemory<byte> data, CancellationToken ct);

    /// <summary>As novidades.</summary>
    IAsyncEnumerable<CoopUpdate> WatchAsync(CancellationToken ct);

    /// <summary>Responde a quem quer entrar.</summary>
    Task ApproveAsync(uint peer, bool accept, CancellationToken ct);

    /// <summary>Tira alguém.</summary>
    Task KickAsync(uint peer, CancellationToken ct);

    /// <summary>Diz as regras a quem olhar o convite (só o host).</summary>
    Task DescribeAsync(ReadOnlyMemory<byte> rules, CancellationToken ct);

    /// <summary>Sai ou encerra.</summary>
    Task LeaveAsync(CancellationToken ct);

    /// <summary>O jogo daqui abriu, fechou (sessão vazia) ou mudou.</summary>
    Task AttachAsync(string session, IReadOnlyDictionary<string, string> needs, CancellationToken ct) => Task.CompletedTask;

    /// <summary>O aviso de que alguém deixou a partida.</summary>
    string Gone(uint peer, string name) => $"{name} saiu da sala.";
}

/// <summary>Onde o jogo diz que grava.</summary>
/// <param name="Directory">A pasta.</param>
/// <param name="Files">O padrão dos arquivos (<c>*.sl2</c>).</param>
public sealed record CoopSaveSource(string Directory, string Files);

/// <summary>Quem guarda a cópia do save antes de o progresso dos amigos entrar nele.</summary>
public interface ICoopSaves
{
    /// <summary>Copia e devolve onde ficou. Falhou (<see cref="IOException"/>, <see cref="UnauthorizedAccessException"/>) = nada é gravado.</summary>
    /// <param name="game">O que o jogo informou; nulo = nada.</param>
    /// <param name="ct">Cancelamento.</param>
    Task<string> CopyAsync(CoopSaveSource? game, CancellationToken ct);
}

/// <summary>O jogo de uma sessão do bridge.</summary>
/// <param name="session">A sessão.</param>
/// <param name="modBridgeVersion">A versão do ModBridge, para o convite.</param>
public sealed class SessionGame(GameSession session, string modBridgeVersion = "") : ICoopGame
{
    private static readonly string[] s_events = ["coop.*", EventTypes.PlayerChat, EventTypes.EntityDamaged, EventTypes.EntityDied];

    /// <inheritdoc/>
    public CoopAbout About => new(session.Game, session.Info.GameVersion, modBridgeVersion, CoopSupport.Of(session.Capabilities));

    /// <inheritdoc/>
    public IReadOnlyList<CoopLook> Looks { get; } = Offered(session.Capabilities);

    // Vem do jogo (e dos mods dele): só texto curto, sem repetir.
    internal static IReadOnlyList<CoopLook> Offered(CapabilitySet capabilities) =>
        [.. (capabilities.GetParam(CapabilityNames.CoopPuppet, "looks")?.ListValue?.Values ?? [])
            .Select(v => v.MapValue?.Fields)
            .Select(f => new CoopLook(Text(f, "id"), Text(f, "name")))
            .Where(l => l.Id.Length is > 0 and <= 64 && l.Name.Length is > 0 and <= 64)
            .DistinctBy(l => l.Id)
            .Take(LookRules.Max)];

    private static string Text(IDictionary<string, Value>? fields, string key) =>
        fields is not null && fields.TryGetValue(key, out var v) ? v.StringValue : "";

    /// <inheritdoc/>
    public Task<CommandReply> ControlAsync(CoopRequest request, CancellationToken ct) => session.Coop.ControlAsync(request, ct);

    /// <inheritdoc/>
    public Task<EntityState> PlayerAsync(CancellationToken ct) => session.Player.GetLocalAsync(ct);

    /// <inheritdoc/>
    public Task<IReadOnlyList<EntityState>> NpcsAsync(CancellationToken ct) => session.Npcs.ListAsync(ct: ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<EntityState>> CompanionsAsync(CancellationToken ct) =>
        session.Capabilities.Has(CapabilityNames.CompanionSpawn) ? await session.Companions.ListAsync(ct).ConfigureAwait(false) : [];

    /// <inheritdoc/>
    public async Task<IReadOnlyList<WorldObject>> LootablesAsync(CancellationToken ct) =>
        session.Capabilities.Has(CapabilityNames.WorldObjects)
            ? (await session.World.GetObjectsAsync(radiusM: ObjectKinds.MaxRadiusM, kinds: [ObjectKinds.Container, ObjectKinds.Corpse],
                limit: ObjectKinds.MaxLimit, ct: ct).ConfigureAwait(false)).Objects
            : [];

    /// <inheritdoc/>
    public Task<WorldState> WorldAsync(CancellationToken ct) => session.World.GetAsync(ct: ct);

    /// <inheritdoc/>
    public Task SetTimeAsync(long timeOfDayMs, CancellationToken ct) =>
        session.Capabilities.Has(CapabilityNames.WorldTime) ? session.World.SetTimeAsync(timeOfDayMs, ct: ct) : Task.CompletedTask;

    /// <inheritdoc/>
    public Task SetWeatherAsync(string weather, CancellationToken ct) =>
        session.Capabilities.Has(CapabilityNames.WorldWeather) ? session.World.SetWeatherAsync(weather, ct: ct) : Task.CompletedTask;

    /// <inheritdoc/>
    public Task TeleportAsync(string? entityId, Vec3 position, float yaw, string world, CancellationToken ct) =>
        session.Player.TeleportAsync(position, new Rotation(yaw, 0), entityId, world, ct);

    /// <inheritdoc/>
    public Task DespawnAsync(string entityId, CancellationToken ct) => session.World.DespawnAsync(entityId, ct);

    /// <inheritdoc/>
    public Task NoticeAsync(string text, CancellationToken ct) =>
        session.Capabilities.Has(CapabilityNames.PlayerChat)
            ? session.Player.ChatAsync(text.TrimStart('/', ' '), ct: ct) // "/..." seria um comando do jogo
            : Task.CompletedTask; // fica só na tela do Studio

    /// <inheritdoc/>
    public Task VoiceAsync(string entityId, CompanionVoiceChunk chunk, CancellationToken ct) => session.Companions.SendVoiceAsync(entityId, chunk, ct);

    /// <inheritdoc/>
    public async Task<bool> HasHandsAsync(CancellationToken ct)
    {
        if (!session.Capabilities.Has(CapabilityNames.VrStatus))
        {
            return false;
        }

        try
        {
            return (await session.Vr.GetStatusAsync(ct).ConfigureAwait(false)).Active;
        }
        catch (ModBridgeException)
        {
            return false; // o VR é um extra: sem resposta, vale como tela normal
        }
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<GameEvent> EventsAsync(CancellationToken ct) => session.SubscribeAsync(EventFilter.ForTypes(s_events), ct);
}

/// <summary>A sala do bridge.</summary>
public sealed class BridgeLink(ModBridgeClient client) : ICoopLink
{
    /// <inheritdoc/>
    public Task SendAsync(uint peer, string topic, ReadOnlyMemory<byte> data, CancellationToken ct) => client.Coop.SendAsync(peer, topic, data, ct);

    /// <inheritdoc/>
    public IAsyncEnumerable<CoopUpdate> WatchAsync(CancellationToken ct) => client.Coop.WatchAsync(ct);

    /// <inheritdoc/>
    public Task ApproveAsync(uint peer, bool accept, CancellationToken ct) => client.Coop.ApproveAsync(peer, accept, ct: ct);

    /// <inheritdoc/>
    public Task KickAsync(uint peer, CancellationToken ct) => client.Coop.KickAsync(peer, ct: ct);

    /// <inheritdoc/>
    public Task DescribeAsync(ReadOnlyMemory<byte> rules, CancellationToken ct) => client.Coop.DescribeAsync(rules, ct);

    /// <inheritdoc/>
    public Task LeaveAsync(CancellationToken ct) => client.Coop.LeaveAsync(ct: ct);

    /// <inheritdoc/>
    public Task AttachAsync(string session, IReadOnlyDictionary<string, string> needs, CancellationToken ct) => client.Coop.AttachAsync(session, needs, ct);
}
