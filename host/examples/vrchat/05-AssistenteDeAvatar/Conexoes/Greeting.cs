// Greeting — conexão com o jogo: cumprimenta ao conectar e arruma a casa ao sair.
//
// OnConnectedAsync: mensagem de boas-vindas no chatbox e um aceno; avisa se o toggle MB_Assistente não existe no
// avatar (o assistente fica ligado, só não dá para desligar pelo menu).
// OnDisconnectedAsync: desliga a captura de tela se foi este projeto que ligou.

public sealed class Greeting : IConnectionHandler
{
    public async Task OnConnectedAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        Chatbox.Post("Assistente de avatar no ar!");
        if (caps.Has(CapabilityNames.EntityParameters))
        {
            Reactions.Emote(ctx, Reactions.WaveEmote);
        }

        if (!caps.HasAll(CapabilityNames.EntityParameters, CapabilityNames.PlayerQuery))
        {
            return;
        }

        try
        {
            var me = await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken);
            if (!me.HasParameter(Assistant.ToggleParameter))
            {
                ctx.Log.Info($"o avatar não tem o parâmetro bool \"{Assistant.ToggleParameter}\": crie um toggle com esse nome para ligar/desligar o assistente pelo menu.");
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para ler o avatar: {ex.Message}");
        }
    }

    public async Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        await Vision.StopIfStartedAsync(ctx);
        ctx.Log.Info($"assistente encerrado ({reason}).");
    }
}
