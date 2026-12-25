// FoeDown — ação de evento "entity.died": um inimigo caiu perto. Com a calma de volta (combate antes de comentário),
// ela revista o corpo (saquear = interact NO CORPO, ação "usar-objeto") e comenta. Quem morreu foi o dono ou ela? Nada.

[OnEvent("entity.died")]
public sealed class FoeDown : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (Aventura.Id is not { } id || e.SourceId == id || string.IsNullOrEmpty(e.SourceId)
            || !ctx.Session.Capabilities.Has(CapabilityNames.CompanionInteract) || !ctx.State.Get("saquear", true))
        {
            return;
        }

        Aventura.Hit(); // ainda é a luta: o comentário espera
        ctx.Actions.Run("usar-objeto", ActionArgs.Of(("alvo", e.SourceId), ("motivo", "revistar")));
        await Aventura.CommentAsync(ctx, "Esse não levanta mais.");
    }
}
