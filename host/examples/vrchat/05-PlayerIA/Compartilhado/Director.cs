// Director — quem põe o Player IA para fazer as coisas: a cada 2 s (Tick, no principal) escolhe e começa os planos,
// troca de plano quando outra necessidade passa a pesar bem mais, leva os empates ao cérebro (nível 3) e acompanha
// como cada plano terminou.
//
// Ninguém dá ordens a ele: ao conectar ele começa sozinho (3 s depois, para a percepção chegar) e segue até o botão
// Parar do Studio. "Cancelar plano" (aba Planos) só cancela o plano atual — ele escolhe outro em seguida.
//
// O ciclo:
//   1. cansaço: soma o tempo ATIVO (o AFK do VRChat descansa 5× mais rápido; o plano descansar desconta 10×);
//   2. quem saiu (Social.Tick) vira lembrança;
//   3. planos que terminaram: sem resposta no "esperar a resposta" = +1 tentativa sem resposta (chegou ao limite do
//      pesoRespeito → precisa de espaço); o nível 4 desistiu de um plano com a pessoa ainda aqui = dar espaço;
//   4. com plano rodando: troca só com HISTERESE — a melhor opção precisa passar a atual por 2 pontos (de 10), depois de
//      8 s de plano; um plano social só é interrompido pelo respeito; um plano que alguém pediu, só pelo respeito;
//   5. sem plano: a melhor opção da utilidade (Utility.cs) vira um plano da receita (Planos/*.json). Empate (as duas
//      melhores a menos de 0,6 e acima de 2) → começa já a maior (provisória) e o cérebro escolhe (Inbox + Wake); se
//      ele escolher a outra, troca na hora (sem a histerese); a mesma, segue. Ele nunca fica parado esperando a IA.
// Um plano ativo por agente ("anfitriao"): começar outro cancela o atual (é o runner dos planos que garante).
//
// Nível 4 (Refletir, no cérebro): DescribeForReflection monta o estado (pessoas, visão, avatar, cansaço e as regras do
// anfitrião); uma pergunta do nível 4 é respondida "não" na hora (AnswerQuestion: ninguém dá ordens, e o objetivo do
// plano não muda); as falas da reflexão vão para o log e só saem no chatbox para avisar quem PEDIU algo (ShouldSay).

public static class Director
{
    /// <summary>O agente dos planos (aba Planos do Studio).</summary>
    public const string Agent = "anfitriao";

    private const double SwitchMargin = 2.0;
    private const double TieMargin = 0.6;
    private const double TieFloor = 2.0;
    private const int MaxComposedSteps = 8;

    private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MinPlanTime = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan TieWait = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan TieCooldown = TimeSpan.FromSeconds(90);

    private sealed class Tracked(PlanRun run, Choice choice)
    {
        public PlanRun Run { get; } = run;
        public Choice Choice { get; } = choice;
        public bool Handled { get; set; }

        /// <summary>Começou provisório num empate: a escolha do cérebro troca (ou confirma) sem histerese.</summary>
        public bool Tie { get; set; }
    }

    private static readonly object Sync = new();
    private static readonly List<Tracked> Runs = [];
    private static Tracked? _current;
    private static DateTimeOffset _begun = DateTimeOffset.UtcNow;
    private static DateTimeOffset _lastTick = DateTimeOffset.UtcNow;
    private static double _activeSeconds;
    private static bool _resting;
    private static IReadOnlyList<Choice>? _tie;
    private static DateTimeOffset _tieAsked = DateTimeOffset.MinValue;
    private static string _idle = string.Empty;
    private static DateTimeOffset _lastWarn = DateTimeOffset.MinValue;

    /// <summary>Minutos ativos desde o último descanso.</summary>
    public static double ActiveMinutes
    {
        get
        {
            lock (Sync)
            {
                return _activeSeconds / 60;
            }
        }
    }

    /// <summary>Descansando agora (habilidade descansar)?</summary>
    public static bool IsResting
    {
        get
        {
            lock (Sync)
            {
                return _resting;
            }
        }
    }

