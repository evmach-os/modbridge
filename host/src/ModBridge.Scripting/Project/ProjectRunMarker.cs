using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ModBridge.Scripting;

/// <summary>Quem está rodando um projeto (campo <c>dono</c> do marcador <see cref="ProjectRunMarker"/>).</summary>
public static class ProjectRunOwners
{
    /// <summary>Execução pelo Studio (F5).</summary>
    public const string Studio = "studio";

    /// <summary>Projeto ativo rodando sozinho em segundo plano (<c>ProjectAgent</c>).</summary>
    public const string Background = "segundo-plano";

    /// <summary><c>ModBridge.Host</c> (linha de comando) ou quem não informou.</summary>
    public const string Host = "host";

    /// <summary>Servidor MCP (<c>ModBridge.exe mcp</c>), a pedido de uma ferramenta de IA.</summary>
    public const string Mcp = "mcp";

    /// <summary>Texto curto para mensagens (ex.: "no Studio (F5)").</summary>
    public static string Describe(string? owner) => owner switch
    {
        Studio => "no Studio (F5)",
        Background => "em segundo plano (projeto ativo do ModBridge)",
        Host => "no ModBridge.Host (linha de comando)",
        Mcp => "pelo servidor MCP (ferramenta de IA)",
        null or "" => "por outro processo",
        _ => "por " + owner,
    };
}

/// <summary>Uma execução em andamento, lida do marcador (<see cref="ProjectRunMarker.TryRead"/>).</summary>
/// <param name="Owner">Quem roda (<see cref="ProjectRunOwners"/>; <c>desconhecido</c> se o arquivo não pôde ser lido).</param>
/// <param name="ProcessId">Processo que roda (0 = desconhecido).</param>
/// <param name="ProcessName">Nome do processo (vazio = desconhecido).</param>
/// <param name="StartedAt">Quando começou (nulo = desconhecido).</param>
/// <param name="SessionId">Sessão de jogo (nulo = desconhecida).</param>
/// <param name="ProjectDirectory">Pasta do projeto.</param>
public sealed record ProjectRunInfo(
    string Owner,
    int ProcessId,
    string ProcessName,
    DateTimeOffset? StartedAt,
    string? SessionId,
    string ProjectDirectory);

/// <summary>
/// Marcador "este projeto está rodando" para outros processos (o servidor MCP recusa rodar o mesmo projeto de novo e
/// lê o log): enquanto o <see cref="ProjectHost"/> roda, <c>&lt;projeto&gt;/.state/execucao.json</c> fica aberto por ele
/// (sem permitir escrita a ninguém, apagado sozinho ao fechar — também se o processo morrer) e o log do projeto vai
/// também para <c>&lt;projeto&gt;/.state/execucao.log</c> (o da execução anterior fica em <c>execucao.anterior.log</c>).
/// Tudo é "melhor esforço": falhar ao gravar nunca atrapalha a execução.
/// </summary>
public sealed class ProjectRunMarker : IDisposable
{
    /// <summary>Arquivo do marcador, em <c>&lt;projeto&gt;/.state</c>.</summary>
    public const string MarkerFileName = "execucao.json";

    /// <summary>Log da execução atual (ou da última), em <c>&lt;projeto&gt;/.state</c>.</summary>
    public const string LogFileName = "execucao.log";

    /// <summary>Log da execução anterior (ou o começo da atual, depois de passar de <see cref="MaxLogBytes"/>).</summary>
    public const string PreviousLogFileName = "execucao.anterior.log";

    /// <summary>Tamanho a partir do qual o log atual vira o anterior e recomeça.</summary>
    public const long MaxLogBytes = 2 * 1024 * 1024;

    /// <summary>Dono usado quando o arquivo existe mas não deu para ler.</summary>
    public const string UnknownOwner = "desconhecido";

