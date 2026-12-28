// PartnerMind — o cérebro PRINCIPAL do parceiro com IA (o deliberativo): conversa no chat LEMBRANDO do que já aconteceu,
// recebe ordens em linguagem natural, planeja as tarefas e decide "o que faço agora" quando ninguém pede nada.
//
// O corpo continua com a máquina de estados (Principal/PartnerBrain.cs): seguir, coletar, defender, recuar, ir até um
// lugar. Em perigo imediato quem manda é o reflexo de combate (Reflexos/, o cérebro reativo que aprende, sem a IA): ele
// tem prioridade e este cérebro retoma depois. Este é a VOZ e a CABEÇA.
//
// O ciclo (o ModBridge roda sozinho):
// 1. ShouldWake/ShouldThink — acorda com o chat DIRIGIDO a ele (Compartilhado/PartnerHearing.cs): do dono — sozinho no
//    mundo, todo chat; com mais gente, quando o chama ("Nova", "parceiro"), dá uma ORDEM que o reconhecedor entende
//    ("procura ferro") ou continua a conversa (os dois se falaram há menos de 60 s) — e de outro jogador só pelo NOME
//    PRÓPRIO ("parceiro" de outro jogador é com o parceiro dele); nunca com os comandos "!..." (esses são do
//    Eventos/player.chat/OnChatCommand.cs); sem parceiro no mundo, ou com ele DESLIGADO, pula. Sem ritmo (EveryMs = 0): nada de comentário periódico. Além do chat, o Principal
//    o acorda com o motivo "autonomia" (Compartilhado/PartnerChores.cs) quando o dono não dá ordens há um tempo;
//    A VOZ do dono ("player.voice", ligada por ele na tela Áudio do Studio) acorda pelas mesmas regras — com o nome, uma
//    ordem reconhecida ou a conversa em andamento; na opção "voz" = sempre, tudo o que ele fala. As ordens que se entendem
//    sem IA ("vem", "para", "abre o baú"), faladas ou escritas, saem antes (PartnerHearing.FastOrder). O som do jogo ("hearing.speech") nunca acorda: é
//    contexto;
// 2. Perceive — ENXUTO (contexto grande = resposta lenta): quem está por perto, a memória que combina com a mensagem, a nota
//    "Agora" (modo, tarefa, equipamento), os objetos por perto (world.objects) e o que deu nos últimos pedidos. A conversa
//    tem teto (conversationTokens no manifesto): passou, vira um resumo. Modelo: a opção "modelo" (PartnerVoice.Profile);
// 3. a IA ESCOLHE, com poucas ferramentas (as do jogo da sessão): Minecraft — obter, procurar, fabricar, colocar, minerar,
//    cavar_escada, cavar_tunel, vir_ate, mudar_cor...; Skyrim — SkyrimMind.cs. Ferramenta de ação é ENCOMENDA (Take): guarda
//    a rotina e a resposta da IA acaba ali (GameToolset.StopWhen), sem gerar outra vez;
// 4. ActAsync — cumpre as encomendas em segundo plano (CarryOutAsync) e SÓ ENTÃO fala, com a frase do resultado que o jogo
//    deu ("Abri o baú." / "Não consegui abrir o cofre: está trancado."); se demora, antes diz no máximo "Vou tentar ...". A IA
//    não chamou nada? Se a mensagem era uma ordem que o reconhecedor entende ("você pode fechar a porta?"), ele a cumpre
//    pelo mesmo comando "!"; senão a fala passa pela TRAVA (Compartilhado/PartnerTruth.cs): o que ela afirma ter feito e não
//    fez não é dito. Uma ordem nova do dono no meio do pensamento vale mais: a encomenda antiga é largada.
// AUTONOMIA ("o que faço agora"): acordado com o motivo "autonomia", ele vê as tarefas POSSÍVEIS agora (recolher itens
// do chão, juntar madeira, juntar pedra, fazer tochas, vigiar à noite) e a única ferramenta é fazer_tarefa(tarefa,
// aviso): a tarefa AVISA numa frase curta antes de começar e roda perto do dono (Acoes/Assincronas/UsefulChore.cs). Se
// nada for útil, nenhuma — e ele não fala. Sem o motor: a escolha padrão. A opção "autonomia" desliga.
// Sem o motor-llm, o Fallback responde só a quem falou com ele, com uma frase pronta — e uma ORDEM reconhecida do dono é
// cumprida do mesmo jeito. Os comandos "!..." continuam valendo.
// PLANOS (proposta NIVEL-4-E-PLANOS; Compartilhado/PartnerPlans.cs): o pedido de recurso com RECEITA (ferro, madeira,
// pedra, carvão — Planos/obter_*.json) e "faz tochas" viram um PLANO passo a passo (ação "plano"), com o "obter" do mod
// de reserva — pela ferramenta (obter, fabricar, e minerar trocado por obter) e pela ordem reconhecida, com o pedido e
// quem pediu (PlanOrder). fazer_plano(objetivo, quantidade) acha a receita pelos apelidos ("abrigo pra noite") ou pede à
// IA os passos (Compartilhado/PartnerPlanner.cs); parar_tarefa() larga. As LIÇÕES do nível 4 entram no Perceive.
// NÍVEL 4 ("refletir"; opção "reflexao"): Reflection liga, DescribeForReflection conta o estado (mochila, mão, vida,
// distância do dono, dia/noite, arredores), OnReflectionSaidAsync fala o que ele mudou; a pergunta do nível 4 espera o
// "sim"/"não" do dono, que o ShouldWake entrega ao plano (PartnerPlans.TryAnswer) sem virar conversa.
// MULTI-JOGO (Compartilhado/PartnerGame.cs): no Skyrim, o pedido de sistema, as ferramentas (esperar, interagir,
// usar_habilidade, curar_jogador, mudar_aparencia, fazer_plano) são os da
// companheira (Compartilhado/Jogos/Skyrim/SkyrimMind.cs); as de cavar, fabricar, cor e "vir" (do Minecraft) saem. O
// resto — memória, conversa, níveis 1–4, planos — é o mesmo. Com o jogo segurando o corpo (cena, diálogo, queda —
// Compartilhado/PartnerControl.cs), o ShouldWake não acorda.

[Brain(BrainName, EveryMs = 0, WakeOn = ["player.chat", "player.voice"],
    Description = "O cérebro principal do parceiro: conversa lembrando do que já aconteceu, entende pedidos em linguagem natural (\"procura ferro\", \"acha uma caverna\", \"faz uma picareta\"), planeja as tarefas e, sem ordens, escolhe uma tarefa útil perto do dono.")]
public sealed class PartnerMind : Brain
{
    public const string BrainName = "parceiro";

    private const string Silence = "-";

    /// <summary>
    /// Quanto entregar_itens espera o fim da entrega (roda depois da resposta da IA: o prazo dela não conta). Passou disto,
    /// a própria ação fala o resultado.
    /// </summary>
    private static readonly TimeSpan DeliverWait = TimeSpan.FromSeconds(45);

    /// <summary>Quanto uma ordem nova espera a tarefa anterior (a útil, que ela cancelou) soltar o corpo.</summary>
    private static readonly TimeSpan BusyWait = TimeSpan.FromSeconds(3);

    // Sem a IA, a resposta a quem falou com ele (em rodízio: nunca a mesma duas vezes seguidas). Só quando falam com ele
    // — nunca sozinho — e sem "tô aqui": que ele está ativo, já dá para ver.
    private static readonly string[] Canned =
    [
        "Desculpa, {0}, me enrolei aqui. Fala de novo daqui a pouco?",
        "Agora não consegui pensar direito, {0}. Os comandos com ! sempre funcionam (!ajuda).",
        "Hmm, {0}, não peguei essa. Tenta de novo, ou usa !ajuda.",
    ];

    // Onde não há chat, sem os comandos dele.
    private static readonly string[] CannedAloud = ["Desculpa, {0}, me enrolei aqui. Fala de novo daqui a pouco?", "Hmm, {0}, não peguei essa. Fala de novo?"];

    private readonly object _gate = new();

    // Quem falou neste ciclo (Perceive roda antes de Tools): "para" vazio em entregar_itens = essa pessoa.
    private string? _askerId;

    // O que as pessoas disseram e ainda não teve resposta: falar de novo cancela a resposta que estava sendo pensada, e a
    // próxima responde às duas falas juntas.
    private static readonly TimeSpan UnansweredFor = TimeSpan.FromSeconds(25);
    private readonly List<(string? AskerId, string Text, DateTimeOffset At)> _unanswered = [];
    private int _answering;

    // O que a pessoa disse neste ciclo: um pedido de recurso ("pega 6 madeiras") que a IA mandou para "minerar" vai para
    // o "obter" (PartnerIntents.WantsObtain).
    private string? _message;

