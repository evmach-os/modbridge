// HandOver — ação assíncrona "entregar-item": o parceiro entrega itens que carrega a um jogador (é o "!me-da" e o
// "!entregar <jogador>"; na versão com IA, a ferramenta entregar_itens).
//
// 1. acha o jogador ("para": nome ou ID; vazio = o dono) e o item no que ele carrega (PartnerGear.FindCarried:
//    "pão", "ferro" = ferro bruto, "espada", "picareta", "minecraft:bread"...). Item vazio ou "tudo" = tudo o que está
//    na MOCHILA (o que ele coletou, minerou ou ganhou — nunca a arma da mão nem a armadura do corpo). Sem
//    companion.inventory, vai pelo apelido/ID e o jogo diz se ele tem; item vazio = o último que ele pegou (protocolo
//    1.4: "give" sem item);
// 2. para cada item, manda entregar (give; quantidade 0 = a pilha toda) e espera o jogo avisar o fim
//    (companion.action_finished com action = "give", via Partner.Expect);
// 3. conta a entrega na MEMÓRIA (como a coleta: neste mundo e no total) e relê o inventário (se ele deu a arma, fica
//    sem — e para de enfrentar hostis até ganhar outra);
// 4. deixa o resultado em Partner.Report (argumento "pedido"): "ok: entreguei pão x2 a Ana" ou "erro: ...". É o que a
//    ferramenta da IA devolve ao modelo (se ela desistiu de esperar, o parceiro fala o resultado ele mesmo).
//
// Concurrency = Skip. É uma TAREFA (Partner.Errands): o cérebro não manda seguir nem coletar enquanto ela roda.
// Argumentos: "para" (jogador; vazio = o dono), "item" (apelido ou ID; vazio/"tudo" = a mochila toda), "quantidade"
// (0 = a pilha toda, o padrão), "avisar" (padrão true; false = não fala o "Toma" — a IA já falou) e "pedido" (quem
// espera o resultado em Partner.TakeReport).

[Action(Partner.HandOverAction, Description = "O parceiro entrega itens a um jogador (argumentos: para = nome, vazio = o dono; item = apelido ou ID, vazio = a mochila toda; quantidade, 0 = tudo).", Concurrency = ActionConcurrency.Skip)]
public sealed class HandOver : IAsyncAction
{
    /// <summary>No máximo tantas pilhas num "me dá tudo" (cada entrega é uma caminhada até o jogador).</summary>
    private const int MaxStacks = 12;

