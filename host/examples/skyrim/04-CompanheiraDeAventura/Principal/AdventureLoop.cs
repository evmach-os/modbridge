// AdventureLoop — ação principal: o "relógio" da companheira, a cada 0,5 s:
// 1. confere o estado do jogo (extra["control"]): se um evento de controle se perdeu, o estado manda (idempotente);
// 2. com o jogo segurando: não manda NADA;
// 3. com calma: solta um comentário guardado (combate antes de comentário) e guarda o modo no ctx.State.

public sealed class AdventureLoop : ModScript
{
    public override async Task OnTick(ScriptContext ctx)
    {
        if (Aventura.Id is not { } id || !ctx.Time.Every("relogio", TimeSpan.FromMilliseconds(500)))
        {
            return;
        }

        ctx.State.Set("modo", Aventura.Mode);
        var me = await ctx.Session.Companions.TryGetAsync(id, ctx.CancellationToken);
        if (me is not null && me.Extra.TryGetValue("control", out var c))
        {
            var game = c.AsString() == "game";
            if (game && Aventura.Held is null)
            {
                Aventura.Held = me.Extra.TryGetValue("control_cause", out var cause) ? cause.AsString() : "game";
                ctx.Log.Info($"(pelo estado) o jogo pegou a {Aventura.Name}: {Aventura.Held}.");
            }
            else if (!game && Aventura.Held is not null)
            {
                await ControlRestored.ResumeAsync(ctx, "estado do jogo");
            }
        }

        if (Aventura.Held is null)
        {
            await Aventura.FlushCommentAsync(ctx);
        }
    }
}
