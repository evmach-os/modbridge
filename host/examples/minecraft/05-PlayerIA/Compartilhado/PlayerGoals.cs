// PlayerGoals — o SISTEMA DE UTILIDADE: "o que fazer agora", sem esperar ordens.
//
// A cada ciclo (3 s) e no fim de cada plano, calcula a URGÊNCIA (0 a 1) de cada necessidade e multiplica pelo PESO dela
// (opções do Studio, 0 a 10) — os PONTOS. Quem tem mais pontos ganha e vira um PLANO (uma receita de Planos/ ou um plano
// da IA), que roda passo a passo (ctx.Plans, agente "jogador").
//
// | Necessidade  | Urgência sobe quando...                                   | Receita                               |
// |--------------|-----------------------------------------------------------|---------------------------------------|
// | segurança    | vida < 75% com monstros, < 50%, < 30%; 3+ monstros perto  | abrigo_noturno (noite/sem comida) ou comer |
// | fome         | fome ≤ 17, ≤ 14, ≤ 10, ≤ 6 (de 20)                         | comer (caça se não tiver comida)      |
// | ferramentas  | falta a picareta do próximo degrau do objetivo            | picareta_pedra / picareta_ferro       |
// | recursos     | o próprio OBJETIVO (diamante, estoque, abrigo, livre...)  | chegar_ao_diamante, estoque, a da IA  |
// | abrigo       | entardecer / noite sem abrigo (menos no subsolo)          | abrigo_noturno                        |
// | exploração   | objetivo "explorar"; ou não achou o que procurava         | explorar                              |
//
// - HISTERESE: com um plano rodando, só troca quando outra necessidade passa a pesar BEM mais (pontos > atual × 1,25 + 1)
//   e o plano atual já teve 15 s; segurança com 7+ pontos troca na hora. Assim ele não fica "indeciso" entre duas coisas
//   parecidas.
// - FALHAS: uma receita que falhou pesa menos por uns minutos (×0,35 nos primeiros 2 min; ×0,15 depois de 3 falhas em
//   10 min) — e "não achei" aumenta a vontade de explorar. É o replanejar mais simples; o nível 4 faz o resto.
// - TÉDIO: parado à toa (sem plano há 8 s, Compartilhado/PlayerIdle.cs), a exploração sobe (0,2 → 0,6 em 2 min) até
//   ganhar — com as falhas pesando menos, "não fazer nada" nunca vira a melhor escolha. O reflexo também é punido de
//   leve por ficar parado (impacto "parado"; a noite no abrigo pesa bem menos).
// - NÍVEL 3 (a IA, Cerebros/PlayerMind.cs) — ele PENSA ENQUANTO AGE, nunca fica parado esperando a IA: EMPATE (as duas
//   primeiras a menos de 12%) → começa já a primeira (provisória) e pergunta à IA qual; se ela escolher outra, troca na
//   hora (sem a histerese); se escolher a mesma, segue. Objetivo LIVRE → enquanto a IA não responde, vale a receita das
//   palavras-chave; a IA escolhe uma receita ou COMPÕE um plano com as habilidades (guardado no ctx.State: vale até o
//   texto mudar) e ele troca — salvo se for o mesmo que já está fazendo. Sem a IA: a primeira da lista e palavras-chave.
// - NÍVEL 4 (refletir) também não para o plano: um passo que falhou é tentado de novo enquanto a IA pensa (o ModBridge
//   troca sozinho se a decisão mudar algo). Ele pode perguntar "posso mudar o objetivo?" — não há dono para responder:
//   a resposta, no tique seguinte, é SIM quando a mudança mantém o objetivo das opções (o plano proposto ainda fala do
//   objetivo, ou o plano era só de manutenção) e NÃO quando mudaria (o objetivo só muda pelo Studio). Fica no log.
// - O REFLEXO de combate (nível 1) não passa por aqui: ele age por cima de qualquer plano (o passo espera e retoma).

public static class NeedKeys
{
    public const string Safety = "seguranca";
    public const string Hunger = "fome";
    public const string Tools = "ferramentas";
    public const string Resources = "recursos";
    public const string Shelter = "abrigo";
    public const string Explore = "exploracao";

    /// <summary>Um plano pedido pela IA fora das necessidades.</summary>
    public const string Ai = "ia";

    public static IReadOnlyList<string> All { get; } = [Safety, Hunger, Tools, Resources, Shelter, Explore];

    public static string Label(string need) => need switch
    {
        Safety => "segurança",
        Hunger => "fome",
        Tools => "ferramentas",
        Resources => "recursos (objetivo)",
        Shelter => "abrigo",
        Explore => "exploração",
        Ai => "plano da IA",
        _ => need,
    };

