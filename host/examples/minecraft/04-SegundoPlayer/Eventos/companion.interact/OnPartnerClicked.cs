// OnPartnerClicked — ação de evento "companion.interact": o dono clicou (botão direito) no parceiro.
//
// e.SourceId = quem clicou, e.TargetId = o companheiro; data "hand", "item" (vazio = mão vazia) e "sneaking".
// - clique normal do DONO: troca o modo (ação síncrona "trocar-modo");
// - clique agachado do dono com a MÃO VAZIA: o parceiro fala um relatório (o nome dele, vida, o que está fazendo, modo);
// - clique agachado COM um item na mão: no protocolo 1.4 é passar o item ao parceiro (o jogo entrega e ele equipa
//   sozinho, evento "companion.item_received") — aqui não há nada a fazer;
// - clique de OUTRO jogador (num servidor): só registra — quem manda no parceiro é o dono.
// Clique em outro companheiro (de outro jogador, ou de outro projeto): ignorado.

[OnEvent("companion.interact")]
public sealed class OnPartnerClicked : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null || e.TargetId != id)
        {
            return;
        }

        if (e.GetBool("sneaking") == true && !string.IsNullOrEmpty(e.GetString("item")))
        {
            return; // passou um item ao parceiro (protocolo 1.4): não é relatório
        }

        var ownerId = Partner.OwnerId;
        if (ownerId is not null && e.SourceId != ownerId)
        {
            ctx.Log.Info($"outro jogador ({e.SourceId}) cumprimentou {Partner.Name}; só o dono troca o modo.");
            return;
        }

        if (e.GetBool("sneaking") == true)
        {
            await ReportStatusAsync(ctx, id);
            return;
        }

        ctx.Actions.Run(Partner.CycleAction);
    }

    private static async Task ReportStatusAsync(ScriptContext ctx, string id)
    {
        var ct = ctx.CancellationToken;
        try
        {
            var partner = await ctx.Session.Companions.TryGetAsync(id, ct);
            if (partner is null)
            {
                return;
            }

            var health = partner.MaxHealth > 0 ? partner.HealthFraction : 1.0;
            var text = $"Eu sou {Partner.Name}. Vida {health:P0}; agora: {Partner.Describe(Partner.Current)}; modo: {Partner.Describe(Partner.ChosenMode)}.";
            var reports = ctx.State.Increment("relatorios");
            ctx.Log.Info($"relatório de {Partner.Name} (#{reports}): {text}");
            await PartnerTalk.SayAsync(ctx, id, text, ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para montar o relatório: {ex.Message}");
        }
    }
}