    /// <summary>A receita do plano atual (nulo se não há plano dele rodando).</summary>
    public static string? CurrentRecipe
    {
        get
        {
            lock (Sync)
            {
                return _current is { Handled: false } c && !c.Run.IsFinished ? c.Choice.Recipe : null;
            }
        }
    }

    /// <summary>Começo da versão (OnStart do principal): o cansaço continua de onde estava (ctx.State).</summary>
    public static void Begin(ScriptContext ctx)
    {
        lock (Sync)
        {
            _begun = DateTimeOffset.UtcNow;
            _lastTick = _begun;
            _activeSeconds = Math.Max(0, ctx.State.Get("ativoSegundos", 0.0));
        }
    }

    /// <summary>O ciclo de decisão (a cada 2 s, no principal).</summary>
    public static void Tick(ScriptContext ctx)
    {
        var now = DateTimeOffset.UtcNow;
        Fatigue(ctx, now);
        foreach (var (name, midConversation) in Social.Tick(now))
        {
            ctx.Log.Info(midConversation ? $"{name} saiu no meio da conversa." : $"{name} saiu.");
            People.Left(ctx, name, midConversation);
        }

        Review(ctx, now);
        DateTimeOffset begun;
        lock (Sync)
        {
            begun = _begun;
        }

        if (now - begun < StartDelay)
        {
            return;
        }

        var active = ctx.Plans.Active(Agent);
        if (active is not null)
        {
            if (active.Status == PlanStatus.WaitingAnswer)
            {
                AnswerQuestion(ctx, active);
                return;
            }

            MaybeSwitch(ctx, active, Utility.Evaluate(ctx, now), now);
            return;
        }

        lock (Sync)
        {
            if (_tie is not null && now - _tieAsked >= TieWait)
            {
                _tie = null; // uma escolha que chegar depois disso já não troca nada
            }
        }

        var choices = Utility.Evaluate(ctx, now);
        if (choices.Count == 0 || choices[0].Score < Utility.MinScore)
        {
            Idle(ctx, choices);
            return;
        }

        // Empate: começa já a maior (provisória) e o cérebro escolhe enquanto ele age.
        var tie = IsTie(choices);
        if (Start(ctx, choices[0]) is { } run && tie && AskBrain(ctx, choices, now))
        {
            lock (Sync)
            {
                if (_current is { } current && ReferenceEquals(current.Run, run))
                {
                    current.Tie = true;
                }
            }
        }
    }

    /// <summary>Começa a receita da opção. Nulo se não deu (receita inválida, versão parando).</summary>
    public static PlanRun? Start(ScriptContext ctx, Choice choice, string? order = null, string? orderFrom = null, string? hint = null)
    {
        var person = choice.Person ?? Social.Someone;
        var args = ActionArgs.Of(
            ("pessoa", person),
            ("assunto", hint ?? string.Empty),
            ("segundos", Utility.RestSeconds));
        PlanRun run;
        try
        {
            run = ctx.Plans.StartRecipe(Agent, choice.Recipe, args, new PlanStartOptions(Order: order, OrderFrom: orderFrom));
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            Warn(ctx, $"não deu para começar a receita \"{choice.Recipe}\" ({ex.Message}). Confira Planos/{choice.Recipe}.json (aba Planos → Receitas).");
            return null;
        }

        Track(run, choice);
        lock (Sync)
        {
            _idle = string.Empty;
        }

        if (choice.Recipe == Recipes.GiveSpace && choice.Person is { } who)
        {
            Social.GiveSpace(who, Utility.SpaceTime, DateTimeOffset.UtcNow);
            People.GaveSpace(ctx, who, choice.Why);
        }

        ctx.Log.Info($"plano: {run.Plan.Goal} — {choice.Why} ({choice.Label}).");
        return run;
    }

