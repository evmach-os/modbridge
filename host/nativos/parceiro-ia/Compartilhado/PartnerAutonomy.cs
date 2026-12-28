// PartnerAutonomy — o modo AUTÔNOMO (opção "iniciativa" = autônomo): ele sempre tem um objetivo em andamento e continua
// ouvindo o dono. A forma de decidir vem do exemplo 05-PlayerIA (pontos por necessidade); o corpo é o do parceiro.
//
// A cada 3 s o Principal chama CycleAsync. O CÓDIGO dá pontos (0 a 10) a cada objetivo possível agora; o maior vira um plano
// (Planos/ ou passos prontos) que roda na ação "tarefa-util". Sem a IA tudo isto funciona igual. A IA (Cerebros/PartnerMind.cs)
// analisa quando ele ganha um material novo e de tempos em tempos: escolhe outro objetivo ou cria um, e a decisão dela vale na
// hora. Os pontos são só o ponto de partida — e ele nunca fica parado esperando por ela.
//
// A MOCHILA VEM ANTES DA LISTA: o que já dá para fabricar com o que ele carrega (Compartilhado/PartnerChances.cs) passa na
// frente e interrompe o que ele fazia por conta própria.
//
// QUEM MANDA, em ordem: 1) o reflexo de combate; 2) o dono; 3) proteger o dono (socorro/cura); 4) o que ele prometeu;
// 5) as necessidades dele; 6) o objetivo do momento (o das Opções ou os que ele guardou); 7) curiosidade.
// - Uma ORDEM cancela a ação "tarefa-util" na hora (Partner.OwnerOrdered → OwnerCalled guarda o objetivo). Terminou o pedido,
//   ele fica "ficarDepois" segundos com o dono e volta: o objetivo guardado ganha pontos a mais SE ainda fizer sentido. Os
//   passos já feitos não se repetem (o plano parte do que ele carrega).
// - "Fica comigo" e "para" seguram a autonomia até o "pode ir".
// - Não fica indeciso: só troca por algo bem mais importante (atual × 1,25 + 1) e depois de 15 s; o que falhou pesa menos.
// - Fala pouco: avisa ao sair de perto (no máximo a cada 2 min) e quando termina algo que avisou.
//
// LIMITES: até "alcance" metros do dono; nada protegido, de construção ou perto da casa (PartnerGuard); com pouca vida ou sem
// arma não vai atrás de ferro, carvão nem caverna; no Skyrim só mexe no que o jogo diz que NÃO tem dono; no Minecraft com mais gente,
// desligado (opção "autonomoComOutros").

using ModBridge.Memory;

/// <summary>Um objetivo possível agora.</summary>
/// <param name="Key">A chave ("madeira"): falhas, histerese e a escolha da IA vão por ela.</param>
/// <param name="What">O que é, em poucas palavras ("Juntar 16 de madeira").</param>
/// <param name="Why">Por que agora.</param>
/// <param name="Score">Os pontos (0 a 10).</param>
/// <param name="Run">Faz; verdadeiro = deu certo.</param>
public sealed record PartnerGoal(string Key, string What, string Why, double Score, Func<ScriptContext, string, CancellationToken, Task<bool>> Run)
{
    /// <summary>O que ele diz ao começar (nulo = nada).</summary>
    public string? Announce { get; init; }

    /// <summary>O próximo passo, para o "Agora".</summary>
    public string? Next { get; init; }

    /// <summary>Tem perigo: só com vida e arma.</summary>
    public bool Risky { get; init; }

    /// <summary>Não espera o tempo de ficar com o dono nem a histerese.</summary>
    public bool Urgent { get; init; }

    /// <summary>Já tem tudo na mochila: passa na frente do que ele fazia por conta própria.</summary>
    public bool Ready { get; init; }

    /// <summary>Descansa por este tempo depois de dar certo.</summary>
    public TimeSpan Rest { get; init; }

    /// <summary>Até quantos metros do dono (0 = o alcance das Opções).</summary>
    public double Leash { get; init; }
}

/// <summary>Um objetivo que ele guardou para depois (fato "objetivos") ou prometeu (fato "promessas").</summary>
public sealed record SavedWish(string Texto, string Motivo, long? Dia, int Falhas = 0);

public static class PartnerAutonomy
{
    /// <summary>De quanto em quanto tempo ele decide.</summary>
    public static readonly TimeSpan DecideEvery = TimeSpan.FromSeconds(3);

    /// <summary>As ações do projeto por trás dos botões do Studio.</summary>
    public const string PauseAction = "pausar-autonomia";
    public const string ResumeAction = "liberar-autonomia";

    private const string WishesKey = "objetivos";
    private const string PromisesKey = "promessas";
    private const string DoneObjectiveKey = "objetivoFeito";
    private const string HeldState = "autonomiaSegura";

    private static readonly TimeSpan MinDwell = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan AskAgainAfter = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ThinkEvery = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan ThinkOnNewsAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ChoiceLasts = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan DecisionLasts = TimeSpan.FromMinutes(12);
    private const double DecisionScore = 7.6; // acima das necessidades; abaixo de promessa e do que já dá para fabricar
    private static readonly TimeSpan AnnounceEvery = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan OwnerNeedsEvery = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan OwnerStill = TimeSpan.FromSeconds(60);

    private static readonly object Sync = new();
    private static readonly Dictionary<string, List<DateTimeOffset>> Failures = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, DateTimeOffset> RestUntil = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Visited = new(StringComparer.Ordinal); // corpos e baús já mexidos
    private static PartnerGoal? _current;
    private static DateTimeOffset _startedAt;
    private static string? _saved; // interrompido pelo dono
    private static string? _said; // chave do objetivo que ele anunciou
    private static string? _chosen; // a escolha da IA
    private static DateTimeOffset _chosenAt;
    private static (string Key, DateTimeOffset At)? _decided; // o que a IA decidiu: os pontos da lista não o tiram disso
    private static IReadOnlySet<string> _thoughtAbout = new HashSet<string>(); // os materiais que a IA já analisou
    private static bool _held;
    private static bool _planOk;
    private static DateTimeOffset _busyAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _releasedAt = DateTimeOffset.UtcNow; // "pode ir": não espera mais
    private static DateTimeOffset _announcedAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _askedAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _exploredAt = DateTimeOffset.UtcNow;
    private static int _explored;
    private static Vec3? _ownerSpot;
    private static DateTimeOffset _ownerSpotAt = DateTimeOffset.UtcNow;
    private static IReadOnlyList<PartnerGoal> _options = [];
    private static (string What, string? Item, int Count, string Why)? _ownerNeeds;
    private static (string Id, string Label)? _corpse;
    private static (string Id, string Label)? _chest;

