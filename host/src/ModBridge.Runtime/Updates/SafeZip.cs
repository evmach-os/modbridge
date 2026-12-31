using System.IO.Compression;

namespace ModBridge.Runtime.Updates;

/// <summary>Abre um pacote baixado. Nenhum caminho do .zip vira caminho no disco sem passar por quem diz que nomes valem.</summary>
internal static class SafeZip
{
    /// <summary>Extrai em <paramref name="folder"/>, que não pode existir ainda, e devolve quantos arquivos havia.</summary>
    /// <param name="root">A pasta de dentro do pacote que tem tudo, com a barra no fim; vazia = a raiz.</param>
    /// <param name="accepts">O nome, sem a raiz e com <c>/</c>, vale?</param>
    /// <param name="maxFiles">Quantos arquivos, no máximo.</param>
    /// <param name="maxBytes">Quanto, já extraído, no máximo.</param>
    /// <param name="needSpace">Lança se não couber no disco.</param>
    public static int Extract(string zip, string folder, string root, Func<string, bool> accepts, int maxFiles, long maxBytes, Action<long> needSpace, CancellationToken ct)
    {
        using var archive = ZipFile.OpenRead(zip);
        var files = archive.Entries.Select(e => (Entry: e, Path: e.FullName.Replace('\\', '/'))).Where(f => !f.Path.EndsWith('/')).ToList();
        if (files.Count == 0 || files.Count > maxFiles
            || files.Any(f => !f.Path.StartsWith(root, StringComparison.Ordinal) || !accepts(f.Path[root.Length..]))
            || files.DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Count() != files.Count)
        {
            throw new UpdateException("O pacote tem arquivos onde não devia e foi descartado.");
        }

        var length = files.Sum(f => f.Entry.Length);
        if (length < 0 || length > maxBytes)
        {
            throw TooBig();
        }

        needSpace(length);
        Directory.CreateDirectory(folder);
        var buffer = new byte[1 << 20];
        foreach (var (entry, path) in files)
        {
            var file = Path.Combine(folder, path[root.Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var source = entry.Open();
            using var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
            var left = entry.Length; // o que o pacote disse: um que cresce além disso é uma armadilha
            for (int read; (read = source.Read(buffer)) > 0;)
            {
                ct.ThrowIfCancellationRequested();
                left -= read;
                if (left < 0)
                {
                    throw TooBig();
                }

                target.Write(buffer, 0, read);
            }

            target.Flush(flushToDisk: true);
        }

        return files.Count;
    }

    private static UpdateException TooBig() => new("O pacote é grande demais e foi descartado.");
}
