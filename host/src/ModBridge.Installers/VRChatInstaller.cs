using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace ModBridge.Installers;

/// <summary>
/// VRChat: não há mod para instalar — o bridge conversa com o jogo por OSC (interface oficial do VRChat;
/// docs/CONTRACTS.md §14.2). <see cref="Detect"/> procura o VRChat na Steam
/// (<c>HKCU\Software\Valve\Steam\SteamPath</c> → <c>steamapps/libraryfolders.vdf</c> →
/// <c>steamapps/common/VRChat/VRChat.exe</c>) e devolve <see cref="InstallState.NotRequired"/> (encontrado) ou
/// <see cref="InstallState.NotDetected"/>. Instalar/remover não fazem nada (sucesso: "nada a instalar").
/// </summary>
public sealed class VRChatInstaller : IConnectorGame
{
    /// <summary>Id do jogo.</summary>
    public const string Id = "vrchat";

    /// <summary>App id do VRChat na Steam.</summary>
    public const string SteamAppId = "438100";

    /// <summary>Página do VRChat na loja da Steam (gratuito).</summary>
    public const string StoreUrl = "https://store.steampowered.com/app/438100/VRChat/";

    /// <summary>Documentação oficial do OSC do VRChat.</summary>
    public const string OscDocsUrl = "https://docs.vrchat.com/docs/osc-overview";

    /// <summary>Executável do jogo.</summary>
    public const string ExecutableName = "VRChat.exe";

    /// <summary>Mensagem quando o VRChat foi encontrado (CONTRACTS §14.2).</summary>
    public const string OscHint = "Sem mod. Ative o OSC no Menu de Ação → Opções → OSC";

    private const string NothingToInstall =
        "VRChat: nada a instalar (sem mod). Ative o OSC no Menu de Ação → Opções → OSC.";

    private readonly Func<string?> _steamDirectoryLocator;

    /// <summary>Instalador padrão: acha a Steam pelo registro do Windows (ou na pasta padrão).</summary>
    public VRChatInstaller()
        : this((Func<string?>?)null)
    {
    }

    /// <summary>Instalador de um conector.</summary>
    public VRChatInstaller(ConnectorManifest manifest)
        : this((Func<string?>?)null) => Manifest = manifest;

    /// <summary>Instalador com localizador da pasta da Steam próprio (testes, instalações fora do padrão).</summary>
    /// <param name="steamDirectoryLocator">
    /// Devolve a pasta da Steam (nulo = <see cref="FindSteamDirectory"/>: registro do Windows e pastas padrão). Se o
    /// localizador devolver nulo, a Steam conta como não encontrada.
    /// </param>
    public VRChatInstaller(Func<string?>? steamDirectoryLocator)
    {
        _steamDirectoryLocator = steamDirectoryLocator ?? (() => FindSteamDirectory());
    }

    /// <inheritdoc />
    public ConnectorManifest Manifest { get; init; } = Connectors.Find(Id)!;

    /// <inheritdoc />
    public string? FindPayload(string folder) => null;

    /// <inheritdoc />
    public string GameId => Id;

    /// <inheritdoc />
    public string DisplayName => "VRChat";

    /// <inheritdoc />
    /// <remarks>
    /// <paramref name="gameDirectory"/>, se informado, é a pasta do VRChat (com <c>VRChat.exe</c>) ou uma biblioteca
    /// da Steam (com <c>steamapps/common/VRChat</c>). Sem ele, procura nas bibliotecas da Steam.
    /// </remarks>
    public GameInstallStatus Detect(string? gameDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(gameDirectory))
        {
            var dir = NormalizePath(gameDirectory);
            if (dir is not null && FindInGameDirectory(dir) is not null)
            {
                return Found();
            }

            return new GameInstallStatus(
                InstallState.NotDetected,
                $"VRChat não encontrado em {dir ?? gameDirectory} (falta o {ExecutableName}). Instale o VRChat (gratuito) " +
                "pela Steam ou informe a pasta onde ele está.",
                [],
                StoreUrl);
        }

        var steam = LocateSteam();
        if (steam is null)
        {
            return new GameInstallStatus(
                InstallState.NotDetected,
                "VRChat não encontrado: a Steam não foi encontrada neste PC. Instale a Steam (winget install Valve.Steam) " +
                "e o VRChat (gratuito), ou informe a pasta do VRChat.",
                [],
                StoreUrl);
        }

        var libraries = ListSteamLibraries(steam);
        if (FindInLibraries(libraries) is not null)
        {
            return Found();
        }