    /// <summary>O modo autônomo está escolhido?</summary>
    public static bool On(ScriptContext ctx) => PartnerOptions.Initiative(ctx) == PartnerInitiative.Autonomous;

    /// <summary>Ele está fazendo algo por conta própria agora?</summary>
    public static bool Working
    {
        get
        {
            lock (Sync)
            {
                return _current is not null;
            }
        }
    }

    /// <summary>No começo do projeto: as regras de proteção, o fim dos planos e o "fica comigo" que sobreviveu à recarga.</summary>
    public static void Start(ScriptContext ctx)
    {
        PartnerGuard.Load(ctx);
        PartnerTasks.Prepare = PartnerGuard.Prepare;
        PartnerPlans.Ended = PlanEnded;
        lock (Sync)
        {
            _held = ctx.State.Get(HeldState, false);
        }

        ctx.ShowNow(null);
    }

    // ------------------------------------------------------------------ o dono

    /// <summary>O dono mandou algo: guarda o que ele fazia (Partner.OwnerOrdered cancela a ação).</summary>
    public static void OwnerCalled()
    {
        lock (Sync)
        {
            _saved = _current?.Key ?? _saved;
            _busyAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>"Fica comigo", "para" (verdadeiro) ou "pode ir" (falso).</summary>
    public static void Hold(ScriptContext ctx, bool hold)
    {
        lock (Sync)
        {
            _held = hold;
            _releasedAt = hold ? _releasedAt : DateTimeOffset.UtcNow;
        }

        ctx.State.Set(HeldState, hold);
        if (hold)
        {
            ctx.Actions.Cancel(Partner.ChoreAction);
            Show(ctx, "Com você", "você pediu para eu ficar", "espero você dizer \"pode ir\"");
        }
    }

    /// <summary>
    /// Os comandos do modo: !comigo, !livre, !proteger [raio], !desproteger. Falso = não é daqui. O !parar chama só o
    /// <see cref="Hold"/>.
    /// </summary>
    public static async Task<bool> CommandAsync(ScriptContext ctx, string id, string command, string rest, CancellationToken ct)
    {
        switch (command)
        {
            case "!comigo":
                Hold(ctx, true);
                Partner.ChosenMode = PartnerState.Follow;
                Partner.CancelTasks(ctx);
                Partner.RequestFollow();
                await PartnerTalk.SayAsync(ctx, id, On(ctx) ? "Tô com você. Quando quiser, diz \"pode ir\"." : "Tô com você.", ct);
                return true;

            case "!livre":
                Hold(ctx, false);
                Partner.ChosenMode = PartnerState.Follow;
                await PartnerTalk.SayAsync(ctx, id, On(ctx) ? "Beleza, vou cuidar das minhas coisas. É só chamar." : "Beleza!", ct);
                return true;

            case "!proteger" when Partner.OwnerPosition is { } here:
                var radius = PartnerGuard.Protect(ctx, here, double.TryParse(rest.Split(' ')[0], out var r) ? r : 0);
                await PartnerTalk.SayAsync(ctx, id, $"Certo: não quebro nada a até {radius:0} blocos daqui.", ct);
                return true;

            case "!desproteger" when Partner.OwnerPosition is { } there:
                await PartnerTalk.SayAsync(ctx, id, PartnerGuard.Release(ctx, there) > 0 ? "Certo, aqui eu já posso mexer." : "Este lugar não estava protegido.", ct);
                return true;

            default:
                return false;
        }
    }

    // ------------------------------------------------------------------ decidir

    /// <summary>Uma decisão (o Principal chama a cada <see cref="DecideEvery"/>, já fora do reflexo e com o jogo sem segurar o corpo).</summary>
    public static async Task CycleAsync(ScriptContext ctx, EntityState companion, EntityState owner, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        TrackOwner(owner, now);
        PartnerGoal? current;
        bool held;
        DateTimeOffset startedAt;
        lock (Sync)
        {
            current = _current;
            held = _held;
            startedAt = _startedAt;
        }

        if (Blocked(ctx, owner, held) is { } blocked)
        {
            if (current is not null)
            {
                ctx.Actions.Cancel(Partner.ChoreAction);
            }

            Show(ctx, blocked.What, blocked.Why, held ? "espero você dizer \"pode ir\"" : null);
            return;
        }

        if (current is not null && ctx.Actions.IsRunning(Partner.ChoreAction))
        {
            var leash = current.Leash > 0 ? current.Leash : PartnerOptions.Reach(ctx) + 8;
            if (companion.DistanceTo(owner) > leash)
            {
                ctx.Log.Info($"autonomia: longe demais de você ({companion.DistanceTo(owner):0} m); largo \"{current.What}\" e volto.");
                Failed(current.Key);
                ctx.Actions.Cancel(Partner.ChoreAction);
                if (PartnerGame.IsMinecraft)
                {
                    ctx.Actions.Run(Partner.ComeAction, ActionArgs.Of(("avisar", false)));
                }

                return;
            }
        }
        else if (Partner.OnErrand(ctx) || ctx.Actions.IsRunning(Partner.CollectAction))
        {
            lock (Sync)
            {
                _busyAt = now;
            }

            Show(ctx, Partner.CurrentTask.Task is { } task ? Capital(task) : "O que você pediu", "você pediu", Saved(ctx));
            return;
        }

        if (PartnerControl.Fighting(ctx))
        {
            return;
        }

        await SenseAsync(ctx, companion, owner, ct);
        var goals = Rank(ctx, companion, owner);
        lock (Sync)
        {
            _options = goals;
            current = _current;
        }

        if (goals.Count == 0)
        {
            if (current is null)
            {
                Show(ctx, "Com você", "nada útil para fazer agora", null);
            }

            return;
        }

        var best = goals[0];
        var chosen = TakeChoice(goals);
        MaybeAskAi(ctx, goals, now);
        if (current is not null && ctx.Actions.IsRunning(Partner.ChoreAction))
        {
            var score = goals.FirstOrDefault(g => g.Key == current.Key)?.Score ?? current.Score;
            var change = chosen is not null && chosen.Key != current.Key && !current.Ready && !current.Urgent ? chosen
                : best.Key == current.Key ? null
                : best.Ready && !current.Ready && !current.Urgent ? best
                : best.Urgent && !current.Urgent ? best
                : now - startedAt >= MinDwell && best.Score > (score * 1.25) + 1 ? best : null;
            if (change is not null)
            {
                ctx.Log.Info($"autonomia: troco \"{current.What}\" por \"{change.What}\" ({change.Why}).");
                lock (Sync)
                {
                    (_chosen, _chosenAt) = (change.Key, now); // começa no próximo ciclo, com o corpo solto
                }

                ctx.Actions.Cancel(Partner.ChoreAction);
            }

            return;
        }

        // Depois de um pedido (ou de uma conversa), fica um pouco com o dono antes de voltar.
        DateTimeOffset busyAt;
        DateTimeOffset releasedAt;
        lock (Sync)
        {
            busyAt = _busyAt;
            releasedAt = _releasedAt;
        }

        var together = busyAt > Partner.LastOrderAt ? busyAt : Partner.LastOrderAt;
        if (!best.Urgent && together > releasedAt && now - together < PartnerOptions.StayAfter(ctx))
        {
            if (chosen is not null)
            {
                lock (Sync)
                {
                    (_chosen, _chosenAt) = (chosen.Key, now); // continua valendo quando ele se soltar
                }
            }

            Show(ctx, "Com você", "acabamos de nos falar", Saved(ctx) ?? best.What);
            return;
        }

        Begin(ctx, chosen ?? best, goals, now);
    }

    // Por que ele não pode decidir nada agora (nulo = pode).
    private static (string What, string Why)? Blocked(ScriptContext ctx, EntityState owner, bool held)
    {
        if (held)
        {
            return ("Com você", "você pediu para eu ficar");
        }

        if (PartnerGame.IsMinecraft && Partner.PlayerCount > 1 && !PartnerOptions.AutonomyWithOthers(ctx))
        {
            return ("Com você", "há outros jogadores no mundo (ligue \"Autônomo com outros jogadores\" nas Opções)");
        }

        if (Partner.PoweredOff || Partner.IsDead(owner))
        {
            return ("Esperando", Partner.PoweredOff ? "estou desligado" : "você caiu");
        }

        return Partner.ChosenMode != PartnerState.Follow ? (Capital(Partner.Describe(Partner.ChosenMode)), "você pediu")
            : Partner.Current != PartnerState.Follow ? (Capital(Partner.Describe(Partner.Current)), "cuidar de você vem antes")
            : null;
    }

    private static void Begin(ScriptContext ctx, PartnerGoal goal, IReadOnlyList<PartnerGoal> goals, DateTimeOffset now)
    {
        bool resumed;
        lock (Sync)
        {
            resumed = _saved == goal.Key;
            _saved = null;
            _current = goal;
            _startedAt = now;
        }

        ctx.Log.Info($"autonomia: {goal.What} — {goal.Why} ({string.Join(", ", goals.Take(4).Select(g => $"{g.Key} {g.Score:0.0}"))}){(resumed ? " [retomando]" : string.Empty)}.");
        Show(ctx, goal.What, goal.Why, goal.Next);
        ctx.Actions.Run(Partner.ChoreAction, ActionArgs.Of(("meta", goal.Key), ("retomando", resumed)));
    }

    /// <summary>Faz o objetivo escolhido (a ação "tarefa-util" chama).</summary>
    public static async Task CarryOutAsync(ScriptContext ctx, string id, bool resumed, CancellationToken ct)
    {
        PartnerGoal? goal;
        lock (Sync)
        {
            goal = _current;
        }

        if (goal is null)
        {
            return;
        }

        var ok = false;
        try
        {
            var speak = goal.Announce is not null && (goal.Urgent || DateTimeOffset.UtcNow - _announcedAt >= AnnounceEvery);
            _said = speak ? goal.Key : null;
            if (speak)
            {
                _announcedAt = DateTimeOffset.UtcNow;
                await PartnerTalk.SayAsync(ctx, id, resumed ? $"Voltando ao que eu fazia: {Uncapital(goal.What)}." : goal.Announce!, ct);
            }

            ok = await goal.Run(ctx, id, ct);
            ctx.Log.Info($"autonomia: \"{goal.What}\" {(ok ? "terminado" : "não deu certo")}.");
            if (ok)
            {
                Succeeded(ctx, goal);
            }
            else
            {
                Failed(goal.Key);
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Info($"autonomia: \"{goal.What}\" parou ({ex.Message}).");
            Failed(goal.Key);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Failed(goal.Key); // o jogo demorou a responder
        }
        finally
        {
            lock (Sync)
            {
                if (_current == goal)
                {
                    _current = null;
                }
            }
        }
    }

    // ------------------------------------------------------------------ os pontos

    private static List<PartnerGoal> Rank(ScriptContext ctx, EntityState companion, EntityState owner)
    {
        var health = Fraction(companion);
        var able = health >= 0.6 && Partner.Armed;
        var goals = new List<PartnerGoal>();
        AddCare(ctx, goals, companion, owner);
        AddWishes(ctx, goals);
        if (PartnerGame.IsMinecraft)
        {
            AddMinecraft(ctx, goals, health);
        }
        else if (PartnerGame.IsSkyrim)
        {
            AddSkyrim(ctx, goals);
        }

        AddLooking(ctx, goals);
        var now = DateTimeOffset.UtcNow;
        string? saved;
        string? decided;
        lock (Sync)
        {
            saved = _saved;
            decided = _decided is { } d && now - d.At < DecisionLasts ? d.Key : null;
        }

        return goals
            .Where(g => (able || !g.Risky) && (!RestUntil.TryGetValue(g.Key, out var until) || until <= now))
            .Select(g => g with { Score = Math.Round((g.Key == decided ? Math.Max(g.Score, DecisionScore) : g.Score + (g.Key == saved ? 2 : 0)) * Penalty(g.Key, now), 2) })
            .Where(g => g.Score > 0.5)
            .OrderByDescending(g => g.Urgent)
            .ThenByDescending(g => g.Score)
            .ToList();
    }

    // 3) proteger o dono.
    private static void AddCare(ScriptContext ctx, List<PartnerGoal> goals, EntityState companion, EntityState owner)
    {
        var life = Fraction(owner);
        if (life >= 0.6 || owner.MaxHealth <= 0)
        {
            return;
        }

        var far = companion.DistanceTo(owner);
        if (PartnerGame.IsSkyrim && SkyrimActs.HealAbility(ctx) is not null && far <= 24)
        {
            goals.Add(new("curar", "Curar você", $"sua vida está em {life * 100:0}%", 9.5, async (c, id, ct) => (await SkyrimActs.HealOwnerAsync(c, id, null, ct)).Success)
            {
                Urgent = true, Rest = TimeSpan.FromSeconds(8), Announce = "Calma, eu te curo!",
            });
        }
        else if (life < 0.4 && far > 12)
        {
            goals.Add(new("socorro", "Ir te ajudar", $"sua vida está em {life * 100:0}%", 9, ComeAsync) { Urgent = true, Rest = TimeSpan.FromSeconds(20), Announce = "Tô indo te ajudar!" });
        }
    }

    // 4) o que ele prometeu e 6) o objetivo do momento.
    private static void AddWishes(ScriptContext ctx, List<PartnerGoal> goals)
    {
        if (Read(ctx, PromisesKey).FirstOrDefault(CanDo) is { } promise)
        {
            goals.Add(new("promessa:" + promise.Texto, Capital(promise.Texto), "eu prometi", 8, (c, id, ct) => DoTextAsync(c, promise.Texto, deliver: true, ct)) { Announce = $"Não esqueci: vou {promise.Texto}.", Next = "levar até você" });
        }

        var objective = PartnerOptions.Objective(ctx);
        if (objective.Length > 0 && PartnerMemory.World(ctx).GetFact<string>(DoneObjectiveKey) != objective)
        {
            goals.Add(new("objetivo", Capital(objective), "é o objetivo que você escreveu nas Opções", 5, (c, id, ct) => DoTextAsync(c, objective, deliver: false, ct)) { Announce = $"Vou cuidar do objetivo: {Uncapital(objective)}." });
        }

        foreach (var wish in Read(ctx, WishesKey).Where(CanDo))
        {
            goals.Add(new("desejo:" + wish.Texto, Capital(wish.Texto), wish.Motivo, 4.4, (c, id, ct) => DoTextAsync(c, wish.Texto, deliver: false, ct)) { Announce = $"Vou {wish.Texto}." });
        }

        static bool CanDo(SavedWish w) => w.Falhas < 3;
    }

    // 5) as necessidades dele e 7) a curiosidade, no Minecraft.
    private static void AddMinecraft(ScriptContext ctx, List<PartnerGoal> goals, double health)
    {
        var caps = ctx.Session.Capabilities;
        if (_ownerNeeds is { } need && caps.Has(CapabilityNames.CompanionInventory))
        {
            goals.Add(new("levar:" + need.Item, need.What, need.Why, 5.5, (c, id, ct) => PlanAsync(c, need.What, false, ct, Step("entregar", need.What, 60, ("item", need.Item), ("quantidade", need.Count))))
            {
                Announce = $"{need.Why}: tô te levando.", Rest = TimeSpan.FromMinutes(5),
            });
        }

        if (caps.Has(CapabilityNames.CompanionControl))
        {
            goals.Add(new("recolher", "Recolher o que caiu no chão", "pode ter algo útil por perto", 2.6, CollectAsync) { Rest = TimeSpan.FromMinutes(4) });
        }

        if (Partner.IsNight)
        {
            goals.Add(new("vigiar", "Vigiar perto de você", "é noite", 4.3, async (c, id, ct) =>
            {
                await UsefulChore.WatchAsync(c, id, ct);
                return true;
            }) { Rest = TimeSpan.FromMinutes(3), Announce = "Tá escuro: vou ficar de olho em volta." });
        }

        if (!caps.HasAll(CapabilityNames.WorldBlocks, CapabilityNames.CompanionDig, CapabilityNames.CompanionCraft) || Partner.Gear is null)
        {
            return;
        }

        bool Has(string condition) => PartnerSkills.Test(ctx, condition);
        var out_ = Partner.IsNight ? 0.45 : 1; // de noite, juntar coisa na superfície pesa menos
        void Get(string key, string item, int count, string what, string why, double score, bool risky, string? next = null) =>
            goals.Add(new(key, what, why, score, (c, id, ct) => PlanAsync(c, what, key == _said, ct,
                Step("conseguir", what, 900, ("item", item), ("quantidade", count)),
                Step("seguir", "Voltar para perto de você", 180) with { SkipIf = ["perto_do_dono"] }))
            {
                Announce = $"Vou {Uncapital(what)}, já volto.", Risky = risky, Next = next ?? "voltar para perto de você",
            });

        // Com o que ele já carrega: vem antes da lista abaixo, que é só a ideia geral.
        foreach (var chance in PartnerChances.Find(VoxelGame.For(ctx.Session), Partner.Gear))
        {
            var item = chance.Item;
            var name = PartnerGear.ItemName($"minecraft:{item}");
            var what = $"Fazer {name}";
            goals.Add(new("fazer:" + item, what, "já tenho o material", chance.Score, async (c, id, ct) =>
            {
                var made = await PlanAsync(c, what, false, ct, Step("conseguir", what, 300, ("item", item), ("quantidade", 1)));
                if (made)
                {
                    await PartnerGear.EquipAsync(c, id, null, null, ct); // veste ou segura o melhor
                }

                return made;
            }) { Ready = true, Announce = $"Já dá pra fazer {name}, vou fazer.", Next = "voltar ao que eu fazia" });
        }

        if (!Has("picareta:madeira"))
        {
            Get("picareta", "picareta de pedra", 1, "Fazer uma picareta de pedra", "estou sem picareta", 7, false, "juntar pedra");
        }
        else if (!Has("picareta:pedra"))
        {
            Get("picareta", "picareta de pedra", 1, "Fazer uma picareta de pedra", "a de madeira não tira ferro", 5.6, false, "procurar ferro");
        }
        else if (!Has("picareta:ferro"))
        {
            Get("picareta_ferro", "picareta de ferro", 1, "Fazer uma picareta de ferro", "com ela dá para minerar de tudo", 3.8, true);
        }

        if (!Partner.Armed)
        {
            Get("espada", "espada de pedra", 1, "Fazer uma espada de pedra", "estou sem arma", 6.5, false);
        }

        if (health < 0.5 && Partner.IsNight && PartnerPlans.HasRecipe(ctx, PartnerPlans.ShelterRecipe))
        {
            goals.Add(new("abrigo", "Fazer um abrigo para a noite", "é noite e estou ferido", 5, (c, id, ct) => PlanAsync(c, c.Plans.BuildRecipe(PartnerPlans.ShelterRecipe), false, ct)) { Rest = TimeSpan.FromMinutes(12) });
        }

        if (!Has("tem:tocha>=8"))
        {
            if (Has("tem:carvao>=2"))
            {
                Get("tochas", "tocha", 16, "Fazer tochas", "tenho poucas tochas", 4.6, false);
            }
            else
            {
                Get("carvao", "carvao", 8, "Conseguir carvão", "sem carvão não faço tochas", 4.1 * out_, true, "fazer tochas");
            }
        }

        if (!Has("tem:madeira>=8"))
        {
            Get("madeira", "madeira", 16, "Juntar 16 de madeira", "tenho pouca madeira", 4 * out_, false);
        }

        if (!Has("tem:pedra>=16"))
        {
            Get("pedra", "pedra", 32, "Juntar 32 de pedra", "tenho pouca pedra", 3.6, false);
        }

        if (Has("picareta:pedra") && !Has("tem:ferro>=6"))
        {
            Get("ferro", "ferro", 6, "Conseguir 6 de ferro", "ferro sempre faz falta", 3.2, true);
        }

        if (!Partner.IsNight)
        {
            var bored = Math.Min(1, (DateTimeOffset.UtcNow - _exploredAt).TotalMinutes / 6);
            var target = new[] { "caverna", "montanha", "ravina" }[_explored % 3];
            var what = $"Explorar atrás de uma {target}";
            goals.Add(new("explorar", what, "quero conhecer o lugar", 1.5 + (1.8 * bored), async (c, id, ct) =>
            {
                _explored++;
                _exploredAt = DateTimeOffset.UtcNow;
                return await PlanAsync(c, what, "explorar" == _said, ct,
                    Step("procurar", what, 300, ("alvo", target), ("distancia", PartnerOptions.Reach(c))),
                    Step("seguir", "Voltar para perto de você", 180));
            }) { Risky = true, Rest = TimeSpan.FromMinutes(6), Announce = "Vou dar uma explorada por aqui.", Next = "lembrar do lugar e voltar" });
        }
    }

    // No Skyrim: só o que o jogo deixa fazer sem crime.
    private static void AddSkyrim(ScriptContext ctx, List<PartnerGoal> goals)
    {
        if (_corpse is { } corpse)
        {
            goals.Add(new("corpo:" + corpse.Id, $"Revistar {corpse.Label}", "sobrou da luta", 5, async (c, id, ct) =>
            {
                Remember(corpse.Id);
                return (await SkyrimActs.LootAsync(c, id, corpse.Id, ct)).Success;
            }) { Leash = 28, Next = "voltar para perto de você" });
        }

        if (_chest is { } chest)
        {
            goals.Add(new("bau:" + chest.Id, $"Ver o que tem em {chest.Label}", "não tem dono", 4, async (c, id, ct) =>
            {
                Remember(chest.Id);
                return (await SkyrimActs.InteractAsync(c, id, chest.Id, null, ct)).Success;
            }) { Leash = 28, Next = "voltar para perto de você" });
        }

        if (DateTimeOffset.UtcNow - _ownerSpotAt < OwnerStill)
        {
            return; // o dono está andando: ela acompanha
        }

        var (_, kind) = PartnerChronicle.Here;
        var town = kind is "city" or "town" or "inn" or "interior" or "house" or "village" or "settlement";
        var (key, what, why, line) = Partner.IsNight && !town ? ("vigiar", "Vigiar por perto", "é noite e você parou", "Vou ficar de olho por aqui.")
            : town ? ("descansar", "Sentar e descansar um pouco", "você parou num lugar tranquilo", null)
            : ("olhar", "Dar uma olhada em volta", "você parou um pouco", (string?)null);
        goals.Add(new(key, what, why, 2.4, (c, id, ct) => PlanAsync(c, what, false, ct, Step("vaguear", what, 120, ("segundos", 60), ("raio", 8)), Step("seguir", "Voltar para perto de você", 90)))
        {
            Leash = 20, Rest = TimeSpan.FromMinutes(1), Announce = line, Next = "voltar para perto de você",
        });
    }

    // Olhar a tela (opção "verTela" = sozinho) e comentar o lugar ou a missão (com a IA no ar).
    private static void AddLooking(ScriptContext ctx, List<PartnerGoal> goals)
    {
        if (!ctx.Brains.IsRunning(PartnerMind.BrainName))
        {
            return;
        }

        if (PartnerEyes.Alone(ctx))
        {
            goals.Add(new("tela", "Olhar o que você está vendo", "de vez em quando eu olho a sua tela", 3, async (c, id, ct) =>
            {
                var said = await PartnerEyes.LookAsync(c, null, alone: true, ct);
                return await SpeakAsync(c, id, said.StartsWith("ok:", StringComparison.Ordinal) ? said[3..] : string.Empty, ct);
            }) { Rest = PartnerEyes.AloneEvery });
        }

        if (PartnerGame.IsCyberpunk)
        {
            AddCyberpunk(goals);
        }

        if (PartnerGame.IsSkyrim && PartnerChronicle.Here.Name is { Length: > 0 } place)
        {
            goals.Add(new("comentar", $"Comentar sobre {place}", "o lugar rende conversa", 2.2, async (c, id, ct) =>
            {
                try
                {
                    var said = await c.Ai(PartnerVoice.Profile(c))
                        .Prompt($"{PartnerVoice.Now(c)}\nDiga a {Partner.OwnerName ?? "quem está com você"} uma frase curta e natural sobre este lugar ou a missão. Se não houver nada que valha a pena, responda \"-\".")
                        .AppendSystem(PartnerVoice.Persona)
                        .Tag("comentar")
                        .AskAsync(ct);
                    return await SpeakAsync(c, id, said, ct);
                }
                catch (ModBridge.Ai.AiException ex)
                {
                    c.Log.Debug($"comentar: {ex.Message}");
                    return true;
                }
            }) { Rest = TimeSpan.FromMinutes(9) });
        }
    }

    // Cyberpunk: puxa assunto de vez em quando.
    private static void AddCyberpunk(List<PartnerGoal> goals) =>
        goals.Add(new("conversar", "Puxar assunto", "faz um tempo que a gente não conversa", 2.2, async (c, id, ct) =>
        {
            try
            {
                var said = await c.Ai(PartnerVoice.Profile(c))
                    .Prompt($"{PartnerVoice.Now(c)}\nPuxe assunto com uma frase curta sobre a rua, a cidade ou algo que vocês já viveram juntos. Se não houver nada que valha a pena, responda \"-\".")
                    .AppendSystem(CyberpunkMind.SystemPrompt(c))
                    .WithMemory(PartnerMemory.World(c), about: Partner.OwnerName)
                    .Tag("conversar")
                    .AskAsync(ct);
                return await SpeakAsync(c, id, said, ct);
            }
            catch (ModBridge.Ai.AiException ex)
            {
                c.Log.Debug($"conversar: {ex.Message}");
                return true;
            }
        }) { Rest = TimeSpan.FromMinutes(9) });

    private static async Task<bool> SpeakAsync(ScriptContext ctx, string id, string? text, CancellationToken ct)
    {
        var line = PartnerVoice.Clean(text, string.Empty);
        if (line.Length > 1)
        {
            await PartnerTalk.SayAsync(ctx, id, line, ct);
        }

        return true;
    }

    // ------------------------------------------------------------------ o que ele percebe (só o que precisa perguntar ao jogo)

    private static async Task SenseAsync(ScriptContext ctx, EntityState companion, EntityState owner, CancellationToken ct)
    {
        if (PartnerGame.IsMinecraft)
        {
            if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerInventory) && ctx.Time.Every("oQueFaltaAoDono", OwnerNeedsEvery))
            {
                _ownerNeeds = await OwnerNeedsAsync(ctx, ct);
            }

            return;
        }

        if (!PartnerGame.IsSkyrim || !SkyrimActs.CanInteract(ctx) || !ctx.Time.Every("coisasPorPerto", TimeSpan.FromSeconds(6)))
        {
            return;
        }

        _corpse = null;
        _chest = null;
        foreach (var o in (await PartnerObjects.AroundAsync(ctx, ct)).OrderBy(o => o.DistanceM).Where(o => o.DistanceM <= 16))
        {
            if (Visited.Contains(o.Id) || o.Locked || o.State == "empty" || Flag(o, "empty") == true)
            {
                continue;
            }

            if (o.Kind == ObjectKinds.Corpse)
            {
                _corpse ??= (o.Id, "o corpo");
            }
            else if (o.Kind == ObjectKinds.Container && Flag(o, "owned") == false) // sem a resposta do jogo, pode ter dono: não mexe
            {
                _chest ??= (o.Id, o.Name.Length > 0 ? $"\"{GameText.Clean(o.Name)}\"" : "um baú");
            }
        }
    }

    private static bool? Flag(WorldObject o, string key) => o.Extra.TryGetValue(key, out var value) ? value.AsBool() : null;

    // Tochas ou comida que faltam ao dono e sobram a ele.
    private static async Task<(string What, string? Item, int Count, string Why)?> OwnerNeedsAsync(ScriptContext ctx, CancellationToken ct)
    {
        if (Partner.Gear is not { } mine || Partner.OwnerId is not { } ownerId)
        {
            return null;
        }

        try
        {
            var his = await ctx.Session.Player.GetInventoryAsync(ownerId, ct);
            static bool Torch(string p) => p == "torch";
            static bool Food(string p) => PartnerGear.GiftKind("minecraft:" + p) == "comida";
            return PartnerGear.CountCarried(his, Torch) < 4 && PartnerGear.CountCarried(mine, Torch) >= 12 ? ("Levar tochas para você", "tocha", 8, "você está quase sem tochas")
                : PartnerGear.CountCarried(his, Food) == 0 && PartnerGear.Carried(mine).FirstOrDefault(i => PartnerGear.GiftKind(i.Id) == "comida") is { } food
                    ? ("Levar comida para você", food.Id, 0, "você está sem comida")
                    : null;
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não vi o que falta ao dono: {ex.Message}");
            return null;
        }
    }

    private static void TrackOwner(EntityState owner, DateTimeOffset now)
    {
        if (owner.Position is { } at && (_ownerSpot is null || _ownerSpot.DistanceTo(at) > 4))
        {
            _ownerSpot = at;
            _ownerSpotAt = now;
        }
    }

    // ------------------------------------------------------------------ fazer

    private static async Task<bool> ComeAsync(ScriptContext ctx, string id, CancellationToken ct)
    {
        if (PartnerGame.IsMinecraft)
        {
            await ctx.Actions.RunAsync(Partner.ComeAction, ActionArgs.Of(("avisar", false)), ct);
        }
        else
        {
            await ctx.Session.Companions.FollowAsync(id, minDistance: 2, maxDistance: 64, speed: 1.3, ct: ct);
        }

        return true;
    }

    private static async Task<bool> CollectAsync(ScriptContext ctx, string id, CancellationToken ct)
    {
        for (var i = 0; i < 8; i++)
        {
            await ctx.Actions.RunAsync(Partner.CollectAction, ActionArgs.Empty, ct);
            if (!CollectAndDeliver.LastDelivered)
            {
                break;
            }
        }

        return true;
    }

    private static PlanStep Step(string skill, string what, int seconds, params (string Key, object? Value)[] args) =>
        new(string.Empty, skill, args.Where(a => a.Value is not null).ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal), what, Timeout: TimeSpan.FromSeconds(seconds));

