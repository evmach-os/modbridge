// RecallMemories — ação síncrona "lembrar": o parceiro conta o que lembra (é o "!lembra" do chat).
//
// Ler a memória é síncrono e barato (ela está aberta no host), então a ação monta tudo na hora e só a fala sai com
// ctx.Fire:
// - sem "sobre": a IA conta o que lembra, com as duas memórias no pedido (PartnerVoice.TellMemoriesAsync:
//   WithMemory); sem o motor-llm, o resumo pronto — números deste mundo e de todos (fatos), lugares marcados, o que
//   sente por quem perguntou (relação: afinidade, encontros, a última nota) e a lembrança mais nova (Recent);
// - com "sobre" (ex.: "zumbi", "casa", "Ana"): Recall — as lembranças deste mundo que combinam com a palavra (sem
//   acento nem maiúsculas), as mais novas e importantes primeiro, com o dia do jogo.
// No log aparece também o Describe das duas memórias: o texto que a IA recebe.
//
// Argumentos opcionais: "sobre" (palavra a procurar) e "quem" (de quem é a pergunta; padrão: o dono).

[Action(Partner.RecallAction, Description = "O parceiro conta o que lembra (argumentos opcionais: sobre = palavra a procurar, quem = quem pergunta).")]
public sealed class RecallMemories : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var who = args.Get("quem", Partner.OwnerName ?? string.Empty).Trim();
        if (who.Length == 0)
        {
            who = "você";
        }

        var query = args.Get("sobre", string.Empty).Trim();
        var lines = query.Length == 0 ? PartnerMemory.Summary(ctx, who) : PartnerMemory.RecallLines(ctx, query);
        var recalls = ctx.State.Increment("lembrancas");
        ctx.Log.Info($"lembrança #{recalls} ({(query.Length == 0 ? "resumo" : $"sobre \"{query}\"")}): {string.Join(" | ", lines)}");
        ctx.Log.Info("o que a IA recebe da memória (Describe):" + Environment.NewLine + PartnerMemory.DescribeForLog(ctx, who, query.Length == 0 ? null : query));

        var id = Partner.CompanionId;
        if (id is null || !ctx.Session.Capabilities.Has(CapabilityNames.CompanionControl))
        {
            return;
        }

        var ct = ctx.CancellationToken;
        if (query.Length == 0)
        {
            ctx.Fire(() => PartnerVoice.TellMemoriesAsync(ctx, id, who, lines, ct), "contar o que lembra");
            return;
        }

        ctx.Fire(() => PartnerTalk.SayLinesAsync(ctx, id, lines, ct), "contar o que lembra");
    }
}
