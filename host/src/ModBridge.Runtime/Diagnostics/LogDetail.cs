namespace ModBridge.Runtime.Diagnostics;

/// <summary>
/// O registro detalhado dos jogos: uma escolha só, para todos, num arquivo da pasta de dados. Quem o lê é o Kit, dentro do jogo, também com
/// ele aberto. Tem de acompanhar o <c>mb-detail/src/lib.rs</c>.
/// </summary>
/// <param name="home">A pasta de dados (nulo = a em uso).</param>
public sealed class LogDetail(string? home = null)
{
    /// <summary>O arquivo, na pasta de dados.</summary>
    public const string FileName = "registro.txt";

    private const string Detailed = "detalhado";

    private string FilePath => Path.Combine(home ?? ModBridgeHome.Directory, FileName);

    /// <summary>Ligado? Sem o arquivo, vale o registro de sempre.</summary>
    public bool On
    {
        get
        {
            try
            {
                return File.Exists(FilePath) && File.ReadAllText(FilePath).Trim() == Detailed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>Liga ou desliga.</summary>
    public void Set(bool on)
    {
        if (!on)
        {
            if (File.Exists(FilePath))
            {
                File.Delete(FilePath);
            }

            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, Detailed);
    }
}
