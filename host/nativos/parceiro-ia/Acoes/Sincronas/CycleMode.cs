// CycleMode — ação síncrona "trocar-modo": troca o modo escolhido pelo dono.
//
// Roda dentro do tick de quem chamou (o handler de companion.interact, ou o botão "Executar ação" do Studio):
// muda o modo no estado compartilhado, cancela a coleta se saiu do modo "coletar" e DISPARA a fala com ctx.Fire —
// sem esperar o jogo. O cérebro (Principal) vê o modo novo no próximo "pensamento" e faz a transição.
//
// Trocar de modo é uma ORDEM do dono: cancela a tarefa em andamento (obter, minerar, a tarefa útil...) — "vem comigo"
// no meio de um "obter ferro" faz ele largar e vir (Partner.OwnerOrdered).
//
// Sem argumentos: roda seguir → coletar → ocioso → seguir (parado num lugar marcado, volta a seguir). Com "modo" =
// "seguir", "coletar" ou "ficar": vai direto (é o que "!seguir", "!coletar" e "!ficar" no chat fazem).

[Action(Partner.CycleAction, Description = "Troca o modo do parceiro: seguir → coletar → ocioso (argumento modo = seguir|coletar|ficar).")]
public sealed class CycleMode : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var requested = args.Get("modo", string.Empty).Trim().ToLowerInvariant();
        var mode = requested switch
        {
            "seguir" => PartnerState.Follow,
            "coletar" => PartnerState.Collect,
            "ficar" or "ocioso" => PartnerState.Idle,
            _ => Partner.NextChosenMode(Partner.ChosenMode),
        };

        Partner.ChosenMode = mode;
        Partner.OwnerOrdered(ctx, cancelTasks: true); // a ordem nova vale mais: cancela a tarefa em andamento
        var changes = ctx.State.Increment("trocas");
        ctx.Log.Info($"modo escolhido: {Partner.Describe(mode)} ({changes}ª troca).");
        if (mode != PartnerState.Collect)
        {
            ctx.Actions.Cancel(Partner.CollectAction);
        }

        var id = Partner.CompanionId;
        if (id is null || !ctx.Session.Capabilities.Has(CapabilityNames.CompanionControl))
        {
            return;
        }

        var line = PartnerTalk.ModeLine(mode);
        var ct = ctx.CancellationToken;
        ctx.Fire(() => PartnerTalk.SayAsync(ctx, id, line, ct), "falar");
    }
}