    private static readonly UTF8Encoding s_utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _lock = new();
    private readonly string? _stateDirectory;
    private readonly string? _projectDirectory;
    private FileStream? _marker;
    private StreamWriter? _log;
    private long _logBytes;

    /// <summary>Prepara o marcador (nada é gravado até <see cref="TryStart"/>).</summary>
    /// <param name="projectDirectory">Pasta do projeto.</param>
    /// <param name="owner">Quem roda (<see cref="ProjectRunOwners"/>; nulo/vazio = <see cref="ProjectRunOwners.Host"/>).</param>
    public ProjectRunMarker(string projectDirectory, string? owner = null)
    {
        Owner = string.IsNullOrWhiteSpace(owner) ? ProjectRunOwners.Host : owner.Trim();
        try
        {
            _projectDirectory = Path.GetFullPath(projectDirectory);
            _stateDirectory = StateDirectoryOf(_projectDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            _projectDirectory = null;
            _stateDirectory = null;
        }
    }

    /// <summary>Quem roda.</summary>
    public string Owner { get; }

    /// <summary>O marcador está gravado (e é deste objeto)?</summary>
    public bool IsActive
    {
        get
        {
            lock (_lock)
            {
                return _marker is not null;
            }
        }
    }

    /// <summary><c>&lt;projeto&gt;/.state</c>.</summary>
    public static string StateDirectoryOf(string projectDirectory) =>
        Path.Combine(Path.GetFullPath(projectDirectory), NativeProjects.StateFolderName);

    /// <summary>Caminho do marcador de um projeto.</summary>
    public static string MarkerPathOf(string projectDirectory) => Path.Combine(StateDirectoryOf(projectDirectory), MarkerFileName);

    /// <summary>Caminho do log da execução de um projeto.</summary>
    public static string LogPathOf(string projectDirectory) => Path.Combine(StateDirectoryOf(projectDirectory), LogFileName);

    /// <summary>Caminho do log anterior de um projeto.</summary>
    public static string PreviousLogPathOf(string projectDirectory) =>
        Path.Combine(StateDirectoryOf(projectDirectory), PreviousLogFileName);

    /// <summary>
    /// Grava o marcador e abre o log. Falso se não deu (outro processo já marca este projeto, pasta só leitura...): o
    /// projeto roda do mesmo jeito, só sem marcador e sem log em arquivo.
    /// </summary>
    /// <param name="sessionId">Sessão de jogo (informativo).</param>
    public bool TryStart(string? sessionId)
    {
        lock (_lock)
        {
            if (_marker is not null)
            {
                return true;
            }

            if (_stateDirectory is null || _projectDirectory is null)
            {
                return false;
            }

            FileStream? marker = null;
            for (var attempt = 0; attempt < 3 && marker is null; attempt++)
            {
                try
                {
                    Directory.CreateDirectory(_stateDirectory);
                    marker = new FileStream(
                        Path.Combine(_stateDirectory, MarkerFileName),
                        FileMode.Create,
                        FileAccess.ReadWrite,
                        FileShare.Read | FileShare.Delete,
                        bufferSize: 4096,
                        FileOptions.DeleteOnClose);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Outro dono (violação de compartilhamento) ou o marcador anterior ainda sendo apagado.
                    if (attempt < 2)
                    {
                        Thread.Sleep(60);
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
                {
                    return false;
                }
            }

            if (marker is null)
            {
                return false;
            }

            try
            {
                marker.Write(BuildMarkerJson(Owner, sessionId, _projectDirectory));
                marker.Flush(flushToDisk: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Arquivo aberto e vazio: quem lê ainda vê "rodando" (dono desconhecido).
            }

            _marker = marker;
            OpenLogLocked();
            return true;
        }
    }

    /// <summary>Fecha o log e apaga o marcador. Pode ser chamado mais de uma vez.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            CloseLogLocked();
            try
            {
                _marker?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            _marker = null;
        }
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    /// <summary>
    /// Log que escreve em <paramref name="inner"/> e, com o marcador ativo, também no <see cref="LogFileName"/> (só
    /// informação, aviso e erro). As categorias filhas (<see cref="IScriptLog.ForCategory"/>) fazem o mesmo.
    /// </summary>
    public IScriptLog Wrap(IScriptLog inner, string category = "projeto")
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new TeeLog(this, inner, category);
    }

    /// <summary>Escreve uma linha no log em arquivo (se ativo). Nunca lança.</summary>
    public void Append(ScriptLogLevel level, string category, string message)
    {
        if (level < ScriptLogLevel.Info)
        {
            return;
        }

        lock (_lock)
        {
            if (_log is null)
            {
                return;
            }

            var tag = level switch
            {
                ScriptLogLevel.Info => "inf",
                ScriptLogLevel.Warning => "AVS",
                _ => "ERR",
            };
            var line = string.Create(
                CultureInfo.InvariantCulture,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {tag} [{category}] {message}");
            try
            {
                _log.WriteLine(line);
                _logBytes += s_utf8.GetByteCount(line) + Environment.NewLine.Length;
                if (_logBytes > MaxLogBytes)
                {
                    RotateLocked();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                CloseLogLocked();
            }
        }
    }

    // ------------------------------------------------------------------ leitura (outros processos)

    /// <summary>
    /// A execução em andamento do projeto, ou nulo se nada roda. "Rodando" = o marcador existe e está aberto por quem o
    /// criou (um marcador largado, sem dono, não conta).
    /// </summary>
    public static ProjectRunInfo? TryRead(string projectDirectory)
    {
        string path;
        string fullProject;
        try
        {
            fullProject = Path.GetFullPath(projectDirectory);
            path = MarkerPathOf(fullProject);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (!File.Exists(path) || !IsHeld(path))
        {
            return null;
        }

        string? json = null;
        for (var attempt = 0; attempt < 2 && string.IsNullOrWhiteSpace(json); attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                json = reader.ReadToEnd();
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null; // apagando: a execução está terminando
            }

            if (string.IsNullOrWhiteSpace(json) && attempt == 0)
            {
                Thread.Sleep(80); // acabou de ser criado; o conteúdo vem logo em seguida
            }
        }

        return ParseMarker(json, fullProject);
    }

    /// <summary>
    /// As últimas <paramref name="maxLines"/> linhas do log da execução (atual ou última), completando com o log anterior
    /// se faltar. Vazio se não há log.
    /// </summary>
    public static IReadOnlyList<string> ReadLogTail(string projectDirectory, int maxLines)
    {
        if (maxLines <= 0)
        {
            return [];
        }

        List<string> current;
        List<string> previous;
        try
        {
            current = ReadAllLinesShared(LogPathOf(projectDirectory));
            previous = current.Count >= maxLines ? [] : ReadAllLinesShared(PreviousLogPathOf(projectDirectory));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return [];
        }

        var all = previous;
        all.AddRange(current);
        return all.Count <= maxLines ? all : all.GetRange(all.Count - maxLines, maxLines);
    }

    /// <summary>Tamanho atual do log da execução (0 se não existe): marca o ponto para <see cref="ReadLogSince"/>.</summary>
    public static long LogLength(string projectDirectory)
    {
        try
        {
            var info = new FileInfo(LogPathOf(projectDirectory));
            return info.Exists ? info.Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Linhas escritas no log da execução depois de <paramref name="offset"/> (de <see cref="LogLength"/>). Se o log
    /// recomeçou (ficou menor), devolve o log novo inteiro. No máximo <paramref name="maxLines"/> (as últimas).
    /// </summary>
    public static IReadOnlyList<string> ReadLogSince(string projectDirectory, long offset, int maxLines)
    {
        try
        {
            var path = LogPathOf(projectDirectory);
            if (!File.Exists(path))
            {
                return [];
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (offset > 0 && offset <= stream.Length)
            {
                stream.Seek(offset, SeekOrigin.Begin);
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            var lines = SplitLines(reader.ReadToEnd());
            return lines.Count <= maxLines ? lines : lines.GetRange(lines.Count - maxLines, maxLines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    // ------------------------------------------------------------------ interno

    private static byte[] BuildMarkerJson(string owner, string? sessionId, string projectDirectory)
    {
        using var process = Process.GetCurrentProcess();
        string processName;
        DateTimeOffset? processStart;
        try
        {
            processName = process.ProcessName;
            processStart = new DateTimeOffset(process.StartTime);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            processName = string.Empty;
            processStart = null;
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formato", 1);
            writer.WriteString("dono", owner);
            writer.WriteNumber("pid", Environment.ProcessId);
            writer.WriteString("processo", processName);
            if (processStart is { } ps)
            {
                writer.WriteString("inicioDoProcesso", ps);
            }

            writer.WriteString("inicio", DateTimeOffset.Now);
            if (!string.IsNullOrEmpty(sessionId))
            {
                writer.WriteString("sessao", sessionId);
            }

            writer.WriteString("projeto", projectDirectory);
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    private static ProjectRunInfo ParseMarker(string? json, string projectDirectory)
    {
        var unknown = new ProjectRunInfo(UnknownOwner, 0, string.Empty, null, null, projectDirectory);
        if (string.IsNullOrWhiteSpace(json))
        {
            return unknown;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return unknown;
            }

            var owner = ReadString(root, "dono") ?? UnknownOwner;
            var pid = root.TryGetProperty("pid", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) ? n : 0;
            var name = ReadString(root, "processo") ?? string.Empty;
            DateTimeOffset? started = root.TryGetProperty("inicio", out var s) && s.ValueKind == JsonValueKind.String
                                      && s.TryGetDateTimeOffset(out var dto)
                ? dto
                : null;
            var session = ReadString(root, "sessao");
            return new ProjectRunInfo(owner, pid, name, started, session, projectDirectory);
        }
        catch (JsonException)
        {
            return unknown;
        }
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// O marcador está aberto por quem o criou? O dono abre sem permitir escrita a ninguém: abrir para escrita falha
    /// (violação de compartilhamento) enquanto ele roda. Nada é escrito aqui.
    /// </summary>
    private static bool IsHeld(string path)
    {
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            return false; // ninguém segura: marcador largado
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false; // sendo apagado (a execução está terminando) ou sem permissão
        }
        catch (IOException)
        {
            return true; // violação de compartilhamento: o dono está com ele aberto
        }
    }

    private static List<string> ReadAllLinesShared(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return SplitLines(reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static List<string> SplitLines(string text)
    {
        var lines = new List<string>(text.Split('\n').Select(l => l.TrimEnd('\r')));
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }

    private void OpenLogLocked()
    {
        if (_stateDirectory is null)
        {
            return;
        }

        try
        {
            var path = Path.Combine(_stateDirectory, LogFileName);
            if (File.Exists(path))
            {
                File.Move(path, Path.Combine(_stateDirectory, PreviousLogFileName), overwrite: true);
            }

            var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            _log = new StreamWriter(stream, s_utf8) { AutoFlush = true };
            _logBytes = 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log = null;
        }
    }

    private void RotateLocked()
    {
        CloseLogLocked();
        OpenLogLocked();
    }

    private void CloseLogLocked()
    {
        try
        {
            _log?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
        }

        _log = null;
    }

    /// <summary>Log que repassa a outro e copia para o arquivo da execução.</summary>
    private sealed class TeeLog(ProjectRunMarker owner, IScriptLog inner, string category) : IScriptLog
    {
        public void Write(ScriptLogLevel level, string message)
        {
            inner.Write(level, message);
            owner.Append(level, category, message);
        }

        public IScriptLog ForCategory(string childCategory) => new TeeLog(owner, inner.ForCategory(childCategory), childCategory);
    }
}
