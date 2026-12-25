using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Voxels;

/// <summary>
/// O mapa de blocos que o host conhece: lê do jogo por seções de 16x16x16 (<see cref="WorldApi.GetBlocksAsync"/>, com
/// as propriedades de cada tipo) e guarda. As seções vencem depois de <see cref="MaxAge"/> (o mundo muda: outros
/// jogadores, água, mobs); o que o próprio host muda (quebrou, colocou) é anotado na hora com <see cref="Set"/>.
/// Leituras síncronas (<see cref="this[Cell]"/>) só veem o que já foi carregado — para o resto, <see cref="BlockProps.Unknown"/>.
/// <code>
/// var map = new VoxelMap(ctx.Session);
/// await map.EnsureAsync(here.Offset(-16, -8, -16), here.Offset(16, 8, 16), ct);
/// if (map[here.Down].Floor) ...
/// </code>
/// </summary>
public sealed class VoxelMap
{
    /// <summary>Lado da seção (blocos).</summary>
    public const int SectionSize = 16;

    private const int SectionCells = SectionSize * SectionSize * SectionSize;

    private readonly Dictionary<(int, int, int), Section> _sections = [];
    private readonly List<string> _ids = [string.Empty];
    private readonly Dictionary<string, ushort> _index = new(StringComparer.Ordinal) { [string.Empty] = 0 };
    private readonly Dictionary<string, BlockProps> _props = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<Vec3, Vec3, CancellationToken, Task<BlockRegion>> _read;

    /// <summary>Mapa lido da sessão.</summary>
    /// <param name="session">A sessão do jogo (precisa de <c>world.blocks</c>).</param>
    /// <param name="world">Mundo (nulo = o do jogador principal).</param>
    public VoxelMap(GameSession session, string? world = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        Session = session;
        World = world;
        _read = (min, max, ct) => session.World.GetBlocksAsync(min, max, includeInfo: true, world: world, ct: ct);
    }

    /// <summary>Mapa com uma fonte de leitura própria (testes, outro transporte).</summary>
    /// <param name="read">Lê a região [min, max] com as propriedades de cada tipo.</param>
    public VoxelMap(Func<Vec3, Vec3, CancellationToken, Task<BlockRegion>> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        _read = read;
    }

    /// <summary>A sessão (nulo com fonte própria).</summary>
    public GameSession? Session { get; }

    /// <summary>O mundo lido (nulo = o do jogador principal).</summary>
    public string? World { get; }

    /// <summary>Quanto tempo uma seção vale antes de ser lida de novo (padrão 20 s).</summary>
    public TimeSpan MaxAge { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>O id do ar do jogo (vazio até a primeira leitura).</summary>
    public string AirId { get; private set; } = string.Empty;

    /// <summary>Quantas leituras ao jogo já foram feitas (diagnóstico).</summary>
    public int Reads { get; private set; }

    /// <summary>As propriedades da célula (<see cref="BlockProps.Unknown"/> se não carregada).</summary>
    public BlockProps this[Cell c] => Props(IdAt(c));

    /// <summary>O id na célula (<c>""</c> se não carregada).</summary>
    public string IdAt(Cell c)
    {
        var (key, i) = Locate(c);
        return _sections.TryGetValue(key, out var s) ? _ids[s.Cells[i]] : string.Empty;
    }

    /// <summary>A célula já foi lida (e a seção não venceu nem foi esquecida).</summary>
    public bool IsLoaded(Cell c)
    {
        var (key, _) = Locate(c);
        return _sections.TryGetValue(key, out var s) && !s.Stale;
    }

    /// <summary>As propriedades de um id (de um que o jogo ainda não informou: parede comum).</summary>
    public BlockProps Props(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return BlockProps.Unknown;
        }

        if (_props.TryGetValue(id, out var p))
        {
            return p;
        }

        p = BlockProps.From(id, null, AirId);
        _props[id] = p;
        return p;
    }

    /// <summary>
    /// Anota uma mudança feita pelo host (quebrou → <see cref="AirId"/>; colocou → o id do bloco). A seção precisa já
    /// estar carregada (senão é ignorado: a próxima leitura traz o certo).
    /// </summary>
    public void Set(Cell c, string id)
    {
        var (key, i) = Locate(c);
        if (_sections.TryGetValue(key, out var s))
        {
            s.Cells[i] = IndexOf(id);
        }
    }

    /// <summary>Anota ar na célula (depois de quebrar).</summary>
    public void SetAir(Cell c)
    {
        if (AirId.Length > 0)
        {
            Set(c, AirId);
        }
    }

    /// <summary>Esquece a seção da célula (a próxima <see cref="EnsureAsync(Cell, Cell, CancellationToken)"/> lê de novo).</summary>
    public void Invalidate(Cell c)
    {
        if (_sections.TryGetValue(Locate(c).Key, out var s))
        {
            s.Stale = true;
        }
    }

    /// <summary>Esquece as seções que tocam a caixa em volta da célula.</summary>
    public void InvalidateAround(Cell c, int radius)
    {
        foreach (var key in Keys(c.Offset(-radius, -radius, -radius), c.Offset(radius, radius, radius)))
        {
            if (_sections.TryGetValue(key, out var s))
            {
                s.Stale = true;
            }
        }
    }

    /// <summary>Esquece tudo.</summary>
    public void Clear() => _sections.Clear();

