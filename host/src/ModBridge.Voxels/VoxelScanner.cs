namespace ModBridge.Voxels;

/// <summary>Um bloco achado.</summary>
/// <param name="Cell">Onde.</param>
/// <param name="Block">O tipo.</param>
/// <param name="Distance">Distância do centro da busca.</param>
/// <param name="Exposed">Tem face livre (dá para minerar sem cavar até ele).</param>
public sealed record ScanHit(Cell Cell, BlockProps Block, double Distance, bool Exposed);

/// <summary>Um lugar promissor para procurar.</summary>
/// <param name="Kind"><c>cave</c> (ar fechado abaixo da superfície), <c>ravine</c> (fenda funda e aberta) ou <c>cliff</c> (paredão exposto).</param>
/// <param name="Stand">Onde ficar.</param>
/// <param name="Visible">Quantos blocos do alvo à vista de lá (raio 8).</param>
/// <param name="Distance">Distância do centro da busca.</param>
public sealed record ScanSite(string Kind, Cell Stand, int Visible, double Distance);

/// <summary>
/// Procurar no mapa de blocos (o que era o <c>scan</c>/<c>explore</c> do mod, agora no host): blocos que casam um
/// alvo, do mais perto ao mais longe, e lugares (caverna, ravina, paredão).
/// </summary>
public static class VoxelScanner
{
    /// <summary>
    /// Os blocos que casam <paramref name="match"/> num raio (esfera achatada: ±<paramref name="height"/> em y), do mais
    /// perto ao mais longe. Carrega a região se preciso. <paramref name="exposedOnly"/>: só com uma face no ar ligado a
    /// <paramref name="center"/> (nada de caverna fechada); <paramref name="inSight"/>: e em linha reta dos olhos de quem está lá.
    /// </summary>
    public static async Task<IReadOnlyList<ScanHit>> FindAsync(
        VoxelMap map,
        Cell center,
        Func<BlockProps, bool> match,
        int radius,
        int height = 16,
        bool exposedOnly = false,
        int limit = 256,
        bool inSight = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(match);
        await map.EnsureAroundAsync(center, radius, height, ct).ConfigureAwait(false);
        return Find(map, center, match, radius, height, exposedOnly, limit, inSight);
    }

    /// <summary>O mesmo que <see cref="FindAsync"/>, só no que já está carregado.</summary>
    public static IReadOnlyList<ScanHit> Find(
        VoxelMap map,
        Cell center,
        Func<BlockProps, bool> match,
        int radius,
        int height = 16,
        bool exposedOnly = false,
        int limit = 256,
        bool inSight = false)
    {
        var hits = new List<ScanHit>();
        var air = exposedOnly || inSight ? OpenAir.From(map, center, radius + 1, height + 1) : null;
        var r2 = (double)radius * radius;
        foreach (var (cell, props) in map.Cells(center.Offset(-radius, -height, -radius), center.Offset(radius, height, radius)))
        {
            if (!match(props))
            {
                continue;
            }

            double dx = cell.X - center.X, dz = cell.Z - center.Z;
            if ((dx * dx) + (dz * dz) > r2)
            {
                continue;
            }

            var exposed = IsExposed(map, cell);
            if (air is not null && (!exposed || !IsExposed(map, cell, air) || (inSight && !air.Sees(map, center, cell))))
            {
                continue;
            }

            hits.Add(new ScanHit(cell, props, cell.DistanceTo(center), exposed));
        }

        return hits.OrderBy(h => h.Distance).Take(Math.Max(1, limit)).ToList();
    }

    /// <summary>Tem alguma face encostada no ar <paramref name="air"/>.</summary>
    private static bool IsExposed(VoxelMap map, Cell c, OpenAir air) => c.Neighbors6().Any(n => map[n].Walkable && air.Contains(n));

