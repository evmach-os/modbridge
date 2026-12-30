using ModBridge.Sdk;

namespace ModBridge.Coop.Rules;

public sealed partial class ProgressBook
{
    /// <summary>Compara com o mundo do host, e guarda as escolhas diferentes: o que depende delas fica só no mundo dele.</summary>
    /// <param name="host">Tudo que o host tem feito (<see cref="World"/>).</param>
    public CampaignComparison CompareWith(IReadOnlyCollection<ProgressMark> host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var theirs = host.Where(m => m.Key is not null).DistinctBy(m => m.Key).ToDictionary(m => m.Key, StringComparer.Ordinal);
        int[] ahead = [0, 0], behind = [0, 0];
        var different = new List<CoopProgressInfo>();
        foreach (var info in _known.Values.Where(i => i.Kind != CoopProgressKinds.Loot && i.Shape is not (CoopProgressShapes.Value or CoopProgressShapes.Group)))
        {
            var here = Here(info.Key);
            var there = theirs.TryGetValue(info.Key, out var m) ? new Standing(m.Round, m.State, m.Choice ?? "", []) : Standing.None;
            var at = info.Kind == CoopProgressKinds.World ? 1 : 0;
            if (info.Shape == CoopProgressShapes.Choice && here.Choice.Length > 0 && there.Choice.Length > 0 && here.Choice != there.Choice)
            {
                different.Add(info);
            }
            else if (info.Shape == CoopProgressShapes.Choice ? here.Choice.Length > there.Choice.Length && there.Choice.Length == 0 : Ahead(here.Round, here.State, there))
            {
                ahead[at]++;
            }
            else if (info.Shape == CoopProgressShapes.Choice ? here.Choice.Length == 0 && there.Choice.Length > 0 : Ahead(there.Round, there.State, here))
            {
                behind[at]++;
            }
        }

        SetApart(different.Select(i => i.Key));
        return new CampaignComparison(behind[0], ahead[0], behind[1], ahead[1], [.. different.Select(i => IsSpoiler(i) ? "uma parte que você ainda não viu" : i.Name)],
            Open ? 0 : theirs.Keys.Count(k => !_known.ContainsKey(k)));
    }
}