    /// <summary>"Segurança", "seguranca", "recursos (objetivo)" → a chave; nulo = não é uma necessidade.</summary>
    public static string? Parse(string? text)
    {
        var plain = PlayerItems.Plain(text);
        return All.FirstOrDefault(n => plain.StartsWith(n, StringComparison.Ordinal) || plain.StartsWith(PlayerItems.Plain(Label(n)), StringComparison.Ordinal))
               ?? (plain.StartsWith("explor", StringComparison.Ordinal) ? Explore : plain.StartsWith("ferrament", StringComparison.Ordinal) ? Tools : null);
    }
}

/// <summary>Uma necessidade avaliada: urgência × peso × penalidade de falhas = pontos.</summary>
public sealed record NeedScore(
    string Need,
    double Urgency,
    double Weight,
    double Penalty,
    string Why,
    string? Recipe,
    ActionArgs Args,
    Plan? Plan = null,
    bool Objective = false)
{
    public double Score => Math.Round(Urgency * Weight * Penalty, 2);

    public string Label => NeedKeys.Label(Need);
}

/// <summary>Uma decisão da IA (nível 3), aplicada pelo Principal no próximo ciclo.</summary>
public sealed record AiDecision(string? Need, string? Recipe, ActionArgs? Args, Plan? Plan, string? Steps, string? Why, bool ForObjective);

public static class PlayerGoals
{
    /// <summary>Quantos diamantes o objetivo "diamante" pede.</summary>
    public const int DiamondGoal = 3;

    /// <summary>A altura (pés) da camada do diamante para a escada: perto do fundo, mas acima dos lagos de lava (~−55).</summary>
    public const int DiamondLayer = -54;

    // Motivos para acordar a IA (cycle.Trigger.Reason no cérebro).
    public const string AskTie = "desempate";
    public const string AskObjective = "objetivo";
    public const string AskCompose = "compor";

    private const double Hysteresis = 1.25;
    private const double Margin = 1.0;
    private const double MinScore = 0.4;
    private const double TieBand = 0.12;
    private const double EmergencyScore = 7;

    // Tédio: parado à toa, a exploração começa em 0,2 (× peso 3 = 0,6 > MinScore) e sobe até 0,6.
    private const double BoredStart = 0.2;
    private const double BoredMax = 0.6;

    private static readonly TimeSpan DecideEvery = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MinDwell = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan AskAgainAfter = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ExploreBoost = TimeSpan.FromMinutes(3);

    // Objetivo livre interpretado pela IA (ctx.State: sobrevive à recarga; vale até o texto mudar).
    private const string FreeTextKey = "livreTexto";
    private const string FreeRecipeKey = "livreReceita";
    private const string FreeAmountKey = "livreQuantidade";
    private const string FreeStepsKey = "livrePassos";
    private const string FreeGoalKey = "livreObjetivo";

    private static readonly object Sync = new();
    private static readonly Dictionary<string, List<DateTimeOffset>> Failures = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (PlanRun Run, DateTimeOffset Seen, string? Question)> Questions = new(StringComparer.Ordinal);
    private static IReadOnlyList<NeedScore> _scores = [];
    private static Current? _current;
    private static AiDecision? _posted;
    private static bool _decideNow = true;
    private static DateTimeOffset _lastCycle = DateTimeOffset.MinValue;
    private static DateTimeOffset _exploreUntil = DateTimeOffset.MinValue;
    private static DateTimeOffset _tieAskedAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _objectiveAskedAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _aiDownUntil = DateTimeOffset.MinValue;
    private static DateTimeOffset _idleLogAt = DateTimeOffset.MinValue;
    private static IReadOnlyList<NeedScore> _tie = [];

    // Tie = começou provisório num empate (a escolha da IA troca sem histerese).
    private sealed record Current(string Need, string Key, string RunId, DateTimeOffset StartedAt, double Score, string Goal, ActionArgs Args, bool Tie);

    // ------------------------------------------------------------------ avaliar

