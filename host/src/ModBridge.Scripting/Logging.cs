using System.Globalization;

namespace ModBridge.Scripting;

/// <summary>Nível de log.</summary>
public enum ScriptLogLevel
{
    /// <summary>Detalhes de depuração.</summary>
    Debug = 0,

    /// <summary>Informação.</summary>
    Info = 1,

    /// <summary>Aviso (algo não saiu como esperado, mas o script segue).</summary>
    Warning = 2,

    /// <summary>Erro.</summary>
    Error = 3,
}

/// <summary>Log simples usado pelo host, pelo compilador e pelos scripts (<c>ctx.Log</c>).</summary>
public interface IScriptLog
{
    /// <summary>Escreve uma linha.</summary>
    void Write(ScriptLogLevel level, string message);

    /// <summary>Log filho com outra categoria (ex.: nome do script).</summary>
    IScriptLog ForCategory(string category);

    /// <summary>Depuração.</summary>
    void Debug(string message) => Write(ScriptLogLevel.Debug, message);

    /// <summary>Informação.</summary>
    void Info(string message) => Write(ScriptLogLevel.Info, message);

    /// <summary>Aviso.</summary>
    void Warn(string message) => Write(ScriptLogLevel.Warning, message);

    /// <summary>Erro.</summary>
    void Error(string message) => Write(ScriptLogLevel.Error, message);

    /// <summary>Erro com exceção (mensagem + pilha).</summary>
    void Error(string message, Exception exception) =>
        Write(ScriptLogLevel.Error, $"{message}{Environment.NewLine}{exception}");
}

/// <summary>Log no console (thread-safe, com cores quando escreve no console de verdade).</summary>
public sealed class ConsoleLog : IScriptLog
{
    private static readonly object s_consoleLock = new();
    private readonly string _category;
    private readonly TextWriter? _writer;

    /// <summary>Cria o log.</summary>
    /// <param name="category">Categoria mostrada entre colchetes.</param>
    /// <param name="minimumLevel">Nível mínimo escrito.</param>
    /// <param name="writer">Destino (nulo = <see cref="Console.Out"/> com cores).</param>
    public ConsoleLog(string category = "host", ScriptLogLevel minimumLevel = ScriptLogLevel.Info, TextWriter? writer = null)
    {
        _category = category;
        MinimumLevel = minimumLevel;
        _writer = writer;
    }

    /// <summary>Nível mínimo escrito.</summary>
    public ScriptLogLevel MinimumLevel { get; set; }

    /// <inheritdoc />
    public void Write(ScriptLogLevel level, string message)
    {
        if (level < MinimumLevel)
        {
            return;
        }

        var tag = level switch
        {
            ScriptLogLevel.Debug => "dbg",
            ScriptLogLevel.Info => "inf",
            ScriptLogLevel.Warning => "AVS",
            _ => "ERR",
        };
        var line = string.Create(
            CultureInfo.InvariantCulture,
            $"{DateTime.Now:HH:mm:ss.fff} {tag} [{_category}] {message}");

        lock (s_consoleLock)
        {
            if (_writer is not null)
            {
                _writer.WriteLine(line);
                return;
            }

            var color = level switch
            {
                ScriptLogLevel.Debug => ConsoleColor.DarkGray,
                ScriptLogLevel.Warning => ConsoleColor.Yellow,
                ScriptLogLevel.Error => ConsoleColor.Red,
                _ => (ConsoleColor?)null,
            };
            if (color is { } c && !Console.IsOutputRedirected)
            {
                var previous = Console.ForegroundColor;
                Console.ForegroundColor = c;
                Console.Out.WriteLine(line);
                Console.ForegroundColor = previous;
            }
            else
            {
                Console.Out.WriteLine(line);
            }
        }
    }

    /// <inheritdoc />
    public IScriptLog ForCategory(string category) => new ConsoleLog(category, MinimumLevel, _writer);

    /// <summary>Depuração.</summary>
    public void Debug(string message) => Write(ScriptLogLevel.Debug, message);

    /// <summary>Informação.</summary>
    public void Info(string message) => Write(ScriptLogLevel.Info, message);

    /// <summary>Aviso.</summary>
    public void Warn(string message) => Write(ScriptLogLevel.Warning, message);

    /// <summary>Erro.</summary>
    public void Error(string message) => Write(ScriptLogLevel.Error, message);

    /// <summary>Erro com exceção (mensagem + pilha).</summary>
    public void Error(string message, Exception exception) =>
        Write(ScriptLogLevel.Error, $"{message}{Environment.NewLine}{exception}");
}
