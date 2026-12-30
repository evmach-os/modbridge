using System.Reflection;

namespace ModBridge.Installers;

/// <summary>
/// Os jogos que chegam por conector. Os deste computador têm uma pasta cada, com o <c>manifest.json</c> dentro; os outros aparecem pelo
/// catálogo, sem arquivos. Nenhum vem com o ModBridge: ele os baixa para <see cref="StoreDirectory"/>. Quem compila o programa também usa os do repositório dos conectores, ao lado do nosso.
/// </summary>
public static class Connectors
{
    /// <summary>Com um servidor de teste, só vale o que foi baixado dele.</summary>
    public const string TestVariable = "MODBRIDGE_TEST_CONNECTORS";

    /// <summary>O nome da pasta do repositório dos conectores, ao lado da do ModBridge.</summary>
    public const string Neighbor = "modbridge-conectores";

    /// <summary>Em desenvolvimento, uma pasta de conectores no lugar das de sempre (<c>runtimeconfig.json</c>). É a dos testes.</summary>
    public const string FolderSwitch = "ModBridge.Conectores";

    private const string FolderName = "conectores";

    private static readonly Lock s_lock = new();
    private static (IReadOnlyList<ConnectorManifest> Good, IReadOnlyList<RefusedConnector> Refused)? s_loaded;

    /// <summary>Um conector entrou, saiu ou mudou de versão.</summary>
    public static event Action? Changed;

    /// <summary>Onde ficam os baixados.</summary>
    public static string StoreDirectory => Path.Combine(GameHome.Current, FolderName);

    /// <summary>Os jogos, em ordem de nome completo.</summary>
    public static IReadOnlyList<ConnectorManifest> All => Loaded().Good;

    /// <summary>Os manifestos que este ModBridge não aceitou.</summary>
    public static IReadOnlyList<RefusedConnector> Refused => Loaded().Refused;

    /// <summary>A versão deste ModBridge, em três números; <c>0.0.0</c> = compilado aqui, que aceita qualquer <c>needs.modbridge</c>.</summary>
    public static string Running => DllPackage.OwnVersion;

    /// <summary>Quem usa um ModBridge de teste, ou o compilou, vê também as versões de teste dos conectores.</summary>
    public static bool Betas { get; } = Running == "0.0.0"
        || typeof(Connectors).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0].Contains('-') == true;

    /// <summary>O programa roda de dentro do repositório, e não do pacote.</summary>
    internal static bool IsDevelopment { get; } =
        Environment.GetEnvironmentVariable(TestVariable) is null or "" && GameInstallers.FindRepositoryRoot(AppContext.BaseDirectory) is not null;

    /// <summary>
    /// O último catálogo que se conhece: o guardado ou, se for mais novo, a cópia que vem com o programa. É o que mostra os jogos antes de baixar
    /// qualquer coisa, e sem internet.
    /// </summary>
    public static ConnectorCatalog KnownCatalog() => new[] { StoreDirectory, AppContext.BaseDirectory }
        .Select(d => ConnectorCatalog.Load(Path.Combine(d, ConnectorCatalog.FileName))).OfType<ConnectorCatalog>().MaxBy(c => c.Number) ?? ConnectorCatalog.Empty;

    /// <summary>O conector de um jogo, pelo nome curto ou pelo completo, ou nulo.</summary>
    public static ConnectorManifest? Find(string? game) =>
        All.FirstOrDefault(m => string.Equals(m.Game, game, StringComparison.OrdinalIgnoreCase))
        ?? All.FirstOrDefault(m => string.Equals(m.Id, game, StringComparison.OrdinalIgnoreCase));

    /// <summary>Lê tudo de novo, depois de baixar ou trocar um.</summary>
    public static void Reload()
    {
        lock (s_lock)
        {
            s_loaded = null;
        }

        Changed?.Invoke();
    }

    /// <summary>Lê todos os conectores de uma pasta. Um recusado não atrapalha os outros.</summary>
    /// <param name="directory">A pasta com um conector em cada subpasta.</param>
    /// <param name="modBridge">Versão deste ModBridge.</param>
    public static (IReadOnlyList<ConnectorManifest> Good, IReadOnlyList<RefusedConnector> Refused) Load(string directory, string modBridge) =>
        Load([directory], modBridge);

    /// <summary>O mesmo, com várias pastas: o conector da primeira vale sobre o de mesmo nome nas outras.</summary>
    internal static (IReadOnlyList<ConnectorManifest> Good, IReadOnlyList<RefusedConnector> Refused) Load(IEnumerable<string> directories, string modBridge)
    {
        var good = new List<ConnectorManifest>();
        var refused = new List<RefusedConnector>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in directories)
        {
            string[] folders;
            try
            {
                // Com ponto no nome, é a versão guardada ou a que está chegando.
                folders = Directory.Exists(directory) ? [.. Directory.GetDirectories(directory).Where(d => !Path.GetFileName(d).Contains('.'))] : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                refused.Add(new RefusedConnector(Path.GetFileName(directory), ex.Message));
                continue;
            }

            foreach (var folder in folders.Order(StringComparer.Ordinal).Where(f => seen.Add(Path.GetFileName(f))))
            {
                var name = Path.GetFileName(folder);
                var (manifest, reason) = ConnectorReader.Read(folder, modBridge);
                reason ??= manifest!.Id != name ? $"A pasta tem de se chamar \"{manifest.Id}\", como o `id` do manifesto."
                    : manifest.Game == "mock" || good.Exists(m => m.Game == manifest.Game) ? $"O jogo \"{manifest.Game}\" já existe."
                    : null;
                if (reason is null)
                {
                    good.Add(manifest!);
                }
                else
                {
                    refused.Add(new RefusedConnector(name, reason));
                }
            }
        }

        return ([.. good.OrderBy(m => m.Id, StringComparer.Ordinal)], refused);
    }

    private static (IReadOnlyList<ConnectorManifest> Good, IReadOnlyList<RefusedConnector> Refused) Loaded()
    {
        lock (s_lock)
        {
            if (s_loaded is null)
            {
                var (good, refused) = Load([.. Development(), StoreDirectory], Running);
                var known = KnownCatalog().Games.Where(g => good.All(m => m.Id != g.Id && m.Game != g.Game))
                    .Select(g => g.Newest(Running, Betas).Version is { Manifest.Length: > 0 } v && ConnectorReader.FromCatalog(v.Manifest, Running) is { } m && m.Id == g.Id && m.Game == g.Game ? m : null)
                    .OfType<ConnectorManifest>();
                s_loaded = ([.. good.Concat(known).OrderBy(m => m.Id, StringComparer.Ordinal)], refused);
            }

            return s_loaded.Value;
        }
    }

    // Só para quem roda de dentro do repositório; o programa publicado não tem um em volta.
    private static IEnumerable<string> Development()
    {
        if (!IsDevelopment)
        {
            return [];
        }

        if (AppContext.GetData(FolderSwitch) is string { Length: > 0 } only)
        {
            return [only];
        }

        var repository = GameInstallers.FindRepositoryRoot(AppContext.BaseDirectory)!;
        return [Path.Combine(Path.GetDirectoryName(repository)!, Neighbor, FolderName), Path.Combine(repository, FolderName)];
    }
}
