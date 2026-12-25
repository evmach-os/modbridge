// CollectNearestItem — ação assíncrona "coletar".
//
// 1. manda o assistente pegar o item mais próximo (argumento "raio", padrão 16 m);
// 2. espera o jogo avisar que terminou (companion.action_finished, via Compartilhado/Collector.cs);
// 3. manda entregar ao jogador e espera de novo; no fim, agradece.
// Concurrency = Skip: se o principal chamar de novo enquanto a coleta anterior não terminou, a chamada é
// ignorada (nada de dois "coletar" brigando pelo mesmo companheiro).

[Action("coletar", Description = "O assistente pega o item mais próximo e entrega ao jogador.", Concurrency = ActionConcurrency.Skip)]
public sealed class CollectNearestItem : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var id = Collector.AssistantId;
        if (id is null)
        {
            ctx.Log.Warn("o assistente ainda não chegou.");
            return;
        }

        var companions = ctx.Session.Companions;
        var radius = args.Get("raio", 16.0);
        var timeout = TimeSpan.FromSeconds(args.Get("limiteSegundos", 20.0));

        using (var pickUp = Collector.Expect(id, "pick_up"))
        {
            try
            {
                await companions.PickUpAsync(id, radius: radius, ct: ct);
            }
            catch (ModBridgeException ex)
            {
                // Normalmente: nenhum item no raio. Avisa no máximo a cada 30 s para não poluir o log.
                if (ctx.Time.Every("nada", TimeSpan.FromSeconds(30)))
                {
                    ctx.Log.Info($"nada para coletar por perto ({ex.Message}).");
                }

                return;
            }

            if (!await pickUp.WaitAsync(timeout, ct))
            {
                ctx.Log.Warn("o assistente não conseguiu pegar o item.");
                return;
            }
        }

        var collected = ctx.State.Increment("coletados");
        ctx.Log.Info($"item coletado ({collected} no total); levando ao jogador...");

        using (var give = Collector.Expect(id, "give"))
        {
            try
            {
                // targetId nulo = o dono; item nulo = o que está na mão; count 0 = a pilha toda.
                await companions.GiveAsync(id, ct: ct);
            }
            catch (ModBridgeException ex)
            {
                ctx.Log.Warn($"não deu para entregar: {ex.Message}");
                return;
            }

            if (!await give.WaitAsync(timeout, ct))
            {
                ctx.Log.Warn("a entrega não terminou a tempo.");
                return;
            }
        }

        var delivered = ctx.State.Increment("entregues");
        ctx.Log.Info($"entregue! ({delivered} no total)");
        try
        {
            await companions.SayAsync(id, "Aqui está!", ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"o assistente ficou sem palavras: {ex.Message}");
        }
    }
}
