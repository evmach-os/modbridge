// Autopilot — a ÚNICA porta para o PILOTO AUTOMÁTICO do protagonista (protocolo 1.8).
//
// O mod faz o trabalho de "mãos e pés", como um jogador faria; as DECISÕES de onde ir e o que há por perto são do host
// (a biblioteca ModBridge.Voxels, sobre a leitura de blocos "world.blocks"):
// - HOST (ModBridge.Voxels):
//     caminho → VoxelPathfinder sobre o VoxelMap (pontos, alcançável, comprimento; pode cavar/fazer ponte). Um trecho que
//               precisa cavar ou pôr bloco é feito pelo VoxelWorker com o corpo do jogador (VoxelBodies.Player);
//     procurar → VoxelScanner: blocos de um alvo ("ferro", "madeira", "minecraft:iron_ore"...; o vocabulário do
//               VoxelGame) e lugares (caverna, ravina, paredão);
// - lado SERVIDOR (capacidade "player.tasks") mexe no inventário e responde na hora com os dados:
//     craft → fabrica no inventário (3x3 precisa de uma mesa de trabalho a até 4 blocos);
//     smelt → usa a fornalha perto (põe, espera, tira; combustível da mochila);
// - lado CLIENTE (capacidade "player.autopilot") DIRIGE o personagem com teclas e mira — walk, mine_block, place, eat,
//   collect. As longas (walk, mine_block, collect, eat) respondem "aceito" e terminam no evento player.task_finished
//   (Eventos/player.task_finished/OnTaskFinished.cs), com o andamento em player.task_progress (OnTaskProgress.cs);
// - stop larga tudo e solta as teclas (os dois lados).
//
// Aqui: chamar, esperar o fim, ler as respostas e devolver resultados simples (TaskOutcome, PathPlan, ScanResult,
// CraftOutcome). As habilidades (Compartilhado/PlayerWork.cs) nunca chamam o SDK do piloto direto — se a assinatura de um
// método do PlayerApi mudar, só este arquivo muda.
//
// O REFLEXO TEM A VEZ: antes de cada ação do cliente, espera o reflexo de combate soltar o corpo; se ele agir no meio,
// manda o jogo parar e devolve "interrompido" (Interrupted) — quem chamou espera a calma e refaz (recalcula o caminho,
// tenta o bloco de novo). Se o plano for cancelado (troca de plano, recarga, Parar), manda o jogo parar também.

using System.Globalization;

/// <summary>Como terminou uma ação do piloto automático.</summary>
/// <param name="Success">Deu certo?</param>
/// <param name="Reason">Por quê (na falha: stuck, too_far, missing_tool, protected, no_food, stopped... ou o texto do erro).</param>
/// <param name="Interrupted">O reflexo de combate tomou o corpo no meio (refazer depois da calma).</param>
/// <param name="Degraded">"O jogo não deixa agora" (sem capacidade/permissão).</param>
/// <param name="Event">O evento player.task_finished, se veio (dados da ação: position, block, drop, items, food...).</param>
public sealed record TaskOutcome(bool Success, string? Reason, bool Interrupted = false, bool Degraded = false, GameEvent? Event = null)
{
    public static TaskOutcome Ok(GameEvent? e = null) => new(true, null, Event: e);

    public static TaskOutcome Fail(string reason, bool degraded = false) => new(false, reason, Degraded: degraded);