    /// <summary>
    /// Ferramenta seguir_receita do cérebro (um pedido de alguém ou a escolha num empate). Devolve o texto para a IA.
    /// </summary>
    public static string StartFromTool(ScriptContext ctx, string recipe, string? person, string? hint, string? order, string? orderFrom)
    {
        var name = RecipeName(recipe);
        var known = ctx.Plans.Recipes.Where(r => r.Error is null).Select(r => r.Name).ToList();
        if (!known.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return $"erro: receita desconhecida \"{recipe}\". Use uma destas: {string.Join(", ", known)}.";
        }

        Choice? picked;
        Tracked? current;
        lock (Sync)
        {
            picked = _tie?.FirstOrDefault(c => c.Recipe == name && (Social.IsSomeone(person) || Same(c.Person, person)));
            _tie = null;
            current = _current;
        }

        if (picked is not null && ctx.Plans.Active(Agent) is { } active)
        {
            // Escolha de um empate com o plano provisório rodando: a mesma = segue; outra = troca já (Start cancela o atual).
            var provisional = current is { Tie: true } && ReferenceEquals(current.Run, active) ? current : null;
            if (provisional is null)
            {
                return $"ok: o empate já se resolveu (agora: \"{active.Plan.Goal}\")";
            }

            lock (Sync)
            {
                provisional.Tie = false;
            }

            if (provisional.Choice.Recipe == picked.Recipe && Same(provisional.Choice.Person, picked.Person))
            {
                ctx.Log.Info($"empate: a IA escolheu {picked.Label}, o que já estou fazendo — sigo.");
                return $"ok: já estou fazendo \"{active.Plan.Goal}\"";
            }

            ctx.Log.Info($"empate: a IA escolheu {picked.Label} — troco o plano provisório.");
        }

        var who = Social.IsSomeone(person) ? picked?.Person ?? orderFrom : Social.Clean(person);
        var why = picked?.Why ?? (orderFrom is null ? "escolha da IA" : $"pedido de {orderFrom}");
        var choice = picked ?? new Choice(NeedOf(name), name, who, 1, 10, why);
        var run = Start(ctx, choice, order, orderFrom, hint);
        return run is null ? "erro: não deu para começar a receita" : $"ok: começou \"{run.Plan.Goal}\"";
    }

    /// <summary>
    /// Ferramenta compor_plano do cérebro: os passos que a IA montou (habilidade + texto/número/alvo) viram um plano
    /// (origem "ia"), validado contra as habilidades registradas. Devolve o texto para a IA.
    /// </summary>
    public static string StartComposed(
        ScriptContext ctx,
        string goal,
        IReadOnlyList<(string Skill, string? Description, string? Text, double? Number, string? Target)> drafts,
        string? order,
        string? orderFrom)
    {
        var skills = ctx.Plans.Skills.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (drafts.Count == 0)
        {
            return "erro: o plano não tem passos";
        }

        if (drafts.Count > MaxComposedSteps)
        {
            return $"erro: no máximo {MaxComposedSteps} passos";
        }

        var steps = new List<PlanStep>();
        foreach (var draft in drafts)
        {
            var skill = (draft.Skill ?? string.Empty).Trim().ToLowerInvariant();
            if (!skills.Contains(skill))
            {
                return $"erro: habilidade desconhecida \"{draft.Skill}\". Use: {string.Join(", ", skills)}.";
            }

            steps.Add(ComposeStep(steps.Count + 1, skill, draft.Description, draft.Text, draft.Number, draft.Target, orderFrom));
        }

        var clean = string.IsNullOrWhiteSpace(goal) ? "Plano da conversa" : goal.ReplaceLineEndings(" ").Trim();
        PlanRun run;
        try
        {
            run = ctx.Plans.Start(Agent, new Plan(string.Empty, clean, steps, PlanOrigins.Ai), new PlanStartOptions(Order: order, OrderFrom: orderFrom));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return $"erro: {ex.Message}";
        }

        Track(run, new Choice(Need.Social, "ia", orderFrom, 1, 10, orderFrom is null ? "plano da IA" : $"pedido de {orderFrom}"));
        ctx.Log.Info($"plano composto pela IA: {clean} ({steps.Count} passos: {string.Join(" → ", steps.Select(s => s.Skill))}).");
        return $"ok: começou \"{clean}\" com {steps.Count} passos";
    }

