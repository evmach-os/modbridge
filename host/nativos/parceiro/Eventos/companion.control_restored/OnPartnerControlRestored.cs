// OnPartnerControlRestored — ação de evento "companion.control_restored" (protocolo 1.9, CONTRACTS §22.5): o jogo
// SOLTOU o corpo dela. A ordem de antes não volta sozinha no jogo: quem decide é o host — o Principal entra de novo no
// modo escolhido (re-emite o "seguir") e retoma a tarefa interrompida (Compartilhado/PartnerControl.cs).
//
// e.SourceId = a companheira; data "cause" (a mesma do released). Depois de uma queda, no Skyrim, ela comenta curto (no
// Minecraft quem fala é o companion.rebooted). Outra companheira: ignorada.

[OnEvent("companion.control_restored")]
public sealed class OnPartnerControlRestored : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null || e.SourceId != id || !PartnerControl.Restore())
        {
            return;
        }

        var cause = e.GetString("cause");
        ctx.Log.Info($"o jogo soltou {Partner.Name} (depois de {PartnerControl.Describe(cause)}): de volta ao modo {Partner.Describe(Partner.ChosenMode)}.");
        if (cause == "downed" && !PartnerGame.IsMinecraft)
        {
            await PartnerControl.CommentAsync(ctx, "Ufa... de pé de novo. Vamos.", ctx.CancellationToken);
        }
    }
}
