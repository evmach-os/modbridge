using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Arquivo-fonte de script (caminho + texto).</summary>
public sealed record ScriptSourceFile(string Path, string Text);

/// <summary>Gravidade de um diagnóstico de compilação.</summary>
public enum ScriptDiagnosticSeverity
{
    /// <summary>Informação.</summary>
    Info = 0,

    /// <summary>Aviso.</summary>
    Warning = 1,

    /// <summary>Erro (impede a carga).</summary>
    Error = 2,
}

/// <summary>Diagnóstico de compilação com arquivo, linha e coluna (1-based).</summary>
public sealed record ScriptDiagnostic(
    ScriptDiagnosticSeverity Severity,
    string Id,
    string Message,
    string? FilePath,
    int Line,
    int Column)
{
    /// <summary>Formato de compilador: <c>arquivo(linha,coluna): error CS0103: mensagem</c>.</summary>
    public override string ToString()
    {
        var kind = Severity switch
        {
            ScriptDiagnosticSeverity.Error => "error",
            ScriptDiagnosticSeverity.Warning => "warning",
            _ => "info",
        };
        var where = string.IsNullOrEmpty(FilePath) ? "<script>" : FilePath;
        return string.Create(CultureInfo.InvariantCulture, $"{where}({Line},{Column}): {kind} {Id}: {Message}");
    }
}

/// <summary>Onde um tipo foi declarado (arquivo, linha e coluna 1-based).</summary>
/// <param name="FilePath">Arquivo.</param>
/// <param name="Line">Linha (1-based).</param>
/// <param name="Column">Coluna (1-based).</param>
public sealed record ScriptTypeLocation(string FilePath, int Line, int Column);

/// <summary>Resultado de uma compilação de script.</summary>
public sealed class ScriptCompileResult
{
    private static readonly IReadOnlyDictionary<string, ScriptTypeLocation> s_noTypes =
        new Dictionary<string, ScriptTypeLocation>(StringComparer.Ordinal);

    internal ScriptCompileResult(
        string assemblyName,
        byte[]? peImage,
        byte[]? pdbImage,
        IReadOnlyList<ScriptDiagnostic> diagnostics,
        TimeSpan duration,
        IReadOnlyDictionary<string, ScriptTypeLocation>? typeLocations = null)
    {
        AssemblyName = assemblyName;
        PeImage = peImage;
        PdbImage = pdbImage;
        Diagnostics = diagnostics;
        Duration = duration;
        TypeLocations = typeLocations ?? s_noTypes;
    }

    /// <summary>Compilou sem erros?</summary>
    public bool Success => PeImage is not null && ErrorCount == 0;

    /// <summary>Nome do assembly gerado.</summary>
    public string AssemblyName { get; }

    /// <summary>Imagem do assembly (nulo se falhou).</summary>
    public byte[]? PeImage { get; }

    /// <summary>PDB portátil (linhas nas pilhas de exceção).</summary>
    public byte[]? PdbImage { get; }

    /// <summary>Erros e avisos.</summary>
    public IReadOnlyList<ScriptDiagnostic> Diagnostics { get; }

    /// <summary>Quantidade de erros.</summary>
    public int ErrorCount => Diagnostics.Count(d => d.Severity == ScriptDiagnosticSeverity.Error);

    /// <summary>Quantidade de avisos.</summary>
    public int WarningCount => Diagnostics.Count(d => d.Severity == ScriptDiagnosticSeverity.Warning);

    /// <summary>Tempo de compilação.</summary>
    public TimeSpan Duration { get; }

    /// <summary>
    /// Onde cada tipo do código foi declarado, pelo nome completo de reflexão (<see cref="Type.FullName"/>:
    /// <c>Namespace.Tipo</c>, aninhados com <c>+</c>). Vazio se a compilação falhou.
    /// </summary>
    public IReadOnlyDictionary<string, ScriptTypeLocation> TypeLocations { get; }
}