    /// <summary>Tem alguma face encostada em ar/líquido não perigoso.</summary>
    public static bool IsExposed(VoxelMap map, Cell c)
    {
        foreach (var n in c.Neighbors6())
        {
            var p = map[n];
            if (p.Walkable)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Lugares promissores no raio: cavernas (ar sob a superfície com chão), ravinas (fenda funda aberta para o céu) e
    /// paredões (degrau de 4+ blocos na superfície). <paramref name="target"/> conta quantos blocos do alvo estão à vista
    /// de cada lugar; ordenados por mais alvos à vista e depois mais perto. Só lugares ligados pelo ar a
    /// <paramref name="center"/>: uma caverna fechada ninguém conhece.
    /// </summary>
    public static async Task<IReadOnlyList<ScanSite>> SitesAsync(
        VoxelMap map,
        Cell center,
        int radius,
        Func<BlockProps, bool>? target = null,
        int height = 24,
        CancellationToken ct = default)
    {
        await map.EnsureAroundAsync(center, radius, height, ct).ConfigureAwait(false);
        var surface = new Dictionary<(int, int), int>();
        for (var x = center.X - radius; x <= center.X + radius; x++)
        {
            for (var z = center.Z - radius; z <= center.Z + radius; z++)
            {
                for (var y = center.Y + height; y >= center.Y - height; y--)
                {
                    var c = new Cell(x, y, z);
                    if (map[c].Solid && map[c.Up].Walkable && map[c.Up.Up].Walkable && map.IsLoaded(c))
                    {
                        // primeira de cima para baixo com 2 livres acima: a superfície
                        surface[(x, z)] = y;
                        break;
                    }
                }
            }
        }

        var air = OpenAir.From(map, center, radius + 1, height + 1);
        var found = new Dictionary<(int, int, string), ScanSite>();
        foreach (var ((x, z), top) in surface)
        {
            // Ar fechado sob a superfície: caverna; aberto e fundo: ravina.
            var depthOpen = 0;
            for (var y = top; y >= center.Y - height; y--)
            {
                var c = new Cell(x, y, z);
                if (map[c].Walkable)
                {
                    depthOpen++;
                    continue;
                }

                break;
            }

            if (depthOpen >= 6)
            {
                var floor = top - depthOpen + 1;
                Add(found, map, "ravine", new Cell(x, floor, z), center, target, air);
            }

            for (var y = top - 4; y >= center.Y - height; y--)
            {
                var c = new Cell(x, y, z);
                if (map[c].Walkable && map[c.Up].Walkable && map[c.Down].Floor && !map[c.Up.Up].Walkable)
                {
                    Add(found, map, "cave", c, center, target, air);
                    break;
                }
            }

            foreach (var f in Facing.All)
            {
                if (surface.TryGetValue((x + f.Dx, z + f.Dz), out var other) && other - top >= 4)
                {
                    Add(found, map, "cliff", new Cell(x, top + 1, z), center, target, air);
                    break;
                }
            }
        }

        return found.Values.OrderByDescending(s => s.Visible).ThenBy(s => s.Distance).ToList();
    }

    private static void Add(Dictionary<(int, int, string), ScanSite> found, VoxelMap map, string kind, Cell stand, Cell center, Func<BlockProps, bool>? target, OpenAir air)
    {
        if (!air.Contains(stand) && !air.Contains(stand.Up))
        {
            return;
        }

        var key = ((int)Math.Floor(stand.X / 8.0), (int)Math.Floor(stand.Z / 8.0), kind);
        var visible = 0;
        if (target is not null)
        {
            foreach (var (cell, props) in map.Cells(stand.Offset(-8, -4, -8), stand.Offset(8, 6, 8)))
            {
                if (target(props) && IsExposed(map, cell, air))
                {
                    visible++;
                }
            }
        }

        var site = new ScanSite(kind, stand, visible, stand.DistanceTo(center));
        if (!found.TryGetValue(key, out var old) || old.Visible < visible || (old.Visible == visible && old.Distance > site.Distance))
        {
            found[key] = site;
        }
    }
}