    /// <summary>A urgência × peso de cada necessidade agora (veja a tabela no topo).</summary>
    public static IReadOnlyList<NeedScore> Evaluate(ScriptContext ctx)
    {
        var s = Hero.Snapshot();
        var objective = PlayerOptions.Objective(ctx);
        var inv = s.Inventory;
        var tier = PlayerItems.PickaxeTier(inv);
        var hasFood = PlayerItems.Has(inv, "comida");
        var list = new List<NeedScore>();

        void Add(string need, double urgency, string why, string? recipe, ActionArgs? args = null, Plan? plan = null, bool isObjective = false) =>
            list.Add(new NeedScore(need, Math.Clamp(urgency, 0, 1), PlayerOptions.Weight(ctx, need), Penalty(recipe ?? NeedKeys.Ai), why, recipe,
                args ?? PlayerPlans.DefaultArgs(recipe ?? string.Empty, null), plan, isObjective));

        // Segurança: vida baixa e monstros (o combate em si é do reflexo; aqui é "sair do perigo e recuperar").
        var safety = s.Health < 0.3 ? 1.0 : s.Health < 0.5 ? 0.6 : s.Health < 0.75 && s.ThreatCount > 0 ? 0.3 : 0;
        var safetyWhy = $"vida {s.Health:P0}";
        if (s.ThreatCount >= 3 && s.NearestThreat < 16)
        {
            safety = Math.Max(safety, 0.5) + 0.2;
            safetyWhy += $", {s.ThreatCount} monstros perto";
        }

        Add(NeedKeys.Safety, safety, safetyWhy, s.IsNight || !hasFood || s.ThreatCount >= 2 ? PlayerPlans.Shelter : PlayerPlans.Eat);

        // Fome (0 a 20).
        var hunger = !s.HasHunger ? 0 : s.Food <= 6 ? 1.0 : s.Food <= 10 ? 0.75 : s.Food <= 14 ? 0.45 : s.Food <= 17 ? 0.15 : 0;
        Add(NeedKeys.Hunger, hunger, $"fome {s.Food:0}/20{(hasFood ? string.Empty : ", sem comida na mochila")}", PlayerPlans.Eat);

        // Abrigo: entardecer/noite sem abrigo (no subsolo pesa menos).
        var shelter = !s.NightKnown || s.Sheltered ? 0 : s.IsNight ? 0.8 + (s.ThreatCount >= 2 ? 0.15 : 0) : s.IsDusk ? 0.35 : 0;
        if (s.Position is { } feet && feet.Y < 45)
        {
            shelter *= 0.5;
        }

        if (objective == PlayerOptions.Shelter && shelter > 0)
        {
            shelter += 0.1;
        }

        Add(NeedKeys.Shelter, shelter, !s.NightKnown ? "hora desconhecida" : s.IsNight ? "é noite" : s.IsDusk ? "vai escurecer" : "é dia", PlayerPlans.Shelter);

        // Ferramentas: a picareta do próximo degrau que o objetivo pede.
        var needTier = objective switch
        {
            PlayerOptions.Diamond => 3,
            PlayerOptions.Resources or PlayerOptions.Free => 2,
            _ => 1,
        };
        var tools = tier == 0 ? 0.9 : tier < needTier ? 0.7 : 0;
        Add(NeedKeys.Tools, tools, $"tenho {PlayerItems.TierLabel(tier)}; o objetivo pede {PlayerItems.TierLabel(needTier)}",
            tier < 2 ? PlayerPlans.StonePickaxe : PlayerPlans.IronPickaxe);

        // Recursos: o próprio objetivo.
        var work = ObjectiveWork(ctx, objective, inv);
        Add(NeedKeys.Resources, work.Urgency, work.Why, work.Recipe, work.Args, work.Plan, isObjective: true);

        // Exploração — e o TÉDIO: parado à toa (sem plano), a vontade de explorar sobe até ganhar de "não fazer nada".
        bool boosted;
        lock (Sync)
        {
            boosted = DateTimeOffset.UtcNow < _exploreUntil;
        }

        var idleFor = ctx.Plans.Active(Hero.Agent) is { IsFinished: false } ? TimeSpan.Zero : PlayerIdle.SinceActivity;
        var bored = idleFor >= PlayerIdle.Grace ? Math.Min(BoredMax, BoredStart + (idleFor.TotalSeconds / 300)) : 0;
        var explore = Math.Max(Math.Max(objective == PlayerOptions.Explore ? 0.6 : 0.05, boosted ? 0.5 : 0), bored);
        Add(NeedKeys.Explore, explore,
            bored > 0 && bored >= explore ? $"parado à toa há {idleFor.TotalSeconds:0} s (ficar parado não compensa)"
            : boosted ? "não achei o que procurava por perto" : objective == PlayerOptions.Explore ? "o objetivo é explorar" : "curiosidade",
            PlayerPlans.Explore);
        return list;
    }

