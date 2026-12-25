using ModBridge.Protocol.V1;

namespace ModBridge.Coop.Rules;

/// <summary>
/// O que precisa ser igual nos dois lados. O bridge do host compara e, se algo difere, recusa a entrada dizendo o quê. A
/// ordem dos plugins entra porque os ids dos objetos dependem dela.
/// </summary>
public static class CoopRequirements
{
    /// <summary>Monta a lista desta sessão.</summary>
    public static Dictionary<string, string> Of(SessionInfo session, string modBridgeVersion)
    {
        ArgumentNullException.ThrowIfNull(session);
        var list = new Dictionary<string, string>
        {
            ["jogo"] = session.Game,
            ["versão do jogo"] = session.GameVersion,
            ["ModBridge"] = modBridgeVersion,
            ["protocolo no jogo"] = $"{session.ProtocolVersion?.Major}.{session.ProtocolVersion?.Minor}",
        };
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
