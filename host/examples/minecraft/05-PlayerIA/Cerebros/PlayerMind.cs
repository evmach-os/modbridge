// PlayerMind — o cérebro de IA do Player IA: o nível 3 (DELIBERAR) e o nível 4 (REFLETIR).
//
// Ninguém conversa com ele (o jogador é ele mesmo; o controle humano é só o Studio): ele não acorda com o chat nem com o
// ritmo (EveryMs = 0). Quem o acorda é o sistema de utilidade (Compartilhado/PlayerGoals.cs), com um motivo:
// - "desempate": duas necessidades quase empatadas (ex.: ferramentas 4,2 × abrigo 4,0) → a única ferramenta é
//   escolher(necessidade, motivo). Enquanto a IA pensa, ele já está fazendo a primeira (provisória): se ela escolher
//   outra, a utilidade troca na hora; se escolher a mesma (ou não responder), segue;
// - "objetivo":  o objetivo LIVRE ("fazer uma armadura de ferro") → usar_receita(receita, quantidade) se uma receita de
//   Planos/ serve, senão compor_plano(objetivo, passos) com as habilidades ("obter(alvo: ferro, quantidade: 24);
//   fundir(item: ferro, quantidade: 24); fabricar(item: peitoral de ferro)..."). O plano fica guardado até o texto mudar;
// - "compor":    pedir um plano novo para algo sem receita (mesmas ferramentas).
// As ferramentas NÃO mexem no jogo: só deixam a decisão para o Principal aplicar no próximo tique (PlayerGoals.Post) —
// quem começa e troca planos é sempre a utilidade (a escolha da IA não espera a histerese). Ele nunca fica parado
// esperando a IA: pensa enquanto age. A fala final (uma frase) vai para a narração.
// Sem o motor (fechado, carregando, erro): o Fallback avisa a utilidade, que decide sozinha por 2 min.
//
// NÍVEL 4 (opção "reflexao"): Reflection liga o refletir do ModBridge para os planos do agente "jogador": 5 s depois de
// um plano do OBJETIVO começar ("começou de verdade?"), quando um passo para (~15 s sem andamento) ou falha, a cada 90 s
// num plano longo (a escada até o diamante) e depois de cada luta. Ele decide seguir, reforçar, ajustar, replanejar,
// desistir ou perguntar — sem parar o plano: o passo continua (o que falhou é tentado de novo) enquanto a IA pensa, e o
// ModBridge troca sozinho quando a decisão muda algo (ReflectionOptions.ThinkWhileActing, o padrão; decisão velha é
// descartada). Grava LIÇÕES na memória global do "Jogador" (que voltam no pedido dos níveis 3 e 4). As falas
// (OnReflectionSaidAsync) vão para a narração — no chat só com "narrar" ligado. Perguntas ("posso trocar o objetivo?") não
// têm dono para responder: a utilidade responde sozinha (PlayerGoals.AnswerQuestions — sim se mantém o objetivo).

[Brain(BrainName, EveryMs = 0,
    Description = "O cérebro do Player IA: desempata o que fazer, transforma o objetivo livre em plano (receita ou plano composto com as habilidades) e reflete se os planos estão dando certo (nível 4).")]
public sealed class PlayerMind : Brain
{
    public const string BrainName = "jogador";

    private const string Silence = "-";

    private readonly object _gate = new();
    private string _reason = PlayerGoals.AskObjective;
    private long _cycle;
    private long _decidedCycle;

    /// <summary>Argumentos de escolher.</summary>
    /// <param name="Necessidade">seguranca, fome, ferramentas, recursos, abrigo ou exploracao.</param>
    /// <param name="Motivo">Por quê, em poucas palavras.</param>
    public sealed record ChooseArgs(string Necessidade, string? Motivo);

    /// <summary>Argumentos de usar_receita.</summary>
    /// <param name="Receita">O nome de uma receita da lista (ex.: picareta_ferro, obter_ferro, chegar_ao_diamante).</param>
    /// <param name="Quantidade">Quantos (quando a receita usa; vazio = o padrão).</param>
    /// <param name="Motivo">Por quê, em poucas palavras.</param>
    public sealed record RecipeArgs(string Receita, int? Quantidade, string? Motivo);