    // O que o objetivo pede agora (a necessidade "recursos").
    private static (double Urgency, string Why, string? Recipe, ActionArgs? Args, Plan? Plan) ObjectiveWork(ScriptContext ctx, string objective, InventoryState? inv)
    {
        switch (objective)
        {
            case PlayerOptions.Diamond:
                var diamonds = PlayerItems.Count(inv, "diamante");
                return diamonds < DiamondGoal
                    ? (0.6, $"diamantes {diamonds}/{DiamondGoal}", PlayerPlans.Diamond, ActionArgs.Of(("quantidade", DiamondGoal)), null)
                    : (0.15, "objetivo cumprido: juntando recursos", PlayerPlans.Stock, null, null);

            case PlayerOptions.Resources:
                var ratio = PlayerPlans.StockTargets.Min(t => Math.Min(1, (double)PlayerItems.Count(inv, t.Key) / t.Amount));
                return (ratio >= 1 ? 0.1 : 0.6, $"estoque em {ratio:P0}", PlayerPlans.Stock, null, null);

            case PlayerOptions.Shelter:
                var blocks = PlayerItems.Count(inv, "blocos");
                return blocks < 32
                    ? (0.45, $"blocos de reserva: {blocks}/32", PlayerPlans.Stone, ActionArgs.Of(("quantidade", 32)), null)
                    : (0.2, "reserva de blocos completa", PlayerPlans.Stock, ActionArgs.Of(("escala", 0.5)), null);

            case PlayerOptions.Explore:
                return (0.15, "um pouco de recursos entre as explorações", PlayerPlans.Stock, ActionArgs.Of(("escala", 0.5)), null);

            default:
                var text = PlayerOptions.ObjectiveText(ctx);
                if (text.Length > 0 && ctx.State.Get(FreeTextKey, string.Empty) == text)
                {
                    var steps = ctx.State.Get(FreeStepsKey, string.Empty);
                    var composed = steps.Length > 0 ? PlayerPlans.Compose(ctx, ctx.State.Get(FreeGoalKey, text), steps).Plan : null;
                    if (composed is not null)
                    {
                        return (0.6, $"o plano da IA para \"{text}\"", null, null, composed);
                    }

                    var recipe = ctx.State.Get(FreeRecipeKey, string.Empty);
                    if (recipe.Length > 0)
                    {
                        var amount = ctx.State.Get(FreeAmountKey, 0);
                        return (0.6, $"a receita da IA para \"{text}\"", recipe, PlayerPlans.DefaultArgs(recipe, amount > 0 ? amount : (int?)null), null);
                    }
                }

                return PlayerPlans.Guess(text) is { } guess
                    ? (0.6, $"\"{text}\" (palavras-chave)", guess.Recipe, guess.Args, null)
                    : (0.5, text.Length > 0 ? $"\"{text}\" (sem receita: estoque)" : "sem texto: estoque", PlayerPlans.Stock, null, null);
        }
    }

    // Uma receita que falhou pesa menos por um tempo.
    private static double Penalty(string key)
    {
        lock (Sync)
        {
            if (!Failures.TryGetValue(key, out var times))
            {
                return 1;
            }

            var now = DateTimeOffset.UtcNow;
            times.RemoveAll(t => now - t > TimeSpan.FromMinutes(10));
            if (times.Count == 0)
            {
                return 1;
            }

            return times.Count >= 3 ? 0.15 : now - times[^1] < TimeSpan.FromMinutes(2) ? 0.35 : 0.7;
        }
    }

    // ------------------------------------------------------------------ decidir (o Principal chama a cada tique)

    /// <summary>O ciclo de utilidade (no máximo a cada 3 s; na hora depois de um plano terminar ou de a IA decidir).</summary>
    public static void Cycle(ScriptContext ctx)
    {
        var now = DateTimeOffset.UtcNow;
        lock (Sync)
        {
            if (!_decideNow && now - _lastCycle < DecideEvery)
            {
                return;
            }

            _decideNow = false;
            _lastCycle = now;
        }

        if (Hero.PlayerId is null || Hero.Dead)
        {
            return;
        }

        var scores = Evaluate(ctx).Where(x => x.Weight > 0).OrderByDescending(x => x.Score).ToList();
        lock (Sync)
        {
            _scores = scores;
        }

        CheckGoalDone(ctx);
        AskObjectiveIfNeeded(ctx);
        var active = ctx.Plans.Active(Hero.Agent);
        if (TakePosted() is { } decision)
        {
            Apply(ctx, decision, scores, active);
            return;
        }

        if (active is { Status: PlanStatus.WaitingAnswer })
        {
            return; // AnswerQuestions responde
        }

        var current = CurrentRun;
        if (active is { Status: PlanStatus.Running })
        {
            if (current is null || current.RunId != active.RunId)
            {
                return; // um plano que não foi a utilidade que começou (Studio, outro componente): respeita
            }

            var best = scores.FirstOrDefault();
            if (best is null || best.Need == current.Need)
            {
                return;
            }

            var mine = scores.FirstOrDefault(x => x.Need == current.Need)?.Score ?? 0;
            var emergency = best.Need == NeedKeys.Safety && best.Score >= EmergencyScore && best.Score > mine;
            if (!emergency && (now - current.StartedAt < MinDwell || best.Score < (mine * Hysteresis) + Margin))
            {
                return; // histerese: não pesa BEM mais
            }

            Start(ctx, best, $"{best.Label} passou a pesar mais ({best.Score:0.0} contra {mine:0.0})", active);
            return;
        }

        var top = scores.FirstOrDefault();
        if (top is null || top.Score < MinScore)
        {
            if (now - _idleLogAt > TimeSpan.FromMinutes(1))
            {
                _idleLogAt = now;
                ctx.Log.Info("nada urgente agora (todas as necessidades com poucos pontos): esperando.");
            }

            return;
        }

        // Empate: começa já o primeiro (provisório) e a IA desempata; se ela escolher outro, troca (Apply). Nunca parado
        // esperando a IA.
        var tie = scores.Skip(1).TakeWhile(x => x.Score >= top.Score * (1 - TieBand)).ToList();
        var ask = false;
        if (tie.Count > 0 && top.Score >= 1 && AiReady(ctx))
        {
            lock (Sync)
            {
                ask = now - _tieAskedAt > AskAgainAfter;
                if (ask)
                {
                    _tieAskedAt = now;
                    _tie = [top, .. tie];
                }
            }
        }

        if (!ask)
        {
            Start(ctx, top, top.Why);
            return;
        }

        ctx.Log.Info($"empate entre {string.Join(" e ", new[] { top }.Concat(tie).Select(x => $"{x.Label} ({x.Score:0.0})"))}: começo por {top.Label} e a IA desempata (se escolher outra, troco).");
        Start(ctx, top, $"{top.Why} — provisório: a IA desempata", tie: true);
        ctx.Brains.Wake(PlayerMind.BrainName, AskTie);
    }

