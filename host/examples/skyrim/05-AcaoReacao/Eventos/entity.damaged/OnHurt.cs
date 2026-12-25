// OnHurt — ação de evento "entity.damaged": o JOGADOR apanhou de alguém (não de queda): vira para quem bateu e revida
// (no máximo a cada 1,5 s). Conta as pancadas no ctx.State.

[OnEvent("entity.damaged")]
public sealed class OnHurt : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var caps = ctx.Session.Capabilities;
        if (string.IsNullOrEmpty(e.TargetId) || !caps.Has(CapabilityNames.PlayerQuery))
        {
            return;
        }

        var ct = ctx.CancellationToken;
        var me = await ctx.Session.Player.GetAsync(ct: ct);
        if (e.SourceId != me.Id || e.TargetId == me.Id)
        {
            return;
        }

        var hits = ctx.State.Increment("pancadas");
        ctx.Log.Info($"apanhei de {e.TargetId} ({hits}ª vez).");
        if (!caps.Has(CapabilityNames.PlayerAttack) || !ctx.Time.Every("revide", Hero.StrikeEvery))
        {
            return;
        }

        try
        {
            if (caps.Has(CapabilityNames.PlayerLook))
            {
                await ctx.Session.Player.LookAtEntityAsync(e.TargetId, ct: ct);
            }

            await ctx.Session.Player.AttackAsync(e.TargetId, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Info($"não deu para revidar: {ex.Message}");
        }
    }
}
