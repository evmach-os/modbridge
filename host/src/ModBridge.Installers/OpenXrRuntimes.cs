using System.Text.Json;
using Microsoft.Win32;

namespace ModBridge.Installers;

/// <summary>O programa que atende o VR no Windows (runtime OpenXR ativo).</summary>
/// <param name="Name">Nome para mostrar.</param>
/// <param name="Manifest">Arquivo <c>.json</c> dele.</param>
/// <param name="Exists">O arquivo existe (falso = o programa foi desinstalado).</param>
public sealed record OpenXrRuntimeInfo(string Name, string Manifest, bool Exists)
{
    /// <summary>Dá para perguntar pelo headset sem que nada apareça na tela.</summary>
    public bool Asks => Name == OpenXrRuntimes.VirtualDesktop;
}

/// <summary>Lê o runtime OpenXR ativo, na ordem do loader da Khronos. Não muda nada.</summary>
public static class OpenXrRuntimes
{
    internal const string VirtualDesktop = "Virtual Desktop";

    /// <summary>O runtime ativo agora, ou nulo.</summary>
    public static OpenXrRuntimeInfo? Active() => Describe(ActiveManifest());

    /// <summary>Caminho do <c>.json</c>: <c>XR_RUNTIME_JSON</c>, senão <c>HKLM\SOFTWARE\Khronos\OpenXR\1\ActiveRuntime</c>.</summary>
    public static string? ActiveManifest()
    {
        if (Environment.GetEnvironmentVariable("XR_RUNTIME_JSON") is { Length: > 0 } forced)
        {
            return forced;
        }

        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hive.OpenSubKey(@"SOFTWARE\Khronos\OpenXR\1", writable: false);
            return key?.GetValue("ActiveRuntime") as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>Nome do runtime; nulo sem nenhum ativo.</summary>
    public static OpenXrRuntimeInfo? Describe(string? manifest)
    {
        if (string.IsNullOrWhiteSpace(manifest))
        {
            return null;
        }

        var file = Path.GetFileName(manifest);
        var known = file.ToLowerInvariant() switch
        {
            var f when f.Contains("virtualdesktop", StringComparison.Ordinal) => VirtualDesktop,
            var f when f.Contains("steamxr", StringComparison.Ordinal) => "SteamVR",
            var f when f.Contains("oculus", StringComparison.Ordinal) => "Meta Quest Link",
            var f when f.Contains("mixedreality", StringComparison.Ordinal) => "Windows Mixed Reality",
            _ => null,
        };
        try
        {
            if (!File.Exists(manifest))
            {
                return new OpenXrRuntimeInfo(known ?? file, manifest, false);
            }

            using var json = JsonDocument.Parse(File.ReadAllText(manifest));
            var name = json.RootElement.TryGetProperty("runtime", out var r) && r.TryGetProperty("name", out var n) ? n.GetString() : null;
            return new OpenXrRuntimeInfo(known ?? (string.IsNullOrWhiteSpace(name) ? file : name), manifest, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return new OpenXrRuntimeInfo(known ?? file, manifest, true);
        }
    }
}