    /// <summary>Argumentos de compor_plano.</summary>
    /// <param name="Objetivo">O objetivo do plano, curto (ex.: "Fazer uma armadura de ferro").</param>
    /// <param name="Passos">Os passos, separados por ";": habilidade(arg: valor, arg: valor); habilidade(...).</param>
    /// <param name="Motivo">Por quê, em poucas palavras.</param>
    public sealed record ComposeArgs(string Objetivo, string Passos, string? Motivo);

    protected override string SystemPrompt =>
        "Você é o PRÓPRIO JOGADOR no Minecraft — não um ajudante: joga sozinho, sem receber ordens, atrás de um objetivo. "
        + "Pense como um jogador experiente e cuidadoso. Você não mexe no corpo: escolhe O QUE fazer chamando UMA ferramenta "
        + "(escolher, usar_receita ou compor_plano); o piloto automático executa os passos e os reflexos cuidam das lutas. "
        + "Regras que valem aqui: picareta de madeira minera pedra e carvão; a de pedra minera ferro, cobre e lápis; a de ferro "
        + "minera ouro, diamante, redstone e esmeralda. Ferro bruto vira lingote na fornalha, com combustível (carvão ou madeira). "
        + "Diamante fica no fundo (y perto de -54 a -59; abaixo de y 0 é ardósia, mais lenta) e se chega cavando escada. À noite "
        + "saem monstros: abrigo ou cuidado. Fome baixa: comer (ou caçar). Ficar parado sem fazer nada é sempre pior que tentar "
        + "algo útil (explorar, ir longe atrás do que falta); só a noite fechado no abrigo é uma espera aceitável. Recurso que "
        + "não existe por perto (deserto sem árvore): a habilidade obter sai em expedição e anda até achar. Use só as "
        + "receitas e as habilidades das listas; nos passos, os argumentos são em português (alvo, quantidade, item, bloco, onde, ate_y...). Depois da ferramenta, responda "
        + $"com UMA frase curta em primeira pessoa (vai para o chat), sem aspas nem emojis; se não houver nada a dizer, \"{Silence}\".";

    // ------------------------------------------------------------------ nível 4

    protected override ReflectionOptions? Reflection
    {
        get
        {
            try
            {
                return PlayerOptions.Reflect(Context)
                    ? new ReflectionOptions { Character = PlayerMemory.Name, LongTaskEvery = TimeSpan.FromSeconds(90), Profile = PlayerOptions.Profile(Context) }
                    : null;
            }
            catch (InvalidOperationException)
            {
                return new ReflectionOptions { Character = PlayerMemory.Name, LongTaskEvery = TimeSpan.FromSeconds(90) };
            }
        }
    }

    protected override string DescribeForReflection(ScriptContext ctx)
    {
        var weights = string.Join(", ", NeedKeys.All.Select(n => $"{NeedKeys.Label(n)} {PlayerOptions.Weight(ctx, n):0.#}"));
        var idle = PlayerIdle.Describe();
        return $"Estado: {Hero.Describe()}\n"
               + (idle.Length > 0 ? $"Atenção: {idle}\n" : string.Empty)
               + $"Objetivo (das opções do Studio; só o Studio muda): {PlayerOptions.DescribeObjective(ctx)}\n"
               + $"Pesos (0 a 10): {weights}\n"
               + $"Progresso: {PlayerMemory.Progress(ctx)}\n"
               + $"Necessidades agora:\n{PlayerGoals.DescribeScores()}";
    }

