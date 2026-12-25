using Microsoft.Win32;

namespace ModBridge.Runtime;

/// <summary>
/// Iniciar com o Windows: valor em <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c> (só o usuário atual,
/// sem elevação). Fora do Windows, <see cref="IsEnabled"/> devolve falso e <see cref="Enable"/> lança
/// <see cref="PlatformNotSupportedException"/>.
/// </summary>
public static class AutoStart
{
    /// <summary>Chave do registro (sob HKCU).</summary>
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Há um valor para <paramref name="appName"/>?</summary>
    public static bool IsEnabled(string appName = "ModBridge") => !string.IsNullOrWhiteSpace(GetCommand(appName));

    /// <summary>Comando registrado para <paramref name="appName"/> (nulo se não houver).</summary>
    public static string? GetCommand(string appName = "ModBridge")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appName);
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(appName) as string;
    }

    /// <summary>Registra <c>"exePath" arguments</c> para iniciar com o Windows (substitui o valor anterior).</summary>
    public static void Enable(string exePath, string arguments = "--tray", string appName = "ModBridge")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(appName);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Iniciar com o sistema só é suportado no Windows.");
        }

        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
                        ?? throw new InvalidOperationException($"Não foi possível abrir HKCU\\{RunKeyPath}.");
        key.SetValue(appName, BuildCommand(exePath, arguments), RegistryValueKind.String);
    }

    /// <summary>Remove o valor (não faz nada se não existir ou fora do Windows).</summary>
    public static void Disable(string appName = "ModBridge")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appName);
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        key?.DeleteValue(appName, throwOnMissingValue: false);
    }

    /// <summary>Monta o comando: caminho entre aspas e, se houver, os argumentos.</summary>
    internal static string BuildCommand(string exePath, string? arguments)
    {
        var path = exePath.Trim().Trim('"');
        return string.IsNullOrWhiteSpace(arguments) ? $"\"{path}\"" : $"\"{path}\" {arguments.Trim()}";
    }
}