    private static Task<bool> PlanAsync(ScriptContext ctx, string goal, bool tellEnd, CancellationToken ct, params PlanStep[] steps) =>
        PlanAsync(ctx, new Plan(string.Empty, goal, steps, PlanOrigins.Recipe), tellEnd, ct);

    // Um plano pela mesma ação dos pedidos do dono (nível 4 incluído), calado no meio.
    private static async Task<bool> PlanAsync(ScriptContext ctx, Plan plan, bool tellEnd, CancellationToken ct)
    {
        _planOk = false;
        await ctx.Actions.RunAsync(PartnerPlans.PlanAction, PartnerPlans.PlanActionArgs(plan, null, announce: false).With("autonoma", true).With("falarFim", tellEnd), ct);
        ct.ThrowIfCancellationRequested();
        return _planOk;
    }

    // Um objetivo em palavras: receita, o que ele sabe conseguir ou um plano da IA.
    private static async Task<bool> DoTextAsync(ScriptContext ctx, string text, bool deliver, CancellationToken ct)
    {
        Plan? plan = null;
        if (PartnerPlans.RecipeFor(ctx, text, null) is { } recipe)
        {
            plan = ctx.Plans.BuildRecipe(recipe.Recipe, PartnerPlans.RecipeArgs(recipe.Recipe, recipe.Count));
        }
        else if (PartnerPlans.ForGoal(ctx, text, null, null) is { } known)
        {
            if (known.Args.TryGet<Plan>("plano", out var thought) && thought is not null)
            {
                plan = thought;
            }
            else
            {
                var fabricated = known.Action == Partner.CraftAction;
                var item = known.Args.Get(fabricated ? "item" : "alvo", string.Empty);
                var count = known.Args.Get("quantidade", 1);
                plan = new Plan(string.Empty, Capital(text), [Step("conseguir", Capital(text), 900, ("item", item), ("quantidade", count))], PlanOrigins.Recipe);
            }

            if (deliver)
            {
                var item = known.Args.Get("alvo", known.Args.Get("item", string.Empty));
                plan = plan with
                {
                    Steps = [.. plan.Steps, Step("entregar", "Entregar para você", 120, ("item", item.Length > 0 ? item : null), ("quantidade", item.Length > 0 ? known.Args.Get("quantidade", 1) : null))],
                };
            }
        }
        else
        {
            var (composed, error) = await PartnerPlanner.ComposeAsync(ctx, text, null, null, ct);
            if (composed is null)
            {
                ctx.Log.Info($"autonomia: sem plano para \"{text}\": {error}.");
                return false;
            }

            plan = composed;
        }

        return await PlanAsync(ctx, plan, tellEnd: true, ct);
    }

