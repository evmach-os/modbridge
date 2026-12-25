// ToggleMode — ação de evento "companion.interact": alterna o modo do assistente.
//
// Só reage quando o alvo da interação (e.TargetId) é o nosso assistente. Ao passar para "seguir", cancela a
// coleta em andamento (ctx.Actions.Cancel); o principal cuida do resto no próximo tick.

[OnEvent("companion.interact")]
public sealed class ToggleMode : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Collector.AssistantId;
        if (id is null || e.TargetId != id)
        {
            return; // outro companheiro
        }

        var mode = Collector.Toggle();
        var changes = ctx.State.Increment("trocas");
        ctx.Log.Info($"modo → {Collector.Describe(mode)} ({changes}ª troca).");
        if (mode == AssistantMode.Follow)
        {
            ctx.Actions.Cancel("coletar");
        }

        try
        {
            var line = mode == AssistantMode.Follow ? "Certo, vou com você." : "Deixa comigo, vou catar tudo!";
            await ctx.Session.Companions.SayAsync(id, line, ct: ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o assistente não respondeu: {ex.Message}");
        }
    }
}
