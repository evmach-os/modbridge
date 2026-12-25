namespace ModBridge.Runtime;

/// <summary>Onde está o <c>EvMachMotorLLM.exe</c>: o caminho configurado ou, sem ele, ao lado do ModBridge (pacote completo).</summary>
public static class MotorLocator
{
    /// <summary>O nome do executável do motor.</summary>
    public const string FileName = "EvMachMotorLLM.exe";

    /// <summary>O motor a abrir, ou nulo se não há nenhum.</summary>
    /// <param name="configured">O caminho das configurações (vazio, ou de um arquivo que já não existe: ignorado).</param>
    /// <param name="processPath">O executável do ModBridge (<see cref="Environment.ProcessPath"/>).</param>
    public static string? Find(string? configured, string? processPath) => Existing(configured) ?? Beside(processPath);

    /// <summary>O motor na mesma pasta do ModBridge, se existe.</summary>
    /// <param name="processPath">O executável do ModBridge.</param>
    public static string? Beside(string? processPath) =>
        string.IsNullOrWhiteSpace(processPath) || Path.GetDirectoryName(Path.GetFullPath(processPath)) is not { } dir
            ? null
            : Existing(Path.Combine(dir, FileName));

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
