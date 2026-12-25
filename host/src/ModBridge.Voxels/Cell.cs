using ModBridge.Protocol.V1;

namespace ModBridge.Voxels;

/// <summary>
/// Uma célula (bloco) do mundo, em coordenadas inteiras. Para um corpo de 2 blocos de altura, a célula "de pé" é a dos
/// pés: os pés em (x, 64.0, z) ficam na célula y = 64, a cabeça na 65 e o chão na 63.
/// </summary>
public readonly record struct Cell(int X, int Y, int Z)
{
    /// <summary>A célula que contém o ponto (cada eixo arredondado para baixo).</summary>
    public static Cell Of(Vec3 p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return new((int)Math.Floor(p.X), (int)Math.Floor(p.Y + 1e-6), (int)Math.Floor(p.Z));
    }

    /// <summary>O canto mínimo do bloco (o formato que o jogo usa para "posição do bloco").</summary>
    public Vec3 Corner => new(X, Y, Z);

    /// <summary>O centro do bloco.</summary>
    public Vec3 Center => new(X + 0.5, Y + 0.5, Z + 0.5);

    /// <summary>Onde ficam os pés de quem está de pé nesta célula (centro do chão do bloco).</summary>
    public Vec3 Feet => new(X + 0.5, Y, Z + 0.5);

    /// <summary>A célula de cima.</summary>
    public Cell Up => new(X, Y + 1, Z);

    /// <summary>A célula de baixo.</summary>
    public Cell Down => new(X, Y - 1, Z);

    /// <summary>Deslocada.</summary>
    public Cell Offset(int dx, int dy, int dz) => new(X + dx, Y + dy, Z + dz);

    /// <summary>Um passo na direção (horizontal).</summary>
    public Cell Step(Facing f, int n = 1) => new(X + (f.Dx * n), Y, Z + (f.Dz * n));

    /// <summary>As 6 vizinhas (cima, baixo e as 4 do lado).</summary>
    public IEnumerable<Cell> Neighbors6()
    {
        yield return Up;
        yield return Down;
        foreach (var f in Facing.All)
        {
            yield return Step(f);
        }
    }

    /// <summary>Distância entre centros.</summary>
    public double DistanceTo(Cell o)
    {
        double dx = X - o.X, dy = Y - o.Y, dz = Z - o.Z;
        return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }

    /// <summary>Distância horizontal entre centros.</summary>
    public double HorizontalDistanceTo(Cell o)
    {
        double dx = X - o.X, dz = Z - o.Z;
        return Math.Sqrt((dx * dx) + (dz * dz));
    }

    /// <summary>Distância de Manhattan.</summary>
    public int Manhattan(Cell o) => Math.Abs(X - o.X) + Math.Abs(Y - o.Y) + Math.Abs(Z - o.Z);

    /// <inheritdoc />
    public override string ToString() => $"({X}, {Y}, {Z})";
}

/// <summary>
/// Uma direção horizontal (os 4 pontos cardeais): <c>Dx</c>/<c>Dz</c> em -1, 0 ou 1. Os nomes são os do protocolo
/// (<c>north</c> = -Z, <c>south</c> = +Z, <c>east</c> = +X, <c>west</c> = -X), os mesmos das faces de <c>place</c>.
/// </summary>
public readonly record struct Facing(int Dx, int Dz)
{
    /// <summary>-Z.</summary>
    public static readonly Facing North = new(0, -1);

    /// <summary>+Z.</summary>
    public static readonly Facing South = new(0, 1);

    /// <summary>+X.</summary>
    public static readonly Facing East = new(1, 0);

    /// <summary>-X.</summary>
    public static readonly Facing West = new(-1, 0);

    /// <summary>As quatro.</summary>
    public static IReadOnlyList<Facing> All { get; } = [North, East, South, West];

    /// <summary>O nome da face (<c>north</c>, <c>south</c>, <c>east</c>, <c>west</c>).</summary>
    public string Name => (Dx, Dz) switch
    {
        (0, -1) => "north",
        (0, 1) => "south",
        (1, 0) => "east",
        (-1, 0) => "west",
        _ => string.Empty,
    };

    /// <summary>O nome em pt-BR (<c>norte</c>, <c>sul</c>, <c>leste</c>, <c>oeste</c>).</summary>
    public string Word => Name switch
    {
        "north" => "norte",
        "south" => "sul",
        "east" => "leste",
        "west" => "oeste",
        _ => string.Empty,
    };

    /// <summary>A oposta.</summary>
    public Facing Opposite => new(-Dx, -Dz);

    /// <summary>A da esquerda (girando 90° vista de cima, com +Z para "baixo" no mapa).</summary>
    public Facing Left => new(Dz, -Dx);

    /// <summary>A da direita.</summary>
    public Facing Right => new(-Dz, Dx);

    /// <summary>
    /// A direção para onde aponta um yaw em graus, na convenção do Minecraft e do mock (yaw 0 = +Z/sul, cresce no
    /// sentido horário visto de cima: 90 = -X/oeste, 180 = -Z/norte, 270 = +X/leste). Outro jogo com outra convenção:
    /// use <see cref="Toward(double, double)"/>.
    /// </summary>
    public static Facing FromYaw(double yaw)
    {
        var a = yaw * Math.PI / 180;
        return Toward(-Math.Sin(a), Math.Cos(a));
    }

    /// <summary>A direção cardeal mais próxima de um vetor (dx, dz).</summary>
    public static Facing Toward(double dx, double dz)
    {
        if (Math.Abs(dx) < 1e-9 && Math.Abs(dz) < 1e-9)
        {
            return South;
        }

        return Math.Abs(dx) >= Math.Abs(dz) ? (dx >= 0 ? East : West) : (dz >= 0 ? South : North);
    }

    /// <summary>A direção cardeal de <paramref name="from"/> para <paramref name="to"/>.</summary>
    public static Facing Toward(Vec3 from, Vec3 to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        return Toward(to.X - from.X, to.Z - from.Z);
    }

    /// <summary>Lê um nome (<c>north</c>/<c>norte</c>, <c>south</c>/<c>sul</c>, <c>east</c>/<c>leste</c>, <c>west</c>/<c>oeste</c>).</summary>
    public static Facing? Parse(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "north" or "norte" or "n" => North,
        "south" or "sul" or "s" => South,
        "east" or "leste" or "l" or "e" => East,
        "west" or "oeste" or "o" or "w" => West,
        _ => null,
    };

    /// <inheritdoc />
    public override string ToString() => Name;
}
