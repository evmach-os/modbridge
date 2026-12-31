namespace ModBridge.Installers;

/// <summary>
/// A pasta de dados do ModBridge para quem roda dentro do jogo. O jogo é aberto pela Steam e não herda a escolha da pessoa, então
/// ela é escrita ao lado das DLLs (<see cref="FileName"/>). Tem de acompanhar o <c>mb-loader/src/home.rs</c>.
/// </summary>
internal static class GameHome
{
    /// <summary>O arquivo, em UTF-8, com o caminho inteiro da pasta.</summary>
    public const string FileName = "modbridge-dados.txt";

    private const string Partial = ".copiando";

    /// <summary>A pasta em uso neste processo: a mesma regra do <c>ModBridgeHome</c>, que define a variável ao abrir.</summary>
    public static string Current => Environment.GetEnvironmentVariable("MODBRIDGE_HOME") is { } home && !string.IsNullOrWhiteSpace(home)
        ? Path.GetFullPath(home.Trim())
        : Usual;

    /// <summary>A de quem nunca escolheu outra. Os mods de antes de <see cref="FileName"/> existir só conheciam esta.</summary>
    public static string Usual => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModBridge");

    /// <summary>
    /// Diz ao jogo qual é a pasta. Se antes era outra, o que houver nela em <paramref name="folders"/> é copiado, sem trocar o que já
    /// existe na nova; a antiga fica como está.
    /// </summary>
    /// <param name="bin">A pasta das DLLs.</param>
    /// <param name="home">A pasta de dados.</param>
    /// <param name="unsaid">De onde trazer quando nada foi dito antes; nulo = de lugar nenhum.</param>
    /// <param name="folders">Pastas do jogo dentro da de dados.</param>
    public static void Tell(string bin, string home, string? unsaid, params string[] folders)
    {
        var file = Path.Combine(bin, FileName);
        var before = File.Exists(file) ? File.ReadAllText(file).Trim() : string.Empty;
        Directory.CreateDirectory(home);
        if (string.Equals(before, home, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        before = before.Length == 0 ? unsaid ?? string.Empty : before;
        if (Path.IsPathFullyQualified(before))
        {
            foreach (var folder in folders)
            {
                Bring(Path.Combine(before, folder), Path.Combine(home, folder));
            }
        }

        var temp = file + DllManifest.TempSuffix;
        File.WriteAllText(temp, home);
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>Tira o arquivo. Os dados ficam.</summary>
    public static void Forget(string bin)
    {
        File.Delete(Path.Combine(bin, FileName + DllManifest.TempSuffix));
        File.Delete(Path.Combine(bin, FileName));
    }

    // Inteira ou nada: uma cópia pela metade passaria por completa.
    private static void Bring(string from, string to)
    {
        if (!Directory.Exists(from) || Directory.Exists(to))
        {
            return;
        }

        var temp = to + Partial;
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, recursive: true);
        }

        Directory.CreateDirectory(temp);
        foreach (var source in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(temp, Path.GetRelativePath(from, source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
        }

        Directory.Move(temp, to);
    }
}