    /// <summary>O motivo contém alguma destas palavras (sem diferenciar maiúsculas)?</summary>
    public bool ReasonHas(params string[] words) =>
        Reason is { } reason && words.Any(w => reason.Contains(w, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Um caminho calculado pelo host (VoxelPathfinder).</summary>
/// <param name="NeedsWork">Precisa cavar ou pôr bloco no meio (esse trecho vai pelo VoxelWorker, não só andando).</param>
public sealed record PathPlan(bool Reachable, IReadOnlyList<Vec3> Points, double Length, bool NeedsBuild, bool NeedsWork = false);

/// <summary>Um bloco achado pelo scan (posição do bloco, em coordenadas inteiras).</summary>
public sealed record ScanHit(Vec3 Position, string Block);

/// <summary>Um lugar achado pelo scan (<see cref="SiteKinds"/>: cave, ravine, cliff).</summary>
public sealed record ScanSite(string Kind, Vec3 Position, bool Visible, double Distance);

/// <summary>O que o scan achou.</summary>
public sealed record ScanResult(IReadOnlyList<ScanHit> Blocks, IReadOnlyList<ScanSite> Sites)
{
    public static ScanResult Empty { get; } = new([], []);
}

/// <summary>Resultado de fabricar ou fundir.</summary>
public sealed record CraftOutcome(bool Success, IReadOnlyList<ItemAmount> Made, IReadOnlyList<ItemAmount> Missing, string? Reason)
{
    /// <summary>Falta uma mesa de trabalho perto (receita 3x3)?</summary>
    public bool NeedsTable => Has("table", "bancada", "mesa", "crafting_table") || Missing.Any(m => PlayerItems.PathOf(m.Id) == "crafting_table");

    /// <summary>Falta uma fornalha perto?</summary>
    public bool NeedsFurnace => Has("furnace", "fornalha");

    /// <summary>Falta combustível?</summary>
    public bool NeedsFuel => Has("fuel", "combust");

    public static CraftOutcome Failed(string? reason) =>
        new(false, [], MissingIn(reason), string.IsNullOrWhiteSpace(reason) ? "o jogo recusou" : reason.Trim());

    /// <summary>Lê "crafted"/"missing"/"success"/"reason" de uma resposta ou evento.</summary>
    public static CraftOutcome From(IDictionary<string, Value> data, string? message)
    {
        var made = PlayerItems.ReadItems(Autopilot.Get(data, "crafted") ?? Autopilot.Get(data, "smelted") ?? Autopilot.Get(data, "items"));
        var missing = PlayerItems.ReadItems(Autopilot.Get(data, "missing"));
        var success = Autopilot.Get(data, "success")?.AsBool() ?? (made.Count > 0 && missing.Count == 0);
        var reason = Autopilot.Get(data, "reason")?.AsString();
        return new CraftOutcome(success, made, missing, string.IsNullOrWhiteSpace(reason) ? (success ? null : message) : reason);
    }

    private bool Has(params string[] words) =>
        Reason is { } reason && words.Any(w => reason.Contains(w, StringComparison.OrdinalIgnoreCase));

    // "faltam: minecraft:stick x2, minecraft:cobblestone x3" na mensagem de erro → a lista.
    private static IReadOnlyList<ItemAmount> MissingIn(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return [];
        }

        var found = System.Text.RegularExpressions.Regex.Matches(message, @"(?<id>[a-z0-9_]+:[a-z0-9_/]+)(\s*[x×]\s*(?<n>\d+))?");
        return found.Select(m => new ItemAmount(m.Groups["id"].Value, m.Groups["n"].Success ? int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) : 1)).ToList();
    }
}

/// <summary>Os tipos de lugar do VoxelScanner.SitesAsync.</summary>
public static class SiteKinds
{
    public const string Cave = "cave";
    public const string Ravine = "ravine";
    public const string Mountain = "cliff";
}

public static class Autopilot
{
    // Ações do cliente (as do evento player.task_finished).
    public const string Walk = "walk";
    public const string MineBlock = "mine_block";
    public const string Collect = "collect";
    public const string Eat = "eat";
    public const string Smelt = "smelt";

    /// <summary>Quantos pontos do caminho andar antes de recalcular (o mundo muda no meio: reconsulta).</summary>
    public const int LegPoints = 40;

    private static readonly object Sync = new();
    private static readonly List<Pending> Waiting = [];
    private static Action<string, double?>? _reporter;
    private static DateTimeOffset _lastStop = DateTimeOffset.MinValue;
    private static VoxelMap? _map;

