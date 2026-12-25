using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Protocolo 1.8: os blocos de uma região, como <see cref="WorldApi.GetBlocksAsync"/> devolve. Coordenadas são as do
/// mundo (inteiras, o canto do bloco). <see cref="IdAt"/> devolve o id do bloco (<c>""</c> = desconhecido: fora da
/// região, fora do mundo ou região não carregada). <see cref="AirId"/> é o ar do jogo (a primeira entrada da paleta).
/// </summary>
public sealed class BlockRegion
{
    /// <summary>Máximo de células num pedido ao jogo (o SDK divide regiões maiores).</summary>
    public const int MaxCellsPerRequest = 32768;

    /// <summary>Máximo de células num <see cref="WorldApi.GetBlocksAsync"/> (dividido em vários pedidos).</summary>
    public const int MaxCells = 1_048_576;

    private readonly ushort[] _cells;
    private readonly string[] _palette;
    private readonly Dictionary<string, BlockInfo> _info;

    private BlockRegion(
        string world,
        int x,
        int y,
        int z,
        int sizeX,
        int sizeY,
        int sizeZ,
        string[] palette,
        ushort[] cells,
        Dictionary<string, BlockInfo> info)
    {
        World = world;
        MinX = x;
        MinY = y;
        MinZ = z;
        SizeX = sizeX;
        SizeY = sizeY;
        SizeZ = sizeZ;
        _palette = palette;
        _cells = cells;
        _info = info;
    }

    /// <summary>Mundo da leitura.</summary>
    public string World { get; }

    /// <summary>Canto mínimo, x.</summary>
    public int MinX { get; }

    /// <summary>Canto mínimo, y.</summary>
    public int MinY { get; }

    /// <summary>Canto mínimo, z.</summary>
    public int MinZ { get; }

    /// <summary>Tamanho em x.</summary>
    public int SizeX { get; }

    /// <summary>Tamanho em y.</summary>
    public int SizeY { get; }

    /// <summary>Tamanho em z.</summary>
    public int SizeZ { get; }

    /// <summary>O id do ar do jogo (ex.: <c>"minecraft:air"</c>).</summary>
    public string AirId => _palette.Length > 0 ? _palette[0] : string.Empty;

    /// <summary>Os ids distintos da região (o primeiro é o ar; <c>""</c> = desconhecido).</summary>
    public IReadOnlyList<string> Palette => _palette;

    /// <summary>As propriedades por id (só com <c>includeInfo</c>).</summary>
    public IReadOnlyDictionary<string, BlockInfo> Info => _info;

    /// <summary>A célula (x, y, z) do mundo está dentro da região.</summary>
    public bool Contains(int x, int y, int z) =>
        x >= MinX && y >= MinY && z >= MinZ && x < MinX + SizeX && y < MinY + SizeY && z < MinZ + SizeZ;

    /// <summary>O id do bloco em (x, y, z); <c>""</c> = desconhecido ou fora da região.</summary>
    public string IdAt(int x, int y, int z)
    {
        if (!Contains(x, y, z))
        {
            return string.Empty;
        }

        var i = (x - MinX) + (SizeX * ((z - MinZ) + (SizeZ * (y - MinY))));
        return _palette[_cells[i]];
    }

    /// <summary>As propriedades de um id (nulo se o pedido não trouxe <c>includeInfo</c> ou o id não aparece).</summary>
    public BlockInfo? InfoOf(string id) => _info.TryGetValue(id, out var info) ? info : null;

    /// <summary>Uma região a partir de uma resposta de <c>GetBlocks</c> (útil para testes e para quem chama o gRPC cru).</summary>
    public static BlockRegion From(BlocksResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var builder = new Builder(
            (int)Math.Floor(response.Origin?.X ?? 0),
            (int)Math.Floor(response.Origin?.Y ?? 0),
            (int)Math.Floor(response.Origin?.Z ?? 0),
            Math.Max(0, response.SizeX),
            Math.Max(0, response.SizeY),
            Math.Max(0, response.SizeZ));
        builder.Add(response);
        return builder.Build();
    }

    /// <summary>Todas as células: (x, y, z, id).</summary>
    public IEnumerable<(int X, int Y, int Z, string Id)> Cells()
    {
        for (var y = 0; y < SizeY; y++)
        {
            for (var z = 0; z < SizeZ; z++)
            {
                for (var x = 0; x < SizeX; x++)
                {
                    yield return (MinX + x, MinY + y, MinZ + z, _palette[_cells[x + (SizeX * (z + (SizeZ * y)))]]);
                }
            }
        }
    }

