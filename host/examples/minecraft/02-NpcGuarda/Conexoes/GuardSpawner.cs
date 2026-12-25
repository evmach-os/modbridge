// GuardSpawner — conexão com o jogo: chama o guarda para o posto e começa a ronda.
//
// OnConnectedAsync (começo do projeto, cada hot reload e quando o jogo reconecta):
// 1. confere npc.query + player.query (ler o guarda e o jogador);
// 2. reencontra o guarda de antes (ID no ctx.State) se ainda estiver vivo; senão cria um aldeão "Guarda" a uns
//    7 m do jogador (world.spawn), persistente e com o nome visível (extras do Minecraft: "persistent",
//    "name_visible");
// 3. monta a ronda (quadrado ao redor do posto) e dispara a ação assíncrona "patrulhar".
//
// OnDisconnectedAsync: numa recarga o guarda fica (a versão nova o reencontra); ao PARAR o projeto, ele é
// dispensado (world.despawn).
//
// Multiplayer: num servidor com o ModBridge, criar NPCs exige o grupo "npc.own" (padrão da política "owner").
// Sem ele o servidor responde "sem permissão" (CapabilityMissingException): o exemplo avisa e não cria nada.

public sealed class GuardSpawner : IConnectionHandler
{
    public async Task OnConnectedAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.NpcQuery, CapabilityNames.PlayerQuery))
        {
            ctx.Log.Warn("a sessão não tem npc.query + player.query: sem guarda. No Minecraft isso vem do lado servidor "
                         + "(singleplayer) ou do relé (servidor com o ModBridge).");
            return;
        }

        if (ctx.Session.Game != "minecraft")
        {
            ctx.Log.Info($"exemplo do Minecraft rodando em \"{ctx.Session.Game}\": o tipo \"{GuardDuty.EntityType}\" pode não existir aqui.");
        }

        var ct = ctx.CancellationToken;
        EntityState player;
        try
        {
            player = await ctx.Session.Player.GetLocalAsync(ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"sem jogador no mundo agora ({ex.Message}): recarregue o projeto quando entrar.");
            return;
        }

        if (player.Position is null)
        {
            ctx.Log.Warn("o jogo não informou a posição do jogador.");
            return;
        }

        var up = GuardDuty.UpAxis(ctx);
        var guard = await FindPreviousGuardAsync(ctx, ct);
        Vec3 post;
        if (guard is not null)
        {
            post = ctx.State.Get<double[]?>("posto", null) is { Length: 3 } saved
                ? new Vec3(saved[0], saved[1], saved[2])
                : guard.Position ?? player.Position;
            ctx.Log.Info($"o guarda continua de serviço ({guard.Id}).");
        }
        else
        {
            if (!caps.Has(CapabilityNames.WorldSpawn))
            {
                ctx.Log.Warn("sem world.spawn: não dá para chamar o guarda (num servidor, peça o grupo \"npc.own\").");
                return;
            }

            post = GuardDuty.Offset(player.Position, 5, 5, up);
            guard = await SpawnGuardAsync(ctx, post, ct);
            if (guard is null)
            {
                return;
            }
        }

        ctx.State.Set("guarda", guard.Id);
        ctx.State.Set("posto", new[] { post.X, post.Y, post.Z });
        var route = GuardDuty.SquareAround(post, GuardDuty.PatrolRadius, up);
        GuardDuty.Assign(guard.Id, post, route);
        ctx.Log.Info($"posto em {post.Format()}; ronda de {route.Length} pontos. Chegue perto do guarda para ser recebido.");

        if (caps.Has(CapabilityNames.NpcMoveTo))
        {
            ctx.Actions.Run(GuardDuty.PatrolAction);
        }
        else
        {
            ctx.Log.Warn("sem npc.move_to: o guarda fica parado no posto (sem ronda).");
        }
    }

    public async Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        var guardId = GuardDuty.GuardId;
        GuardDuty.Clear();
        if (guardId is null || reason != DisconnectReasons.Shutdown)
        {
            return; // recarga: o guarda fica no mundo; sessão caiu: nada a fazer agora
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.WorldDespawn))
        {
            ctx.Log.Info("sem world.despawn: o guarda fica no mundo.");
            return;
        }

        try
        {
            await ctx.Session.World.DespawnAsync(guardId, ctx.CancellationToken);
            ctx.State.Remove("guarda");
            ctx.State.Remove("posto");
            ctx.Log.Info("fim do turno: o guarda foi dispensado.");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para dispensar o guarda: {ex.Message}");
        }
    }

    private static async Task<EntityState?> FindPreviousGuardAsync(ScriptContext ctx, CancellationToken ct)
    {
        var savedId = ctx.State.Get<string?>("guarda", null);
        if (string.IsNullOrEmpty(savedId))
        {
            return null;
        }

        try
        {
            var guard = await ctx.Session.Npcs.TryGetAsync(savedId, ct);
            return guard is { Alive: true } ? guard : null;
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para procurar o guarda anterior: {ex.Message}");
            return null;
        }
    }

    private static async Task<EntityState?> SpawnGuardAsync(ScriptContext ctx, Vec3 post, CancellationToken ct)
    {
        // Extras do Minecraft (world.spawn): "persistent" = não some sozinho; "name_visible" = nome sempre visível.
        var extra = new Dictionary<string, object?>
        {
            ["persistent"] = true,
            ["name_visible"] = true,
        };

        try
        {
            var guard = await ctx.Session.World.SpawnEntityAsync(
                GuardDuty.EntityType,
                post,
                name: GuardDuty.GuardName,
                extra: extra,
                ct: ct);
            var calls = ctx.State.Increment("chamados");
            ctx.Log.Info($"{GuardDuty.GuardName} chegou ({calls}º chamado): {guard.Describe()}");
            return guard;
        }
        catch (ModBridgeException ex) when (GuardDuty.IsDegraded(ex))
        {
            ctx.Log.Warn($"o jogo não deixou criar o guarda ({ex.Message}). Num servidor, o dono precisa conceder \"npc.own\" "
                         + "(ou o limite de NPCs por jogador foi atingido).");
            return null;
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"não deu para criar o guarda '{GuardDuty.EntityType}': {ex.Message}");
            return null;
        }
    }
}
