// PartnerMind — o cérebro do parceiro: conversa no chat LEMBRANDO do que já aconteceu, e cuida da própria memória.
//
// O corpo continua com a máquina de estados (Principal/PartnerBrain.cs): seguir, coletar, defender, recuar, ir até um
// lugar. O cérebro é a VOZ e a CABEÇA: responde a quem fala com ele e decide o que vale lembrar.
//
// O ciclo (o ModBridge roda sozinho):
// 1. ShouldWake/ShouldThink — acorda só com o chat DIRIGIDO a ele: do dono (sozinho no mundo, todo chat do dono é com
//    ele; com mais gente, o dono também o chama pelo nome) ou de quem chamar o parceiro pelo NOME PRÓPRIO — "Nova" — ou
//    de "parceiro"; nunca com os comandos "!..." (nem "Nova, !seguir": esses são do Eventos/player.chat/
//    OnChatCommand.cs); sem parceiro no mundo, pula. SEM ritmo (EveryMs = 0): nada de comentário periódico só para
//    mostrar que está ativo — isso enchia o chat, o contexto da IA e a memória. Ele fala quando falam com ele; o resto
//    (fim de uma tarefa, item recebido, perigo perto do dono, o reencontro) é do corpo e dos eventos;
// 2. Perceive — o contexto do jogo + a MEMÓRIA: Describe da memória deste mundo (sobre quem falou, com as lembranças
//    que combinam com a mensagem) e da global, e uma nota "Agora" (modo, tarefa, equipamento, lugares, dia do jogo). A
//    conversa continua entre ciclos (Conversation) — mas o que dura é a memória: o histórico do motor some quando ele
//    fecha; os episódios, não;
// 3. a IA decide, com ferramentas:
//    - do parceiro, feitas aqui por cima da máquina de estados (rodam as MESMAS ações dos comandos "!..."):
//      mudar_modo, ir_para_lugar, marcar_lugar, entregar_itens (para quem pediu ou outro jogador; espera o jogo
//      avisar o fim da entrega e devolve "ok: entreguei pão x2 a Ana"), minerar (protocolo 1.4: começa e volta na
//      hora; o resultado sai no chat quando terminar), equipar (com apelidos: "espada", "picareta") e mudar_nome (a
//      mesma rotina do "!nome": só o dono pede; memória global, lembrança e o rótulo em cima dele —
//      Compartilhado/PartnerNames.cs);
//    - do GameToolset.ForCompanion: inventario_parceiro (o que ele carrega; protocolo 1.4), olhar_para, animacao e
//      ver_arredores. Andar, seguir, atacar, pegar e entregar "crus" ficam de fora: o corpo é da máquina de estados.
//      "minerar", "equipar" e "mudar_nome" do GameToolset são trocadas pelas daqui (mesmo nome: Add substitui — e não
//      dá para tirá-las com Except, que esconderia as daqui também);
//    - da MEMÓRIA (WithMemory): lembrar (procurar), anotar (um episódio novo: um combinado, um gosto, um plano),
//      guardar_fato (chave → valor) e opiniao (gentil → afinidade sobe; grosseiro → desce, de -0,3 a 0,3);
// 4. ActAsync — o parceiro fala a resposta e a conversa vira lembrança ("Pedro disse...; respondi..."). Resposta sem
//    nenhuma letra nem número ("-", "...", "*") é SILÊNCIO (PartnerVoice.Clean) — e silêncio não vira lembrança.
//    A IA PROMETEU e não chamou a ferramenta? Os modelos pequenos às vezes só dizem "Vou pra casa agora mesmo, não se
//    preocupe." sem chamar ir_para_lugar. Cada ferramenta de AÇÃO marca o ciclo em que rodou (Acted); se a mensagem era
//    do DONO, nenhuma rodou e o reconhecedor de ordens (Compartilhado/PartnerIntents.cs) entende a frase ("vai pra
//    casa", "me segue", "minera 5 de ferro"...), o ActAsync cumpre a ordem pela MESMA rotina da ferramenta (GoTo,
//    ChangeMode, DeliverAsync, Mine, EquipAsync, ChangeNameAsync) e registra no log ("a IA não chamou a ferramenta;
//    executei a ordem reconhecida: ir_para_lugar(lugar: casa) → ok: indo até "casa""). A fala é a da IA, se combinar
//    com o que aconteceu; senão uma confirmação curta ("Indo pra casa!") ou o motivo de não ter dado.
// Episódios antigos não somem: passando de "maxEpisodes", o host pede ao motor-llm um RESUMO deles (sem o motor, corta
// os mais velhos e menos importantes). O resumo aparece no Describe — e o parceiro "lembra" de semanas atrás.
// Sem o motor-llm, o Fallback responde só a quem falou com ele, com uma frase pronta (nunca a mesma duas vezes
// seguidas) — e uma ORDEM reconhecida do dono é cumprida do mesmo jeito, com a confirmação no lugar da frase pronta.
// Os comandos "!..." continuam valendo.