/// <summary>
/// Compila scripts C# em memória com Roslyn. Referências: assemblies confiáveis da plataforma (TPA) + SDK +
/// Scripting + Llm + Ai + Memory + Google.Protobuf. Nunca lança por erro de compilação: tudo vem em
/// <see cref="ScriptCompileResult.Diagnostics"/>.
/// </summary>
public sealed class ScriptCompiler
{
    /// <summary>
    /// Usings globais injetados em todo script (o script pode repetir sem problema). Cada item vira
    /// <c>global using &lt;item&gt;;</c> — inclusive o apelido <c>Perception = ModBridge.Scripting.Perception</c>, que
    /// desfaz a ambiguidade com o serviço gRPC <c>ModBridge.Protocol.V1.Perception</c> (o <c>Perceive(Perception p, ...)</c>
    /// dos cérebros).
    /// </summary>
    public static IReadOnlyList<string> DefaultUsings { get; } =
    [
        "System",
        "System.Collections.Generic",
        "System.Linq",
        "System.Threading",
        "System.Threading.Tasks",
        "ModBridge.Protocol.V1",
        "ModBridge.Sdk",
        "ModBridge.Scripting",
        "ModBridge.Llm",
        "ModBridge.Ai",
        "ModBridge.Memory",
        "ModBridge.Voxels",
        "Perception = ModBridge.Scripting.Perception",
    ];

    // Caras: só existem se algo for mesmo compilado aqui.
    private static readonly Lazy<ImmutableArray<MetadataReference>> s_platformReferences =
        new(BuildPlatformReferences, LazyThreadSafetyMode.ExecutionAndPublication);

    // Ruído comum quando o script repete os usings globais ou referencia facades.
    private static readonly ImmutableDictionary<string, ReportDiagnostic> s_suppressed =
        new Dictionary<string, ReportDiagnostic>
        {
            ["CS8933"] = ReportDiagnostic.Suppress, // using já declarado como global
            ["CS0105"] = ReportDiagnostic.Suppress, // using duplicado
            ["CS1701"] = ReportDiagnostic.Suppress, // unificação de versão de assembly
            ["CS1702"] = ReportDiagnostic.Suppress,
            ["CS1705"] = ReportDiagnostic.Suppress,
            ["CS8019"] = ReportDiagnostic.Suppress, // using desnecessário
        }.ToImmutableDictionary();

    /// <summary>Os assemblies do ModBridge (e o que eles expõem) que todo script enxerga.</summary>
    internal static IReadOnlyList<System.Reflection.Assembly> RequiredAssemblies { get; } =
    [
        typeof(object).Assembly,
        typeof(Enumerable).Assembly,
        typeof(IModScript).Assembly,
        typeof(ModBridgeClient).Assembly,
        typeof(Google.Protobuf.IMessage).Assembly,
        typeof(Grpc.Core.StatusCode).Assembly,
        typeof(ModBridge.Llm.MotorLlmClient).Assembly,
        typeof(ModBridge.Ai.AiClient).Assembly,
        typeof(ModBridge.Memory.CharacterMemory).Assembly,
        typeof(ModBridge.Voxels.VoxelWorker).Assembly,
    ];

    private readonly IReadOnlyList<string> _additionalReferences;
    private readonly ScriptCompileCache? _cache;
    private readonly CSharpParseOptions _parseOptions;
    private readonly CSharpCompilationOptions _compilationOptions;

    /// <summary>Cria o compilador.</summary>
    /// <param name="additionalReferences">Caminhos de DLLs extras que os scripts podem usar.</param>
    /// <param name="cacheDirectory">Pasta dos mods já compilados (nulo = compila sempre). Só vale para <see cref="CompileFiles"/>.</param>
    public ScriptCompiler(IEnumerable<string>? additionalReferences = null, string? cacheDirectory = null)
    {
        _additionalReferences = additionalReferences?.ToList() ?? [];
        _cache = string.IsNullOrWhiteSpace(cacheDirectory) ? null : new ScriptCompileCache(cacheDirectory);
        _parseOptions = new CSharpParseOptions(
            LanguageVersion.Latest,
            DocumentationMode.None,
            SourceCodeKind.Regular,
            ["MODBRIDGE", "MODBRIDGE_SCRIPT"]);
        _compilationOptions = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            .WithOptimizationLevel(OptimizationLevel.Debug)
            .WithNullableContextOptions(NullableContextOptions.Enable)
            .WithConcurrentBuild(true)
            .WithDeterministic(false)
            .WithSpecificDiagnosticOptions(s_suppressed);
    }

