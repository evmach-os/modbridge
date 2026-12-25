// OnHurt — ação de evento "entity.damaged": o jogador apanhou de alguém → vira e revida (no máximo a cada 1,5 s).

[OnEvent("entity.damaged")]
public sealed class OnHurt : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var caps = ctx.Session.Capabilities;
        if (string.IsNullOrEmpty(e.TargetId) || !caps.HasAll(CapabilityNames.PlayerQuery, CapabilityNames.PlayerAttack))
        {
            return;
        }

        var me = await ctx.Session.Player.GetAsync(ct: ctx.CancellationToken);
        if (e.SourceId != me.Id || e.TargetId == me.Id || !ctx.Time.Every("revide", TimeSpan.FromSeconds(1.5)))
        {
            return;
        }

        try
        {
            await ctx.Session.Player.AttackAsync(e.TargetId, ct: ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Info($"não deu para revidar: {ex.Message}");
        }
    }
}