[Brain(BrainName, EveryMs = 0, WakeOn = ["player.chat"],
    Description = "A voz do parceiro: responde a quem fala com ele lembrando do que já aconteceu, atende pelo nome próprio (e troca de nome quando o dono pede), minera, entrega e equipa itens quando pedem (e cumpre as ordens comuns do dono mesmo quando a IA só promete), e anota o que vale lembrar.")]
public sealed class PartnerMind : Brain
{
    public const string BrainName = "parceiro";

    private const string Silence = "-";

    /// <summary>
    /// Quanto a ferramenta entregar_itens espera o fim da entrega. O prazo do pedido à IA (perfil, 20 s) vale para o
    /// ciclo inteiro, ferramentas incluídas: passou disto, ela responde "ainda entregando" e o parceiro fala o resultado.
    /// </summary>
    private static readonly TimeSpan DeliverWait = TimeSpan.FromSeconds(8);

    // Sem a IA, a resposta a quem falou com ele (em rodízio: nunca a mesma duas vezes seguidas). Só quando falam com ele
    // — nunca sozinho — e sem "tô aqui": que ele está ativo, já dá para ver.
    private static readonly string[] Canned =
    [
        "Desculpa, {0}, me enrolei aqui. Fala de novo daqui a pouco?",
        "Agora não consegui pensar direito, {0}. Os comandos com ! sempre funcionam (!ajuda).",
        "Hmm, {0}, não peguei essa. Tenta de novo, ou usa !ajuda.",
    ];

    private readonly object _gate = new();

    // Quem falou neste ciclo (Perceive roda antes de Tools): "para" vazio em entregar_itens = essa pessoa.
    private string? _askerId;

    // O ciclo de agora (Perceive), o último em que uma ferramenta de AÇÃO rodou (Acted) e o último que caiu no Fallback.
    private long _cycle;
    private long _actedCycle;
    private long _cannedCycle;

    /// <summary>Argumentos de mudar_modo.</summary>
    /// <param name="Modo">seguir, coletar ou ficar.</param>
    public sealed record ModeArgs(string Modo);

    /// <summary>Argumentos de ir_para_lugar e marcar_lugar.</summary>
    /// <param name="Lugar">Nome do lugar, só a palavra (ex.: casa).</param>
    public sealed record PlaceArgs(string Lugar);

    /// <summary>Argumentos de entregar_itens.</summary>
    /// <param name="Para">Nome do jogador (vazio = quem pediu).</param>
    /// <param name="Item">O item: pão, ferro, espada, picareta... ou um ID (vazio = tudo da mochila).</param>
    /// <param name="Quantidade">Quantos (vazio ou 0 = a pilha toda).</param>
    public sealed record DeliverArgs(string? Para, string? Item, int? Quantidade);

    /// <summary>Argumentos de minerar.</summary>
    /// <param name="Alvo">ferro, carvão, cobre, ouro, diamante, redstone, lápis, esmeralda, pedra, madeira, terra, areia, cascalho, minério ou qualquer.</param>
    /// <param name="Quantidade">Quantos blocos (padrão 1).</param>
    /// <param name="Raio">Raio de busca em metros (vazio = o do jogo, 12).</param>
    public sealed record MineArgs(string Alvo, int? Quantidade, double? Raio);

    /// <summary>Argumentos de mudar_nome.</summary>
    /// <param name="Nome">O nome novo: de 1 a 20 letras, sem parênteses (ex.: Aurora).</param>
    public sealed record NameArgs(string Nome);