    /// <summary>O cérebro terminou o ciclo de um empate: se a IA não escolheu, vale a maior nota (o plano provisório segue; parado, começa).</summary>
    public static void SettleTie(ScriptContext ctx)
    {
        Choice? best;
        lock (Sync)
        {
            best = _tie is { Count: > 0 } tie ? tie[0] : null;
            _tie = null;
        }

        if (best is not null && ctx.Plans.Active(Agent) is null)
        {
            ctx.Log.Info($"empate: a IA não escolheu; vale a maior nota ({best.Label}).");
            Start(ctx, best);
        }
    }

    /// <summary>
    /// Alguém falou com ele: explorar, descansar e dar espaço param (a conversa vem primeiro). Um plano de conversa ou um
    /// pedido continua (o "esperar a resposta" vê a mensagem).
    /// </summary>
    public static void Interrupted(ScriptContext ctx, string from)
    {
        var active = ctx.Plans.Active(Agent);
        Tracked? current;
        lock (Sync)
        {
            current = _current;
        }

        if (active is null || current is null || !ReferenceEquals(current.Run, active))
        {
            return;
        }

        if (current.Choice.Recipe is Recipes.Explore or Recipes.Rest or Recipes.GiveSpace)
        {
            active.Cancel($"{from} falou comigo");
        }
    }

    /// <summary>Uma pergunta do nível 4: ninguém dá ordens ao anfitrião, então ele mesmo responde "não" (o objetivo fica).</summary>
    public static void AnswerQuestion(ScriptContext ctx, PlanRun run)
    {
        var question = run.Question;
        if (run.Answer(false))
        {
            ctx.Log.Info($"nível 4 perguntou \"{question}\" — respondido \"não\" sozinho: o objetivo do plano não muda.");
        }
    }

    /// <summary>A pergunta veio pela fala da reflexão: acha o plano e responde.</summary>
    public static void AnswerQuestion(ScriptContext ctx, string? runId)
    {
        var run = Find(runId)?.Run ?? ctx.Plans.Active(Agent);
        if (run is { Status: PlanStatus.WaitingAnswer })
        {
            AnswerQuestion(ctx, run);
        }
    }

    /// <summary>
    /// A fala do nível 4 vai ao chatbox? Só para avisar quem PEDIU algo (o plano veio de um pedido e a pessoa ainda está
    /// aqui) de que o caminho mudou ou que ele desistiu. O resto (dar espaço, a pessoa saiu) fica no log: o silêncio
    /// também é educado.
    /// </summary>
    public static bool ShouldSay(ReflectionSpeech speech)
    {
        if (speech.IsQuestion)
        {
            return false;
        }

        var tracked = Find(speech.RunId);
        return tracked is not null
               && tracked.Run.Order is not null
               && tracked.Run.OrderFrom is { } from
               && Social.IsPresent(from, DateTimeOffset.UtcNow)
               && speech.Verdict is ReflectionVerdicts.Adjust or ReflectionVerdicts.Replan or ReflectionVerdicts.GiveUp;
    }

    /// <summary>A habilidade descansar começou/terminou.</summary>
    public static void SetResting(bool resting)
    {
        lock (Sync)
        {
            _resting = resting;
        }
    }

    /// <summary>Descansou <paramref name="seconds"/> s: desconta 10× do tempo ativo.</summary>
    public static void Rested(double seconds)
    {
        lock (Sync)
        {
            _activeSeconds = Math.Max(0, _activeSeconds - (seconds * 10));
        }
    }