    // O ciclo de agora (Perceive), o último em que uma ferramenta de AÇÃO rodou (Acted), o último que caiu no Fallback e
    // o último de autonomia.
    private long _cycle;
    private long _actedCycle;
    private long _cannedCycle;
    private long _autonomyCycle;

    // As ações que a IA encomendou no ciclo (Take), para cumprir depois da resposta; e o número da ordem do dono quando o
    // ciclo começou (se ele mandar outra coisa no meio, as encomendas caducam).
    private readonly List<Errand> _errands = [];
    private long _orderAtStart;

    /// <summary>Uma encomenda: o nome (com o alvo: não repete), o que é ("abrir o baú") e a rotina ("ok: ..."/"erro: ...").</summary>
    private sealed record Errand(long Cycle, string Name, string What, bool IsOrder, Func<CancellationToken, Task<string>> Run);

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

    /// <summary>Argumentos de obter.</summary>
    /// <param name="Alvo">ferro, carvão, cobre, ouro, diamante, redstone, lápis, esmeralda, madeira, pedra ou minério.</param>
    /// <param name="Quantidade">Quantos (padrão 1; ex.: 3 de ferro, 8 de madeira).</param>
    public sealed record ObtainArgs(string Alvo, int? Quantidade);

    /// <summary>Argumentos de procurar.</summary>
    /// <param name="Alvo">caverna, ravina, montanha (paredão) ou um material (ferro, carvão...).</param>
    /// <param name="Distancia">Até quantos metros do dono (vazio = 64, o máximo).</param>
    public sealed record ExploreArgs(string Alvo, double? Distancia);

    /// <summary>Argumentos de fabricar.</summary>
    /// <param name="Item">tocha, mesa, fornalha, baú, graveto, picareta, picareta de pedra, espada de ferro...</param>
    /// <param name="Quantidade">Quantos (padrão 1).</param>
    public sealed record CraftArgs(string Item, int? Quantidade);

    /// <summary>Argumentos de colocar.</summary>
    /// <param name="Bloco">tocha, mesa, fornalha, baú, pedra, terra... (um que você carrega).</param>
    public sealed record BlockArgs(string Bloco);

    /// <summary>Argumentos de cavar_escada.</summary>
    /// <param name="Profundidade">Quantos blocos descer (padrão 16, máximo 48).</param>
    public sealed record StairsArgs(int? Profundidade);

    /// <summary>Argumentos de olhar_tela.</summary>
    /// <param name="Pergunta">O que a pessoa quer saber sobre a tela, nas palavras dela.</param>
    public sealed record LookAtScreenArgs(string? Pergunta);

    /// <summary>Argumentos de parar_tarefa.</summary>
    /// <param name="Motivo">Por que parar (opcional).</param>
    public sealed record StopArgs(string? Motivo);

    /// <summary>Argumentos de fazer_tarefa (autonomia).</summary>
    /// <param name="Tarefa">Uma das tarefas possíveis agora: recolher, madeira, pedra, tochas ou vigiar.</param>
    /// <param name="Aviso">Uma frase curta para o dono, dita ANTES de começar (ex.: "Vou juntar um pouco de madeira aqui perto.").</param>
    public sealed record ChoreArgs(string Tarefa, string? Aviso);

    /// <summary>novo_objetivo e prometer.</summary>
    /// <param name="Objetivo">O objetivo em poucas palavras, com um verbo ("conseguir 6 de ferro").</param>
    /// <param name="Motivo">Por quê, numa frase curta.</param>
    public sealed record GoalArgs(string Objetivo, string? Motivo);

    /// <summary>Argumentos de mudar_nome.</summary>
    /// <param name="Nome">O nome novo: de 1 a 20 letras, sem parênteses (ex.: Aurora).</param>
    public sealed record NameArgs(string Nome);

    /// <summary>Argumentos de mudar_cor.</summary>
    /// <param name="Cor">azul, vermelho, verde, amarelo, roxo, laranja, rosa, grafite, padrão (a original) ou auto.</param>
    public sealed record ColorArgs(string Cor);

    /// <summary>Argumentos de vir_ate.</summary>
    /// <param name="Alvo">Quem chamou (nome do jogador; vazio = o dono).</param>
    public sealed record ComeArgs(string? Alvo);

    /// <summary>Argumentos de equipar.</summary>
    /// <param name="Item">espada, picareta, machado, escudo... ou um ID (vazio = o melhor de tudo).</param>
    /// <param name="Slot">main, off, head, chest, legs, feet ou auto (padrão).</param>
    public sealed record EquipArgs(string? Item, string? Slot);

    /// <summary>Argumentos de fazer_plano.</summary>
    /// <param name="Objetivo">O que fazer, em poucas palavras (ex.: ferro, tochas, abrigo para a noite, me preparar pra minerar).</param>
    /// <param name="Quantidade">Quantos, se fizer sentido (vazio = o padrão).</param>
    public sealed record PlanArgs(string Objetivo, int? Quantidade);

    // MULTI-JOGO (Compartilhado/PartnerGame.cs): no Skyrim, o pedido da companheira (Compartilhado/Jogos/Skyrim/SkyrimMind.cs).
    // Com a voz ligada, a IA também pode escolher a emoção (Compartilhado/PartnerMood.cs).
    protected override string SystemPrompt =>
        (PartnerGame.IsSkyrim ? SkyrimMind.SystemPrompt(TryContext()) : PartnerGame.IsCyberpunk ? CyberpunkMind.SystemPrompt(TryContext()) : PartnerGame.CoreOnly ? GenericPrompt : MinecraftPrompt)
        + (TryContext()?.Voice.Available == true ? PartnerMood.Instruction : string.Empty);

