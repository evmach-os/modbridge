using System.Globalization;
using System.Text;

namespace ModBridge.Mcp;

/// <summary>
/// Log do servidor MCP: stderr (o cliente MCP costuma guardar) e um arquivo (<c>&lt;dados&gt;/mcp.log</c>). Nunca escreve
/// no stdout, que é só do protocolo. Thread-safe; falhas de escrita são ignoradas.
/// </summary>
public sealed class McpLog : IDisposable
{
    /// <summary>Tamanho a partir do qual o arquivo vira <c>mcp.anterior.log</c> ao abrir.</summary>
    public const long MaxFileBytes = 1024 * 1024;

    private readonly object _lock = new();
    private readonly TextWriter? _stderr;
    private StreamWriter? _file;

    /// <summary>Cria o log.</summary>
    /// <param name="stderr">Destino de erro padrão (nulo = nenhum).</param>
    /// <param name="filePath">Arquivo (nulo = nenhum).</param>
    public McpLog(TextWriter? stderr, string? filePath)
    {
        _stderr = stderr;
        FilePath = filePath;
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            _file = TryOpen(filePath);
        }
    }

    /// <summary>Log que não escreve nada.</summary>
    public static McpLog Null { get; } = new(null, null);

    /// <summary>Arquivo do log (nulo = nenhum).</summary>
    public string? FilePath { get; }

    /// <summary>Informação.</summary>
    public void Info(string message) => Write("inf", message);

    /// <summary>Aviso.</summary>
    public void Warn(string message) => Write("AVS", message);

    /// <summary>Erro.</summary>
    public void Error(string message) => Write("ERR", message);

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_lock)
        {
            try
            {
                _file?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }

            _file = null;
        }
    }

    private void Write(string tag, string message)
    {
        var line = string.Create(
            CultureInfo.InvariantCulture,
            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {tag} [mcp {Environment.ProcessId}] {message}");
        lock (_lock)
        {
            try
            {
                _stderr?.WriteLine(line);
                _stderr?.Flush();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }

            try
            {
                _file?.WriteLine(line);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                _file = null;
            }
        }
    }

    private static StreamWriter? TryOpen(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var info = new FileInfo(full);
            if (info.Exists && info.Length > MaxFileBytes)
            {
                try
                {
                    File.Move(full, Path.Combine(dir ?? string.Empty, Path.GetFileNameWithoutExtension(full) + ".anterior.log"), overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Outro servidor MCP está com ele aberto: segue no mesmo arquivo.
                }
            }

            var stream = new FileStream(full, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            return new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