    /// <summary>Dá para DIRIGIR o personagem (player.autopilot, lado cliente)?</summary>
    public static bool CanDrive(ScriptContext ctx) => ctx.Session.Capabilities.Has(CapabilityNames.PlayerAutopilot);

    /// <summary>Dá para CALCULAR caminho, scan, fabricar e fundir (player.tasks, lado servidor)?</summary>
    public static bool CanPlan(ScriptContext ctx) => ctx.Session.Capabilities.Has(CapabilityNames.PlayerTasks);

    /// <summary>Dá para LER os blocos (world.blocks: caminho e procura do host)?</summary>
    public static bool CanSee(ScriptContext ctx) => ctx.Session.Capabilities.Has(CapabilityNames.WorldBlocks);

    /// <summary>O que falta para uma habilidade (nulo = nada): o lado cliente, o servidor ou os dois.</summary>
    public static string? Missing(ScriptContext ctx, bool drive, bool plan)
    {
        if ((drive || plan) && !CanSee(ctx))
        {
            return "sem a leitura de blocos (world.blocks): precisa do ModBridge novo (protocolo 1.8) no servidor ou no singleplayer";
        }

        if (plan && !CanPlan(ctx))
        {
            return "sem o piloto automático do lado do mundo (player.tasks): precisa do mod 0.3.7 no servidor ou no singleplayer";
        }

        return drive && !CanDrive(ctx)
            ? "sem o piloto automático do personagem (player.autopilot): precisa do mod 0.3.7 no cliente"
            : null;
    }

    /// <summary>Alguma ação do cliente (andar, minerar, comer, coletar) está em andamento?</summary>
    public static bool ClientBusy
    {
        get { lock (Sync) { return Waiting.Any(p => p.Action != Smelt); } }
    }

    // ------------------------------------------------------------------ servidor: responde na hora

    /// <summary>O mapa de blocos do host (um por sessão; o VoxelMap relê o que ficou velho).</summary>
    public static VoxelMap Map(ScriptContext ctx)
    {
        lock (Sync)
        {
            if (_map is null || !ReferenceEquals(_map.Session, ctx.Session))
            {
                _map = new VoxelMap(ctx.Session);
            }

            return _map;
        }
    }

    /// <summary>
    /// Caminho até <paramref name="target"/> (chegar a <paramref name="arrive"/> m; pode construir/cavar), calculado pelo
    /// host (VoxelPathfinder). Longe (mais de 48 m): um trecho na direção do alvo — quem chama recalcula a cada trecho.
    /// </summary>
    public static async Task<PathPlan> PathAsync(ScriptContext ctx, Vec3 target, double arrive, bool allowBuild, bool allowDig, CancellationToken ct)
    {
        if (await Hero.PositionAsync(ctx, ct) is not { } here)
        {
            return new PathPlan(false, [], 0, false);
        }

        var map = Map(ctx);
        var feet = Cell.Of(here);
        var goal = Cell.Of(target);
        var legGoal = goal;
        var dist = feet.HorizontalDistanceTo(goal);
        if (dist > 48)
        {
            var k = 48 / dist;
            legGoal = new Cell(feet.X + (int)Math.Round((goal.X - feet.X) * k), goal.Y, feet.Z + (int)Math.Round((goal.Z - feet.Z) * k));
        }

        await map.EnsureAsync(
            new Cell(Math.Min(feet.X, legGoal.X) - 10, Math.Min(feet.Y, legGoal.Y) - 8, Math.Min(feet.Z, legGoal.Z) - 10),
            new Cell(Math.Max(feet.X, legGoal.X) + 10, Math.Max(feet.Y, legGoal.Y) + 8, Math.Max(feet.Z, legGoal.Z) + 10),
            ct);
        var options = new PathOptions { AllowDig = allowDig, AllowBuild = allowBuild };
        var path = VoxelPathfinder.FindTo(map, feet, legGoal, legGoal == goal ? arrive : 3, options);
        if (!path.Reachable && legGoal != goal)
        {
            path = VoxelPathfinder.FindTo(map, feet, legGoal, 8, options); // a etapa caiu dentro de um morro: mais perto já serve
        }

        if (!path.Reachable || path.Steps.Count == 0)
        {
            return new PathPlan(false, [], 0, false);
        }

        var points = path.Cells.Select(c => new Vec3(c.X + 0.5, c.Y, c.Z + 0.5)).ToList();
        var length = 0.0;
        var previous = here;
        foreach (var point in points)
        {
            length += previous.DistanceTo(point);
            previous = point;
        }

        return new PathPlan(true, points, length, path.BuildCount > 0, path.DigCount > 0 || path.BuildCount > 0);
    }