        return new GameInstallStatus(
            InstallState.NotDetected,
            $"VRChat não encontrado nas bibliotecas da Steam ({libraries.Count} pasta(s) procurada(s)). Instale o " +
            "VRChat (gratuito) pela Steam e abra o jogo uma vez, ou informe a pasta do VRChat.",
            [],
            StoreUrl);
    }

    /// <summary>
    /// Caminho do <c>VRChat.exe</c> (na pasta informada ou nas bibliotecas da Steam), ou nulo se não achar.
    /// </summary>
    public string? FindGameExecutable(string? gameDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(gameDirectory))
        {
            var dir = NormalizePath(gameDirectory);
            return dir is null ? null : FindInGameDirectory(dir);
        }

        var steam = LocateSteam();
        return steam is null ? null : FindInLibraries(ListSteamLibraries(steam));
    }

    /// <inheritdoc />
    /// <remarks>VRChat não usa mod: sempre devolve sucesso sem mexer em nada.</remarks>
    public Task<InstallResult> InstallAsync(GameInstallTarget target, string modFile, CancellationToken ct = default) =>
        Task.FromResult(new InstallResult(true, NothingToInstall, null));

    /// <inheritdoc />
    /// <remarks>VRChat não usa mod: sempre devolve sucesso sem mexer em nada.</remarks>
    public Task<InstallResult> UninstallAsync(GameInstallTarget target, CancellationToken ct = default) =>
        Task.FromResult(new InstallResult(true, "VRChat: nada a instalar nem remover (sem mod).", null));

    /// <summary>
    /// Pasta da Steam: <c>HKCU\Software\Valve\Steam\SteamPath</c>, depois <c>InstallPath</c> em HKLM e por fim
    /// <c>%ProgramFiles(x86)%\Steam</c>. Nulo fora do Windows ou se nenhuma existir.
    /// </summary>
    public static string? FindSteamDirectory()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        foreach (var candidate in SteamDirectoryCandidates())
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            var dir = NormalizePath(candidate);
            if (dir is not null && Directory.Exists(dir))
            {
                return dir;
            }
        }

        return null;
    }

    /// <summary>
    /// Bibliotecas da Steam: as de <c>steamapps/libraryfolders.vdf</c> (as que têm o VRChat primeiro) e a própria pasta
    /// da Steam. Caminhos normalizados, sem repetição.
    /// </summary>
    internal static IReadOnlyList<string> ListSteamLibraries(string steamDirectory)
    {
        var raw = new List<string>();
        foreach (var file in new[]
                 {
                     Path.Combine(steamDirectory, "steamapps", "libraryfolders.vdf"),
                     Path.Combine(steamDirectory, "config", "libraryfolders.vdf"),
                 })
        {
            if (!File.Exists(file))
            {
                continue;
            }

            try
            {
                raw.AddRange(ParseLibraryFolders(File.ReadAllText(file)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Arquivo em uso ou sem permissão: segue com o que tiver.
            }
        }

        raw.Add(steamDirectory);

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var library in raw)
        {
            var normalized = NormalizePath(library);
            if (normalized is not null && seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        return result;
    }

    /// <summary>
    /// Caminhos das bibliotecas listadas num <c>libraryfolders.vdf</c> (formato novo, com <c>"path"</c> e
    /// <c>"apps"</c>, e o antigo, <c>"1" "D:\\SteamLibrary"</c>). As que declaram o VRChat (app 438100) vêm primeiro.
    /// </summary>
    internal static IReadOnlyList<string> ParseLibraryFolders(string vdfText)
    {
        ArgumentNullException.ThrowIfNull(vdfText);
        var root = VdfNode.Parse(vdfText);
        var withVrChat = new List<string>();
        var others = new List<string>();
        foreach (var folders in root.Nodes("libraryfolders"))
        {
            foreach (var entry in folders.Entries)
            {
                if (entry.Value is string oldFormatPath)
                {
                    // Formato antigo: "1" "D:\\SteamLibrary" (ignora "TimeNextStatsReport", "ContentStatsID"...).
                    if (IsNumber(entry.Key) && !string.IsNullOrWhiteSpace(oldFormatPath))
                    {
                        others.Add(oldFormatPath);
                    }

                    continue;
                }

                if (entry.Value is not VdfNode library)
                {
                    continue;
                }

                var path = library.GetString("path");
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                var hasVrChat = library.Nodes("apps").Any(apps => apps.GetString(SteamAppId) is not null);
                (hasVrChat ? withVrChat : others).Add(path);
            }
        }

        return withVrChat.Concat(others).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary><c>VRChat.exe</c> dentro da pasta do jogo ou de uma biblioteca da Steam, ou nulo.</summary>
    internal static string? FindInGameDirectory(string directory)
    {
        foreach (var candidate in new[]
                 {
                     Path.Combine(directory, ExecutableName),
                     Path.Combine(directory, "steamapps", "common", "VRChat", ExecutableName),
                     Path.Combine(directory, "common", "VRChat", ExecutableName),
                 })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? FindInLibraries(IEnumerable<string> libraries)
    {
        foreach (var library in libraries)
        {
            var exe = Path.Combine(library, "steamapps", "common", "VRChat", ExecutableName);
            if (File.Exists(exe))
            {
                return exe;
            }
        }

        return null;
    }

    private GameInstallStatus Found() =>
        new(InstallState.NotRequired, OscHint, [], OscDocsUrl);

    private string? LocateSteam()
    {
        string? steam;
        try
        {
            steam = _steamDirectoryLocator();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(steam))
        {
            return null;
        }

        var dir = NormalizePath(steam);
        return dir is not null && Directory.Exists(dir) ? dir : null;
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<string?> SteamDirectoryCandidates()
    {
        yield return ReadRegistryString(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
        yield return ReadRegistryString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        yield return ReadRegistryString(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(programFilesX86))
        {
            yield return Path.Combine(programFilesX86, "Steam");
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? ReadRegistryString(RegistryKey hive, string subKey, string valueName)
    {
        try
        {
            using var key = hive.OpenSubKey(subKey, writable: false);
            return key?.GetValue(valueName) as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>Caminho absoluto (aceita <c>/</c> do registro da Steam, aspas e variáveis de ambiente); nulo se inválido.</summary>
    private static string? NormalizePath(string path)
    {
        try
        {
            var trimmed = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (trimmed.Length == 0)
            {
                return null;
            }

            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    private static bool IsNumber(string text) => text.Length > 0 && text.All(char.IsAsciiDigit);

    /// <summary>
    /// Leitor mínimo do formato KeyValues da Valve (VDF em texto): chaves e valores entre aspas (com escapes
    /// <c>\\</c>, <c>\"</c>, <c>\n</c>, <c>\t</c>), blocos com chaves e comentários <c>//</c>.
    /// </summary>
    internal sealed class VdfNode
    {
        /// <summary>Pares na ordem do arquivo; o valor é <see cref="string"/> ou <see cref="VdfNode"/>.</summary>
        public List<KeyValuePair<string, object>> Entries { get; } = [];

        /// <summary>Valor de texto da chave (sem diferenciar maiúsculas), ou nulo.</summary>
        public string? GetString(string key)
        {
            foreach (var entry in Entries)
            {
                if (entry.Value is string text && string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    return text;
                }
            }

            return null;
        }

        /// <summary>Blocos com a chave (sem diferenciar maiúsculas).</summary>
        public IEnumerable<VdfNode> Nodes(string key)
        {
            foreach (var entry in Entries)
            {
                if (entry.Value is VdfNode node && string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    yield return node;
                }
            }
        }

        /// <summary>Lê o texto inteiro (tolerante: erros de formato só encerram a leitura).</summary>
        public static VdfNode Parse(string text)
        {
            var tokens = Tokenize(text);
            var position = 0;
            return ParseBlock(tokens, ref position, topLevel: true);
        }

        private static VdfNode ParseBlock(List<(bool IsString, string Text)> tokens, ref int position, bool topLevel)
        {
            var node = new VdfNode();
            while (position < tokens.Count)
            {
                var token = tokens[position];
                if (!token.IsString)
                {
                    position++;
                    if (token.Text == "}")
                    {
                        if (!topLevel)
                        {
                            return node;
                        }

                        continue;
                    }

                    // "{" sem chave: lê e descarta o bloco.
                    ParseBlock(tokens, ref position, topLevel: false);
                    continue;
                }

                position++;
                if (position >= tokens.Count)
                {
                    break;
                }

                var next = tokens[position];
                if (next.IsString)
                {
                    position++;
                    node.Entries.Add(new KeyValuePair<string, object>(token.Text, next.Text));
                }
                else if (next.Text == "{")
                {
                    position++;
                    node.Entries.Add(new KeyValuePair<string, object>(token.Text, ParseBlock(tokens, ref position, topLevel: false)));
                }

                // Chave seguida de "}": a chave é ignorada e o "}" é tratado na próxima volta.
            }

            return node;
        }

        private static List<(bool IsString, string Text)> Tokenize(string text)
        {
            var tokens = new List<(bool IsString, string Text)>();
            var i = 0;
            while (i < text.Length)
            {
                var c = text[i];
                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }

                if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    while (i < text.Length && text[i] != '\n')
                    {
                        i++;
                    }

                    continue;
                }

                if (c is '{' or '}')
                {
                    tokens.Add((false, c.ToString()));
                    i++;
                    continue;
                }

                if (c == '"')
                {
                    var sb = new StringBuilder();
                    i++;
                    while (i < text.Length && text[i] != '"')
                    {
                        if (text[i] == '\\' && i + 1 < text.Length)
                        {
                            var escaped = text[i + 1];
                            sb.Append(escaped switch
                            {
                                'n' => '\n',
                                't' => '\t',
                                _ => escaped,
                            });
                            i += 2;
                            continue;
                        }

                        sb.Append(text[i]);
                        i++;
                    }

                    i++; // aspas de fechamento
                    tokens.Add((true, sb.ToString()));
                    continue;
                }

                // Texto sem aspas (raro; ex.: condicionais [$WIN32]).
                var start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('{' or '}' or '"'))
                {
                    i++;
                }

                tokens.Add((true, text[start..i]));
            }

            return tokens;
        }
    }
}
