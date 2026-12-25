namespace ModBridge.Voxels;

/// <summary>Opções do <see cref="VoxelPathfinder"/>.</summary>
public sealed record PathOptions
{
    /// <summary>Pode cavar no caminho (quebrar o que está na frente, descer cavando).</summary>
    public bool AllowDig { get; init; }

    /// <summary>Pode construir ponte (pôr bloco no buraco do chão à frente).</summary>
    public bool AllowBuild { get; init; }

    /// <summary>Quantos blocos de construção há (cada ponte gasta um; o caminho não usa mais que isso).</summary>
    public int BuildBlocks { get; init; } = int.MaxValue;

    /// <summary>Queda máxima sem dano (blocos).</summary>
    public int MaxDrop { get; init; } = 3;

    /// <summary>Limite de nós explorados (custo de CPU).</summary>
    public int MaxNodes { get; init; } = 40_000;

    /// <summary>Custo de andar 1 bloco.</summary>
    public double WalkCost { get; init; } = 1;

    /// <summary>Custo extra de cavar um bloco (somado à dureza).</summary>
    public double DigCost { get; init; } = 3;

    /// <summary>Custo extra de uma ponte.</summary>
    public double BuildCost { get; init; } = 5;

    /// <summary>Pode subir em torre: pular e pôr um bloco embaixo dele (com <see cref="AllowBuild"/>; gasta um bloco).</summary>
    public bool AllowPillar { get; init; }

    /// <summary>
    /// Células que dá para quebrar, mas só se não houver outro jeito (ex.: construção do jogador), com o custo extra.
    /// </summary>
    public IReadOnlyDictionary<Cell, double>? Costly { get; init; }

    /// <summary>Quanto a dureza pesa num bloco (ex.: pedra sem picareta: bem mais). Nulo = 1.</summary>
    public Func<BlockProps, double>? DigFactor { get; init; }

    /// <summary>
    /// Peso da estimativa até o alvo: 1 = o caminho mais barato; mais = vai mais reto e explora bem menos (para alvos longe
    /// por dentro da pedra).
    /// </summary>
    public double Greed { get; init; } = 1;

    /// <summary>Custo extra de passar por água.</summary>
    public double WaterCost { get; init; } = 6;

    /// <summary>Células que não podem ser quebradas (ex.: o jogo respondeu <c>protected</c>).</summary>
    public IReadOnlySet<Cell>? NoBreak { get; init; }

    /// <summary>Onde não ficar de pé (ex.: o jogo recusou passar ali: <c>unsafe</c>).</summary>
    public IReadOnlySet<Cell>? Avoid { get; init; }

    /// <summary>Regra extra de "pode quebrar" (ex.: não quebrar madeira de casa). Nulo = só as do jogo.</summary>
    public Func<Cell, BlockProps, bool>? CanBreak { get; init; }
}

/// <summary>
/// Um passo do caminho: quebrar <see cref="Break"/> (de onde está), pôr <see cref="Place"/> (o chão que falta, encostado
/// na face <see cref="PlaceFace"/> do bloco de apoio) e então ficar de pé em <see cref="Stand"/>.
/// </summary>
/// <param name="Stand">Onde ficam os pés depois do passo.</param>
/// <param name="Break">O que quebrar antes de andar (de cima para baixo).</param>
/// <param name="Place">O bloco a pôr (ponte), ou nulo.</param>
/// <param name="PlaceFace">A face do bloco de apoio onde encostar o <see cref="Place"/>.</param>
public sealed record PathStep(Cell Stand, IReadOnlyList<Cell> Break, Cell? Place = null, string? PlaceFace = null)
{
    /// <summary>Só andar (nada a quebrar ou pôr).</summary>
    public bool IsWalk => Break.Count == 0 && Place is null;
}

/// <summary>O resultado do <see cref="VoxelPathfinder"/>.</summary>
/// <param name="Reachable">Achou caminho até o objetivo.</param>
/// <param name="Steps">Os passos, sem a posição inicial.</param>
/// <param name="Cost">O custo total.</param>
/// <param name="Reason">Sem caminho: <c>no_path</c>, <c>too_far</c> (limite de nós), <c>start_blocked</c>.</param>
/// <param name="Closest">Sem caminho: a célula alcançável mais perto do objetivo (para ir "até onde dá").</param>
public sealed record VoxelPath(bool Reachable, IReadOnlyList<PathStep> Steps, double Cost, string? Reason, Cell? Closest = null)
{
    /// <summary>Quantos blocos o caminho quebra.</summary>
    public int DigCount => Steps.Sum(s => s.Break.Count);

