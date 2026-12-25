using System.Globalization;

namespace ModBridge.Runtime;

/// <summary>
/// Cópias dos saves mais novos antes de entrar numa sala de co-op. Só copia: nunca apaga, move nem sobrescreve nada, nem na
/// pasta do jogo nem na das cópias.
/// </summary>
public static class SaveCopies
{
    /// <summary>Quantos saves (os mais novos).</summary>
    public const int Count = 3;

    /// <summary>Copia para uma pasta nova dentro de <paramref name="target"/>. Nulo = não há save, ou o mais novo já foi copiado.</summary>
    /// <param name="saves">A pasta de saves do jogo.</param>
    /// <param name="extension">A extensão do save (<c>.ess</c>). Os arquivos de mesmo nome vão junto.</param>
    /// <param name="target">Onde ficam as cópias.</param>
    /// <param name="now">A hora, para o nome da pasta.</param>
    public static string? Copy(string saves, string extension, string target, DateTime now)
    {
        if (!Directory.Exists(saves))
        {
            return null;
        }

        var newest = new DirectoryInfo(saves).EnumerateFiles("*" + extension).OrderByDescending(f => f.LastWriteTimeUtc).Take(Count).ToList();
        if (newest.Count == 0 || AlreadyCopied(target, newest[0]))
        {
            return null;
        }

        var folder = Path.Combine(target, now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture));
        for (var i = 2; Directory.Exists(folder); i++)
        {
            folder = Path.Combine(target, now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) + $" ({i})");
        }

        Directory.CreateDirectory(folder);
        foreach (var file in newest.SelectMany(f => f.Directory!.EnumerateFiles(Path.GetFileNameWithoutExtension(f.Name) + ".*")).DistinctBy(f => f.Name))
        {
            file.CopyTo(Path.Combine(folder, file.Name), overwrite: false);
        }

        return folder;
    }

    private static bool AlreadyCopied(string target, FileInfo save) =>
        Directory.Exists(target) && Directory.EnumerateDirectories(target).Select(d => new FileInfo(Path.Combine(d, save.Name)))
            .Any(c => c.Exists && c.Length == save.Length && c.LastWriteTimeUtc == save.LastWriteTimeUtc);
}
