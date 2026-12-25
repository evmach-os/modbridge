// PartnerPlans — os PLANOS do parceiro (proposta NIVEL-4-E-PLANOS §9): qual receita atende cada pedido, como começar um
// plano, o que ele fala no começo e no fim e — na versão com IA — o nível 4 ("refletir").
//
// PLANO = uma sequência de passos com as habilidades do parceiro (Compartilhado/PartnerSkills.cs). O ModBridge roda os
// passos em ordem (ctx.Plans): pula o que já está feito ("pular_se"), confere o resultado ("pronto_quando"), tenta as
// alternativas — a reserva é sempre o "obter" do mod, que faz tudo sozinho — e mostra o plano no Studio (aba "Planos").
// As RECEITAS ficam em Planos/<jogo>/*.json (editáveis no Studio; no nativo vinculado, "tornar seu" para editar) e só
// valem no jogo da pasta (Compartilhado/PartnerGame.cs, OwnsRecipe; uma receita direto em Planos/ vale em todos):
//   Planos/minecraft/: obter_ferro, obter_madeira, obter_pedra, obter_carvao, fazer_tochas, abrigo_noturno;
//   Planos/skyrim/:    curar_dono, saquear_e_voltar, abrir_passagem, vigiar_acampamento, vasculhar_bau.
// Quem começa um plano é a ação "plano" (Acoes/Assincronas/CarryOutPlan.cs): é uma TAREFA como as outras (Partner.Errands
// — o cérebro do corpo não a atropela, "!parar"/"para" a cancelam e o jogo para junto). Ela fala ao começar ("Vou fazer:
// conseguir 3 de ferro — juntar madeira, ...") e no fim (o resultado), sem repetir o que o nível 4 já disse.
// PENSAR (Think): sem receita SUA, ele monta o plano de trás para frente com o que carrega ("quero ferro → picareta de
// pedra, tenho? não → pedra..."), pelo planejador do host (GoalPlanner). Plano comprido (5 passos de trabalho ou mais) é
// explicado e PERGUNTADO antes ("... Posso ir?" — ConfirmAsync/TryAnswer); sem resposta em 40 s, ele vai.
// Quem pede um plano:
// - o chat: "!obter ferro 3" (recurso com receita vira plano; sem receita, a tarefa "obter" de sempre) e "!plano
//   <receita> [n]" ("!plano" sozinho lista as receitas);
// - na versão com IA, o cérebro (Cerebros/PartnerMind.cs): o pedido de recurso com receita ("procura ferro", "pega 6
//   madeiras"), "faz tochas" e a ferramenta fazer_plano(objetivo, quantidade) — receita pelos apelidos; sem receita, a
//   IA compõe os passos com as habilidades (Compartilhado/PartnerPlanner.cs). parar_tarefa() larga o plano.
// NÍVEL 4 (só com IA; opção "reflexao", padrão ligada): de vez em quando a IA confere se o plano está dando certo (5 s
// depois de aceitar a ordem, passo parado ~15 s ou falhando, a cada ~60 s em tarefa longa, depois de cada luta) e decide
// seguir, reforçar, ajustar, replanejar, desistir ou perguntar. O que ela manda dizer passa por SayReflectionAsync (sem
// repetir a mesma frase); uma PERGUNTA deixa o plano esperando: a próxima mensagem do dono com "sim"/"não" responde
// (TryAnswer → run.Answer). As LIÇÕES que ela tira ficam na memória global ("Parceiro", tipo "licao") e entram no
// pedido do nível 3 (a conversa) e do nível 4.

/// <summary>De onde veio um plano: o pedido (texto), quem pediu e o que o parceiro respondeu ao aceitar.</summary>
/// <param name="Text">O pedido original ("pega 3 de ferro pra mim", "!obter ferro 3").</param>
/// <param name="From">Quem pediu (nome).</param>
/// <param name="Said">O que ele respondeu (nulo = ainda não se sabe).</param>
public sealed record PlanOrder(string? Text, string? From, string? Said = null);

public static class PartnerPlans
{
    /// <summary>A ação que roda um plano (Acoes/Assincronas/CarryOutPlan.cs).</summary>
    public const string PlanAction = "plano";

    /// <summary>O agente dos planos: o nome do cérebro de IA ("parceiro" — Cerebros/PartnerMind.cs), que faz o nível 4.</summary>
    public const string Agent = "parceiro";

    /// <summary>A opção do nível 4 (só no nativo com IA; bool, padrão sim).</summary>
    public const string ReflectionKey = "reflexao";

