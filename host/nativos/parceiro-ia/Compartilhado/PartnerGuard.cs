// PartnerGuard — o que ele NÃO pode quebrar. Vale para todo trabalho do host (PartnerTasks.RunHostAsync → Prepare):
// - sempre: os lugares que o dono protegeu ("não mexe aqui", "!proteger 20"), até quando é o dono que pede a tarefa;
// - quando age por conta própria (Compartilhado/PartnerAutonomy.cs), também: material de construção, a volta dos lugares
//   marcados (casa, base...), e nada além do alcance.
// O jogo não diz quem pôs cada bloco: isto reduz muito o risco, mas não é garantia para uma construção sem proteção feita
// de blocos naturais (uma casa de terra longe da "casa" marcada).

using ModBridge.Memory;

/// <summary>Um lugar protegido (fato "protegidos" da memória do mundo).</summary>
public sealed record SafeZone(double X, double Y, double Z, double Raio);

public static class PartnerGuard
{
    public const string ZonesKey = "protegidos";

    /// <summary>Raio de um lugar protegido quando o dono não diz.</summary>
    public const double DefaultRadius = 16;

    // A volta de um lugar marcado (casa, base) em que ele não mexe por conta própria.
    private const double HomeRadius = 24;

    private static readonly object Sync = new();
    private static IReadOnlyList<SafeZone> _zones = [];
    private static IReadOnlyList<Vec3> _places = [];

    private static readonly string[] Built =
    [
        "planks", "bricks", "brick", "glass", "glass_pane", "stairs", "slab", "door", "trapdoor", "bed", "wool", "carpet", "concrete", "fence", "fence_gate",
        "wall", "torch", "lantern", "sign", "bookshelf", "chest", "barrel", "furnace", "smoker", "crafting_table", "ladder", "rail", "hopper", "farmland",
        "wheat", "carrots", "potatoes", "beetroots", "banner", "candle", "campfire", "anvil", "button", "lever", "pressure_plate", "piston", "repeater",
        "comparator", "wire", "shulker_box", "lamp", "path", "bars", "chain", "pot", "head", "frame", "cobblestone", "scaffolding", "composter", "beacon",
    ];

    /// <summary>Relê os lugares protegidos e os marcados (no começo e quando mudam).</summary>
    public static void Load(ScriptContext ctx)
    {
        var world = PartnerMemory.World(ctx);
        var zones = world.GetFact<List<SafeZone>>(ZonesKey) ?? [];
        var places = PartnerMemory.PlaceNames(ctx).Select(n => PartnerMemory.FindPlace(ctx, n)?.ToVec3()).OfType<Vec3>().ToList();
        lock (Sync)
        {
            _zones = zones;
            _places = places;
        }
    }

    /// <summary>Protege a volta de um ponto (um lugar já protegido ali é substituído). Devolve o raio usado.</summary>
    public static double Protect(ScriptContext ctx, Vec3 at, double radius)
    {
        var r = Math.Clamp(radius > 0 ? radius : DefaultRadius, 3, 64);
        var zones = Zones.Where(z => Distance(z, at) > z.Raio / 2).Append(new SafeZone(Math.Round(at.X), Math.Round(at.Y), Math.Round(at.Z), r)).TakeLast(32).ToList();
        PartnerMemory.World(ctx).SetFact(ZonesKey, zones);
        Load(ctx);
        return r;
    }

    /// <summary>Libera os lugares protegidos que cobrem este ponto. Devolve quantos.</summary>
    public static int Release(ScriptContext ctx, Vec3 at)
    {
        var zones = Zones;
        var kept = zones.Where(z => Distance(z, at) > z.Raio).ToList();
        PartnerMemory.World(ctx).SetFact(ZonesKey, kept);
        Load(ctx);
        return zones.Count - kept.Count;
    }

    /// <summary>Põe as regras num trabalho do host que vai começar (PartnerTasks.Prepare).</summary>
    public static void Prepare(ScriptContext ctx, VoxelWorker worker)
    {
        if (!PartnerAutonomy.Working)
        {
            worker.CanBreak = (cell, _) => !Protected(cell.Center);
            return;
        }

        var reach = PartnerOptions.Reach(ctx) + 4;
        worker.AllowBuildings = false;
        worker.CanBreak = (cell, block) =>
            !Protected(cell.Center)
            && !NearPlace(cell.Center)
            && !IsBuilt(block.Path)
            && (Partner.OwnerPosition is not { } owner || Horizontal(owner, cell.Center) <= reach);
    }

    /// <summary>O ponto está num lugar protegido pelo dono?</summary>
    public static bool Protected(Vec3 at) => Zones.Any(z => Distance(z, at) <= z.Raio);

    /// <summary>O bloco costuma ser de construção?</summary>
    public static bool IsBuilt(string path) => Built.Any(b => path == b || path.EndsWith("_" + b, StringComparison.Ordinal));

    private static IReadOnlyList<SafeZone> Zones
    {
        get
        {
            lock (Sync)
            {
                return _zones;
            }
        }
    }

    private static bool NearPlace(Vec3 at)
    {
        IReadOnlyList<Vec3> places;
        lock (Sync)
        {
            places = _places;
        }

        return places.Any(p => Horizontal(p, at) <= HomeRadius && Math.Abs(p.Y - at.Y) <= HomeRadius);
    }

    private static double Distance(SafeZone zone, Vec3 at) => new Vec3(zone.X, zone.Y, zone.Z).DistanceTo(at);

    private static double Horizontal(Vec3 a, Vec3 b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));
}
