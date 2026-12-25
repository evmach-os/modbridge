// OnPartnerRecovered — ação de evento "companion.recovered" (protocolo 1.9): ela LEVANTOU depois da queda. Quem devolve
// o controle é o companion.control_restored (e o Principal, pelo extra["control"]); aqui só o log. No Minecraft o
// recovered sai junto com o companion.rebooted, que já cuida de tudo.
//
// e.SourceId = a companheira; data "health".

[OnEvent("companion.recovered")]
public sealed class OnPartnerRecovered : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null || e.SourceId != id || PartnerGame.IsMinecraft)
        {
            return Task.CompletedTask;
        }

        var health = e.GetDouble("health");
        ctx.Log.Info($"{Partner.Name} levantou{(health is { } h ? $" (vida {h:0.#})" : string.Empty)}.");
        return Task.CompletedTask;
    }
}
