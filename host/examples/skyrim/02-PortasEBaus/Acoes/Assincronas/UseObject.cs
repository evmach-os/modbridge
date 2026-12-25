// UseObject — ação assíncrona "usar-objeto": a Brisa usa um objeto (interact). Argumentos: "alvo" (o id; vazio = o
// mais perto à frente dela). A resposta do jogo só confirma que começou (data.accepted); o FIM — com o tipo do objeto,
// o estado e o motivo de uma falha — chega em companion.action_finished (Eventos/companion.action_finished/).
// Concurrency = Replace: um pedido novo troca o anterior.

[Action("usar-objeto", Concurrency = ActionConcurrency.Replace,
    Description = "A Brisa usa um objeto: abre/fecha uma porta, puxa uma alavanca, abre um baú, revista um corpo (alvo = o id).")]
public sealed class UseObject : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        if (Brisa.Id is not { } id || !ctx.Session.Capabilities.Has(CapabilityNames.CompanionInteract))
        {
            ctx.Log.Info("sem a Brisa (ou sem companion.interact): nada a usar.");
            return;
        }

        var target = args.Get<string?>("alvo", null);
        try
        {
            var reply = await ctx.Session.Companions.InteractAsync(id, string.IsNullOrWhiteSpace(target) ? null : target.Trim(), ct: ct);
            ctx.Log.Info($"interact em {(string.IsNullOrWhiteSpace(target) ? "o que estiver à frente" : target)}: "
                         + $"{(reply.Data.GetValueOrDefault("accepted")?.AsBool() == true ? "começou" : "o jogo não aceitou")}.");
        }
        catch (ModBridgeUnavailableException ex)
        {
            await Brisa.SayAsync(ctx, "Agora não dá.");
            ctx.Log.Info($"o jogo está com a Brisa: {ex.Message}");
        }
    }
}
