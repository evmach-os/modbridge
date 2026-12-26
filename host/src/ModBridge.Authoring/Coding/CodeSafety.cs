using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using ModBridge.Scripting;

namespace ModBridge.Authoring.Coding;

/// <summary>Um trecho que mexe no computador, fora do jogo.</summary>
/// <param name="Category"><c>arquivos</c>, <c>rede</c>, <c>processos</c>, <c>registro</c>, <c>codigo-nativo</c> ou <c>codigo-dinamico</c>.</param>
/// <param name="File">Caminho relativo, com <c>/</c>.</param>
/// <param name="Line">Linha (1 = primeira).</param>
/// <param name="Code">A linha do código.</param>
public sealed record SafetyFinding(string Category, string File, int Line, string Code);

/// <summary>O que o aviso mostra antes de rodar.</summary>
/// <param name="Findings">Os trechos.</param>
/// <param name="Signature">Muda quando um arquivo com trecho apontado muda: o aceite vale só para este código. Vazia = nada a avisar.</param>
public sealed record SafetyReport(IReadOnlyList<SafetyFinding> Findings, string Signature)
{
    /// <summary>Há algo a avisar.</summary>
    public bool NeedsConsent => Findings.Count > 0;
}

/// <summary>
/// Procura código que mexe em arquivos, rede, processos ou registro. É um aviso para o usuário decidir, não uma barreira: um
/// projeto é um programa com as permissões dele. Olha a sintaxe (comentário e texto entre aspas não contam) e erra para o lado
/// de avisar.
/// </summary>
public static class CodeSafety
{
    private const int MaxPerFile = 25;

    // Os símbolos do ScriptCompiler: sem eles, um trecho dentro de "#if MODBRIDGE" passaria sem aviso.
    private static readonly CSharpParseOptions s_options = new(LanguageVersion.Latest, preprocessorSymbols: ["MODBRIDGE", "MODBRIDGE_SCRIPT"]);

    private static readonly Dictionary<string, string> s_types = Build(
        ("arquivos", "File FileInfo FileStream Directory DirectoryInfo DriveInfo StreamReader StreamWriter FileSystemWatcher FileSystem ZipFile ZipArchive MemoryMappedFile IsolatedStorageFile SqliteConnection RandomAccess"),
        ("rede", "HttpClient HttpClientHandler SocketsHttpHandler HttpMessageInvoker WebClient WebRequest HttpWebRequest FtpWebRequest Socket TcpClient TcpListener UdpClient ClientWebSocket HttpListener SmtpClient Dns Ping NetworkStream SslStream QuicConnection NamedPipeClientStream NamedPipeServerStream"),
        ("processos", "Process ProcessStartInfo PowerShell AppDomain ServiceController"),
        ("registro", "Registry RegistryKey RegistryHive"),
        ("codigo-nativo", "DllImport DllImportAttribute LibraryImport LibraryImportAttribute NativeLibrary Marshal UnmanagedCallersOnly"),
        ("codigo-dinamico", "Assembly AssemblyLoadContext Activator ILGenerator DynamicMethod AssemblyBuilder CSharpCompilation CSharpScript BinaryFormatter"));

    // Usar o namespace já conta: cobre os tipos que não estão na lista e os apelidos (using X = System.IO).
    private static readonly (string Name, string Category)[] s_namespaces =
    [
        ("System.IO", "arquivos"), ("Microsoft.Data", "arquivos"), ("System.Net", "rede"), ("System.Diagnostics.Process", "processos"),
        ("System.Management", "processos"), ("Microsoft.Win32", "registro"), ("System.Runtime.InteropServices", "codigo-nativo"),
        ("System.Reflection", "codigo-dinamico"), ("System.Runtime.Loader", "codigo-dinamico"), ("Microsoft.CodeAnalysis", "codigo-dinamico"),
    ];

    // Chamadas de reflexão, perigosas em qualquer objeto: chegam às classes de cima sem escrever o nome delas.
    private static readonly HashSet<string> s_reflection = new(StringComparer.Ordinal)
    {
        "GetMethod", "GetMethods", "GetRuntimeMethod", "InvokeMember", "CreateInstance", "GetConstructor", "GetConstructors", "DynamicInvoke",
    };

    /// <summary>Confere os <c>.cs</c> do projeto que está no disco.</summary>
    public static SafetyReport ScanProject(string root, IEnumerable<string> files) =>
        Scan(files.Select(f => (Path.GetRelativePath(root, f).Replace('\\', '/'), Read(f))));

