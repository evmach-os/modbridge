namespace ModBridge.Runtime;

/// <summary>Onde está o <c>MotorLLM.exe</c>: o caminho configurado ou, sem ele, ao lado do ModBridge (pacote completo).</summary>
public static class MotorLocator
{
    /// <summary>O nome do executável do motor.</summary>
    public const string FileName = "MotorLLM.exe";

    /// <summary>O nome até a primeira versão aberta do motor: continua aceito.</summary>
    public const string OldFileName = "EvMachMotorLLM.exe";

    /// <summary>Os nomes aceitos, o atual primeiro.</summary>
    public static IReadOnlyList<string> FileNames { get; } = [FileName, OldFileName];

    /// <summary>O motor a abrir, ou nulo se não há nenhum.</summary>
    /// <param name="configured">
    /// O caminho das configurações. Se o arquivo já não existe, vale o motor que estiver na mesma pasta (atualizado, com o nome novo).
    /// </param>
    /// <param name="processPath">O executável do ModBridge (<see cref="Environment.ProcessPath"/>).</param>
    public static string? Find(string? configured, string? processPath) => Existing(configured) ?? Beside(configured) ?? Beside(processPath);

    /// <summary>O motor na mesma pasta de um executável (o do ModBridge), se existe.</summary>
    /// <param name="processPath">O executável.</param>
    public static string? Beside(string? processPath)
    {
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return null;
        }

        try
        {
            return Path.GetDirectoryName(Path.GetFullPath(processPath)) is { } dir
                ? FileNames.Select(name => Existing(Path.Combine(dir, name))).FirstOrDefault(path => path is not null)
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string? Existing(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return File.Exists(path) ? Path.GetFullPath(path) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
