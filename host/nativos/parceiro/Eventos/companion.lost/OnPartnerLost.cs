// OnPartnerLost — ação de evento "companion.lost" (protocolo 1.9): ela ficou PARA TRÁS (longe demais do dono, ou em
// outra célula no Skyrim). O jogo não a teletransporta sozinho: o host decide — pede para seguir de novo (o follow do
// jogo acha o caminho; no Skyrim, atravessa a porta da célula) e guarda o fato.
//
// e.SourceId = a companheira; data "distance_m" e "reason" (far, other_cell). Outra companheira: ignorada.
// O mock não simula o lost (CONTRACTS §22.7).

[OnEvent("companion.lost")]
public sealed class OnPartnerLost : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null || e.SourceId != id || Partner.PoweredOff)
        {
            return Task.CompletedTask;
        }

        var reason = e.GetString("reason") ?? "far";
        var distance = e.GetDouble("distance_m");
        ctx.Log.Warn($"{Partner.Name} ficou para trás ({(reason == "other_cell" ? "em outro lugar" : "longe")}{(distance is { } d ? $", {d:0} m" : string.Empty)}): vai seguir de novo.");
        if (ctx.Time.Every("perdida", TimeSpan.FromMinutes(5)))
        {
            PartnerMemory.Note(ctx, $"Fiquei para trás{(reason == "other_cell" ? " em outro lugar" : string.Empty)} e tive que alcançar {Partner.OwnerName ?? "o dono"}.", "perdida", 0.3, Partner.OwnerName);
        }

        if (!PartnerControl.GameHolds && !Partner.OnErrand(ctx) && Partner.ChosenMode == PartnerState.Follow)
        {
            Partner.Current = null;
            Partner.RequestFollow(); // o Principal re-emite o "seguir"
        }

        return Task.CompletedTask;
    }
}