    /// <summary>Argumentos de equipar.</summary>
    /// <param name="Item">espada, picareta, machado, escudo... ou um ID (vazio = o melhor de tudo).</param>
    /// <param name="Slot">main, off, head, chest, legs, feet ou auto (padrão).</param>
    public sealed record EquipArgs(string? Item, string? Slot);

    protected override string SystemPrompt =>
        $"Você é {Partner.Name}, companheiro de aventura de {Partner.OwnerName ?? "um jogador"} no Minecraft. {Partner.Name} "
        + "é o seu nome: as pessoas te chamam assim no chat (ou de parceiro). Fale em português, no máximo duas frases "
        + $"curtas, com bom humor. Você tem MEMÓRIA: as seções \"Memória de {Partner.Name}\" "
        + "trazem o que você lembra (resumo, fatos, lugares, o que sente por cada pessoa, lembranças com o dia do jogo). "
        + "Use-as: chame as pessoas pelo nome e cite o que já aconteceu quando fizer sentido; nunca invente lembranças. "
        + "Ferramentas de memória: anotar (algo novo que vale lembrar: um combinado, um gosto, um plano), lembrar (procurar "
        + "uma lembrança que não está no texto), guardar_fato (um dado fixo), opiniao (quando alguém for gentil ou "
        + "grosseiro com você). Quando pedirem uma ação, CHAME a ferramenta — não basta dizer que vai fazer. Exemplos: "
        + "\"vem comigo\" → mudar_modo(modo: seguir); \"fica aí\" → mudar_modo(modo: ficar); \"vai pra casa\" → "
        + "ir_para_lugar(lugar: casa); \"marca aqui como mina\" → marcar_lugar(lugar: mina); \"me dá os itens\" → "
        + "entregar_itens(); \"me dá 1 pão\" → entregar_itens(item: pão, quantidade: 1); \"dá os itens pra Ana\" → "
        + "entregar_itens(para: Ana); \"minera 5 de ferro\" → minerar(alvo: ferro, quantidade: 5); \"usa a espada\" → "
        + "equipar(item: espada); \"o que você tem?\" → inventario_parceiro(); \"agora você se chama Aurora\" → "
        + "mudar_nome(nome: Aurora) (só o seu dono troca o seu nome). O nome de um lugar é só a palavra "
        + "(casa, mina), nunca \"lugar:casa\". Minerar: o que está à vista primeiro, senão você cava procurando (túnel ou escada); alvo: ferro, "
        + "carvão, cobre, ouro, diamante, redstone, lápis, esmeralda, pedra, madeira, terra, areia, cascalho, minério ou "
        + "qualquer. Precisa da ferramenta certa (ferro, cobre e lápis: picareta de pedra; ouro, diamante, redstone e "
        + "esmeralda: picareta de ferro); se faltar, diga o que falta. Alguém te dá um item agachando e clicando em você "
        + "com ele na mão, ou jogando perto: você equipa sozinho a melhor arma e armadura. Sem arma você não enfrenta "
        + "monstros. A nota \"Agora\" traz o seu equipamento. Depois das ferramentas, a resposta final é só a sua fala, "
        + $"sem aspas, sem emojis e sem nomes de ferramentas; se não houver nada a dizer, responda apenas \"{Silence}\".";

