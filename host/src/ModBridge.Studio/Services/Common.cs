using System.Collections.Concurrent;
using System.IO;
using ModBridge.Scripting;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>Erro esperado, com mensagem para o usuário (pt-BR).</summary>
internal sealed class StudioException : Exception
{
    public StudioException(string message)
        : base(message)
    {
    }
}

/// <summary>Operações da janela usadas pelos handlers de RPC (implementado por <see cref="MainWindow"/>).</summary>
internal interface IStudioShell
{
    /// <summary>Seletor de pasta do Windows (modal). Nulo = cancelado.</summary>
    string? PickFolder(string? title, string? initialDirectory);

    /// <summary>Abrir arquivo do Windows (modal); <paramref name="filter"/> no formato do WPF. Nulo = cancelado.</summary>
    string? PickFile(string? title, string? filter);

    /// <summary>Salvar arquivo do Windows (modal; pergunta antes de sobrescrever). Nulo = cancelado.</summary>
    string? SaveFile(string? title, string? defaultName, string? filter);

    /// <summary>Quantos arquivos não salvos o front-end tem (para confirmar ao fechar a janela).</summary>
    void SetDirtyCount(int count);

    /// <summary>Fecha a janela; <paramref name="force"/> pula a confirmação de arquivos não salvos.</summary>
    void RequestClose(bool force);

    /// <summary>O usuário cancelou o fechamento no diálogo do front-end.</summary>
    void CancelCloseRequest();

    /// <summary>Abre o DevTools (só em Debug).</summary>
    bool OpenDevTools();

    /// <summary>Abre um link http(s) no navegador padrão.</summary>
    void OpenExternal(string url);

    /// <summary>Mostra o arquivo/pasta no Explorer do Windows.</summary>
    void RevealInExplorer(string path);

    /// <summary>Tema mudou (cor da barra e do fundo da janela).</summary>
    void ApplyTheme(string theme);

    /// <summary>Tamanho do texto da página, em %.</summary>
    void ApplyTextScale(int percent);

    /// <summary>Botões da barra de título: <c>minimize</c> | <c>maximize</c> (alterna) | <c>close</c>.</summary>
    void WindowAction(string action);

    /// <summary>Modo da janela: <c>jogar</c> ou <c>studio</c>.</summary>
    string Mode { get; }

    /// <summary>Ainda não se sabe o que o atalho comum abre: a página pergunta.</summary>
    bool AskMode { get; }

    /// <summary>Recarrega a página no outro modo.</summary>
    void SetMode(string mode);

    /// <summary>Página carregou: devolve (e esquece) a tela pedida de fora (bandeja, atalho de um jogo).</summary>
    string? TakeStartPage();

    /// <summary>
    /// Página carregou (<c>app/init</c>): devolve (e esquece) o projeto pedido por <c>--project</c>, por outra instância
    /// ou pela bandeja enquanto a página não estava pronta. Daí em diante esses pedidos vão por <c>app/openProject</c>.
    /// </summary>
    string? TakeStartupProject();

    /// <summary>
    /// Página carregou (<c>app/init</c>): devolve (e esquece) se a bandeja pediu o diálogo "IA e modelos" enquanto a
    /// página não estava pronta. Daí em diante o pedido vai por <c>app/openAiDialog</c>.
    /// </summary>
    bool TakePendingAiDialog();
}

/// <summary>Serviços do app (bandeja) usados pela janela (implementado por <see cref="App"/>).</summary>
internal interface IAppHost
{
    /// <summary>Há ícone na bandeja (sem ele, fechar a janela encerra o app em vez de esconder).</summary>
    bool TrayAvailable { get; }

    /// <summary>Notificação (balão/toast) do ícone da bandeja.</summary>
    void ShowNotification(string title, string text);
}

/// <summary>
/// Junta itens produzidos em qualquer thread e manda em lotes como notificação (evita uma mensagem por linha de log
/// ou por evento). Fila limitada: o excesso descarta os mais antigos e informa quantos foram descartados.
/// </summary>
internal sealed class NotificationBatcher<T> : IDisposable
{
    private readonly JsonRpcHost _rpc;
    private readonly string _method;
    private readonly int _maxQueued;
    private readonly int _maxPerBatch;
    private readonly Func<IReadOnlyList<T>, int, object> _payload;
    private readonly ConcurrentQueue<T> _queue = new();
    private readonly Timer _timer;
    private int _count;
    private int _dropped;
    private readonly int _intervalMs;
    private int _flushing;
    private int _armed;

