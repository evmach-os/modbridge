// StartTour — conexão com o jogo: confere as capacidades e começa o passeio.
//
// OnConnectedAsync (início do projeto, cada hot reload e quando o jogo reconecta): player.movement é obrigatória;
// player.look (girar), player.chat (narração), player.jump e entity.parameters (emotes, pausa pelo avatar) são
// opcionais — o que faltar vira aviso e o passeio segue sem essa parte. Depois dispara a ação "passeio".
//
// OnDisconnectedAsync: o host já cancelou as ações; ao encerrar o projeto, garante o avatar parado.

public sealed class StartTour : IConnectionHandler
{
    public Task OnConnectedAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.PlayerMovement))
        {
            ctx.Log.Warn("a sessão não tem player.movement: o guia fica parado.");
            return Task.CompletedTask;
        }

        var missing = new[]
            {
                CapabilityNames.PlayerLook,
                CapabilityNames.PlayerChat,
                CapabilityNames.PlayerJump,
                CapabilityNames.EntityParameters,
            }
            .Where(c => !caps.Has(c))
            .ToList();
        if (missing.Count > 0)
        {
            ctx.Log.Info($"sem {string.Join(", ", missing)}: o passeio segue sem essa(s) parte(s).");
        }

        if (caps.Has(CapabilityNames.EntityParameters))
        {
            ctx.Log.Info($"pausa pelo avatar: toggle bool \"{Guide.PauseParameter}\" (ou fique AFK).");
        }

        ctx.Actions.Run("passeio");
        return Task.CompletedTask;
    }

    public async Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        if (reason == DisconnectReasons.SessionClosed)
        {
            return;
        }

        await Guide.StopWalkingAsync(ctx);
    }
}