    /// <summary>Quantas pontes o caminho faz.</summary>
    public int BuildCount => Steps.Count(s => s.Place is not null);

    /// <summary>Os pontos (pés) de cada passo.</summary>
    public IReadOnlyList<Cell> Cells => Steps.Select(s => s.Stand).ToList();
}

/// <summary>
/// Pathfinder do host (A*) para um corpo de 2 blocos de altura, sobre o <see cref="VoxelMap"/>: anda nas 4 direções,
/// sobe 1 bloco (ou em torre, com <see cref="PathOptions.AllowPillar"/>), desce até <see cref="PathOptions.MaxDrop"/>, nada; com <see cref="PathOptions.AllowDig"/> cava (o que
/// está na frente, degrau para baixo, buraco reto para baixo) e com <see cref="PathOptions.AllowBuild"/> faz ponte. Só
/// usa o que está carregado no mapa (o resto é parede): carregue antes a caixa entre o início e o fim
/// (<see cref="VoxelWorker"/> já faz isso). Nunca quebra bloco encostado em líquido nem anda ao lado de perigo.
/// </summary>
public static class VoxelPathfinder
{
    /// <summary>Caminho até ficar a <paramref name="arrive"/> blocos (horizontal) da célula alvo, na mesma altura ±1.</summary>
    /// <param name="map">O mapa.</param>
    /// <param name="start">Onde estão os pés.</param>
    /// <param name="target">A célula alvo.</param>
    /// <param name="arrive">A distância que serve (horizontal).</param>
    /// <param name="options">As opções.</param>
    /// <param name="vertical">A diferença de altura que serve (nulo = a mesma distância, no mínimo 1).</param>
    /// <param name="also">O que mais a célula de chegada precisa cumprir (ex.: ver o alvo).</param>
    public static VoxelPath FindTo(
        VoxelMap map, Cell start, Cell target, double arrive, PathOptions? options = null, int? vertical = null, Func<Cell, bool>? also = null)
    {
        var tolerance = Math.Max(0, arrive);
        var height = vertical ?? Math.Max(1, (int)Math.Ceiling(tolerance));
        return Find(
            map,
            start,
            c => c.HorizontalDistanceTo(target) <= tolerance + 1e-6 && Math.Abs(c.Y - target.Y) <= height && also?.Invoke(c) != false,
            c => c.DistanceTo(target),
            options);
    }

    /// <summary>Caminho até uma célula de onde o corpo alcança (<paramref name="reach"/>, dos olhos) o bloco <paramref name="block"/>.</summary>
    public static VoxelPath FindToReach(VoxelMap map, Cell start, Cell block, double reach, PathOptions? options = null)
    {
        var center = block.Center;
        return Find(
            map,
            start,
            c =>
            {
                var eye = new ModBridge.Protocol.V1.Vec3(c.X + 0.5, c.Y + VoxelBodies.EyeHeight, c.Z + 0.5);
                return eye.DistanceTo(center) <= reach && !(c == block || c.Up == block);
            },
            c => Math.Max(0, c.DistanceTo(block) - reach + 1),
            options);
    }

    /// <summary>Caminho genérico: até a primeira célula que cumpre <paramref name="goal"/>.</summary>
    public static VoxelPath Find(VoxelMap map, Cell start, Func<Cell, bool> goal, Func<Cell, double> heuristic, PathOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(goal);
        ArgumentNullException.ThrowIfNull(heuristic);
        var o = options ?? new PathOptions();
        if (goal(start))
        {
            return new VoxelPath(true, [], 0, null, start);
        }

        var open = new PriorityQueue<Node, double>();
        var best = new Dictionary<Cell, double>();
        var first = new Node(start, null, null, 0, 0);
        open.Enqueue(first, heuristic(start));
        best[start] = 0;
        var closest = first;
        var closestH = heuristic(start);
        var expanded = 0;
        while (open.TryDequeue(out var node, out _))
        {
            if (best.TryGetValue(node.Cell, out var g) && g < node.Cost - 1e-9)
            {
                continue; // havia um melhor
            }

            if (goal(node.Cell))
            {
                return Build(node, true, null);
            }

            var h = heuristic(node.Cell);
            if (h < closestH)
            {
                closestH = h;
                closest = node;
            }

            if (++expanded > o.MaxNodes)
            {
                return Fail(closest, "too_far");
            }

            foreach (var (next, step, cost) in Moves(map, node.Cell, o))
            {
                var used = node.Built + (step.Place is null ? 0 : 1);
                if (used > o.BuildBlocks)
                {
                    continue;
                }

                var total = node.Cost + cost;
                if (best.TryGetValue(next, out var known) && known <= total)
                {
                    continue;
                }

                best[next] = total;
                open.Enqueue(new Node(next, node, step, total, used), total + (o.Greed * heuristic(next)));
            }
        }

        return Fail(closest, "no_path");
    }

