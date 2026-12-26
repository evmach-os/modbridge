namespace ModBridge.Authoring.Coding;

/// <summary>
/// A cerca da IA de programação: todo caminho que o modelo pede passa por aqui, e só sai um caminho absoluto DENTRO da pasta
/// do projeto. Recusa caminho absoluto, <c>..</c>, unidade/fluxo alternativo (<c>:</c>), nomes de dispositivo, segmentos que o
/// Windows "corrige" (ponto ou espaço no fim) e qualquer atalho de pasta (junção/link simbólico) no meio do caminho.
/// <para>
/// Além da pasta, limita o que faz sentido mexer: lê textos do projeto e a documentação gerada em <c>.modbridge/ai</c>; grava só
/// código e textos. Pastas e arquivos que começam com ponto ficam fora (configurações de outras ferramentas, que executam
/// comandos), assim como o manifesto, o estado dos personagens (<c>.state</c>) e as saídas de build.
/// </para>
/// </summary>
public sealed class ProjectSandbox
{
    /// <summary>Maior arquivo lido ou gravado (bytes).</summary>
    public const int MaxFileBytes = 512 * 1024;

    internal const int MaxListed = 600;
    private const string DocsFolder = ".modbridge";
    private static readonly string[] s_docs = ["ai", "types"];
    private const string Manifest = "modbridge.project.json";

    private static readonly HashSet<string> s_extensions = new(StringComparer.OrdinalIgnoreCase) { ".cs", ".lua", ".ts", ".js", ".md", ".txt", ".json" };
    private static readonly HashSet<string> s_blockedFolders = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules" };

