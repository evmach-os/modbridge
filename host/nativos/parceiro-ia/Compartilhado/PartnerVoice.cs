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
// Aqui ficam os pedidos "avulsos" (fora do cérebro): o cumprimento de um reencontro e o "!lembra" contado pela IA. A
// conversa no chat é do cérebro (Cerebros/PartnerMind.cs). Todos usam o MESMO modelo do cérebro — o da opção "modelo"
// (Profile: qualquer modelo do motor; vazio = o modelo de IA padrão do ModBridge): um modelo só na placa.

public static class PartnerVoice
{
    /// <summary>
    /// O perfil de IA da opção "modelo" (tipo ai-model): vazio = o perfil padrão do projeto, que usa o modelo de IA
    /// padrão do ModBridge (IA e modelos); um nome de perfil do manifesto ("gemma-4-E4B-it") vale como antes; qualquer
    /// outro modelo do motor (Nemotron...) vira um perfil "modelo:&lt;nome&gt;" com os mesmos limites do padrão
    /// (<c>ctx.Ai().ProfileForModel</c>, que nunca lança).
    /// </summary>
    public static string? Profile(ScriptContext ctx) => ctx.Ai().ProfileForModel(PartnerOptions.Model(ctx));

    /// <summary>Personalidade comum aos pedidos avulsos, com o nome próprio atual (o cérebro tem o SystemPrompt dele).</summary>
    public static string Persona =>
        $"Você é {Partner.Name}, companheiro de aventura de {Partner.OwnerName ?? "um jogador"} no {PartnerGame.Title}. "
        + $"Fale em português, com bom humor. {PartnerSpeech.Style} As seções \"Memória de {Partner.MemoryName}\" são a SUA memória: "
        + "cite o que já aconteceu quando fizer sentido. Nunca invente lembranças. Responda só a fala.";

    /// <summary>O cumprimento de um reencontro, dito pela IA com o que ela lembra. Sem IA: <paramref name="line"/>.</summary>
    public static async Task GreetAsync(ScriptContext ctx, string companionId, string who, string line, CancellationToken ct)
    {
        if (PartnerGame.IsCyberpunk)
        {
            await PartnerTalk.SayAsync(ctx, companionId, line, ct); // sem a IA: num primeiro encontro ela inventa um passado juntos
            return;
        }

        var text = await ctx.Ai(Profile(ctx))
            .Prompt($"{who} acabou de chegar perto de você. Cumprimente {who} numa frase curta, citando algo da "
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
            story = await ctx.Ai(Profile(ctx))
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
        var day = Partner.GameDay is { } d ? $"dia {d} do mundo{(Partner.IsNight ? ", de noite" : string.Empty)}" : "dia desconhecido";
        var (task, step) = Partner.CurrentTask;
        var errand = task is not null ? $" Fazendo agora: {task}{(step is null ? string.Empty : $" (etapa: {step})")}."
            : ctx.Actions.IsRunning(Partner.MineAction) ? " Minerando agora."
            : ctx.Actions.IsRunning(Partner.HandOverAction) ? " Entregando itens agora."
            : ctx.Actions.IsRunning(Partner.PickUpAction) ? " Pegando um item agora."
            : string.Empty;
        if (PartnerAutonomy.DescribeNow() is { } own)
        {
            errand = $" Fazendo agora, {own}.";
        }

        var gear = Partner.Gear is { } inventory ? $" Equipamento: {PartnerGear.Describe(inventory)}." : string.Empty;
        var armed = Partner.Gear is null ? string.Empty : Partner.Armed ? string.Empty : " Sem arma: só enfrento monstros no soco, e creeper não.";
        var finds = PartnerMemory.FoundSummary(ctx);
        var found = finds.Count == 0 ? string.Empty : $" Onde já achei coisas: {string.Join("; ", finds.Take(4))}.";
        // Protocolo 1.9 (Skyrim): onde o jogador está, as missões em andamento e as últimas falas de diálogo.
        var chronicle = PartnerChronicle.DescribeNow(ctx) is { Length: > 0 } c ? $" {c}." : string.Empty;
        var held = PartnerControl.GameHolds ? $" O jogo está com o seu corpo agora ({PartnerControl.Describe(PartnerControl.Cause)})." : string.Empty;
        return $"Modo: {Partner.Describe(Partner.Current ?? Partner.ChosenMode)}.{errand}{gear}{armed}{held} "
               + $"Lugares marcados neste mundo: {(places.Count == 0 ? "nenhum" : string.Join(", ", places))}.{found}{chronicle} Hoje é o {day}.";
    }

    /// <summary>Texto curto para guardar numa lembrança (até 120 letras).</summary>
    public static string Short(string text)
    {
        var clean = text.ReplaceLineEndings(" ").Trim();
        return clean.Length <= 120 ? clean : clean[..117].TrimEnd() + "...";
    }

    /// <summary>
    /// Tira os enfeites (PartnerSpeech), as aspas e o "- " que modelos pequenos às vezes põem. Vazio — ou sem nenhuma letra nem número: "-", "—",
    /// "...", "*", só emojis (o Gemma às vezes responde só isso) — = <paramref name="fallback"/>: no cérebro, o silêncio;
    /// nunca vira fala.
    /// </summary>
    public static string Clean(string? text, string fallback)
    {
        var line = PartnerSpeech.OnlySpeech(text, Partner.Name, out _).Trim().Trim('"').Trim();
        if (line.StartsWith("- ", StringComparison.Ordinal))
        {
            line = line[2..].Trim().Trim('"').Trim();
        }

        line = PartnerSpeech.Natural(line, PartnerTalk.Listener);
        return line.Length == 0 || !line.Any(char.IsLetterOrDigit) ? fallback : line;
    }
}