    /// <summary>
    /// Vai até <paramref name="target"/> cavando e fazendo ponte (o VoxelWorker do host com o corpo do jogador): para o
    /// trecho que não dá só andando. O reflexo de combate tem a vez antes de começar.
    /// </summary>
    public static async Task<TaskOutcome> WorkPathAsync(ScriptContext ctx, Vec3 target, double arrive, bool allowBuild, bool allowDig, CancellationToken ct)
    {
        await Hero.WaitReflexCalmAsync(ctx, ct, TimeSpan.FromSeconds(60));
        try
        {
            await using var body = VoxelBodies.Player(ctx.Session);
            var worker = new VoxelWorker(body, map: Map(ctx)) { AllowDig = allowDig, AllowBuild = allowBuild };
            var done = await worker.GoToAsync(target, arrive, ct);
            return done.Success ? TaskOutcome.Ok() : TaskOutcome.Fail(done.Message);
        }
        catch (ModBridgeException ex)
        {
            return TaskOutcome.Fail(ex.Message, Hero.IsDegraded(ex));
        }
    }

    /// <summary>
    /// Procura um alvo (palavra do vocabulário, ID ou tag; ou forma: cave/ravine/cliff) até <paramref name="maxDistance"/>
    /// m, pelo VoxelScanner do host: os blocos (os expostos primeiro, depois o mais perto) e, com <paramref name="sites"/>,
    /// os lugares.
    /// </summary>
    public static async Task<ScanResult> ScanAsync(ScriptContext ctx, string target, double maxDistance, bool sites, CancellationToken ct)
    {
        if (await Hero.PositionAsync(ctx, ct) is not { } here)
        {
            return ScanResult.Empty;
        }

        var map = Map(ctx);
        var center = Cell.Of(here);
        var radius = (int)Math.Clamp(Math.Round(maxDistance), 4, 64);
        var match = Matcher(ctx, target);
        var blocks = new List<ScanHit>();
        if (match is not null)
        {
            var hits = await VoxelScanner.FindAsync(map, center, match, radius, height: 16, exposedOnly: false, limit: 128, ct: ct);
            blocks.AddRange(hits.OrderByDescending(h => h.Exposed).ThenBy(h => h.Distance).Select(h => new ScanHit(h.Cell.Corner, h.Block.Id)));
        }

        var places = new List<ScanSite>();
        if (sites)
        {
            var found = await VoxelScanner.SitesAsync(map, center, Math.Min(radius, 48), match, height: 24, ct: ct);
            places.AddRange(found.Select(x => new ScanSite(x.Kind, new Vec3(x.Stand.X + 0.5, x.Stand.Y, x.Stand.Z + 0.5), x.Visible > 0, x.Distance)));
        }

        return new ScanResult(blocks, places);
    }

    // O que procurar: o vocabulário do jogo (pt-BR, inglês, ID ou tag). Forma (caverna...) ou "food" = nenhum bloco.
    private static Func<BlockProps, bool>? Matcher(ScriptContext ctx, string target)
    {
        if (string.IsNullOrWhiteSpace(target) || target is SiteKinds.Cave or SiteKinds.Ravine or SiteKinds.Mountain or "mountain" or "food")
        {
            return null;
        }

        var spec = VoxelGame.For(ctx.Session).Vocabulary.Resolve(target);
        return spec is null ? null : spec.Blocks.Matches;
    }

