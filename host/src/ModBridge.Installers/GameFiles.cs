using System.Diagnostics;
using System.Security.Cryptography;

namespace ModBridge.Installers;

/// <summary>O que todo instalador precisa ler de um arquivo: caminho, versão e soma.</summary>
internal static class GameFiles
{
    private static readonly Dictionary<string, (long Length, DateTime Time, string Hash)> s_hashCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A versão gravada num executável ou numa DLL, ou nulo.</summary>
    internal static string? Version(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (info.FileMajorPart != 0 || info.FileMinorPart != 0 || info.FileBuildPart != 0 || info.FilePrivatePart != 0)
            {
                return string.Join('.', info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
            }

            return info.FileVersion;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Caminho absoluto (aceita <c>/</c>, aspas e variáveis de ambiente); nulo se inválido.</summary>
    internal static string? Normalize(string path)
    {
        try
        {
            var trimmed = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            return trimmed.Length == 0 ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    /// <summary>SHA-256 do arquivo (minúsculas), com cache por tamanho e data (o status é consultado a cada poucos segundos).</summary>
    public static string Sha256(string path)
    {
        var info = new FileInfo(path);
        var key = info.FullName;
        lock (s_hashCache)
        {
            if (s_hashCache.TryGetValue(key, out var cached) && cached.Length == info.Length && cached.Time == info.LastWriteTimeUtc)
            {
                return cached.Hash;
            }
        }

        string hash;
        using (var stream = File.OpenRead(path))
        {
            hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        }

        lock (s_hashCache)
        {
            s_hashCache[key] = (info.Length, info.LastWriteTimeUtc, hash);
        }

        return hash;
    }
}
