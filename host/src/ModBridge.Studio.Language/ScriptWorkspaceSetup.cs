using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Host;
using Microsoft.CodeAnalysis.Host.Mef;
using ModBridge.Scripting;

namespace ModBridge.Studio.Language;

/// <summary>
/// Configuração do projeto Roslyn do IDE. Espelha o <see cref="ScriptCompiler"/> (referências TPA + SDK + Scripting +
/// Llm + Ai + Memory + Google.Protobuf, usings globais de <see cref="ScriptCompiler.DefaultUsings"/>, C# mais recente, nullable ligado,
/// biblioteca, mesmos diagnósticos suprimidos) para que o editor mostre os mesmos erros que o runtime.
/// Única diferença: comentários XML são analisados (<see cref="DocumentationMode.Parse"/>, sem diagnósticos novos)
/// para colorir <c>///</c> e mostrar a documentação do próprio projeto no hover.
/// </summary>
internal static class ScriptWorkspaceSetup
{
    /// <summary>Nome do documento oculto com os <c>global using</c> (igual ao do <see cref="ScriptCompiler"/>).</summary>
    public const string GlobalUsingsDocumentName = "<global-usings>.g.cs";

    private static readonly string[] s_preprocessorSymbols = ["MODBRIDGE", "MODBRIDGE_SCRIPT"];

    // Mesmo conjunto do ScriptCompiler (ruído de usings repetidos/facades).
    private static readonly ImmutableDictionary<string, ReportDiagnostic> s_suppressed =
        new Dictionary<string, ReportDiagnostic>
        {
            ["CS8933"] = ReportDiagnostic.Suppress,
            ["CS0105"] = ReportDiagnostic.Suppress,
            ["CS1701"] = ReportDiagnostic.Suppress,
            ["CS1702"] = ReportDiagnostic.Suppress,
            ["CS1705"] = ReportDiagnostic.Suppress,
            ["CS8019"] = ReportDiagnostic.Suppress,
        }.ToImmutableDictionary();

    private static readonly Lazy<HostServices> s_host =
        new(CreateHost, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<ImmutableArray<MetadataReference>> s_platformReferences =
        new(BuildPlatformReferences, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Opções de parse (iguais às do runtime, exceto pelos comentários XML analisados).</summary>
    public static CSharpParseOptions ParseOptions { get; } = new(
        LanguageVersion.Latest,
        DocumentationMode.Parse,
        SourceCodeKind.Regular,
        s_preprocessorSymbols);

    /// <summary>Opções de compilação (iguais às do runtime).</summary>
    public static CSharpCompilationOptions CompilationOptions { get; } =
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            .WithOptimizationLevel(OptimizationLevel.Debug)
            .WithNullableContextOptions(NullableContextOptions.Enable)
            .WithConcurrentBuild(true)
            .WithDeterministic(false)
            .WithSpecificDiagnosticOptions(s_suppressed);

    /// <summary>Texto do documento de usings globais.</summary>
    public static string GlobalUsingsSource { get; } = BuildGlobalUsings();

    /// <summary>
    /// Serviços do host (MEF) com Workspaces + Features (C#). Compartilhado por todas as instâncias; compor o
    /// catálogo não cria nenhum serviço (o de completion só nasce quando pedido).
    /// </summary>
    public static HostServices Host => s_host.Value;

    /// <summary>Referências padrão + extras (arquivos inexistentes são ignorados).</summary>
    public static ImmutableArray<MetadataReference> GetReferences(IEnumerable<string>? additionalReferences)
    {
        var refs = s_platformReferences.Value;
        if (additionalReferences is null)
        {
            return refs;
        }

        var builder = refs.ToBuilder();
        foreach (var path in additionalReferences)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                continue;
            }

            try
            {
                builder.Add(CreateReference(path, null));
            }
            catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
            {
                // Arquivo que não é assembly gerenciado: ignora (o runtime também falharia).
            }
        }

        return builder.ToImmutable();
    }

    private static string BuildGlobalUsings()
    {
        var sb = new StringBuilder();
        foreach (var u in ScriptCompiler.DefaultUsings)
        {
            sb.Append("global using ").Append(u).AppendLine(";");
        }

        return sb.ToString();
    }

    private static HostServices CreateHost()
    {
        var assemblies = new List<Assembly>(MefHostServices.DefaultAssemblies);

        bool Has(string name) =>
            assemblies.Any(a => string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase));

        // Garante Workspaces/Features de C# mesmo se a carga "vizinha" do Roslyn não achar (ex.: single-file).
        if (!Has("Microsoft.CodeAnalysis.CSharp.Workspaces"))
        {
            TryAdd(assemblies, "Microsoft.CodeAnalysis.CSharp.Workspaces");
        }

        if (!Has("Microsoft.CodeAnalysis.Features"))
        {
            assemblies.Add(typeof(CompletionService).Assembly);
        }

        if (!Has("Microsoft.CodeAnalysis.CSharp.Features"))
        {
            TryAdd(assemblies, "Microsoft.CodeAnalysis.CSharp.Features");
        }