    /// <summary>
    /// Vale olhar agora para procurar gente ou conferir a conversa? (principal; explorar e dar espaço olham sozinhos, e
    /// descansando ele não olha.)
    /// </summary>
    public static bool WantsToLook(DateTimeOffset now)
    {
        if (IsResting || CurrentRecipe is Recipes.Explore or Recipes.GiveSpace)
        {
            return false;
        }

        var people = Social.Snapshot(now);
        return !people.Any(p => p.Present) || people.Any(p => p.Present && p.LastExchange is { } last && now - last < TimeSpan.FromMinutes(3));
    }

    /// <summary>O plano atual e o cansaço, para o cérebro (bloco "Agora").</summary>
    public static string Describe(DateTimeOffset now)
    {
        Tracked? current;
        string idle;
        lock (Sync)
        {
            current = _current;
            idle = _idle;
        }

        var plan = current is { Handled: false } c && !c.Run.IsFinished
            ? $"Plano atual: {c.Run.Plan.Goal} (passo {c.Run.CurrentIndex + 1}/{c.Run.Plan.Steps.Count}: {c.Run.CurrentStep?.Description ?? "-"}) — {c.Choice.Why}."
            : idle.Length > 0 ? $"Sem plano: {idle}." : "Sem plano agora.";
        var rest = Utility.RestUrgency(ActiveMinutes);
        return $"{plan}\nAtivo há {ActiveMinutes:0} min{(rest > 0 ? $" (vontade de descansar: {rest:P0})" : string.Empty)}.\nAvatar: {Avatar.Describe()}";
    }

    /// <summary>O estado para o nível 4 (DescribeForReflection do cérebro).</summary>
    public static string DescribeForReflection(DateTimeOffset now)
    {
        var sight = Vision.Describe(now);
        var lines = new List<string>
        {
            Settings.Describe(),
            "Quem está por perto:\n" + Social.Describe(now),
            "Visão: " + (sight.Length > 0 ? sight : "sem olhar recente (ou visão desligada): anda às cegas."),
            Describe(now),
            $"Tentativas sem resposta antes de dar espaço: {Utility.MaxAttempts}; espaço dura {Utility.SpaceTime.TotalMinutes:0} min.",
            "Regras do anfitrião: nunca insistir nem repetir falas. Se a pessoa não respondeu, se afastou ou está me "
            + "ignorando: desistir e dar espaço (não replaneje para falar de novo). Se a pessoa saiu: desistir, sem falar. "
            + "Parede/obstáculo ou não sai do lugar: ajustar (virar e tentar outro lado). Não mude o objetivo do plano.",
        };
        return string.Join("\n", lines);
    }

    // ─── interno ────────────────────────────────────────────────────────────────────────────────

    private static void Track(PlanRun run, Choice choice)
    {
        lock (Sync)
        {
            var tracked = new Tracked(run, choice);
            Runs.Add(tracked);
            _current = tracked;
            if (Runs.Count > 30)
            {
                Runs.RemoveAll(t => t.Handled);
            }
        }
    }

    private static Tracked? Find(string? runId)
    {
        if (string.IsNullOrEmpty(runId))
        {
            return null;
        }

        lock (Sync)
        {
            return Runs.LastOrDefault(t => t.Run.RunId == runId);
        }
    }

    private static void Fatigue(ScriptContext ctx, DateTimeOffset now)
    {
        var afk = Avatar.IsAfk;
        double value;
        lock (Sync)
        {
            var dt = (now - _lastTick).TotalSeconds;
            _lastTick = now;
            if (dt is < 0 or > 30)
            {
                dt = 0; // recarga, pausa longa: não conta
            }

            if (afk)
            {
                _activeSeconds = Math.Max(0, _activeSeconds - (dt * 5));
            }
            else if (!_resting)
            {
                _activeSeconds += dt;
            }

            value = _activeSeconds;
        }

        ctx.State.Set("ativoSegundos", value);
    }

