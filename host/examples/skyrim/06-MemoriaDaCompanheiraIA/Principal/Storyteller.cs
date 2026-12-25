// Storyteller — ação principal: a cada 0,5 s solta o comentário guardado (se a luta acabou) e, a cada 2 s, confere se
// o jogo soltou a Brisa (extra["control"]) para ela voltar a seguir — a ordem anterior não volta sozinha.

public sealed class Storyteller : ModScript
{
    private bool _held;

    public override async Task OnTick(ScriptContext ctx)
    {
        if (ctx.Time.Every("comentarios", TimeSpan.FromMilliseconds(500)))
        {
            await Companion.FlushAsync(ctx);
        }

        if (Companion.Id is not { } id || !ctx.Time.Every("controle", TimeSpan.FromSeconds(2)))
        {
            return;
        }

        var me = await ctx.Session.Companions.TryGetAsync(id, ctx.CancellationToken);
        var held = me is not null && me.Extra.TryGetValue("control", out var c) && c.AsString() == "game";
        if (_held && !held)
        {
            try
            {
                await ctx.Session.Companions.FollowAsync(id, minDistance: 3, ct: ctx.CancellationToken);
            }
            catch (ModBridgeUnavailableException)
            {
                held = true;
            }
        }

        _held = held;
    }
}
