// OnRule — a mão fechou nas costas: a mesma mão vibra. Só as regras sem Action chegam aqui.

[OnEvent("vr.rule")]
public sealed class OnRule : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var left = e.GetString("hand") == "left";
        ctx.Log.Info($"regra: {e.GetString("rule")} ({(left ? "esquerda" : "direita")})");
        await ctx.Session.Vr.HapticsAsync(left ? VrHand.Left : VrHand.Right, 0.6, TimeSpan.FromMilliseconds(200), ctx.CancellationToken);
    }
}