    private static void Review(ScriptContext ctx, DateTimeOffset now)
    {
        List<Tracked> finished;
        lock (Sync)
        {
            finished = Runs.Where(t => !t.Handled && t.Run.IsFinished).ToList();
            foreach (var t in finished)
            {
                t.Handled = true;
            }
        }

        foreach (var t in finished)
        {
            Finished(ctx, t, now);
        }
    }

    private static void Finished(ScriptContext ctx, Tracked tracked, DateTimeOffset now)
    {
        var run = tracked.Run;
        var person = tracked.Choice.Person;
        var recipe = tracked.Choice.Recipe;
        var status = run.Status switch
        {
            PlanStatus.Succeeded => "deu certo",
            PlanStatus.Failed => "falhou",
            PlanStatus.Cancelled => "cancelado",
            _ => run.Status.ToString(),
        };
        ctx.Log.Info($"plano \"{run.Plan.Goal}\" {status}{(string.IsNullOrWhiteSpace(run.EndReason) ? string.Empty : $": {run.EndReason}")}.");

        if (recipe == Recipes.Greet && run.Status != PlanStatus.Cancelled)
        {
            Social.Greeted(person, now); // tentou: não acena de novo em seguida
        }

        if (run.Status == PlanStatus.Succeeded && recipe is Recipes.Greet or Recipes.Topic && person is not null
            && Social.HeardSince(person, run.StartedAt))
        {
            People.Talked(ctx, person);
            return;
        }

        if (run.Status != PlanStatus.Failed || person is null)
        {
            return;
        }

        var failed = run.History.LastOrDefault(h => h.Status == PlanStepStatus.Failed);
        if (failed is { Skill: "esperar" } && (failed.Reason ?? string.Empty).Contains("sem resposta", StringComparison.OrdinalIgnoreCase))
        {
            var count = Social.NoAnswer(person);
            ctx.Log.Info($"{person} não respondeu ({count}× nesta sessão; o limite é {Utility.MaxAttempts}).");
            if (count >= Utility.MaxAttempts)
            {
                Social.NeedSpace(person);
            }
        }

        if (run.Revisions.Any(r => r.Verdict == PlanRevisionKinds.GiveUp) && Social.IsPresent(person, now))
        {
            ctx.Log.Info($"o nível 4 desistiu do plano com {person} ainda aqui: dar espaço.");
            Social.NeedSpace(person);
        }
    }

    private static void MaybeSwitch(ScriptContext ctx, PlanRun active, IReadOnlyList<Choice> choices, DateTimeOffset now)
    {
        Tracked? current;
        lock (Sync)
        {
            current = _current;
        }

        if (current is null || !ReferenceEquals(current.Run, active) || choices.Count == 0 || now - active.StartedAt < MinPlanTime)
        {
            return;
        }

        var best = choices[0];
        var running = current.Choice;
        if (best.Need == running.Need && Same(best.Person, running.Person))
        {
            return;
        }

        // Quem pediu algo é atendido até o fim (só o respeito interrompe); uma conversa só é interrompida pelo respeito.
        if ((active.Order is not null || running.Need is Need.Social or Need.Respect) && best.Need != Need.Respect)
        {
            return;
        }

        var score = running.Recipe == "ia" ? 10 : Utility.ScoreOf(choices, running.Need, running.Person);
        if (best.Score < score + SwitchMargin)
        {
            return;
        }

        ctx.Log.Info($"troca de plano: {best.Label} passou {Utility.NeedName(running.Need)} ({score:0.0}) — {best.Why}.");
        Start(ctx, best); // o plano novo cancela o atual
    }

    private static bool IsTie(IReadOnlyList<Choice> choices) =>
        choices.Count >= 2
        && choices[1].Score >= TieFloor
        && choices[0].Score - choices[1].Score < TieMargin
        && (choices[0].Need != choices[1].Need || !Same(choices[0].Person, choices[1].Person));

