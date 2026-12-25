using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using ModBridge.Sdk;

namespace ModBridge.Runtime;

/// <summary>O jogo simulado não subiu.</summary>
/// <param name="message">O motivo, em português.</param>
/// <param name="bridgeLog">As últimas linhas do bridge simulado (vazio = nem chegou a abrir).</param>
public sealed class MockGameException(string message, IReadOnlyList<string> bridgeLog) : Exception(message)
{
    /// <summary>As últimas linhas do bridge simulado.</summary>
    public IReadOnlyList<string> BridgeLog { get; } = bridgeLog;
}

/// <summary>
/// Um jogo simulado só para uma execução: bridge próprio com <c>--mock</c> (pipe, portas e pasta de dados exclusivos), cliente e
/// sessão. Não encosta no bridge de verdade nem nos saves. Descartar encerra tudo e apaga a pasta temporária.
/// </summary>
public sealed class MockGame : IAsyncDisposable
{
    private const int MaxLogLines = 60;

    private readonly ConcurrentQueue<string> _log = new();
    private readonly string _root;
    private BridgeSupervisor? _bridge;
    private ModBridgeClient? _client;
    private GameSession? _session;

    private MockGame(string owner) =>
        _root = Path.Combine(Path.GetTempPath(), "modbridge-" + owner, Guid.NewGuid().ToString("N")[..12]);

    /// <summary>Cliente ligado ao bridge simulado.</summary>
    public ModBridgeClient Client => _client ?? throw new InvalidOperationException("jogo simulado sem cliente");

    /// <summary>A sessão do jogo simulado.</summary>
    public GameSession Session => _session ?? throw new InvalidOperationException("jogo simulado sem sessão");

    /// <summary>Pasta temporária para o estado e a memória do projeto (não sujam os dele).</summary>
    public string StateDirectory => Path.Combine(_root, "estado");

    /// <summary>Sobe o jogo simulado e espera a sessão.</summary>
    /// <param name="owner">Quem pediu (<c>mcp</c>, <c>studio</c>...): entra no nome do pipe e da pasta temporária.</param>
    /// <param name="bridgeExecutable">Executável do bridge (nulo = <see cref="BridgeLocator.FindBridgeExe"/>).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="MockGameException">Bridge não encontrado ou não subiu.</exception>
    public static async Task<MockGame> StartAsync(string owner, string? bridgeExecutable, CancellationToken ct)
    {
        var exe = BridgeLocator.FindBridgeExe(bridgeExecutable)
                  ?? throw new MockGameException(
                      $"Não achei o {BridgeLocator.BridgeExeName} para o jogo simulado (procurado em {BridgeLocator.BridgeExeEnvironmentVariable}, " +
                      "na pasta bridge/ do app e em bridge/target do repositório).",
                      []);
        var game = new MockGame(owner);
        try
        {
            await game.OpenAsync(owner, exe, ct).ConfigureAwait(false);
            return game;
        }
        catch
        {
            await game.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task OpenAsync(string owner, string exe, CancellationToken ct)
    {
        var home = Path.Combine(_root, "home");
        Directory.CreateDirectory(home);
        var options = new BridgeSupervisorOptions
        {
            ExecutablePath = exe,
            Arguments =
            [
                "--mock", "--no-prompt", "--no-media", "--no-vrchat",
                "--control-pipe", $"modbridge-{owner}-{Guid.NewGuid().ToString("N")[..12]}",
                "--control-tcp", $"127.0.0.1:{FreeTcpPort()}",
                "--gamelink", $"127.0.0.1:{FreeTcpPort()}",
            ],
            RestartOnCrash = false,
            AttachToExisting = false,
            ReadyTimeout = TimeSpan.FromSeconds(30),
        };
        options.EnvironmentVariables["MODBRIDGE_HOME"] = home;
        options.EnvironmentVariables["MODBRIDGE_CONTROL"] = null;

        _bridge = new BridgeSupervisor(options);
        _bridge.Log += (sender, line) =>
        {
            _log.Enqueue(line.Text);
            while (_log.Count > MaxLogLines && _log.TryDequeue(out _))
            {
            }
        };
        await _bridge.StartAsync(ct).ConfigureAwait(false);
        if (_bridge.State != BridgeState.Running || _bridge.ControlAddress is not { } address)
        {
            throw new MockGameException(
                $"O jogo simulado (bridge com --mock) não subiu (estado {_bridge.State}).", _log.ToArray().TakeLast(15).ToList());
        }

        _client = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions { Address = address }, ct).ConfigureAwait(false);
        _session = await _client.WaitForSessionAsync(null, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // Encerrar é melhor esforço: o Job Object derruba o bridge simulado junto com o app de qualquer jeito.
        if (Interlocked.Exchange(ref _client, null) is { } client)
        {
            await QuietlyAsync(() => client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        }

        if (Interlocked.Exchange(ref _bridge, null) is { } bridge)
        {
            await QuietlyAsync(() => bridge.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).ConfigureAwait(false);
        }

        await QuietlyAsync(() =>
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }

            return Task.CompletedTask;
        }).ConfigureAwait(false);
    }

    private static async Task QuietlyAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }
    }

    private static int FreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
