// MemoryLink — conexão: chama (ou reencontra) a Brisa, conta quantos personagens ela já acompanhou (memória GLOBAL) e
// diz o que lembra deste (memória do mundo = do personagem).

public sealed class MemoryLink : IConnectionHandler
{
    public async Task OnConnectedAsync(ScriptContext ctx)
    {
        var world = Chronicle.Memory(ctx);
        var global = ctx.Memory(Chronicle.MemoryName, global: true);
        var heroes = global.GetFact<List<string>>("personagens") ?? new List<string>();
        if (!heroes.Contains(world.World))
        {
            heroes.Add(world.World);
            global.SetFact("personagens", heroes);
        }

        ctx.Log.Info($"memória deste personagem (\"{world.World}\"): {world.EpisodeCount} lembranças, "
                     + $"{Chronicle.Places(ctx).Count} lugares, {Chronicle.Quests(ctx).Count} missões em andamento; "
                     + $"{heroes.Count} personagem(ns) acompanhados.");
        if (!ctx.Session.Capabilities.HasAll(CapabilityNames.CompanionSpawn, CapabilityNames.CompanionControl))
        {
            ctx.Log.Info("sem companion.spawn: a memória funciona, mas ela só fala no log.");
            return;
        }

        var ct = ctx.CancellationToken;
        var all = await ctx.Session.Companions.ListAsync(ct);
        var brisa = all.FirstOrDefault(c => c.Name == Chronicle.MemoryName) ?? await ctx.Session.Companions.SpawnAsync(name: Chronicle.MemoryName, ct: ct);
        Companion.Id = brisa.Id;
        try
        {
            await ctx.Session.Companions.FollowAsync(brisa.Id, minDistance: 3, ct: ct);
        }
        catch (ModBridgeUnavailableException)
        {
            // o jogo está com ela: segue quando soltar (Principal)
        }
    }

    public async Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        if (reason != DisconnectReasons.Shutdown || Companion.Id is not { } id)
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.DespawnAsync(id, ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para dispensar: {ex.Message}");
        }
    }
}