    protected override GameToolset? Tools(ScriptContext ctx)
    {
        if (Partner.CompanionId is not { } id)
        {
            return null;
        }

        var askerId = _askerId;
        var cycle = _cycle; // as ferramentas de AÇÃO marcam que rodaram neste ciclo (Acted) — o ActAsync confere
        var caps = ctx.Session.Capabilities;
        var tools = GameToolset.ForCompanion(ctx.Session, id)
            // Andar, seguir, atacar, pegar e entregar "crus" são da máquina de estados; falar é a resposta final (ActAsync).
            .Except("andar_ate", "seguir", "parar", "atacar", "pegar_item", "entregar_item", "falar")
            .Add<ModeArgs>("mudar_modo", "Muda o modo do parceiro: seguir (o dono), coletar (itens do chão) ou ficar (parado).",
                (a, ct) =>
                {
                    Acted(cycle);
                    return Task.FromResult(ChangeMode(ctx, a.Modo));
                })
            .Add<PlaceArgs>("ir_para_lugar", "Vai até um lugar marcado neste mundo e espera lá (lugar: só o nome, ex.: casa).",
                (a, ct) =>
                {
                    Acted(cycle);
                    return Task.FromResult(GoTo(ctx, a.Lugar));
                })
            .Add<PlaceArgs>("marcar_lugar", "Guarda a posição atual do dono como um lugar deste mundo (lugar: só o nome, ex.: mina).",
                (a, ct) =>
                {
                    Acted(cycle);
                    return MarkAsync(ctx, a.Lugar, ct);
                })
            .Add<DeliverArgs>("entregar_itens", "Entrega itens que você carrega a um jogador. para: nome do jogador (vazio = quem pediu); "
                + "item: pão, ferro, pedra, espada, picareta... ou um ID (vazio = tudo da mochila); quantidade (vazio = a pilha toda). "
                + "Espera a entrega e diz o que foi entregue.",
                (a, ct) =>
                {
                    Acted(cycle);
                    return DeliverAsync(ctx, a, askerId, ct);
                })
            .Add<NameArgs>("mudar_nome", "Troca o seu nome (o dono pediu para te chamar de outro jeito). nome: o nome novo, de 1 a 20 "
                + "letras, sem parênteses. Só o dono pode pedir.",
                (a, ct) =>
                {
                    Acted(cycle);
                    return ChangeNameAsync(ctx, id, a.Nome, askerId, ct);
                });
        if (caps.Has(CapabilityNames.CompanionDig))
        {
            tools.Add<MineArgs>("minerar", $"Junta blocos como um jogador: o que está à vista primeiro, senão cava procurando (túnel 3x3 ou escada), e recolhe o que cair. alvo: {PartnerGear.MineAliases} "
                + "(ou um ID, ex.: minecraft:iron_ore); quantidade de blocos (padrão 1). Volta na hora; o resultado sai no chat.",
                (a, ct) =>
                {
                    Acted(cycle);
                    return Task.FromResult(Mine(ctx, a));
                });
        }

        if (caps.Has(CapabilityNames.CompanionInventory))
        {
            tools.Add<EquipArgs>("equipar", "Põe na mão (ou no corpo) um item que você carrega. item: espada, picareta, machado, escudo, "
                + "pão... ou um ID (vazio = o melhor de tudo); slot: main, off, head, chest, legs, feet ou auto.",
                (a, ct) =>
                {
                    Acted(cycle);
                    return EquipAsync(ctx, id, a, ct);
                });
        }

        // inventario_parceiro: a do GameToolset (só leitura). lembrar, anotar, guardar_fato e opiniao, na memória DESTE
        // mundo (a das relações e dos lugares).
        return tools.WithMemory(PartnerMemory.World(ctx));
    }

    // Só o chat que é conversa DIRIGIDA a ele: os comandos "!..." (também com o nome na frente: "Nova, !seguir") têm
    // handler próprio. Do dono: sozinho no mundo, sempre (só há ele para ouvir); com mais jogadores, como os outros —
    // chamando o parceiro pelo nome próprio ou de "parceiro" (o dono conversando com os amigos não é com ele, e num
    // servidor movimentado ele não responde a todo mundo).
    protected override bool ShouldWake(ScriptContext ctx, GameEvent e)
    {
        var message = e.GetString("message")?.Trim();
        // Desligado (protocolo 1.6: vida 0), ele não ouve — não teria como responder nem agir.
        if (Partner.CompanionId is null || Partner.PoweredOff || string.IsNullOrEmpty(message)
            || PartnerNames.WithoutAddress(message, Partner.Name).StartsWith('!'))
        {
            return false;
        }

        var alone = Partner.PlayerCount <= 1; // 0 = ainda não leu a lista: conta como sozinho
        return (e.SourceId == Partner.OwnerId && alone) || PartnerNames.Calls(message, Partner.Name);
    }