    /// <summary>
    /// Divide uma região em pedaços de até <see cref="MaxCellsPerRequest"/> células (camadas em y; cada camada larga
    /// é dividida em x e z).
    /// </summary>
    internal static IEnumerable<(int X, int Y, int Z, int SizeX, int SizeY, int SizeZ)> Split(
        int x, int y, int z, int sizeX, int sizeY, int sizeZ)
    {
        var stepX = Math.Min(sizeX, 32);
        var stepZ = Math.Min(sizeZ, 32);
        var stepY = Math.Max(1, Math.Min(sizeY, MaxCellsPerRequest / (stepX * stepZ)));
        for (var by = 0; by < sizeY; by += stepY)
        {
            for (var bz = 0; bz < sizeZ; bz += stepZ)
            {
                for (var bx = 0; bx < sizeX; bx += stepX)
                {
                    yield return (x + bx, y + by, z + bz,
                        Math.Min(stepX, sizeX - bx), Math.Min(stepY, sizeY - by), Math.Min(stepZ, sizeZ - bz));
                }
            }
        }
    }

    /// <summary>Junta as respostas de vários pedidos numa região só.</summary>
    internal sealed class Builder
    {
        private readonly int _x;
        private readonly int _y;
        private readonly int _z;
        private readonly int _sx;
        private readonly int _sy;
        private readonly int _sz;
        private readonly ushort[] _cells;
        private readonly List<string> _palette = [];
        private readonly Dictionary<string, ushort> _index = new(StringComparer.Ordinal);
        private readonly Dictionary<string, BlockInfo> _info = new(StringComparer.Ordinal);
        private string _world = string.Empty;
        private bool _airKnown;

        public Builder(int x, int y, int z, int sx, int sy, int sz)
        {
            _x = x;
            _y = y;
            _z = z;
            _sx = sx;
            _sy = sy;
            _sz = sz;
            _cells = new ushort[sx * sy * sz];

            // Até saber o ar do jogo, o índice 0 fica "desconhecido" (as células ainda não lidas).
            _palette.Add(string.Empty);
            _index[string.Empty] = 0;
        }

        public void Add(BlocksResponse part)
        {
            ArgumentNullException.ThrowIfNull(part);
            if (_world.Length == 0)
            {
                _world = part.World;
            }

            if (!_airKnown && part.Palette.Count > 0 && part.Palette[0].Length > 0)
            {
                SetAir(part.Palette[0]);
            }

            var map = new ushort[part.Palette.Count];
            for (var i = 0; i < part.Palette.Count; i++)
            {
                var id = part.Palette[i];
                map[i] = IndexOf(id);
                if (i < part.Info.Count && id.Length > 0)
                {
                    _info.TryAdd(id, part.Info[i]);
                }
            }

            var ox = (int)Math.Floor(part.Origin?.X ?? 0);
            var oy = (int)Math.Floor(part.Origin?.Y ?? 0);
            var oz = (int)Math.Floor(part.Origin?.Z ?? 0);
            var n = Math.Min(part.Cells.Count, part.SizeX * part.SizeY * part.SizeZ);
            for (var i = 0; i < n; i++)
            {
                var px = i % part.SizeX;
                var rest = i / part.SizeX;
                var pz = rest % part.SizeZ;
                var py = rest / part.SizeZ;
                var wx = ox + px - _x;
                var wy = oy + py - _y;
                var wz = oz + pz - _z;
                if (wx < 0 || wy < 0 || wz < 0 || wx >= _sx || wy >= _sy || wz >= _sz)
                {
                    continue;
                }

                var pi = (int)part.Cells[i];
                _cells[wx + (_sx * (wz + (_sz * wy)))] = pi < map.Length ? map[pi] : (ushort)0;
            }
        }

        // Sem nenhuma resposta com o ar, a região toda é desconhecida e a paleta continua com "" no índice 0.
        public BlockRegion Build() => new(_world, _x, _y, _z, _sx, _sy, _sz, [.. _palette], _cells, _info);

        private void SetAir(string air)
        {
            // Troca a ordem: o ar vai para o índice 0 e o desconhecido ("") para um índice próprio.
            _airKnown = true;
            if (_index.TryGetValue(air, out var existing))
            {
                // Já apareceu (não é o 0): só garante a ordem trocando os dois.
                Swap(0, existing);
                return;
            }

            var unknown = (ushort)_palette.Count;
            _palette.Add(string.Empty);
            _index[string.Empty] = unknown;
            _palette[0] = air;
            _index[air] = 0;
            for (var i = 0; i < _cells.Length; i++)
            {
                if (_cells[i] == 0)
                {
                    _cells[i] = unknown;
                }
            }
        }

        private void Swap(ushort a, ushort b)
        {
            (_palette[a], _palette[b]) = (_palette[b], _palette[a]);
            _index[_palette[a]] = a;
            _index[_palette[b]] = b;
            for (var i = 0; i < _cells.Length; i++)
            {
                if (_cells[i] == a)
                {
                    _cells[i] = b;
                }
                else if (_cells[i] == b)
                {
                    _cells[i] = a;
                }
            }
        }

        private ushort IndexOf(string id)
        {
            if (_index.TryGetValue(id, out var i))
            {
                return i;
            }

            if (_palette.Count >= ushort.MaxValue)
            {
                return _index[string.Empty];
            }

            var next = (ushort)_palette.Count;
            _palette.Add(id);
            _index[id] = next;
            return next;
        }
    }
}
