// ArenaSetup — conexão: monta a arena e começa a partida.
//
// OnConnectedAsync (começo do projeto, cada hot reload e reconexão do jogo):
// - confere as capacidades obrigatórias (player.query, world.spawn, world.despawn, events.entity);
// - o centro da arena é onde o jogador está;
// - o tipo de inimigo vem do próprio jogo: o tipo de um NPC hostil que já exista no mundo (assim o exemplo
//   funciona em qualquer jogo); se não houver nenhum, usa FallbackEnemyType;
// - chama a ação síncrona "iniciar-partida".
// OnDisconnectedAsync: remove todos os inimigos que esta versão criou. A cada hot reload a partida recomeça do
// zero (o recorde fica no ctx.State de "encerrar-partida").

public sealed class ArenaSetup : IConnectionHandler
{
    private const string FallbackEnemyType = "zombie";

    public async Task OnConnectedAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        var required = new[]
        {
            CapabilityNames.PlayerQuery, CapabilityNames.WorldSpawn, CapabilityNames.WorldDespawn, CapabilityNames.EventsEntity,
        };
        var missing = required.Where(c => !caps.Has(c)).ToList();
        if (missing.Count > 0)
        {
            ctx.Log.Warn($"a arena precisa de {string.Join(", ", missing)}: partida desligada.");
            return;
        }

        var ct = ctx.CancellationToken;
        var player = await ctx.Session.Player.GetLocalAsync(ct);
        Match.PlayerId = player.Id;
        Match.Center = player.Position;
        Match.UpAxis = caps.GetParam(CapabilityNames.WorldQuery, "up_axis")?.AsString() ?? "y";
        Match.EnemyType = await FindEnemyTypeAsync(ctx, ct) ?? FallbackEnemyType;

        var arenas = ctx.State.Increment("arenasMontadas");
        ctx.Log.Info($"arena nº {arenas} montada em {player.Position.Format()}; inimigos do tipo '{Match.EnemyType}'.");
        ctx.Actions.Run("iniciar-partida");
    }

    public async Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        Match.SetPhase(MatchPhase.Waiting);
        var leftovers = Match.TakeAllSpawned();
        if (leftovers.Count == 0)
        {
            return;
        }

        var removed = await Match.DespawnQuietlyAsync(ctx, leftovers, ctx.CancellationToken);
        ctx.Log.Info($"arena desmontada ({reason}): {removed} inimigo(s) removido(s).");
    }

    private static async Task<string?> FindEnemyTypeAsync(ScriptContext ctx, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.NpcQuery))
        {
            return null;
        }

        var npcs = await ctx.Session.Npcs.ListAsync(ct: ct);
        return npcs.FirstOrDefault(n => n.IsHostile && !string.IsNullOrEmpty(n.Type))?.Type;
    }
}
