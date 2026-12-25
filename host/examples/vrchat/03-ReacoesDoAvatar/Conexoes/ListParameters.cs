// ListParameters — conexão com o jogo: confere as capacidades e lista os parâmetros do avatar.
//
// Útil para descobrir os nomes: o VRChat informa os parâmetros do avatar atual (pelo OSCQuery), e eles aparecem
// em EntityState.parameters do jogador local (GetParameters() devolve como objetos .NET). A capacidade
// entity.parameters pode trazer params["writable"] com os nomes que dá para ajustar.

public sealed class ListParameters : IConnectionHandler
{
    public async Task OnConnectedAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.EntityParameters))
        {
            ctx.Log.Warn("a sessão não tem entity.parameters: nenhum parâmetro de avatar vai chegar (nada para reagir).");
            return;
        }

        IReadOnlyList<string> writable = caps.GetParam(CapabilityNames.EntityParameters, "writable")?.AsStringList() ?? [];
        if (writable.Count > 0)
        {
            ctx.Log.Info($"parâmetros graváveis declarados pelo jogo: {string.Join(", ", writable.Take(20))}{(writable.Count > 20 ? "..." : string.Empty)}");
        }

        if (!caps.Has(CapabilityNames.PlayerQuery))
        {
            return;
        }

        try
        {
            var me = await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken);
            var parameters = me.GetParameters();
            if (parameters.Count == 0)
            {
                ctx.Log.Info("o avatar ainda não informou parâmetros (no VRChat, troque de avatar ou reabra o OSC para atualizar).");
            }
            else
            {
                var names = parameters.Keys.Order(StringComparer.Ordinal).Take(30).ToList();
                ctx.Log.Info($"parâmetros do avatar ({parameters.Count}): {string.Join(", ", names)}{(parameters.Count > names.Count ? "..." : string.Empty)}");
            }

            if (!me.HasParameter(Avatar.ToggleParameter))
            {
                ctx.Log.Info($"dica: crie no avatar um parâmetro bool \"{Avatar.ToggleParameter}\" com um toggle no menu (ou mude Avatar.ToggleParameter) para ver o emote.");
            }

            if (me.GetParameter(Avatar.AfkParameter, false))
            {
                ctx.Log.Info("o avatar já está AFK agora.");
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Info($"não deu para ler o jogador agora: {ex.Message}");
        }
    }

    public Task OnDisconnectedAsync(ScriptContext ctx, string reason) => Task.CompletedTask;
}
