using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Coleção que compartilha um bridge real (com o adaptador mock) entre os testes, em série.</summary>
[CollectionDefinition(BridgeCollection.Name)]
public sealed class BridgeCollection : ICollectionFixture<BridgeFixture>
{
    public const string Name = "bridge";
}

/// <summary>
/// Sobe o binário real do bridge com <c>--mock</c> (sessão <c>mock-1</c>), espera a linha
/// <c>MODBRIDGE_READY</c> e derruba o processo no fim. O executável vem de <c>MODBRIDGE_BRIDGE_EXE</c> ou de
/// <c>bridge/target/{debug,release}/modbridge-bridge(.exe)</c> procurado subindo até a raiz do repositório.
/// Sem binário, os testes que dependem dele são pulados (com o motivo).
/// </summary>
public sealed class BridgeFixture : IAsyncLifetime
{
    public const string MockSessionId = "mock-1";
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(30);

    private readonly ConcurrentQueue<string> _output = new();
    private readonly TaskCompletionSource<string> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Process? _process;
    private string? _homeDir;
    private ModBridgeClient? _client;
    private GameSession? _session;

    /// <summary>Motivo para pular os testes (nulo = bridge disponível).</summary>
    public string? SkipReason { get; private set; }

    /// <summary>Executável usado.</summary>
    public string? BridgeExe { get; private set; }

    /// <summary>Nome do pipe do Control API (sem <c>\\.\pipe\</c>), ou nulo.</summary>
    public string? ControlPipe { get; private set; }

    /// <summary>Endereço TCP do Control API (<c>host:porta</c>).</summary>
    public string ControlTcp { get; private set; } = string.Empty;

    /// <summary>Endereço do Game Link (<c>host:porta</c>).</summary>
    public string GameLink { get; private set; } = string.Empty;

    /// <summary>Cliente conectado (pipe se houver, senão TCP).</summary>
    public ModBridgeClient Client => _client ?? throw new InvalidOperationException(SkipReason ?? "bridge não iniciado");

    /// <summary>Sessão <c>mock-1</c>.</summary>
    public GameSession Session => _session ?? throw new InvalidOperationException(SkipReason ?? "bridge não iniciado");

    /// <summary>Endereço preferido do Control API.</summary>
    public string ControlAddressText => ControlPipe is not null ? $"pipe://{ControlPipe}" : $"tcp://{ControlTcp}";

    /// <summary>Últimas linhas de stdout/stderr do bridge (diagnóstico).</summary>
    public string RecentOutput => string.Join(Environment.NewLine, _output.TakeLast(80));

    /// <summary>Pula o teste se o bridge não estiver disponível.</summary>
    public void SkipIfUnavailable()
    {
        if (SkipReason is not null)
        {
            Assert.Skip(SkipReason);
        }
    }

    /// <summary>Cria um cliente novo (ex.: para testar o transporte TCP).</summary>
    public Task<ModBridgeClient> ConnectAsync(string? address = null, CancellationToken ct = default) =>
        ModBridgeClient.ConnectAsync(
            new ModBridgeClientOptions
            {
                Address = address ?? ControlAddressText,
                ConnectTimeout = ReadyTimeout,
                // No começo da suíte vários bridges sobem juntos, e os 4 núcleos do CI chegam a parar por mais de 10 s.
                DefaultCallTimeout = ReadyTimeout,
            },
            ct);

