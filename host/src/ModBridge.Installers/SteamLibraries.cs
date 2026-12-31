using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace ModBridge.Installers;

/// <summary>A Steam deste computador e as bibliotecas dela (só leitura).</summary>
public static class SteamLibraries
{
    /// <summary>
    /// Pasta da Steam: <c>HKCU\Software\Valve\Steam\SteamPath</c>, depois <c>InstallPath</c> em HKLM e por fim
    /// <c>%ProgramFiles(x86)%\Steam</c>. Nulo fora do Windows ou se nenhuma existir.
    /// </summary>
    public static string? FindSteam()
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

            var dir = GameFiles.Normalize(candidate);
            if (dir is not null && Directory.Exists(dir))
            {
                return dir;
            }
        }

        return null;
    }

    /// <summary>
    /// Bibliotecas da Steam: as de <c>steamapps/libraryfolders.vdf</c> (as que dizem ter o jogo primeiro) e a própria pasta
    /// da Steam. Caminhos normalizados, sem repetição.
    /// </summary>
    internal static IReadOnlyList<string> List(string steamDirectory, string? appId = null)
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
                raw.AddRange(Parse(File.ReadAllText(file), appId));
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
            var normalized = GameFiles.Normalize(library);
            if (normalized is not null && seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        return result;
    }

    /// <summary>
    /// Caminhos das bibliotecas listadas num <c>libraryfolders.vdf</c> (formato novo, com <c>"path"</c> e
    /// <c>"apps"</c>, e o antigo, <c>"1" "D:\\SteamLibrary"</c>). As que declaram o jogo <paramref name="appId"/> vêm primeiro.
    /// </summary>
    internal static IReadOnlyList<string> Parse(string vdfText, string? appId = null)
    {
        ArgumentNullException.ThrowIfNull(vdfText);
        var root = VdfNode.Parse(vdfText);
        var withGame = new List<string>();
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

                var hasGame = appId is not null && library.Nodes("apps").Any(apps => apps.GetString(appId) is not null);
                (hasGame ? withGame : others).Add(path);
            }
        }

        return withGame.Concat(others).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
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
