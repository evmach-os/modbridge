// MarkPlace — ação síncrona "marcar-lugar": guarda a posição do dono como um lugar com nome, NESTE mundo.
//
// Tudo aqui é síncrono: a posição do dono já está em Partner.OwnerPosition (o cérebro atualiza a cada 0,4 s) e
// escrever na memória não espera o disco (SetFact e Remember só mudam a memória aberta no host). O que demora sai
// com ctx.Fire, sem segurar a fila de quem chamou:
// - SaveAsync: grava a memória AGORA. Sem ele, ela seria gravada sozinha em ~3 s (agrupando as mudanças) — mas um
//   lugar marcado é importante demais para depender de o jogo não fechar nesses segundos;
// - a fala do parceiro confirmando.
//
// O lugar vira o fato "lugar:<nome>" da memória do mundo (no Studio, painel IA → Memória: dá para ver e apagar) e um
// episódio "Pedro marcou o lugar "casa" em (12, 64, -30)." com o dia do jogo. Marcar de novo com o mesmo nome
// substitui. Quem chama: "!marcar <nome>" no chat (Eventos/player.chat/OnChatCommand.cs) ou o Studio.
// Argumento "nome" (padrão "casa").

[Action(Partner.MarkAction, Description = "Guarda a posição do dono como um lugar deste mundo (argumento nome, padrão casa).")]
public sealed class MarkPlace : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var name = PartnerMemory.CleanPlaceName(args.Get("nome", "casa"));
        if (name.Length == 0)
        {
            ctx.Log.Info("\"marcar-lugar\" precisa de um nome (ex.: casa, mina, vila).");
            return;
        }

        if (Partner.OwnerPosition is not { } position)
        {
            ctx.Log.Info("ainda não sei onde o dono está (o parceiro chegou?); tente de novo em instantes.");
            return;
        }

        var replaced = PartnerMemory.FindPlace(ctx, name) is not null;
        var place = PartnerMemory.MarkPlace(ctx, name, position, Partner.OwnerName);
        var total = PartnerMemory.PlaceNames(ctx).Count;
        ctx.Log.Info($"lugar \"{name}\" {(replaced ? "atualizado" : "marcado")} em {place} ({total} lugares neste mundo).");

        var ct = ctx.CancellationToken;
        var id = Partner.CompanionId;
        var line = replaced ? $"Atualizei \"{name}\": agora é aqui." : $"Guardei \"{name}\" aqui. É só pedir: !ir {name}";
        ctx.Fire(
            async () =>
            {
                await PartnerMemory.SaveNowAsync(ctx, ct);
                if (id is not null)
                {
                    await PartnerTalk.SayAsync(ctx, id, line, ct);
                }
            },
            "gravar o lugar");
    }
}