    /// <summary>Receitas que o nativo conhece pelo nome (as JSON de Planos/; o jogador pode criar outras).</summary>
    public const string TorchRecipe = "fazer_tochas";

    public const string ShelterRecipe = "abrigo_noturno";

    // Recurso do "obter" (alvo do protocolo) → receita e quantidade padrão.
    private static readonly (string Target, string Recipe, int Count)[] ObtainRecipes =
    [
        ("iron", "obter_ferro", 3),
        ("wood", "obter_madeira", 8),
        ("stone", "obter_pedra", 8),
        ("coal", "obter_carvao", 5),
    ];

    // "faz um abrigo pra noite", "um lugar seguro pra dormir".
    private static readonly string[] ShelterWords =
    [
        "abrigo", "abrigo noturno", "abrigo pra noite", "abrigo para a noite", "abrigo para noite", "esconderijo", "toca",
        "bunker", "buraco pra dormir", "buraco para dormir", "lugar pra dormir", "lugar seguro", "passar a noite",
    ];

    // Verbos que podem vir antes do objetivo ("conseguir 3 de ferro", "fazer tochas").
    private static readonly string[] GoalVerbs =
    [
        "obter", "conseguir", "pegar", "buscar", "juntar", "coletar", "arrumar", "trazer", "minerar", "procurar", "achar",
        "fazer", "fabricar", "montar", "criar", "preparar",
    ];

    /// <summary>Uma frase do nível 4 igual não se repete antes disto.</summary>
    private static readonly TimeSpan RepeatAfter = TimeSpan.FromSeconds(60);

    /// <summary>O nível 4 falou desta execução há menos que isto: a fala do fim não repete (ex.: "desistir").</summary>
    private static readonly TimeSpan ReflectionCovers = TimeSpan.FromSeconds(45);

    private static readonly object Sync = new();
    private static bool _quiet;
    private static string? _lastSaid;
    private static string? _lastSaidRun;
    private static DateTimeOffset _lastSaidAt = DateTimeOffset.MinValue;

    /// <summary>O plano em andamento é da autonomia (narra só as etapas importantes)?</summary>
    public static bool Quiet
    {
        get
        {
            lock (Sync)
            {
                return _quiet;
            }
        }

        set
        {
            lock (Sync)
            {
                _quiet = value;
            }
        }
    }

    /// <summary>Avisado no fim de cada plano: o plano, como terminou, quem pediu (nulo = ninguém) e por que falhou.</summary>
    public static Action<ScriptContext, Plan, PlanStatus, string?, string?>? Ended { get; set; }

    // ------------------------------------------------------------------ receitas

