using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Voxels;

/// <summary>Opções do "juntar" (<see cref="VoxelWorker.GatherAsync(string, int, GatherOptions?, CancellationToken)"/>).</summary>
public sealed record GatherOptions
{
    /// <summary>Como cavar quando não há o recurso à vista (padrão: decide pelo terreno).</summary>
    public DigPattern Pattern { get; init; } = DigPattern.Auto;

    /// <summary>Direção do túnel/escada (nulo = para onde o corpo está virado).</summary>
    public Facing? Direction { get; init; }

    /// <summary>Largura do túnel/escada (0 = automático: 3 para material de volume, 1 para minério).</summary>
    public int Width { get; init; }

    /// <summary>Altura do túnel (0 = automático: 3 para material de volume, 2 para minério).</summary>
    public int Height { get; init; }

    /// <summary>Raio de busca do que está à vista (m).</summary>
    public int Radius { get; init; } = 24;

    /// <summary>Quanto cavar no máximo procurando (etapas de túnel/escada).</summary>
    public int MaxDigStages { get; init; } = 48;

    /// <summary>Profundidade máxima da escada (blocos).</summary>
    public int MaxDepth { get; init; } = 32;

    /// <summary>No "obter" com volta: soltar o que conseguiu no pé de quem pediu (padrão: sim).</summary>
    public bool Deliver { get; init; } = true;
}

/// <summary>
/// Os comportamentos do host no mundo de blocos (protocolo 1.8), montados SÓ com as primitivas do jogo — ler blocos,
/// quebrar um bloco, pôr um bloco, andar por pontos, fabricar. Tudo o que antes o mod decidia (onde cavar, em que
/// formato, qual bloco, por onde ir) é decidido aqui, com opções e código que dá para trocar:
/// <list type="bullet">
/// <item><see cref="GoToAsync"/>: pathfinder próprio (cava e faz ponte se permitido), anda em trechos, replaneja;</item>
/// <item><see cref="BreakAtAsync"/>: chega ao alcance e quebra um bloco;</item>
/// <item><see cref="TunnelAsync"/> / <see cref="StaircaseAsync"/>: túnel de qualquer largura e altura, escada;</item>
/// <item><see cref="GatherAsync(string, int, GatherOptions?, CancellationToken)"/>: "pega 20 pedras" como um jogador — o que está à vista primeiro, senão túnel 3x3
/// para a frente ou escada para baixo, conforme o terreno;</item>
/// <item><see cref="ObtainAsync"/>: garante a ferramenta (cadeia do jogo), acha, junta e volta;</item>
/// <item><see cref="ComeToAsync"/>: "vem até mim" — chega perto de uma entidade, cavando/construindo se preciso.</item>
/// </list>
/// Vale para o parceiro e para o próprio jogador (<see cref="IVoxelBody"/>).
/// <code>
/// await using var lia = new VoxelWorker(VoxelBodies.Companion(ctx.Session, liaId));
/// lia.Progress = (msg, _) => ctx.Log.Info(msg);
/// var r = await lia.GatherAsync("pedra", 20, new GatherOptions { Width = 3, Height = 3 }, ct);
/// await ctx.Session.Companions.SayAsync(liaId, r.Message, ct: ct);
/// </code>
/// </summary>
public sealed class VoxelWorker : IAsyncDisposable
{
    private bool _toolOutOfReach;
    private bool _planned;
    private readonly HashSet<Cell> _noBreak = [];
    private readonly HashSet<Cell> _avoid = [];

    // Construção (ou natural colado numa): só quebra se não houver outro jeito. O valor é o custo extra no caminho.
    private readonly Dictionary<Cell, double> _costly = [];
    private const double BuildingCost = 30;
    private const double NearBuildingCost = 8;
    private bool _saidBuilding;
    private int _pillarFails;
    private readonly Dictionary<Cell, int> _stuckAt = [];

    /// <summary>Cria para um corpo.</summary>
    /// <param name="body">Quem age.</param>
    /// <param name="game">O conhecimento do jogo (nulo = <see cref="VoxelGame.For(GameSession)"/>).</param>
    /// <param name="map">O mapa (nulo = um novo, da sessão).</param>
    public VoxelWorker(IVoxelBody body, VoxelGame? game = null, VoxelMap? map = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        Body = body;
        Game = game ?? VoxelGame.For(body.Session);
        Map = map ?? new VoxelMap(body.Session);
    }

    /// <summary>Quem age.</summary>
    public IVoxelBody Body { get; }

    /// <summary>O conhecimento do jogo.</summary>
    public VoxelGame Game { get; }

    /// <summary>O mapa de blocos.</summary>
    public VoxelMap Map { get; }

    /// <summary>O vocabulário de recursos (de <see cref="Game"/>).</summary>
    public VoxelVocabulary Vocabulary => Game.Vocabulary;

    /// <summary>Andamento (frase pt-BR e fração 0..1 quando sabe).</summary>
    public Action<string, double?>? Progress { get; set; }

    /// <summary>Regra extra de "pode quebrar" (além das do jogo, que respondem <c>protected</c>).</summary>
    public Func<Cell, BlockProps, bool>? CanBreak { get; set; }

    /// <summary>Pode cavar para chegar aos lugares (padrão: sim).</summary>
    public bool AllowDig { get; set; } = true;

    /// <summary>Pode fazer ponte para chegar aos lugares (padrão: sim).</summary>
    public bool AllowBuild { get; set; } = true;

    /// <summary>
    /// Pode abrir passagem numa construção quando não há outro caminho (padrão: sim)? Primeiro ele tenta dar a volta; baú, cama,
    /// porta e zona protegida o jogo nunca deixa. Vale só para PASSAR: para juntar recursos, construção continua fora.
    /// </summary>
    public bool AllowBuildings { get; set; } = true;

    /// <summary>Quantos pontos por trecho de caminhada (o caminho é refeito a cada trecho).</summary>
    public int WalkLeg { get; set; } = 12;

    /// <summary>As células que o jogo recusou quebrar (<c>protected</c>): o pathfinder desvia delas.</summary>
    public IReadOnlySet<Cell> Refused => _noBreak;

    /// <summary>
    /// Pensamentos em voz alta (frase pt-BR para FALAR): "não consegui pedra à vista (...), mas vou pensar mais: ...",
    /// "vou mudar meus planos: ...". Vão no <c>host.work_progress</c> com <c>kind = "thought"</c>.
    /// </summary>
    public Action<string>? Thought { get; set; }

    /// <summary>Informa o andamento.</summary>
    public void Report(string message, double? fraction = null) => Progress?.Invoke(message, fraction);

    /// <summary>Pensa alto (ver <see cref="Thought"/>); sem ouvinte, vira andamento.</summary>
    public void Think(string message)
    {
        if (Thought is { } t)
        {
            t(message);
        }
        else
        {
            Report(message);
        }
    }

