namespace ModBridge.Installers;

/// <summary>
/// Onde está o ModBridge, para um jogo que recebeu um convite com ele fechado poder abri-lo. Tem de acompanhar o
/// <c>mb-steam/src/program.rs</c>.
/// </summary>
public static class ProgramFile
{
    /// <summary>O arquivo, na pasta de dados, em UTF-8, com o caminho inteiro do programa.</summary>
    public const string FileName = "modbridge-programa.txt";

    /// <summary>Grava, se mudou.</summary>
    /// <param name="home">A pasta de dados.</param>
    /// <param name="program">O executável.</param>
    public static void Tell(string home, string program)
    {
        var file = Path.Combine(home, FileName);
        if (File.Exists(file) && File.ReadAllText(file).Trim() == program)
        {
            return;
        }

        Directory.CreateDirectory(home);
        var temp = file + DllManifest.TempSuffix;
        File.WriteAllText(temp, program);
        File.Move(temp, file, overwrite: true);
    }
}