    private static bool AskBrain(ScriptContext ctx, IReadOnlyList<Choice> choices, DateTimeOffset now)
    {
        if (!ctx.Brains.IsRunning(Anfitriao.BrainName))
        {
            return false;
        }

        var options = choices.Take(2).ToList();
        lock (Sync)
        {
            if (now - _tieAsked < TieCooldown)
            {
                return false;
            }

            _tie = options;
            _tieAsked = now;
        }

        Inbox.RequestChoice(options);
        ctx.Log.Info($"empate: {string.Join(" × ", options.Select(o => o.Label))} — começo pela primeira e a IA escolhe (se for a outra, troco).");
        ctx.Brains.Wake(Anfitriao.BrainName, "empate");
        return true;
    }

    private static void Idle(ScriptContext ctx, IReadOnlyList<Choice> choices)
    {
        var why = choices.Count == 0
            ? "nada a fazer"
            : $"nada vale um plano (melhor: {choices[0].Label}, {choices[0].Why})";
        lock (Sync)
        {
            if (_idle == why)
            {
                return;
            }

            _idle = why;
        }

        ctx.Log.Info($"parado, observando: {why}.");
    }

    private static PlanStep ComposeStep(int index, string skill, string? description, string? text, double? number, string? target, string? person)
    {
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        var who = person ?? Social.Someone;
        var aim = (target ?? string.Empty).Trim().ToLowerInvariant();
        switch (skill)
        {
            case "andar":
                args["passos"] = Math.Clamp((int)Math.Round(number ?? 2), 1, 8);
                args["checar"] = true;
                break;
            case "virar":
                if (aim is "interessante" or "gente" or "esquerda" or "direita" or "atras" or "atrás" or "pessoa")
                {
                    args["para"] = aim == "atrás" ? "atras" : aim;
                }
                else
                {
                    args["graus"] = Math.Clamp(number ?? 90, -180, 180);
                }

                break;
            case "pular":
                args["vezes"] = Math.Clamp((int)Math.Round(number ?? 1), 1, 3);
                break;
            case "falar":
                if (!string.IsNullOrWhiteSpace(text))
                {
                    args["texto"] = text.Trim();
                }
                else
                {
                    args["gerar"] = Lines.Topic;
                }

                args["pessoa"] = string.IsNullOrWhiteSpace(target) ? who : target.Trim();
                break;
            case "gesto":
                args["nome"] = string.IsNullOrWhiteSpace(text) ? "acenar" : text.Trim();
                args["segundos"] = Math.Clamp(number ?? 3, 1, 10);
                break;
            case "esperar":
                args["segundos"] = Math.Clamp(number ?? 5, 1, 120);
                if (aim is "resposta" or "gente")
                {
                    args["ate"] = aim;
                    args["pessoa"] = who;
                }

                break;
            case "descansar":
                args["segundos"] = Math.Clamp(number ?? 60, 10, 600);
                break;
        }

        var label = string.IsNullOrWhiteSpace(description) ? skill : description.ReplaceLineEndings(" ").Trim();
        return new PlanStep($"passo{index}", skill, args, label, Timeout: TimeSpan.FromMinutes(skill == "descansar" ? 11 : 2));
    }

    private static Need NeedOf(string recipe) => recipe switch
    {
        Recipes.Explore => Need.Exploration,
        Recipes.Rest => Need.Rest,
        Recipes.GiveSpace => Need.Respect,
        _ => Need.Social,
    };

    private static string RecipeName(string? recipe)
    {
        var name = (recipe ?? string.Empty).Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        return name.Replace("ç", "c", StringComparison.Ordinal).Replace("ã", "a", StringComparison.Ordinal);
    }

    private static bool Same(string? a, string? b) =>
        (Social.IsSomeone(a) && Social.IsSomeone(b)) || string.Equals(Social.Clean(a), Social.Clean(b), StringComparison.OrdinalIgnoreCase);

    private static void Warn(ScriptContext ctx, string message)
    {
        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (now - _lastWarn < TimeSpan.FromMinutes(1))
            {
                return;
            }

            _lastWarn = now;
        }

        ctx.Log.Warn(message);
    }
}