    /// <summary>Fabrica <paramref name="count"/> de <paramref name="item"/> no inventário do jogador.</summary>
    public static async Task<CraftOutcome> CraftAsync(ScriptContext ctx, string item, int count, CancellationToken ct)
    {
        try
        {
            var reply = await ctx.Session.Player.CraftAsync(item, Math.Max(1, count), ct: ct);
            return CraftOutcome.From(reply.Data, reply.Message);
        }
        catch (ModBridgeException ex) when (!Hero.IsDegraded(ex))
        {
            return CraftOutcome.Failed(ex.Message);
        }
    }

    /// <summary>
    /// Funde <paramref name="count"/> de <paramref name="item"/> na fornalha perto. Se o jogo só responder "aceito", o fim
    /// vem no player.task_finished (action "smelt").
    /// </summary>
    public static async Task<CraftOutcome> SmeltAsync(ScriptContext ctx, string item, int count, CancellationToken ct)
    {
        using var pending = Expect(Smelt);
        try
        {
            var reply = await ctx.Session.Player.SmeltAsync(item, Math.Max(1, count), ct: ct);
            var direct = CraftOutcome.From(reply.Data, reply.Message);
            if (direct.Made.Count > 0 || direct.Missing.Count > 0 || Get(reply.Data, "success") is not null)
            {
                return direct;
            }
        }
        catch (ModBridgeException ex) when (!Hero.IsDegraded(ex))
        {
            return CraftOutcome.Failed(ex.Message);
        }

        var finished = await pending.WaitAsync(TimeSpan.FromSeconds(20 + (12 * Math.Max(1, count))), ct);
        return finished is null
            ? CraftOutcome.Failed("a fornalha não avisou o fim (tempo esgotado)")
            : CraftOutcome.From(finished.Data, finished.GetString("reason"));
    }

    // ------------------------------------------------------------------ cliente: o fim vem no evento

    /// <summary>Anda pelos pontos (teclas + mira; pula e nada sozinho).</summary>
    public static Task<TaskOutcome> WalkAsync(ScriptContext ctx, IReadOnlyList<Vec3> points, double arrive, bool sprint, CancellationToken ct)
    {
        var list = points.ToList();
        var timeout = TimeSpan.FromSeconds(Math.Clamp(8 + (1.5 * list.Count), 10, 150));
        return RunClientAsync(ctx, Walk, () => ctx.Session.Player.WalkAsync(list, arrive, sprint, ct: ct), timeout, ct);
    }

    /// <summary>Mira no bloco e segura o ataque até quebrar (escolhe a ferramenta da barra); <paramref name="collect"/> = pega o que cair.</summary>
    public static Task<TaskOutcome> MineBlockAsync(ScriptContext ctx, Vec3 block, bool collect, CancellationToken ct) =>
        RunClientAsync(ctx, MineBlock, () => ctx.Session.Player.MineBlockAsync(block, collect, ct: ct), TimeSpan.FromSeconds(40), ct);

    /// <summary>Come (<paramref name="item"/> vazio = a melhor comida que tiver).</summary>
    public static Task<TaskOutcome> EatAsync(ScriptContext ctx, string? item, CancellationToken ct) =>
        RunClientAsync(ctx, Eat, () => ctx.Session.Player.EatAsync(item ?? string.Empty, ct: ct), TimeSpan.FromSeconds(12), ct);

    /// <summary>Anda por cima dos itens no chão até <paramref name="radius"/> m.</summary>
    public static Task<TaskOutcome> CollectAsync(ScriptContext ctx, double radius, CancellationToken ct) =>
        RunClientAsync(ctx, Collect, () => ctx.Session.Player.CollectAsync(radius, ct: ct), TimeSpan.FromSeconds(15 + radius), ct);