    // ------------------------------------------------------------------ objetivos guardados e promessas

    /// <summary>Guarda um objetivo para quando estiver livre (a IA, ou um pedido do dono que não deu certo).</summary>
    public static string Wish(ScriptContext ctx, string? text, string? why) =>
        Keep(ctx, WishesKey, text, string.IsNullOrWhiteSpace(why) ? "quero fazer isso" : why.Trim(), 6);

    /// <summary>Guarda uma promessa ao dono: vem antes das coisas dele.</summary>
    public static string Promise(ScriptContext ctx, string? text) => Keep(ctx, PromisesKey, text, "prometi", 5);

    private static string Keep(ScriptContext ctx, string key, string? text, string why, int max)
    {
        var clean = Uncapital((text ?? string.Empty).Trim().TrimEnd('.', '!'));
        if (clean.Length is < 3 or > 80)
        {
            return "erro: diga o objetivo em poucas palavras";
        }

        var list = Read(ctx, key).Where(w => PartnerGear.Plain(w.Texto) != PartnerGear.Plain(clean)).Append(new SavedWish(clean, why, Partner.GameDay)).TakeLast(max).ToList();
        PartnerMemory.World(ctx).SetFact(key, list);
        ctx.Log.Info($"{(key == PromisesKey ? "promessa" : "objetivo")} guardado: {clean} ({why}).");
        return $"ok: guardei: {clean}";
    }

