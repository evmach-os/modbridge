// OnGesture — ação de evento "vr.gesture": o jogador fez um gesto com a mão no VR.
//
// e.GetString("gesture") diz qual (ver VrGestures), e.GetString("hand") a mão, e e.TargetId para quem ele aponta, se o jogo souber.
// Sem VR o evento não chega, e nada acontece.

[OnEvent("vr.gesture")]
public sealed class OnGesture : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var gesture = e.GetString("gesture");
        var hand = e.GetString("hand") == "left" ? VrHand.Left : VrHand.Right;
        ctx.Log.Info($"gesto: {gesture} ({hand}) {e.TargetId}");
        var ct = ctx.CancellationToken;
        if (ctx.Session.Capabilities.Has(CapabilityNames.VrHaptics))
        {
            // Um toque curto: "entendi".
            await ctx.Session.Vr.HapticsAsync(hand, 0.4, TimeSpan.FromMilliseconds(60), ct);
        }

        if (gesture is not (VrGestures.Beckon or VrGestures.Stop)
            || !ctx.Session.Capabilities.HasAll(CapabilityNames.CompanionSpawn, CapabilityNames.CompanionControl))
        {
            return;
        }

        foreach (var friend in await ctx.Session.Companions.ListAsync(ct))
        {
            if (gesture == VrGestures.Beckon)
            {
                await ctx.Session.Companions.FollowAsync(friend.Id, e.SourceId, ct: ct);
            }
            else
            {
                await ctx.Session.Companions.StopAsync(friend.Id, ct);
            }

            ctx.Log.Info($"{friend.Name}: {(gesture == VrGestures.Beckon ? "vindo" : "parado")}");
        }
    }
}
