// OnHostWorkProgress — ação de evento "host.work_progress" (protocolo 1.8): o andamento de um TRABALHO DO HOST
// (ModBridge.Voxels, VoxelJobs — obter, minerar, procurar, cavar escada, "vem aqui").
//
// Não vem do jogo: o host gera o evento quando o VoxelWorker conta o que está fazendo (e.SourceId = o companheiro;
// data "action", "detail" — a frase em pt-BR: "procurando pedra até 16 blocos", "indo a uma caverna (20 blocos)",
// "pedra: 3/20", "fabricando picareta de pedra" — e, às vezes, "progress" de 0 a 1).
// Ele NARRA sem spam (Compartilhado/PartnerTasks.cs, NarrateHost): contadores não são falados, achar/ir a uma caverna,
// ravina ou paredão passa sempre (uma vez), o resto no máximo uma fala a cada 15 s. A frase vai também para a nota
// "Agora" e para o passo do PLANO em andamento (PartnerSkills.Progress). No primeiro contador ("pedra: 1/20"), guarda
// onde ele está: é o "onde achei" da memória.

[OnEvent("host.work_progress")]
public sealed class OnHostWorkProgress : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null || e.SourceId != id || Partner.PoweredOff)
        {
            return;
        }

        var ct = ctx.CancellationToken;
        var detail = e.GetString("detail");
        var progress = e.GetDouble("progress");
        ctx.Log.Debug($"andamento (host) de {e.GetString("action") ?? "?"}: {detail}{(progress is { } p ? $" ({p:P0})" : string.Empty)}");
        if (PartnerTasks.IsCounter(detail) && PartnerTasks.WantsSpot("minerando"))
        {
            PartnerTasks.SetSpot(await PartnerTasks.PositionAsync(ctx, id, ct));
        }

        PartnerSkills.Progress(e.GetString("action"), detail, progress); // num PLANO: o andamento do passo (zera o "parado")
        if (e.GetString("kind") == "thought")
        {
            // Pensamento ("não consegui pedra (...), mas vou pensar mais: ...", "vou mudar meus planos: ..."):
            // sempre no chat — é ele avisando que vai insistir, não um passo comum.
            if (PartnerTasks.Thought(detail) is { } thought)
            {
                await PartnerTalk.SayAsync(ctx, id, thought, ct, aloud: false);
            }

            return;
        }

        if (PartnerTasks.NarrateHost(detail) is { } line)
        {
            await PartnerTalk.SayAsync(ctx, id, line, ct, aloud: false);
        }
    }
}