    /// <summary>Coloca <paramref name="block"/> na posição (seleciona o bloco e usa na face; vazio = a melhor face). Responde na hora.</summary>
    public static async Task<TaskOutcome> PlaceAsync(ScriptContext ctx, Vec3 position, string block, CancellationToken ct)
    {
        await Hero.WaitReflexCalmAsync(ctx, ct, TimeSpan.FromSeconds(60));
        try
        {
            await ctx.Session.Player.PlaceAsync(position, block, string.Empty, ct: ct);
            return TaskOutcome.Ok();
        }
        catch (ModBridgeException ex)
        {
            return TaskOutcome.Fail(ex.Message, Hero.IsDegraded(ex));
        }
    }

    /// <summary>Manda o jogo largar tudo e soltar as teclas; um "não" do jogo vira log.</summary>
    public static async Task StopQuietlyAsync(ScriptContext ctx)
    {
        if (!CanDrive(ctx) && !CanPlan(ctx))
        {
            return;
        }

        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await ctx.Session.Player.StopTasksAsync(ct: cleanup.Token);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para parar o piloto automático: {ex.Message}");
        }
        catch (OperationCanceledException)
        {
            // O jogo não respondeu a tempo; a ação acaba sozinha no prazo dela.
        }
    }

    /// <summary>O reflexo vai agir: se o piloto está dirigindo, manda parar (no máximo uma vez por segundo).</summary>
    public static async Task YieldToReflexAsync(ScriptContext ctx)
    {
        lock (Sync)
        {
            if (!Waiting.Any(p => p.Action != Smelt) || DateTimeOffset.UtcNow - _lastStop < TimeSpan.FromSeconds(1))
            {
                return;
            }

            _lastStop = DateTimeOffset.UtcNow;
        }

        await StopQuietlyAsync(ctx);
    }

    // ------------------------------------------------------------------ eventos

    /// <summary>player.task_finished: acorda quem espera a ação (pelo "action").</summary>
    public static void Finished(GameEvent e)
    {
        PlayerIdle.Touch(); // o piloto agiu: não está à toa
        var action = e.GetString("action") ?? string.Empty;
        List<Pending> done;
        lock (Sync)
        {
            done = Waiting.Where(p => action.Length == 0 || string.Equals(p.Action, action, StringComparison.Ordinal)).ToList();
            foreach (var p in done)
            {
                Waiting.Remove(p);
            }
        }

        foreach (var p in done)
        {
            p.Complete(e);
        }
    }

    /// <summary>player.task_progress: repassa ao passo do plano em andamento (zera o relógio de "parado").</summary>
    public static void Progress(GameEvent e)
    {
        PlayerIdle.Touch();
        Action<string, double?>? report;
        lock (Sync)
        {
            report = _reporter;
        }

        if (report is null)
        {
            return;
        }

        var text = new[] { e.GetString("detail"), e.GetString("step"), e.GetString("action") }.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        if (text is null)
        {
            return;
        }

        double? progress = e.GetDouble("progress") is { } p && double.IsFinite(p) ? Math.Clamp(p > 1 ? p / 100 : p, 0, 1) : null;
        report(text.Trim(), progress);
    }

    /// <summary>Enquanto o using durar, o andamento do jogo vai para <paramref name="report"/> (o ISkillContext.Report do passo).</summary>
    public static IDisposable Reporting(Action<string, double?> report)
    {
        lock (Sync)
        {
            var previous = _reporter;
            _reporter = report;
            return new ReporterScope(previous);
        }
    }

    // ------------------------------------------------------------------ leitura dos dados

    /// <summary>Um valor de data/extra (nulo se não veio).</summary>
    public static Value? Get(IDictionary<string, Value> data, string key) => data.TryGetValue(key, out var value) ? value : null;