    private static readonly HashSet<string> s_devices = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Cerca em volta de <paramref name="root"/> (a pasta do projeto).</summary>
    public ProjectSandbox(string root)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!Directory.Exists(Root))
        {
            throw new AuthoringException($"A pasta do projeto não existe: {Root}");
        }
    }

    /// <summary>A pasta do projeto.</summary>
    public string Root { get; }

    /// <summary>Caminho absoluto de um arquivo que pode ser LIDO.</summary>
    /// <exception cref="AuthoringException">Fora do projeto ou de um tipo que a IA não lê.</exception>
    public string ResolveRead(string? relative) => Resolve(relative, write: false).Full;

    /// <summary>Caminho absoluto de um arquivo que pode ser GRAVADO.</summary>
    /// <exception cref="AuthoringException">Fora do projeto ou de um tipo que a IA não grava.</exception>
    public string ResolveWrite(string? relative) => Resolve(relative, write: true).Full;

    /// <summary>O caminho no formato do projeto (<c>Pasta/Arquivo.cs</c>), depois de conferido.</summary>
    public string Normalize(string? relative, bool write) => Resolve(relative, write).Relative;

    /// <summary>Os arquivos do projeto que a IA pode ler (sem a documentação gerada), com <c>/</c>.</summary>
    public IReadOnlyList<string> List() => Enumerate(Root, docs: false);

    /// <summary>A documentação gerada para as IAs e os tipos dos scripts (<c>.modbridge/ai</c> e <c>types</c>), com <c>/</c>.</summary>
    public IReadOnlyList<string> ListDocs()
    {
        var parent = Path.Combine(Root, DocsFolder);
        return IsLink(parent)
            ? []
            : s_docs.Select(d => Path.Combine(parent, d)).Where(d => Directory.Exists(d) && !IsLink(d)).SelectMany(d => Enumerate(d, docs: true)).ToList();
    }

    private List<string> Enumerate(string start, bool docs)
    {
        var result = new List<string>();
        var pending = new Stack<string>();
        pending.Push(start);
        while (pending.Count > 0 && result.Count < MaxListed)
        {
            var dir = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir).Order(StringComparer.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileName(file);
                    if (!name.StartsWith('.') && s_extensions.Contains(Path.GetExtension(name)) && !IsLink(file))
                    {
                        result.Add(Path.GetRelativePath(Root, file).Replace('\\', '/'));
                    }
                }

                foreach (var sub in Directory.EnumerateDirectories(dir).OrderDescending(StringComparer.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileName(sub);
                    if ((docs || (!name.StartsWith('.') && !s_blockedFolders.Contains(name))) && !IsLink(sub))
                    {
                        pending.Push(sub);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Pasta que sumiu ou sem acesso: segue com o resto.
            }
        }

        return result;
    }

    private (string Full, string Relative) Resolve(string? relative, bool write)
    {
        var text = (relative ?? string.Empty).Trim().Trim('"', '`', '\'');
        if (text.Length == 0)
        {
            throw new AuthoringException("Informe o caminho do arquivo (relativo ao projeto, ex.: Principal/Main.cs).");
        }

        if (text.StartsWith("./", StringComparison.Ordinal) || text.StartsWith(".\\", StringComparison.Ordinal))
        {
            text = text[2..];
        }

        // "/x", "\x", "\\servidor\x", "C:\x", "C:x", "arquivo.cs:fluxo" e "\\?\...": nada disso é relativo ao projeto.
        if (text.Length == 0 || Path.IsPathRooted(text) || text.Contains(':') || text[0] is '/' or '\\' or '~' || text.Any(char.IsControl))
        {
            throw Outside(text);
        }

        var segments = text.Replace('\\', '/').Split('/');
        foreach (var segment in segments)
        {
            if (segment is ".." or "." or "" || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || segment[^1] is '.' or ' ' || segment[0] == ' ')
            {
                throw Outside(text);
            }

            if (s_devices.Contains(segment.Split('.')[0].TrimEnd()))
            {
                throw new AuthoringException($"\"{segment}\" é um nome reservado do Windows.");
            }
        }

        var full = Path.GetFullPath(Path.Combine(Root, string.Join(Path.DirectorySeparatorChar, segments)));
        if (!full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw Outside(text);
        }

        // Nenhum pedaço existente do caminho pode ser atalho: uma junção levaria a leitura/gravação para fora.
        var current = Root;
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            if (IsLink(current))
            {
                throw new AuthoringException($"\"{text}\" passa por um atalho ({segment}): a IA só mexe em arquivos da própria pasta do projeto.");
            }
        }

        CheckKind(segments, write);
        return (full, string.Join('/', segments));
    }

    private static void CheckKind(string[] segments, bool write)
    {
        var path = string.Join('/', segments);
        var isDocs = segments.Length > 2
                     && segments[0].Equals(DocsFolder, StringComparison.OrdinalIgnoreCase)
                     && s_docs.Contains(segments[1], StringComparer.OrdinalIgnoreCase);
        if (isDocs ? write : segments.Any(s => s.StartsWith('.')))
        {
            throw new AuthoringException($"\"{path}\" é uma pasta ou arquivo interno: a IA não {(write ? "grava" : "lê")} ali.");
        }

        if (segments.SkipLast(1).Any(s_blockedFolders.Contains))
        {
            throw new AuthoringException($"\"{path}\" é saída de build: a IA não mexe ali.");
        }

        if (!s_extensions.Contains(Path.GetExtension(segments[^1])))
        {
            throw new AuthoringException($"A IA só {(write ? "grava" : "lê")} arquivos .cs, .lua, .ts, .js, .md, .txt e .json (pedido: {path}).");
        }

        if (write && segments[^1].Equals(Manifest, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthoringException($"O manifesto ({Manifest}) só é alterado por você, no Studio.");
        }
    }

    private static AuthoringException Outside(string path) =>
        new($"\"{path}\" está fora do projeto (ou não é um caminho relativo): a IA só lê e grava dentro da pasta do projeto.");

    private static bool IsLink(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 && new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false; // ainda não existe: vai ser criado aqui dentro
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true; // não deu para conferir: trata como atalho (recusa)
        }
    }
}
