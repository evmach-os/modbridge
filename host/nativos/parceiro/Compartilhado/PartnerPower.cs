// PartnerPower — DESLIGAR e RELIGAR (protocolo 1.6): com a vida em 0 o parceiro não morre nem some — desliga.
//
// Desligado, no jogo: sentado no chão com a cabeça caída, viseira e antena apagadas, INVULNERÁVEL e ignorado pelos
// monstros, com a mochila e o equipamento; qualquer ação responde UNAVAILABLE "desligado" e a tarefa em andamento
// termina com reason "shutdown". Religa sozinho devagar (50% da vida em ~3 min de jogo) ou na hora com minérios dados
// pelo jogador (agachado + clique, ou jogados perto): ao chegar a 50%, "inicializando" na viseira, levanta e volta a
// seguir o dono. O estado vem em extra["powered"] = false e pose "shutdown"; os eventos são companion.shutdown (data
// "cause") e companion.rebooted (data "health"). Void e /kill continuam removendo de verdade (entity.died).
//
// Quem chama: os handlers de companion.shutdown e companion.rebooted e o Principal, que também confere o estado a cada
// 0,4 s (se um evento se perder, ou o projeto começar com ele já desligado). As duas vias são idempotentes: o aviso ao
// dono sai UMA vez por desligamento.
// Enquanto desligado: ninguém chama outro parceiro (Acoes/Assincronas/SummonPartner.cs o reencontra mesmo apagado), o
// Principal e os comandos não mandam nada, o cérebro de IA não acorda e o reflexo não age. Ao religar, o Principal entra
// de novo no modo escolhido (seguir...) e retoma a tarefa interrompida ("shutdown" → Partner.SetResumable).
// MULTI-JOGO: o desligamento é do Minecraft. No Skyrim, a queda (companion.downed) é o JOGO segurando o corpo — a regra
// de controle de Compartilhado/PartnerControl.cs, que espera o companion.control_restored sem brigar com o jogo.

public static class PartnerPower
{
    /// <summary>
    /// Como ele volta (para o log). No Minecraft, o minério; no Skyrim a queda é do jogo (a companheira essencial
    /// "sangrando" levanta sozinha) e chega como a regra de controle (Compartilhado/PartnerControl.cs), não como
    /// desligamento — este estado só existe lá por precaução.
    /// </summary>
    public static string WakeHint => PartnerGame.IsMinecraft
        ? "um minério (agachado + clique) o religa"
        : "o jogo a levanta sozinho depois da queda";

    /// <summary>
    /// Ele desligou (<paramref name="cause"/> = a causa do dano final): na primeira vez, para a coleta/defesa, guarda na
    /// memória e avisa o dono — no chat, se o jogo deixar um desligado falar; sempre no log.
    /// </summary>
    public static async Task ShutDownAsync(ScriptContext ctx, string id, string cause, CancellationToken ct)
    {
        if (!Partner.PowerOff())
        {
            return;
        }

        // As tarefas longas recebem "shutdown" do jogo e ficam "a retomar"; coletar, defender e ir até um lugar, não.
        ctx.Actions.Cancel(Partner.CollectAction);
        ctx.Actions.Cancel(Partner.DefendAction);
        ctx.Actions.Cancel(Partner.GoToAction);
        var count = PartnerMemory.Shutdown(ctx, cause);
        ctx.Log.Warn($"{Partner.Name} DESLIGOU (causa: {cause}; {count}ª vez neste mundo). Religa sozinho em ~3 min de jogo, "
                     + "ou na hora com um minério (agachado + clique com carvão, ferro, ouro...). Nenhum parceiro novo é chamado.");
        await PartnerTalk.SayAsync(ctx, id, PartnerTalk.ShutdownLine, ct, PartnerMood.Down);
    }

    /// <summary>Ele religou: na primeira vez, comemora curto; o Principal retoma o modo e a tarefa.</summary>
    public static async Task RebootedAsync(ScriptContext ctx, string id, double? health, CancellationToken ct)
    {
        if (!Partner.PowerOn())
        {
            return;
        }

        ctx.Log.Info($"{Partner.Name} religou{(health is { } h ? $" (vida {h:0.#})" : string.Empty)}: volta ao modo {Partner.Describe(Partner.ChosenMode)}.");
        await PartnerTalk.SayAsync(ctx, id, PartnerTalk.Pick(PartnerTalk.RebootLines), ct, PartnerMood.Glad);
    }
}
