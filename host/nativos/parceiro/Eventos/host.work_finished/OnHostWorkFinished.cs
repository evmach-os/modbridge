// OnHostWorkFinished — ação de evento "host.work_finished" (protocolo 1.8): um TRABALHO DO HOST terminou (ModBridge.Voxels,
// VoxelJobs — "obtain", "gather", "explore", "staircase", "tunnel", "break", "come"...).
//
// Não vem do jogo: o host gera o evento no fim de cada trabalho (e.SourceId = o companheiro; data "action", "success",
// "reason", "message" — a frase em pt-BR —, "count", "elapsed_ms" e "cancelled").
// 1. Os trabalhos começados pelas TAREFAS do projeto (obter, minerar, procurar, cavar escada, "vem aqui") já são
//    esperados por elas (PartnerTasks.RunHostAsync), que guardam na memória e falam o resultado: aqui só o log.
// 2. Um trabalho começado por fora (uma ferramenta da IA direto no host, como cavar_tunel ou quebrar_bloco): conta o
//    resultado numa frase curta (a frase do host) — cancelado, não fala.
// 3. Nos dois casos, pede ao cérebro para voltar a seguir (o corpo pode estar longe do dono).

[OnEvent("host.work_finished")]
public sealed class OnHostWorkFinished : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null || e.SourceId != id)
        {
            return; // outro corpo (outro companheiro, ou o jogador)
        }

        var action = e.GetString("action");
        var success = e.GetBool("success") ?? false;
        var cancelled = e.GetBool("cancelled") ?? false;
        var message = e.GetString("message");
        ctx.Log.Debug($"trabalho do host \"{action}\": {(success ? "ok" : cancelled ? "cancelado" : $"falhou ({e.GetString("reason")})")} — {message}");
        Partner.RequestFollow();
        if (PartnerTasks.TakeClaim(action) || cancelled || Partner.PoweredOff || string.IsNullOrWhiteSpace(message))
        {
            return; // a tarefa do projeto fala o resultado (ou não há o que dizer)
        }

        var line = char.ToUpperInvariant(message[0]) + message[1..];
        await PartnerTalk.SayAsync(ctx, id, success ? $"Pronto: {line}." : $"Não deu: {message}.", ctx.CancellationToken);
    }
}
