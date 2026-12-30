using System.Security.Cryptography;
using System.Text;

namespace ModBridge.Runtime.Updates;

/// <summary>
/// O que veio num pacote (<c>PACOTE.txt</c>, feito por <c>tools/pacote.ps1</c>): a versão e a soma SHA-256 de cada arquivo. Só o que está aqui
/// é trocado numa atualização; o resto da pasta é da pessoa. No pacote de um conector, o cabeçalho traz o jogo, e há subpastas.
/// </summary>
public sealed record PackageList(ReleaseVersion Version, IReadOnlyDictionary<string, string> Files)
{
    /// <summary>O nome da lista, dentro do pacote e na pasta do programa.</summary>
    public const string FileName = "PACOTE.txt";

    /// <summary>O programa, dentro do pacote.</summary>
    public const string Program = "ModBridge.exe";

    /// <summary>Lê a lista de uma pasta; nulo se não há ou não se entende.</summary>
    /// <param name="connector">O jogo, no pacote de um conector; nulo = o do programa.</param>
    public static PackageList? Read(string directory, string? connector = null)
    {
        var file = Path.Combine(directory, FileName);
        try
        {
            return File.Exists(file) ? Parse(File.ReadAllLines(file), connector) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static PackageList? Parse(IReadOnlyList<string> lines, string? connector = null)
    {
        var header = Header(connector);
        if (lines.Count < 2 || !lines[0].StartsWith(header, StringComparison.Ordinal) || ReleaseVersion.TryParse(lines[0][header.Length..]) is not { } version)
        {
            return null;
        }

        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1).Where(l => l.Trim().Length > 0))
        {
            if (line.Length < 67 || !IsHash(line[..64]) || line[64..66] != "  " || !(connector is null ? IsSafeName(line[66..]) : IsSafePath(line[66..])) || !files.TryAdd(line[66..], line[..64].ToLowerInvariant()))
            {
                return null;
            }
        }

        return files.ContainsKey(connector is null ? Program : ModBridge.Installers.ConnectorReader.FileName) ? new PackageList(version, files) : null;
    }

    /// <summary>Grava a lista numa pasta, de uma vez.</summary>
    public void Write(string directory)
    {
        var text = new StringBuilder(Header(null)).Append(Version).Append('\n');
        foreach (var (name, hash) in Files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            text.Append(hash).Append("  ").Append(name).Append('\n');
        }

        SafeFile.Write(Path.Combine(directory, FileName), text.ToString());
    }

    /// <summary>O primeiro arquivo que falta ou está diferente nesta pasta, ou nulo.</summary>
    public string? FirstWrong(string directory) => Files.FirstOrDefault(f => HashOf(Path.Combine(directory, f.Key)) != f.Value).Key;

    /// <summary>A soma SHA-256 de um arquivo; nulo se ele não existe.</summary>
    public static string? HashOf(string file)
    {
        if (!File.Exists(file))
        {
            return null;
        }

        // O programa aberto só deixa ler quem também deixa apagar.
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>A soma SHA-256 de algo na memória.</summary>
    internal static string HashOf(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string Header(string? connector) => $"# {connector ?? "ModBridge"} ";

    internal static bool IsHash(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigit);

    /// <summary>Um arquivo solto na pasta do programa: sem subpasta, então sem como sair dela nem chegar à pasta de dados.</summary>
    internal static bool IsSafeName(string name) =>
        name.Length is > 0 and < 128
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ' ' or '(' or ')')
        && !name.StartsWith('.') && !name.EndsWith('.') && name.Trim() == name
        && !name.Equals(FileName, StringComparison.OrdinalIgnoreCase)
        && !Reserved.Contains(name.Split('.')[0]);

    /// <summary>O mesmo, com subpastas separadas por <c>/</c>.</summary>
    internal static bool IsSafePath(string path) => path.Length < 200 && path.Split('/') is { Length: < 9 } parts && parts.All(IsSafeName);

    private static readonly HashSet<string> Reserved = new(
        ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(0, 10).SelectMany(i => new[] { "COM" + i, "LPT" + i })], StringComparer.OrdinalIgnoreCase);
}

/// <summary>Gravação que aguenta falta de energia: vai para um arquivo ao lado, chega ao disco e só então toma o lugar.</summary>
internal static class SafeFile
{
    public static void Write(string file, string text)
    {
        var temp = file + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            stream.Write(Encoding.UTF8.GetBytes(text));
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, file, overwrite: true);
    }

    public static void Copy(string from, string to)
    {
        var temp = to + ".tmp";
        using (var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var target = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            source.CopyTo(target, 1 << 20);
            target.Flush(flushToDisk: true);
        }

        File.Move(temp, to, overwrite: true);
    }
}