    /// <summary>
    /// Entrega itens a uma entidade: chega perto dela e, para cada item, <c>give</c> — com <paramref name="drop"/>,
    /// solta no pé dela (o jogador pega andando). Count do resultado = itens entregues.
    /// </summary>
    public async Task<WorkResult> DeliverAsync(
        string entityId,
        IEnumerable<(string Id, int Count)> items,
        bool drop = true,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(entityId);
        ArgumentNullException.ThrowIfNull(items);
        var list = items.Where(i => i.Count > 0 && !string.IsNullOrEmpty(i.Id)).ToList();
        if (list.Count == 0)
        {
            return WorkResult.Ok("nada a entregar");
        }

        Report("indo entregar");
        await ComeToAsync(entityId, 2.0, ct).ConfigureAwait(false);
        var given = 0;
        string? last = null;
        foreach (var (id, count) in list)
        {
            var r = await Body.GiveAsync(entityId, id, count, drop, ct).ConfigureAwait(false);
            if (r.Success)
            {
                given += count;
            }
            else
            {
                last = r.Reason;
            }
        }

        return given > 0
            ? WorkResult.Ok($"entreguei {given}", given)
            : WorkResult.Fail($"não consegui entregar ({last})", last ?? "give", 0);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => Body.DisposeAsync();

    // ------------------------------------------------------------------ onde está

    /// <summary>A célula dos pés agora (nulo = o corpo sumiu).</summary>
    public async Task<Cell?> FeetAsync(CancellationToken ct = default)
    {
        var s = await Body.StateAsync(ct).ConfigureAwait(false);
        return s?.Position is { } p ? Cell.Of(p) : null;
    }

    /// <summary>Para onde o corpo está virado (sul se não souber).</summary>
    public async Task<Facing> FacingAsync(CancellationToken ct = default)
    {
        var s = await Body.StateAsync(ct).ConfigureAwait(false);
        return s?.Rotation is { } r ? Facing.FromYaw(r.Yaw) : Facing.South;
    }

    /// <summary>Quantos itens de um recurso ele carrega.</summary>
    public async Task<int> CountAsync(ResourceSpec spec, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return VoxelGame.Count(await Body.InventoryAsync(ct).ConfigureAwait(false), spec.Items);
    }

    // ------------------------------------------------------------------ ir

    /// <summary>
    /// Vai até ficar a <paramref name="arrive"/> blocos de <paramref name="target"/>, com o pathfinder do host (cava e
    /// faz ponte se <see cref="AllowDig"/>/<see cref="AllowBuild"/>). Anda em trechos e replaneja quando trava, quando o
    /// jogo recusa quebrar algo ou quando o mundo muda.
    /// </summary>
    public Task<WorkResult> GoToAsync(Vec3 target, double arrive = 1.5, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return GoToAsync(Cell.Of(target), arrive, false, ct);
    }

    // person: o alvo é alguém — chega na altura do chão dele e do mesmo lado da parede.
    private async Task<WorkResult> GoToAsync(Cell goal, double arrive, bool person, CancellationToken ct)
    {
        var failures = 0;
        var detours = 0;
        var pockets = 0;
        var nearest = double.MaxValue;
        var closest = double.MaxValue;
        var last = WorkResult.Fail("não consegui chegar", "no_path");
        int? vertical = person ? 1 : null;
        for (var round = 0; round < 80 && failures < 5; round++)
        {
            ct.ThrowIfCancellationRequested();
            if (await FeetAsync(ct).ConfigureAwait(false) is not { } feet)
            {
                return WorkResult.Fail("não sei onde estou", "lost");
            }

            // Falha só conta enquanto ele não avança: saindo de um buraco, cada degrau que deu certo renova o fôlego.
            if (feet.DistanceTo(goal) < closest - 0.9)
            {
                closest = feet.DistanceTo(goal);
                failures = 0;
            }

            // Longe: vai por etapas de até 48 blocos na direção do alvo (o mapa carregado fica de tamanho razoável).
            var legGoal = goal;
            var dist = feet.HorizontalDistanceTo(goal);
            if (dist > 48)
            {
                var k = 48 / dist;
                legGoal = new Cell(feet.X + (int)Math.Round((goal.X - feet.X) * k), goal.Y, feet.Z + (int)Math.Round((goal.Z - feet.Z) * k));
            }

            await LoadBetweenAsync(feet, legGoal, ct, failures > 0 ? 24 : 10).ConfigureAwait(false); // não deu: olha uma volta maior
            Func<Cell, bool>? sees = null;
            if (person && legGoal == goal)
            {
                goal = legGoal = await GroundAsync(goal, ct).ConfigureAwait(false);
                var at = goal;
                sees = c => Sees(c, at);
            }

            if (legGoal == goal
                && feet.HorizontalDistanceTo(goal) <= arrive + 0.5
                && Math.Abs(feet.Y - goal.Y) <= (vertical ?? Math.Max(2, arrive))
                && sees?.Invoke(feet) != false)
            {
                return WorkResult.Ok("cheguei");
            }

            var options = await PathOptionsAsync(ct).ConfigureAwait(false);
            var path = FindPath(feet, legGoal, legGoal == goal ? arrive : 3, options, legGoal == goal ? vertical : null, sees);
            if (!path.Reachable && legGoal != goal)
            {
                // A etapa intermediária pode cair dentro de um morro: aceita qualquer ponto mais perto.
                path = FindPath(feet, legGoal, 8, options, null, null);
            }

            // Preso e sem blocos para fazer degrau ou torre: tira alguns da parede e pensa de novo.
            if (!path.Reachable && AllowDig && AllowBuild && options.BuildBlocks < 4 && pockets++ < 2
                && await PocketBlocksAsync(feet, 6, ct).ConfigureAwait(false) > 0)
            {
                continue;
            }

            if (path.Steps.Count == 0)
            {
                failures++;
                if (failures >= 2)
                {
                    return WorkResult.Fail($"não achei caminho até lá ({path.Reason})", path.Reason ?? "no_path");
                }

                Map.InvalidateAround(feet, 24);
                continue;
            }

            // Caminho parcial ("até onde dá") que não chega mais perto que antes: é o pé de uma parede. Insistir não ajuda.
            if (!path.Reachable)
            {
                var reach = (path.Closest ?? feet).DistanceTo(goal);
                if (reach > nearest - 1 || reach > feet.DistanceTo(goal) - 1)
                {
                    if (++failures >= 2)
                    {
                        return WorkResult.Fail($"não achei caminho até lá ({path.Reason})", path.Reason ?? "no_path");
                    }

                    Map.InvalidateAround(feet, 24);
                    continue;
                }

                nearest = reach;
            }

            Report($"indo: faltam {feet.DistanceTo(goal):0} blocos", null);
            var done = await FollowPathAsync(path.Steps, ct).ConfigureAwait(false);
            if (!done.Success)
            {
                last = done;
                if (done.Reason != "detour" || ++detours > 40)
                {
                    failures++; // desvio de construção não é falha: agora sabe dela e o próximo caminho a evita
                }

                Map.InvalidateAround(await FeetAsync(ct).ConfigureAwait(false) ?? feet, 8);
            }
        }

        var end = await FeetAsync(ct).ConfigureAwait(false);
        return end is { } e && e.HorizontalDistanceTo(goal) <= arrive + 1.5 && Math.Abs(e.Y - goal.Y) <= (vertical ?? Math.Max(2, arrive) + 1)
               && (!person || Sees(e, goal))
            ? WorkResult.Ok("cheguei")
            : last;
    }

    // O caminho mais barato; se ele é grande demais para procurar assim, o mais direto (com mais folga de busca).
    private VoxelPath FindPath(Cell feet, Cell goal, double arrive, PathOptions options, int? vertical, Func<Cell, bool>? also)
    {
        var path = VoxelPathfinder.FindTo(Map, feet, goal, arrive, options, vertical, also);
        if (path.Reachable || path.Reason != "too_far")
        {
            return path;
        }

        var direct = VoxelPathfinder.FindTo(Map, feet, goal, arrive, options with { Greed = 5, MaxNodes = options.MaxNodes * 3 }, vertical, also);
        return direct.Reachable ? direct : path;
    }

    // O chão embaixo de alguém (pulando, voando, numa escada). Sem chão perto, onde está mesmo.
    private async Task<Cell> GroundAsync(Cell c, CancellationToken ct)
    {
        await Map.EnsureAsync(c, c.Offset(0, -24, 0), ct).ConfigureAwait(false);
        for (var k = 0; k <= 23; k++)
        {
            var at = c.Offset(0, -k, 0);
            if (!Map[at].Walkable)
            {
                break; // dentro de um bloco (degrau, laje, água): é ali
            }

            if (Map[at.Down].Floor || Map[at.Down].Liquid)
            {
                return at;
            }
        }

        return c;
    }

    // Nada sólido entre a cabeça dele e a da pessoa (as células dela não contam: pode estar numa porta ou num degrau).
    private bool Sees(Cell from, Cell to)
    {
        var steps = Math.Max(1, (int)Math.Ceiling(from.DistanceTo(to) * 4));
        for (var i = 1; i < steps; i++)
        {
            var t = (double)i / steps;
            var c = new Cell(
                (int)Math.Floor(from.X + 0.5 + ((to.X - from.X) * t)),
                (int)Math.Floor(from.Y + 1.6 + ((to.Y - from.Y) * t)),
                (int)Math.Floor(from.Z + 0.5 + ((to.Z - from.Z) * t)));
            if (c != to && c != to.Up && !Map[c].Walkable && !Map[c].Liquid)
            {
                return false;
            }
        }

        return true;
    }

    // Tira blocos baratos da parede em volta (não do chão dele): material para degrau, ponte e torre.
    private async Task<int> PocketBlocksAsync(Cell feet, int want, CancellationToken ct)
    {
        var got = 0;
        var noPick = false;
        var around = Map.Cells(feet.Offset(-2, 0, -2), feet.Offset(2, 2, 2))
            .Where(c => Game.CheapBlocks.Matches(c.Props) && InReach(feet, c.Cell) && !_costly.ContainsKey(c.Cell))
            .OrderBy(c => c.Cell.DistanceTo(feet))
            .Select(c => c.Cell)
            .ToList();
        foreach (var cell in around)
        {
            if (got >= want)
            {
                break;
            }

            // Só o que encosta em ar: o de trás ele não alcança com a mão.
            if ((noPick && Map[cell].Tier > 0)
                || !cell.Neighbors6().Any(n => Map[n].Walkable)
                || !VoxelPathfinder.SafeToBreak(Map, cell, new PathOptions { NoBreak = _noBreak, CanBreak = CanBreak }))
            {
                continue;
            }

            var r = await BreakHereAsync(cell, ct).ConfigureAwait(false);
            noPick |= r.Is("missing_tool");
            got += r.Success && r.Flag("collected") != false ? 1 : 0;
        }

        return got;
    }

    /// <summary>
    /// "Vem até mim": chega a <paramref name="distance"/> blocos da entidade (o dono, por exemplo), na altura e do lado da
    /// parede em que ela está, pelo pathfinder do host — cava, faz degrau, ponte e torre se preciso. Use quando o
    /// <c>follow</c> do jogo travar.
    /// </summary>
    public async Task<WorkResult> ComeToAsync(string entityId, double distance = 2.5, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(entityId);
        var last = WorkResult.Fail("não consegui chegar até você", "no_path");
        for (var round = 0; round < 4; round++)
        {
            var who = await Body.Session.FindEntityAsync(entityId, ct).ConfigureAwait(false);
            if (who?.Position is null)
            {
                return WorkResult.Fail("não vejo quem chamou", "not_found");
            }

            var r = await GoToAsync(Cell.Of(who.Position), distance, true, ct).ConfigureAwait(false);
            var again = await Body.Session.FindEntityAsync(entityId, ct).ConfigureAwait(false);
            if (r.Success && again?.Position is { } p && Cell.Of(p).DistanceTo(Cell.Of(who.Position)) <= 3)
            {
                return WorkResult.Ok("cheguei");
            }

            last = r;
            if (!r.Success)
            {
                if (again?.Position is not { } moved || Cell.Of(moved).DistanceTo(Cell.Of(who.Position)) <= 3)
                {
                    return r; // ela não saiu do lugar: tentar de novo dá no mesmo
                }
            }
        }

        return last;
    }

    // ------------------------------------------------------------------ quebrar

    /// <summary>
    /// Quebra um bloco: se estiver longe, vai até onde alcança (pelo pathfinder) e quebra. Atualiza o mapa. Falhas do
    /// jogo voltam no <see cref="BodyResult.Reason"/> (<c>missing_tool</c> + <c>needed</c>, <c>protected</c>...).
    /// </summary>
    public async Task<BodyResult> BreakAtAsync(Cell block, bool approach = true, CancellationToken ct = default)
    {
        if (await FeetAsync(ct).ConfigureAwait(false) is not { } feet)
        {
            return BodyResult.Fail("lost");
        }

        if (approach && !InReach(feet, block))
        {
            await LoadBetweenAsync(feet, block, ct).ConfigureAwait(false);
            var path = VoxelPathfinder.FindToReach(Map, feet, block, Body.Reach - 0.3, await PathOptionsAsync(ct).ConfigureAwait(false));
            if (!path.Reachable)
            {
                return BodyResult.Fail("unreachable");
            }

            var went = await FollowPathAsync(path.Steps, ct).ConfigureAwait(false);
            if (!went.Success)
            {
                return BodyResult.Fail(went.Reason ?? "unreachable", went.Message);
            }
        }

        var r = await BreakHereAsync(block, ct).ConfigureAwait(false);
        if (approach && r.Is("too_far"))
        {
            // O alcance do jogo é menor que o planejado (ou a altura conta diferente): chega bem perto e tenta de novo.
            if (await FeetAsync(ct).ConfigureAwait(false) is { } here)
            {
                await LoadBetweenAsync(here, block, ct).ConfigureAwait(false);
                var closer = VoxelPathfinder.FindToReach(Map, here, block, 2.0, await PathOptionsAsync(ct).ConfigureAwait(false));
                if (closer.Reachable && (await FollowPathAsync(closer.Steps, ct).ConfigureAwait(false)).Success)
                {
                    r = await BreakHereAsync(block, ct).ConfigureAwait(false);
                }
            }
        }

        return r;
    }

    // ------------------------------------------------------------------ túnel e escada

    /// <summary>
    /// Túnel reto de <paramref name="length"/> blocos na direção <paramref name="dir"/> (nulo = para onde está
    /// virado), <paramref name="width"/> x <paramref name="height"/> (ex.: 1x2, 3x3). Para na água/lava, em bloco que o
    /// jogo recusa ou sem ferramenta. <paramref name="count"/> conta os itens de um recurso que caíram no caminho.
    /// </summary>
    public async Task<WorkResult> TunnelAsync(
        Facing? dir,
        int length,
        int width = 1,
        int height = 2,
        ResourceSpec? count = null,
        CancellationToken ct = default)
    {
        if (await FeetAsync(ct).ConfigureAwait(false) is not { } feet)
        {
            return WorkResult.Fail("não sei onde estou", "lost");
        }

        var facing = dir ?? await FacingAsync(ct).ConfigureAwait(false);
        var stages = DigPatterns.Tunnel(feet, facing, Math.Max(1, length), width, height);
        return await DigStagesAsync(stages, count, int.MaxValue, $"túnel {Math.Max(1, width)}x{Math.Max(2, height)}", ct).ConfigureAwait(false);
    }

    /// <summary>Escada para baixo de <paramref name="depth"/> degraus, <paramref name="width"/> de largura.</summary>
    public async Task<WorkResult> StaircaseAsync(
        Facing? dir,
        int depth,
        int width = 1,
        ResourceSpec? count = null,
        CancellationToken ct = default)
    {
        if (await FeetAsync(ct).ConfigureAwait(false) is not { } feet)
        {
            return WorkResult.Fail("não sei onde estou", "lost");
        }

        var facing = dir ?? await FacingAsync(ct).ConfigureAwait(false);
        var stages = DigPatterns.StaircaseDown(feet, facing, Math.Max(1, depth), width);
        return await DigStagesAsync(stages, count, int.MaxValue, "escada", ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ juntar e obter

    /// <summary>
    /// "Pega <paramref name="count"/> de <paramref name="target"/>" como um jogador: primeiro o que está à vista no raio
    /// (o mais perto, seguindo o veio); sem nada à vista, cava procurando — túnel para a frente se o recurso está ali,
    /// escada para baixo se na frente é terra/superfície (<see cref="GatherOptions.Pattern"/>). Conta o que caiu e foi
    /// recolhido; ferramenta faltando → tenta fabricar (cadeia do jogo) uma vez.
    /// </summary>
    public async Task<WorkResult> GatherAsync(string target, int count, GatherOptions? options = null, CancellationToken ct = default)
    {
        var spec = Vocabulary.Resolve(target);
        if (spec is null)
        {
            return WorkResult.Fail($"não sei o que é \"{target}\" (ex.: {string.Join(", ", Vocabulary.Labels().Take(8))})", "unknown_target");
        }

        return await GatherAsync(spec, count, options, ct).ConfigureAwait(false);
    }

    /// <inheritdoc cref="GatherAsync(string, int, GatherOptions?, CancellationToken)"/>
    public async Task<WorkResult> GatherAsync(ResourceSpec spec, int count, GatherOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var o = options ?? new GatherOptions();
        var want = Math.Max(1, count);
        var start = await CountAsync(spec, ct).ConfigureAwait(false);
        var got = 0;
        var triedTool = false;
        var misses = 0;
        var lookedFar = false;
        var budget = (want * 4) + 32;
        while (got < want && budget-- > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (await FeetAsync(ct).ConfigureAwait(false) is not { } feet)
            {
                return WorkResult.Fail("não sei onde estou", "lost", got);
            }

            Report($"{spec.Label}: {got}/{want}", (double)got / want);
            // Perto primeiro; sem nada, olha mais longe até o raio pedido (uma vez: depois de cavar, só em volta).
            IReadOnlyList<ScanHit> hits = [];
            foreach (var radius in new[] { 16, 32, 64 }.Select(x => Math.Min(x, o.Radius)).Distinct().Where(x => !lookedFar || x <= 32))
            {
                hits = (await VoxelScanner.FindAsync(Map, feet, b => spec.Blocks.Matches(b), radius, radius > 16 ? 24 : 12, exposedOnly: true, limit: 24, inSight: spec.Underground, ct: ct)
                    .ConfigureAwait(false)).Where(h => !_noBreak.Contains(h.Cell) && CanBreak?.Invoke(h.Cell, Map[h.Cell]) != false).ToList();
                if (hits.Count > 0)
                {
                    break;
                }

                lookedFar |= radius > 32;
            }

            var next = hits.OrderBy(h => h.Cell.DistanceTo(feet) + Math.Abs(h.Cell.Y - feet.Y)).FirstOrDefault();
            if (next is null || o.Pattern is DigPattern.Tunnel or DigPattern.Staircase)
            {
                if (o.Pattern == DigPattern.Visible)
                {
                    break;
                }

                if (next is null && spec.Surface)
                {
                    return WorkResult.Fail(NoneAround(spec, o.Radius), "not_found", got); // árvore não nasce debaixo da terra
                }

                var dug = await DigForAsync(spec, want - got, o, ct).ConfigureAwait(false);
                got += dug.Count;
                if (!dug.Success || dug.Count == 0)
                {
                    var now = await CountAsync(spec, ct).ConfigureAwait(false);
                    got = Math.Max(got, now - start);
                    return got >= want
                        ? WorkResult.Ok($"peguei {got} de {spec.Label}", got)
                        : WorkResult.Fail(got > 0 ? $"peguei {got} de {want} de {spec.Label} ({dug.Message})" : $"não achei {spec.Label} ({dug.Message})", dug.Reason ?? "not_found", got);
                }

                continue;
            }

            if (next.Distance > 24)
            {
                await GoToAsync(next.Cell.Center, 4, ct).ConfigureAwait(false); // longe: vai por etapas; o fim é com o BreakAt
            }

            var r = await BreakAtAsync(next.Cell, approach: true, ct).ConfigureAwait(false);
            if (r.Success)
            {
                misses = 0;
                got += Gained(r, spec);
                continue;
            }

            if (r.Is("missing_tool") && !triedTool)
            {
                triedTool = true;
                var tool = await EnsureToolForAsync(next.Block, r, ct).ConfigureAwait(false);
                if (!tool.Success)
                {
                    return WorkResult.Fail($"preciso de ferramenta para {spec.Label}: {tool.Message}", "missing_tool", got);
                }

                continue;
            }

            if (r.Is("inventory_full"))
            {
                return WorkResult.Fail($"mochila cheia ({got} de {spec.Label})", "inventory_full", got);
            }

            if (r.Is("missing_tool"))
            {
                return WorkResult.Fail($"sem a ferramenta certa para {spec.Label} ({r.Text("needed") ?? "?"})", "missing_tool", got);
            }

            if (!r.Is("danger") || misses >= 3)
            {
                _noBreak.Add(next.Cell); // perigo no caminho: tenta o mesmo bloco por outro lado antes de desistir dele
            }

            if (++misses >= 8)
            {
                return WorkResult.Fail($"não consegui quebrar {spec.Label} ({r.Reason})", r.Reason ?? "failed", got);
            }
        }

        var final = await CountAsync(spec, ct).ConfigureAwait(false);
        got = Math.Max(got, final - start);
        return got >= want
            ? WorkResult.Ok($"peguei {got} de {spec.Label}", got)
            : WorkResult.Fail($"peguei {got} de {want} de {spec.Label}", "not_enough", got);
    }

    /// <summary>
    /// "Obter <paramref name="count"/> de <paramref name="target"/>": fica com PELO MENOS <paramref name="count"/>
    /// (o que já carrega conta). PENSA como um jogador: tenta um plano (à vista → lugares → cavar → túnel para outros
    /// lados → escada → procurar mais longe) e, se não der, conta o porquê e muda de plano ("não consegui ..., mas vou
    /// pensar mais: ..."); só desiste quando os planos acabam ("desisti de conseguir ..."). No caminho, garante a
    /// ferramenta pela cadeia do jogo (com a madeira que carrega primeiro) e melhora a ferramenta quando dá (picareta de
    /// pedra assim que tiver pedregulho). Com <paramref name="returnTo"/>, volta até essa entidade e, com
    /// <see cref="GatherOptions.Deliver"/> (padrão), solta o que conseguiu no pé dela.
    /// </summary>
    public async Task<WorkResult> ObtainAsync(
        string target,
        int count,
        string? returnTo = null,
        GatherOptions? options = null,
        CancellationToken ct = default)
    {
        var spec = Vocabulary.Resolve(target);
        if (spec is null)
        {
            return WorkResult.Fail($"não sei o que é \"{target}\"", "unknown_target");
        }

        var o = options ?? new GatherOptions();
        var want = Math.Max(1, count);
        var start = await CountAsync(spec, ct).ConfigureAwait(false);
        var result = start >= want
            ? WorkResult.Ok($"já tenho {start} de {spec.Label}", start)
            : await ObtainCoreAsync(spec, want, start, o, ct).ConfigureAwait(false);

        if (!string.IsNullOrEmpty(returnTo))
        {
            Report("voltando");
            if (o.Deliver && result.Count > 0)
            {
                var inv = await Body.InventoryAsync(ct).ConfigureAwait(false);
                var items = VoxelGame.Carried(inv)
                    .Where(i => spec.Items.MatchesId(i.Id))
                    .GroupBy(i => i.Id, StringComparer.Ordinal)
                    .Select(g => (g.Key, g.Sum(i => i.Count)))
                    .ToList();
                var left = Math.Min(want, items.Sum(i => i.Item2));
                var give = new List<(string, int)>();
                foreach (var (id, n) in items)
                {
                    if (left <= 0)
                    {
                        break;
                    }

                    var take = Math.Min(n, left);
                    give.Add((id, take));
                    left -= take;
                }

                var d = await DeliverAsync(returnTo, give, drop: true, ct).ConfigureAwait(false);
                if (d.Success)
                {
                    result = result with { Message = $"{result.Message}; soltei no seu pé" };
                }
            }
            else
            {
                await ComeToAsync(returnTo, 3, ct).ConfigureAwait(false);
            }
        }

        return result;
    }

    private async Task<WorkResult> ObtainCoreAsync(ResourceSpec spec, int want, int have, GatherOptions o, CancellationToken ct)
    {
        var facing = await FacingAsync(ct).ConfigureAwait(false);
        var plans = new List<(string Plan, Func<CancellationToken, Task<WorkResult>> Run)>
        {
            ($"pegar {spec.Label} que está à vista", c => VisiblePlanAsync(spec, want, o, c)),
            ($"ir a uma caverna, ravina ou paredão com {spec.Label}", c => SitesPlanAsync(spec, want, o, c)),
        };
        if (!spec.Surface)
        {
            plans.Add(("cavar procurando", c => GatherAsync(spec, want - have, o, c)));
        }

        foreach (var dir in spec.Surface ? [] : new[] { facing.Right, facing.Left, facing.Opposite })
        {
            plans.Add(($"cavar um túnel para o {dir.Word}", c => GatherAsync(spec, want - have, o with { Pattern = DigPattern.Tunnel, Direction = dir }, c)));
        }

        if (!spec.Surface)
        {
            plans.Add(("descer em escada", c => GatherAsync(spec, want - have, o with { Pattern = DigPattern.Staircase }, c)));
        }

        plans.Add(($"procurar {spec.Label} mais longe", c => FarPlanAsync(spec, want, o, c)));

        WorkResult last = WorkResult.Fail("nenhum plano", "not_found");
        var tried = new List<string>();
        for (var i = 0; i < plans.Count; i++)
        {
            var (plan, run) = plans[i];
            if (i > 0)
            {
                Think(i == 1
                    ? $"não consegui {spec.Label} ({last.Message}), mas vou pensar mais: vou {plan}"
                    : $"vou mudar meus planos: vou {plan}");
            }

            last = await run(ct).ConfigureAwait(false);
            tried.Add(plan);
            if (!_planned)
            {
                await Game.UpgradeToolsAsync(this, ct).ConfigureAwait(false);
            }

            have = await CountAsync(spec, ct).ConfigureAwait(false);
            if (have >= want)
            {
                return WorkResult.Ok($"tenho {have} de {spec.Label}", have);
            }

            // Não adianta insistir: mochila cheia, perigo, ou uma ferramenta que o jogo não deixa fazer (ex.: ferro).
            if (last.Reason is "inventory_full" or "interrupted" or "not_allowed"
                || (last.Reason == "missing_tool" && _toolOutOfReach)
                || (spec.Surface && last.Reason == "not_found"))
            {
                break;
            }
        }

        var why = last.Message;
        return WorkResult.Fail(
            have > 0 ? $"desisti de conseguir {want} de {spec.Label}: só consegui {have} ({why})" : $"desisti de conseguir {spec.Label} ({why})",
            "gave_up",
            have) with { Tried = tried, LastReason = last.Reason };
    }

    /// <summary>
    /// Consegue PELO MENOS <paramref name="count"/> de <paramref name="item"/> (um id, um material ou uma palavra do
    /// vocabulário), do começo ao fim: planeja de trás para frente (<see cref="VoxelGame.Goals"/>), faz o primeiro passo e
    /// planeja de novo com o inventário de verdade, até ter. Não volta nem entrega.
    /// </summary>
    public async Task<WorkResult> AchieveAsync(string item, int count, GatherOptions? options = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(item);
        if (Game.Goals is not { } goals)
        {
            return WorkResult.Fail("não sei como as coisas são feitas neste jogo", "unknown_target");
        }

        var key = goals.KeyOf(item);
        var want = Math.Max(1, count);
        var failures = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var round = 0; round < 64; round++)
        {
            ct.ThrowIfCancellationRequested();
            var inv = await Body.InventoryAsync(ct).ConfigureAwait(false);
            var have = goals.Count(inv, key);
            if (have >= want)
            {
                return WorkResult.Ok($"tenho {have} de {goals.Label(key)}", have);
            }

            var plan = goals.Plan(inv, key, want);
            if (!plan.Ok || plan.Steps.Count == 0)
            {
                return WorkResult.Fail(plan.Problem ?? $"não sei como conseguir {goals.Label(key)}", "unknown_target", have);
            }

            var step = plan.Steps[0];
            var before = goals.Count(inv, step.Item);
            var done = await StepAsync(goals, step, inv, options, ct).ConfigureAwait(false);
            var after = goals.Count(await Body.InventoryAsync(ct).ConfigureAwait(false), step.Item);
            if (after > before)
            {
                failures.Remove(step.Item);
                continue;
            }

            // Juntar já tentou todos os planos dele; fabricar ganha uma segunda chance (o inventário pode ter mudado no meio).
            var tries = failures[step.Item] = failures.GetValueOrDefault(step.Item) + 1;
            if (tries >= 2 || step.Kind == GoalStepKind.Gather || done.Reason is "inventory_full" or "danger" or "unsupported")
            {
                return WorkResult.Fail($"parei em {goals.Label(step.Item)}: {done.Message}", done.Reason ?? "failed", have);
            }
        }

        return WorkResult.Fail($"não consegui {goals.Label(key)}", "gave_up");
    }

    private async Task<WorkResult> StepAsync(GoalPlanner goals, GoalStep step, InventoryState inv, GatherOptions? options, CancellationToken ct)
    {
        var label = goals.Label(step.Item);
        if (step.Kind == GoalStepKind.Gather)
        {
            // "Obter" conta tudo o que é daquele recurso (ferro bruto e barras): soma o que falta ao que já conta.
            var word = goals.Sources[step.Item].Word;
            var counted = Vocabulary.Resolve(word) is { } spec ? VoxelGame.Count(inv, spec.Items) : 0;
            var outer = _planned;
            _planned = true; // o plano já conta cada ferramenta: melhorar no meio gastaria a pedra que ele acabou de juntar
            try
            {
                return await ObtainAsync(word, counted + step.Count, null, options, ct).ConfigureAwait(false);
            }
            finally
            {
                _planned = outer;
            }
        }

        var id = goals.CraftId(step.Item, inv);
        var count = goals.CraftCount(id, step.Count, inv);
        Report(step.Kind == GoalStepKind.Smelt ? $"fundindo {label}" : $"fabricando {label}");
        for (var attempt = 0; ; attempt++)
        {
            var made = step.Kind == GoalStepKind.Smelt
                ? await Body.SmeltAsync(id, count, ct).ConfigureAwait(false)
                : await Body.CraftAsync(id, count, ct).ConfigureAwait(false);
            if (made.Success)
            {
                return WorkResult.Ok($"fiz {label}", count);
            }

            if (attempt == 0 && made.Is("no_space_for_table"))
            {
                await MakeRoomAsync(ct).ConfigureAwait(false);
                continue;
            }

            var why = made.Text("missing") is { Length: > 0 } m ? $"falta {m}"
                : made.Is("no_station") ? "não deu para usar a fornalha (o ModBridge do jogo está desatualizado?)"
                : made.Message ?? made.Reason ?? "o jogo não deixou";
            return WorkResult.Fail($"não deu para {(step.Kind == GoalStepKind.Smelt ? "fundir" : "fazer")} {label} ({why})", made.Reason ?? "craft");
        }
    }

    /// <summary>
    /// Buraco ou túnel apertado, sem onde pôr a mesa/fornalha: abre um nicho do lado (chão firme, sem água encostada); sem
    /// parede que sirva (dentro da água, na beira), anda até um lugar seco com espaço. Falso = não achou jeito.
    /// </summary>
    internal async Task<bool> MakeRoomAsync(CancellationToken ct)
    {
        if (await FeetAsync(ct).ConfigureAwait(false) is not { } feet)
        {
            return false;
        }

        Report("abrindo espaço para a mesa");
        await Map.EnsureAroundAsync(feet, 12, 6, ct).ConfigureAwait(false);
        var facing = await FacingAsync(ct).ConfigureAwait(false);
        var sides = new[] { facing, facing.Right, facing.Left, facing.Opposite };
        foreach (var niche in sides.SelectMany(d => new[] { feet.Step(d), feet.Step(d).Up }))
        {
            var block = Map[niche];
            if (AllowDig && block.Breakable && !block.Replaceable && Map[niche.Down].Floor && !_noBreak.Contains(niche)
                && !Map[niche.Up].Falls && !niche.Neighbors6().Any(n => Map[n].Liquid)
                && (await BreakAtAsync(niche, approach: false, ct).ConfigureAwait(false)).Success)
            {
                return true;
            }
        }

        bool Dry(Cell c) => Map[c.Down].Floor && Map[c].Walkable && !Map[c].Liquid && Map[c.Up].Walkable && !Map[c.Up].Liquid;
        var spots = Map.Cells(feet.Offset(-12, -4, -12), feet.Offset(12, 6, 12))
            .Select(c => c.Item1)
            .Where(c => c != feet && Dry(c) && sides.Count(d => Dry(c.Step(d))) >= 2)
            .OrderBy(c => c.DistanceTo(feet))
            .Take(3)
            .ToList();
        foreach (var spot in spots)
        {
            if ((await GoToAsync(spot.Feet, 0.8, ct).ConfigureAwait(false)).Success)
            {
                return true;
            }
        }

        return false;
    }

    private static string NoneAround(ResourceSpec spec, int radius) =>
        spec.Surface ? $"não tem {spec.Label} num raio de {radius} blocos; me leva para mais perto" : $"não vi {spec.Label} por perto";

    // Plano 1: o que está à vista, em raios crescentes (garante a ferramenta antes).
    private async Task<WorkResult> VisiblePlanAsync(ResourceSpec spec, int want, GatherOptions o, CancellationToken ct)
    {
        WorkResult last = WorkResult.Fail(NoneAround(spec, 64), "not_found");
        foreach (var radius in new[] { 16, 32, 48, 64 })
        {
            if (await FeetAsync(ct).ConfigureAwait(false) is not { } feet)
            {
                return WorkResult.Fail("não sei onde estou", "lost");
            }

            var have = await CountAsync(spec, ct).ConfigureAwait(false);
            Report($"procurando {spec.Label} até {radius} blocos", (double)have / want);
            var hits = await VoxelScanner.FindAsync(Map, feet, b => spec.Blocks.Matches(b), radius, 24, exposedOnly: true, limit: 8, inSight: spec.Underground, ct: ct)
                .ConfigureAwait(false);
            if (hits.Count == 0)
            {
                continue;
            }

            var tool = await EnsureToolForAsync(hits[0].Block, null, ct).ConfigureAwait(false);
            if (!tool.Success)
            {
                return tool;
            }

            if (hits[0].Distance > o.Radius - 2)
            {
                await GoToAsync(hits[0].Cell.Center, 3, ct).ConfigureAwait(false);
            }

            last = await GatherAsync(spec, want - have, o with { Pattern = DigPattern.Visible }, ct).ConfigureAwait(false);
            if (await CountAsync(spec, ct).ConfigureAwait(false) >= want || last.Reason is "missing_tool" or "inventory_full" or "danger")
            {
                return last;
            }
        }

        return last;
    }

    // Plano 2: lugares (caverna, ravina, paredão) com o alvo à vista.
    private async Task<WorkResult> SitesPlanAsync(ResourceSpec spec, int want, GatherOptions o, CancellationToken ct)
    {
        if (await FeetAsync(ct).ConfigureAwait(false) is not { } feet)
        {
            return WorkResult.Fail("não sei onde estou", "lost");
        }

        var sites = await VoxelScanner.SitesAsync(Map, feet, 48, b => spec.Blocks.Matches(b), 24, ct).ConfigureAwait(false);
        WorkResult last = WorkResult.Fail($"não vi caverna, ravina nem paredão com {spec.Label}", "not_found");
        foreach (var site in sites.Where(s => s.Visible > 0).Take(2))
        {
            Report($"indo a {SiteWord(site.Kind)} ({site.Distance:0} blocos)");
            var went = await GoToAsync(site.Stand.Feet, 2, ct).ConfigureAwait(false);
            if (!went.Success)
            {
                last = went;
                continue;
            }

            var have = await CountAsync(spec, ct).ConfigureAwait(false);
            last = await GatherAsync(spec, want - have, o with { Pattern = DigPattern.Visible }, ct).ConfigureAwait(false);
            if (await CountAsync(spec, ct).ConfigureAwait(false) >= want)
            {
                return last;
            }
        }

        return last;
    }

    // Último plano: vai mais longe (até 64) atrás do recurso e tenta de novo à vista.
    private async Task<WorkResult> FarPlanAsync(ResourceSpec spec, int want, GatherOptions o, CancellationToken ct)
    {
        var went = await ExploreAsync(spec.Key, 64, ct).ConfigureAwait(false);
        if (!went.Success)
        {
            return went;
        }

        var have = await CountAsync(spec, ct).ConfigureAwait(false);
        return await GatherAsync(spec, want - have, o with { Pattern = DigPattern.Visible }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// "Procura e vai": acha <paramref name="target"/> num raio (um recurso do vocabulário ou uma forma de terreno:
    /// <c>caverna</c>, <c>ravina</c>, <c>paredao</c>/<c>montanha</c>) e vai até lá, sem minerar. Recurso: o bloco à vista
    /// mais perto, senão o lugar com mais dele à vista.
    /// </summary>
    public async Task<WorkResult> ExploreAsync(string target, int radius = 48, CancellationToken ct = default)
    {
        if (await FeetAsync(ct).ConfigureAwait(false) is not { } feet)
        {
            return WorkResult.Fail("não sei onde estou", "lost");
        }

        radius = Math.Clamp(radius, 8, 64);
        var shape = ShapeOf(target);
        if (shape is not null)
        {
            Report($"procurando {SiteWord(shape)}");
            var places = await VoxelScanner.SitesAsync(Map, feet, radius, null, 24, ct).ConfigureAwait(false);
            foreach (var site in places.Where(p => p.Kind == shape).OrderBy(p => p.Distance).Take(3))
            {
                var went = await GoToAsync(site.Stand.Feet, 2, ct).ConfigureAwait(false);
                if (went.Success)
                {
                    return WorkResult.Ok($"achei {SiteWord(shape)} a {site.Distance:0} blocos e cheguei", 1);
                }
            }

            return WorkResult.Fail($"não achei {SiteWord(shape)} a até {radius} blocos", "not_found");
        }

        var spec = Vocabulary.Resolve(target);
        if (spec is null)
        {
            return WorkResult.Fail($"não sei o que é \"{target}\"", "unknown_target");
        }

        Report($"procurando {spec.Label}");
        var hits = await VoxelScanner.FindAsync(Map, feet, b => spec.Blocks.Matches(b), radius, 24, exposedOnly: true, limit: 16, inSight: spec.Underground, ct: ct)
            .ConfigureAwait(false);
        foreach (var hit in hits.Take(3))
        {
            var path = VoxelPathfinder.FindToReach(Map, feet, hit.Cell, Body.Reach - 0.5, await PathOptionsAsync(ct).ConfigureAwait(false));
            if (!path.Reachable)
            {
                continue;
            }

            var went = await FollowPathAsync(path.Steps, ct).ConfigureAwait(false);
            if (went.Success)
            {
                return WorkResult.Ok($"achei {spec.Label} ({hits.Count} à vista) e cheguei perto", hits.Count);
            }
        }

        var sites = await VoxelScanner.SitesAsync(Map, feet, radius, b => spec.Blocks.Matches(b), 24, ct).ConfigureAwait(false);
        foreach (var site in sites.Where(x => x.Visible > 0).Take(2))
        {
            var went = await GoToAsync(site.Stand.Feet, 2, ct).ConfigureAwait(false);
            if (went.Success)
            {
                return WorkResult.Ok($"achei {SiteWord(site.Kind)} com {site.Visible} de {spec.Label} à vista", site.Visible);
            }
        }

        return hits.Count > 0
            ? WorkResult.Fail($"vi {spec.Label} mas não consegui chegar", "no_path")
            : WorkResult.Fail($"não achei {spec.Label} a até {radius} blocos", "not_found");
    }

    /// <summary>A forma de terreno de um texto (<c>cave</c>, <c>ravine</c>, <c>cliff</c>) ou nulo.</summary>
    public static string? ShapeOf(string text)
    {
        var words = VoxelVocabulary.Normalize(text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && words[0] is "um" or "uma" or "o" or "a" or "uns" or "umas" or "algum" or "alguma")
        {
            words.RemoveAt(0);
        }

        return ShapeWord(string.Join(' ', words));
    }

    private static string? ShapeWord(string word) => word switch
    {
        "caverna" or "cavernas" or "gruta" or "cave" or "caves" => "cave",
        "ravina" or "ravinas" or "desfiladeiro" or "fenda" or "ravine" => "ravine",
        "paredao" or "montanha" or "montanhas" or "morro" or "encosta" or "cliff" or "mountain" => "cliff",
        _ => null,
    };

    private static string SiteWord(string kind) => kind switch
    {
        "cave" => "uma caverna",
        "ravine" => "uma ravina",
        "cliff" => "um paredão",
        _ => kind,
    };

    // ------------------------------------------------------------------ por dentro

    /// <summary>Garante a ferramenta para o bloco (pelo que o jogo informou: ferramenta e nível).</summary>
    private async Task<WorkResult> EnsureToolForAsync(BlockProps block, BodyResult? failure, CancellationToken ct)
    {
        var tool = block.Tool;
        var tier = block.Tier;
        if (failure?.Text("needed") is { Length: > 0 } needed)
        {
            // "stone_pickaxe" → pickaxe nível 2.
            foreach (var kind in new[] { "pickaxe", "axe", "shovel", "hoe" })
            {
                var t = Game.ToolTier(needed, kind);
                if (t > 0)
                {
                    tool = kind;
                    tier = t;
                    break;
                }
            }
        }

        if (string.IsNullOrEmpty(tool) || tier <= 0)
        {
            return WorkResult.Ok("não precisa de ferramenta");
        }

        var inv = await Body.InventoryAsync(ct).ConfigureAwait(false);
        if (Game.BestTier(inv, tool) >= tier)
        {
            return WorkResult.Ok("tenho a ferramenta");
        }

        Report($"preciso de {Game.ToolLabel(tool, tier)}");
        var made = await Game.EnsureToolAsync(this, tool, tier, ct).ConfigureAwait(false);
        _toolOutOfReach = !made.Success && tier >= 3; // já tentou a cadeia toda (ferro, fornalha): outro plano não muda isso
        return made;
    }

    // Sem nada à vista: cava procurando, como um jogador.
    private async Task<WorkResult> DigForAsync(ResourceSpec spec, int left, GatherOptions o, CancellationToken ct)
    {
        if (await FeetAsync(ct).ConfigureAwait(false) is not { } feet)
        {
            return WorkResult.Fail("não sei onde estou", "lost");
        }

        var dir = o.Direction ?? await FacingAsync(ct).ConfigureAwait(false);
        var bulk = !spec.Underground;
        var width = o.Width > 0 ? o.Width : (bulk ? 3 : 1);
        var height = o.Height > 0 ? o.Height : (bulk ? 3 : 2);
        await Map.EnsureAroundAsync(feet, 6, 6, ct).ConfigureAwait(false);

        var pattern = o.Pattern;
        if (pattern is DigPattern.Auto or DigPattern.Visible)
        {
            // Na frente (até 3 blocos, na altura dos pés/cabeça) tem o recurso? túnel. Senão: escada para baixo — até achar
            // o recurso (ou a camada boa, para minério de subsolo).
            var ahead = Enumerable.Range(1, 3)
                .SelectMany(i => new[] { feet.Step(dir, i), feet.Step(dir, i).Up })
                .Any(c => spec.Blocks.Matches(Map[c]));
            var deepEnough = spec.BestY is not { } best || feet.Y <= best + 4;
            pattern = ahead || (spec.Underground && deepEnough) ? DigPattern.Tunnel : DigPattern.Staircase;
        }

        if (pattern == DigPattern.Staircase)
        {
            var depth = o.MaxDepth;
            if (spec.Underground && spec.BestY is { } best && feet.Y > best)
            {
                depth = Math.Min(o.MaxDepth, feet.Y - best);
            }

            Report($"cavando escada {width} de largura para achar {spec.Label}");
            var stairs = DigPatterns.StaircaseDown(feet, dir, Math.Max(1, depth), width);

            // Para de descer quando o recurso aparece na frente (vira túnel na próxima volta).
            var r = await DigStagesAsync(stairs, spec, left, "escada", ct, stopWhen: c => FoundAhead(c, dir, spec)).ConfigureAwait(false);
            return r.Count > 0 || r.Success ? r with { Success = true } : r;
        }

        Report($"cavando túnel {width}x{height} para {dir.Name}");
        var tunnel = DigPatterns.Tunnel(feet, dir, Math.Min(o.MaxDigStages, Math.Max(4, left)), width, height);
        return await DigStagesAsync(tunnel, spec, left, $"túnel {width}x{height}", ct).ConfigureAwait(false);
    }

    private bool FoundAhead(Cell stand, Facing dir, ResourceSpec spec) =>
        Enumerable.Range(1, 2).SelectMany(i => new[] { stand.Step(dir, i), stand.Step(dir, i).Up }).Any(c => spec.Blocks.Matches(Map[c]));

    /// <summary>Executa as etapas: quebra o que falta (de cima para baixo), põe chão se faltar e anda para a etapa.</summary>
    private async Task<WorkResult> DigStagesAsync(
        IReadOnlyList<DigStage> stages,
        ResourceSpec? count,
        int enough,
        string label,
        CancellationToken ct,
        Func<Cell, bool>? stopWhen = null)
    {
        if (stages.Count == 0)
        {
            return WorkResult.Ok("nada a cavar");
        }

        var got = 0;
        var done = 0;
        foreach (var stage in stages)
        {
            ct.ThrowIfCancellationRequested();
            await Map.EnsureAroundAsync(stage.Stand, 4, 4, ct).ConfigureAwait(false);
            for (var pass = 0; pass < 4; pass++)
            {
                var pending = stage.Break.Where(c => !Map[c].Walkable).ToList();
                if (pending.Count == 0)
                {
                    break;
                }

                foreach (var cell in pending)
                {
                    if (Map[cell].Walkable)
                    {
                        continue; // caiu algo e já saiu, ou quebrou junto
                    }

                    if (!VoxelPathfinder.SafeToBreak(Map, cell, new PathOptions { NoBreak = _noBreak, CanBreak = CanBreak }))
                    {
                        var why = Map[cell].Liquid || cell.Neighbors6().Any(n => Map[n].Liquid) ? "água/lava" : Map[cell].Unbreakable ? "bloco inquebrável" : "bloco protegido";
                        return Stop(done, got, $"parei o {label}: {why} na frente", "danger");
                    }

                    var r = await BreakHereAsync(cell, ct).ConfigureAwait(false);
                    if (!r.Success)
                    {
                        if (r.Is("missing_tool"))
                        {
                            var tool = await EnsureToolForAsync(Map[cell], r, ct).ConfigureAwait(false);
                            if (tool.Success)
                            {
                                r = await BreakHereAsync(cell, ct).ConfigureAwait(false);
                            }

                            if (!r.Success)
                            {
                                return Stop(done, got, $"parei o {label}: falta {Game.ToolLabel(Map[cell].Tool, Map[cell].Tier)}", "missing_tool");
                            }
                        }
                        else if (r.Is("too_far"))
                        {
                            continue; // a próxima passada, mais perto
                        }
                        else if (r.Is("no_block"))
                        {
                            Map.SetAir(cell);
                            continue;
                        }
                        else
                        {
                            _noBreak.Add(cell);
                            return Stop(done, got, $"parei o {label}: o jogo não deixou quebrar ({r.Reason})", r.Reason ?? "refused");
                        }
                    }

                    if (count is not null)
                    {
                        got += Gained(r, count);
                    }
                }

                // Cascalho/areia podem ter caído: relê em volta.
                Map.InvalidateAround(stage.Stand, 2);
                await Map.EnsureAroundAsync(stage.Stand, 3, 3, ct).ConfigureAwait(false);
            }

            if (stage.Break.Any(c => !Map[c].Walkable))
            {
                return Stop(done, got, $"parei o {label}: não consegui abrir o caminho", "blocked");
            }

            // Chão: se a etapa não tem chão (caverna, buraco), põe um bloco barato.
            if (!Map[stage.Stand.Down].Floor)
            {
                var placed = await PlaceFloorAsync(stage.Stand, ct).ConfigureAwait(false);
                if (!placed.Success)
                {
                    return Stop(done, got, $"parei o {label}: buraco embaixo e {placed.Message}", placed.Reason ?? "hole");
                }
            }

            var walked = await Body.WalkAsync([stage.Stand.Feet], 0.4, ct).ConfigureAwait(false);
            if (!walked.Success && !(await FeetAsync(ct).ConfigureAwait(false) is { } at && at == stage.Stand))
            {
                return Stop(done, got, $"parei o {label}: não consegui andar ({walked.Reason})", walked.Reason ?? "stuck");
            }

            done++;
            if (count is not null)
            {
                Report($"{label}: {done}/{stages.Count}; {count.Label}: {got}", (double)done / stages.Count);
            }

            if (got >= enough || (stopWhen?.Invoke(stage.Stand) ?? false))
            {
                break;
            }
        }

        return WorkResult.Ok($"cavei {done} {(done == 1 ? "etapa" : "etapas")} ({label})", got);

        static WorkResult Stop(int done, int got, string message, string reason) =>
            new(done > 0 || got > 0, message, got, reason);
    }

    private async Task<WorkResult> PlaceFloorAsync(Cell stand, CancellationToken ct)
    {
        var inv = await Body.InventoryAsync(ct).ConfigureAwait(false);
        var block = VoxelGame.Carried(inv).FirstOrDefault(i => Game.CheapBlocks.MatchesId(i.Id))?.Id;
        if (block is null)
        {
            return WorkResult.Fail("sem bloco para pôr", "missing_block");
        }

        var target = stand.Down;

        // Apoio: um vizinho sólido do buraco; a face é a que encosta no buraco.
        foreach (var f in Facing.All)
        {
            var support = target.Step(f);
            if (Map[support].Solid)
            {
                var r = await Body.PlaceAsync(target, block, f.Opposite.Name, ct).ConfigureAwait(false);
                if (r.Success)
                {
                    Map.Set(target, block);
                    return WorkResult.Ok("pus o chão");
                }
            }
        }

        var any = await Body.PlaceAsync(target, block, null, ct).ConfigureAwait(false);
        if (any.Success)
        {
            Map.Set(target, block);
            return WorkResult.Ok("pus o chão");
        }

        return WorkResult.Fail($"não deu para pôr o bloco ({any.Reason})", "cannot_place");
    }

    // Segue os passos do pathfinder: junta os de só andar em trechos; quebra e põe quando o passo pede.
    private async Task<WorkResult> FollowPathAsync(IReadOnlyList<PathStep> steps, CancellationToken ct)
    {
        var walk = new List<Vec3>();
        foreach (var step in steps)
        {
            ct.ThrowIfCancellationRequested();
            if (step.IsWalk)
            {
                walk.Add(step.Stand.Feet);
                if (walk.Count >= WalkLeg)
                {
                    var leg = await FlushWalkAsync(walk, ct).ConfigureAwait(false);
                    if (!leg.Success)
                    {
                        return leg;
                    }
                }

                continue;
            }

            var flushed = await FlushWalkAsync(walk, ct).ConfigureAwait(false);
            if (!flushed.Success)
            {
                return flushed;
            }

            foreach (var cell in step.Break)
            {
                if (Map[cell].Walkable)
                {
                    continue;
                }

                var r = await BreakPathAsync(cell, ct).ConfigureAwait(false);
                if (r.Is("detour"))
                {
                    return WorkResult.Fail("tem construção no caminho", "detour");
                }

                if (!r.Success && !r.Is("no_block") && !r.Is("inventory_full"))
                {
                    if (!r.Is("too_far"))
                    {
                        _noBreak.Add(cell);
                    }

                    return WorkResult.Fail($"não consegui quebrar o caminho ({r.Reason})", r.Reason ?? "refused");
                }
            }

            if (step.Place is { } place)
            {
                var inv = await Body.InventoryAsync(ct).ConfigureAwait(false);
                var block = VoxelGame.Carried(inv).FirstOrDefault(i => Game.CheapBlocks.MatchesId(i.Id))?.Id;
                if (block is null)
                {
                    return WorkResult.Fail("sem bloco para a ponte", "missing_block");
                }

                var placed = await Body.PlaceAsync(place, block, step.PlaceFace, ct).ConfigureAwait(false);
                if (!placed.Success)
                {
                    if (place == step.Stand.Down && step.PlaceFace == "up")
                    {
                        _pillarFails++; // jogo sem a torre, ou algo não deixa: depois da segunda, sem ela
                    }

                    return WorkResult.Fail($"não consegui pôr a ponte ({placed.Reason})", "cannot_place");
                }

                Map.Set(place, block);
            }

            walk.Add(step.Stand.Feet);
            var moved = await FlushWalkAsync(walk, ct).ConfigureAwait(false);
            if (!moved.Success)
            {
                return moved;
            }
        }

        return await FlushWalkAsync(walk, ct).ConfigureAwait(false);
    }

    private async Task<WorkResult> FlushWalkAsync(List<Vec3> walk, CancellationToken ct)
    {
        if (walk.Count == 0)
        {
            return WorkResult.Ok("parado");
        }

        var points = walk.ToList();
        walk.Clear();
        var r = await Body.WalkAsync(points, 0.5, ct).ConfigureAwait(false);
        if (r.Success)
        {
            return WorkResult.Ok("andei");
        }

        if (r.Is("unsafe") && await FeetAsync(ct).ConfigureAwait(false) is { } at)
        {
            // O jogo não deixou passar dali (queda, lava...): não insiste no mesmo lugar, o próximo caminho dá a volta.
            var near = Enumerable.Range(0, points.Count).MinBy(i => points[i].DistanceTo(at.Feet));
            foreach (var p in points.Skip(near).Take(2).Select(p => Cell.Of(p)).Where(c => c != at))
            {
                _avoid.Add(p);
            }
        }

        if (r.Is("stuck") && await FeetAsync(ct).ConfigureAwait(false) is { } here)
        {
            // Um degrau que não deu, ou travou duas vezes no mesmo passo: o próximo caminho é outro.
            var near = Enumerable.Range(0, points.Count).MinBy(i => points[i].DistanceTo(here.Feet));
            var next = points.Skip(near).Select(p => Cell.Of(p)).Where(c => c != here).Cast<Cell?>().FirstOrDefault();
            if (next is { } step && (_stuckAt[step] = _stuckAt.GetValueOrDefault(step) + 1) >= (step.Y > here.Y ? 1 : 2))
            {
                _avoid.Add(step);
            }
        }

        return r.Is("unsafe")
            ? WorkResult.Fail($"perigo no caminho ({r.Text("hazard") ?? "?"})", "danger")
            : WorkResult.Fail($"travei andando ({r.Reason})", r.Reason ?? "stuck");
    }

    // Quebra uma célula para PASSAR. Construção: na primeira recusa só anota (o próximo caminho dá a volta: "detour"); se
    // ainda assim o caminho passa por ali, é porque não há outro melhor, e aí ele abre.
    private async Task<BodyResult> BreakPathAsync(Cell cell, CancellationToken ct)
    {
        var known = AllowBuildings && _costly.ContainsKey(cell);
        if (known && _costly[cell] >= BuildingCost && !_saidBuilding)
        {
            _saidBuilding = true;
            Think("não achei outro caminho: vou ter que abrir passagem numa construção");
        }

        if (Forbidden(cell))
        {
            return BodyResult.Fail("detour");
        }

        var r = await Body.BreakPathAsync(cell, known, ct).ConfigureAwait(false);
        if (r.Success || r.Is("no_block") || r.Is("inventory_full"))
        {
            Map.SetAir(cell);
            if (Map[cell.Up].Falls)
            {
                Map.InvalidateAround(cell, 1);
            }
        }
        else if (r.Is("protected"))
        {
            switch (r.Text("protection"))
            {
                case "player_placed" or "building" when AllowBuildings && !known:
                    MarkBuilding(cell, r.Text("protection") == "building" ? 8 : 3);
                    return BodyResult.Fail("detour");
                case "near_building" when AllowBuildings && !known:
                    foreach (var (near, props) in Map.Cells(cell.Offset(-2, -2, -2), cell.Offset(2, 2, 2)))
                    {
                        if (props.Breakable)
                        {
                            _costly.TryAdd(near, NearBuildingCost);
                        }
                    }

                    _costly.TryAdd(cell, NearBuildingCost);
                    return BodyResult.Fail("detour");
                default:
                    _noBreak.Add(cell);
                    break;
            }
        }
        else if (r.Is("unbreakable"))
        {
            _noBreak.Add(cell);
        }

        return r;
    }

    // Um bloco de construção quase nunca está só: o que encosta nele e é do mesmo tipo (a parede) também conta, senão ele
    // descobriria a parede bloco a bloco, indo e voltando na frente dela.
    private void MarkBuilding(Cell first, int radius)
    {
        var id = Map.IdAt(first);
        var open = new Queue<Cell>([first]);
        _costly[first] = BuildingCost;
        while (open.TryDequeue(out var cell))
        {
            foreach (var n in cell.Neighbors6())
            {
                if (Map.IdAt(n) == id && Math.Max(Math.Abs(n.X - first.X), Math.Max(Math.Abs(n.Y - first.Y), Math.Abs(n.Z - first.Z))) <= radius
                    && _costly.GetValueOrDefault(n) < BuildingCost)
                {
                    _costly[n] = BuildingCost;
                    open.Enqueue(n);
                }
            }
        }
    }

    // A regra de quem mandou (CanBreak) vale até o último instante: nada proibido chega a ir para o jogo.
    private bool Forbidden(Cell cell)
    {
        if (CanBreak is null || CanBreak(cell, Map[cell]))
        {
            return false;
        }

        _noBreak.Add(cell);
        return true;
    }

    // Quebra uma célula ao alcance e anota no mapa.
    private async Task<BodyResult> BreakHereAsync(Cell cell, CancellationToken ct)
    {
        if (Forbidden(cell))
        {
            return BodyResult.Fail("protected");
        }

        var r = await Body.BreakAsync(cell, collect: true, ct).ConfigureAwait(false);
        if (r.Success || r.Is("no_block"))
        {
            Map.SetAir(cell);
            if (Map[cell.Up].Falls)
            {
                Map.InvalidateAround(cell, 1);
            }
        }
        else if (r.Is("protected") || r.Is("unbreakable"))
        {
            _noBreak.Add(cell);
        }

        return r;
    }

    private static int Gained(BodyResult r, ResourceSpec spec) =>
        r.Flag("collected") == false ? 0 : r.Drops.Where(d => spec.Items.MatchesId(d.Id)).Sum(d => d.Count);

    private bool InReach(Cell feet, Cell block)
    {
        var eye = new Vec3(feet.X + 0.5, feet.Y + VoxelBodies.EyeHeight, feet.Z + 0.5);
        return eye.DistanceTo(block.Center) <= Body.Reach;
    }

    private async Task<PathOptions> PathOptionsAsync(CancellationToken ct)
    {
        var carried = VoxelGame.Carried(await Body.InventoryAsync(ct).ConfigureAwait(false)).ToList();
        var blocks = AllowBuild ? carried.Where(i => Game.CheapBlocks.MatchesId(i.Id)).Sum(i => i.Count) : 0;
        var pick = carried.Any(i => i.Id.EndsWith("pickaxe", StringComparison.Ordinal));

        return new PathOptions
        {
            AllowDig = AllowDig,
            AllowBuild = AllowBuild && blocks > 0,
            BuildBlocks = blocks,
            AllowPillar = Body.CanPillar && _pillarFails < 2,
            Costly = _costly,
            DigFactor = pick ? null : p => p.Tool == "pickaxe" ? 5 : 1, // na mão: bem mais devagar
            NoBreak = _noBreak,
            Avoid = _avoid,
            CanBreak = CanBreak,
        };
    }

    // Carrega a caixa entre dois pontos (com folga), limitada para não ler o mundo inteiro.
    private Task LoadBetweenAsync(Cell a, Cell b, CancellationToken ct, int margin = 10)
    {
        var min = new Cell(Math.Min(a.X, b.X) - margin, Math.Min(a.Y, b.Y) - 8, Math.Min(a.Z, b.Z) - margin);
        var max = new Cell(Math.Max(a.X, b.X) + margin, Math.Max(a.Y, b.Y) + 8, Math.Max(a.Z, b.Z) + margin);
        return Map.EnsureAsync(min, max, ct);
    }
}
