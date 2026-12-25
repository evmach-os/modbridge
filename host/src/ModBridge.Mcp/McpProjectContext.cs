using System.Text.Json;
using ModBridge.Runtime;
using ModBridge.Scripting;

namespace ModBridge.Mcp;

/// <summary>O projeto atendido por um servidor MCP (um servidor = um projeto, o do <c>--project</c>).</summary>
public sealed class McpProjectContext
{
    /// <summary>Cria o contexto.</summary>
    /// <param name="projectDirectory">Pasta do projeto.</param>
    /// <param name="log">Log do servidor (nulo = nenhum).</param>
    public McpProjectContext(string projectDirectory, McpLog? log = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ProjectDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        Log = log ?? McpLog.Null;
    }

    /// <summary>Pasta do projeto (absoluta).</summary>
    public string ProjectDirectory { get; }

    /// <summary>Log do servidor.</summary>
    public McpLog Log { get; }

    /// <summary>
    /// Endereço do bridge do jogo de verdade (<c>pipe://nome</c> ou <c>tcp://host:porta</c>). Nulo = o das configurações
    /// do Studio (<c>controlAddress</c>), senão <c>MODBRIDGE_CONTROL</c>, senão o pipe e a porta padrão.
    /// </summary>
    public string? ControlAddressOverride { get; init; }

    /// <summary>Executável do bridge para o jogo simulado (nulo = <see cref="BridgeLocator.FindBridgeExe"/>).</summary>
    public string? BridgeExecutable { get; init; }

    /// <summary>Lê o estado do Studio (aberto? projeto ativo?). Trocável nos testes.</summary>
    public Func<StudioSnapshot> StudioReader { get; init; } = StudioState.Read;

    /// <summary>Pasta dos arquivos de IA gerados (<c>.modbridge/ai</c>).</summary>
    public string AiFilesDirectory => Path.Combine(ProjectDirectory, ".modbridge", "ai");

    /// <summary>Endereço do bridge a usar (ver <see cref="ControlAddressOverride"/>); nulo = automático do SDK.</summary>
    public string? ResolveControlAddress()
    {
        if (!string.IsNullOrWhiteSpace(ControlAddressOverride))
        {
            return ControlAddressOverride;
        }

        var configured = StudioReader().ControlAddress;
        return string.IsNullOrWhiteSpace(configured) ? null : configured;
    }

    /// <summary>Carrega o projeto, com mensagem clara se a pasta não for um projeto ou o manifesto estiver ruim.</summary>
    /// <exception cref="Rpc.McpToolException">Pasta sem projeto ou manifesto ilegível.</exception>
    public ScriptProject LoadProject()
    {
        if (!Directory.Exists(ProjectDirectory))
        {
            throw new Rpc.McpToolException(
                $"A pasta '{ProjectDirectory}' não existe. Confira o --project na configuração do servidor MCP (.mcp.json, .vscode/mcp.json, .cursor/mcp.json...).");
        }

        if (!ScriptProject.IsProject(ProjectDirectory))
        {
            throw new Rpc.McpToolException(
                $"'{ProjectDirectory}' não é um projeto do ModBridge (falta o {ScriptProject.ManifestFileName}). " +
                "Crie o projeto pelo Studio (Novo projeto) ou aponte o --project para a pasta certa.");
        }

        try
        {
            return ScriptProject.Load(ProjectDirectory);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or JsonException)
        {
            throw new Rpc.McpToolException($"Não foi possível ler o {ScriptProject.ManifestFileName}: {ex.Message}");
        }
    }

    /// <summary>
    /// Caminho relativo ao projeto, com <c>/</c> (ex.: <c>Principal/Main.cs</c>). Fora do projeto: relativo a
    /// <paramref name="otherRoot"/> com o prefixo <paramref name="otherPrefix"/> (ex.: arquivos do nativo), senão o
    /// caminho inteiro.
    /// </summary>
    public string Relative(string? path, string? otherRoot = null, string otherPrefix = "")
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        foreach (var (root, prefix) in new[] { (ProjectDirectory, string.Empty), (otherRoot, otherPrefix) })
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            try
            {
                var relative = Path.GetRelativePath(root, path);
                if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
                {
                    return prefix + relative.Replace('\\', '/');
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        return path.Replace('\\', '/');
    }
}

/// <summary>O que se sabe do Studio sem falar com ele.</summary>
/// <param name="IsOpen">O app (<c>ModBridge.exe</c>) está aberto nesta sessão do Windows.</param>
/// <param name="ActiveProject">Projeto ativo (o que roda sozinho em segundo plano), ou nulo.</param>
/// <param name="AutoRunActiveProject">Rodar o projeto ativo automaticamente quando um jogo conectar.</param>
/// <param name="ControlAddress">Endereço do bridge configurado (vazio/nulo = automático).</param>
public sealed record StudioSnapshot(bool IsOpen, string? ActiveProject, bool AutoRunActiveProject, string? ControlAddress)
{
    /// <summary>O projeto é o projeto ativo do Studio?</summary>
    public bool IsActive(string projectDirectory)
    {
        if (string.IsNullOrWhiteSpace(ActiveProject))
        {
            return false;
        }

        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(ActiveProject)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}

/// <summary>Lê o estado do Studio: o mutex da instância única e o <c>studio.json</c> (só leitura).</summary>
public static class StudioState
{
    /// <summary>Mutex da instância única do app (<c>SingleInstance.TryAcquire("default")</c> no ModBridge.Runtime).</summary>
    public const string MutexName = @"Local\ModBridge.Studio.default";

    /// <summary>Estado atual (nunca lança).</summary>
    public static StudioSnapshot Read()
    {
        var open = IsAppOpen();
        string? active = null;
        var autoRun = true;
        string? address = null;
        try
        {
            var path = ModBridgeHome.PathOf("studio.json");
            if (File.Exists(path))
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in doc.RootElement.EnumerateObject())
                    {
                        if (property.NameEquals("activeProject") || string.Equals(property.Name, "ActiveProject", StringComparison.Ordinal))
                        {
                            active = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                        }
                        else if (string.Equals(property.Name, "autoRunActiveProject", StringComparison.OrdinalIgnoreCase))
                        {
                            autoRun = property.Value.ValueKind != JsonValueKind.False;
                        }
                        else if (string.Equals(property.Name, "controlAddress", StringComparison.OrdinalIgnoreCase))
                        {
                            address = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
        }

        return new StudioSnapshot(open, string.IsNullOrWhiteSpace(active) ? null : active, autoRun, string.IsNullOrWhiteSpace(address) ? null : address);
    }

    /// <summary>O app está aberto (o mutex da instância única existe)?</summary>
    public static bool IsAppOpen()
    {
        try
        {
            if (Mutex.TryOpenExisting(MutexName, out var mutex))
            {
                mutex.Dispose();
                return true;
            }

            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true; // existe, só não deu para abrir
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException or WaitHandleCannotBeOpenedException)
        {
            return false;
        }
    }
}