    /// <summary>A receita existe (e é válida) neste projeto?</summary>
    public static bool HasRecipe(ScriptContext ctx, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        try
        {
            return ctx.Plans.Recipes.Any(r => r.Name == name && r.Error is null && PartnerGame.OwnsRecipe(r.Path));
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    // Uma receita SUA manda. A de fábrica (marcada com RECEITA-DE-FABRICA no arquivo) dá a vez ao plano pensado na hora
    // (Think), que parte do que ele carrega; ela continua valendo pelo nome ("!plano obter_ferro").
    private static bool UseRecipe(ScriptContext ctx, string? name) => HasRecipe(ctx, name) && (!CanThink(ctx) || !IsFactory(ctx, name!));

    private static bool IsFactory(ScriptContext ctx, string name)
    {
        try
        {
            return ctx.Plans.Recipes.FirstOrDefault(r => r.Name == name)?.Path is { } path
                && System.IO.File.ReadLines(path).Take(5).Any(l => l.Contains("RECEITA-DE-FABRICA", StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ pensar de trás para frente

    /// <summary>Um plano com pelo menos isto de passos de trabalho é explicado e PERGUNTADO ao dono antes de começar.</summary>
    private const int ComplexSteps = 5;

    /// <summary>Quanto espera o "sim"/"não" antes de ir assim mesmo (foi o dono que pediu).</summary>
    private static readonly TimeSpan AnswerWait = TimeSpan.FromSeconds(40);

    private static readonly string[] SmallSkills = ["seguir", "falar", "esperar", "equipar", "entregar", "ir_ate"];

    private static TaskCompletionSource<bool>? _confirm;

    /// <summary>Dá para planejar aqui (Minecraft com blocos, cavar, fabricar e o inventário dele)?</summary>
    public static bool CanThink(ScriptContext ctx) =>
        PartnerGame.IsMinecraft
        && Partner.Gear is not null
        && VoxelGame.For(ctx.Session).Goals is not null
        && ctx.Session.Capabilities.HasAll(CapabilityNames.WorldBlocks, CapabilityNames.CompanionDig, CapabilityNames.CompanionCraft);

    /// <summary>
    /// PENSA um plano de trás para frente para conseguir algo a partir do que ele carrega ("ferro → picareta de pedra, tenho?
    /// não → pedra e gravetos, tenho? não → picareta de madeira → madeira"): o planejador do host (GoalPlanner) faz a conta e
    /// cada etapa vira um passo "conseguir". Nulo = não sabe de onde sai, ou é coisa de um passo só (a tarefa simples basta).
    /// </summary>
    /// <param name="ctx">O contexto.</param>
    /// <param name="item">Um material ("ferro") ou o ID de um item.</param>
    /// <param name="count">Quantos.</param>
    /// <param name="more">Verdadeiro = a mais do que já tem (fabricar); falso = ficar com pelo menos isso (obter).</param>
    /// <param name="bring">Leva e solta no pé do dono no fim (senão, só volta para perto).</param>
    public static Plan? Think(ScriptContext ctx, string item, int count, bool more, bool bring)
    {
        if (!CanThink(ctx) || Partner.Gear is not { } gear || VoxelGame.For(ctx.Session).Goals is not { } goals || !goals.Knows(item))
        {
            return null;
        }

        var key = goals.KeyOf(item);
        var want = Math.Clamp(count, 1, 64) + (more ? goals.Count(gear, key) : 0);
        var thought = goals.Plan(gear, key, want);
        var visible = thought.Visible.ToList();
        if (!thought.Ok || visible.Count <= 1)
        {
            return null;
        }

        var steps = new List<PlanStep>();
        foreach (var s in visible)
        {
            var id = $"minecraft:{s.Item}";
            var what = s.Kind switch
            {
                GoalStepKind.Gather when s.Item == "log" => $"Juntar {s.Count} de madeira",
                GoalStepKind.Gather => $"Minerar {s.Count} de {goals.Label(s.Item)}",
                GoalStepKind.Smelt => $"Fundir {s.Count} de {goals.Label(goals.Recipes[s.Item].Needs[0].Item)}",
                _ => s.Count > 1 ? $"Fazer {s.Count} de {PartnerGear.ItemName(id)}" : $"Fazer {PartnerGear.WithArticle(id)}",
            };

            // Ganhou uma picareta igual ou melhor no meio do caminho? Não precisa fazer esta.
            var skip = s.Item != key && s.Item.EndsWith("_pickaxe", StringComparison.Ordinal)
                ? new[] { $"picareta:{s.Item[..^"_pickaxe".Length]}" }
                : null;
            steps.Add(new PlanStep(
                $"{steps.Count + 1}_{s.Item}",
                "conseguir",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["item"] = s.Item, ["quantidade"] = s.Total },
                what,
                SkipIf: skip,
                Timeout: TimeSpan.FromMinutes(15)));
        }

        var goal = goals.Label(key);
        steps.Add(bring && goals.Sources.TryGetValue(key, out var source)
            ? new PlanStep(
                "levar",
                "obter",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["alvo"] = source.Word, ["quantidade"] = count, ["entregar"] = true },
                "Levar até você",
                Timeout: TimeSpan.FromMinutes(5))
            : new PlanStep("voltar", "seguir", new Dictionary<string, object?>(StringComparer.Ordinal), "Voltar para perto de você", ["perto_do_dono"], Timeout: TimeSpan.FromMinutes(3)));
        return new Plan(string.Empty, count > 1 ? $"Conseguir {count} de {goal}" : $"Conseguir {goal}", steps, PlanOrigins.Recipe);
    }

    /// <summary>
    /// "Faz uma picareta de ferro", "!fabricar tocha 8": com material na mochila, a tarefa "fabricar" de sempre; faltando
    /// coisa que ele tem de buscar, o plano pensado (ou a sua receita).
    /// </summary>
    public static (string Action, ActionArgs Args) ForCraft(ScriptContext ctx, string item, int count, PlanOrder? order)
    {
        if (PartnerTasks.CraftItemFor(item, Partner.Gear) is { } craft)
        {
            if (RecipeForCraft(ctx, craft.Id) is { } recipe)
            {
                return (PlanAction, RecipeAction(recipe, count, order));
            }

            if (Think(ctx, craft.Id, count, more: true, bring: false) is { } plan)
            {
                return (PlanAction, PlanActionArgs(plan, order));
            }
        }

        return (Partner.CraftAction, ActionArgs.Of(("item", item), ("quantidade", count)));
    }

    /// <summary>
    /// Plano comprido (<see cref="ComplexSteps"/> passos de trabalho ou mais)? Explica em uma frase e espera o "sim"/"não" do
    /// dono. Falso = ele disse não. Sem resposta em 40 s, vai assim mesmo: foi o dono que pediu.
    /// </summary>
    public static async Task<bool> ConfirmAsync(ScriptContext ctx, string id, Plan plan, CancellationToken ct)
    {
        var pending = plan.Steps.Where(s => !PartnerSkills.WouldSkip(ctx, s) && !SmallSkills.Contains(s.Skill) && s.Id != "levar")
            .Select(s => Lower(s.Description)).ToList();
        var shown = pending.Take(5).ToList();
        var more = pending.Count > shown.Count ? $" e mais {pending.Count - shown.Count} coisas" : string.Empty;
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (Sync)
        {
            _confirm = answer;
        }

        try
        {
            var question = $"Pra {Lower(plan.Goal)}, preciso: {Join(shown)}{more}. Vai demorar um pouco. Posso ir?";
            ctx.Log.Info($"plano comprido, perguntando: {question}");
            await PartnerTalk.SayAsync(ctx, id, question, ct);
            var done = await Task.WhenAny(answer.Task, Task.Delay(AnswerWait, ct));
            ct.ThrowIfCancellationRequested();
            if (done == answer.Task)
            {
                return await answer.Task;
            }

            ctx.Log.Info("sem resposta ao plano: vai assim mesmo.");
            await PartnerTalk.SayAsync(ctx, id, "Vou indo, então. Se precisar de mim, é só chamar.", ct);
            return true;
        }
        finally
        {
            lock (Sync)
            {
                if (ReferenceEquals(_confirm, answer))
                {
                    _confirm = null;
                }
            }
        }
    }

    /// <summary>O plano é comprido o bastante para perguntar antes?</summary>
    public static bool IsComplex(ScriptContext ctx, Plan plan) =>
        plan.Steps.Count(s => !SmallSkills.Contains(s.Skill) && s.Id != "levar" && !PartnerSkills.WouldSkip(ctx, s)) >= ComplexSteps;

    /// <summary>Outra ordem chegou com a pergunta no ar: ela vale como "não" (sem falar nada).</summary>
    public static bool DropQuestion()
    {
        lock (Sync)
        {
            return _confirm?.TrySetResult(false) ?? false;
        }
    }

    /// <summary>As receitas válidas, pelo nome.</summary>
    public static IReadOnlyList<string> RecipeNames(ScriptContext ctx)
    {
        try
        {
            return ctx.Plans.Recipes.Where(r => r.Error is null && PartnerGame.OwnsRecipe(r.Path)).Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        }
        catch (InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>A receita de um recurso do "obter" ("ferro" → obter_ferro), se existir; nulo = sem receita.</summary>
    public static string? RecipeForObtain(ScriptContext ctx, string? target)
    {
        var wanted = PartnerTasks.ObtainTargetFor(target)?.Target;
        var recipe = ObtainRecipes.FirstOrDefault(r => r.Target == wanted).Recipe;
        return UseRecipe(ctx, recipe) ? recipe : null;
    }

    /// <summary>A receita de um item a fabricar (tocha → fazer_tochas), se existir; nulo = sem receita.</summary>
    public static string? RecipeForCraft(ScriptContext ctx, string? itemId) =>
        itemId == "minecraft:torch" && UseRecipe(ctx, TorchRecipe) ? TorchRecipe : null;

    /// <summary>
    /// A receita que atende um objetivo em palavras: o nome dela ("obter_ferro"), o abrigo ("abrigo pra noite"), um
    /// recurso ("ferro", "3 de ferro", "conseguir madeira") ou "tochas". Devolve a receita e a quantidade (a pedida ou a
    /// padrão da receita); nulo = nenhuma (aí a IA compõe).
    /// </summary>
    public static (string Recipe, int Count)? RecipeFor(ScriptContext ctx, string? goal, int? count)
    {
        var (what, said) = PartnerGear.SplitCount(goal);
        var n = count is > 0 ? count : said;
        var plain = PartnerGear.Plain(what);
        if (plain.Length == 0)
        {
            return null;
        }

        var asName = plain.Replace(' ', '_');
        if (HasRecipe(ctx, asName))
        {
            return (asName, Math.Clamp(n ?? DefaultCount(asName), 1, 64));
        }

        if (ShelterWords.Any(w => plain.Contains(w, StringComparison.Ordinal)) && HasRecipe(ctx, ShelterRecipe))
        {
            return (ShelterRecipe, 1);
        }

        var words = plain.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && GoalVerbs.Contains(words[0]))
        {
            words.RemoveAt(0);
        }

        var rest = string.Join(' ', words);
        var (thing, inner) = PartnerGear.SplitCount(rest);
        n ??= inner;
        if (RecipeForObtain(ctx, thing) is { } obtain)
        {
            return (obtain, Math.Clamp(n ?? DefaultCount(obtain), 1, 64));
        }

        if (PartnerTasks.CraftItemFor(thing, Partner.Gear) is { } craft && RecipeForCraft(ctx, craft.Id) is { } made)
        {
            return (made, Math.Clamp(n ?? DefaultCount(made), 1, 64));
        }

        return null;
    }

    /// <summary>
    /// A tarefa (plano pensado ou, sendo um passo só, "obter"/"fabricar") para um objetivo em palavras ("conseguir ferro", "fazer uma picareta de ferro", "3 de cobre"), só
    /// quando é um material ou item que ele conhece pelo nome. Nulo = não é (aí a IA compõe).
    /// </summary>
    public static (string Action, ActionArgs Args)? ForGoal(ScriptContext ctx, string? goal, int? count, PlanOrder? order)
    {
        var (what, said) = PartnerGear.SplitCount(goal);
        var words = PartnerGear.Plain(what).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && GoalVerbs.Contains(words[0]))
        {
            words.RemoveAt(0);
        }

        var (thing, inner) = PartnerGear.SplitCount(string.Join(' ', words));
        var n = Math.Clamp(count is > 0 ? count.Value : said ?? inner ?? 1, 1, 64);
        if (PartnerTasks.IsObtainAlias(thing))
        {
            return ForObtain(ctx, PartnerTasks.ObtainTargetFor(thing)!.Target, n, order);
        }

        return PartnerTasks.IsCraftAlias(thing) ? ForCraft(ctx, thing, n, order) : null;
    }

    /// <summary>A quantidade padrão de uma receita do nativo (3 de ferro, 8 de madeira, 8 tochas...; outras: 1).</summary>
    public static int DefaultCount(string recipe)
    {
        if (recipe == TorchRecipe)
        {
            return 8;
        }

        var n = ObtainRecipes.FirstOrDefault(r => r.Recipe == recipe).Count;
        return n > 0 ? n : 1;
    }

    /// <summary>
    /// Os argumentos de uma receita ({quantidade} e, nas tochas, {carvao} = 1 carvão a cada 4 tochas — o "{arg}" das
    /// receitas JSON é trocado por estes).
    /// </summary>
    public static ActionArgs RecipeArgs(string recipe, int count)
    {
        var n = Math.Clamp(count, 1, 64);
        var args = ActionArgs.Of(("quantidade", n));
        return recipe == TorchRecipe ? args.With("carvao", (n + 3) / 4) : args;
    }

    /// <summary>Os argumentos da ação "plano" para uma receita.</summary>
    public static ActionArgs RecipeAction(string recipe, int count, PlanOrder? order, bool announce = true, bool autonomous = false) =>
        WithOrder(RecipeArgs(recipe, count).With("receita", recipe), order).With("avisar", announce).With("autonoma", autonomous);

    /// <summary>Os argumentos da ação "plano" para um plano já montado (o da IA).</summary>
    public static ActionArgs PlanActionArgs(Plan plan, PlanOrder? order, bool announce = true) =>
        WithOrder(ActionArgs.Of(("plano", plan)), order).With("avisar", announce);

    /// <summary>
    /// "!obter ferro 3": com uma receita sua, ela; senão o plano pensado de trás para frente; coisa de um passo só (já tem a
    /// ferramenta), a tarefa "obter" de sempre.
    /// </summary>
    public static (string Action, ActionArgs Args) ForObtain(ScriptContext ctx, string target, int count, PlanOrder? order) =>
        RecipeForObtain(ctx, target) is { } recipe
            ? (PlanAction, RecipeAction(recipe, count, order))
            : PartnerTasks.ObtainTargetFor(target) is { } wanted && Think(ctx, wanted.Target, count, more: false, bring: true) is { } plan
                ? (PlanAction, PlanActionArgs(plan, order))
                : (Partner.ObtainAction, ActionArgs.Of(("alvo", target), ("quantidade", count)));

    /// <summary>"!plano obter_ferro 3", "!plano tochas 16", "!plano abrigo": os argumentos da ação "plano", ou nulo (não achei a receita).</summary>
    public static ActionArgs? FromCommand(ScriptContext ctx, string rest, PlanOrder order) =>
        RecipeFor(ctx, rest, null) is { } found ? RecipeAction(found.Recipe, found.Count, order) : null;

    /// <summary>A fala com as receitas ("Receitas: ... Ex.: !plano obter_ferro 3"); <paramref name="asked"/> = a que não achou.</summary>
    public static string RecipesLine(ScriptContext ctx, string? asked = null)
    {
        var names = RecipeNames(ctx);
        var unknown = string.IsNullOrWhiteSpace(asked) ? string.Empty : $"Não conheço a receita \"{asked.Trim()}\". ";
        return names.Count == 0
            ? $"{unknown}Não tenho receitas de plano aqui (a pasta Planos/ está vazia?)."
            : $"{unknown}Receitas: {string.Join(", ", names)}. Ex.: !plano {names[0]} 3.";
    }

    /// <summary>
    /// O resumo de uma receita para a IA e o log: "seguir o plano "obter_ferro" (conseguir 3 de ferro: juntar madeira, ...)".
    /// </summary>
    public static string Outline(ScriptContext ctx, string recipe, int count)
    {
        try
        {
            var plan = ctx.Plans.BuildRecipe(recipe, RecipeArgs(recipe, count));
            return $"seguir o plano \"{recipe}\" ({Outline(ctx, plan)})";
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        {
            return $"seguir o plano \"{recipe}\"";
        }
    }

    /// <summary>"conseguir 3 de ferro: juntar madeira, fazer a mesa e mais 4" (os passos que não seriam pulados agora).</summary>
    public static string Outline(ScriptContext ctx, Plan plan)
    {
        var pending = Pending(ctx, plan);
        if (pending.Count == 0)
        {
            return Lower(plan.Goal);
        }

        var shown = pending.Take(4).ToList();
        var more = pending.Count > shown.Count ? $" e mais {pending.Count - shown.Count}" : string.Empty;
        return $"{Lower(plan.Goal)}: {Join(shown)}{more}";
    }

    // ------------------------------------------------------------------ falas do plano

    /// <summary>A fala do começo: "Vou fazer: conseguir 3 de ferro — juntar madeira, fazer a mesa, ... e mais 2."</summary>
    public static string StartLine(ScriptContext ctx, Plan plan)
    {
        var pending = Pending(ctx, plan);
        var goal = Lower(plan.Goal);
        if (pending.Count <= 1)
        {
            return $"Vou fazer: {goal}.";
        }

        var shown = pending.Take(4).ToList();
        var more = pending.Count > shown.Count ? $" e mais {pending.Count - shown.Count}" : string.Empty;
        return $"Vou fazer: {goal} — {Join(shown)}{more}.";
    }

    /// <summary>
    /// A fala do fim (nulo = calado): deu certo → "Pronto: conseguir 3 de ferro! Estou com ferro bruto x3."; falhou → o
    /// motivo do passo que falhou, a não ser que o nível 4 já tenha falado desta execução há pouco (desistir, a resposta
    /// "não"); cancelado → nada (quem cancelou já sabe).
    /// </summary>
    public static string? EndLine(PlanRun run, PlanStatus status)
    {
        var goal = Lower(run.Plan.Goal);
        var outcomes = PartnerSkills.OutcomesOf(run.RunId);
        switch (status)
        {
            case PlanStatus.Succeeded:
                if (run.History.Count > 0 && run.History.All(h => h.Status == PlanStepStatus.Skipped))
                {
                    return $"Já tava tudo pronto: {goal}.";
                }

                // O que ele obteve no último passo que "faz" algo (voltar, falar e esperar não contam).
                var last = outcomes.LastOrDefault(o => o.Skill is not ("seguir" or "falar" or "esperar" or "ir_ate"));
                return last is { Success: true, Items.Count: > 0 }
                    ? $"Pronto: {goal}. Tô com {PartnerGear.ListItems(last.Items)}."
                    : $"Pronto: {goal}.";

            case PlanStatus.Failed:
                if (ReflectionSpokeRecently(run.RunId))
                {
                    return null;
                }

                var failed = outcomes.LastOrDefault(o => !o.Success)?.Line
                             ?? run.History.LastOrDefault(h => h.Status == PlanStepStatus.Failed)?.Reason;
                return string.IsNullOrWhiteSpace(failed) ? $"Não consegui: {goal}." : $"Desisti de {goal}. {Sentence(failed)}";

            default:
                return null;
        }
    }

    // ------------------------------------------------------------------ nível 4 (refletir) — só com IA

    /// <summary>O nível 4 está ligado (opção "reflexao" declarada e ligada; sem a opção — o nativo sem IA —, não)?</summary>
    public static bool ReflectionEnabled(ScriptContext ctx) =>
        ctx.Options.Has(ReflectionKey) && ctx.Options.Get(ReflectionKey, true);

    /// <summary>
    /// As opções do nível 4 (nulo = desligado): os tempos padrão do ModBridge, o perfil de IA da opção "modelo" e as
    /// lições na memória global "Parceiro" (a mesma chave da memória dele, que não muda com o nome próprio).
    /// </summary>
    public static ReflectionOptions? Reflection(ScriptContext ctx, string? profile) =>
        ReflectionEnabled(ctx) ? new ReflectionOptions { Profile = profile, Character = Partner.MemoryName } : null;

    /// <summary>
    /// O estado agora, para o nível 4: mochila e mãos, vida, a distância do dono, dia ou noite, a etapa e os arredores
    /// curtos (relidos durante o plano — PartnerSkills.RefreshSelfAsync).
    /// </summary>
    public static string DescribeNow(ScriptContext ctx)
    {
        var parts = new List<string>
        {
            Partner.Gear is { } gear ? PartnerGear.Describe(gear) : "não sei o que carrego (sem companion.inventory)",
        };
        var (_, health, around) = PartnerSkills.Self;
        if (health is { } h)
        {
            parts.Add($"vida {Math.Round(h * 100):0}%");
        }

        if (!Partner.Armed)
        {
            parts.Add("sem arma");
        }

        var owner = Partner.OwnerName ?? "o dono";
        parts.Add(PartnerSkills.DistanceToOwner() is { } d ? $"{owner} está a {d:0} m" : $"não sei onde {owner} está");
        parts.Add(Partner.IsNight ? "é noite" : "é dia");
        if (Partner.GameDay is { } day)
        {
            parts.Add($"dia {day} do mundo");
        }

        var (task, step) = Partner.CurrentTask;
        if (task is not null)
        {
            parts.Add(step is null ? $"fazendo: {task}" : $"fazendo: {task} (etapa: {step})");
        }

        if (!string.IsNullOrWhiteSpace(around))
        {
            parts.Add($"arredores: {around}");
        }

        if (PartnerChronicle.DescribeNow(ctx) is { Length: > 0 } chronicle)
        {
            parts.Add(chronicle); // lugar, missões e falas (protocolo 1.9; no Minecraft, vazio)
        }

        return string.Join("; ", parts) + ".";
    }

    /// <summary>As lições do nível 4 (memória global, tipo "licao"), da mais nova para a mais velha; nulo = nenhuma.</summary>
    public static string? Lessons(ScriptContext ctx, int max = 8)
    {
        var lessons = ReflectionLessons.List(PartnerMemory.Global(ctx), max);
        return lessons.Count == 0 ? null : string.Join("; ", lessons.Select(l => l.Trim().TrimEnd('.', ';')));
    }

    /// <summary>
    /// Fala o que o nível 4 mandou (ajustar, replanejar, desistir, perguntar) — limpo e sem repetir a mesma frase em 60 s.
    /// Desligado (ou sem parceiro), não fala.
    /// </summary>
    public static async Task SayReflectionAsync(ScriptContext ctx, string? runId, string? text, CancellationToken ct)
    {
        var line = (text ?? string.Empty).Trim().Trim('"').Trim();
        if (line.Length == 0 || !line.Any(char.IsLetterOrDigit) || Partner.CompanionId is not { } id || Partner.PoweredOff)
        {
            return;
        }

        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (string.Equals(line, _lastSaid, StringComparison.OrdinalIgnoreCase) && now - _lastSaidAt < RepeatAfter)
            {
                return;
            }

            _lastSaid = line;
            _lastSaidRun = runId;
            _lastSaidAt = now;
        }

        ctx.Log.Info($"{Partner.Name} (nível 4): {line}");
        await PartnerTalk.SayAsync(ctx, id, line, ct);
    }

    /// <summary>
    /// O plano está esperando a resposta do dono (o nível 4 perguntou) e a mensagem é um "sim" ou um "não"? Então
    /// responde ao plano (run.Answer), confirma numa palavra e devolve verdadeiro (a mensagem não vira conversa).
    /// </summary>
    public static bool TryAnswer(ScriptContext ctx, string? message)
    {
        TaskCompletionSource<bool>? confirm;
        lock (Sync)
        {
            confirm = _confirm;
        }

        if (confirm is not null && YesOrNo(message) is { } go)
        {
            confirm.TrySetResult(go);
            ctx.Log.Info($"o dono respondeu \"{message}\" ({(go ? "sim" : "não")}) ao plano que propus.");
            if (Partner.CompanionId is { } me)
            {
                ctx.Fire(() => PartnerTalk.SayAsync(ctx, me, go ? "Beleza, tô indo." : "Tá bom, deixo pra lá.", ctx.CancellationToken), "resposta ao plano");
            }

            return true;
        }

        PlanRun? run;
        try
        {
            run = ctx.Plans.Active(Agent);
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        if (run is not { Status: PlanStatus.WaitingAnswer } || YesOrNo(message) is not { } yes)
        {
            return false;
        }

        run.Answer(yes);
        ctx.Log.Info($"o dono respondeu \"{message}\" ({(yes ? "sim" : "não")}) à pergunta do plano \"{run.Plan.Goal}\".");
        lock (Sync)
        {
            _lastSaidRun = run.RunId; // a fala do fim não repete o que o dono acabou de decidir
            _lastSaidAt = DateTimeOffset.UtcNow;
        }

        if (Partner.CompanionId is { } id)
        {
            ctx.Fire(() => PartnerTalk.SayAsync(ctx, id, yes ? "Combinado." : "Tá bom, deixo pra lá.", ctx.CancellationToken), "resposta ao plano");
        }

        return true;
    }

    /// <summary>"sim", "pode", "claro", "bora"... → verdadeiro; "não", "nem", "deixa pra lá"... → falso; outra coisa → nulo.</summary>
    public static bool? YesOrNo(string? message)
    {
        var plain = PartnerGear.Plain(PartnerNames.WithoutAddress((message ?? string.Empty).Trim(), Partner.Name));
        var words = plain.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim(',', '.', '!', '?', ';')).Where(w => w.Length > 0).ToList();
        if (words.Count is 0 or > 6)
        {
            return null;
        }

        var start = string.Join(' ', words.Take(3));
        if (words[0] is "nao" or "n" or "nem" or "negativo" or "nunca" || start.StartsWith("deixa pra la", StringComparison.Ordinal)
            || start.StartsWith("melhor nao", StringComparison.Ordinal) || start.StartsWith("esquece", StringComparison.Ordinal))
        {
            return false;
        }

        return words[0] is "sim" or "s" or "pode" or "claro" or "isso" or "ok" or "beleza" or "blz" or "bora" or "vai" or "quero"
            or "manda" or "positivo" or "uhum" or "aham" or "fechado" or "faz" or "certo" or "yes"
            ? true
            : null;
    }

    // ------------------------------------------------------------------ ajudantes

    /// <summary>O nome de quem pediu (o dono pelo nome do jogo, os outros pelo cache), ou nulo.</summary>
    public static string? Who(string? playerId) =>
        playerId is null ? null
        : playerId == Partner.OwnerId ? Partner.OwnerName ?? playerId
        : Partner.NameOf(playerId) ?? playerId;

    /// <summary>"Conseguir 3 de ferro." → "conseguir 3 de ferro".</summary>
    public static string Lower(string? text)
    {
        var line = (text ?? string.Empty).Trim().TrimEnd('.', '!');
        return line.Length == 0 ? line : char.ToLowerInvariant(line[0]) + line[1..];
    }

    /// <summary>"a", "a e b", "a, b e c".</summary>
    public static string Join(IReadOnlyList<string> items) => items.Count switch
    {
        0 => string.Empty,
        1 => items[0],
        _ => $"{string.Join(", ", items.Take(items.Count - 1))} e {items[^1]}",
    };

    // Os passos que não seriam pulados agora (pela descrição), para as falas.
    private static List<string> Pending(ScriptContext ctx, Plan plan) =>
        plan.Steps.Where(s => !PartnerSkills.WouldSkip(ctx, s)).Select(s => Lower(s.Description)).Where(s => s.Length > 0).ToList();

    private static ActionArgs WithOrder(ActionArgs args, PlanOrder? order) =>
        order is null ? args : args.With("pedido", order.Text).With("de", order.From).With("disse", order.Said);

    private static bool ReflectionSpokeRecently(string runId)
    {
        lock (Sync)
        {
            return _lastSaidRun == runId && DateTimeOffset.UtcNow - _lastSaidAt < ReflectionCovers;
        }
    }

    private static string Sentence(string text)
    {
        var line = text.Trim();
        if (line.Length == 0)
        {
            return line;
        }

        line = char.ToUpperInvariant(line[0]) + line[1..];
        return line[^1] is '.' or '!' or '?' ? line : line + ".";
    }
}
