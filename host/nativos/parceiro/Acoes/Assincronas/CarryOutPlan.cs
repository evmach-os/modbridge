// CarryOutPlan — ação assíncrona "plano": o parceiro segue um PLANO passo a passo (proposta NIVEL-4-E-PLANOS §9;
// Compartilhado/PartnerPlans.cs) — "!plano obter_ferro 3", "!obter ferro 3" (recurso com receita) e, na versão com
// IA, "procura ferro", "faz tochas" e a ferramenta fazer_plano.
//
// 1. monta o plano: a RECEITA ("receita" + "quantidade"; Planos/*.json, montada pelo ctx.Plans.BuildRecipe) ou o plano
//    pronto que veio em "plano" (o composto pela IA — Compartilhado/PartnerPlanner.cs);
// 2. relê o inventário e o estado dele (as condições "tem:", "perto_do_dono", "vida" usam) e, com "avisar", fala o
//    começo: "Vou fazer: conseguir 3 de ferro — juntar um pouco de madeira, fazer a mesa, ... e mais 2." (só os passos
//    que não serão pulados);
// 3. começa (ctx.Plans.Start, agente "parceiro", com o pedido, quem pediu e o que ele respondeu — é o que o nível 4 vê)
//    e acompanha até o fim, relendo o estado a cada 2 s (vida, posição e — com o nível 4 — os arredores curtos). Se o
//    nível 4 PERGUNTAR algo ao dono, a pergunta sai no chat (evento WaitingAnswer); o "sim"/"não" do dono responde
//    (PartnerPlans.TryAnswer, no cérebro);
// 4. no fim, fala o resultado: "Pronto: conseguir 3 de ferro! Estou com ferro bruto x3." ou o motivo de ter desistido —
//    calado se o nível 4 acabou de falar (desistir) ou se o plano foi cancelado (quem cancelou já sabe).
// Cancelada (uma ordem nova, "!parar", "para", troca de modo, o parceiro sumiu): cancela o plano — o passo em andamento
// manda o jogo parar.
//
// Concurrency = Skip: um plano de cada vez (o chat e a IA avisam "estou ocupado"). É uma TAREFA (Partner.Errands): o
// cérebro do corpo não manda seguir nem coletar enquanto ela roda; no fim, ele volta a seguir.
// Argumentos: "receita" e "quantidade" (e os outros {arg} da receita) ou "plano"; "pedido", "de" e "disse" (de onde veio);
// "avisar" (padrão sim; não = a IA já falou) e "autonoma" (narra só as etapas importantes).

[Action(PartnerPlans.PlanAction, Description = "O parceiro segue um PLANO passo a passo (argumentos: receita = obter_ferro|obter_madeira|obter_pedra|obter_carvao|fazer_tochas|abrigo_noturno|..., quantidade).", Concurrency = ActionConcurrency.Skip)]
public sealed class CarryOutPlan : IAsyncAction
{
    /// <summary>De quanto em quanto tempo ele relê o próprio estado enquanto o plano roda.</summary>
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var id = Partner.CompanionId;
        if (id is null || Partner.PoweredOff)
        {
            ctx.Log.Info(id is null ? "o parceiro ainda não chegou." : "o parceiro está desligado: o plano fica para depois.");
            return;
        }

        var recipe = args.Get("receita", string.Empty).Trim();
        var plan = args.TryGet<Plan>("plano", out var given) ? given : null;
        if (plan is null && recipe.Length > 0)
        {
            try
            {
                plan = ctx.Plans.BuildRecipe(recipe, args);
            }
            catch (KeyNotFoundException)
            {
                await PartnerTalk.SayAsync(ctx, id, PartnerPlans.RecipesLine(ctx, recipe), ct);
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.IO.InvalidDataException)
            {
                ctx.Log.Warn($"a receita \"{recipe}\" não montou: {ex.Message}");
                await PartnerTalk.SayAsync(ctx, id, $"A receita \"{recipe}\" está com problema; veja o log.", ct);
                return;
            }
        }

        if (plan is null)
        {
            await PartnerTalk.SayAsync(ctx, id, PartnerPlans.RecipesLine(ctx), ct);
            return;
        }

