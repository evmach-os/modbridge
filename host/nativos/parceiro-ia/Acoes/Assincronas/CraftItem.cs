// CraftItem — ação assíncrona "fabricar": o parceiro fabrica um item pela receita do jogo com o que carrega
// (protocolo 1.6, capacidade companion.craft) — "faz uma picareta", "!fabricar tocha 8".
//
// O jogo usa a receita de verdade: receita 3x3 precisa de uma mesa de trabalho a até 4 blocos; sem mesa por perto, ele
// coloca uma que carregue, usa e RECOLHE no fim. Faltou material: falha "missing_materials" com a lista do que falta.
// Esta ação:
// 1. traduz o item (PartnerTasks.CraftItemFor): "tocha" → minecraft:torch, "mesa" → minecraft:crafting_table,
//    "picareta de pedra" → minecraft:stone_pickaxe; "picareta" sem material = a melhor que dá com o que ele carrega;
// 2. manda (Companions.CraftAsync) e espera o fim (companion.action_finished com action "craft": crafted, missing);
// 3. faltou só o BÁSICO (gravetos, tábuas, mesa de trabalho) e ele tem de onde tirar: fabrica o que falta primeiro e
//    tenta de novo (até duas rodadas) — "faz tochas" com carvão e troncos dá certo sem pedir os gravetos;
// 4. fala o resultado ("Pronto: fiz tocha x8!") ou o que falta ("Para tocha me falta: carvão x2."), e a memória guarda.
// Não busca material no mundo: para isso, "obter" (a IA encadeia: obter → fabricar).
//
// Concurrency = Skip. É uma TAREFA (Partner.Errands). Argumentos: "item", "quantidade" (1 a 64, padrão 1) e "avisar"
// (padrão sim; não = a IA já falou).

[Action(Partner.CraftAction, Description = "O parceiro fabrica um item com o que carrega (argumentos: item = tocha|mesa|picareta de pedra|..., quantidade).", Concurrency = ActionConcurrency.Skip)]
public sealed class CraftItem : IAsyncAction
{
    /// <summary>Rodadas de "fabricar o básico que falta e tentar de novo".</summary>
    private const int MaxRounds = 2;

    private static readonly TimeSpan CraftTimeout = TimeSpan.FromSeconds(90);

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var id = Partner.CompanionId;
        if (id is null || Partner.PoweredOff)
        {
            ctx.Log.Info(id is null ? "o parceiro ainda não chegou." : "o parceiro está desligado: \"fabricar\" fica para depois.");
            return;
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionCraft))
        {
            Partner.WarnOnce(ctx, "semFabricar", "sem companion.craft (protocolo 1.6): o parceiro não fabrica. Atualize o ModBridge no jogo.");
            await PartnerTalk.SayAsync(ctx, id, "Aqui eu não sei fabricar (precisa do ModBridge 0.3.6 no jogo).", ct);
            return;
        }

        var requested = args.Get("item", string.Empty).Trim();
        var gear = await PartnerGear.RefreshAsync(ctx, id, ct);
        if (PartnerTasks.CraftItemFor(requested, gear) is not { } item)
        {
            await PartnerTalk.SayAsync(ctx, id, requested.Length == 0 ? "Fabricar o quê? Ex.: tocha, mesa, picareta de pedra." : $"Não sei fazer \"{requested}\".", ct);
            return;
        }

        var count = Math.Clamp(args.Get("quantidade", 1), 1, 64);
        var spoken = count > 1 ? $"fabricar {item.Label} x{count}" : $"fabricar {item.Label}";
        Partner.BeginTask(spoken);
        try
        {
            if (args.Get("avisar", true))
            {
                await PartnerTalk.SayAsync(ctx, id, count > 1 ? $"Vou fazer {count} de {item.Label}." : $"Vou fazer {PartnerGear.WithArticle(item.Id)}.", ct);
            }

            for (var round = 0; ; round++)
            {
                var result = await CraftOnceAsync(ctx, id, item.Id, count, ct);
                if (result is null)
                {
                    return; // recusado ou sem resposta: já falou
                }

                if (result.Success)
                {
                    var made = result.Crafted.Count > 0 ? result.Crafted : new List<ItemCount> { new(item.Id, count) };
                    PartnerMemory.Crafted(ctx, made, Partner.OwnerName);
                    await PartnerGear.RefreshAsync(ctx, id, ct);
                    await PartnerTalk.SayAsync(ctx, id, PartnerTasks.CraftLine(result, item.Label), ct);
                    return;
                }

                // Faltou só o básico (gravetos, tábuas, mesa)? Fabrica primeiro e tenta de novo.
                gear = await PartnerGear.RefreshAsync(ctx, id, ct);
                var basics = new List<(ItemCount Missing, string? Make)>();
                if (result.Reason == "missing_materials" && round < MaxRounds)
                {
                    basics.AddRange(result.Missing.Select(m => (m, PartnerTasks.BasicIngredient(m.Id, gear))));
                }

                if (basics.Count == 0 || basics.Any(b => b.Make is null))
                {
                    if (result.Reason != "shutdown")
                    {
                        await PartnerTalk.SayAsync(ctx, id, PartnerTasks.CraftLine(result, item.Label), ct);
                    }

                    return;
                }

                foreach (var (missing, make) in basics)
                {
                    var amount = make!.EndsWith("stick", StringComparison.Ordinal) ? Math.Max(4, missing.Count) : Math.Max(1, missing.Count);
                    ctx.Log.Info($"para {item.Label} falta {PartnerGear.ItemName(missing.Id)} x{missing.Count}: fabrico {PartnerGear.ItemName(make)} x{amount} antes.");
                    var sub = await CraftOnceAsync(ctx, id, make, amount, ct);
                    if (sub is null)
                    {
                        return;
                    }

                    if (!sub.Success)
                    {
                        await PartnerTalk.SayAsync(ctx, id, PartnerTasks.CraftLine(sub, PartnerGear.ItemName(make)), ct);
                        return;
                    }
                }
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"\"{spoken}\" interrompida: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Info($"o jogo demorou a responder durante \"{spoken}\" (tempo esgotado).");
        }
        finally
        {
            Partner.EndTask(spoken);
            Partner.RequestFollow();
        }
    }

    // Uma receita: manda e espera. Nulo = recusada ou sem resposta (e ele já falou o porquê).
    private static async Task<TaskResult?> CraftOnceAsync(ScriptContext ctx, string id, string itemId, int count, CancellationToken ct)
    {
        var run = await PartnerTasks.RunAsync(ctx, id, "craft", () => ctx.Session.Companions.CraftAsync(id, itemId, count, ct), CraftTimeout, ct);
        if (run.Refused is { } refused)
        {
            if (run.Degraded)
            {
                Partner.WarnOnce(ctx, "fabricarRecusado", $"o jogo não deixou o parceiro fabricar ({refused}). Num servidor: falta a permissão \"companion.mine\".");
            }

            if (!Partner.PoweredOff)
            {
                await PartnerTalk.SayAsync(ctx, id, $"Não consigo fazer {PartnerGear.ItemName(itemId)} ({refused}).", ct);
            }

            return null;
        }

        if (run.Result is null && Partner.CompanionId == id)
        {
            await PartnerTalk.SayAsync(ctx, id, $"Demorei demais pra fazer {PartnerGear.ItemName(itemId)}; parei.", ct);
        }

        return run.Result;
    }
}