    private static List<SavedWish> Read(ScriptContext ctx, string key) => PartnerMemory.World(ctx).GetFact<List<SavedWish>>(key) ?? [];

    private static void Settle(ScriptContext ctx, string key, string text, bool done)
    {
        var list = Read(ctx, key);
        var i = list.FindIndex(w => w.Texto == text);
        if (i < 0)
        {
            return;
        }

        var wish = list[i];
        list.RemoveAt(i);
        if (!done && wish.Falhas < 2)
        {
            list.Add(wish with { Falhas = wish.Falhas + 1 }); // vai para o fim da fila; na terceira falha, desiste
        }

        PartnerMemory.World(ctx).SetFact(key, list);
    }

    // O fim de qualquer plano: o dele (deu certo?) ou o que o dono pediu e não deu — esse ele guarda para tentar depois.
    private static void PlanEnded(ScriptContext ctx, Plan plan, PlanStatus status, string? order, string? reason)
    {
        if (order is null)
        {
            _planOk = status == PlanStatus.Succeeded;
        }
        else if (status == PlanStatus.Failed && On(ctx) && PartnerGame.IsMinecraft)
        {
            Wish(ctx, plan.Goal, "você pediu e não consegui da outra vez");
        }
    }

    private static void Succeeded(ScriptContext ctx, PartnerGoal goal)
    {
        lock (Sync)
        {
            Failures.Remove(goal.Key);
            _decided = _decided?.Key == goal.Key ? null : _decided;
            if (goal.Rest > TimeSpan.Zero)
            {
                RestUntil[goal.Key] = DateTimeOffset.UtcNow + goal.Rest;
            }
        }

        if (goal.Key == "objetivo")
        {
            PartnerMemory.World(ctx).SetFact(DoneObjectiveKey, PartnerOptions.Objective(ctx));
        }

        Outcome(ctx, goal, true);
        if (goal.Announce is not null && !goal.Urgent && goal.Key != "vigiar")
        {
            PartnerMemory.Note(ctx, $"Por conta própria: {Uncapital(goal.What)} ({goal.Why}).", "autonomia", 0.3, Partner.OwnerName);
        }
    }