        return MefHostServices.Create(assemblies.Distinct());
    }

    private static void TryAdd(List<Assembly> assemblies, string name)
    {
        try
        {
            assemblies.Add(Assembly.Load(new AssemblyName(name)));
        }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            // Sem o assembly: os recursos que dependem dele ficam indisponíveis.
        }
    }

    private static ImmutableArray<MetadataReference> BuildPlatformReferences()
    {
        // Mesma regra do ScriptCompiler: TPA + dependências diretas dos scripts.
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

        var required = new[]
        {
            typeof(object).Assembly,
            typeof(Enumerable).Assembly,
            typeof(IModScript).Assembly,
            typeof(ModBridge.Sdk.ModBridgeClient).Assembly,
            Type.GetType("Google.Protobuf.IMessage, Google.Protobuf", throwOnError: false)?.Assembly,
            Type.GetType("Grpc.Core.StatusCode, Grpc.Core.Api", throwOnError: false)?.Assembly,
            typeof(ModBridge.Llm.MotorLlmClient).Assembly,
            typeof(ModBridge.Ai.AiClient).Assembly,
            typeof(ModBridge.Memory.CharacterMemory).Assembly,
            typeof(ModBridge.Voxels.VoxelWorker).Assembly,
        };
        foreach (var asm in required)
        {
            if (asm is not null && !string.IsNullOrEmpty(asm.Location))
            {
                byName.TryAdd(Path.GetFileNameWithoutExtension(asm.Location), asm.Location);
            }
        }

        var docs = new XmlDocLocator();
        var builder = ImmutableArray.CreateBuilder<MetadataReference>(byName.Count);
        foreach (var path in byName.Values)
        {
            try
            {
                builder.Add(CreateReference(path, docs));
            }
            catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
            {
                // Ignora arquivos que não são assemblies gerenciados.
            }
        }

        return builder.ToImmutable();
    }

    private static MetadataReference CreateReference(string path, XmlDocLocator? docs)
    {
        var xml = (docs ?? new XmlDocLocator()).Find(path);
        return xml is null
            ? MetadataReference.CreateFromFile(path)
            : MetadataReference.CreateFromFile(path, MetadataReferenceProperties.Assembly, XmlDocumentationProvider.CreateFromFile(xml));
    }

    /// <summary>
    /// Acha o XML de documentação de um assembly: ao lado da DLL (SDK, Scripting, pacotes) ou, para o shared framework
    /// (<c>dotnet/shared/&lt;fw&gt;/&lt;versão&gt;</c>), no pacote de referência (<c>dotnet/packs/&lt;fw&gt;.Ref</c>).
    /// </summary>
    private sealed class XmlDocLocator
    {
        private readonly Dictionary<string, string?> _refDirs = new(StringComparer.OrdinalIgnoreCase);

        public string? Find(string assemblyPath)
        {
            try
            {
                var sibling = Path.ChangeExtension(assemblyPath, ".xml");
                if (File.Exists(sibling))
                {
                    return sibling;
                }

                var dir = Path.GetDirectoryName(assemblyPath);
                if (string.IsNullOrEmpty(dir))
                {
                    return null;
                }

                var refDir = GetRefDirectory(dir);
                if (refDir is null)
                {
                    return null;
                }

                var name = Path.GetFileNameWithoutExtension(assemblyPath);

                // Os tipos do núcleo moram no System.Private.CoreLib, mas a documentação vem no System.Runtime.xml.
                var candidates = string.Equals(name, "System.Private.CoreLib", StringComparison.OrdinalIgnoreCase)
                    ? new[] { "System.Runtime" }
                    : new[] { name };
                foreach (var candidate in candidates)
                {
                    var xml = Path.Combine(refDir, candidate + ".xml");
                    if (File.Exists(xml))
                    {
                        return xml;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // Sem documentação: o hover só mostra a assinatura.
            }

            return null;
        }

        private string? GetRefDirectory(string frameworkVersionDir)
        {
            if (_refDirs.TryGetValue(frameworkVersionDir, out var cached))
            {
                return cached;
            }

            string? result = null;
            var versionText = Path.GetFileName(frameworkVersionDir);
            var frameworkDir = Path.GetDirectoryName(frameworkVersionDir);
            var sharedDir = frameworkDir is null ? null : Path.GetDirectoryName(frameworkDir);
            var dotnetRoot = sharedDir is null ? null : Path.GetDirectoryName(sharedDir);
            if (frameworkDir is not null && sharedDir is not null && dotnetRoot is not null &&
                string.Equals(Path.GetFileName(sharedDir), "shared", StringComparison.OrdinalIgnoreCase) &&
                TryParseVersion(versionText, out var version))
            {
                var packDir = Path.Combine(dotnetRoot, "packs", Path.GetFileName(frameworkDir) + ".Ref");
                if (Directory.Exists(packDir))
                {
                    // Mesma versão, senão a maior com o mesmo major.minor.
                    var best = Directory.EnumerateDirectories(packDir)
                        .Select(d => (Dir: d, Ok: TryParseVersion(Path.GetFileName(d), out var v), Version: v))
                        .Where(x => x.Ok && x.Version.Major == version.Major && x.Version.Minor == version.Minor)
                        .OrderByDescending(x => x.Version == version)
                        .ThenByDescending(x => x.Version)
                        .Select(x => x.Dir)
                        .FirstOrDefault();
                    if (best is not null)
                    {
                        var tfm = string.Create(CultureInfo.InvariantCulture, $"net{version.Major}.{version.Minor}");
                        var refDir = Path.Combine(best, "ref", tfm);
                        if (Directory.Exists(refDir))
                        {
                            result = refDir;
                        }
                    }
                }
            }

            _refDirs[frameworkVersionDir] = result;
            return result;
        }

        private static bool TryParseVersion(string text, out Version version)
        {
            // "10.0.1" ou "10.0.0-preview.7..." → só a parte numérica.
            var dash = text.IndexOf('-', StringComparison.Ordinal);
            var numeric = dash >= 0 ? text[..dash] : text;
            if (Version.TryParse(numeric, out var parsed))
            {
                version = parsed;
                return true;
            }

            version = new Version(0, 0);
            return false;
        }
    }
}
