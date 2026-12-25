// CollectAndDeliver — ação assíncrona "coletar-entregar": o parceiro pega o item mais próximo e entrega ao dono.
//
// 1. manda pegar o item mais próximo no raio (pick_up) e espera o jogo avisar o fim (companion.action_finished,
//    via Partner.Expect — registrado ANTES do comando para não perder o evento);
// 2. manda entregar ao dono (give: alvo nulo = o dono, item nulo = o último item que ele pegou e ainda carrega —
//    protocolo 1.4: a espada da mão fica com ele —, quantidade 0 = a pilha toda) e espera;
// 3. conta os itens entregues na MEMÓRIA — neste mundo e no total de todos os mundos (PartnerMemory.CountDelivery;
//    a cada 10, vira uma lembrança) — e comemora junto com a lembrança, a cada 10 ("Já são 20 itens neste mundo!").
//    Entregar cada item já se vê no jogo: um "Aqui está!" a cada 3 s só encheria o chat.
// Sem events.companion, não há aviso de fim: espera 6 s e segue (a entrega falha sozinha se não pegou nada).
//
// Concurrency = Skip: o Principal pede uma coleta a cada 3 s no modo "coletar"; se a anterior ainda não terminou,
// o pedido é ignorado (nunca dois "pegar" brigando pelo mesmo parceiro).
// Argumento opcional "raio" (m, padrão 12).

[Action(Partner.CollectAction, Description = "O parceiro pega o item mais próximo e entrega ao dono.", Concurrency = ActionConcurrency.Skip)]
public sealed class CollectAndDeliver : IAsyncAction
{
    private static int _lastDelivered;

    /// <summary>A última coleta entregou um item? (A tarefa útil "recolher" para quando não acha mais nada.)</summary>
    public static bool LastDelivered => Volatile.Read(ref _lastDelivered) == 1;

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        Volatile.Write(ref _lastDelivered, 0);
        var id = Partner.CompanionId;
        if (id is null || Partner.PoweredOff)
        {
            ctx.Log.Info(id is null ? "o parceiro ainda não chegou." : "o parceiro está desligado.");
            return;
        }

        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.CompanionControl))
        {
            Partner.WarnOnce(ctx, "coletaSemControle", "sem companion.control: o parceiro não coleta.");
            return;
        }

        var withEvents = caps.Has(CapabilityNames.EventsCompanion);
        var timeout = TimeSpan.FromSeconds(withEvents ? 20 : 6);
        var radius = Math.Clamp(args.Get("raio", Partner.CollectRadius), 1, 32);
        var companions = ctx.Session.Companions;

        try
        {
            using (var pickUp = Partner.Expect(id, "pick_up"))
            {
                try
                {
                    await companions.PickUpAsync(id, radius: radius, ct: ct);
                }
                catch (ModBridgeException ex) when (!Partner.IsDegraded(ex))
                {
                    // Normalmente: nenhum item no raio. Avisa no máximo a cada 30 s para não poluir o log.
                    if (ctx.Time.Every("nadaParaColetar", TimeSpan.FromSeconds(30)))
                    {
                        ctx.Log.Info($"nada para coletar por perto ({ex.Message}).");
                    }

                    return;
                }

                var picked = await pickUp.WaitAsync(timeout, ct);
                if (withEvents && !picked)
                {
                    ctx.Log.Info("o parceiro não conseguiu pegar o item.");
                    return;
                }
            }

            ctx.State.Increment("coletados");

            using (var give = Partner.Expect(id, "give"))
            {
                try
                {
                    await companions.GiveAsync(id, ct: ct);
                }
                catch (ModBridgeException ex) when (!Partner.IsDegraded(ex))
                {
                    ctx.Log.Info($"nada para entregar ({ex.Message}).");
                    return;
                }

                var given = await give.WaitAsync(timeout, ct);
                if (withEvents && !given)
                {
                    ctx.Log.Warn("a entrega não terminou a tempo.");
                    return;
                }
            }

            Volatile.Write(ref _lastDelivered, 1);
            var delivered = PartnerMemory.CountDelivery(ctx);
            ctx.Log.Info($"item entregue ao dono ({delivered.World} neste mundo, {delivered.Total} em todos).");
            if (delivered.World % 10 == 0)
            {
                await PartnerTalk.SayAsync(ctx, id, $"Já juntei {delivered.World} itens neste mundo.", ct);
            }
        }
        catch (ModBridgeException ex) when (Partner.IsDegraded(ex))
        {
            Partner.WarnOnce(ctx, "coletaRecusada", $"o jogo não deixou o parceiro coletar ({ex.Message}).");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"coleta interrompida: {ex.Message}");
        }
        finally
        {
            // Pegar e entregar substituem o "seguir" do parceiro: o Principal manda seguir de novo.
            Partner.RequestFollow();
        }
    }
}