    private static void Outcome(ScriptContext ctx, PartnerGoal goal, bool done)
    {
        if (goal.Key.StartsWith("promessa:", StringComparison.Ordinal))
        {
            Settle(ctx, PromisesKey, goal.Key["promessa:".Length..], done);
        }
        else if (goal.Key.StartsWith("desejo:", StringComparison.Ordinal))
        {
            Settle(ctx, WishesKey, goal.Key["desejo:".Length..], done);
        }
    }

    private static void Failed(string key)
    {
        lock (Sync)
        {
            var list = Failures.TryGetValue(key, out var known) ? known : Failures[key] = [];
            list.RemoveAll(t => DateTimeOffset.UtcNow - t > TimeSpan.FromMinutes(10));
            list.Add(DateTimeOffset.UtcNow);
        }
    }

    // O que falhou pesa menos: ×0,3 por 3 min; três falhas em 10 min, ×0,1.
    private static double Penalty(string key, DateTimeOffset now)
    {
        lock (Sync)
        {
            if (!Failures.TryGetValue(key, out var list))
            {
                return 1;
            }

            var recent = list.Count(t => now - t < TimeSpan.FromMinutes(10));
            return recent >= 3 ? 0.1 : list.Any(t => now - t < TimeSpan.FromMinutes(3)) ? 0.3 : 1;
        }
    }

