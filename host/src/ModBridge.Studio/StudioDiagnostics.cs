using System.Globalization;
using System.IO;
using ModBridge.Runtime;

namespace ModBridge.Studio;

/// <summary>Log interno do Studio (falhas inesperadas) em <c>%LOCALAPPDATA%\ModBridge\studio.log</c>.</summary>
internal static class StudioDiagnostics
{
    private const long MaxLogBytes = 1024 * 1024;
    private static readonly object s_lock = new();

    public static string LogPath => ModBridgeHome.PathOf("studio.log");

    public static void Write(string context, Exception? exception = null) => Note(context, exception?.ToString() ?? "");

    public static void Note(string context, string text)
    {
        try
        {
            var line = string.Create(
                CultureInfo.InvariantCulture,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{context}] {text}{Environment.NewLine}");
            lock (s_lock)
            {
                var path = LogPath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxLogBytes)
                {
                    File.Move(path, path + ".1", overwrite: true);
                }

                File.AppendAllText(path, line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sem onde registrar: ignora.
        }
    }
}
