// Announce — ação assíncrona "anunciar": manda uma mensagem no chat (ou no log, sem player.chat).
//
// POR QUE Concurrency = Queue: anúncios chegam de vários lugares ao mesmo tempo (anoiteceu, modo construtor,
// "!status"). Na FILA eles saem na ordem em que foram pedidos, um de cada vez, com um respiro de 1,2 s entre eles —
// nenhum se perde e o chat não é inundado.
//   - Replace cortaria o anúncio anterior no meio da espera;
//   - Skip perderia anúncios pedidos enquanto outro está saindo;
//   - Parallel mandaria tudo junto, fora de ordem.
// POR QUE ASSÍNCRONA: precisa esperar (o respiro), e o chat é uma chamada ao jogo cujo erro queremos tratar aqui.
//
// Atenção no multiplayer: o chat é público — os outros jogadores veem os anúncios. As mensagens começam com
// "[ModBridge]" (e não com "!"), então o handler de comandos as ignora.
// Argumento "mensagem" (texto).

[Action(Reflex.AnnounceAction, Description = "Manda uma mensagem no chat, em fila (argumento mensagem).", Concurrency = ActionConcurrency.Queue)]
public sealed class Announce : IAsyncAction
{
    private static readonly TimeSpan Breather = TimeSpan.FromMilliseconds(1200);

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var message = args.Get("mensagem", "[ModBridge] Reflexos de ação e reação ativos.");
        ctx.State.Increment("anuncios");
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            ctx.Log.Info(message);
            return;
        }

        try
        {
            await ctx.Session.Player.ChatAsync(message, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Info($"{message} (chat indisponível: {ex.Message})");
        }

        await Task.Delay(Breather, ct);
    }
}
