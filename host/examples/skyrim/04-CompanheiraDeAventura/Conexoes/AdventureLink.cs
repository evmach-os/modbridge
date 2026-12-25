// AdventureLink — conexão: chama (ou reencontra) a Brisa ao conectar e a dispensa no fim do projeto. No Skyrim de
// verdade ela é uma seguidora gravada no save — troque DismissOnStop para false para ela ficar com você.

public sealed class AdventureLink : IConnectionHandler
{
    private const bool DismissOnStop = true;

    public async Task OnConnectedAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.CompanionSpawn, CapabilityNames.CompanionControl))
        {
            ctx.Log.Warn("a sessão não tem companion.spawn + companion.control: sem companheira.");
            return;
        }

        var ct = ctx.CancellationToken;
        var all = await ctx.Session.Companions.ListAsync(ct);
        var saved = ctx.State.Get<string?>("brisa", null);
        var brisa = all.FirstOrDefault(c => c.Id == saved) ?? all.FirstOrDefault(c => c.Name == Aventura.Name)
                    ?? await ctx.Session.Companions.SpawnAsync(name: Aventura.Name, ct: ct);
        Aventura.Id = brisa.Id;
        ctx.State.Set("brisa", brisa.Id);
        Aventura.Mode = ctx.State.Get("modo", "seguir");
        Aventura.Held = brisa.Extra.TryGetValue("control", out var c) && c.AsString() == "game" ? "game" : null;
        await Aventura.ApplyModeAsync(ctx);
        ctx.Log.Info($"{Aventura.Name} pronta ({brisa.Id}). !ajuda no chat.");
    }

    public async Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        if (reason != DisconnectReasons.Shutdown || !DismissOnStop || Aventura.Id is not { } id)
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.DespawnAsync(id, ctx.CancellationToken);
            ctx.State.Remove("brisa");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para dispensar a {Aventura.Name}: {ex.Message}");
        }
    }
}
