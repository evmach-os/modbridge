// RoutePlan — a rota do protagonista e as contas no plano do chão.
//
// A rota é uma lista de pontos RELATIVOS à posição em que o jogador estava quando a ação "percorrer" começou:
// cada ponto diz quantos metros andar no eixo X e no outro eixo horizontal (Z no Minecraft). O último ponto é
// (0, 0): a volta termina onde começou.
//
// No Minecraft, -Z é o norte e -X é o oeste. A rota padrão é um quadrado de 5 m × 5 m para noroeste, com dois
// trechos corridos. Edite Points e salve: o hot reload recomeça a volta com a rota nova.
//
// As contas usam o eixo vertical declarado pelo jogo (world.query → params["up_axis"]; "y" no Minecraft). Assim
// o mesmo código serviria a um jogo com o eixo Z para cima.

/// <summary>Um ponto da rota: deslocamento a partir do início (metros) e se o trecho até ele é corrido.</summary>
public sealed record Waypoint(string Name, double DeltaX, double DeltaZ, bool Sprint);

public static class RoutePlan
{
    /// <summary>Nome da ação assíncrona que percorre a rota.</summary>
    public const string WalkAction = "percorrer";

    /// <summary>Distância (m, no plano do chão) que conta como "cheguei" num ponto.</summary>
    public const double Tolerance = 0.9;

    /// <summary>Altura dos olhos do jogador no Minecraft (m): olhar nessa altura mantém a câmera reta.</summary>
    public const double EyeHeight = 1.62;

    /// <summary>Tempo máximo para chegar a cada ponto (depois disso, desiste dele).</summary>
    public static readonly TimeSpan LegTimeout = TimeSpan.FromSeconds(20);

    /// <summary>A rota, em ordem. O último ponto volta ao início.</summary>
    public static IReadOnlyList<Waypoint> Points { get; } =
    [
        new("norte", 0, -5, Sprint: false),
        new("noroeste", -5, -5, Sprint: true),
        new("oeste", -5, 0, Sprint: false),
        new("início", 0, 0, Sprint: true),
    ];

    /// <summary>Eixo vertical do jogo ("y" ou "z"); sem world.query (ex.: servidor sem o mod), assume "y".</summary>
    public static string UpAxis(ScriptContext ctx) =>
        ctx.Session.Capabilities.GetParam(CapabilityNames.WorldQuery, "up_axis")?.AsString() ?? "y";

    /// <summary>Desloca <paramref name="origin"/> no plano do chão.</summary>
    public static Vec3 Offset(Vec3 origin, double deltaX, double deltaZ, string up) =>
        up == "z"
            ? new Vec3(origin.X + deltaX, origin.Y + deltaZ, origin.Z)
            : new Vec3(origin.X + deltaX, origin.Y, origin.Z + deltaZ);

    /// <summary>Distância no plano do chão (ignora a altura: degraus e pulos não atrapalham a chegada).</summary>
    public static double FlatDistance(Vec3 a, Vec3 b, string up)
    {
        var dx = a.X - b.X;
        var dz = up == "z" ? a.Y - b.Y : a.Z - b.Z;
        return Math.Sqrt((dx * dx) + (dz * dz));
    }

    /// <summary>
    /// Ponto para onde olhar: o destino na altura dos olhos do jogador. Olhar para o chão do destino inclinaria a
    /// câmera para baixo; assim ela fica reta (no Minecraft, o andar só depende do yaw).
    /// </summary>
    public static Vec3 AtEyeLevel(Vec3 target, Vec3 player, string up) =>
        up == "z"
            ? new Vec3(target.X, target.Y, player.Z + EyeHeight)
            : new Vec3(target.X, player.Y + EyeHeight, target.Z);
}
