namespace ModBridge.Runtime;

/// <summary>
/// Onde achar os executáveis: opção explícita → <c>MODBRIDGE_BRIDGE_EXE</c> → <c>&lt;base&gt;/bridge/</c> →
/// (desenvolvimento) <c>&lt;repo&gt;/bridge/target/{release,debug}/</c>.
/// </summary>
public static class BridgeLocator
{
    /// <summary>Variável de ambiente com o caminho do <c>modbridge-bridge.exe</c> (CONTRACTS §3).</summary>
    public const string BridgeExeEnvironmentVariable = "MODBRIDGE_BRIDGE_EXE";

    /// <summary>Nome do executável do bridge (sidecar).</summary>
    public static string BridgeExeName => OperatingSystem.IsWindows() ? "modbridge-bridge.exe" : "modbridge-bridge";

    /// <summary>Nome do executável da CLI (<c>modbridge setup gamepad</c>, <c>modbridge status</c>).</summary>
    public static string CliExeName => OperatingSystem.IsWindows() ? "modbridge.exe" : "modbridge";

    /// <summary>Acha o <c>modbridge-bridge.exe</c>; nulo se não achar.</summary>
    /// <param name="explicitPath">Caminho explícito (se informado e inexistente, devolve nulo).</param>
    public static string? FindBridgeExe(string? explicitPath = null) =>
        Find(
            BridgeExeName,
            explicitPath,
            Environment.GetEnvironmentVariable(BridgeExeEnvironmentVariable),
            AppContext.BaseDirectory);

    /// <summary>
    /// Acha o <c>modbridge.exe</c> (CLI); nulo se não achar. Com <c>MODBRIDGE_BRIDGE_EXE</c>, procura a CLI na
    /// mesma pasta do bridge.
    /// </summary>
    /// <param name="explicitPath">Caminho explícito (se informado e inexistente, devolve nulo).</param>
    public static string? FindCliExe(string? explicitPath = null)
    {
        var env = Environment.GetEnvironmentVariable(BridgeExeEnvironmentVariable);
        string? sibling = null;
        if (!string.IsNullOrWhiteSpace(env))
        {
            var dir = Path.GetDirectoryName(env.Trim().Trim('"'));
            if (!string.IsNullOrEmpty(dir))
            {
                sibling = Path.Combine(dir, CliExeName);
            }
        }

        return Find(CliExeName, explicitPath, sibling, AppContext.BaseDirectory);
    }

    /// <summary>
    /// Busca na ordem do contrato. <paramref name="environmentPath"/> inexistente é ignorado (segue a busca);
    /// <paramref name="explicitPath"/> inexistente encerra a busca com nulo.
    /// </summary>
    internal static string? Find(string exeName, string? explicitPath, string? environmentPath, string baseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var p = Normalize(explicitPath);
            return p is not null && File.Exists(p) ? p : null;
        }

        if (!string.IsNullOrWhiteSpace(environmentPath))
        {
            var p = Normalize(environmentPath);
            if (p is not null && File.Exists(p))
            {
                return p;
            }
        }

        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            var bundled = Path.Combine(baseDirectory, "bridge", exeName);
            if (File.Exists(bundled))
            {
                return Path.GetFullPath(bundled);
            }

            var repo = FindRepositoryRoot(baseDirectory);
            if (repo is not null)
            {
                foreach (var profile in new[] { "release", "debug" })
                {
                    var candidate = Path.Combine(repo, "bridge", "target", profile, exeName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Sobe a partir de <paramref name="start"/> até a raiz do repositório (pastas <c>bridge/</c> e <c>proto/</c>).</summary>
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
            if (Directory.Exists(Path.Combine(dir.FullName, "bridge"))
                && Directory.Exists(Path.Combine(dir.FullName, "proto")))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    private static string? Normalize(string path)
    {
        try
        {
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            return null;
        }
    }
}
