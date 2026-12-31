using ModBridge.Installers;
using ModBridge.Sdk;

namespace ModBridge.Runtime;

/// <summary>Leva ao <see cref="GameKnowledge"/> o que cada conector sabe do jogo dele. Quem abre o programa chama uma vez, no começo.</summary>
public static class ConnectorKnowledge
{
    private static int s_used;

    /// <summary>Começa a usar os arquivos dos conectores, e os lê de novo quando um entra, sai ou muda.</summary>
    public static void Use()
    {
        if (Interlocked.Exchange(ref s_used, 1) == 0)
        {
            GameKnowledge.Use(Read);
            Connectors.Changed += GameKnowledge.Reload;
        }
    }

    private static List<(string Game, string Json)> Read()
    {
        var files = new List<(string, string)>();
        foreach (var connector in Connectors.All)
        {
            if (connector.Knowledge is not { } name)
            {
                continue;
            }

            try
            {
                files.Add((connector.Game, File.ReadAllText(Path.Combine(connector.Source, name))));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Sem o arquivo, o jogo só fica sem o que ele ensinava.
            }
        }

        return files;
    }
}
