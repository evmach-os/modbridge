// Assistant — chama o assistente e decide o que ele faz a cada momento.
//
// Dois modos, alternados quando o jogador interage com ele (Eventos/companion.interact/ToggleMode.cs):
// - Seguir: acompanha o jogador (comportamento pronto ctx.Commands.FollowPlayer);
// - Coletar: a cada 3 s, se não estiver ocupado, roda a ação assíncrona "coletar" (pega o item mais próximo e
//   entrega ao jogador).
// O modo vive no Compartilhado/Collector.cs; este script guarda uma cópia no ctx.State para o modo sobreviver
// ao hot reload (campos estáticos zeram a cada recarga, o estado não).

public sealed class Assistant : ModScript
{
    private const string AssistantName = "Assistente";
    private const string FollowSlot = "seguir";

    public override async Task OnStart(ScriptContext ctx)
    {
        Collector.Mode = ctx.State.Get("modo", AssistantMode.Collect);

        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.CompanionSpawn, CapabilityNames.CompanionControl))
        {
            ctx.Log.Warn("a sessão não tem companion.spawn + companion.control: sem assistente.");
            return;
        }

        var ct = ctx.CancellationToken;
        var savedId = ctx.State.Get<string?>("assistente", null);
        var companions = await ctx.Session.Companions.ListAsync(ct);
        var assistant = companions.FirstOrDefault(c => c.Id == savedId)
                        ?? companions.FirstOrDefault(c => c.Name == AssistantName)
                        ?? await ctx.Session.Companions.SpawnAsync(name: AssistantName, ct: ct);

        Collector.AssistantId = assistant.Id;
        ctx.State.Set("assistente", assistant.Id);
        ctx.Log.Info($"{AssistantName} pronto ({assistant.Id}); modo: {Collector.Describe(Collector.Mode)}. Interaja com ele para trocar.");

        if (!caps.Has(CapabilityNames.EventsCompanion))
        {
            ctx.Log.Info("sem events.companion: o modo não troca por interação e a coleta espera pelo tempo-limite.");
        }
    }

    public override Task OnTick(ScriptContext ctx)
    {
        var id = Collector.AssistantId;
        if (id is null)
        {
            return Task.CompletedTask;
        }

        var mode = Collector.Mode;
        ctx.State.Set("modo", mode);

        if (mode == AssistantMode.Follow)
        {
            if (!ctx.Commands.IsRunning(FollowSlot))
            {
                ctx.Commands.Run(ctx.Commands.FollowPlayer(id, minDistance: 2, maxDistance: 8), FollowSlot);
            }

            return Task.CompletedTask;
        }

        ctx.Commands.Cancel(FollowSlot);
        if (ctx.Time.Every("coleta", TimeSpan.FromSeconds(3)) && !ctx.Actions.IsRunning("coletar"))
        {
            ctx.Actions.Run("coletar");
        }

        return Task.CompletedTask;
    }

    public override async Task OnStop(ScriptContext ctx)
    {
        var id = Collector.AssistantId;
        if (ctx.StopReason != ScriptStopReason.Shutdown || id is null)
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.DespawnAsync(id, ctx.CancellationToken);
            ctx.State.Remove("assistente");
            ctx.Log.Info($"{AssistantName} dispensado. Itens entregues nesta sessão de trabalho: veja o estado da ação \"coletar\".");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para dispensar o assistente: {ex.Message}");
        }
    }
}