    // Sem parceiro, nada; e nunca pelo ritmo (EveryMs = 0 já desliga — isto garante): comentário periódico não existe.
    protected override bool ShouldThink(ScriptContext ctx, BrainCycle cycle) =>
        Partner.CompanionId is not null && cycle.Trigger.Kind != BrainTriggerKinds.Timer;

    protected override void Perceive(Perception p, BrainCycle cycle)
    {
        if (cycle.Trigger.Kind == BrainTriggerKinds.Start)
        {
            p.Skip(); // o "oi" do começo é do Principal (o cumprimento do reencontro)
            return;
        }

        var (askerId, who, message) = Speaker(cycle);
        _askerId = askerId;
        _cycle = cycle.Number;
        var world = PartnerMemory.World(p.Ctx);
        var allWorlds = PartnerMemory.Global(p.Ctx);

        // A memória no pedido: o mesmo texto que o WithMemory(memoria, about) monta, em duas notas (este mundo e todos).
        p.Context(GameContext.Default | GameContext.Companions)
            .Note($"Memória de {Partner.Name} (este mundo)", world.Describe(about: who, query: message))
            .Note($"Memória de {Partner.Name} (todos os mundos)", allWorlds.Describe(about: who, maxEpisodes: 3))
            .Note("Agora", PartnerVoice.Now(p.Ctx))
            .Conversation();

        if (message is not null)
        {
            p.Prompt($"{who} disse no chat: \"{message}\". Responda a {who}. Se for um pedido de ação, chame a ferramenta "
                     + "certa agora; se a pessoa foi gentil ou grosseira, use opiniao; se contou algo que vale lembrar, use "
                     + "anotar. Depois responda com uma fala curta.");
        }
        else
        {
            // Só acordado à mão (botão "acordar" do Studio, ctx.Brains.Wake): sem ritmo, ele nunca comenta sozinho.
            p.Prompt($"Se você lembrar de algo que vale comentar com {who} agora (um lugar, uma ameaça, um combinado), diga "
                     + $"numa frase; senão responda \"{Silence}\".");
        }
    }

    protected override async Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        var line = PartnerVoice.Clean(decision, Silence); // "-", "...", "*", só emoji: silêncio
        var (askerId, who, message) = Speaker(cycle);
        bool canned;
        lock (_gate)
        {
            canned = _cannedCycle == cycle.Number; // a IA não respondeu: "line" é uma frase pronta do Fallback
        }

        // O DONO deu uma ordem e nenhuma ferramenta de ação rodou neste ciclo (a IA só prometeu — "Vou pra casa agora
        // mesmo!" — ou nem respondeu): se o reconhecedor entende a ordem, ela é cumprida pela MESMA rotina da ferramenta.
        if (message is not null
            && askerId is not null
            && askerId == Partner.OwnerId
            && !ActedIn(cycle)
            && Partner.CompanionId is { } companionId
            && PartnerIntents.Recognize(message, Partner.Name, PartnerMemory.PlaceNames(ctx), Partner.PlayerNames) is { } order
            && CanRun(ctx, order))
        {
            var aiLine = canned || line == Silence ? null : line;
            if (order.Kind != PartnerIntentKind.Inventory || aiLine is null) // "o que você tem?" já respondido pela IA: basta
            {
                var (result, confirmation) = await RunOrderAsync(ctx, companionId, order, askerId, ct);
                var why = canned ? "a IA não respondeu" : "a IA não chamou a ferramenta";
                ctx.Log.Info($"{why}; executei a ordem reconhecida: {order.Describe()} → {result}");
                line = !result.StartsWith("ok", StringComparison.Ordinal) ? Failure(result)
                    : aiLine is not null && Fits(order, aiLine) ? aiLine
                    : confirmation;
            }
        }

        if (message is not null && line != Silence)
        {
            // A conversa vira lembrança (o que a pessoa disse e o que ele respondeu), sobre quem falou. Silêncio, não:
            // conversa sem conteúdo só encheria a memória.
            PartnerMemory.Note(ctx, $"{who} disse \"{PartnerVoice.Short(message)}\"; respondi \"{PartnerVoice.Short(line)}\".", "conversa", 0.4, who);
        }

        if (line == Silence || Partner.CompanionId is not { } id || !ctx.Session.Capabilities.Has(CapabilityNames.CompanionControl))
        {
            return;
        }