    private static readonly string[] Everything = ["tudo", "todos", "todas", "itens", "os itens", "tudo que tem", "mochila"];

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var request = args.Get("pedido", string.Empty);
        var id = Partner.CompanionId;
        if (id is null || Partner.PoweredOff)
        {
            Partner.Report(request, id is null ? "erro: o parceiro ainda não chegou" : "erro: estou desligado; me dê um minério para religar");
            return;
        }

        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.CompanionControl))
        {
            Partner.WarnOnce(ctx, "entregarSemControle", "sem companion.control: o parceiro não entrega itens.");
            Partner.Report(request, "erro: o jogo não deixa o parceiro entregar itens");
            return;
        }

        var announce = args.Get("avisar", true);
        var wanted = args.Get("item", string.Empty).Trim();
        var count = Math.Max(0, args.Get("quantidade", 0));
        var everything = wanted.Length == 0 || Everything.Contains(PartnerGear.Plain(wanted), StringComparer.Ordinal);

        try
        {
            var to = await Partner.FindPlayerAsync(ctx, args.Get("para", string.Empty), ct);
            if (to is null)
            {
                var asked = args.Get("para", string.Empty).Trim();
                ctx.Log.Info($"\"entregar\": não achei o jogador \"{asked}\".");
                await FailAsync(ctx, id, request, announce, $"erro: não achei o jogador \"{asked}\" por aqui", $"Não achei {asked} por aqui.", ct);
                return;
            }

            // O que entregar: uma lista de (ID, quantidade). ID nulo = "give" sem item (o último que ele pegou).
            var gear = await PartnerGear.RefreshAsync(ctx, id, ct);
            var plan = new List<(string? Item, int Count)>();
            var wasWeapon = false;
            if (everything && gear is not null)
            {
                plan.AddRange(gear.Backpack
                    .Where(i => !i.IsEmpty)
                    .GroupBy(i => i.Id)
                    .Take(MaxStacks)
                    .Select(g => ((string?)g.Key, g.Sum(i => i.Count))));
                if (plan.Count == 0)
                {
                    await FailAsync(ctx, id, request, announce, "erro: a mochila está vazia; " + PartnerGear.Describe(gear), "Minha mochila está vazia.", ct);
                    return;
                }
            }
            else if (everything)
            {
                plan.Add((null, 0));
            }
            else
            {
                var carried = gear is null ? null : PartnerGear.FindCarried(gear, wanted);
                var itemId = gear is null ? PartnerGear.ItemIdFor(wanted) : carried?.Id;
                if (itemId is null)
                {
                    var have = gear is null ? string.Empty : PartnerGear.Describe(gear);
                    ctx.Log.Info($"pediram \"{wanted}\", mas o parceiro não tem.");
                    await FailAsync(
                        ctx,
                        id,
                        request,
                        announce,
                        $"erro: não tenho \"{wanted}\"{(have.Length == 0 ? string.Empty : $" (tenho: {have})")}",
                        $"Não tenho {wanted}.{(have.Length == 0 ? string.Empty : $" Tenho: {have}.")}",
                        ct);
                    return;
                }

                wasWeapon = carried is not null && PartnerGear.IsWeapon(carried);
                plan.Add((itemId, count));
            }

            var withEvents = caps.Has(CapabilityNames.EventsCompanion);
            var delivered = new List<string>();
            string? failure = null;
            foreach (var (item, amount) in plan)
            {
                var name = item is null ? "o que eu peguei por último" : PartnerGear.ItemName(item);
                using var give = Partner.Expect(id, "give");
                try
                {
                    await ctx.Session.Companions.GiveAsync(id, to.Value.Id, item, amount, drop: true, ct); // solta no pé (1.8; shim antigo entrega direto)
                }
                catch (ModBridgeException ex) when (!Partner.IsDegraded(ex))
                {
                    ctx.Log.Info($"nada para entregar ({name}: {ex.Message}).");
                    failure = item is null ? "não tenho nada para entregar" : $"não tenho {name}";
                    break;
                }

                var given = await PartnerClock.WaitAsync(ctx, give, TimeSpan.FromSeconds(withEvents ? 20 : 6), ct);
                if (withEvents && !given)
                {
                    failure = $"não consegui entregar {name} ({give.Finished?.GetString("reason") ?? "não cheguei até " + to.Value.Name})";
                    break;
                }

                var sent = give.Finished?.GetString("item") is { Length: > 0 } got ? PartnerGear.ItemName(got) : name;
                delivered.Add(amount > 1 ? $"{sent} x{amount}" : sent);
                PartnerMemory.CountDelivery(ctx);
            }

            var after = await PartnerGear.RefreshAsync(ctx, id, ct);
            if (delivered.Count == 0)
            {
                await FailAsync(ctx, id, request, announce, "erro: " + (failure ?? "nada foi entregue"), $"Não deu: {failure ?? "nada foi entregue"}.", ct);
                return;
            }

            var list = string.Join(", ", delivered);
            var isOwner = to.Value.Id == Partner.OwnerId;
            if (!isOwner)
            {
                PartnerMemory.Note(ctx, $"Entreguei {list} a {to.Value.Name} a pedido de {Partner.OwnerName ?? "meu dono"}.", "entrega", 0.4, to.Value.Name);
            }

            var deliveries = ctx.State.Increment("entregasPedidas");
            ctx.Log.Info($"o parceiro entregou {list} a {to.Value.Name} ({deliveries}ª entrega pedida nesta execução){(failure is null ? string.Empty : $"; parou: {failure}")}.");
            var waiting = Partner.Report(request, $"ok: entreguei {list} a {to.Value.Name}{(failure is null ? string.Empty : $" (o resto não: {failure})")}");
            if (announce || !waiting)
            {
                await PartnerTalk.SayAsync(ctx, id, isOwner ? $"Toma, {list}." : $"Isso é pra {to.Value.Name}: {list}.", ct);
            }

            if (wasWeapon && after is not null && !PartnerGear.HasWeapon(after))
            {
                await PartnerTalk.SayAsync(ctx, id, "Agora tô sem arma: se aparecer monstro, vai no soco mesmo.", ct);
            }
        }
        catch (ModBridgeException ex) when (Partner.IsDegraded(ex))
        {
            Partner.WarnOnce(ctx, "entregarRecusado", $"o jogo não deixou o parceiro entregar ({ex.Message}).");
            Partner.Report(request, $"erro: o jogo não deixou ({ex.Message})");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"entrega interrompida: {ex.Message}");
            Partner.Report(request, $"erro: entrega interrompida ({ex.Message})");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Info("o jogo demorou a responder durante a entrega (tempo esgotado).");
            Partner.Report(request, "erro: o jogo demorou a responder");
        }
        finally
        {
            Partner.Report(request, "erro: a entrega foi cancelada", onlyIfMissing: true);
            Partner.RequestFollow();
        }
    }

    // Uma falha: o resultado para quem pediu (a IA) e a fala — só se for pedido do chat ("avisar") ou se a IA desistiu
    // de esperar (senão ela mesma conta, e o parceiro falaria duas vezes).
    private static async Task FailAsync(ScriptContext ctx, string id, string request, bool announce, string report, string line, CancellationToken ct)
    {
        var waiting = Partner.Report(request, report);
        if (announce || !waiting)
        {
            await PartnerTalk.SayAsync(ctx, id, line, ct);
        }
    }
}