    private static void Remember(string objectId)
    {
        if (Visited.Count > 500)
        {
            Visited.Clear();
        }

        Visited.Add(objectId);
    }

    // ------------------------------------------------------------------ a IA: empate e objetivo novo

    /// <summary>Os objetivos possíveis agora, para a IA escolher.</summary>
    public static string DescribeOptions()
    {
        lock (Sync)
        {
            return string.Join("\n", _options.Take(10).Select(g => $"- {g.Key}: {Uncapital(g.What)} ({g.Why})"));
        }
    }

    /// <summary>A IA escolheu um dos possíveis: vale na próxima decisão.</summary>
    public static string Choose(string? key)
    {
        lock (Sync)
        {
            if (_options.FirstOrDefault(g => g.Key == (key ?? string.Empty).Trim()) is not { } goal)
            {
                return $"erro: \"{key}\" não dá agora (possíveis: {string.Join(", ", _options.Take(6).Select(g => g.Key))})";
            }

            (_chosen, _chosenAt) = (goal.Key, DateTimeOffset.UtcNow);
            _decided = (goal.Key, _chosenAt);
            return $"ok: vou {Uncapital(goal.What)}";
        }
    }

    /// <summary>A IA pensou em algo fora da lista: guarda e faz já.</summary>
    public static string Decide(ScriptContext ctx, string? text, string? why)
    {
        var kept = Wish(ctx, text, why);
        if (kept.StartsWith("ok:", StringComparison.Ordinal))
        {
            lock (Sync)
            {
                (_chosen, _chosenAt) = ("desejo:" + Read(ctx, WishesKey)[^1].Texto, DateTimeOffset.UtcNow);
                _decided = (_chosen, _chosenAt);
            }
        }

        return kept;
    }

