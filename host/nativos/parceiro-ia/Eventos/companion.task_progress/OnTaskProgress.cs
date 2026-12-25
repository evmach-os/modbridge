// OnTaskProgress — ação de evento "companion.task_progress" (protocolo 1.6): o andamento de uma tarefa longa DO JOGO
// (fabricar; e as etapas de mods antigos). Protocolo 1.8: obter, minerar, procurar e cavar escada são trabalhos do host
// — o andamento deles chega em "host.work_progress" (Eventos/host.work_progress/OnHostWorkProgress.cs).
//
// e.SourceId = o companheiro; data "action", "step" ("madeira", "mesa", "picareta_madeira", "pedra",
// "picareta_pedra", "tochas", "explorando", "caverna", "ravina", "montanha", "escada", "minerando", "voltando",
// "pausa_distancia"), "detail" (texto curto em pt-BR) e, às vezes, "progress" (0 a 1).
// Ele NARRA sem spam (Compartilhado/PartnerTasks.cs, Narrate): só as etapas que importam, cada uma uma vez, no máximo
// uma fala a cada 15 s — achar uma caverna/ravina, começar uma escada e "você foi longe demais" passam sempre. Na
// tarefa útil escolhida sozinho, só essas importantes. A etapa vai também para a nota "Agora" (o que a IA vê) e o
// relatório do clique. Na etapa "minerando", guarda onde ele está: é o "onde achei" da memória.

[OnEvent("companion.task_progress")]
public sealed class OnTaskProgress : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null || e.SourceId != id || Partner.PoweredOff)
        {
            return;
        }

        var ct = ctx.CancellationToken;
        var step = e.GetString("step");
        var detail = e.GetString("detail");
        var progress = e.GetDouble("progress") is { } p ? $" ({p:P0})" : string.Empty;
        ctx.Log.Debug($"andamento de {e.GetString("action") ?? "?"}: {step}{progress} — {detail}");
        if (PartnerTasks.WantsSpot(step))
        {
            try
            {
                PartnerTasks.SetSpot((await ctx.Session.Companions.TryGetAsync(id, ct))?.Position);
            }
            catch (ModBridgeException)
            {
                // sem a posição agora: a memória fica só com o tipo de lugar
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
            }
        }

        PartnerSkills.Progress(step, detail, e.GetDouble("progress")); // num PLANO: o andamento do passo (zera o "parado")
        if (PartnerTasks.Narrate(step, detail) is { } line)
        {
            await PartnerTalk.SayAsync(ctx, id, line, ct, aloud: false);
        }
    }
}
