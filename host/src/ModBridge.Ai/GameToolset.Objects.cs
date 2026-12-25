using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using ModBridge.Sdk;
using WorldObject = ModBridge.Protocol.V1.WorldObject;

namespace ModBridge.Ai;

/// <summary>
/// Protocolo 1.9 (complemento, CONTRACTS §22.9): a ferramenta genérica <c>procurar_objetos</c>
/// (<c>world.objects</c>) — lista portas, baús, veios de minério, estações de fabricação, corpos, luzes e itens no chão
/// por perto, com o id que serve no <c>interagir</c>/<c>ativar</c>. Só leitura (vale em DryRun); aparece para a
/// companheira e para o jogador quando o jogo declara a capacidade.
/// </summary>
public sealed partial class GameToolset
{
    /// <summary>Quantos objetos a ferramenta mostra, no máximo (o texto vai para o modelo).</summary>
    private const int MaxObjectsShown = 40;

    private void AddObjectTools()
    {
        var s = _session;
        Define<ObjectsArgs>(
            "procurar_objetos",
            CapabilityNames.WorldObjects,
            "Lista os objetos por perto (portas, baús, veios de minério, estações de fabricação como forja e bancada, "
            + "corpos, luzes, alavancas, camas, itens no chão) com id, tipo, estado, se está trancado e a distância. "
            + "tipo (opcional): door, container, corpse, ore_vein, station, light, lever, button, bed, item, other. "
            + "raio (opcional): metros, até 64 (padrão 16). x, y, z (opcional): o centro (padrão: o jogador). Use o id "
            + "no interagir/ativar; para fabricar numa estação, o tipo dela (forge, smelter...) vai no craft.",
            async (a, ct) =>
            {
                var kind = Blank(a.Kind)?.ToLowerInvariant();
                if (kind is not null && !ObjectKinds.All.Contains(kind))
                {
                    return $"erro: tipo \"{kind}\" não existe; use {string.Join(", ", ObjectKinds.All)}";
                }

                var radius = a.Radius is { } r && double.IsFinite(r) && r > 0 ? Math.Min(r, ObjectKinds.MaxRadiusM) : 0;
                var center = PointOrNull(a.X, a.Y, a.Z);
                var found = await s.World.GetObjectsAsync(
                        center,
                        radius,
                        kind is null ? null : [kind],
                        MaxObjectsShown,
                        ct: ct)
                    .ConfigureAwait(false);
                return DescribeObjects(found.Objects, found.Truncated, kind, radius);
            },
            readOnly: true);
    }

    /// <summary>O texto da lista para o modelo: uma linha por objeto, do mais perto para o mais longe.</summary>
    internal static string DescribeObjects(IReadOnlyCollection<WorldObject> objects, bool truncated, string? kind, double radius)
    {
        var where = radius > 0
            ? string.Create(CultureInfo.InvariantCulture, $"a até {radius:0.#} m")
            : "por perto";
        if (objects.Count == 0)
        {
            return kind is null ? $"nenhum objeto {where}" : $"nenhum {kind} {where}";
        }

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{objects.Count} objeto(s) {where}");
        sb.Append(truncated ? " (há mais; diminua o raio ou filtre pelo tipo):" : ":");
        foreach (var o in objects)
        {
            sb.Append('\n').Append("- ").Append(o.Id).Append(" | ").Append(o.Kind);
            var station = o.Station();
            if (station.Length > 0)
            {
                sb.Append(" (").Append(station).Append(')');
            }

            if (o.Name.Length > 0)
            {
                sb.Append(" | ").Append(o.Name);
            }

            if (o.State.Length > 0)
            {
                sb.Append(" | ").Append(o.State);
            }

            if (o.Locked)
            {
                sb.Append(" | trancado");
                if (o.LockLevel.Length > 0)
                {
                    sb.Append(" (").Append(o.LockLevel).Append(')');
                }
            }

            var item = o.ItemText();
            if (item.Length > 0)
            {
                sb.Append(" | ").Append(item);
            }

            sb.Append(CultureInfo.InvariantCulture, $" | {o.DistanceM:0.#} m");
            if (o.Position is { } p)
            {
                sb.Append(" | ").Append(Point(p.X, p.Y, p.Z));
            }
        }

        return sb.ToString();
    }

    /// <summary>Argumentos de <c>procurar_objetos</c>.</summary>
    /// <param name="Kind">Só este tipo (JSON <c>tipo</c>; <see cref="ObjectKinds"/>).</param>
    /// <param name="Radius">Raio em metros (JSON <c>raio</c>; até 64).</param>
    /// <param name="X">Centro (opcional, com y e z).</param>
    /// <param name="Y">Centro.</param>
    /// <param name="Z">Centro.</param>
    public sealed record ObjectsArgs(
        [property: JsonPropertyName("tipo")] string? Kind = null,
        [property: JsonPropertyName("raio")] double? Radius = null,
        double? X = null,
        double? Y = null,
        double? Z = null);
}
