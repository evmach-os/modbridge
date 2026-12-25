using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ModBridge.Authoring.Blender;

/// <summary>Uma operação do Blender recusada ou que falhou.</summary>
public sealed class BlenderOperationException(string message, string code) : AuthoringException(message)
{
    /// <summary><c>erro</c>, <c>existe</c> (o arquivo já existe e falta confirmar), <c>recusado</c>, <c>parado</c>, <c>mpfb</c>, <c>desconectado</c>...</summary>
    public string Code { get; } = code;
}

/// <summary>Uma imagem do viewport.</summary>
public sealed record BlenderCapture(byte[] Jpeg, int Width, int Height);

/// <summary>
/// A conexão com o add-on (<c>tools/mb-blender</c>): só 127.0.0.1, com uma chave nova por sessão entregue por um convite que vale
/// uma vez (arquivo na pasta de dados do usuário). O Blender é do usuário: desconectar não o fecha.
/// </summary>
public sealed class BlenderLink : IAsyncDisposable
{
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMinutes(10);

    private readonly TcpClient _tcp;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly Task _loop;
    private int _nextId;

    private BlenderLink(TcpClient tcp, StreamReader reader, StreamWriter writer, JsonElement hello, bool openedByUs)
    {
        _tcp = tcp;
        _reader = reader;
        _writer = writer;
        Version = hello.TryGetProperty("blender", out var v) ? v.GetString() ?? string.Empty : string.Empty;
        ProcessId = hello.TryGetProperty("pid", out var p) && p.TryGetInt32(out var pid) ? pid : 0;
        OpenedByUs = openedByUs;
        _loop = Task.Run(ReadLoopAsync);
    }

    /// <summary>Andamento de uma operação (texto do passo).</summary>
    public event Action<string>? Step;

    /// <summary>Pausado, continuado ou parado (pelo Studio ou pelo painel do próprio Blender).</summary>
    public event Action<string>? ControlChanged;

    /// <summary>A conexão caiu (o usuário fechou o Blender ou clicou em Desconectar nele).</summary>
    public event Action? Disconnected;

    /// <summary>Versão do Blender conectado.</summary>
    public string Version { get; }

    /// <summary>Processo do Blender conectado.</summary>
    public int ProcessId { get; }

    /// <summary>Foi o Studio que abriu este Blender.</summary>
    public bool OpenedByUs { get; }

    /// <summary>A conexão está de pé.</summary>
    public bool IsConnected => !_closing.IsCancellationRequested;

    /// <summary>Abre um Blender novo (com o .blend do usuário, se houver) e conecta.</summary>
    /// <param name="blender"><c>blender.exe</c>.</param>
    /// <param name="file">O .blend a abrir (nulo = cena nova).</param>
    /// <param name="home">Pasta de dados do ModBridge.</param>
    public static async Task<BlenderLink> OpenAsync(string blender, string? file, string home, CancellationToken ct)
    {
        BlenderLocator.CheckVersion(blender);
        if (file is not null && (!File.Exists(file) || !file.EndsWith(".blend", StringComparison.OrdinalIgnoreCase)))
        {
            throw new AuthoringException($"Arquivo .blend não encontrado: {file}");
        }

        var invite = Invite.Create(home, "convite-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var info = new ProcessStartInfo(blender) { UseShellExecute = false };
            if (file is not null)
            {
                info.ArgumentList.Add(Path.GetFullPath(file));
            }

            info.ArgumentList.Add("--python");
            info.ArgumentList.Add(Path.Combine(AuthoringTools.Blender, "iniciar.py"));
            info.Environment["MB_BLENDER_CONVITE"] = invite.FilePath;
            info.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
            using var process = Process.Start(info) ?? throw new AuthoringException("O Blender não abriu.");
            return await invite.WaitAsync(OpenTimeout, () => process.HasExited, openedByUs: true, ct).ConfigureAwait(false);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new AuthoringException($"Não foi possível abrir o Blender: {ex.Message}", ex);
        }
        finally
        {
            invite.Delete();
        }
    }

