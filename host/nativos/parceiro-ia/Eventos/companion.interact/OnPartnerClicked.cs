// OnPartnerClicked — ação de evento "companion.interact": alguém clicou (botão direito) no parceiro.
//
// e.SourceId = quem clicou, e.TargetId = o companheiro; data "hand", "item" (o que estava na mão; vazio = mão vazia) e
// "sneaking".
// - agachado + clique COM um item na mão (qualquer jogador): é passar o item — o jogo entrega e equipa sozinho
//   (protocolo 1.4) e avisa com "companion.item_received", onde ficam o agradecimento e a memória
//   (Eventos/companion.item_received/OnItemReceived.cs). Aqui não há nada a fazer;
// - desligado (protocolo 1.6): só o "passar item" vale — um minério dado o cura e religa; o resto, só o log;
// - agachado + clique com a MÃO VAZIA do dono: no Minecraft, o jogo abre a mochila dele e nem avisa; nos outros, relatório (o nome dele, vida, o que está fazendo — com a etapa da tarefa
//   longa —, modo, equipamento) + o que ele sente por você;
// - clique normal do DONO: troca o modo (ação síncrona "trocar-modo"), com qualquer coisa na mão;
// - clique normal de OUTRO jogador (num servidor): só registra — quem manda no parceiro é o dono.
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

        var sneaking = e.GetBool("sneaking") == true;
        var item = e.GetString("item");
        if (sneaking && !string.IsNullOrEmpty(item))
        {
            if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionInventory))
            {
                Partner.WarnOnce(ctx, "semReceber", "sem companion.inventory: o parceiro não recebe itens (protocolo 1.4); agachado + clique com a mão vazia dá o relatório.");
            }

            return; // passar o item: quem cuida é o OnItemReceived
        }

        if (Partner.PoweredOff)
        {
            ctx.Log.Info($"{Partner.Name} está desligado: agachado + clique com um minério na mão (carvão, ferro...) o religa.");
            return;
        }

        var ownerId = Partner.OwnerId;
        var isOwner = ownerId is null || e.SourceId == ownerId;
        if (!isOwner)
        {
            ctx.Log.Info($"outro jogador ({Partner.NameOf(e.SourceId) ?? e.SourceId}) cumprimentou {Partner.Name}; só o dono troca o modo.");
            return;
        }

        if (sneaking)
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
            var owner = Partner.OwnerName;
            var feeling = owner is null ? string.Empty : $" De você: {PartnerTalk.Feeling(PartnerMemory.World(ctx).About(owner).Affinity)}.";
            var gear = await PartnerGear.RefreshAsync(ctx, id, ct);
            var equipment = gear is null ? string.Empty : $" Equipamento: {PartnerGear.Describe(gear, full: false)}.";
            var (task, step) = Partner.CurrentTask;
            var doing = task is null ? Partner.Describe(Partner.Current) : step is null ? task : $"{task} ({step})";
            var text = $"Eu sou {Partner.Name}. Vida {health:P0}; agora: {doing}; modo: {Partner.Describe(Partner.ChosenMode)}.{equipment}{feeling}";
            var reports = ctx.State.Increment("relatorios");
            ctx.Log.Info($"relatório de {Partner.Name} (#{reports}): {text}");
            await PartnerTalk.SayAsync(ctx, id, text, ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para montar o relatório: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Debug("não deu para montar o relatório: o jogo demorou a responder.");
        }
    }
}