    protected override Task OnReflectionSaidAsync(ReflectionSpeech speech, ScriptContext ctx, CancellationToken ct)
    {
        // Só no chat com "narrar" ligado (PlayerVoice); sempre no log e na memória.
        PlayerVoice.Say(ctx, speech.Text, important: true);
        PlayerMemory.Note(ctx, $"Refleti ({speech.Verdict}, {speech.Trigger}): {speech.Reason}", "reflexao", 0.5);
        if (speech.IsQuestion)
        {
            ctx.Log.Info($"o nível 4 perguntou: \"{speech.Text}\" — a utilidade responde sozinha (sem dono para perguntar).");
        }

        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ nível 3

    // Só acordado pela utilidade (ou pelo botão "acordar" do Studio, que vale como "objetivo").
    protected override bool ShouldThink(ScriptContext ctx, BrainCycle cycle) =>
        Hero.PlayerId is not null && cycle.Trigger.Kind == BrainTriggerKinds.Manual;

    protected override void Perceive(Perception p, BrainCycle cycle)
    {
        var ctx = p.Ctx;
        var reason = cycle.Trigger.Reason ?? PlayerGoals.AskObjective;
        if (reason is not (PlayerGoals.AskTie or PlayerGoals.AskObjective or PlayerGoals.AskCompose))
        {
            p.Skip();
            return;
        }

        lock (_gate)
        {
            _reason = reason;
            _cycle = cycle.Number;
        }

        p.Profile(PlayerOptions.Profile(ctx));

        p.Context(GameContext.Default)
         .Note("Objetivo", PlayerOptions.DescribeObjective(ctx))
         .Note("Agora", Hero.Describe())
         .Note("Progresso", PlayerMemory.Progress(ctx))
         .Note("Necessidades (urgência × peso = pontos)", PlayerGoals.DescribeScores())
         .Note("Plano em andamento", PlayerGoals.DescribeCurrent())
         .Note("Receitas prontas", OrNone(PlayerPlans.DescribeRecipes(ctx)));
        var lessons = PlayerMemory.Lessons(ctx);
        if (lessons.Length > 0)
        {
            p.Note("Lições", lessons);
        }

        if (reason != PlayerGoals.AskTie)
        {
            p.Note("Habilidades (para compor planos)", OrNone(PlayerPlans.DescribeSkills(ctx)));
        }

        var text = PlayerOptions.ObjectiveText(ctx);
        p.Prompt(reason switch
        {
            PlayerGoals.AskTie =>
                $"Estas necessidades estão quase empatadas: {string.Join("; ", PlayerGoals.TieCandidates.Select(c => $"{c.Need} ({c.Score:0.0} pontos: {c.Why})"))}. "
                + "Escolha UMA com escolher(necessidade, motivo), pensando no objetivo e no risco de agora. Depois, uma frase curta sobre a escolha.",
            PlayerGoals.AskObjective when text.Length > 0 =>
                $"O objetivo em texto livre é: \"{text}\". Transforme em plano: se uma receita pronta serve, chame usar_receita(receita, "
                + "quantidade); senão chame compor_plano(objetivo, passos) só com as habilidades da lista, no formato "
                + "habilidade(arg: valor, arg: valor); habilidade(...). Depois, uma frase curta dizendo o que vai fazer.",
            _ =>
                "Olhe o objetivo, o progresso e as necessidades. Se um plano diferente ajudaria agora, chame usar_receita ou compor_plano; "
                + $"senão não chame nada e responda \"{Silence}\".",
        });
    }

    protected override GameToolset? Tools(ScriptContext ctx)
    {
        string reason;
        long cycle;
        lock (_gate)
        {
            reason = _reason;
            cycle = _cycle;
        }

        var tools = GameToolset.Empty(ctx.Session);
        if (reason == PlayerGoals.AskTie)
        {
            tools.Add<ChooseArgs>("escolher", "Escolhe a necessidade que vai ser atendida agora (uma das empatadas): seguranca, fome, "
                + "ferramentas, recursos, abrigo ou exploracao. motivo: por quê, curto.",
                (a, ct) => Task.FromResult(Choose(cycle, a)));
            return tools;
        }

        var forObjective = reason == PlayerGoals.AskObjective;
        tools.Add<RecipeArgs>("usar_receita", "Segue uma receita pronta da lista \"Receitas prontas\" (receita: o nome exato; quantidade: "
                + "quando a receita usa).",
                (a, ct) => Task.FromResult(UseRecipe(ctx, cycle, a, forObjective)))
            .Add<ComposeArgs>("compor_plano", "Compõe um plano novo com as habilidades. objetivo: curto; passos: separados por \";\", "
                + "no formato habilidade(arg: valor, arg: valor), ex.: obter(alvo: ferro, quantidade: 3); fundir(item: ferro, quantidade: 3); "
                + "fabricar(item: picareta de ferro). Só habilidades da lista; no máximo 12 passos.",
                (a, ct) => Task.FromResult(Compose(ctx, cycle, a, forObjective)));
        return tools.WithMemory(PlayerMemory.World(ctx));
    }

    protected override Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        bool decided;
        lock (_gate)
        {
            decided = _decidedCycle == cycle.Number;
        }

        if (!decided)
        {
            PlayerGoals.AiDidNotDecide();
            ctx.Log.Info("a IA não escolheu nada neste ciclo: sigo pela utilidade.");
            return Task.CompletedTask;
        }

        var line = PlayerVoice.Clean(decision);
        if (line.Length > 0)
        {
            PlayerVoice.Say(ctx, line);
        }

        return Task.CompletedTask;
    }

