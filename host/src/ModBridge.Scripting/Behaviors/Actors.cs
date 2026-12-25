using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Tipo de ator controlado por um comportamento.</summary>
public enum ActorKind
{
    /// <summary>Jogador (movimento via Look + SetMovement).</summary>
    Player = 0,

    /// <summary>NPC (navegação via Npc.MoveTo / Npc.Follow).</summary>
    Npc = 1,

    /// <summary>Companheiro (Companion.ControlCompanion).</summary>
    Companion = 2,
}

/// <summary>Ajudantes para descobrir e ler atores de forma genérica (só usam capacidades declaradas).</summary>
public static class Actors
{
    /// <summary>Tipo de ator a partir dos marcadores da entidade.</summary>
    public static ActorKind KindOf(EntityState entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (entity.IsPlayer)
        {
            return ActorKind.Player;
        }

        return entity.IsCompanion ? ActorKind.Companion : ActorKind.Npc;
    }

    /// <summary>
    /// Descobre o tipo de um ator. <paramref name="actorId"/> nulo/vazio = jogador local (o ID devolvido é o
    /// real, mas comandos de jogador podem continuar usando vazio).
    /// </summary>
    public static async Task<(ActorKind Kind, string Id)> ResolveAsync(
        ScriptContext ctx,
        string? actorId,
        CancellationToken ct)
    {
        var session = ctx.Session;
        var caps = session.Capabilities;
        if (string.IsNullOrEmpty(actorId))
        {
            var me = await session.Player.GetLocalAsync(ct).ConfigureAwait(false);
            return (ActorKind.Player, me.Id);
        }

        if (caps.Has(CapabilityNames.PlayerQuery))
        {
            var players = await session.Player.GetPlayersAsync(ct).ConfigureAwait(false);
            if (players.Any(p => p.Id == actorId))
            {
                return (ActorKind.Player, actorId);
            }
        }

        if (caps.Has(CapabilityNames.CompanionSpawn))
        {
            var companions = await session.Companions.ListAsync(ct).ConfigureAwait(false);
            if (companions.Any(c => c.Id == actorId))
            {
                return (ActorKind.Companion, actorId);
            }
        }

        return (ActorKind.Npc, actorId);
    }

    /// <summary>Estado atual de um ator, ou nulo se sumiu.</summary>
    public static async Task<EntityState?> GetStateAsync(
        ScriptContext ctx,
        ActorKind kind,
        string id,
        CancellationToken ct)
    {
        var session = ctx.Session;
        switch (kind)
        {
            case ActorKind.Player:
            {
                var players = await session.Player.GetPlayersAsync(ct).ConfigureAwait(false);
                return string.IsNullOrEmpty(id)
                    ? players.FirstOrDefault(p => p.IsLocal) ?? players.FirstOrDefault()
                    : players.FirstOrDefault(p => p.Id == id);
            }

            case ActorKind.Companion:
                return await session.Companions.TryGetAsync(id, ct).ConfigureAwait(false);
            default:
                return await session.Npcs.TryGetAsync(id, ct).ConfigureAwait(false);
        }
    }

    /// <summary>ID do jogador local.</summary>
    public static async Task<string> LocalPlayerIdAsync(ScriptContext ctx, CancellationToken ct)
    {
        var me = await ctx.Session.Player.GetLocalAsync(ct).ConfigureAwait(false);
        return me.Id;
    }

    /// <summary>Capacidades exigidas para mover um ator desse tipo.</summary>
    public static void RequireMovement(CapabilitySet caps, ActorKind kind)
    {
        switch (kind)
        {
            case ActorKind.Player:
                caps.RequireAll(CapabilityNames.PlayerQuery, CapabilityNames.PlayerMovement);
                break;
            case ActorKind.Companion:
                caps.RequireAll(CapabilityNames.CompanionSpawn, CapabilityNames.CompanionControl);
                break;
            default:
                caps.RequireAll(CapabilityNames.NpcQuery, CapabilityNames.NpcMoveTo);
                break;
        }
    }
}
