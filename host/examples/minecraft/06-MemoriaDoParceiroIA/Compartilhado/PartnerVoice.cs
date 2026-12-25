// PartnerVoice — as falas do parceiro que passam pela IA local, sempre com a MEMÓRIA no pedido.
//
//     ctx.Ai().Prompt("...").WithMemory(memoria, about: "Pedro").AskOrDefaultAsync(frasePronta, ct)
//
// WithMemory acrescenta ao pedido a seção "Memória de Parceiro" = memoria.Describe(about, query: o prompt): o resumo
// (dos episódios antigos, quando houver), os fatos, a relação com "about" e as lembranças que combinam com o pedido,
// mais as recentes. A IA lê isso e fala como quem lembra. Sem o motor-llm, a frase pronta (a mesma da versão sem IA).
// A seção leva o nome da MEMÓRIA ("Parceiro", a chave que não muda); a personalidade diz o nome próprio dele ("Você é
// Nova...") e que aquela memória é a dele.
//
// Aqui ficam os pedidos "avulsos" (fora do cérebro): o cumprimento de um reencontro (perfil "rapido": frase curta) e
// o "!lembra" contado pela IA (perfil padrão, "visao"). A conversa no chat é do cérebro (Cerebros/PartnerMind.cs).

public static class PartnerVoice
{
    /// <summary>Personalidade comum aos pedidos avulsos, com o nome próprio atual (o cérebro tem o SystemPrompt dele).</summary>
    public static string Persona =>
        $"Você é {Partner.Name}, companheiro de aventura de {Partner.OwnerName ?? "um jogador"} no Minecraft. Fale em "
        + $"português, com bom humor, em frases curtas. As seções \"Memória de {Partner.MemoryName}\" são a SUA memória: chame "
        + "as pessoas pelo nome e cite o que já aconteceu quando fizer sentido. Nunca invente lembranças. Responda só a "
        + "fala: sem aspas, sem narrar ações, sem emojis.";

    /// <summary>O cumprimento de um reencontro, dito pela IA com o que ela lembra. Sem IA: <paramref name="line"/>.</summary>
    public static async Task GreetAsync(ScriptContext ctx, string companionId, string who, string line, CancellationToken ct)
    {
        var text = await ctx.Ai("rapido")
            .Prompt($"{who} acabou de chegar perto de você. Cumprimente {who} pelo nome numa frase curta, citando algo da "
                    + $"memória se fizer sentido. Ideia do que dizer: \"{line}\"")
            .AppendSystem(Persona)
            .WithMemory(PartnerMemory.World(ctx), about: who)
            .AskOrDefaultAsync(line, ct);
        var said = Clean(text, line);
        ctx.Log.Info($"cumprimento para {who}: {said}");
        await PartnerTalk.SayAsync(ctx, companionId, said, ct);
    }

    /// <summary>"!lembra" contado pela IA (as duas memórias no pedido). Sem IA: o resumo pronto, linha a linha.</summary>
    public static async Task TellMemoriesAsync(ScriptContext ctx, string companionId, string who, IReadOnlyList<string> fallback, CancellationToken ct)
    {
        string? story = null;
        try
        {
            story = await ctx.Ai()
                .Prompt($"{who} perguntou o que você lembra. Conte em até três frases curtas o que há de mais importante na "
                        + $"memória: sobre {who}, os lugares marcados e o que aconteceu (com o dia do jogo, quando houver).")
                .AppendSystem(Persona)
                .WithMemory(PartnerMemory.World(ctx), about: who)
                .WithContext($"Memória de {Partner.MemoryName} (todos os mundos)", PartnerMemory.Global(ctx).Describe(about: who, maxEpisodes: 3))
                .AskAsync(ct);
        }
        catch (AiException ex)
        {
            ctx.Log.Info($"a IA não respondeu ({ex.Message}): o parceiro conta o resumo pronto.");
        }

        if (string.IsNullOrWhiteSpace(story))
        {
            await PartnerTalk.SayLinesAsync(ctx, companionId, fallback, ct);
            return;
        }

        var said = Clean(story, fallback[0]);
        ctx.Log.Info($"{Partner.Name} lembra: {said}");
        await PartnerTalk.SayAsync(ctx, companionId, said, ct);
    }

    /// <summary>
    /// O que está valendo agora (vai ao cérebro como nota "Agora"): modo, tarefa em andamento, equipamento, lugares
    /// deste mundo (só os nomes: é isso que ir_para_lugar recebe) e o dia do jogo.
    /// </summary>
    public static string Now(ScriptContext ctx)
    {
        var places = PartnerMemory.PlaceNames(ctx);
        var day = Partner.GameDay is { } d ? $"dia {d} do mundo" : "dia desconhecido";
        var errand = ctx.Actions.IsRunning(Partner.MineAction) ? " Minerando agora."
            : ctx.Actions.IsRunning(Partner.HandOverAction) ? " Entregando itens agora."
            : ctx.Actions.IsRunning(Partner.PickUpAction) ? " Pegando um item agora."
            : string.Empty;
        var gear = Partner.Gear is { } inventory ? $" Equipamento: {PartnerGear.Describe(inventory)}." : string.Empty;
        var armed = Partner.Gear is null ? string.Empty : Partner.Armed ? string.Empty : " Sem arma: não enfrento monstros.";
        return $"Modo: {Partner.Describe(Partner.Current ?? Partner.ChosenMode)}.{errand}{gear}{armed} "
               + $"Lugares marcados neste mundo: {(places.Count == 0 ? "nenhum" : string.Join(", ", places))}. Hoje é o {day}.";
    }

    /// <summary>Texto curto para guardar numa lembrança (até 120 letras).</summary>
    public static string Short(string text)
    {
        var clean = text.ReplaceLineEndings(" ").Trim();
        return clean.Length <= 120 ? clean : clean[..117].TrimEnd() + "...";
    }

    /// <summary>
    /// Tira aspas e o "- " que modelos pequenos às vezes põem. Vazio — ou sem nenhuma letra nem número: "-", "—",
    /// "...", "*", só emojis (o Gemma às vezes responde só isso) — = <paramref name="fallback"/>: no cérebro, o silêncio;
    /// nunca vira fala.
    /// </summary>
    public static string Clean(string? text, string fallback)
    {
        var line = (text ?? string.Empty).Trim().Trim('"').Trim();
        if (line.StartsWith("- ", StringComparison.Ordinal))
        {
            line = line[2..].Trim().Trim('"').Trim();
        }

        return line.Length == 0 || !line.Any(char.IsLetterOrDigit) ? fallback : line;
    }
}