    private static void Start(ScriptContext ctx, NeedScore score, string why, PlanRun? replacing = null, bool tie = false)
    {
        var order = score.Objective ? PlayerOptions.DescribeObjective(ctx) : null;
        var options = new PlanStartOptions(Order: order, OrderFrom: order is null ? null : "objetivo (opções do Studio)", Said: null, Reflect: true);
        replacing?.Cancel($"troca de plano: {why}");
        PlanRun run;
        try
        {
            run = score.Plan is { } plan
                ? ctx.Plans.Start(Hero.Agent, plan, options)
                : ctx.Plans.StartRecipe(Hero.Agent, score.Recipe ?? PlayerPlans.Stock, score.Args, options);
        }
        catch (KeyNotFoundException)
        {
            Hero.WarnOnce(ctx, "receita:" + score.Recipe, $"a receita \"{score.Recipe}\" não existe (falta Planos/{score.Recipe}.json?).");
            Failed(score.Recipe ?? NeedKeys.Ai);
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
        {
            ctx.Log.Warn($"não deu para começar \"{score.Recipe ?? score.Plan?.Goal}\": {ex.Message}");
            Failed(score.Recipe ?? NeedKeys.Ai);
            return;
        }

        lock (Sync)
        {
            _current = new Current(score.Need, score.Recipe ?? NeedKeys.Ai, run.RunId, DateTimeOffset.UtcNow, score.Score, run.Plan.Goal, score.Args, tie);
        }

        ctx.Log.Info($"agora: {run.Plan.Goal} — {score.Label}, {score.Score:0.0} pontos ({why}).");
        PlayerVoice.Say(ctx, Announce(score, run.Plan.Goal), important: replacing is not null || score.Need is NeedKeys.Safety or NeedKeys.Shelter);
    }

    private static string Announce(NeedScore score, string goal)
    {
        var what = goal.Length > 0 ? char.ToLowerInvariant(goal[0]) + goal[1..] : goal;
        return score.Need switch
        {
            NeedKeys.Safety => $"Preciso me proteger: {what}.",
            NeedKeys.Hunger => $"Estou com fome: {what}.",
            NeedKeys.Shelter => $"Vai escurecer: {what}.",
            NeedKeys.Tools => $"Primeiro a ferramenta: {what}.",
            NeedKeys.Explore => $"Vou explorar: {what}.",
            NeedKeys.Ai => $"Ideia nova: {what}.",
            _ => $"Rumo ao objetivo: {what}.",
        };
    }

    // ------------------------------------------------------------------ planos terminando

    /// <summary>Eventos dos planos (o Principal assina ctx.Plans.Changed). Roda na thread do plano: só anota.</summary>
    public static void OnPlanEvent(ScriptContext ctx, PlanEvent e)
    {
        if (e.Agent != Hero.Agent)
        {
            return;
        }

        if (e.Kind is PlanEventKind.Started or PlanEventKind.StepStarted or PlanEventKind.StepProgress or PlanEventKind.StepSucceeded
            or PlanEventKind.StepSkipped or PlanEventKind.Revised or PlanEventKind.Adjusted)
        {
            PlayerIdle.Touch(); // o plano andou: não está à toa
        }

        switch (e.Kind)
        {
            case PlanEventKind.WaitingAnswer:
                lock (Sync)
                {
                    Questions[e.Run.RunId] = (e.Run, DateTimeOffset.UtcNow, e.Detail ?? e.Run.Question);
                }

                break;

            case PlanEventKind.Finished:
                PlanEnded(ctx, e.Run);
                break;

            case PlanEventKind.StepFailed when e.Record is { } failed:
                ctx.Log.Info($"passo \"{failed.Description}\" falhou: {failed.Reason}");
                break;
        }
    }

    private static void PlanEnded(ScriptContext ctx, PlanRun run)
    {
        Current? current;
        lock (Sync)
        {
            current = _current?.RunId == run.RunId ? _current : null;
            if (current is not null)
            {
                _current = null;
            }

            Questions.Remove(run.RunId);
            _decideNow = true; // fim de plano: escolhe de novo na hora
        }

        var key = run.Plan.Recipe ?? current?.Key ?? NeedKeys.Ai;
        switch (run.Status)
        {
            case PlanStatus.Succeeded:
                lock (Sync)
                {
                    Failures.Remove(key);
                }

                PlayerMemory.Note(ctx, $"Cumpri o plano \"{run.Plan.Goal}\".", "plano", 0.5);
                PlayerVoice.Say(ctx, $"Feito: {run.Plan.Goal}.");
                break;

            case PlanStatus.Failed:
                var reason = run.EndReason ?? run.History.LastOrDefault(h => h.Status == PlanStepStatus.Failed)?.Reason ?? "sem motivo";
                Failed(key);
                if (reason.Contains("não achei", StringComparison.OrdinalIgnoreCase) || reason.Contains("nenhum", StringComparison.OrdinalIgnoreCase))
                {
                    lock (Sync)
                    {
                        _exploreUntil = DateTimeOffset.UtcNow + ExploreBoost;
                    }
                }

                PlayerMemory.Note(ctx, $"O plano \"{run.Plan.Goal}\" falhou: {reason}.", "plano", 0.6);
                PlayerVoice.Say(ctx, $"Não deu: {run.Plan.Goal} ({Short(reason)}). Vou pensar em outra coisa.", important: true);
                break;
        }
    }

    private static void Failed(string key)
    {
        lock (Sync)
        {
            if (!Failures.TryGetValue(key, out var times))
            {
                Failures[key] = times = [];
            }

            times.Add(DateTimeOffset.UtcNow);
        }
    }

    private static void CheckGoalDone(ScriptContext ctx)
    {
        var objective = PlayerOptions.Objective(ctx);
        if (objective == PlayerOptions.Diamond && PlayerItems.Count(Hero.Inventory, "diamante") >= DiamondGoal && PlayerMemory.GoalDone(ctx, objective))
        {
            PlayerVoice.Say(ctx, $"Consegui {DiamondGoal} diamantes! Objetivo cumprido.", important: true);
        }
    }

    // ------------------------------------------------------------------ perguntas do nível 4

    /// <summary>
    /// O nível 4 perguntou (o plano espera "sim/não"). Sem dono para responder: SIM se a mudança mantém o objetivo das
    /// opções, NÃO se mudaria (só o Studio muda o objetivo). O Principal chama a cada tique.
    /// </summary>
    public static void AnswerQuestions(ScriptContext ctx)
    {
        List<(PlanRun Run, DateTimeOffset Seen, string? Question)> pending;
        lock (Sync)
        {
            pending = Questions.Values.ToList(); // no tique seguinte: o plano não fica esperando a resposta
            foreach (var q in pending)
            {
                Questions.Remove(q.Run.RunId);
            }
        }

        foreach (var (run, _, question) in pending)
        {
            if (run.Status != PlanStatus.WaitingAnswer)
            {
                continue;
            }

            var proposal = run.Revisions.LastOrDefault(r => r.Verdict == PlanRevisionKinds.Ask)?.Plan;
            var (keeps, why) = KeepsObjective(ctx, run, proposal);
            if (run.Answer(keeps))
            {
                ctx.Log.Info($"o nível 4 perguntou \"{question ?? run.Question ?? "?"}\": respondi {(keeps ? "SIM" : "NÃO")} ({why}).");
                PlayerMemory.Note(ctx, $"Refleti e perguntei \"{question}\"; respondi {(keeps ? "sim" : "não")} ({why}).", "reflexao", 0.4);
            }
        }
    }

    private static (bool Keeps, string Why) KeepsObjective(ScriptContext ctx, PlanRun run, Plan? proposal)
    {
        if (proposal is null)
        {
            return (true, "sem plano novo: é só tentar o passo de novo");
        }

        Current? current;
        lock (Sync)
        {
            current = _current?.RunId == run.RunId ? _current : null;
        }

        if (current is { Need: not (NeedKeys.Resources or NeedKeys.Ai) })
        {
            return (true, $"o plano era de {NeedKeys.Label(current.Need)}, não do objetivo");
        }

        var text = PlayerItems.Plain(string.Join(' ', new[] { proposal.Goal }
            .Concat(proposal.Steps.Select(st => st.Skill + " " + st.Description))
            .Concat(proposal.Steps.SelectMany(st => st.Args.Values.Select(v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty)))));
        var words = ObjectiveWords(ctx);
        var hit = words.FirstOrDefault(w => text.Contains(w, StringComparison.Ordinal));
        return hit is not null
            ? (true, $"o plano proposto ainda serve ao objetivo (fala de \"{hit}\")")
            : (false, "mudaria o objetivo das opções — só o Studio muda");
    }

    // As palavras que mostram que um plano ainda serve ao objetivo (as etapas dele e a manutenção do caminho).
    private static IReadOnlyList<string> ObjectiveWords(ScriptContext ctx)
    {
        string[] upkeep = ["comer", "comida", "abrigo", "tocha", "fornalha", "fundir", "mesa", "picareta", "coletar"];
        string[] words = PlayerOptions.Objective(ctx) switch
        {
            PlayerOptions.Diamond => ["diamante", "diamond", "ferro", "iron", "pedra", "stone", "madeira", "wood", "carvao", "coal", "escada", "cavar", "tunel"],
            PlayerOptions.Resources => ["madeira", "wood", "pedra", "stone", "carvao", "coal", "ferro", "iron", "estoque", "recurso"],
            PlayerOptions.Shelter => ["abrigo", "bloco", "pedra", "terra", "madeira", "noite", "cercar"],
            PlayerOptions.Explore => ["explor", "procurar", "caverna", "ravina", "montanha", "paredao", "lugar"],
            _ => PlayerItems.Plain(PlayerOptions.ObjectiveText(ctx)).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 4).ToArray(),
        };
        return [.. words, .. upkeep];
    }

