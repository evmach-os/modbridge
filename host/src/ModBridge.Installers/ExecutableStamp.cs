using System.Buffers.Binary;

namespace ModBridge.Installers;

/// <summary>Distingue as versões de um jogo cujo executável diz sempre a mesma.</summary>
internal static class ExecutableStamp
{
    /// <summary>Data da compilação e tamanho na memória, em hexadecimal, ou nulo se não for um executável.</summary>
    internal static string? Read(string exe)
    {
        try
        {
            using var file = File.OpenRead(exe);
            Span<byte> head = stackalloc byte[64];
            file.ReadExactly(head);
            file.Position = BinaryPrimitives.ReadUInt32LittleEndian(head[60..]);
            Span<byte> pe = stackalloc byte[84];
            file.ReadExactly(pe);
            return head[..2].SequenceEqual("MZ"u8) && pe[..4].SequenceEqual("PE\0\0"u8)
                ? $"{BinaryPrimitives.ReadUInt32LittleEndian(pe[8..]):X8}-{BinaryPrimitives.ReadUInt32LittleEndian(pe[80..]):X}"
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
