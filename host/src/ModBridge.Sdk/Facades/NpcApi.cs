using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>NPCs (serviço <c>Npc</c>). Companheiros não aparecem aqui (ver <see cref="CompanionApi"/>).</summary>
public sealed class NpcApi : SessionApi
{
    internal NpcApi(GameSession session)
        : base(session)
    {
    }

    /// <summary>
    /// Lista NPCs (<c>npc.query</c>). <paramref name="near"/> + <paramref name="radius"/> filtram por
    /// proximidade (raio 0 ignora); <paramref name="limit"/> 0 = sem limite.
    /// </summary>
    public async Task<IReadOnlyList<EntityState>> ListAsync(
        Vec3? near = null,
        double radius = 0,
        string? type = null,
        int limit = 0,
        bool includeGoals = false,
        CancellationToken ct = default)
    {
        var request = new ListNpcsRequest
        {
            Session = SessionId,
            RadiusM = Math.Max(0, radius),
            Type = type ?? string.Empty,
            Limit = (uint)Math.Max(0, limit),
            IncludeGoals = includeGoals,
        };
        if (near is not null)
        {
            request.Near = near;
        }

        var response = await CallAsync(o => Raw.Npc.ListNpcsAsync(request, o), CapabilityNames.NpcQuery, ct)
            .ConfigureAwait(false);
        return response.Npcs.ToList();
    }

    /// <summary>Estado de um NPC (<c>npc.query</c>).</summary>
    /// <exception cref="ModBridgeNotFoundException">NPC inexistente.</exception>
    public Task<EntityState> GetAsync(string npcId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(npcId);
        var request = new GetNpcRequest { Session = SessionId, NpcId = npcId };
        return CallAsync(o => Raw.Npc.GetNpcAsync(request, o), CapabilityNames.NpcQuery, ct);
    }

    /// <summary>Estado de um NPC, ou nulo se não existir (<c>npc.query</c>).</summary>
    public async Task<EntityState?> TryGetAsync(string npcId, CancellationToken ct = default)
    {
        try
        {
            return await GetAsync(npcId, ct).ConfigureAwait(false);
        }
        catch (ModBridgeNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Navega até um ponto (<c>npc.move_to</c>). <paramref name="speed"/> multiplica a velocidade normal.
    /// </summary>
    public Task<CommandReply> MoveToAsync(
        string npcId,
        Vec3 position,
        double speed = 1.0,
        double stopDistance = 0,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(npcId);
        ArgumentNullException.ThrowIfNull(position);
        var request = new MoveToRequest
        {
            Session = SessionId,
            NpcId = npcId,
            Position = position,
            Speed = speed,
            StopDistanceM = Math.Max(0, stopDistance),
        };
        return CommandAsync(o => Raw.Npc.MoveToAsync(request, o), CapabilityNames.NpcMoveTo, ct);
    }

    /// <summary>Segue uma entidade (<c>npc.follow</c>).</summary>
    public Task<CommandReply> FollowAsync(
        string npcId,
        string targetId,
        double minDistance = 2,
        double maxDistance = 16,
        double speed = 1.0,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(npcId);
        ArgumentException.ThrowIfNullOrEmpty(targetId);
        var request = new FollowRequest
        {
            Session = SessionId,
            NpcId = npcId,
            TargetId = targetId,
            MinDistanceM = minDistance,
            MaxDistanceM = maxDistance,
            Speed = speed,
        };
        return CommandAsync(o => Raw.Npc.FollowAsync(request, o), CapabilityNames.NpcFollow, ct);
    }

    /// <summary>Para de seguir (<c>npc.follow</c>).</summary>
    public Task<CommandReply> StopFollowingAsync(string npcId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(npcId);
        var request = new FollowRequest { Session = SessionId, NpcId = npcId, Stop = true };
        return CommandAsync(o => Raw.Npc.FollowAsync(request, o), CapabilityNames.NpcFollow, ct);
    }

    /// <summary>Define o alvo de ataque (<c>npc.attack</c>).</summary>
    public Task<CommandReply> AttackAsync(string npcId, string targetId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(npcId);
        ArgumentException.ThrowIfNullOrEmpty(targetId);
        var request = new AttackTargetRequest { Session = SessionId, NpcId = npcId, TargetId = targetId };
        return CommandAsync(o => Raw.Npc.AttackTargetAsync(request, o), CapabilityNames.NpcAttack, ct);
    }

    /// <summary>Limpa o alvo de ataque (<c>npc.attack</c>).</summary>
    public Task<CommandReply> ClearTargetAsync(string npcId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(npcId);
        var request = new AttackTargetRequest { Session = SessionId, NpcId = npcId };
        return CommandAsync(o => Raw.Npc.AttackTargetAsync(request, o), CapabilityNames.NpcAttack, ct);
    }

    /// <summary>Olha para um ponto (<c>npc.look_at</c>).</summary>
    public Task<CommandReply> LookAtAsync(string npcId, Vec3 position, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(npcId);
        ArgumentNullException.ThrowIfNull(position);
        var request = new LookAtRequest { Session = SessionId, NpcId = npcId, Position = position };
        return CommandAsync(o => Raw.Npc.LookAtAsync(request, o), CapabilityNames.NpcLookAt, ct);
    }

    /// <summary>Olha para uma entidade (<c>npc.look_at</c>).</summary>
    public Task<CommandReply> LookAtEntityAsync(string npcId, string entityId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(npcId);
        ArgumentException.ThrowIfNullOrEmpty(entityId);
        var request = new LookAtRequest { Session = SessionId, NpcId = npcId, EntityId = entityId };
        return CommandAsync(o => Raw.Npc.LookAtAsync(request, o), CapabilityNames.NpcLookAt, ct);
    }

    /// <summary>Toca uma animação (nome livre do jogo) (<c>npc.animation</c>).</summary>
    public Task<CommandReply> PlayAnimationAsync(
        string npcId,
        string animation,
        bool loop = false,
        TimeSpan duration = default,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(npcId);
        ArgumentException.ThrowIfNullOrEmpty(animation);
        var request = new PlayAnimationRequest
        {
            Session = SessionId,
            NpcId = npcId,
            Animation = animation,
            Loop = loop,
            DurationMs = ToMs(duration),
        };
        return CommandAsync(o => Raw.Npc.PlayAnimationAsync(request, o), CapabilityNames.NpcAnimation, ct);
    }

    /// <summary>Fala um texto (<paramref name="radius"/> 0 = padrão do jogo) (<c>npc.say</c>).</summary>
    public Task<CommandReply> SayAsync(string npcId, string text, double radius = 0, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(npcId);
        ArgumentNullException.ThrowIfNull(text);
        var request = new SayRequest { Session = SessionId, NpcId = npcId, Text = text, RadiusM = Math.Max(0, radius) };
        return CommandAsync(o => Raw.Npc.SayAsync(request, o), CapabilityNames.NpcSay, ct);
    }
}
