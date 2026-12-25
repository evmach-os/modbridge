using System.Globalization;
using System.Text;

namespace ModBridge.Runtime.Diagnostics;

/// <summary>
/// O log do bridge em arquivo (<c>bridge.log</c> na pasta de dados), com rotação de 1 MB (<c>bridge.log.1</c>): a causa de uma
/// queda continua lá depois de o app fechar. Sem disco para escrever, ignora.
/// </summary>
public sealed class BridgeLogFile(string path) : IDisposable
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly TimeSpan s_retry = TimeSpan.FromMinutes(1);

    private readonly object _lock = new();
    private StreamWriter? _writer;
    private DateTime _retryAt;
    private bool _disposed;

    /// <summary>O arquivo padrão.</summary>
    public static string DefaultPath => ModBridgeHome.PathOf("bridge.log");

    /// <summary>Grava uma linha.</summary>
    public void Write(BridgeLogLine line)
    {
        lock (_lock)
        {
            if (_disposed || DateTime.UtcNow < _retryAt)
            {
                return;
            }

            try
            {
                if (_writer is { BaseStream.Length: > MaxBytes })
                {
                    _writer.Dispose();
                    _writer = null;
                    File.Move(path, path + ".1", overwrite: true);
                }

                _writer ??= Open();
                _writer.WriteLine(string.Create(
                    CultureInfo.InvariantCulture, $"{line.Time:yyyy-MM-dd HH:mm:ss.fff} {(line.IsError ? "E" : " ")} {line.Text}"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                _writer = null;
                _retryAt = DateTime.UtcNow + s_retry;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            try
            {
                _writer?.Dispose();
            }
            catch (IOException)
            {
            }

            _writer = null;
        }
    }

    private StreamWriter Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        return new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
    }
}
