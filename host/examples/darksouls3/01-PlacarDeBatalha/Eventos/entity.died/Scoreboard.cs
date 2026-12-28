// Scoreboard — ação de evento "entity.died": o placar da sessão, que continua depois de fechar o jogo.
//
// O Dark Souls III não diz quem derrubou quem: o placar conta quem caiu por perto. Estado em ctx.State:
// "quedas" (suas), "derrubados" (os outros), "sequencia" e "recorde" (derrubados sem você cair).

[OnEvent("entity.died")]
public sealed class Scoreboard : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (await IsPlayerAsync(ctx, e.SourceId))
        {
            var streak = ctx.State.Get("sequencia", 0L);
            ctx.State.Set("sequencia", 0L);
            ctx.Log.Warn($"você caiu pela {ctx.State.Increment("quedas")}ª vez, depois de {streak} derrubado(s) seguido(s).");
            return;
        }

        var now = ctx.State.Increment("sequencia");
        var record = Math.Max(now, ctx.State.Get("recorde", 0L));
        ctx.State.Set("recorde", record);
        ctx.Log.Info($"derrubados: {ctx.State.Increment("derrubados")}. Sequência: {now}; recorde: {record}.");
    }

    private static async Task<bool> IsPlayerAsync(ScriptContext ctx, string? id)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            return false;
        }

        try
        {
            return (await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken)).Id == id;
        }
        catch (ModBridgeException)
        {
            return false; // sem partida aberta
        }
    }
}
