using System.Security.AccessControl;
using System.Security.Principal;

namespace ModBridge.Runtime;

/// <summary>
/// A pasta de dados do ModBridge — configurações do Studio, <c>bridge.json</c>, prints e clipes, logs e downloads —,
/// a mesma que o bridge usa (<c>MODBRIDGE_HOME</c>).
/// </summary>
/// <remarks>
/// A ordem: <c>MODBRIDGE_HOME</c>; <c>dados</c> ao lado do programa; <see cref="SharedDirectory"/>, se já existe. Sem nenhuma,
/// o Studio pergunta (<c>DataLocationWindow</c>) e chama <see cref="Choose"/>. Quem não pode perguntar (servidor MCP) usa a de
/// antes, <c>%LOCALAPPDATA%\ModBridge</c>.
/// <para>
/// <b>Modo portátil</b>: se existir a pasta <see cref="PortableFolderName"/> ao lado do <c>ModBridge.exe</c>, tudo fica
/// nela (pen drive, outra máquina, sem deixar rastro no perfil do usuário). O app chama
/// <see cref="ApplyPortableMode"/> logo ao abrir; isso define <c>MODBRIDGE_HOME</c> no processo, e o bridge (processo
/// filho) herda. O <c>ModBridge-portatil.cmd</c> também leva a extração do pacote do .NET para <c>dados\.net</c>.
/// </para>
/// </remarks>
public static class ModBridgeHome
{
    /// <summary>Variável de ambiente da pasta de dados (a mesma do bridge).</summary>
    public const string EnvironmentVariable = "MODBRIDGE_HOME";

    /// <summary>Nome da pasta, ao lado do executável, que liga o modo portátil.</summary>
    public const string PortableFolderName = "dados";

    /// <summary>A pasta recomendada: <c>%ProgramData%\Evmach\ModBridge</c>, junto das dos outros programas da empresa.</summary>
    public static string SharedDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Evmach", "ModBridge");

    /// <summary>A pasta de dados: <c>MODBRIDGE_HOME</c>, senão <c>%LOCALAPPDATA%\ModBridge</c>.</summary>
    public static string Directory => Resolve(Environment.GetEnvironmentVariable(EnvironmentVariable));

    /// <summary>O modo portátil está ligado neste processo (dados ao lado do executável)?</summary>
    public static bool IsPortable { get; private set; }

    /// <summary>Um arquivo dentro da pasta de dados.</summary>
    /// <param name="relativePath">Ex.: <c>studio.json</c>.</param>
    public static string PathOf(string relativePath) => Path.Combine(Directory, relativePath);

    /// <summary>Usa a pasta já escolhida antes, se houver. Chame antes de ler configurações.</summary>
    /// <returns>Falso = nenhuma ainda: é preciso perguntar.</returns>
    public static bool ApplyKnownLocation()
    {
        if (ApplyPortableMode() is not null || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariable)))
        {
            return true;
        }

        if (!System.IO.Directory.Exists(SharedDirectory) || !CanWrite(SharedDirectory))
        {
            return false;
        }

        Environment.SetEnvironmentVariable(EnvironmentVariable, SharedDirectory);
        return true;
    }

    /// <summary>
    /// Cria a pasta escolhida e passa a usá-la. A existência dela é o que guarda a escolha. Fora da pasta do programa, só o
    /// usuário atual, os administradores e o sistema entram: o padrão do ProgramData deixaria qualquer usuário ler.
    /// </summary>
    /// <param name="directory"><see cref="SharedDirectory"/> ou a de <see cref="BesideDirectory"/>.</param>
    public static void Choose(string directory)
    {
        var beside = BesideDirectory(Environment.ProcessPath) is { } b && PathsEqual(b, directory);
        if (beside || !OperatingSystem.IsWindows())
        {
            System.IO.Directory.CreateDirectory(directory);
        }
        else
        {
            CreatePrivate(directory);
        }

        if (!CanWrite(directory))
        {
            throw new UnauthorizedAccessException("o Windows não deixa gravar nela.");
        }

        Environment.SetEnvironmentVariable(EnvironmentVariable, directory);
        IsPortable = beside;
    }

    /// <summary>Onde ficaria a pasta ao lado do programa, exista ou não.</summary>
    /// <param name="processPath">Caminho do executável.</param>
    public static string? BesideDirectory(string? processPath) =>
        !string.IsNullOrWhiteSpace(processPath) && Path.GetDirectoryName(Path.GetFullPath(processPath)) is { } dir
            ? Path.Combine(dir, PortableFolderName)
            : null;

    /// <summary>Dá para gravar nesta pasta, que já existe?</summary>
    public static bool CanWrite(string directory)
    {
        try
        {
            using var probe = new FileStream(
                Path.Combine(directory, ".escrita-" + Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// Liga o modo portátil se houver a pasta <see cref="PortableFolderName"/> ao lado do executável e
    /// <c>MODBRIDGE_HOME</c> ainda não estiver definido (o que vier de fora vale mais). Chame antes de ler configurações.
    /// </summary>
    /// <returns>A pasta portátil em uso, ou nulo.</returns>
    public static string? ApplyPortableMode()
    {
        var explicitHome = Environment.GetEnvironmentVariable(EnvironmentVariable);
        var portable = DetectPortableDirectory(Environment.ProcessPath);
        if (!string.IsNullOrWhiteSpace(explicitHome))
        {
            // Definido por fora (ex.: ModBridge-portatil.cmd): portátil se apontar para a pasta ao lado do .exe.
            IsPortable = portable is not null && PathsEqual(explicitHome, portable);
            return IsPortable ? portable : null;
        }

        if (portable is null)
        {
            return null;
        }

        Environment.SetEnvironmentVariable(EnvironmentVariable, portable);
        IsPortable = true;
        return portable;
    }

    /// <summary>A pasta portátil ao lado de <paramref name="processPath"/>, se existir.</summary>
    /// <param name="processPath">Caminho do executável (num single-file, o próprio <c>ModBridge.exe</c>).</param>
    public static string? DetectPortableDirectory(string? processPath)
    {
        var portable = BesideDirectory(processPath);
        return System.IO.Directory.Exists(portable) ? portable : null;
    }

    /// <summary>A pasta de dados para um valor de <c>MODBRIDGE_HOME</c> (nulo/vazio = <c>%LOCALAPPDATA%\ModBridge</c>).</summary>
    public static string Resolve(string? home) =>
        string.IsNullOrWhiteSpace(home)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModBridge")
            : Path.GetFullPath(home.Trim());

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void CreatePrivate(string directory)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
        using var me = WindowsIdentity.GetCurrent();
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var who in new[]
        {
            me.User!,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
        })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                who, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }

        new DirectoryInfo(directory).Create(security);
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(
            Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
}