        var reflect = PartnerPlans.ReflectionEnabled(ctx);
        var options = new PlanStartOptions(Blank(args, "pedido"), Blank(args, "de"), Blank(args, "disse"), Reflect: true);
        var spoken = PartnerPlans.Lower(plan.Goal);
        PartnerPlans.Quiet = args.Get("autonoma", false);
        Partner.BeginTask(spoken);
        PlanRun? run = null;

        // A pergunta do nível 4 ("Não acho ferro aqui; posso trazer cobre?") sai no chat; o "sim"/"não" do dono responde.
        void OnChanged(PlanEvent e)
        {
            if (e.Kind == PlanEventKind.WaitingAnswer && e.Agent == PartnerPlans.Agent && !string.IsNullOrWhiteSpace(e.Detail))
            {
                ctx.Fire(() => PartnerPlans.SayReflectionAsync(ctx, e.Run.RunId, e.Detail, ctx.CancellationToken), "pergunta do plano");
            }
        }

        ctx.Plans.Changed += OnChanged;
        try
        {
            await PartnerGear.RefreshAsync(ctx, id, ct);
            await PartnerSkills.RefreshSelfAsync(ctx, id, reflect, ct);
            if (!PartnerPlans.Quiet && args.Get("retomadas", 0) == 0 && PartnerPlans.IsComplex(ctx, plan))
            {
                // Comprido: explica em uma frase e pergunta (o "sim"/"não" chega pelo PartnerPlans.TryAnswer).
                if (!await PartnerPlans.ConfirmAsync(ctx, id, plan, ct))
                {
                    ctx.Log.Info($"plano \"{plan.Goal}\": o dono não quis.");
                    return;
                }
            }
            else if (args.Get("avisar", true))
            {
                await PartnerTalk.SayAsync(ctx, id, PartnerPlans.StartLine(ctx, plan), ct);
            }

            run = ctx.Plans.Start(PartnerPlans.Agent, plan, options);
            ctx.Log.Info($"plano \"{plan.Goal}\" começou ({plan.Origin}{(plan.Recipe is null ? string.Empty : $" \"{plan.Recipe}\"")}, "
                         + $"{plan.Steps.Count} passos): {PartnerPlans.Outline(ctx, plan)}.");
            while (!run.Completion.IsCompleted)
            {
                await Task.WhenAny(run.Completion, Task.Delay(Tick, ct));
                ct.ThrowIfCancellationRequested();
                if (!run.Completion.IsCompleted)
                {
                    await PartnerSkills.RefreshSelfAsync(ctx, id, reflect, ct);
                }
            }

            var status = await run.Completion;
            ctx.Log.Info($"plano \"{run.Plan.Goal}\": {status}{(run.EndReason is { } why ? $" ({why})" : string.Empty)}.");
            PartnerPlans.Ended?.Invoke(ctx, run.Plan, status, Blank(args, "pedido"), run.EndReason);
            await PartnerGear.RefreshAsync(ctx, id, ct);
            var speaks = args.Get("falarFim", true) && (status == PlanStatus.Succeeded || !args.Get("autonoma", false));
            if (speaks && !Partner.PoweredOff && Partner.CompanionId == id && PartnerPlans.EndLine(run, status) is { } line)
            {
                if (status == PlanStatus.Succeeded)
                {
                    await PartnerTalk.AnimateAsync(ctx, id, "celebrate", TimeSpan.FromSeconds(1.5), ct);
                }

                await PartnerTalk.SayAsync(ctx, id, line, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            run?.Cancel("cancelado: uma ordem nova, \"!parar\" ou o parceiro saiu");
            throw;
        }
        catch (InvalidOperationException ex)
        {
            ctx.Log.Warn($"o plano \"{plan.Goal}\" não começou: {ex.Message}");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"plano \"{plan.Goal}\" interrompido: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Info($"o jogo demorou a responder durante o plano \"{plan.Goal}\" (tempo esgotado).");
        }
        finally
        {
            ctx.Plans.Changed -= OnChanged;
            if (run is not null)
            {
                PartnerSkills.Forget(run.RunId);
            }

            PartnerPlans.Quiet = false;
            Partner.EndTask(spoken);
            Partner.RequestFollow(); // no fim ele volta a seguir o dono
        }
    }

    // Um texto dos argumentos, ou nulo (vazio).
    private static string? Blank(ActionArgs args, string key) =>
        args.TryGet<string>(key, out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}
