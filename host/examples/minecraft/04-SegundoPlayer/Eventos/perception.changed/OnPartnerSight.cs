// OnPartnerSight — ação de evento "perception.changed": o que o PARCEIRO vê mudou.
//
// Chega quando a visão/audição de um observador muda (capacidade events.perception): e.SourceId = o observador;
// data "gained_seen" (quem entrou na vista), "lost_seen" e "heard". Se o parceiro passou a ver um mob hostil,
// vira uma DICA para o cérebro (Partner.HintThreat): no próximo "pensamento", se esse hostil estiver perto do dono,
// ele tem prioridade na defesa. A decisão continua num lugar só (o Principal).
//
// Num servidor com o ModBridge, o relé só repassa perception.changed dos observadores que são seus.

[OnEvent("perception.changed")]
public sealed class OnPartnerSight : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null || e.SourceId != id || !ctx.Session.Capabilities.Has(CapabilityNames.NpcQuery))
        {
            return;
        }

        var gained = e.GetStringList("gained_seen");
        foreach (var seenId in gained)
        {
            if (string.IsNullOrEmpty(seenId) || seenId == Partner.OwnerId)
            {
                continue;
            }

            EntityState? npc;
            try
            {
                npc = await ctx.Session.Npcs.TryGetAsync(seenId, ctx.CancellationToken);
            }
            catch (ModBridgeException)
            {
                return; // sem acesso agora: o cérebro ainda procura ameaças sozinho
            }

            if (npc is not { Alive: true } || !npc.IsHostile)
            {
                continue;
            }

            Partner.HintThreat(npc.Id);
            var sightings = ctx.State.Increment("hostisAvistados");
            var name = string.IsNullOrEmpty(npc.Name) ? npc.Type : npc.Name;
            ctx.Log.Info($"o parceiro avistou {name} ({sightings}º hostil avistado).");
            break;
        }
    }
}
