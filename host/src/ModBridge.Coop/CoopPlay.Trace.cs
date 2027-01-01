using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

// O que a sala fez, para depois da partida: sem isto, um inimigo que não se ligou não deixa rastro nenhum.
public sealed partial class CoopPlay
{
    private const int MostTraced = 12;
    private string _traced = "";

    /// <summary>Uma linha para o arquivo de registro. Só números e ids do jogo: nada de nomes de pessoas.</summary>
    public event Action<string>? Trace;

    /// <summary>Convidado: quantos inimigos do host estão ligados aos daqui, e por que os outros não. Só quando muda.</summary>
    private async Task TraceLinksAsync(CancellationToken ct)
    {
        if (Trace is null || !Due("rastro", 5))
        {
            return;
        }

        var here = (await _game.NpcsAsync(ct).ConfigureAwait(false)).ToDictionary(n => n.Id, StringComparer.Ordinal);
        var me = _where.GetValueOrDefault(Self);
        var world = me?.World + (me is { Near.Length: > 0 } ? " + " + me.Near : "");
        var enemies = _enemyInfo.Values.Where(e => !CoopKeys.IsAlly(e.Key) && !e.Dead).OrderBy(e => e.Key).ToList();
        var why = enemies.Select(e => (e.Id, Why: WhyApart(e, here, me))).Where(e => e.Why is not null).ToList();
        var known = enemies.Select(e => e.Id).Concat(_enemyInfo.Keys.Select(k => _entities.GetValueOrDefault(k)).OfType<string>()).ToHashSet(StringComparer.Ordinal);
        var alone = here.Values.Where(n => n.IsHostile && n.Alive && !known.Contains(n.Id)).Select(n => n.Id).ToList();
        var text = $"inimigos: {enemies.Count} do host, {enemies.Count - why.Count} ligados, mapa '{world}', na região {(_near ? "sim" : "não")}"
            + (why.Count > 0 ? "; sem ligar: " + Some(why.Select(w => $"{w.Id} ({w.Why})"), why.Count) : "")
            + (alone.Count > 0 ? "; só daqui: " + Some(alone, alone.Count) : "");
        if (text != _traced)
        {
            _traced = text;
            Trace?.Invoke(text);
        }
    }

    private string? WhyApart(EnemyInfo e, Dictionary<string, EntityState> here, WhereNote? me)
    {
        if (_puppets.Contains(e.Key))
        {
            return _entities.GetValueOrDefault(e.Key) == e.Id ? null : "é uma cópia";
        }

        return !RegionRules.Sees(me, e.World) ? $"no mapa '{e.World}'"
            : !here.TryGetValue(e.Id, out var local) ? "não existe aqui"
            : !local.Alive ? "morto aqui"
            : e.Dynamic && !Same(local, e) ? "é outro"
            : "ainda não";
    }

    private static string Some(IEnumerable<string> all, int count) =>
        string.Join(", ", all.Take(MostTraced)) + (count > MostTraced ? $" e mais {count - MostTraced}" : "");
}