    /// <summary>
    /// Conecta a um Blender que já está aberto: deixa o convite no lugar combinado e espera o usuário clicar em "Conectar ao
    /// Studio" (barra lateral do viewport, N › ModBridge; precisa do add-on instalado).
    /// </summary>
    public static async Task<BlenderLink> WaitForOpenBlenderAsync(string home, CancellationToken ct)
    {
        var invite = Invite.Create(home, "convite.json", UsualHome);
        try
        {
            return await invite.WaitAsync(ConnectTimeout, () => false, openedByUs: false, ct).ConfigureAwait(false);
        }
        finally
        {
            invite.Delete();
        }
    }

    /// <summary>Conecta numa porta conhecida (usado pelo convite e pelos testes).</summary>
    public static async Task<BlenderLink> ConnectAsync(int port, string token, bool openedByUs, CancellationToken ct)
    {
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(IPAddress.Loopback, port, ct).ConfigureAwait(false);
            var stream = tcp.GetStream();
            var utf8 = new UTF8Encoding(false);
            var reader = new StreamReader(stream, utf8);
            var writer = new StreamWriter(stream, utf8) { AutoFlush = true, NewLine = "\n" };
            await writer.WriteLineAsync(JsonSerializer.Serialize(new { token }).AsMemory(), ct).ConfigureAwait(false);
            var line = await reader.ReadLineAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            var hello = line is null ? default : JsonDocument.Parse(line).RootElement;
            if (hello.ValueKind != JsonValueKind.Object || !hello.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            {
                throw new AuthoringException("O Blender recusou a conexão (já há um Studio conectado ou a chave da sessão venceu).");
            }

            return new BlenderLink(tcp, reader, writer, hello, openedByUs);
        }
        catch (Exception ex) when (ex is SocketException or IOException or JsonException or TimeoutException)
        {
            tcp.Dispose();
            throw new AuthoringException($"Não foi possível conectar ao Blender: {ex.Message}", ex);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>Pede uma operação e espera o resultado. Cancelar manda o Blender parar.</summary>
    /// <exception cref="BlenderOperationException">Recusada ou falhou.</exception>
    public async Task<JsonElement> CallAsync(string operation, object? args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsConnected)
        {
            throw Closed();
        }

        var id = Interlocked.Increment(ref _nextId);
        var source = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = source;
        try
        {
            await SendAsync(new { id, op = operation, args = args ?? new { } }).ConfigureAwait(false);
            if (!IsConnected)
            {
                throw Closed(); // caiu entre registrar e enviar: o laço de leitura já não vê este pedido
            }

            await using var stop = ct.Register(() => _ = StopQuietlyAsync());
            return await source.Task.ConfigureAwait(false);
        }
        catch (BlenderOperationException ex) when (ex.Code == "parado" && ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ex.Message, ex, ct);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary><c>pausar</c>, <c>continuar</c> ou <c>parar</c>: vale na hora, mesmo com uma operação em andamento.</summary>
    public Task ControlAsync(string what) =>
        what is "pausar" or "continuar" or "parar"
            ? SendAsync(new { controle = what })
            : throw new AuthoringException($"Controle desconhecido: {what}");

    /// <summary>A imagem do viewport como o usuário o vê.</summary>
    public async Task<BlenderCapture> CaptureAsync(CancellationToken ct)
    {
        var result = await CallAsync("captura", null, ct).ConfigureAwait(false);
        return new BlenderCapture(
            result.GetProperty("jpeg").GetBytesFromBase64(), result.GetProperty("largura").GetInt32(), result.GetProperty("altura").GetInt32());
    }

    private static BlenderOperationException Closed() => new("A conexão com o Blender caiu. Conecte de novo.", "desconectado");

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : string.Empty;

    private async Task StopQuietlyAsync()
    {
        try
        {
            await ControlAsync("parar").ConfigureAwait(false);
        }
        catch (AuthoringException)
        {
            // Caiu: os pedidos pendentes já receberam o erro.
        }
    }

    private async Task SendAsync(object message)
    {
        await _writing.WaitAsync().ConfigureAwait(false);
        try
        {
            await _writer.WriteLineAsync(JsonSerializer.Serialize(message)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw Closed();
        }
        finally
        {
            _writing.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (await _reader.ReadLineAsync(_closing.Token).ConfigureAwait(false) is { } line)
            {
                using var document = JsonDocument.Parse(line);
                Receive(document.RootElement);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or JsonException)
        {
            // Fechou.
        }

        var expected = _closing.IsCancellationRequested;
        await _closing.CancelAsync().ConfigureAwait(false);
        foreach (var source in _pending.Values)
        {
            source.TrySetException(Closed());
        }

        _tcp.Dispose();
        if (!expected)
        {
            Disconnected?.Invoke();
        }
    }

    private void Receive(JsonElement message)
    {
        switch (Text(message, "evento"))
        {
            case "passo":
                Step?.Invoke(Text(message, "texto"));
                return;
            case "controle":
                ControlChanged?.Invoke(Text(message, "estado"));
                return;
        }

        if (!message.TryGetProperty("id", out var idValue) || !idValue.TryGetInt32(out var id) || !_pending.TryGetValue(id, out var source))
        {
            return;
        }

        if (message.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
        {
            source.TrySetResult(message.TryGetProperty("resultado", out var result) ? result.Clone() : default);
        }
        else
        {
            source.TrySetException(new BlenderOperationException(Text(message, "erro"), Text(message, "codigo")));
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync().ConfigureAwait(false);
        _tcp.Dispose();
        await _loop.ConfigureAwait(false);
    }

    // Onde o add-on procura num Blender que o usuário abriu: ponto de encontro fixo, porque ele não sabe que pasta de dados foi escolhida.
    private static string UsualHome => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModBridge");

    /// <summary>O convite: a chave da sessão, onde está a autoria e o arquivo em que o add-on avisa a porta.</summary>
    private sealed class Invite
    {
        private readonly string _token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        private readonly string _ready;

        private Invite(string folder, string name)
        {
            FilePath = Path.Combine(folder, name);
            _ready = Path.Combine(folder, "pronto-" + Guid.NewGuid().ToString("N") + ".json");
        }

        public string FilePath { get; }

        /// <summary>O mesmo convite na pasta de sempre, quando a do ModBridge é outra (portátil).</summary>
        private string? CopyPath { get; set; }

        public static Invite Create(string home, string name, string? alsoIn = null)
        {
            var folder = Path.Combine(home, "blender");
            Directory.CreateDirectory(folder);
            var invite = new Invite(folder, name);
            var text = JsonSerializer.Serialize(new
            {
                token = invite._token,
                pronto = invite._ready,
                criado = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                authoring = Path.Combine(AuthoringTools.Avatar, "authoring"),
            });
            File.WriteAllText(invite.FilePath, text);
            if (alsoIn is not null && !string.Equals(Path.GetFullPath(alsoIn), Path.GetFullPath(home), StringComparison.OrdinalIgnoreCase))
            {
                var usual = Path.Combine(alsoIn, "blender");
                Directory.CreateDirectory(usual);
                invite.CopyPath = Path.Combine(usual, name);
                File.WriteAllText(invite.CopyPath, text);
            }

            return invite;
        }

        public async Task<BlenderLink> WaitAsync(TimeSpan timeout, Func<bool> gone, bool openedByUs, CancellationToken ct)
        {
            for (var watch = Stopwatch.StartNew(); watch.Elapsed < timeout; await Task.Delay(150, ct).ConfigureAwait(false))
            {
                if (File.Exists(_ready))
                {
                    using var data = JsonDocument.Parse(await File.ReadAllTextAsync(_ready, ct).ConfigureAwait(false));
                    return await ConnectAsync(data.RootElement.GetProperty("porta").GetInt32(), _token, openedByUs, ct).ConfigureAwait(false);
                }

                if (gone())
                {
                    throw new AuthoringException("O Blender fechou antes de conectar.");
                }
            }

            throw new AuthoringException("O Blender não respondeu a tempo. No Blender, abra a barra lateral do viewport (N) › ModBridge › Conectar ao Studio.");
        }

        public void Delete()
        {
            foreach (var file in new[] { FilePath, _ready, CopyPath }.OfType<string>())
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A chave já foi usada ou vence em 15 minutos.
                }
            }
        }
    }
}
