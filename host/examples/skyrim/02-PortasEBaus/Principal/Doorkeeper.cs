// Doorkeeper — ação principal: chama a Brisa e a deixa seguindo você. O resto é por pedido: !abrir, !bau, !revistar
// (Eventos/player.chat/OnCommand.cs) e as ações "usar-objeto" (assíncrona, com o id) e "abrir-porta" (síncrona, sem
// argumentos: a porta do mock). Quando o jogo segura a Brisa (cena, diálogo), os pedidos viram um aviso.

public sealed class Doorkeeper : ModScript
{
    public override async Task OnStart(ScriptContext ctx)
    {
        if (await Brisa.EnsureAsync(ctx) is not { } id)
        {
            return;
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionInteract))
        {
            ctx.Log.Warn("a sessão não tem companion.interact (protocolo 1.9): a Brisa só segue.");
        }

        try
        {
            await ctx.Session.Companions.FollowAsync(id, minDistance: 3, ct: ctx.CancellationToken);
        }
        catch (ModBridgeUnavailableException ex)
        {
            ctx.Log.Info($"o jogo está com a Brisa ({ex.Message}).");
        }

        ctx.Log.Info($"diga !abrir [{Objects.MockDoor}], !bau [{Objects.MockChest}] ou !revistar <id> no chat.");
    }

    public override Task OnStop(ScriptContext ctx) => Brisa.DismissAsync(ctx);
}
