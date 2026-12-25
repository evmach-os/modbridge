// GuardPost — conexão com o jogo: escolhe o guarda e começa a ronda.
//
// OnConnectedAsync (começo do projeto, cada hot reload e quando o jogo reconecta):
// 1. confere as capacidades: npc.query + npc.move_to são obrigatórias; percepção e fala são opcionais;
// 2. escolhe o guarda: o mesmo da última vez (ID no ctx.State) ou o NPC pacífico mais próximo do jogador;
// 3. monta a ronda (um losango de 3 m ao redor da "casa" do guarda) e dispara a ação assíncrona "patrulhar".
//
// OnDisconnectedAsync: o host já cancelou as ações; ao encerrar o projeto, manda o guarda de volta para casa.

public sealed class GuardPost : IConnectionHandler
{
    private const double PatrolRadius = 3;

    public async Task OnConnectedAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.NpcQuery, CapabilityNames.NpcMoveTo))
        {
            ctx.Log.Warn("a sessão não tem npc.query + npc.move_to: sem guarda e sem ronda.");
            return;
        }

        if (!caps.Has(CapabilityNames.EventsPerception))
        {
            ctx.Log.Info("sem events.perception: o guarda faz a ronda, mas não percebe o jogador (sem alarme).");
        }

        var ct = ctx.CancellationToken;
        EntityState? player = null;
        if (caps.Has(CapabilityNames.PlayerQuery))
        {
            try
            {
                player = await ctx.Session.Player.GetLocalAsync(ct);
            }
            catch (ModBridgeException)
            {
                // Sem jogador agora: o guarda é escolhido sem olhar a distância.
            }
        }

        var savedId = ctx.State.Get<string?>("guarda", null);
        var npcs = await ctx.Session.Npcs.ListAsync(ct: ct);
        var guard = npcs.FirstOrDefault(n => n.Id == savedId && n.Alive)
                    ?? npcs.Where(n => n.Alive && !n.IsHostile)
                        .OrderBy(n => player is null ? 0 : n.DistanceTo(player))
                        .FirstOrDefault();
        if (guard is null)
        {
            ctx.Log.Warn("nenhum NPC pacífico por aqui para ser o guarda.");
            return;
        }

        // A "casa" fica no estado: depois de um hot reload o guarda continua rondando o mesmo lugar.
        var home = guard.Id == savedId ? ctx.State.Get<Vec3?>("casa", null) ?? guard.Position : guard.Position;
        ctx.State.Set("guarda", guard.Id);
        ctx.State.Set("casa", home);

        var route = Guard.DiamondAround(home, PatrolRadius, Guard.UpAxis(ctx));
        Guard.Assign(guard.Id, player?.Id, home, route);
        ctx.Log.Info($"guarda: {guard.Name} ({guard.Id}); ronda de {route.Length} pontos ao redor de {home.Format()}.");

        // Ação assíncrona: começa em segundo plano e roda até ser cancelada.
        ctx.Actions.Run("patrulhar");
    }

    public async Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        var guardId = Guard.Id;
        var home = Guard.Home;
        Guard.Clear();
        if (guardId is null)
        {
            return;
        }

        ctx.Log.Info($"fim do turno do guarda ({reason}).");
        if (reason != DisconnectReasons.Shutdown || home is null || !ctx.Session.Capabilities.Has(CapabilityNames.NpcMoveTo))
        {
            return;
        }

        try
        {
            await ctx.Session.Npcs.MoveToAsync(guardId, home, ct: ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"o guarda não voltou para casa: {ex.Message}");
        }
    }
}