    // ------------------------------------------------------------------ a IA (nível 3)

    /// <summary>A IA pode responder agora (cérebro rodando e sem falha recente)?</summary>
    public static bool AiReady(ScriptContext ctx)
    {
        lock (Sync)
        {
            if (DateTimeOffset.UtcNow < _aiDownUntil)
            {
                return false;
            }
        }

        return !ctx.IsStopping && ctx.Brains.IsRunning(PlayerMind.BrainName);
    }

    /// <summary>A IA não respondeu (motor fechado, modelo carregando...): decide sem ela por 2 min.</summary>
    public static void AiUnavailable()
    {
        lock (Sync)
        {
            _aiDownUntil = DateTimeOffset.UtcNow + AskAgainAfter;
            _decideNow = true;
        }
    }

    /// <summary>A IA respondeu sem decidir nada: segue sem ela (o plano provisório, se houver, continua).</summary>
    public static void AiDidNotDecide()
    {
        lock (Sync)
        {
            _decideNow = true;
        }
    }

    /// <summary>A IA decidiu (ferramentas do cérebro): o Principal aplica no próximo tique.</summary>
    public static void Post(AiDecision decision)
    {
        lock (Sync)
        {
            _posted = decision;
            _decideNow = true;
        }
    }

    /// <summary>Os candidatos do empate em andamento (para o pedido à IA).</summary>
    public static IReadOnlyList<NeedScore> TieCandidates
    {
        get { lock (Sync) { return _tie; } }
    }

