using Microsoft.Win32;

namespace ModBridge.Runtime;

/// <summary>
/// Os endereços <c>modbridge://</c> abrem este programa: <c>HKCU\Software\Classes\modbridge</c>, só para o usuário atual, sem elevação.
/// O que chega por eles vem de qualquer site: quem recebe confere.
/// </summary>
public static class LinkProtocol
{
    /// <summary>O esquema dos convites.</summary>
    public const string Scheme = "modbridge";

    private const string Classes = @"Software\Classes\";

    /// <summary>O programa registrado; nulo = nenhum.</summary>
    public static string? Program(string scheme = Scheme)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var key = Registry.CurrentUser.OpenSubKey($@"{Classes}{scheme}\shell\open\command", writable: false);
        return key?.GetValue(null) is string command && command.StartsWith('"') && command.IndexOf('"', 1) is > 1 and var end ? command[1..end] : null;
    }

    /// <summary>Aponta para este programa, se ainda não aponta: a pasta de uma cópia portátil pode ter mudado.</summary>
    public static void Register(string program, string scheme = Scheme)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(program);
        if (!OperatingSystem.IsWindows() || string.Equals(Program(scheme), program, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        using var key = Registry.CurrentUser.CreateSubKey(Classes + scheme, writable: true);
        key.SetValue(null, "URL:Convite do ModBridge");
        key.SetValue("URL Protocol", "");
        using var icon = key.CreateSubKey("DefaultIcon");
        icon.SetValue(null, $"\"{program}\",0");
        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue(null, $"\"{program}\" \"%1\"");
    }

    /// <summary>Remove tudo o que <see cref="Register"/> escreveu.</summary>
    public static void Unregister(string scheme = Scheme)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme); // vazio apagaria as classes todas do usuário
        if (OperatingSystem.IsWindows())
        {
            Registry.CurrentUser.DeleteSubKeyTree(Classes + scheme, throwOnMissingSubKey: false);
        }
    }
}
