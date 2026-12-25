namespace ModBridge.Voxels;

/// <summary>
/// O ar ligado ao lugar onde alguém está (passando por ar, água e o que não é sólido), dentro de uma caixa: o que dá para
/// conhecer sem atravessar parede. Uma caverna fechada debaixo dos pés fica de fora; a árvore atrás do morro, não.
/// </summary>
public sealed class OpenAir
{
    private readonly Cell _min;
    private readonly int _sx;
    private readonly int _sy;
    private readonly int _sz;
    private readonly bool[] _open;

    private OpenAir(Cell min, Cell max)
    {
        _min = min;
        _sx = max.X - min.X + 1;
        _sy = max.Y - min.Y + 1;
        _sz = max.Z - min.Z + 1;
        _open = new bool[_sx * _sy * _sz];
    }

    /// <summary>Espalha a partir de <paramref name="feet"/> (os pés de quem olha), só no que já está carregado.</summary>
    public static OpenAir From(VoxelMap map, Cell feet, int radius, int height)
    {
        ArgumentNullException.ThrowIfNull(map);
        var air = new OpenAir(feet.Offset(-radius, -height, -radius), feet.Offset(radius, height, radius));
        var queue = new Queue<Cell>();

        // Os pés podem estar num bloco parcial (laje, terra arada): a cabeça e os lados valem de partida.
        foreach (var start in new[] { feet, feet.Up }.Concat(feet.Up.Neighbors6()))
        {
            air.Visit(map, start, queue);
        }

        while (queue.TryDequeue(out var c))
        {
            foreach (var n in c.Neighbors6())
            {
                air.Visit(map, n, queue);
            }
        }

        return air;
    }

    /// <summary>A célula faz parte deste ar?</summary>
    public bool Contains(Cell c) => Index(c) is var i and >= 0 && _open[i];

    /// <summary>
    /// Dá para ver o bloco <paramref name="target"/> dos olhos de quem está em <paramref name="feet"/>: uma linha reta até
    /// uma das faces dele que dão para este ar, sem bloco sólido no meio.
    /// </summary>
    public bool Sees(VoxelMap map, Cell feet, Cell target)
    {
        ArgumentNullException.ThrowIfNull(map);
        double ex = feet.X + 0.5, ey = feet.Y + 1.5, ez = feet.Z + 0.5;
        foreach (var n in target.Neighbors6())
        {
            if (!Contains(n))
            {
                continue;
            }

            // O centro da face, um pouco para o lado do ar.
            var tx = target.X + 0.5 + ((n.X - target.X) * 0.55);
            var ty = target.Y + 0.5 + ((n.Y - target.Y) * 0.55);
            var tz = target.Z + 0.5 + ((n.Z - target.Z) * 0.55);
            if (Clear(map, target, ex, ey, ez, tx, ty, tz))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Clear(VoxelMap map, Cell target, double ex, double ey, double ez, double tx, double ty, double tz)
    {
        double dx = tx - ex, dy = ty - ey, dz = tz - ez;
        var steps = (int)Math.Ceiling(Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz)) * 5); // a cada 20 cm
        for (var i = 1; i < steps; i++)
        {
            var t = (double)i / steps;
            var c = new Cell((int)Math.Floor(ex + (dx * t)), (int)Math.Floor(ey + (dy * t)), (int)Math.Floor(ez + (dz * t)));
            if (c != target && map[c].Solid)
            {
                return false;
            }
        }

        return true;
    }

    private void Visit(VoxelMap map, Cell c, Queue<Cell> queue)
    {
        var i = Index(c);
        if (i < 0 || _open[i])
        {
            return;
        }

        var p = map[c];
        if (p.Known && !p.Solid)
        {
            _open[i] = true;
            queue.Enqueue(c);
        }
    }

    private int Index(Cell c)
    {
        int x = c.X - _min.X, y = c.Y - _min.Y, z = c.Z - _min.Z;
        return x < 0 || y < 0 || z < 0 || x >= _sx || y >= _sy || z >= _sz ? -1 : (((y * _sz) + z) * _sx) + x;
    }
}