    /// <summary>Uma posição: vec3, mapa {x, y, z}, lista [x, y, z] ou texto "x, y, z".</summary>
    public static Vec3? Position(Value? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value.AsVec3() is { } vec)
        {
            return vec;
        }

        if (value.KindCase != Value.KindOneofCase.StringValue)
        {
            return null;
        }

        var parts = value.StringValue.Trim().Trim('(', ')', '[', ']').Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3)
        {
            return null;
        }

        var numbers = new double[3];
        for (var i = 0; i < 3; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]))
            {
                return null;
            }
        }

        return new Vec3(numbers[0], numbers[1], numbers[2]);
    }

    /// <summary>Uma posição de bloco em coordenadas inteiras (o canto do bloco).</summary>
    public static Vec3 BlockOf(Vec3 p) => new(Math.Floor(p.X), Math.Floor(p.Y + 0.001), Math.Floor(p.Z));

    // ------------------------------------------------------------------ esperar o fim

    private static async Task<TaskOutcome> RunClientAsync(ScriptContext ctx, string action, Func<Task> start, TimeSpan timeout, CancellationToken ct)
    {
        await Hero.WaitReflexCalmAsync(ctx, ct, TimeSpan.FromSeconds(60));
        using var pending = Expect(action);
        var started = DateTimeOffset.UtcNow;
        try
        {
            await start();
        }
        catch (ModBridgeException ex)
        {
            return TaskOutcome.Fail(ex.Message, Hero.IsDegraded(ex));
        }

        try
        {
            while (true)
            {
                if (pending.Result is { } finished)
                {
                    var success = finished.GetBool("success") ?? false;
                    var reason = finished.GetString("reason");
                    return new TaskOutcome(success, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
                        Interrupted: !success && (reason is "interrupted" or "stopped") && Hero.ReflexSeenAt >= started, Event: finished);
                }

                if (Hero.ReflexHolds(ctx) && Hero.ReflexSeenAt >= started)
                {
                    await StopQuietlyAsync(ctx);
                    return new TaskOutcome(false, "interrompido pelo reflexo de combate", Interrupted: true);
                }

                if (DateTimeOffset.UtcNow - started > timeout)
                {
                    await StopQuietlyAsync(ctx);
                    return TaskOutcome.Fail($"o jogo não avisou o fim de {action} em {timeout.TotalSeconds:0} s");
                }

                await Task.WhenAny(pending.Done, Task.Delay(250, ct));
                ct.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && !ctx.IsStopping)
        {
            // O plano foi cancelado (troca de plano, Parar no Studio): o jogo para também.
            ctx.Fire(() => StopQuietlyAsync(ctx), "parar o piloto automático");
            throw;
        }
    }

    private static Pending Expect(string action)
    {
        var pending = new Pending(action);
        lock (Sync)
        {
            Waiting.Add(pending);
        }

        return pending;
    }

    private sealed class Pending : IDisposable
    {
        private readonly TaskCompletionSource<GameEvent> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Pending(string action)
        {
            Action = action;
        }

        public string Action { get; }

        public Task Done => _done.Task;

        public GameEvent? Result => _done.Task.IsCompletedSuccessfully ? _done.Task.Result : null;

        public void Complete(GameEvent e) => _done.TrySetResult(e);

        public async Task<GameEvent?> WaitAsync(TimeSpan timeout, CancellationToken ct)
        {
            try
            {
                return await _done.Task.WaitAsync(timeout, ct);
            }
            catch (TimeoutException)
            {
                return null;
            }
        }

        public void Dispose()
        {
            lock (Sync)
            {
                Waiting.Remove(this);
            }
        }
    }

    private sealed class ReporterScope : IDisposable
    {
        private readonly Action<string, double?>? _previous;

        public ReporterScope(Action<string, double?>? previous)
        {
            _previous = previous;
        }

        public void Dispose()
        {
            lock (Sync)
            {
                _reporter = _previous;
            }
        }
    }
}