    // Sem a IA: a utilidade decide sozinha por um tempo (sem esperar desempate nem o objetivo livre).
    protected override string? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error)
    {
        PlayerGoals.AiUnavailable();
        ctx.Log.Info($"sem a IA agora ({error?.Message ?? "sem resposta"}): decido pela utilidade (e palavras-chave no objetivo livre).");
        return Silence;
    }

    // ------------------------------------------------------------------ ferramentas

    private string Choose(long cycle, ChooseArgs a)
    {
        var need = NeedKeys.Parse(a.Necessidade);
        var candidates = PlayerGoals.TieCandidates;
        if (need is null || (candidates.Count > 0 && candidates.All(c => c.Need != need)))
        {
            return $"erro: escolha uma destas: {string.Join(", ", candidates.Select(c => c.Need))}";
        }

        Decided(cycle);
        PlayerGoals.Post(new AiDecision(need, null, null, null, null, a.Motivo, ForObjective: false));
        return $"ok: vou cuidar de {NeedKeys.Label(need)}";
    }

    private string UseRecipe(ScriptContext ctx, long cycle, RecipeArgs a, bool forObjective)
    {
        var wanted = PlayerItems.Plain(a.Receita).Replace(' ', '_');
        var recipes = ctx.Plans.Recipes.Where(r => r.Error is null).Select(r => r.Name).ToList();
        var recipe = recipes.FirstOrDefault(r => string.Equals(r, wanted, StringComparison.OrdinalIgnoreCase));
        if (recipe is null)
        {
            return $"erro: receita desconhecida \"{a.Receita}\"; as que existem: {string.Join(", ", recipes)}";
        }

        Decided(cycle);
        var quantity = a.Quantidade is > 0 ? a.Quantidade : null;
        PlayerGoals.Post(new AiDecision(null, recipe, PlayerPlans.DefaultArgs(recipe, quantity), null, null, a.Motivo, forObjective));
        return $"ok: vou seguir a receita {recipe}";
    }

    private string Compose(ScriptContext ctx, long cycle, ComposeArgs a, bool forObjective)
    {
        var (plan, error) = PlayerPlans.Compose(ctx, a.Objetivo, a.Passos);
        if (plan is null)
        {
            return $"erro: {error}";
        }

        Decided(cycle);
        PlayerGoals.Post(new AiDecision(null, null, null, plan, a.Passos, a.Motivo, forObjective));
        return $"ok: plano \"{plan.Goal}\" com {plan.Steps.Count} passos";
    }

    private void Decided(long cycle)
    {
        lock (_gate)
        {
            _decidedCycle = Math.Max(_decidedCycle, cycle);
        }
    }

    private static string OrNone(string text) => string.IsNullOrWhiteSpace(text) ? "(nenhuma)" : text;
}