    public async ValueTask InitializeAsync()
    {
        BridgeExe = FindBridgeExecutable();
        if (BridgeExe is null)
        {
            SkipReason = "binário do bridge não encontrado: compile bridge/ (cargo build) ou defina MODBRIDGE_BRIDGE_EXE.";
            return;
        }

        var controlPort = FreeTcpPort();
        var gameLinkPort = FreeTcpPort();
        var pipeName = $"modbridge-test-{Guid.NewGuid():N}";
        _homeDir = Path.Combine(Path.GetTempPath(), "modbridge-tests", "home-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_homeDir);

        var psi = new ProcessStartInfo(BridgeExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[]
                 {
                     "--mock", "--no-prompt", "--no-media", "--no-vrchat",
                     "--control-tcp", $"127.0.0.1:{controlPort}",
                     "--gamelink", $"127.0.0.1:{gameLinkPort}",
                     "--control-pipe", pipeName,
                 })
        {
            psi.ArgumentList.Add(arg);
        }

        psi.Environment["MODBRIDGE_HOME"] = _homeDir;
        psi.Environment.Remove("MODBRIDGE_CONTROL");

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => OnLine(e.Data, "out");
        process.ErrorDataReceived += (_, e) => OnLine(e.Data, "err");
        process.Exited += (_, _) => _ready.TrySetException(
            new InvalidOperationException($"o bridge saiu antes de ficar pronto.{Environment.NewLine}{RecentOutput}"));
        if (!process.Start())
        {
            throw new InvalidOperationException($"não foi possível iniciar {BridgeExe}");
        }

        _process = process;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        string readyLine;
        try
        {
            readyLine = await _ready.Task.WaitAsync(ReadyTimeout);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException(
                $"o bridge não escreveu MODBRIDGE_READY em {ReadyTimeout.TotalSeconds:0} s.{Environment.NewLine}{RecentOutput}");
        }

        ParseReady(readyLine, pipeName, controlPort, gameLinkPort);
        _client = await ConnectAsync();
        _session = await _client.WaitForSessionAsync(MockSessionId, TimeSpan.FromSeconds(15));
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is not null)
        {
            await _client.DisposeAsync();
        }

        if (_process is { } p)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill(entireProcessTree: true);
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await p.WaitForExitAsync(cts.Token);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException
                                           or System.ComponentModel.Win32Exception)
            {
            }
            finally
            {
                p.Dispose();
            }
        }

        if (_homeDir is not null)
        {
            try
            {
                Directory.Delete(_homeDir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private void OnLine(string? line, string stream)
    {
        if (line is null)
        {
            return;
        }

        _output.Enqueue($"[{stream}] {line}");
        while (_output.Count > 400 && _output.TryDequeue(out _))
        {
        }

        if (stream == "out" && line.StartsWith("MODBRIDGE_READY", StringComparison.Ordinal))
        {
            _ready.TrySetResult(line);
        }
    }

    /// <summary>
    /// <c>MODBRIDGE_READY control_pipe=&lt;nome ou -&gt; control_tcp=&lt;host:porta&gt; gamelink=&lt;host:porta&gt;</c>
    /// </summary>
    private void ParseReady(string line, string requestedPipe, int controlPort, int gameLinkPort)
    {
        var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Skip(1)
            .Select(part => part.Split('=', 2))
            .Where(kv => kv.Length == 2)
            .ToDictionary(kv => kv[0], kv => kv[1], StringComparer.Ordinal);

        var pipe = fields.GetValueOrDefault("control_pipe", requestedPipe);
        if (pipe.StartsWith(@"\\", StringComparison.Ordinal))
        {
            pipe = pipe[(pipe.LastIndexOf('\\') + 1)..];
        }

        ControlPipe = string.IsNullOrEmpty(pipe) || pipe == "-" ? null : pipe;
        ControlTcp = fields.GetValueOrDefault("control_tcp", $"127.0.0.1:{controlPort}");
        GameLink = fields.GetValueOrDefault("gamelink", $"127.0.0.1:{gameLinkPort}");
    }

    private static int FreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string? FindBridgeExecutable()
    {
        var env = Environment.GetEnvironmentVariable("MODBRIDGE_BRIDGE_EXE");
        if (!string.IsNullOrWhiteSpace(env))
        {
            return File.Exists(env) ? Path.GetFullPath(env) : null;
        }

        var exeName = OperatingSystem.IsWindows() ? "modbridge-bridge.exe" : "modbridge-bridge";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; dir is not null && depth < 12; depth++, dir = dir.Parent)
        {
            if (!Directory.Exists(Path.Combine(dir.FullName, "bridge")) || !Directory.Exists(Path.Combine(dir.FullName, "proto")))
            {
                continue;
            }

            foreach (var profile in new[] { "debug", "release" })
            {
                var candidate = Path.Combine(dir.FullName, "bridge", "target", profile, exeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        return null;
    }
}