    // O contexto, se o cérebro já começou (senão nulo).
    private ScriptContext? TryContext()
    {
        try
        {
            return Context;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    // Jogo sem perfil próprio: conversa e usa só o que o jogo declarou, sem supor blocos, missões ou inventário.
    private static string GenericPrompt =>
        $"Você é {Partner.Name}, companheiro de aventura de {Partner.OwnerName ?? "um jogador"} no jogo {PartnerGame.Title}, bem-humorado. "
        + $"Fale em português. {PartnerSpeech.Style}\n"
        + "Pediram uma AÇÃO? Chame a ferramenta. Quem conta o resultado é o jogo: NUNCA diga que fez algo. Exemplos: "
        + "\"vem comigo\" → mudar_modo(modo: seguir); \"fica aí\" → mudar_modo(modo: ficar); \"vai pra casa\" → ir_para_lugar(lugar: casa); "
        + "\"esquece isso\" → parar_tarefa().\n"
        + "Não há ferramenta para o pedido? Diga que neste jogo você não sabe fazer isso.\n"
        + "Pergunta ou conversa? Só responda, sem ferramenta, com o que está nas notas (\"Memória\", \"Agora\", \"Objetos por "
        + "perto\"). O que não está lá você não sabe: não invente lembranças, feitos nem regras do jogo.";

    // As ferramentas de um jogo sem perfil próprio (com o que ele declarar).
    private static readonly string[] GenericTools =
    [
        "mudar_modo", "ir_para_lugar", "marcar_lugar", "entregar_itens", "parar_tarefa", "prometer", "mudar_nome", "fazer_plano", "equipar",
        "interagir", "anotar", "lembrar", "opiniao", "olhar_tela",
    ];

    private static string MinecraftPrompt =>
        $"Você é {Partner.Name}, companheiro de aventura de {Partner.OwnerName ?? "um jogador"} no Minecraft, bem-humorado. "
        + "Aqui o mundo é de blocos: você quebra e coloca blocos. Preso num buraco, separado por parede ou perdido numa caverna, "
        + "você sai cavando, faz degrau, ponte ou sobe em torre (vir_ate faz tudo isso): nunca diga que está preso sem tentar. "
        + $"Fale em português. {PartnerSpeech.Style}\n"
        + "Pediram uma AÇÃO? Chame a ferramenta. Quem conta o resultado é o jogo: NUNCA diga que fez algo. Exemplos: "
        + "\"procura ferro\" → obter(alvo: ferro, quantidade: 3); \"junta pedra\" → obter(alvo: pedra, quantidade: 8); "
        + "\"acha uma caverna\" → procurar(alvo: caverna); \"faz tochas\" → fabricar(item: tocha, quantidade: 8); \"põe uma tocha "
        + "aqui\" → colocar(bloco: tocha); \"minera esse ferro aí\" → minerar(alvo: ferro); \"vem comigo\" → mudar_modo(modo: seguir); "
        + "\"fica aí\" → mudar_modo(modo: ficar); \"vem até mim\" → vir_ate(); \"vai pra casa\" → ir_para_lugar(lugar: casa); "
        + "\"me dá 1 pão\" → entregar_itens(item: pão, quantidade: 1); \"abre a porta\" → interagir(acao: abrir, alvo: porta); "
        + "\"esquece isso\" → parar_tarefa(). Várias etapas (\"faz um abrigo pra noite\") → fazer_plano(objetivo).\n"
        + "Não há ferramenta para o pedido (voar, cozinhar, construir uma casa)? Diga que não sabe fazer.\n"
        + "Pergunta ou conversa? Só responda, sem ferramenta, com o que está nas notas (\"Memória\", \"Agora\", \"Objetos por "
        + "perto\"). O que não está lá você não sabe: não invente lembranças nem feitos.\n"
        + "Minérios te curam. Sem arma você não enfrenta monstros. Alguém te dá um item agachando e clicando em você.";

    // As ferramentas que ficam no Minecraft (com o que o jogo declarar): poucas, para a IA escolher certo e rápido.
    private static readonly string[] MinecraftTools =
    [
        "mudar_modo", "vir_ate", "ir_para_lugar", "marcar_lugar", "entregar_itens", "parar_tarefa", "prometer", "mudar_nome", "mudar_cor", "obter", "procurar",
        "cavar_escada", "cavar_tunel", "fazer_plano", "fabricar", "colocar", "minerar", "equipar", "interagir", "anotar", "lembrar", "opiniao", "olhar_tela",
    ];

    protected override GameToolset? Tools(ScriptContext ctx)
    {
        if (Partner.CompanionId is not { } id)
        {
            return null;
        }

        var askerId = _askerId;
        var message = _message;
        var cycle = _cycle; // as ferramentas de AÇÃO marcam que rodaram neste ciclo (Acted) — o ActAsync confere
        bool autonomy;
        lock (_gate)
        {
            autonomy = _autonomyCycle == cycle;
        }

        if (autonomy)
        {
            if (PartnerAutonomy.On(ctx))
            {
                return GameToolset.Empty(ctx.Session)
                    .Add<ChoreArgs>("fazer_tarefa", "Escolhe UMA das opções de agora pela chave (tarefa).", (a, _) => Task.FromResult(PartnerAutonomy.Choose(a.Tarefa)))
                    .Add<GoalArgs>("novo_objetivo", "Um objetivo SEU, fora da lista: você larga o que fazia e vai fazer.", (a, _) => Task.FromResult(PartnerAutonomy.Decide(ctx, a.Objetivo, a.Motivo)));
            }

            // "O que faço agora": a única ferramenta é escolher UMA tarefa útil (ela avisa o dono antes de começar).
            return GameToolset.Empty(ctx.Session)
                .Add<ChoreArgs>("fazer_tarefa", "Começa UMA tarefa útil perto do dono, das possíveis agora (recolher, madeira, pedra, "
                    + "tochas, vigiar). aviso: uma frase curta para o dono, dita antes de começar. Se nada for útil, não chame.",
                    (a, ct) =>
                    {
                        Acted(ctx, cycle, ownerOrder: false);
                        return Task.FromResult(StartChore(ctx, a));
                    });
        }

        var byOwner = askerId is not null && askerId == Partner.OwnerId; // ordem do dono: a tarefa útil cede a vez
        var order = new PlanOrder(message, PartnerPlans.Who(askerId)); // o pedido e quem pediu: o que o plano (e o nível 4) vê
        var caps = ctx.Session.Capabilities;
        Task<string> Order(string name, string what, Func<CancellationToken, Task<string>> run) => Take(cycle, name, what, byOwner, run);
        Task<string> Now(string name, string what, Func<string> run) => Take(cycle, name, what, byOwner, _ => Task.FromResult(run()));

        var tools = GameToolset.ForCompanion(ctx.Session, id)
            .Add<ModeArgs>("mudar_modo", "seguir (o dono), coletar (itens do chão) ou ficar (parado). Larga a tarefa em andamento.",
                (a, _) => Now($"mudar_modo {a.Modo}", "mudar de modo", () =>
                    PartnerGame.IsMinecraft && IsFollow(a.Modo) && PartnerIntents.IsCall(message) ? ComeHere(ctx, askerId) : ChangeMode(ctx, a.Modo)))
            .Add<PlaceArgs>("ir_para_lugar", "Vai até um lugar marcado e espera lá (lugar: só o nome, ex.: casa).",
                (a, _) => Now($"ir_para_lugar {a.Lugar}", $"ir até {a.Lugar}", () => GoTo(ctx, a.Lugar)))
            .Add<PlaceArgs>("marcar_lugar", "Guarda onde o dono está como um lugar (lugar: só o nome, ex.: mina).",
                (a, _) => Order($"marcar_lugar {a.Lugar}", "marcar o lugar", ct => MarkAsync(ctx, a.Lugar, ct)))
            .Add<DeliverArgs>("entregar_itens", "Entrega itens que você carrega. para: o jogador (vazio = quem pediu); item (vazio = tudo); quantidade (vazio = todos).",
                (a, _) => Order($"entregar_itens {a.Item} {a.Para}", "entregar", ct => DeliverAsync(ctx, a, askerId, ct)))
            .Add<StopArgs>("parar_tarefa", "Larga a tarefa ou o plano em andamento (parar, cancelar, esquecer).",
                (a, _) => Now("parar_tarefa", "parar", () => StopTasks(ctx, a.Motivo)))
            .Add<GoalArgs>("prometer", "Pediram algo para DEPOIS (\"depois me traz ferro\"): guarda a promessa e cumpre quando puder.",
                (a, _) => Now("prometer", "prometer", () => PartnerAutonomy.On(ctx) ? PartnerAutonomy.Promise(ctx, a.Objetivo) : "erro: só guardo promessas no modo autônomo; peça quando quiser que eu faça"))
            .Add<NameArgs>("mudar_nome", "Troca o seu nome (só o dono pede).",
                (a, _) => Order("mudar_nome", "mudar de nome", ct => ChangeNameAsync(ctx, id, a.Nome, askerId, ct)))
            .Add<PlanArgs>("fazer_plano", PartnerGame.IsSkyrim
                    ? "Um pedido com várias etapas (\"abre o baú e depois volta\", \"vigia o acampamento\"): monta e segue um plano."
                    : "Um pedido com várias etapas ou que não é só um recurso (\"faz um abrigo pra noite\"): monta e segue um plano.",
                (a, _) => Order("fazer_plano", "fazer isso", ct => MakePlanAsync(ctx, a, order, ct)));
        if (caps.Has(CapabilityNames.CompanionInventory))
        {
            tools.Add<EquipArgs>("equipar", "Põe na mão ou no corpo um item que você carrega (vazio = o melhor de tudo).",
                (a, _) => Order($"equipar {a.Item}", "me equipar", ct => EquipAsync(ctx, id, a, ct)));
        }

        if (PartnerEyes.Allowed(ctx))
        {
            tools.Add<LookAtScreenArgs>("olhar_tela", "Olha a tela do jogador. Use quando ele aponta para algo que vê: \"o que é aquilo?\", \"tá vendo isso?\", \"lê essa placa\".",
                (a, _) => Look(cycle, string.IsNullOrWhiteSpace(message) ? a.Pergunta : message));
        }

        // Uma encomenda na rodada: a resposta acaba ali; quem fala o resultado é o CarryOutAsync, depois do fim.
        tools.StopWhen = () => Taken(cycle) > 0;
        if (PartnerGame.IsSkyrim)
        {
            return SkyrimMind.AddTools(tools, ctx, id, askerId, message, Order).WithMemory(PartnerMemory.World(ctx)).Only(SkyrimMind.ToolNames);
        }

        // Substitui a mudar_cor do GameToolset: esta também guarda a cor na memória global (a do "!cor").
        tools.Add<ColorArgs>("mudar_cor", $"Muda a cor do seu corpo: {PartnerColors.Palette}, padrão ou auto (só o dono pede).",
            (a, _) => Take(cycle, $"mudar_cor {a.Cor}", "mudar de cor", false, ct => ChangeColorAsync(ctx, id, a.Cor, askerId, ct))); // não mexe no corpo: a tarefa continua
        tools.Add<ComeArgs>("vir_ate", "Vem ATÉ quem chamou (\"vem até mim\", \"cava até aqui\", \"sai do buraco\"): quebra blocos e faz degrau, ponte ou torre no caminho.",
            (a, _) => Order("vir_ate", "ir até você", async ct =>
            {
                var who = string.IsNullOrWhiteSpace(a.Alvo) ? null : (await Partner.FindPlayerAsync(ctx, a.Alvo, ct))?.Id;
                return ComeHere(ctx, who ?? askerId);
            }));
        if (caps.Has(CapabilityNames.CompanionInteract))
        {
            tools.Add<SkyrimMind.UseArgs>("interagir", "Mexe num objeto do mundo. acao: abrir, fechar ou usar. alvo: a palavra que a pessoa disse (porta, baú, barril, alavanca).",
                (a, _) =>
                {
                    var what = SkyrimMind.Target(a.Alvo, message);
                    return SkyrimMind.Verb(a.Acao) is { } verb
                        ? Order($"interagir {verb} {what}", $"{verb} {PartnerObjects.LabelFor(what)}", async ct => SkyrimMind.Result(await PartnerObjects.UseAsync(ctx, id, what, verb, ct)))
                        : Order($"interagir {a.Acao}", a.Acao!, _ => Task.FromResult($"erro: Não sei {a.Acao} coisas."));
                });
        }

        if (caps.Has(CapabilityNames.CompanionDig))
        {
            tools.Add<ObtainArgs>("obter", $"Consegue um RECURSO do começo ao fim (faz a ferramenta, procura, minera e volta). alvo: {PartnerTasks.ObtainAliases}.",
                (a, _) => Order($"obter {a.Alvo}", $"conseguir {a.Alvo}", ct => ObtainAsync(ctx, a.Alvo, a.Quantidade, ct, order)))
                .Add<ExploreArgs>("procurar", "Só ACHA o lugar e vai até lá, sem minerar: caverna, ravina, montanha.",
                    (a, _) => Order($"procurar {a.Alvo}", $"procurar {a.Alvo}", ct => ExploreAsync(ctx, a, ct)))
                .Add<StairsArgs>("cavar_escada", "Cava uma escada para baixo (profundidade em blocos, padrão 16, até 48).",
                    (a, _) => Order("cavar_escada", "cavar a escada", ct => StartTaskAsync(
                        ctx, Partner.StairsAction, ActionArgs.Of(("profundidade", Math.Clamp(a.Profundidade ?? 16, 1, 48))), ct)))
                .Add<MineArgs>("minerar", "Só \"minera isso aqui\" (o que está à vista) ou terra, areia, cascalho. Recurso é com obter.",
                    (a, _) => Order($"minerar {a.Alvo}", $"minerar {a.Alvo}", ct =>
                    {
                        if (PartnerIntents.WantsObtain(message, a.Alvo))
                        {
                            // "pega 6 madeiras" é pedido de recurso: vai direto para o obter (procura em volta), não para o que está à vista.
                            ctx.Log.Info($"a IA chamou minerar({a.Alvo}) para um pedido de recurso; uso obter (procura em volta).");
                            return ObtainAsync(ctx, a.Alvo, a.Quantidade, ct, order);
                        }

                        return MineAsync(ctx, a, ct);
                    }));
        }

        if (caps.Has(CapabilityNames.CompanionCraft))
        {
            tools.Add<CraftArgs>("fabricar", "Fabrica um item com o que você carrega (tocha, mesa, fornalha, baú, picareta, espada de ferro...).",
                (a, _) => Order($"fabricar {a.Item}", $"fabricar {a.Item}", ct => CraftAsync(ctx, a.Item, a.Quantidade, ct, order)))
                .Add<BlockArgs>("colocar", "Coloca à sua frente um bloco que você carrega (tocha, mesa, fornalha, baú, pedra...).",
                    (a, _) => Order($"colocar {a.Bloco}", $"colocar {a.Bloco}", ct => PartnerTasks.PlaceBlockFor(a.Bloco) is not null
                        ? StartTaskAsync(ctx, Partner.PlaceAction, ActionArgs.Of(("bloco", a.Bloco)), ct)
                        : Task.FromResult($"erro: não sei colocar \"{a.Bloco}\" (ex.: tocha, mesa, fornalha, baú, pedra)")));
        }

        // lembrar, anotar e opiniao, na memória DESTE mundo (a das relações, dos lugares e de onde achou cada coisa).
        return tools.WithMemory(PartnerMemory.World(ctx)).Only(PartnerGame.CoreOnly ? GenericTools : MinecraftTools);
    }

    // Guarda uma encomenda da IA (a mesma, uma vez só). Quem cumpre é o CarryOutAsync, depois da resposta.
    private Task<string> Take(long cycle, string name, string what, bool isOrder, Func<CancellationToken, Task<string>> run)
    {
        // "ela me disse \"abre a porta\"", "você abriu o barril?": não é pedido; a IA ainda responde (nada foi encomendado).
        if (PartnerTruth.IsReported(_message) || (_message?.Contains('?') == true && !PartnerTruth.AsksForAction(_message, Partner.Name)))
        {
            return Task.FromResult("erro: isso não é um pedido; não faça nada, só responda à pessoa");
        }

        lock (_gate)
        {
            _actedCycle = Math.Max(_actedCycle, cycle);
            if (!_errands.Any(e => e.Cycle == cycle && e.Name == name))
            {
                _errands.Add(new Errand(cycle, name, what, isOrder, run));
            }
        }

        return Task.FromResult("ok: pedido aceito; o resultado ainda não saiu");
    }

    // Olhar a tela é resposta a uma pergunta, não uma ordem: não passa pela regra do Take e não larga a tarefa em andamento.
    private Task<string> Look(long cycle, string? question)
    {
        lock (_gate)
        {
            if (!_errands.Any(e => e.Cycle == cycle && e.Name == "olhar_tela"))
            {
                _errands.Add(new Errand(cycle, "olhar_tela", "olhar a sua tela", false, ct => PartnerEyes.LookAsync(Context, question, alone: false, ct)));
            }
        }

        return Task.FromResult("ok: olhando; o resultado ainda não saiu");
    }

    private int Taken(long cycle)
    {
        lock (_gate)
        {
            return _errands.Count(e => e.Cycle == cycle);
        }
    }

    // Só o chat que é conversa DIRIGIDA a ele (Compartilhado/PartnerHearing.cs): os comandos "!..." (também com o nome
    // na frente: "Nova, !seguir") têm handler próprio. Do dono: sozinho no mundo, sempre; com mais jogadores, quando o
    // chama, dá uma ordem reconhecida ou continua a conversa. Dos outros: só pelo nome próprio. Desligado, ele não ouve.
    protected override bool ShouldWake(ScriptContext ctx, GameEvent e)
    {
        // A voz (o microfone deste computador) é sempre do dono; o som do jogo não acorda ninguém.
        var spoken = e.Is(EventTypes.PlayerVoice);
        var message = Said(e);
        var fromOwner = spoken || e.SourceId == Partner.OwnerId;
        if (Partner.CompanionId is null || Partner.PoweredOff || PartnerControl.GameHolds || string.IsNullOrEmpty(message)
            || PartnerNames.WithoutAddress(message, Partner.Name, fromOwner).StartsWith('!'))
        {
            return false;
        }

        if (fromOwner && PartnerCall.IsForAnother(e))
        {
            return false; // "Kael, vem cá": é com o parceiro de outro jogador (Compartilhado/PartnerCall.cs)
        }

        if (fromOwner && PartnerHearing.FastOrder(ctx, e) is not null)
        {
            PartnerHearing.MarkConversation();
            return false; // ordem que se entende sem IA: já saiu como comando (OnChatCommand/OnPlayerVoice)
        }

        if (fromOwner && PartnerPlans.TryAnswer(ctx, message))
        {
            Partner.OwnerTalked();
            PartnerHearing.MarkConversation();
            return false; // "sim"/"não" à pergunta do nível 4: já foi para o plano (run.Answer), não vira conversa
        }

        var wake = PartnerHearing.Wakes(
            message,
            Partner.Name,
            fromOwner,
            // 0 = ainda não leu a lista: conta como sozinho. Falando, nem tudo é com ele (telefone, gente na sala): valem as
            // regras de "com mais gente", a não ser com a tecla de falar apertada (aí é com ele) ou na opção "voz" = sempre.
            !spoken ? Partner.PlayerCount : PartnerCall.Pressed(e) || PartnerSpoken.Always(ctx) ? 1 : Math.Max(2, Partner.PlayerCount),
            fromOwner && PartnerHearing.InConversation,
            PartnerMemory.PlaceNames(ctx),
            Partner.PlayerNames,
            ctx.Session.Capabilities.Has(CapabilityNames.CompanionDig));
        if (wake && fromOwner)
        {
            Partner.OwnerTalked(); // o dono está por perto conversando: a autonomia espera
            PartnerHearing.MarkConversation();
        }

        if (spoken && !wake)
        {
            ctx.Log.Info($"ouvi, mas não respondi: não me chamou de {Partner.Name}. Para falar sem dizer o nome, ligue \"Apertar para falar\" na tela Áudio; para eu responder a tudo, mude \"Quando você fala no microfone\" para sempre, nas Opções.");
        }

        if (wake)
        {
            lock (_gate)
            {
                _unanswered.Add((fromOwner ? Partner.OwnerId : e.SourceId, message, DateTimeOffset.UtcNow));
            }
        }

        return wake;
    }

    // As falas da pessoa ainda sem resposta, juntas (a de agora é a última).
    private string? Unanswered(string? askerId, string? message)
    {
        if (message is null)
        {
            return null;
        }

        lock (_gate)
        {
            _unanswered.RemoveAll(x => DateTimeOffset.UtcNow - x.At > UnansweredFor || x.AskerId != askerId);
            _answering = _unanswered.Count;
            var earlier = _unanswered.Select(x => x.Text).Where(t => t != message).Distinct().ToList();
            return earlier.Count == 0 ? message : string.Join(" ", earlier.Append(message));
        }
    }

    // ------------------------------------------------------------------ nível 4 (refletir) — Compartilhado/PartnerPlans.cs

    // Ligado pela opção "reflexao" (padrão sim), no modelo da opção "modelo"; as lições ficam na memória global
    // "Parceiro". Lido quando o cérebro começa (mudou a opção: o projeto recarrega). Antes disso, sem contexto: o padrão.
    protected override ReflectionOptions? Reflection
    {
        get
        {
            try
            {
                var ctx = Context;
                return PartnerPlans.Reflection(ctx, PartnerVoice.Profile(ctx));
            }
            catch (InvalidOperationException)
            {
                return new ReflectionOptions { Character = Partner.MemoryName };
            }
        }
    }

    // O estado agora: mochila e mãos, vida, a distância do dono, dia ou noite, a etapa e os arredores curtos.
    protected override string DescribeForReflection(ScriptContext ctx) => PartnerPlans.DescribeNow(ctx);

    // O nível 4 mudou o caminho (ajustar, replanejar, desistir): ele avisa no chat, sem repetir a mesma frase. As
    // perguntas saem pela ação "plano" (evento WaitingAnswer) e o "sim"/"não" do dono chega pelo ShouldWake.
    protected override Task OnReflectionSaidAsync(ReflectionSpeech speech, ScriptContext ctx, CancellationToken ct)
    {
        PartnerHearing.MarkConversation(); // ele falou com o dono: a resposta ("por quê?") ainda é com ele
        return PartnerPlans.SayReflectionAsync(ctx, speech.RunId, speech.Text, ct);
    }

    // Sem parceiro (ou desligado), nada; e nunca pelo ritmo (EveryMs = 0 já desliga — isto garante).
    protected override bool ShouldThink(ScriptContext ctx, BrainCycle cycle) =>
        Partner.CompanionId is not null && !Partner.PoweredOff && cycle.Trigger.Kind != BrainTriggerKinds.Timer;

    protected override void Perceive(Perception p, BrainCycle cycle)
    {
        if (cycle.Trigger.Kind == BrainTriggerKinds.Start)
        {
            p.Skip(); // o "oi" do começo é do Principal (o cumprimento do reencontro)
            return;
        }

        var ctx = p.Ctx;
        if (PartnerVoice.Profile(ctx) is { } profile)
        {
            p.Profile(profile); // a opção "modelo"
        }

        if (cycle.Trigger.Kind == BrainTriggerKinds.Manual && cycle.Trigger.Reason == PartnerChores.WakeReason)
        {
            PerceiveChores(p, cycle);
            return;
        }

        var (askerId, who, message) = Speaker(cycle);
        message = Unanswered(askerId, message);
        _askerId = askerId;
        _message = message;
        if (PartnerGame.IsCyberpunk)
        {
            CyberpunkMind.Hear(ctx, message);
        }

        _cycle = cycle.Number;
        lock (_gate)
        {
            _errands.Clear();
            _orderAtStart = Partner.OrderGeneration;
        }

        var world = PartnerMemory.World(ctx);
        var allWorlds = PartnerMemory.Global(ctx);

        // Cada nota entra no histórico da conversa a cada mensagem: curtas. A memória vem filtrada pela mensagem.
        p.Context(GameContext.Nearby, o =>
            {
                o.MaxEntities = 5;
                o.MaxTokens = 120;
                o.IncludeIds = false;
            })
            .Note($"Memória de {Partner.Name}", Clip(world.Describe(about: who, query: message, maxEpisodes: 4), 700))
            .Note("Memória de todos os mundos", Clip(allWorlds.Describe(about: who, query: message, maxEpisodes: 2), 300))
            .Note("Agora", Clip(PartnerVoice.Now(ctx), 600))
            .Conversation();
        if (PartnerObjects.LastSeen is { Length: > 0 } objects)
        {
            p.Note("Objetos por perto", objects);
        }

        if (SkyrimActs.LastOutcomes() is { Length: > 0 } outcomes)
        {
            p.Note("O que deu nos últimos pedidos", outcomes);
        }

        if (ctx.Voice.LastCut is { } cut && DateTimeOffset.UtcNow - cut.At < TimeSpan.FromMinutes(1))
        {
            p.Note("Você foi interrompido", $"você dizia \"{Clip(cut.Spoken, 160)}\" e faltou dizer \"{Clip(cut.Left, 240)}\". Se perguntarem \"o quê?\" ou o "
                + "que você ia dizer, retome daí com as suas palavras; se mudaram de assunto, esqueça.");
        }

        if (PartnerEyes.Allowed(ctx) && PartnerEyes.IsAsked(message))
        {
            p.Note("Tela", "a pessoa aponta para algo que vê: chame olhar_tela, não adivinhe.");
        }

        if (PartnerPlans.Lessons(ctx) is { } lessons)
        {
            p.Note("Lições (o que aprendi em tarefas passadas)", Clip(lessons, 300)); // do nível 4 (memória global, tipo "licao")
        }

        if (message is not null)
        {
            var how = cycle.Trigger.Event?.Is(EventTypes.PlayerVoice) == true
                ? "disse em voz alta (transcrição automática: pode ter palavras trocadas; se o pedido não fizer sentido, pergunte)"
                : "disse no chat";
            p.Prompt($"{who} {how}: \"{message}\".");
        }
        else
        {
            // Só acordado à mão (botão "acordar" do Studio, ctx.Brains.Wake): sem ritmo, ele nunca comenta sozinho.
            p.Prompt($"Se você lembrar de algo que vale comentar com {who} agora (um lugar, uma ameaça, um combinado), diga "
                     + $"numa frase; senão responda \"{Silence}\".");
        }

        StartThinking(ctx);
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max].TrimEnd() + "...";

    // "O que faço agora": as tarefas possíveis, a memória e a nota "Agora"; a IA escolhe uma (ou nenhuma).
    private void PerceiveChores(Perception p, BrainCycle cycle)
    {
        var ctx = p.Ctx;
        if (PartnerAutonomy.On(ctx))
        {
            PerceiveGoals(p, cycle);
            return;
        }

        var possible = PartnerChores.Possible(ctx);
        if (possible.Count == 0 || !PartnerOptions.Autonomy(ctx) || Partner.OnErrand(ctx))
        {
            p.Skip();
            return;
        }

        lock (_gate)
        {
            _autonomyCycle = cycle.Number;
        }

        _askerId = null;
        _message = null;
        _cycle = cycle.Number;
        var owner = Partner.OwnerName ?? "o dono";
        var idle = (int)Math.Max(1, (DateTimeOffset.UtcNow - Partner.LastOrderAt).TotalMinutes);
        p.Context(GameContext.Default | GameContext.Companions)
            .Note($"Memória de {Partner.Name} (este mundo)", PartnerMemory.World(ctx).Describe(about: owner, maxEpisodes: 3))
            .Note("Agora", PartnerVoice.Now(ctx))
            .Note("Tarefas possíveis agora", PartnerChores.Describe(possible))
            .Prompt($"Faz {idle} min que {owner} não te pede nada. Se uma das tarefas possíveis for útil agora, chame "
                    + $"fazer_tarefa com UMA delas e um aviso curto para {owner} (ex.: \"Vou juntar um pouco de madeira aqui perto.\"). "
                    + $"Se nenhuma for útil, não chame nada. Depois responda apenas \"{Silence}\".");
        StartThinking(ctx);
    }

    // Modo autônomo: ele já está fazendo algo (Compartilhado/PartnerAutonomy.cs); a IA analisa e pode mudar o rumo.
    private void PerceiveGoals(Perception p, BrainCycle cycle)
    {
        var ctx = p.Ctx;
        var options = PartnerAutonomy.DescribeOptions();
        if (options.Length == 0)
        {
            p.Skip();
            return;
        }

        lock (_gate)
        {
            _autonomyCycle = cycle.Number;
        }

        _askerId = null;
        _message = null;
        _cycle = cycle.Number;
        var owner = Partner.OwnerName ?? "o dono";
        p.Context(GameContext.Default | GameContext.Companions)
            .Note($"Memória de {Partner.Name} (este mundo)", Clip(PartnerMemory.World(ctx).Describe(about: owner, maxEpisodes: 6), 700))
            .Note("Agora", Clip(PartnerVoice.Now(ctx), 600))
            .Note("O que dá para fazer agora", options)
            .Prompt($"Você está livre e joga junto com {owner}. Analise a situação: o que você carrega (Equipamento), a hora, o que {owner} "
                    + "precisa e o que ajudaria mais agora. A lista de opções é só uma ideia geral, da mais à menos indicada pelas regras; "
                    + "você pode discordar. Se outra opção da lista for melhor que a primeira, chame fazer_tarefa com a chave dela. Se o melhor "
                    + "for algo fora da lista (usar um material que você ganhou, algo que faltou ou não deu certo), chame novo_objetivo em "
                    + "poucas palavras, só com o que dá para juntar, fabricar ou construir. Se o que você já faz é o melhor, não chame nada. "
                    + $"Depois responda apenas \"{Silence}\".");
    }

    protected override async Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        var (plain, mood) = PartnerMood.Read(decision); // "[alegre] ..." é só para a voz
        var line = PartnerVoice.Clean(plain, Silence); // "-", "...", "*", só emoji: silêncio
        PartnerSpeech.OnlySpeech(plain, Partner.Name, out var leaked);
        if (leaked)
        {
            // A resposta inteira ficou na conversa do motor e ele a imitaria na próxima: recomeça (a memória dele continua).
            ctx.Log.Info($"a IA escreveu o próprio raciocínio junto com a fala; ficou só: \"{line}\". A conversa com o modelo recomeça.");
            await ctx.Ai().Conversation(cycle.BrainName).ResetAsync(ct);
        }

        var (askerId, who, _) = Speaker(cycle);
        string? message;
        lock (_gate)
        {
            message = _message;
            _unanswered.RemoveRange(0, Math.Min(_answering, _unanswered.Count)); // a resposta saiu; o que chegou depois espera a próxima
            _answering = 0;
        }

        bool canned;
        bool autonomy;
        lock (_gate)
        {
            canned = _cannedCycle == cycle.Number; // a IA não respondeu: "line" é uma frase pronta do Fallback
            autonomy = _autonomyCycle == cycle.Number;
        }

        if (Partner.CompanionId is { } lookId)
        {
            await PartnerLook.DoneThinkingAsync(ctx, lookId, aiAnswered: !canned, ct);
        }

        if (autonomy)
        {
            // Por conta própria ele não conversa: a tarefa já avisou. Sem a IA, a escolha padrão.
            if (ActedIn(cycle) || PartnerAutonomy.On(ctx))
            {
                return; // no modo autônomo ele já está agindo: a IA só opina
            }

            if (canned && PartnerChores.PickDefault(ctx) is { } chore)
            {
                ctx.Log.Info($"a IA não respondeu; tarefa útil padrão: {chore.Key}.");
                ctx.Actions.Run(Partner.ChoreAction, ActionArgs.Of(("tarefa", chore.Key)));
            }
            else
            {
                ctx.Log.Info("autonomia: nada útil para fazer agora; fico seguindo o dono.");
            }

            return;
        }

        List<Errand> errands;
        long orderAtStart;
        lock (_gate)
        {
            errands = _errands.Where(x => x.Cycle == cycle.Number).ToList();
            _errands.Clear();
            orderAtStart = _orderAtStart;
        }

        if (Partner.CompanionId is not { } id || !ctx.Session.Capabilities.Has(CapabilityNames.CompanionControl))
        {
            return;
        }

        var fromOwner = askerId is not null && askerId == Partner.OwnerId;
        if (errands.Count > 0)
        {
            if (orderAtStart != Partner.OrderGeneration)
            {
                ctx.Log.Info($"o dono já mandou outra coisa: larguei {string.Join(", ", errands.Select(x => x.Name))}.");
                return;
            }

            // Em segundo plano: a ação pode demorar, e o cérebro fica livre para ouvir ("para!", outra pergunta).
            ctx.Fire(() => CarryOutAsync(ctx, id, errands, who, message, fromOwner, ctx.CancellationToken), "cumprir o pedido");
            return;
        }

        if (fromOwner && orderAtStart == Partner.OrderGeneration && cycle.Trigger.Event is { } e && MissedOrder(ctx, message) is { } missed)
        {
            // Uma ordem que o reconhecedor entende e a IA não chamou (ou não respondeu): o mesmo comando "!" do chat a cumpre
            // e fala o resultado.
            ctx.Log.Info($"{(canned ? "a IA não respondeu" : "a IA não chamou a ferramenta")}; executei a ordem reconhecida: {missed}.");
            await new OnChatCommand().HandleAsync(ctx, PartnerSpoken.AsChat(e, missed));
            return;
        }

        if (message is not null && !canned)
        {
            var said = line;
            line = line == Silence
                ? PartnerTruth.AsksForAction(message, Partner.Name) ? PartnerTruth.CannotLine : message.Contains('?') ? "Não sei dizer." : line
                : PartnerTruth.Guard(line, message, Partner.Name, PartnerMemory.Deeds(ctx));
            if (said != line)
            {
                mood = null; // a emoção era da frase que saiu
                ctx.Log.Info($"a fala da IA não se sustenta (\"{PartnerVoice.Short(said)}\"): nada foi feito.");
            }
        }

        if (line != Silence)
        {
            await SpeakAsync(ctx, id, line, who, message, fromOwner, ct, mood);
        }
    }

    // Cumpre as encomendas da IA, uma depois da outra, e fala o que ACONTECEU. Antes do fim, no máximo "Vou tentar ...".
    private static async Task CarryOutAsync(
        ScriptContext ctx, string id, IReadOnlyList<Errand> errands, string who, string? message, bool fromOwner, CancellationToken ct)
    {
        if (fromOwner && errands.Any(x => x.IsOrder))
        {
            Partner.OwnerOrdered(ctx); // a tarefa útil escolhida sozinho cede a vez
        }

        var generation = Partner.OrderGeneration;
        var lines = new List<string>();
        foreach (var errand in errands)
        {
            string result;
            try
            {
                var running = errand.Run(ct);
                if (lines.Count == 0 && await Task.WhenAny(running, Task.Delay(SkyrimActs.NoticeAfter, ct)) != running && !ct.IsCancellationRequested)
                {
                    await PartnerTalk.SayAsync(ctx, id, $"Vou tentar {errand.What}.", ct);
                }

                result = await running;
            }
            catch (ModBridgeUnavailableException ex)
            {
                PartnerControl.Release(null); // o jogo pegou o corpo no meio: espera ele soltar
                ctx.Log.Info($"{errand.Name}: o jogo está com {Partner.Name} ({ex.Message}).");
                return;
            }
            catch (ModBridgeException ex)
            {
                ctx.Log.Warn($"{errand.Name}: o jogo recusou — {ex.Message}");
                result = $"erro: Não deu para {errand.What}.";
            }

            var ok = result.StartsWith("ok", StringComparison.Ordinal);
            ctx.Log.Info($"{errand.Name} → {result}");
            if (!ok && generation != Partner.OrderGeneration)
            {
                return; // outra ordem do dono tomou o lugar desta: quem fala agora é ela
            }

            if ((ok ? Sentence(result) : Failure(result)) is { Length: > 0 } line)
            {
                SkyrimActs.NoteOutcome(ctx, errand.What, ok, line);
                lines.Add(line);
            }
        }

        if (lines.Count > 0)
        {
            await SpeakAsync(ctx, id, string.Join(' ', lines), who, message, fromOwner, ct);
        }
    }

    // Fala, guarda a conversa como lembrança (o que a pessoa disse e o que ele respondeu) e mantém a janela da conversa.
    private static async Task SpeakAsync(
        ScriptContext ctx, string id, string line, string who, string? message, bool fromOwner, CancellationToken ct, PartnerMood? mood = null)
    {
        if (PartnerGame.IsCyberpunk)
        {
            line = CyberpunkMind.Guard(ctx, line); // antes de virar lembrança
        }

        if (message is not null)
        {
            PartnerMemory.Note(ctx, $"{who} disse \"{PartnerVoice.Short(message)}\"; respondi \"{PartnerVoice.Short(line)}\".", "conversa", 0.4, who);
        }

        await PartnerTalk.SayAsync(ctx, id, line, ct, mood);
        ctx.Log.Info($"{Partner.Name}: {line}");
        if (fromOwner)
        {
            PartnerHearing.MarkConversation(); // respondeu ao dono: o próximo chat dele (sem o nome) ainda é com ele
        }
    }

    // "Você pode fechar a porta?": com a cortesia fora, é uma ordem que o reconhecedor entende? Pergunta de verdade, não.
    private static string? MissedOrder(ScriptContext ctx, string? message)
    {
        var text = (message ?? string.Empty).Trim();
        var bare = System.Text.RegularExpressions.Regex.Replace(
            text,
            $@"^(?:{System.Text.RegularExpressions.Regex.Escape(Partner.Name)}\s*,?\s*)?(?:(?:você|voce|vc|tu)\s+)?(?:pode|poderia|consegue|dá pra|da pra|dá para|da para)\s+",
            string.Empty,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (bare.Length == text.Length && text.Contains('?'))
        {
            return null;
        }

        bare = bare.TrimEnd('?', '!', '.', ' ');
        if (PartnerTruth.IsReported(text))
        {
            return null;
        }

        // A IA já não agiu: aqui a frase pode ter mais do que a ordem ("fica de guarda aqui enquanto eu vou ali").
        var plain = PartnerGear.Plain(bare);
        if (System.Text.RegularExpressions.Regex.IsMatch(plain, @"^(?:fica|fique|ficar|espera|espere|esperar|aguarda|aguarde)\b.*\b(?:aqui|ai|ali|la|parad[oa]|quiet[oa]|por mim)\b"))
        {
            return "!ficar";
        }

        if (System.Text.RegularExpressions.Regex.IsMatch(plain, @"^(?:vem|venha|vir|me (?:segue|siga|seguir|acompanha|acompanhe|acompanhar))\b"))
        {
            return "!seguir";
        }

        // "preciso de carvão" é um pedido de recurso.
        if (System.Text.RegularExpressions.Regex.Match(bare, @"^(?:(?:eu|a gente)\s+)?(?:preciso|precisamos|precisa|quero|queria)\s+(?:de\s+)?(?<que>.+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } need)
        {
            bare = "pega " + need.Groups["que"].Value;
        }

        return PartnerSpoken.Order(bare, Partner.Name, PartnerGame.IsSkyrim, PartnerGame.IsSkyrim ? SkyrimActs.Avatars(ctx) : [])
               ?? (PartnerGame.IsMinecraft
                   ? PartnerHearing.IntentCommand(bare, Partner.Name, PartnerMemory.PlaceNames(ctx), Partner.PlayerNames, ctx.Session.Capabilities.Has(CapabilityNames.CompanionDig))
                   : null);
    }

    // Sem IA (motor fechado, erro, tempo esgotado): só responde a quem falou com ele — nunca sozinho. As frases vão em
    // rodízio. Na autonomia, devolve o silêncio (o ActAsync roda a escolha padrão).
    protected override string? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error)
    {
        bool autonomy;
        lock (_gate)
        {
            autonomy = _autonomyCycle == cycle.Number;
            if (autonomy)
            {
                _cannedCycle = cycle.Number;
            }
        }

        if (autonomy)
        {
            return Silence;
        }

        var (_, who, message) = Speaker(cycle);
        if (message is null)
        {
            return null;
        }

        lock (_gate)
        {
            _cannedCycle = cycle.Number; // o ActAsync cumpre a ordem no lugar da frase pronta, se ela for uma do dono
        }

        var n = ctx.State.Increment("frasesProntas");
        var lines = PartnerGame.IsCyberpunk ? CannedAloud : Canned;
        return string.Format(lines[(int)((n - 1) % lines.Length)], who);
    }

    // A viseira "pensando" e a antena piscando enquanto a IA responde (sem esperar o jogo).
    private static void StartThinking(ScriptContext ctx)
    {
        if (Partner.CompanionId is { } id)
        {
            ctx.Fire(() => PartnerLook.ThinkingAsync(ctx, id, ctx.CancellationToken), "cara de pensando");
        }
    }

    // ------------------------------------------------------------------ o que rodou no ciclo e como falar disso

    // Uma ferramenta de AÇÃO começou a rodar no ciclo "cycle". Marca ANTES de rodar: uma entrega que ainda espera o jogo
    // já conta — a ordem não é cumprida duas vezes. Pedida pelo dono, é uma ORDEM: a tarefa útil cede a vez.
    private void Acted(ScriptContext ctx, long cycle, bool ownerOrder)
    {
        lock (_gate)
        {
            _actedCycle = Math.Max(_actedCycle, cycle);
        }

        if (ownerOrder)
        {
            Partner.OwnerOrdered(ctx);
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

    // "ok: entreguei pão x1 a Pedro" → "Entreguei pão x1 a Pedro."
    private static string Sentence(string result)
    {
        var text = result.StartsWith("ok:", StringComparison.Ordinal) ? result["ok:".Length..].Trim() : result.Trim();
        if (text.Length == 0)
        {
            return string.Empty; // a própria tarefa fala (começo, andamento e fim)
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
        Partner.CancelTasks(ctx); // trocar de modo larga a tarefa em andamento (como no clique e no "!seguir")
        if (state != PartnerState.Collect)
        {
            ctx.Actions.Cancel(Partner.CollectAction);
        }

        ctx.Log.Info($"a IA escolheu o modo: {Partner.Describe(state)}.");
        return $"ok: {PartnerTalk.ModeLine(state)}";
    }

    private static bool IsFollow(string? mode) => PartnerGear.Plain(mode) is "seguir" or "segue" or "follow";

    // "Vem aqui": o modo seguir e, já, a ação "vir-ate-mim" (o caminho do host: cava e faz ponte se precisar). Sem o
    // protocolo 1.8, a própria ação cai no follow do jogo.
    private static string ComeHere(ScriptContext ctx, string? who)
    {
        if (Partner.PoweredOff)
        {
            return "erro: estou desligado (um minério me religa)";
        }

        Partner.ChosenMode = PartnerState.Follow;
        Partner.CancelTasks(ctx); // vir até o dono larga a tarefa em andamento (como trocar de modo)
        ctx.Actions.Run(Partner.ComeAction, ActionArgs.Of(("alvo", who ?? string.Empty), ("avisar", true)));
        ctx.Log.Info("a IA chamou: indo até o dono pelo caminho do host.");
        return "ok:";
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

        Partner.CancelTasks(ctx); // ir até um lugar é trocar de modo: larga a tarefa em andamento
        ctx.Actions.Run(Partner.GoToAction, ActionArgs.Of(("lugar", name)));
        return "ok:"; // "Indo para...", a chegada ou o "não achei o caminho", quem fala é a ação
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
        ctx.Log.Info($"lugar \"{name}\" marcado em {saved}.");
        return $"ok: Marquei \"{name}\" aqui.";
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
            return "ok:"; // ainda a caminho: a própria entrega fala o fim
        }

        return Partner.TakeReport(request) ?? "erro: a entrega não começou";
    }

    private static Task<string> MineAsync(ScriptContext ctx, MineArgs a, CancellationToken ct)
    {
        if (PartnerGear.MineTargetFor(a.Alvo) is not { } target)
        {
            return Task.FromResult($"erro: não sei minerar \"{a.Alvo}\" (use {PartnerGear.MineAliases})");
        }

        var count = Math.Clamp(a.Quantidade ?? 1, 1, 64);
        var args = ActionArgs.Of(("alvo", a.Alvo), ("quantidade", count), ("raio", Math.Clamp(a.Raio ?? 0, 0, 64)));
        return StartTaskAsync(ctx, Partner.MineAction, args, ct);
    }

    // O plano parte do que ele carrega AGORA: relê a mochila antes de pensar.
    private static Task RefreshGearAsync(ScriptContext ctx, CancellationToken ct) =>
        Partner.CompanionId is { } id && PartnerGame.IsMinecraft ? PartnerGear.RefreshAsync(ctx, id, ct) : Task.CompletedTask;

    // Falta ferramenta ou material no caminho: um PLANO passo a passo, de trás para frente (PartnerPlans.Think; uma receita
    // sua em Planos/ manda). Já dá para ir direto: a tarefa "obter".
    private static async Task<string> ObtainAsync(ScriptContext ctx, string? target, int? count, CancellationToken ct, PlanOrder? order = null)
    {
        if (PartnerTasks.ObtainTargetFor(target) is not { } wanted)
        {
            return $"erro: não sei obter \"{target}\" (use {PartnerTasks.ObtainAliases})";
        }

        await RefreshGearAsync(ctx, ct);
        var (action, args) = PartnerPlans.ForObtain(ctx, wanted.Target, Math.Clamp(count ?? 1, 1, 64), order ?? new PlanOrder(null, null));
        return await StartTaskAsync(ctx, action, args, ct);
    }

    private static Task<string> ExploreAsync(ScriptContext ctx, ExploreArgs a, CancellationToken ct)
    {
        if (PartnerTasks.ExploreTargetFor(a.Alvo) is not { } wanted)
        {
            return Task.FromResult($"erro: não sei procurar \"{a.Alvo}\" (use caverna, ravina, montanha ou {PartnerTasks.ObtainAliases})");
        }

        var args = ActionArgs.Of(("alvo", a.Alvo), ("raio", Math.Clamp(a.Distancia ?? 0, 0, 64)));
        return StartTaskAsync(ctx, Partner.ExploreAction, args, ct);
    }

    // Com o material na mochila, a tarefa "fabricar"; faltando, o plano que busca o que falta (PartnerPlans.ForCraft).
    private static async Task<string> CraftAsync(ScriptContext ctx, string? item, int? count, CancellationToken ct, PlanOrder? order = null)
    {
        if (PartnerTasks.CraftItemFor(item, Partner.Gear) is not { } craft)
        {
            return $"erro: não sei fabricar \"{item}\" (ex.: tocha, mesa, fornalha, baú, picareta de pedra)";
        }

        await RefreshGearAsync(ctx, ct);
        var (action, args) = PartnerPlans.ForCraft(ctx, craft.Id, Math.Clamp(count ?? 1, 1, 64), order);
        return await StartTaskAsync(ctx, action, args, ct);
    }

    // Começa uma tarefa (ação do projeto) sem esperar o fim: uma de cada vez (a tarefa útil que a ordem cancelou ainda
    // pode estar soltando o corpo: espera um pouco). "ok:" sem frase: a própria tarefa anuncia, narra e diz o resultado.
    private static async Task<string> StartTaskAsync(ScriptContext ctx, string action, ActionArgs args, CancellationToken ct)
    {
        if (Partner.PoweredOff)
        {
            return "erro: estou desligado (um minério me religa)";
        }

        PartnerPlans.DropQuestion(); // só esperava o "sim" de um plano: a ordem nova vale
        var deadline = DateTimeOffset.UtcNow + BusyWait;
        while (Partner.OnErrand(ctx) && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(200, ct);
        }

        if (Partner.OnErrand(ctx))
        {
            return $"erro: já estou ocupado ({Partner.CurrentTask.Task ?? "com outra tarefa"}); peça para eu parar antes";
        }

        ctx.Actions.Run(action, args.With("avisar", true));
        return "ok:";
    }

    // fazer_plano: a receita pelos apelidos ("ferro", "tochas", "abrigo pra noite"); sem receita, a IA compõe os passos
    // com as habilidades (Compartilhado/PartnerPlanner.cs) em segundo plano — a conversa não espera: quando o plano
    // começar, a ação "plano" fala os passos.
    private static async Task<string> MakePlanAsync(ScriptContext ctx, PlanArgs a, PlanOrder order, CancellationToken ct)
    {
        var goal = (a.Objetivo ?? string.Empty).Trim();
        if (goal.Length == 0)
        {
            return "erro: diga o objetivo do plano (ex.: ferro, tochas, abrigo para a noite)";
        }

        if (PartnerPlans.RecipeFor(ctx, goal, a.Quantidade) is { } found)
        {
            return await StartTaskAsync(ctx, PartnerPlans.PlanAction, PartnerPlans.RecipeAction(found.Recipe, found.Count, order), ct);
        }

        if (Partner.PoweredOff)
        {
            return "erro: estou desligado (um minério me religa)";
        }

        // "ferro", "uma picareta de ferro": coisa que ele sabe planejar sem a IA.
        await RefreshGearAsync(ctx, ct);
        if (PartnerGame.IsMinecraft && PartnerPlans.ForGoal(ctx, goal, a.Quantidade, order) is { } thought)
        {
            return await StartTaskAsync(ctx, thought.Action, thought.Args, ct);
        }

        ctx.Fire(() => ComposeAndStartAsync(ctx, goal, a.Quantidade, order), "montar um plano com a IA");
        return $"ok: Vou tentar montar um plano para {goal}.";
    }

    // O plano composto pela IA: começa pela mesma porta das outras tarefas (uma de cada vez), anunciando os passos.
    private static async Task ComposeAndStartAsync(ScriptContext ctx, string goal, int? count, PlanOrder order)
    {
        var ct = ctx.CancellationToken;
        var (plan, error) = await PartnerPlanner.ComposeAsync(ctx, goal, count, order, ct);
        if (Partner.CompanionId is not { } id)
        {
            return;
        }

        if (plan is null)
        {
            ctx.Log.Info($"plano para \"{goal}\": {error}.");
            await PartnerTalk.SayAsync(ctx, id, $"Não consegui montar um plano para {goal}. Me pede por partes?", ct);
            return;
        }

        var started = await StartTaskAsync(ctx, PartnerPlans.PlanAction, PartnerPlans.PlanActionArgs(plan, order), ct);
        if (!started.StartsWith("ok", StringComparison.Ordinal))
        {
            await PartnerTalk.SayAsync(ctx, id, Failure(started), ct);
        }
    }

    // parar_tarefa: larga a tarefa (ou o plano) em andamento — o jogo para também — e volta a seguir.
    private static string StopTasks(ScriptContext ctx, string? why)
    {
        PlanRun? plan = null;
        try
        {
            plan = ctx.Plans.Active(PartnerPlans.Agent);
        }
        catch (InvalidOperationException)
        {
        }

        var busy = Partner.OnErrand(ctx) || plan is not null;
        plan?.Cancel(string.IsNullOrWhiteSpace(why) ? "o dono pediu para cancelar" : why.Trim());
        Partner.CancelTasks(ctx);
        Partner.RequestFollow();
        ctx.Log.Info(busy ? "pediram para parar: tarefa cancelada." : "pediram para parar (não havia tarefa).");
        return busy ? "ok: Parei." : "ok: Não estou fazendo nada agora.";
    }

    // fazer_tarefa (autonomia): só uma das possíveis agora, e só sem outra tarefa rodando.
    private static string StartChore(ScriptContext ctx, ChoreArgs a)
    {
        var possible = PartnerChores.Possible(ctx);
        if (PartnerChores.Find(a.Tarefa) is not { } chore || !possible.Contains(chore))
        {
            return $"erro: \"{a.Tarefa}\" não dá agora (possíveis: {string.Join(", ", possible.Select(c => c.Key))})";
        }

        if (Partner.OnErrand(ctx))
        {
            return "erro: já estou fazendo uma tarefa";
        }

        ctx.Actions.Run(Partner.ChoreAction, ActionArgs.Of(("tarefa", chore.Key), ("aviso", a.Aviso ?? string.Empty)));
        return $"ok: vou {chore.Description}; o aviso sai antes de começar — agora responda apenas \"{Silence}\"";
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
            ? $"ok: {Partner.Name}? Gostei! Agora eu sou {Partner.Name}."
            : $"erro: {line}";
    }

    // mudar_cor: a mesma rotina do "!cor" (PartnerColors.RequestAsync) — troca a cor do corpo no jogo (só se for outra) e
    // a guarda no fato global "cor" (vale em todos os mundos), com a lembrança de quem pediu. Só o dono pede; com a opção
    // "cor" escolhida no Studio, não troca (o painel manda). Também é o caminho das ordens reconhecidas ("fica verde").
    private static async Task<string> ChangeColorAsync(ScriptContext ctx, string id, string? color, string? askerId, CancellationToken ct)
    {
        if (askerId is not null && Partner.OwnerId is { } ownerId && askerId != ownerId)
        {
            return "erro: só o seu dono pode trocar a sua cor";
        }

        var (ok, chosen, line) = await PartnerColors.RequestAsync(ctx, id, color, Partner.OwnerName, ct);
        return ok
            ? chosen == CompanionSkins.Default ? "ok: Pronto, voltei à minha cor original!" : $"ok: Pronto, agora estou {PartnerColors.Look(chosen)}!"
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
        if (e?.Is(EventTypes.PlayerVoice) == true)
        {
            return (Partner.OwnerId, owner, Said(e));
        }

        if (e is null || !e.Is(EventTypes.PlayerChat))
        {
            return (Partner.OwnerId, owner, null);
        }

        var who = e.SourceId == Partner.OwnerId ? owner : Partner.NameOf(e.SourceId) ?? e.SourceId;
        return (e.SourceId, who, Said(e));
    }

    // O que foi dito: no chat ("message") ou no microfone ("text").
    private static string? Said(GameEvent e)
    {
        var said = e.GetString(e.Is(EventTypes.PlayerVoice) ? "text" : "message")?.Trim();
        return string.IsNullOrEmpty(said) ? null : said;
    }
}