    private static PartnerGoal? TakeChoice(IReadOnlyList<PartnerGoal> goals)
    {
        lock (Sync)
        {
            var chosen = _chosen is null ? null : goals.FirstOrDefault(g => g.Key == _chosen);
            if (chosen is not null || DateTimeOffset.UtcNow - _chosenAt > ChoiceLasts)
            {
                _chosen = null; // o que ainda não apareceu na lista espera a próxima decisão
            }

            return chosen;
        }
    }

    // Ele age pelos pontos; a IA analisa em paralelo quando chega material novo, num empate e de tempos em tempos.
    private static void MaybeAskAi(ScriptContext ctx, IReadOnlyList<PartnerGoal> goals, DateTimeOffset now)
    {
        if (!ctx.Brains.IsRunning(PartnerMind.BrainName) || goals[0].Urgent)
        {
            return;
        }

        var tie = goals.Count > 1 && goals[0].Score > 2 && goals[1].Score >= goals[0].Score * 0.88 && now - _askedAt >= AskAgainAfter;
        var materials = PartnerGame.IsMinecraft && Partner.Gear is { } gear ? PartnerChances.Materials(VoxelGame.For(ctx.Session), gear) : _thoughtAbout;
        var news = now - _askedAt >= ThinkOnNewsAfter && materials.Any(m => !_thoughtAbout.Contains(m));
        if (!tie && !news && now - _askedAt < ThinkEvery)
        {
            return;
        }

        var why = news ? $"tenho material novo ({string.Join(", ", materials.Where(m => !_thoughtAbout.Contains(m)))})"
            : tie ? $"\"{goals[0].Key}\" e \"{goals[1].Key}\" empatam" : "de tempos em tempos eu repenso";
        _askedAt = now;
        _thoughtAbout = _thoughtAbout.Concat(materials).ToHashSet(StringComparer.Ordinal); // cada material, uma vez: a rotina não chama a IA
        ctx.Log.Info($"autonomia: {why}; a IA analisa enquanto eu continuo.");
        ctx.Brains.Wake(PartnerMind.BrainName, PartnerChores.WakeReason);
    }

    // ------------------------------------------------------------------ o "Agora"

    /// <summary>O que ele faz agora, em palavras (para a conversa: "o que você tá fazendo?"); nulo = nada próprio.</summary>
    public static string? DescribeNow()
    {
        lock (Sync)
        {
            return _current is { } goal ? $"por conta própria: {Uncapital(goal.What)}, porque {goal.Why}" : null;
        }
    }

    private static string? Saved(ScriptContext ctx)
    {
        lock (Sync)
        {
            return _saved is { } key ? $"voltar a: {_options.FirstOrDefault(g => g.Key == key)?.What.ToLowerInvariant() ?? key}" : null;
        }
    }

    private static string? _shown;

    private static void Show(ScriptContext ctx, string what, string? why, string? next)
    {
        var text = $"{what}|{why}|{next}";
        if (Interlocked.Exchange(ref _shown, text) == text)
        {
            return;
        }

        bool held;
        lock (Sync)
        {
            held = _held;
        }

        ctx.ShowNow(new ProjectNow(what, why, next, DateTimeOffset.UtcNow, new Dictionary<string, string>
        {
            [held ? "Pode ir" : "Parar"] = held ? ResumeAction : PauseAction,
        }));
    }

    private static double Fraction(EntityState e) => e.MaxHealth > 0 ? Math.Clamp(e.Health / e.MaxHealth, 0, 1) : 1;

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static string Uncapital(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];
}
