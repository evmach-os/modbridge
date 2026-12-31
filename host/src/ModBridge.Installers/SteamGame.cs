using System.Diagnostics;

namespace ModBridge.Installers;

/// <summary>O que vale para qualquer jogo da Steam: onde está e se está aberto.</summary>
internal static class SteamGame
{
    /// <summary>
    /// A pasta do jogo nas bibliotecas de <paramref name="steam"/>, ou nulo. Primeiro a biblioteca em que a Steam diz que ele está; em
    /// outra pode ter sobrado uma pasta antiga.
    /// </summary>
    public static string? Find(string? steam, string appId, string installDir, Func<string, bool> isGame) =>
        steam is null || !Directory.Exists(steam) ? null
        : SteamLibraries.List(steam)
            .Select(library => Path.Combine(library, "steamapps"))
            .Select(apps => (Apps: apps, Dir: ReadInstallDir(Path.Combine(apps, $"appmanifest_{appId}.acf"))))
            .OrderBy(l => l.Dir is null)
            .Select(l => Path.Combine(l.Apps, "common", l.Dir ?? installDir))
            .FirstOrDefault(isGame);

    /// <summary><c>"installdir"</c> do <c>appmanifest</c>, ou nulo.</summary>
    internal static string? ReadInstallDir(string acf)
    {
        if (!File.Exists(acf))
        {
            return null;
        }

        try
        {
            var root = SteamLibraries.VdfNode.Parse(File.ReadAllText(acf));
            var dir = root.Nodes("AppState").Select(n => n.GetString("installdir")).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
            return dir is null || dir.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? null : dir;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Quando o executável foi aberto a partir de <paramref name="game"/>: nulo = fechado; <see cref="DateTime.MinValue"/> = aberto, hora desconhecida.</summary>
    public static DateTime? StartedAt(string executable, string game)
    {
        DateTime? started = null;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
        {
            using (process)
            {
                try
                {
                    // Outra instalação aberta não segura os arquivos desta.
                    if (process.MainModule?.FileName is not { } file || IsUnder(file, game))
                    {
                        started = process.StartTime;
                    }
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    started ??= DateTime.MinValue; // sem acesso ao processo: na dúvida, está aberto
                }
            }
        }

        return started;
    }

    /// <summary>Pede ao Windows para abrir um programa ou um endereço da Steam.</summary>
    public static InstallResult Open(string target, string message)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
            return new InstallResult(true, message, null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new InstallResult(false, "Não foi possível abrir o jogo: " + ex.Message, null);
        }
    }

    private static bool IsUnder(string file, string directory) =>
        file.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