    private static AiDecision? TakePosted()
    {
        lock (Sync)
        {
            var decision = _posted;
            _posted = null;
            return decision;
        }
    }

    private static void Apply(ScriptContext ctx, AiDecision decision, IReadOnlyList<NeedScore> scores, PlanRun? active)
    {
        var current = CurrentRun;
        var ours = active is not null && current?.RunId == active.RunId;
        var running = active is { IsFinished: false };
        var why = string.IsNullOrWhiteSpace(decision.Why) ? "a IA decidiu" : $"a IA: {decision.Why.Trim()}";

        if (decision.Need is { } need)
        {
            if (scores.FirstOrDefault(x => x.Need == need) is not { } chosen)
            {
                return;
            }

            if (running)
            {
                // Só mexe no plano provisório do empate (ainda rodando); se outro já tomou o lugar, a escolha ficou velha.
                if (!ours || current is not { Tie: true })
                {
                    return;
                }

                if (current.Need == need)
                {
                    lock (Sync)
                    {
                        if (_current?.RunId == current.RunId)
                        {
                            _current = current with { Tie = false };
                        }
                    }

                    ctx.Log.Info($"a IA escolheu {NeedKeys.Label(need)}, o que já estou fazendo: sigo.");
                    return;
                }

                Start(ctx, chosen, why, active); // troca na hora: a escolha da IA não espera a histerese
                return;
            }

            Start(ctx, chosen, why);
            return;
        }

        if (decision.ForObjective)
        {
            // O objetivo livre interpretado: vale até o texto mudar.
            ctx.State.Set(FreeTextKey, PlayerOptions.ObjectiveText(ctx));
            ctx.State.Set(FreeRecipeKey, decision.Recipe ?? string.Empty);
            ctx.State.Set(FreeAmountKey, decision.Args is { } a ? PlayerSkills.Int(a, "quantidade", 0) : 0);
            ctx.State.Set(FreeStepsKey, decision.Steps ?? string.Empty);
            ctx.State.Set(FreeGoalKey, decision.Plan?.Goal ?? string.Empty);
            if (running && !(ours && current?.Need == NeedKeys.Resources))
            {
                return; // agora outra necessidade manda; o plano da IA vale quando o objetivo voltar
            }

            if (running && current is not null && SameWork(current, decision))
            {
                ctx.Log.Info($"a IA escolheu o que já estou fazendo ({current.Goal}): sigo sem recomeçar.");
                return;
            }
        }
        else if (running && !ours)
        {
            return;
        }

        var score = new NeedScore(decision.ForObjective ? NeedKeys.Resources : NeedKeys.Ai, 0.6, PlayerOptions.Weight(ctx, NeedKeys.Resources), 1, why,
            decision.Recipe, decision.Args ?? PlayerPlans.DefaultArgs(decision.Recipe ?? string.Empty, null), decision.Plan, decision.ForObjective);
        Start(ctx, score, why, running ? active : null);
    }

