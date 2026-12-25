using System.Security.Cryptography;
using System.Text;

namespace ModBridge.Memory;

/// <summary>Nomes de personagem e de mundo: limpeza, chaves sem diferenciar maiúsculas e nomes de arquivo seguros.</summary>
internal static class MemoryNames
{
    /// <summary>Tamanho máximo de um nome de personagem ou de mundo.</summary>
    public const int MaxLength = 200;

    // Nomes de arquivo que o Windows reserva (com ou sem extensão).
    private static readonly HashSet<string> s_reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    private const int MaxFileNameLength = 60;

    /// <summary>Nome de personagem limpo (sem espaços nas pontas).</summary>
    /// <exception cref="ArgumentException">Vazio ou longo demais.</exception>
    public static string CleanName(string? value, string paramName)
    {
        var clean = value?.Trim() ?? string.Empty;
        if (clean.Length == 0)
        {
            throw new ArgumentException("O nome do personagem da memória está vazio.", paramName);
        }

        if (clean.Length > MaxLength)
        {
            throw new ArgumentException($"O nome do personagem da memória passa de {MaxLength} caracteres.", paramName);
        }

        return clean;
    }

    /// <summary>Mundo limpo; qualquer variação de maiúsculas de <see cref="MemoryStore.GlobalWorld"/> vira ela.</summary>
    /// <exception cref="ArgumentException">Vazio ou longo demais.</exception>
    public static string CleanWorld(string? value, string paramName)
    {
        var clean = value?.Trim() ?? string.Empty;
        if (clean.Length == 0)
        {
            throw new ArgumentException("O mundo da memória está vazio.", paramName);
        }

        if (clean.Length > MaxLength)
        {
            throw new ArgumentException($"O mundo da memória passa de {MaxLength} caracteres.", paramName);
        }

        return IsGlobal(clean) ? MemoryStore.GlobalWorld : clean;
    }

    /// <summary>É o mundo global?</summary>
    public static bool IsGlobal(string world) =>
        string.Equals(world.Trim(), MemoryStore.GlobalWorld, StringComparison.OrdinalIgnoreCase);

    /// <summary>Parte de chave sem diferenciar maiúsculas (minúsculas invariantes, sem espaços nas pontas).</summary>
    public static string KeyPart(string value) => value.Trim().ToLowerInvariant();

    /// <summary>Chave (mundo, nome) do cache e do SQLite.</summary>
    public static string Key(string world, string name) => KeyPart(world) + "\n" + KeyPart(name);

    /// <summary>
    /// Nome de arquivo/pasta seguro em qualquer sistema: minúsculas; letras (com acento), dígitos, espaço, <c>-</c>,
    /// <c>_</c> e <c>.</c> ficam; o resto vira <c>_</c>. Se algo foi trocado, cortado ou o nome é reservado do Windows,
    /// ganha um sufixo com o hash do nome original (dois nomes diferentes nunca caem no mesmo arquivo).
    /// </summary>
    public static string SafeFileName(string value)
    {
        var lower = KeyPart(value);
        var sb = new StringBuilder(lower.Length);
        var changed = false;
        foreach (var ch in lower)
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_' or ' ' or '.')
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append('_');
                changed = true;
            }
        }

        var result = sb.ToString().Trim(' ', '.');
        if (result.Length != sb.Length)
        {
            changed = true;
        }

        if (result.Length > MaxFileNameLength)
        {
            result = result[..MaxFileNameLength].TrimEnd(' ', '.');
            changed = true;
        }

        if (result.Length == 0)
        {
            result = "_";
            changed = true;
        }

        var stem = result.Split('.')[0];
        if (s_reserved.Contains(stem))
        {
            changed = true;
        }

        return changed ? $"{result}-{ShortHash(lower)}" : result;
    }

    private static string ShortHash(string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash, 0, 4).ToLowerInvariant();
    }
}