    /// <summary>Dá para ficar de pé na célula (pés e cabeça livres, chão firme, nada perigoso em volta).</summary>
    public static bool CanStand(VoxelMap map, Cell feet) =>
        map[feet].Walkable && map[feet.Up].Walkable && map[feet.Down].Floor && !NearDanger(map, feet);

    /// <summary>Dá para quebrar sem risco: quebrável, nenhum líquido encostado, nada de regra contra.</summary>
    public static bool SafeToBreak(VoxelMap map, Cell c, PathOptions? o = null)
    {
        var p = map[c];
        if (!p.Breakable || p.Dangerous)
        {
            return false;
        }

        if (o?.NoBreak?.Contains(c) == true || (o?.CanBreak is { } rule && !rule(c, p)))
        {
            return false;
        }

        foreach (var n in c.Neighbors6())
        {
            var np = map[n];
            if (np.Liquid || (np.Dangerous && !np.Solid))
            {
                return false; // água/lava entra no buraco; fogo
            }
        }

        // Cascalho/areia em cima desaba no buraco: aceitável (o executor confere de novo), mas não areia sobre o vazio.
        return true;
    }

    private static bool NearDanger(VoxelMap map, Cell feet)
    {
        foreach (var c in new[] { feet, feet.Up })
        {
            foreach (var f in Facing.All)
            {
                var p = map[c.Step(f)];
                if (p.Dangerous && !p.Solid)
                {
                    return true; // fogo/lava ao lado (cacto sólido é parede: só não encostar, o jogo empurra pouco)
                }
            }
        }

        return map[feet.Down].Dangerous;
    }

