using ModBridge.Protocol.V1;

namespace ModBridge.Coop.Rules;

/// <summary>
/// O que precisa ser igual nos dois lados. O bridge do host compara e, se algo difere, recusa a entrada dizendo o quê. A
/// ordem dos plugins entra porque os ids dos objetos dependem dela.
/// </summary>
public static class CoopRequirements
{
    /// <summary>O jogo está fechado, e ainda não se sabe tudo: só conta o que os dois lados informaram. O bridge usa a mesma chave.</summary>
    public const string Incomplete = "incompleto";

    /// <summary>A chave que diz qual é o jogo.</summary>
    public const string Game = "jogo";

    /// <summary>O que já se sabe com o jogo fechado.</summary>
    public static Dictionary<string, string> Closed(string game, string modBridgeVersion) =>
        new() { [Game] = game, ["ModBridge"] = modBridgeVersion, [Incomplete] = "sim" };

    /// <summary>O que difere, em frases, visto por <paramref name="mine"/>; vazio = tudo igual, no que os dois já informaram.</summary>
    public static IReadOnlyList<string> Differences(IReadOnlyDictionary<string, string> host, IReadOnlyDictionary<string, string> mine)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(mine);
        var partial = host.ContainsKey(Incomplete) || mine.ContainsKey(Incomplete);
        var keys = partial ? host.Keys.Intersect(mine.Keys).Where(k => k != Incomplete) : host.Keys.Union(mine.Keys);
        return [.. keys.Order(StringComparer.Ordinal)
            .Where(k => host.GetValueOrDefault(k) != mine.GetValueOrDefault(k))
            .Take(8)
            .Select(k => $"{k} (host: {Short(host.GetValueOrDefault(k))}; você: {Short(mine.GetValueOrDefault(k))})")];
    }

    private static string Short(string? value) => value is null ? "não tem" : value.Length > 80 ? value[..80] : value;

    /// <summary>Monta a lista desta sessão.</summary>
    /// <param name="modVersion">A versão do mod deste jogo, que não é a do ModBridge; nula = não se sabe.</param>
    public static Dictionary<string, string> Of(SessionInfo session, string modBridgeVersion, string? modVersion = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        var list = new Dictionary<string, string>
        {
            [Game] = session.Game,
            ["versão do jogo"] = session.GameVersion,
            ["ModBridge"] = modBridgeVersion,
            ["protocolo no jogo"] = $"{session.ProtocolVersion?.Major}.{session.ProtocolVersion?.Minor}",
        };
        if (modVersion is not null)
        {
            list["mod"] = modVersion;
        }

        if (session.Extra.TryGetValue("plugins", out var plugins))
        {
            var at = 0;
            foreach (var plugin in plugins.AsStringList())
            {
                list[$"plugin {plugin}"] = $"{++at}º da lista";
            }
        }

        return list;
    }
}