    /// <summary>Este código já está compilado no armazém?</summary>
    internal bool IsReady(IReadOnlyList<ScriptSourceFile> files) =>
        _cache?.Read(ScriptCompileCache.KeyFor(files, _additionalReferences)) is not null;

    private ImmutableArray<MetadataReference> References() => s_platformReferences.Value.AddRange(
        _additionalReferences.Where(File.Exists).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)));

    /// <summary>
    /// Pré-aquece o Roslyn (primeira compilação é bem mais lenta). Bom chamar ao iniciar o host.
    /// </summary>
    public void WarmUp()
    {
        Compile(
            new ScriptSourceFile("warmup.cs", "public sealed class __Warmup : ModBridge.Scripting.IModScript { }"),
            null,
            "ModBridge.Script.Warmup");
    }

    /// <summary>Compila um script (+ arquivos compartilhados) num assembly em memória.</summary>
    /// <param name="script">Arquivo principal.</param>
    /// <param name="sharedFiles">Arquivos de <c>scripts/_shared</c> compilados junto.</param>
    /// <param name="assemblyName">Nome do assembly (nulo = gerado, único).</param>
    public ScriptCompileResult Compile(
        ScriptSourceFile script,
        IReadOnlyList<ScriptSourceFile>? sharedFiles = null,
        string? assemblyName = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        var name = assemblyName ?? $"ModBridge.Script.{SanitizeName(Path.GetFileNameWithoutExtension(script.Path))}.{Guid.NewGuid():N}";
        var files = new List<ScriptSourceFile>(1 + (sharedFiles?.Count ?? 0)) { script };
        if (sharedFiles is not null)
        {
            files.AddRange(sharedFiles);
        }

        return CompileCore(files, name, script.Path);
    }

    /// <summary>
    /// Compila vários arquivos juntos num só assembly em memória (modo projeto: todos os <c>*.cs</c> do projeto).
    /// Lista vazia compila um assembly vazio (sucesso).
    /// </summary>
    /// <param name="files">Arquivos (caminho + texto).</param>
    /// <param name="assemblyName">Nome do assembly (nulo = gerado, único).</param>
    public ScriptCompileResult CompileFiles(IReadOnlyList<ScriptSourceFile> files, string? assemblyName = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        var name = assemblyName ?? $"ModBridge.Project.{Guid.NewGuid():N}";
        if (_cache is null)
        {
            return CompileCore(files, name, files.Count > 0 ? files[0].Path : null);
        }

        var key = ScriptCompileCache.KeyFor(files, _additionalReferences);
        if (_cache.Read(key) is { } ready)
        {
            return ready;
        }

        var result = CompileCore(files, name, files.Count > 0 ? files[0].Path : null);
        _cache.Write(key, result);
        return result;
    }

    private ScriptCompileResult CompileCore(IReadOnlyList<ScriptSourceFile> files, string name, string? primaryPath)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var trees = new List<SyntaxTree>(1 + files.Count)
            {
                Parse(GlobalUsingsSource(), "<global-usings>.g.cs"),
            };
            trees.AddRange(files.Select(f => Parse(f.Text, f.Path)));

            var compilation = CSharpCompilation.Create(name, trees, References(), _compilationOptions);
            using var pe = new MemoryStream();
            using var pdb = new MemoryStream();
            var emit = compilation.Emit(
                pe,
                pdb,
                options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            var diagnostics = emit.Diagnostics
                .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning && !d.IsSuppressed)
                .OrderByDescending(d => d.Severity)
                .ThenBy(d => d.Location.SourceTree?.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(d => d.Location.SourceSpan.Start)
                .Select(ToDiagnostic)
                .ToList();
            if (!emit.Success)
            {
                sw.Stop();
                return new ScriptCompileResult(name, null, null, diagnostics, sw.Elapsed);
            }

            var types = CollectTypeLocations(compilation);
            sw.Stop();
            return new ScriptCompileResult(name, pe.ToArray(), pdb.ToArray(), diagnostics, sw.Elapsed, types);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ScriptCompileResult(
                name,
                null,
                null,
                [new ScriptDiagnostic(ScriptDiagnosticSeverity.Error, "MB0001", $"falha interna do compilador: {ex.Message}", primaryPath, 1, 1)],
                sw.Elapsed);
        }
    }

    /// <summary>Mapeia nome completo de reflexão → local da declaração, para todos os tipos do código-fonte.</summary>
    private static Dictionary<string, ScriptTypeLocation> CollectTypeLocations(CSharpCompilation compilation)
    {
        var result = new Dictionary<string, ScriptTypeLocation>(StringComparer.Ordinal);
        var pending = new Stack<INamespaceOrTypeSymbol>();
        pending.Push(compilation.Assembly.GlobalNamespace);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var member in current.GetMembers())
            {
                if (member is INamespaceSymbol ns)
                {
                    pending.Push(ns);
                }
                else if (member is INamedTypeSymbol type)
                {
                    pending.Push(type);
                    var location = type.Locations.FirstOrDefault(l => l.IsInSource);
                    if (location is null)
                    {
                        continue;
                    }

                    var span = location.GetMappedLineSpan();
                    result.TryAdd(
                        MetadataFullName(type),
                        new ScriptTypeLocation(span.Path, span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1));
                }
            }
        }

        return result;
    }

    private static string MetadataFullName(INamedTypeSymbol type)
    {
        if (type.ContainingType is { } outer)
        {
            return MetadataFullName(outer) + "+" + type.MetadataName;
        }

        var ns = type.ContainingNamespace;
        return ns is null || ns.IsGlobalNamespace ? type.MetadataName : ns.ToDisplayString() + "." + type.MetadataName;
    }

    /// <summary>Escreve os diagnósticos no log (erros sempre; avisos até <paramref name="maxWarnings"/>).</summary>
    public static void PrintDiagnostics(ScriptCompileResult result, IScriptLog log, int maxWarnings = 10)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(log);
        var warnings = 0;
        foreach (var d in result.Diagnostics)
        {
            if (d.Severity == ScriptDiagnosticSeverity.Error)
            {
                log.Error(d.ToString());
            }
            else if (d.Severity == ScriptDiagnosticSeverity.Warning && warnings++ < maxWarnings)
            {
                log.Warn(d.ToString());
            }
        }

        if (warnings > maxWarnings)
        {
            log.Warn($"(+{warnings - maxWarnings} avisos omitidos)");
        }
    }

    private SyntaxTree Parse(string text, string path) =>
        CSharpSyntaxTree.ParseText(SourceText.From(text, Encoding.UTF8), _parseOptions, path);

    private static string GlobalUsingsSource()
    {
        var sb = new StringBuilder();
        foreach (var u in DefaultUsings)
        {
            sb.Append("global using ").Append(u).AppendLine(";");
        }

        return sb.ToString();
    }

    private static ScriptDiagnostic ToDiagnostic(Diagnostic d)
    {
        var severity = d.Severity switch
        {
            DiagnosticSeverity.Error => ScriptDiagnosticSeverity.Error,
            DiagnosticSeverity.Warning => ScriptDiagnosticSeverity.Warning,
            _ => ScriptDiagnosticSeverity.Info,
        };
        string? path = null;
        int line = 0, column = 0;
        if (d.Location.IsInSource)
        {
            var span = d.Location.GetMappedLineSpan();
            path = span.Path;
            line = span.StartLinePosition.Line + 1;
            column = span.StartLinePosition.Character + 1;
        }

        return new ScriptDiagnostic(severity, d.Id, d.GetMessage(CultureInfo.InvariantCulture), path, line, column);
    }

    private static string SanitizeName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        }

        return sb.Length == 0 ? "script" : sb.ToString();
    }

    private static ImmutableArray<MetadataReference> BuildPlatformReferences()
    {
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    byName.TryAdd(Path.GetFileNameWithoutExtension(path), path);
                }
            }
        }

        // Garante as dependências diretas dos scripts mesmo se o TPA não as listar (ex.: host embutido).
        foreach (var asm in RequiredAssemblies)
        {
            if (!string.IsNullOrEmpty(asm.Location))
            {
                byName.TryAdd(Path.GetFileNameWithoutExtension(asm.Location), asm.Location);
            }
        }

        var builder = ImmutableArray.CreateBuilder<MetadataReference>(byName.Count);
        foreach (var path in byName.Values)
        {
            try
            {
                builder.Add(MetadataReference.CreateFromFile(path));
            }
            catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
            {
                // Ignora arquivos que não são assemblies gerenciados.
            }
        }

        return builder.ToImmutable();
    }
}