    public NotificationBatcher(
        JsonRpcHost rpc,
        string method,
        int intervalMs,
        int maxQueued,
        int maxPerBatch,
        Func<IReadOnlyList<T>, int, object> payload)
    {
        _rpc = rpc;
        _method = method;
        _maxQueued = maxQueued;
        _maxPerBatch = maxPerBatch;
        _payload = payload;
        _intervalMs = intervalMs;

        // Só corre quando há o que mandar: parado, não acorda o processador.
        _timer = new Timer(_ =>
        {
            Volatile.Write(ref _armed, 0);
            Flush();
            if (Volatile.Read(ref _count) > 0)
            {
                Arm();
            }
        });
    }

    private void Arm()
    {
        if (Interlocked.Exchange(ref _armed, 1) != 0)
        {
            return;
        }

        try
        {
            _timer.Change(_intervalMs, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
            // fechando
        }
    }

    public void Add(T item)
    {
        _queue.Enqueue(item);
        if (Interlocked.Increment(ref _count) > _maxQueued && _queue.TryDequeue(out _))
        {
            Interlocked.Decrement(ref _count);
            Interlocked.Increment(ref _dropped);
        }

        Arm();
    }

    public void Flush()
    {
        if (Interlocked.Exchange(ref _flushing, 1) == 1)
        {
            return;
        }

        try
        {
            while (true)
            {
                var batch = new List<T>(Math.Min(_maxPerBatch, Math.Max(1, Volatile.Read(ref _count))));
                while (batch.Count < _maxPerBatch && _queue.TryDequeue(out var item))
                {
                    Interlocked.Decrement(ref _count);
                    batch.Add(item);
                }

                var dropped = Interlocked.Exchange(ref _dropped, 0);
                if (batch.Count == 0 && dropped == 0)
                {
                    return;
                }

                _rpc.Notify(_method, _payload(batch, dropped));
                if (batch.Count < _maxPerBatch)
                {
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("lote de notificações " + _method, ex);
        }
        finally
        {
            Volatile.Write(ref _flushing, 0);
        }
    }

    public void Dispose() => _timer.Dispose();
}

/// <summary>Painel Console do Studio: linhas de log (scripts, compilação, Studio) enviadas em lotes.</summary>
internal sealed class ConsoleSink : IDisposable
{
    private readonly NotificationBatcher<ConsoleLineDto> _batcher;

    public ConsoleSink(JsonRpcHost rpc)
    {
        _batcher = new NotificationBatcher<ConsoleLineDto>(
            rpc,
            "console/lines",
            intervalMs: 60,
            maxQueued: 5000,
            maxPerBatch: 500,
            (lines, dropped) => new ConsoleBatchDto(lines, dropped));
    }

    public void Write(ScriptLogLevel level, string category, string message) =>
        _batcher.Add(new ConsoleLineDto(DateTimeOffset.Now.ToUnixTimeMilliseconds(), LevelName(level), category, message));

    public void Debug(string category, string message) => Write(ScriptLogLevel.Debug, category, message);

    public void Info(string category, string message) => Write(ScriptLogLevel.Info, category, message);

    public void Warn(string category, string message) => Write(ScriptLogLevel.Warning, category, message);

    public void Error(string category, string message) => Write(ScriptLogLevel.Error, category, message);

    /// <summary>Log com uma categoria para o <see cref="ProjectHost"/> e os scripts.</summary>
    public IScriptLog CreateLog(string category) => new StudioLog(this, category);

    public void Dispose()
    {
        _batcher.Flush();
        _batcher.Dispose();
    }

    private static string LevelName(ScriptLogLevel level) => level switch
    {
        ScriptLogLevel.Debug => "debug",
        ScriptLogLevel.Info => "info",
        ScriptLogLevel.Warning => "warning",
        _ => "error",
    };

    /// <summary><see cref="IScriptLog"/> que escreve no painel Console.</summary>
    private sealed class StudioLog : IScriptLog
    {
        private readonly ConsoleSink _sink;
        private readonly string _category;

        public StudioLog(ConsoleSink sink, string category)
        {
            _sink = sink;
            _category = category;
        }

        public void Write(ScriptLogLevel level, string message) => _sink.Write(level, _category, message);

        public IScriptLog ForCategory(string category) => new StudioLog(_sink, category);
    }
}

/// <summary>Caminhos: normalização e verificação de "dentro do projeto".</summary>
internal static class PathUtil
{
    public static string Full(string path) => Path.GetFullPath(path);

    public static bool IsInside(string root, string path)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        return full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Código de projeto, em qualquer das linguagens.</summary>
    public static bool IsCode(string path) => ModBridge.Scripting.ProjectLanguages.OfFile(path) is not null;

    public static bool SamePath(string? a, string? b) =>
        a is not null && b is not null
        && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}