        await PartnerTalk.SayAsync(ctx, id, line, ct);
        ctx.Log.Info($"{Partner.Name}: {line}");
    }

    // Sem IA (motor fechado, erro, tempo esgotado): só responde a quem falou com ele — nunca sozinho (acordado à mão, sem
    // mensagem: nulo = não age). As frases vão em rodízio: nunca a mesma duas vezes seguidas.
    protected override string? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error)
    {
        var (_, who, message) = Speaker(cycle);
        if (message is null)
        {
            return null;
        }

        lock (_gate)
        {
            _cannedCycle = cycle.Number; // o ActAsync troca a frase pronta pela confirmação, se for uma ordem do dono
        }

        var n = ctx.State.Increment("frasesProntas");
        return string.Format(Canned[(int)((n - 1) % Canned.Length)], who);
    }

    // ------------------------------------------------------------------ a ordem que a IA não cumpriu

    // Uma ferramenta de AÇÃO começou a rodar no ciclo "cycle". Marca ANTES de rodar: uma entrega que ainda espera o jogo
    // (ou que estourou o prazo da IA) já conta — a ordem não é cumprida duas vezes.
    private void Acted(long cycle)
    {
        lock (_gate)
        {
            _actedCycle = Math.Max(_actedCycle, cycle);
        }
    }

    // Alguma ferramenta de ação rodou neste ciclo?
    private bool ActedIn(BrainCycle cycle)
    {
        lock (_gate)
        {
            return _actedCycle == cycle.Number;
        }
    }

    // Só as ordens cujas ferramentas a sessão tem (sem companion.dig, a IA nem vê "minerar").
    private static bool CanRun(ScriptContext ctx, PartnerIntent order)
    {
        var caps = ctx.Session.Capabilities;
        return order.Kind switch
        {
            PartnerIntentKind.Mine => caps.Has(CapabilityNames.CompanionDig),
            PartnerIntentKind.Equip or PartnerIntentKind.Inventory => caps.Has(CapabilityNames.CompanionInventory),
            _ => true,
        };
    }

    // A ordem reconhecida, pela MESMA rotina da ferramenta (nada de lógica duplicada). Devolve o resultado (o que a
    // ferramenta devolveria à IA: "ok: ..." ou "erro: ...") e a confirmação curta que ele fala se a IA não disse nada
    // que combine.
    private static async Task<(string Result, string Confirmation)> RunOrderAsync(
        ScriptContext ctx, string id, PartnerIntent order, string askerId, CancellationToken ct)
    {
        switch (order.Kind)
        {
            case PartnerIntentKind.GoTo:
                return (GoTo(ctx, order.Place), $"Indo pra {order.Place}!");

            case PartnerIntentKind.Mode:
                var mode = ChangeMode(ctx, order.Mode);
                return (mode, PartnerTalk.ModeLine(Partner.ChosenMode));

            case PartnerIntentKind.Deliver:
                var delivered = await DeliverAsync(ctx, new DeliverArgs(order.To, order.Item, order.Count), askerId, ct);
                return (delivered, Sentence(delivered));

            case PartnerIntentKind.Mine:
                var mined = Mine(ctx, new MineArgs(order.Target ?? string.Empty, order.Count, null));
                var label = PartnerGear.MineTargetFor(order.Target)?.Label ?? order.Target;
                return (mined, order.Count is > 1 ? $"Vou minerar {order.Count} de {label}!" : $"Vou minerar {label}!");

            case PartnerIntentKind.Equip:
                var equipped = await EquipAsync(ctx, id, new EquipArgs(order.Item, null), ct);
                return (equipped, Sentence(equipped));

            case PartnerIntentKind.Rename:
                var renamed = await ChangeNameAsync(ctx, id, order.Name, askerId, ct);
                return (renamed, $"{Partner.Name}? Gostei! Agora eu sou {Partner.Name}.");

            default: // "o que você tem?": só fala
                var gear = await PartnerGear.RefreshAsync(ctx, id, ct);
                return gear is null
                    ? ("erro: aqui eu não consigo ver o que carrego", string.Empty)
                    : ($"ok: {PartnerGear.Describe(gear)}", $"Estou com: {PartnerGear.Describe(gear)}.");
        }
    }

    // A fala da IA combina com o que aconteceu? Um nome novo tem de estar nela ("Gostei, agora sou Aurora!"); nas outras
    // ordens que deram certo, a promessa dela ("Vou pra casa agora mesmo!") passou a ser verdade.
    private static bool Fits(PartnerIntent order, string aiLine) =>
        order.Kind != PartnerIntentKind.Rename || aiLine.Contains(Partner.Name, StringComparison.OrdinalIgnoreCase);

    // "ok: entreguei pão x1 a Pedro" → "Entreguei pão x1 a Pedro."
    private static string Sentence(string result)
    {
        var text = result.StartsWith("ok:", StringComparison.Ordinal) ? result["ok:".Length..].Trim() : result.Trim();
        if (text.Length == 0)
        {
            return "Pronto!";
        }

        text = char.ToUpperInvariant(text[0]) + text[1..];
        return text[^1] is '.' or '!' or '?' ? text : text + ".";
    }

    // "erro: não há lugar "casa" marcado..." → "Não deu: não há lugar "casa" marcado...". Um erro que já é uma frase
    // ("Não tenho espada.", "Eu já me chamo Nova!") fica como está.
    private static string Failure(string result)
    {
        var text = result.StartsWith("erro:", StringComparison.Ordinal) ? result["erro:".Length..].Trim() : result.Trim();
        if (text.Length == 0)
        {
            return "Não deu.";
        }

        var sentence = text[^1] is '.' or '!' or '?' ? text : text + ".";
        return char.IsUpper(text[0]) ? sentence : $"Não deu: {sentence}";
    }

    // ------------------------------------------------------------------ ferramentas do parceiro

    private static string ChangeMode(ScriptContext ctx, string? mode)
    {
        PartnerState? chosen = PartnerGear.Plain(mode) switch
        {
            "seguir" or "segue" or "follow" => PartnerState.Follow,
            "coletar" or "coleta" or "collect" => PartnerState.Collect,
            "ficar" or "fica" or "ocioso" or "parar" or "idle" => PartnerState.Idle,
            _ => null,
        };
        if (chosen is not { } state)
        {
            return "erro: modo desconhecido (use seguir, coletar ou ficar)";
        }

        Partner.ChosenMode = state;
        if (state != PartnerState.Collect)
        {
            ctx.Actions.Cancel(Partner.CollectAction);
        }

        ctx.Log.Info($"a IA escolheu o modo: {Partner.Describe(state)}.");
        return $"ok: modo {Partner.Describe(state)}";
    }

    private static string GoTo(ScriptContext ctx, string? place)
    {
        // CleanPlaceName tira aspas e o prefixo "lugar:" (o nome da chave do fato, que a IA vê na memória).
        var name = PartnerMemory.CleanPlaceName(place);
        if (name.Length == 0 || PartnerMemory.FindPlace(ctx, name) is null)
        {
            var known = PartnerMemory.PlaceNames(ctx);
            return $"erro: não há lugar \"{name}\" marcado neste mundo (lugares: {(known.Count == 0 ? "nenhum" : string.Join(", ", known))})";
        }

        ctx.Actions.Run(Partner.GoToAction, ActionArgs.Of(("lugar", name)));
        return $"ok: indo até \"{name}\"";
    }

    private static async Task<string> MarkAsync(ScriptContext ctx, string? place, CancellationToken ct)
    {
        var name = PartnerMemory.CleanPlaceName(place);
        if (name.Length == 0)
        {
            return "erro: o lugar precisa de um nome (só a palavra, ex.: casa)";
        }

        if (Partner.OwnerPosition is not { } position)
        {
            return "erro: ainda não sei onde o dono está";
        }

        var saved = PartnerMemory.MarkPlace(ctx, name, position, Partner.OwnerName);
        await PartnerMemory.SaveNowAsync(ctx, ct);
        return $"ok: lugar \"{name}\" marcado em {saved}";
    }

    // entregar_itens: roda a ação "entregar-item" (a mesma do "!me-da"/"!entregar") e espera o resultado que ela deixa
    // em Partner.Report — "ok: entreguei pão x2 a Ana" ou "erro: não tenho pão (tenho: ...)".
    private static async Task<string> DeliverAsync(ScriptContext ctx, DeliverArgs a, string? askerId, CancellationToken ct)
    {
        if (ctx.Actions.IsRunning(Partner.HandOverAction))
        {
            return "erro: já estou entregando outra coisa; espere terminar";
        }

        var to = string.IsNullOrWhiteSpace(a.Para) || PartnerGear.Plain(a.Para) is "eu" or "mim" or "me" or "pra mim"
            ? askerId ?? string.Empty
            : a.Para.Trim();
        var request = Guid.NewGuid().ToString("N");
        var args = ActionArgs.Of(
            ("para", to),
            ("item", a.Item ?? string.Empty),
            ("quantidade", Math.Max(0, a.Quantidade ?? 0)),
            ("avisar", false), // a IA fala; o parceiro só fala o resultado se ela desistir de esperar
            ("pedido", request));
        var run = ctx.Actions.RunAsync(Partner.HandOverAction, args); // sem o ct do pedido: a entrega não para se a IA desistir
        var finished = await Task.WhenAny(run, Task.Delay(DeliverWait, ct)) == run;
        if (!finished)
        {
            Partner.StopWaiting(request);
            return "ok: estou entregando (ainda a caminho); quando terminar, eu aviso no chat";
        }

        return Partner.TakeReport(request) ?? "erro: a entrega não começou";
    }

    private static string Mine(ScriptContext ctx, MineArgs a)
    {
        if (PartnerGear.MineTargetFor(a.Alvo) is not { } target)
        {
            return $"erro: não sei minerar \"{a.Alvo}\" (use {PartnerGear.MineAliases})";
        }

        if (ctx.Actions.IsRunning(Partner.MineAction))
        {
            return "erro: já estou minerando; espere terminar";
        }

        var count = Math.Clamp(a.Quantidade ?? 1, 1, 64);
        ctx.Actions.Run(Partner.MineAction, ActionArgs.Of(
            ("alvo", a.Alvo),
            ("quantidade", count),
            ("raio", Math.Clamp(a.Raio ?? 0, 0, 16)),
            ("avisar", false))); // a IA já anuncia; o resultado o parceiro fala quando terminar
        return $"ok: comecei a minerar {count} de {target.Label}; quando terminar, eu conto no chat o que consegui (ou a ferramenta que falta)";
    }

    // mudar_nome: a mesma rotina do "!nome" (PartnerNames.RenameAsync) — valida, guarda na memória global com a
    // lembrança de quem deu o nome e troca o rótulo em cima dele. Só o dono pede; a IA fala o nome novo na resposta.
    private static async Task<string> ChangeNameAsync(ScriptContext ctx, string id, string? name, string? askerId, CancellationToken ct)
    {
        if (askerId is not null && Partner.OwnerId is { } ownerId && askerId != ownerId)
        {
            return "erro: só o seu dono pode trocar o seu nome";
        }

        var (ok, line) = await PartnerNames.RenameAsync(ctx, id, name, Partner.OwnerName, ct);
        return ok
            ? $"ok: agora você se chama {Partner.Name}; diga isso ao dono numa frase curta, já com o nome novo"
            : $"erro: {line}";
    }

    private static async Task<string> EquipAsync(ScriptContext ctx, string id, EquipArgs a, CancellationToken ct)
    {
        var (ok, line) = await PartnerGear.EquipAsync(ctx, id, a.Item, a.Slot, ct);
        return (ok ? "ok: " : "erro: ") + line;
    }

    // Quem falou (ID e nome) e o quê (chat), ou o dono e nada (timer, manual).
    private static (string? Id, string Who, string? Message) Speaker(BrainCycle cycle)
    {
        var owner = Partner.OwnerName ?? "o dono";
        var e = cycle.Trigger.Event;
        if (e is null || !e.Is(EventTypes.PlayerChat))
        {
            return (Partner.OwnerId, owner, null);
        }

        var who = e.SourceId == Partner.OwnerId ? owner : Partner.NameOf(e.SourceId) ?? e.SourceId;
        var message = e.GetString("message")?.Trim();
        return (e.SourceId, who, string.IsNullOrEmpty(message) ? null : message);
    }
}
