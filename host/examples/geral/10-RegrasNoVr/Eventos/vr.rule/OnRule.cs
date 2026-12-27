// OnRule — ação de evento "vr.rule": o jogador fez um dos gestos criados em Principal/Rules.cs.

[OnEvent("vr.rule")]
public sealed class OnRule : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var rule = e.GetString("rule");
        ctx.Log.Info($"regra: {rule} ({e.GetString("hand")})");
        if (!ctx.Session.Capabilities.HasAll(CapabilityNames.CompanionSpawn, CapabilityNames.CompanionControl))
        {
            return;
        }

        var ct = ctx.CancellationToken;
        foreach (var friend in await ctx.Session.Companions.ListAsync(ct))
        {
            if (rule == "chamar")
            {
                await ctx.Session.Companions.FollowAsync(friend.Id, e.SourceId, ct: ct);
            }
            else
            {
                await ctx.Session.Companions.StopAsync(friend.Id, ct);
            }

            ctx.Log.Info($"{friend.Name}: {(rule == "chamar" ? "vindo" : "parado")}");
        }
    }
}