    private static IEnumerable<(Cell Next, PathStep Step, double Cost)> Moves(VoxelMap map, Cell s, PathOptions o)
    {
        // 0. Dentro da água: boia até a superfície (dali os passos de nadar e de sair na margem valem).
        if (map[s].Liquid && !map[s].Dangerous && (map[s.Up].Walkable || (map[s.Up].Liquid && !map[s.Up].Dangerous)))
        {
            yield return (s.Up, new PathStep(s.Up, []), o.WalkCost);
        }

        foreach (var f in Facing.All)
        {
            var n = s.Step(f);
            var avoid = o.Avoid?.Contains(n) == true;

            // 1. Plano: os pés e a cabeça em n; chão em n.Down.
            var flatBreak = new List<Cell>(2);
            var flatCost = o.WalkCost;
            if (!avoid && Clear(map, n.Up, o, flatBreak, ref flatCost) && Clear(map, n, o, flatBreak, ref flatCost) && !NearDanger(map, n))
            {
                var floor = map[n.Down];
                if (floor.Floor)
                {
                    yield return (n, new PathStep(n, flatBreak), flatCost + Water(map, n, o));
                }
                else if (flatBreak.Count == 0 && floor.Walkable)
                {
                    // 2. Queda: desce pela coluna até achar chão (sem cavar).
                    for (var k = 1; k <= o.MaxDrop; k++)
                    {
                        var land = n.Offset(0, -k, 0);
                        if (!map[land].Walkable)
                        {
                            break;
                        }

                        if (map[land.Down].Floor && !NearDanger(map, land))
                        {
                            yield return (land, new PathStep(land, []), o.WalkCost + (0.5 * k) + Water(map, land, o));
                            break;
                        }

                        if (map[land.Down].Liquid && !map[land.Down].Dangerous && map[land.Down.Down].Floor)
                        {
                            break; // água rasa: deixa para o caso da natação abaixo
                        }
                    }

                    // 3. Ponte: põe um bloco no buraco, apoiado no chão de onde está. Sem chão firme embaixo de s, s é
                    // uma ponte que este caminho acabou de pôr (só assim um nó fica de pé no vazio): também apoia.
                    var support = map[s.Down];
                    if (o.AllowBuild && floor.Replaceable && !floor.Dangerous && (support.Floor || (support.Replaceable && !support.Liquid)))
                    {
                        yield return (n, new PathStep(n, [], n.Down, f.Name), o.WalkCost + o.BuildCost);
                    }
                }
                else if (floor.Liquid && !floor.Dangerous && flatBreak.Count == 0)
                {
                    // Nadar na superfície: aceito, caro.
                    yield return (n, new PathStep(n, []), o.WalkCost + o.WaterCost);
                }
            }

            // 4. Subir 1: precisa de espaço acima da cabeça de onde está (s+2) e da célula de cima da frente.
            var up = n.Up;
            var upBreak = new List<Cell>(3);
            var upCost = o.WalkCost + 0.5;
            if (map[n].Floor && o.Avoid?.Contains(up) != true)
            {
                if (Clear(map, s.Offset(0, 2, 0), o, upBreak, ref upCost)
                    && Clear(map, up.Up, o, upBreak, ref upCost)
                    && Clear(map, up, o, upBreak, ref upCost)
                    && !NearDanger(map, up))
                {
                    yield return (up, new PathStep(up, upBreak), upCost);
                }
            }

            // 5. Degrau para baixo cavando: passa pela coluna da frente (n, n.Up) e desce para n.Down.
            if (o.AllowDig)
            {
                var down = n.Down;
                var downBreak = new List<Cell>(3);
                var downCost = o.WalkCost + 0.5;
                if (!map[down.Down].Floor || map[down].Walkable)
                {
                    continue; // sem chão embaixo (ou já é livre: o caso 2 cobre)
                }

                if (Clear(map, n.Up, o, downBreak, ref downCost)
                    && Clear(map, n, o, downBreak, ref downCost)
                    && Clear(map, down, o, downBreak, ref downCost)
                    && !NearDanger(map, down))
                {
                    yield return (down, new PathStep(down, downBreak), downCost);
                }
            }
        }

        // 7. Torre: pula e põe um bloco onde estava. A célula dos pés está livre (ou o caminho acabou de cavá-la).
        if (o.AllowBuild && o.AllowPillar && !map[s].Liquid && (map[s].Replaceable || !map[s].Walkable) && o.Avoid?.Contains(s.Up) != true)
        {
            var below = map[s.Down];
            var topBreak = new List<Cell>(1);
            var towerCost = o.WalkCost + o.BuildCost;
            if ((below.Floor || (below.Replaceable && !below.Liquid))
                && Clear(map, s.Offset(0, 2, 0), o, topBreak, ref towerCost)
                && !NearDanger(map, s.Up))
            {
                yield return (s.Up, new PathStep(s.Up, topBreak, s, "up"), towerCost);
            }
        }

        // 6. Buraco reto para baixo (cavar o próprio chão): só com chão firme logo abaixo.
        if (o.AllowDig)
        {
            var below = s.Down;
            if (map[below].Solid && SafeToBreak(map, below, o) && map[below.Down].Floor)
            {
                yield return (below, new PathStep(below, [below]), o.WalkCost + DigCostOf(map[below], below, o) + 1);
            }
        }
    }

    // A célula fica livre para o corpo: já é (custo 0) ou dá para quebrar (anota e soma o custo).
    private static bool Clear(VoxelMap map, Cell c, PathOptions o, List<Cell> toBreak, ref double cost)
    {
        var p = map[c];
        if (p.Walkable)
        {
            return true;
        }

        if (!o.AllowDig || !SafeToBreak(map, c, o))
        {
            return false;
        }

        toBreak.Add(c);
        cost += DigCostOf(p, c, o);
        return true;
    }

    private static double DigCostOf(BlockProps p, Cell c, PathOptions o) =>
        o.DigCost + (Hardness(p) * (o.DigFactor?.Invoke(p) ?? 1)) + (p.Falls ? 2 : 0) + (o.Costly?.GetValueOrDefault(c) ?? 0);

    private static double Hardness(BlockProps p) => Math.Clamp(p.Hardness, 0, 50);

    private static double Water(VoxelMap map, Cell feet, PathOptions o) =>
        map[feet].Liquid || map[feet.Up].Liquid ? o.WaterCost : 0;

    private static VoxelPath Fail(Node closest, string reason)
    {
        var partial = Build(closest, false, reason);
        return partial with { Closest = closest.Cell };
    }

    private static VoxelPath Build(Node end, bool reachable, string? reason)
    {
        var steps = new List<PathStep>();
        for (var n = end; n.Step is not null; n = n.Parent!)
        {
            steps.Add(n.Step);
        }

        steps.Reverse();
        return new VoxelPath(reachable, steps, end.Cost, reason, end.Cell);
    }

    private sealed record Node(Cell Cell, Node? Parent, PathStep? Step, double Cost, int Built);
}