    // A decisão da IA é o mesmo trabalho do plano rodando (mesma receita, mesmos argumentos)? Então não recomeça.
    private static bool SameWork(Current current, AiDecision decision)
    {
        if (decision.Plan is not null || decision.Recipe is not { } recipe || !string.Equals(current.Key, recipe, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var args = decision.Args ?? PlayerPlans.DefaultArgs(recipe, null);
        static string Text(object? value) => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        return args.Count == current.Args.Count
               && args.All(kv => current.Args.TryGetValue(kv.Key, out var mine) && Text(mine) == Text(kv.Value));
    }

    // Objetivo livre: pede à IA para transformar o texto em plano (uma vez por texto; de novo depois de 2 min sem resposta).
    private static void AskObjectiveIfNeeded(ScriptContext ctx)
    {
        if (PlayerOptions.Objective(ctx) != PlayerOptions.Free)
        {
            return;
        }

        var text = PlayerOptions.ObjectiveText(ctx);
        if (text.Length == 0 || ctx.State.Get(FreeTextKey, string.Empty) == text || !AiReady(ctx))
        {
            return;
        }

        lock (Sync)
        {
            if (DateTimeOffset.UtcNow - _objectiveAskedAt < AskAgainAfter)
            {
                return;
            }

            _objectiveAskedAt = DateTimeOffset.UtcNow;
        }

        ctx.Log.Info($"objetivo livre \"{text}\": a IA vai transformar em plano.");
        ctx.Brains.Wake(PlayerMind.BrainName, AskObjective);
    }

    // ------------------------------------------------------------------ texto

    /// <summary>Os pontos de cada necessidade (o último ciclo), para a IA e o "status".</summary>
    public static string DescribeScores()
    {
        IReadOnlyList<NeedScore> scores;
        lock (Sync)
        {
            scores = _scores;
        }

        return scores.Count == 0
            ? "ainda não avaliei"
            : string.Join("\n", scores.Select(x => $"- {x.Label}: {x.Score:0.0} pontos (urgência {x.Urgency:0.00} × peso {x.Weight:0.#}"
                                                    + $"{(x.Penalty < 1 ? $" × falhas {x.Penalty:0.00}" : string.Empty)}; {x.Why}) → {x.Recipe ?? x.Plan?.Goal ?? "?"}"));
    }

    /// <summary>O plano que a utilidade começou (necessidade, objetivo do plano, desde quando), em texto.</summary>
    public static string DescribeCurrent()
    {
        var current = CurrentRun;
        return current is null ? "nenhum plano" : $"{current.Goal} ({NeedKeys.Label(current.Need)}, há {(DateTimeOffset.UtcNow - current.StartedAt).TotalSeconds:0} s)";
    }

    private static Current? CurrentRun
    {
        get { lock (Sync) { return _current; } }
    }

    private static string Short(string text) => text.Length <= 80 ? text : text[..79] + "…";
}
