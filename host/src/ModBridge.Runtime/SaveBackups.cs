using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace ModBridge.Runtime;

/// <summary>Uma cópia de segurança dos saves de um jogo.</summary>
/// <param name="Folder">Onde ficou.</param>
/// <param name="Game">O id do jogo.</param>
/// <param name="Source">A pasta de onde veio.</param>
/// <param name="At">Quando.</param>
/// <param name="Files">Os arquivos, relativos às duas pastas.</param>
public sealed record SaveBackup(string Folder, string Game, string Source, DateTimeOffset At, IReadOnlyList<SaveBackupFile> Files);

/// <summary>Um arquivo da cópia.</summary>
/// <param name="Name">Relativo, com <c>/</c>.</param>
/// <param name="Sha256">O conteúdo.</param>
public sealed record SaveBackupFile(string Name, string Sha256);

/// <summary>
/// Cópias inteiras dos saves antes de algo de fora entrar neles (progresso do co-op, CONTRACTS §26.8), e a volta. A cópia é conferida
/// arquivo a arquivo e só aparece quando está completa. Nada é apagado: restaurar guarda antes uma cópia do que havia.
/// </summary>
public static class SaveBackups
{
    private const string Manifest = "modbridge-copia.json";
    private const string Partial = ".parcial";
    private const int Tries = 5;

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Copia os saves para uma pasta nova em <c>root/jogo</c>.</summary>
    /// <param name="game">O id do jogo.</param>
    /// <param name="source">A pasta dos saves.</param>
    /// <param name="files">O padrão dos arquivos (<c>*.sl2</c>), também nas subpastas.</param>
    /// <param name="root">Onde ficam as cópias.</param>
    /// <param name="now">Agora.</param>
    /// <exception cref="IOException">Não há save, ou não deu para copiar todos sem mudarem no meio.</exception>
    public static SaveBackup Create(string game, string source, string files, string root, DateTimeOffset now)
    {
        source = Path.GetFullPath(source);
        var found = Directory.Exists(source)
            ? Directory.EnumerateFiles(source, files, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint }).ToList()
            : [];
        if (found.Count == 0)
        {
            throw new IOException($"Nenhum save em {source}.");
        }

        var name = now.ToLocalTime().ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
        var parent = Path.Combine(root, Clean(game));
        var folder = Path.Combine(parent, name);
        for (var i = 2; Directory.Exists(folder) || Directory.Exists(folder + Partial); i++)
        {
            folder = Path.Combine(parent, $"{name} ({i})");
        }

        var temp = folder + Partial;
        Directory.CreateDirectory(temp);
        try
        {
            var copied = found.Select(file =>
            {
                var relative = Path.GetRelativePath(source, file).Replace(Path.DirectorySeparatorChar, '/');
                var target = Path.Combine(temp, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                return new SaveBackupFile(relative, CopyStill(file, target));
            }).ToList();
            var backup = new SaveBackup(folder, game, source, now, copied);
            File.WriteAllText(Path.Combine(temp, Manifest), JsonSerializer.Serialize(backup, s_json));
            Directory.Move(temp, folder);
            return backup;
        }
        catch
        {
            TryDelete(temp); // só o pedaço que acabamos de criar
            throw;
        }
    }

    /// <summary>As cópias completas de todos os jogos, da mais nova para a mais antiga.</summary>
    public static IReadOnlyList<SaveBackup> List(string root) => !Directory.Exists(root)
        ? []
        : [.. Directory.EnumerateDirectories(root).SelectMany(Directory.EnumerateDirectories).Select(Read).OfType<SaveBackup>().OrderByDescending(b => b.At)];

    /// <summary>
    /// Devolve os saves desta cópia. O jogo precisa estar fechado. O que havia vira outra cópia, que é devolvida (nula = não havia
    /// nada). Saves que não estão na cópia ficam onde estão.
    /// </summary>
    /// <exception cref="IOException">A cópia está estragada, o jogo está com o save aberto ou o disco recusou.</exception>
    public static SaveBackup? Restore(SaveBackup backup, string root, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(backup);
        var pairs = backup.Files.Select(f => (From: Inside(backup.Folder, f.Name), To: Inside(backup.Source, f.Name), f.Sha256)).ToList();
        if (pairs.Count == 0 || pairs.Any(p => !File.Exists(p.From) || !Same(Hash(p.From), p.Sha256)))
        {
            throw new IOException("Esta cópia está incompleta ou foi mudada. Nada foi trocado.");
        }

        foreach (var (_, to, _) in pairs.Where(p => File.Exists(p.To)))
        {
            using var free = new FileStream(to, FileMode.Open, FileAccess.ReadWrite, FileShare.None); // aberto pelo jogo = recusa aqui
        }

        SaveBackup? before = null;
        if (Directory.Exists(backup.Source))
        {
            var patterns = backup.Files.Select(f => "*" + Path.GetExtension(f.Name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var pattern = patterns.Count == 1 ? patterns[0] : "*";
            before = Directory.EnumerateFiles(backup.Source, pattern, SearchOption.AllDirectories).Any() ? Create(backup.Game, backup.Source, pattern, root, now) : null;
        }

        const string incoming = ".modbridge-tmp";
        try
        {
            foreach (var (from, to, hash) in pairs)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(from, to + incoming, overwrite: true);
                if (!Same(Hash(to + incoming), hash))
                {
                    throw new IOException($"{Path.GetFileName(to)} não foi copiado inteiro. Nada foi trocado.");
                }
            }

            foreach (var (_, to, _) in pairs)
            {
                File.Move(to + incoming, to, overwrite: true);
            }
        }
        finally
        {
            foreach (var (_, to, _) in pairs)
            {
                File.Delete(to + incoming);
            }
        }

        return before;
    }

    // O jogo pode gravar no meio: vale só quando o arquivo de origem não mudou enquanto era copiado.
    private static string CopyStill(string from, string to)
    {
        for (var i = 1; ; i++)
        {
            string copied;
            using (var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var output = new FileStream(to, FileMode.Create, FileAccess.Write))
            {
                input.CopyTo(output);
            }

            copied = Hash(to);
            if (Same(copied, Hash(from)))
            {
                return copied;
            }

            if (i == Tries)
            {
                throw new IOException($"O jogo não para de gravar {Path.GetFileName(from)}.");
            }

            Thread.Sleep(200);
        }
    }

    private static string Hash(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static SaveBackup? Read(string folder)
    {
        try
        {
            var backup = JsonSerializer.Deserialize<SaveBackup>(File.ReadAllText(Path.Combine(folder, Manifest)), s_json);
            return backup is { Source.Length: > 0, Files.Count: > 0 } && Path.IsPathFullyQualified(backup.Source) ? backup with { Folder = folder } : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null; // parcial, ou não é nossa
        }
    }

    // O manifesto pode ter sido mexido: nenhum nome sai da pasta.
    private static string Inside(string folder, string name)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, name));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : throw new IOException("Esta cópia aponta para fora da pasta dos saves.");
    }

    private static string Clean(string game)
    {
        var clean = new string((game ?? "").Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray());
        return clean.Length > 0 ? clean : throw new ArgumentException("jogo sem nome", nameof(game));
    }

    private static void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // fica como parcial, que a lista ignora
        }
    }
}
