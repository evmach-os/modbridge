namespace ModBridge.Installers;

/// <summary>Os instaladores, um por jogo. Os que têm mod chegam por conector, e a lista muda quando um deles entra ou sai.</summary>
public static class GameInstallers
{
    private static readonly Lock s_lock = new();
    private static readonly IReadOnlyList<IGameModInstaller> s_soon =
    [
        new ComingSoonInstaller("bg3", "Baldur's Gate 3", 9),
        new ComingSoonInstaller("witcher3", "The Witcher 3", 10),
    ];

    private static IReadOnlyList<ConnectorManifest>? s_from;
    private static IReadOnlyList<IGameModInstaller> s_all = [];

    /// <summary>Os jogos dos conectores (<see cref="Connectors"/>), em ordem de nome completo, e os "em breve".</summary>
    public static IReadOnlyList<IGameModInstaller> All
    {
        get
        {
            var connectors = Connectors.All;
            lock (s_lock)
            {
                if (!ReferenceEquals(connectors, s_from))
                {
                    var chosen = s_all.OfType<IConnectorGame>().ToDictionary(g => g.GameId, g => g.ChosenDirectory);
                    s_from = connectors;
                    s_all = [.. connectors.Select(m => Create(m, chosen.GetValueOrDefault(m.Game))), .. s_soon];
                }

                return s_all;
            }
        }
    }

    /// <summary>Instalador de um jogo pelo nome curto ou pelo completo, ou nulo.</summary>
    public static IGameModInstaller? Find(string gameId) =>
        All.FirstOrDefault(i => string.Equals(i.GameId, gameId, StringComparison.OrdinalIgnoreCase))
        ?? All.OfType<IConnectorGame>().FirstOrDefault(i => string.Equals(i.Manifest.Id, gameId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// O que instalar num jogo, tirado do conector dele: um arquivo ou uma pasta, conforme o jeito. Nulo = o conector não está neste
    /// computador, ou não tem arquivos.
    /// </summary>
    public static string? FindBundledMod(string gameId) =>
        Find(gameId) is IConnectorGame { Manifest.Source.Length: > 0 } game
            ? Places(game.Manifest).Where(Directory.Exists).Select(game.FindPayload).FirstOrDefault(p => p is not null) : null;

    /// <summary>
    /// O SKSE64 compilado do código-fonte oficial, para quem desenvolve. Nenhum conector o traz: a licença não deixa redistribuir. Nulo se não
    /// achar.
    /// </summary>
    public static string? FindBundledSkse(ConnectorManifest manifest) => manifest.Source.Length > 0
        ? Places(manifest).Select(p => Path.Combine(Path.GetDirectoryName(p)!, "plugin", ".deps", "skse-dist"))
            .FirstOrDefault(p => File.Exists(Path.Combine(p, SkseInstaller.SkseLoader)))
        : null;

    // Baixado: junto do manifesto. Em desenvolvimento, o que foi compilado: a pasta "dist" do conector.
    private static IEnumerable<string> Places(ConnectorManifest manifest)
    {
        yield return Path.Combine(manifest.Source, ConnectorManifest.FilesFolder);
        if (!Connectors.IsDevelopment)
        {
            yield break;
        }

        yield return Path.Combine(manifest.Source, "dist");
    }

    private static IGameModInstaller Create(ConnectorManifest manifest, string? chosen)
    {
        IConnectorGame game = manifest switch
        {
            { Kind: "fabric" } => new FabricInstaller(manifest),
            { Kind: "skse" } => new SkseInstaller(manifest),
            { Kind: "none" } => new NoModInstaller(manifest),
            _ => new ConnectorInstaller(manifest),
        };
        game.ChosenDirectory = chosen;
        return game;
    }

    /// <summary>Sobe a partir de <paramref name="start"/> até achar a raiz do repositório (bridge/crates/ + proto/ + host/).</summary>
    internal static string? FindRepositoryRoot(string start)
    {
        DirectoryInfo? dir;
        try
        {
            dir = new DirectoryInfo(start);
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            return null;
        }

        for (var depth = 0; dir is not null && depth < 12; depth++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "bridge", "crates"))
                && Directory.Exists(Path.Combine(dir.FullName, "proto"))
                && Directory.Exists(Path.Combine(dir.FullName, "host")))
            {
                return dir.FullName;
            }
        }

        return null;
    }
}
