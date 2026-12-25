using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace ModBridge.Runtime;

/// <summary>
/// Uma instância só: o mutex nomeado <c>Local\ModBridge.Studio.&lt;nome&gt;</c> marca a primeira; a segunda repassa os
/// argumentos (JSON, array de strings) à primeira por um named pipe local (só do mesmo usuário) e sai.
/// O callback da primeira roda numa thread do pool: o app deve repassar para a thread da UI.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private static readonly TimeSpan s_sendTimeout = TimeSpan.FromSeconds(3);

    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly Action<string[]> _onSecondInstance;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _server;
    private int _disposed;

    private SingleInstance(Mutex mutex, string pipeName, Action<string[]> onSecondInstance)
    {
        _mutex = mutex;
        _pipeName = pipeName;
        _onSecondInstance = onSecondInstance;
        _server = Task.Run(() => ServeAsync(_cts.Token));
    }

    /// <summary>Nome do mutex usado.</summary>
    public string MutexName => MutexNameFor(Name);

    /// <summary>Nome lógico passado em <see cref="TryAcquire(string, Action{string[]})"/>.</summary>
    public string Name { get; private init; } = string.Empty;

    /// <summary>
    /// Tenta ser a instância principal. Sendo a primeira, devolve o objeto (guarde-o até o app sair). Sendo a
    /// segunda, repassa os argumentos desta execução à primeira e devolve nulo (o app deve sair).
    /// </summary>
    public static SingleInstance? TryAcquire(string name, Action<string[]> onSecondInstance) =>
        TryAcquire(name, Environment.GetCommandLineArgs().Skip(1).ToArray(), onSecondInstance);

    /// <summary>Como <see cref="TryAcquire(string, Action{string[]})"/>, com os argumentos a repassar explícitos.</summary>
    public static SingleInstance? TryAcquire(string name, string[] args, Action<string[]> onSecondInstance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(onSecondInstance);

        var safe = Sanitize(name);
        var mutex = new Mutex(initiallyOwned: false, MutexNameFor(safe), out var createdNew);
        if (createdNew)
        {
            return new SingleInstance(mutex, PipeNameFor(safe), onSecondInstance) { Name = safe };
        }

        mutex.Dispose();
        SendToPrimary(PipeNameFor(safe), args);
        return null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _cts.Cancel();
        try
        {
            _server.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _cts.Dispose();
        _mutex.Dispose();
    }

    internal static string MutexNameFor(string safeName) => $@"Local\ModBridge.Studio.{safeName}";

    /// <summary>Pipe por sessão do Windows (o mutex <c>Local\</c> também é por sessão).</summary>
    internal static string PipeNameFor(string safeName)
    {
        int session;
        try
        {
            using var current = System.Diagnostics.Process.GetCurrentProcess();
            session = current.SessionId;
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException
                                       or System.ComponentModel.Win32Exception)
        {
            session = 0;
        }

        return $"ModBridge.Studio.{safeName}.{session}";
    }

    private static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name.Trim())
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_');
        }

        return sb.ToString();
    }

    /// <summary>Segunda instância: conecta no pipe da primeira e manda os argumentos (tenta por até 3 s).</summary>
    private static void SendToPrimary(string pipeName, string[] args)
    {
        var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(args));
        var deadline = DateTime.UtcNow + s_sendTimeout;
        while (true)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                var remaining = (int)Math.Max(100, (deadline - DateTime.UtcNow).TotalMilliseconds);
                client.Connect(Math.Min(remaining, 1000));
                client.Write(payload, 0, payload.Length);
                client.Flush();
                return;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                if (DateTime.UtcNow >= deadline)
                {
                    return; // a primeira não está ouvindo (ainda abrindo ou travada): desiste em silêncio
                }

                Thread.Sleep(100);
            }
        }
    }

    /// <summary>Primeira instância: aceita conexões, lê o JSON e chama o callback.</summary>
    private async Task ServeAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                using var buffer = new MemoryStream();
                using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    readCts.CancelAfter(TimeSpan.FromSeconds(5));
                    await server.CopyToAsync(buffer, readCts.Token).ConfigureAwait(false);
                }

                var args = Parse(buffer.ToArray());
                try
                {
                    _onSecondInstance(args);
                }
                catch (Exception)
                {
                    // O callback é do app; erro nele não pode derrubar o servidor.
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException
                                           or ObjectDisposedException)
            {
                // Conexão quebrada/lenta, ou pipe ocupado por um instante: tenta de novo.
                try
                {
                    await Task.Delay(100, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
            finally
            {
                if (server is not null)
                {
                    await server.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }

    internal static string[] Parse(byte[] data)
    {
        if (data.Length == 0)
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<string[]>(data) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