    /// <summary>Confere uma lista de arquivos.</summary>
    public static SafetyReport Scan(IEnumerable<(string Path, string Text)> files)
    {
        var findings = new List<SafetyFinding>();
        var flagged = new StringBuilder();
        // Lua e TypeScript não alcançam o computador: o motor deles não tem arquivos, rede nem processos.
        foreach (var (path, text) in files.Where(f => ProjectLanguages.OfFile(f.Path) is null or ProjectLanguages.CSharp).OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            var found = ScanFile(path, text);
            if (found.Count > 0)
            {
                findings.AddRange(found);
                flagged.Append(path).Append('\0').Append(text.ReplaceLineEndings("\n")).Append('\0');
            }
        }

        return new SafetyReport(
            findings,
            findings.Count == 0 ? string.Empty : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(flagged.ToString())))[..32]);
    }

    private static List<SafetyFinding> ScanFile(string path, string text)
    {
        var tree = CSharpSyntaxTree.ParseText(text, s_options);
        var lines = tree.GetText().Lines;
        var found = new SortedDictionary<(int Line, string Category), string>();

        void Add(SyntaxNode node, string category)
        {
            var line = tree.GetLineSpan(node.Span).StartLinePosition.Line;
            var code = lines[line].ToString().Trim();
            found[(line + 1, category)] = code.Length <= 200 ? code : code[..200] + "…";
        }

        foreach (var node in tree.GetRoot().DescendantNodes())
        {
            switch (node)
            {
                case SimpleNameSyntax name when Category(name) is { } category:
                    Add(name, category);
                    break;
                case UsingDirectiveSyntax { NamespaceOrType: { } type } when NamespaceCategory(Plain(type)) is { } category:
                    Add(type, category);
                    break;
                case QualifiedNameSyntax { Parent: not QualifiedNameSyntax } type when NamespaceCategory(Plain(type)) is { } category:
                    Add(type, category);
                    break;
                case MemberAccessExpressionSyntax { Parent: not MemberAccessExpressionSyntax } member when NamespaceCategory(Plain(member)) is { } category:
                    Add(member, category);
                    break;
                case UnsafeStatementSyntax or PointerTypeSyntax or FunctionPointerTypeSyntax:
                    Add(node, "codigo-nativo");
                    break;
                case MethodDeclarationSyntax method when method.Modifiers.Any(m => m.IsKind(SyntaxKind.ExternKeyword)):
                    Add(method, "codigo-nativo");
                    break;
            }
        }

        return found.Take(MaxPerFile).Select(f => new SafetyFinding(f.Key.Category, path, f.Key.Line, f.Value)).ToList();
    }

    private static string? Category(SimpleNameSyntax name)
    {
        var text = name.Identifier.ValueText; // já sem escapes (\u0046ile)

        // "e.File" ou "x.Process()" é membro de outra coisa; só conta depois de um namespace (IO.File, System.IO.File).
        if (name.Parent is MemberAccessExpressionSyntax member && member.Name == name && !LooksLikeNamespace(member.Expression))
        {
            var target = (member.Expression as SimpleNameSyntax)?.Identifier.ValueText;
            return s_reflection.Contains(text) || (text == "GetType" && target == "Type")
                ? "codigo-dinamico"
                : text is "Exit" or "FailFast" && target == "Environment" ? "processos" : null;
        }

        // Nome de argumento (File: x) e membro depois de "?." não são o tipo.
        if (name.Parent is NameColonSyntax or NameEqualsSyntax)
        {
            return null;
        }

        if (name.Parent is MemberBindingExpressionSyntax)
        {
            return s_reflection.Contains(text) ? "codigo-dinamico" : null;
        }

        // Chamada direta de um método do próprio script com o mesmo nome: Process(...).
        if (name.Parent is InvocationExpressionSyntax call && call.Expression == name)
        {
            return null;
        }

        return s_types.GetValueOrDefault(text);
    }

    private static bool LooksLikeNamespace(ExpressionSyntax expression)
    {
        var text = Plain(expression);
        return text is "System" or "Microsoft" or "IO" or "Net" || text.StartsWith("System.", StringComparison.Ordinal) || text.StartsWith("Microsoft.", StringComparison.Ordinal);
    }

    private static string? NamespaceCategory(string text)
    {
        foreach (var (name, category) in s_namespaces)
        {
            if (text.Equals(name, StringComparison.Ordinal) || text.StartsWith(name + ".", StringComparison.Ordinal))
            {
                return text.StartsWith("System.IO.Path", StringComparison.Ordinal) ? null : category; // só monta texto de caminho
            }
        }

        return null;
    }

    /// <summary>O nome sem <c>global::</c>, espaços nem escapes.</summary>
    private static string Plain(SyntaxNode node)
    {
        var text = string.Concat(node.DescendantTokens().Select(t => t.ValueText));
        return text.StartsWith("global::", StringComparison.Ordinal) ? text["global::".Length..] : text;
    }

    private static string Read(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sem ler não dá para dizer que é seguro.
            throw new AuthoringException($"Não foi possível conferir {Path.GetFileName(file)} antes de rodar: {ex.Message}", ex);
        }
    }

    private static Dictionary<string, string> Build(params (string Category, string Names)[] groups) =>
        groups.SelectMany(g => g.Names.Split(' ').Select(n => (n, g.Category))).ToDictionary(p => p.n, p => p.Category, StringComparer.Ordinal);
}
