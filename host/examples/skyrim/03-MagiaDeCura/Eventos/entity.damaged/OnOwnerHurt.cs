// OnOwnerHurt — ação de evento "entity.damaged": alguém machucou o DONO (e.SourceId = atingido, e.TargetId = quem bateu, que não é a
// Brisa)? Ela usa fogo em quem bateu ("flames" no mock; no máximo a cada 3 s). Sem a habilidade, nada.

[OnEvent("entity.damaged")]
public sealed class OnOwnerHurt : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (Brisa.Id is not { } id || string.IsNullOrEmpty(e.TargetId) || e.TargetId == id
            || Spells.Find(ctx, "flames") is not { } fire || !ctx.Time.Every("fogo", TimeSpan.FromSeconds(3)))
        {
            return;
        }

        var owner = ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery)
            ? await ctx.Session.Player.GetAsync(ct: ctx.CancellationToken)
            : null;
        if (owner is null || e.SourceId != owner.Id)
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.UseAbilityAsync(id, fire, e.TargetId, ct: ctx.CancellationToken);
            await Brisa.SayAsync(ctx, "Sai de perto dele!");
        }
        catch (ModBridgeUnavailableException)
        {
            ctx.Log.Info("o jogo está com a Brisa: sem fogo agora.");
        }
    }
}