    /// <summary>Garante carregada (e fresca) a caixa [a, b]: lê do jogo as seções que faltam ou venceram.</summary>
    public async Task EnsureAsync(Cell a, Cell b, CancellationToken ct = default)
    {
        var min = new Cell(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
        var max = new Cell(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTime.UtcNow;
            var missing = Keys(min, max)
                .Where(k => !_sections.TryGetValue(k, out var s) || s.Stale || now - s.LoadedAt > MaxAge)
                .ToList();
            if (missing.Count == 0)
            {
                return;
            }

            // Lê em lotes de colunas de seções vizinhas (cada pedido do SDK é dividido em até 32768 células).
            foreach (var group in missing.GroupBy(k => (k.Item1, k.Item3)))
            {
                var ys = group.Select(k => k.Item2).OrderBy(y => y).ToList();
                var start = 0;
                while (start < ys.Count)
                {
                    var end = start;
                    while (end + 1 < ys.Count && ys[end + 1] == ys[end] + 1 && end - start < 7)
                    {
                        end++;
                    }

                    await LoadAsync(group.Key.Item1, ys[start], ys[end], group.Key.Item2, ct).ConfigureAwait(false);
                    start = end + 1;
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Garante carregado um cubo de raio <paramref name="radius"/> em volta da célula (altura ±<paramref name="height"/>).</summary>
    public Task EnsureAroundAsync(Cell c, int radius, int height, CancellationToken ct = default) =>
        EnsureAsync(c.Offset(-radius, -height, -radius), c.Offset(radius, height, radius), ct);

    /// <summary>Lê a célula (carrega a seção se preciso).</summary>
    public async Task<BlockProps> GetAsync(Cell c, CancellationToken ct = default)
    {
        await EnsureAsync(c, c, ct).ConfigureAwait(false);
        return this[c];
    }

    /// <summary>As células carregadas dentro da caixa [a, b] (o que não está carregado fica de fora).</summary>
    public IEnumerable<(Cell Cell, BlockProps Props)> Cells(Cell a, Cell b)
    {
        var min = new Cell(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
        var max = new Cell(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
        for (var y = min.Y; y <= max.Y; y++)
        {
            for (var z = min.Z; z <= max.Z; z++)
            {
                for (var x = min.X; x <= max.X; x++)
                {
                    var c = new Cell(x, y, z);
                    var (key, i) = Locate(c);
                    if (_sections.TryGetValue(key, out var s))
                    {
                        yield return (c, Props(_ids[s.Cells[i]]));
                    }
                }
            }
        }
    }

    private async Task LoadAsync(int sx, int sy0, int sy1, int sz, CancellationToken ct)
    {
        var x0 = sx * SectionSize;
        var z0 = sz * SectionSize;
        var y0 = sy0 * SectionSize;
        var y1 = ((sy1 + 1) * SectionSize) - 1;
        var region = await _read(new Vec3(x0, y0, z0), new Vec3(x0 + SectionSize - 1, y1, z0 + SectionSize - 1), ct)
            .ConfigureAwait(false);
        Reads++;
        if (AirId.Length == 0 && region.AirId.Length > 0)
        {
            AirId = region.AirId;
            _props.Clear(); // as já criadas sem saber o ar podem ter errado o "é ar"
        }

        foreach (var (id, info) in region.Info)
        {
            _props[id] = BlockProps.From(id, info, AirId);
        }

        var now = DateTime.UtcNow;
        for (var sy = sy0; sy <= sy1; sy++)
        {
            var cells = new ushort[SectionCells];
            var by = sy * SectionSize;
            for (var y = 0; y < SectionSize; y++)
            {
                for (var z = 0; z < SectionSize; z++)
                {
                    for (var x = 0; x < SectionSize; x++)
                    {
                        cells[x + (SectionSize * (z + (SectionSize * y)))] = IndexOf(region.IdAt(x0 + x, by + y, z0 + z));
                    }
                }
            }

            _sections[(sx, sy, sz)] = new Section(cells, now);
        }
    }

    private ushort IndexOf(string id)
    {
        if (_index.TryGetValue(id, out var i))
        {
            return i;
        }

        if (_ids.Count >= ushort.MaxValue)
        {
            return 0;
        }

        var next = (ushort)_ids.Count;
        _ids.Add(id);
        _index[id] = next;
        return next;
    }

    private static ((int, int, int) Key, int Index) Locate(Cell c)
    {
        var sx = FloorDiv(c.X);
        var sy = FloorDiv(c.Y);
        var sz = FloorDiv(c.Z);
        var lx = c.X - (sx * SectionSize);
        var ly = c.Y - (sy * SectionSize);
        var lz = c.Z - (sz * SectionSize);
        return ((sx, sy, sz), lx + (SectionSize * (lz + (SectionSize * ly))));
    }

    private static IEnumerable<(int, int, int)> Keys(Cell min, Cell max)
    {
        for (var sy = FloorDiv(min.Y); sy <= FloorDiv(max.Y); sy++)
        {
            for (var sz = FloorDiv(min.Z); sz <= FloorDiv(max.Z); sz++)
            {
                for (var sx = FloorDiv(min.X); sx <= FloorDiv(max.X); sx++)
                {
                    yield return (sx, sy, sz);
                }
            }
        }
    }

    private static int FloorDiv(int v) => (int)Math.Floor(v / (double)SectionSize);

    private sealed class Section(ushort[] cells, DateTime loadedAt)
    {
        public ushort[] Cells { get; } = cells;

        public DateTime LoadedAt { get; } = loadedAt;

        public bool Stale { get; set; }
    }
}
