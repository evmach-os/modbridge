using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ModBridge.Sdk;

namespace ModBridge.Runtime;

/// <summary>Estado do bridge supervisionado.</summary>
public enum BridgeState
{
    /// <summary>Parado (nunca iniciado ou <see cref="BridgeSupervisor.StopAsync"/>).</summary>
    Stopped,

    /// <summary>Iniciando (procurando bridge existente, abrindo o processo, esperando <c>MODBRIDGE_READY</c>).</summary>
    Starting,

    /// <summary>Processo filho rodando e pronto.</summary>
    Running,

    /// <summary>Usando um bridge que já estava rodando (não é dono do processo).</summary>
    Attached,

    /// <summary>O bridge caiu (ou não ficou pronto); pode reiniciar sozinho.</summary>
    Crashed,

    /// <summary>Falha definitiva (executável não encontrado, reinícios demais).</summary>
    Failed,
}

/// <summary>Opções do <see cref="BridgeSupervisor"/>.</summary>
public sealed class BridgeSupervisorOptions
{
    /// <summary>Caminho explícito do <c>modbridge-bridge.exe</c> (nulo = <see cref="BridgeLocator.FindBridgeExe"/>).</summary>
    public string? ExecutablePath { get; set; }

    /// <summary>Argumentos do bridge. O consentimento do gamepad é pela GUI, por isso <c>--no-prompt</c>.</summary>
    public IReadOnlyList<string> Arguments { get; set; } = ["--no-prompt"];

    /// <summary>Reinicia o bridge se ele cair.</summary>
    public bool RestartOnCrash { get; set; } = true;

    /// <summary>Espera antes de reiniciar.</summary>
    public TimeSpan RestartDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Máximo de reinícios num minuto; passou disso, fica <see cref="BridgeState.Failed"/> (≤ 0 = sem limite).</summary>
    public int MaxRestartsPerMinute { get; set; } = 5;

    /// <summary>Tempo máximo até a linha <c>MODBRIDGE_READY</c>.</summary>
    public TimeSpan ReadyTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Se já houver um bridge respondendo no pipe (ou TCP) dos argumentos, só se anexa a ele.</summary>
    public bool AttachToExisting { get; set; } = true;

    /// <summary>Intervalo do ping de saúde no modo anexado.</summary>
    public TimeSpan AttachedHealthInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Variáveis de ambiente extras do processo filho (valor nulo = remove a variável).</summary>
    public IDictionary<string, string?> EnvironmentVariables { get; } =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Uma linha de log do bridge (stdout/stderr) ou do próprio supervisor (prefixo <c>[supervisor]</c>).</summary>
/// <param name="Time">Quando chegou.</param>
/// <param name="Text">Texto (sem códigos de cor ANSI).</param>
/// <param name="IsError">Veio do stderr (ou é um erro do supervisor).</param>
public sealed record BridgeLogLine(DateTimeOffset Time, string Text, bool IsError);

/// <summary>
/// Inicia o bridge como processo filho (Job Object: morre junto com o app), espera <c>MODBRIDGE_READY</c>,
/// reinicia se cair. Se já houver um bridge respondendo no pipe padrão (ou no dos argumentos), só se anexa a
/// ele (<see cref="BridgeState.Attached"/>, não inicia outro). Eventos são disparados na thread do supervisor.
/// </summary>
public sealed partial class BridgeSupervisor : IAsyncDisposable
{
    private const string SupervisorPrefix = "[supervisor] ";
    private const int RecentCapacity = 300;

    private static readonly UTF8Encoding s_utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly BridgeSupervisorOptions _options;
    private readonly object _gate = new();
    private readonly Queue<DateTime> _restarts = new();
    private readonly ConcurrentQueue<string> _recent = new();

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private TaskCompletionSource? _firstAttempt;
    private JobObject? _job;
    private volatile Process? _process;
    private volatile string? _controlAddress;
    private volatile string? _gameLinkAddress;
    private volatile bool _ownsProcess;
    private int _state = (int)BridgeState.Stopped;
    private int _restartCount;
    private int _disposed;

    /// <summary>Cria o supervisor (não inicia nada até <see cref="StartAsync"/>).</summary>
    public BridgeSupervisor(BridgeSupervisorOptions? options = null)
    {
        _options = options ?? new BridgeSupervisorOptions();
    }

    /// <summary>Estado atual.</summary>
    public BridgeState State => (BridgeState)Volatile.Read(ref _state);

    /// <summary>O processo do bridge é nosso (iniciado por este supervisor)?</summary>
    public bool OwnsProcess => _ownsProcess;

    /// <summary>Endereço do Control API em uso (ex.: <c>pipe://modbridge-control</c>); nulo enquanto não houver.</summary>
    public string? ControlAddress => _controlAddress;

    /// <summary>Endereço do Game Link (<c>host:porta</c>) informado pelo bridge; nulo no modo anexado.</summary>
    public string? GameLinkAddress => _gameLinkAddress;

    /// <summary>Mudou o estado.</summary>
    public event EventHandler<BridgeState>? StateChanged;

    /// <summary>Linha do stdout/stderr do bridge (ou mensagem do supervisor).</summary>
    public event EventHandler<BridgeLogLine>? Log;

    /// <summary>PID do processo filho atual (nulo se não houver).</summary>
    internal int? ProcessId
    {
        get
        {
            var p = _process;
            try
            {
                return p is not null && !p.HasExited ? p.Id : null;
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                return null;
            }
        }
    }

    /// <summary>Quantos reinícios já foram feitos desde o último <see cref="StartAsync"/>.</summary>
    internal int RestartCount => Volatile.Read(ref _restartCount);

    /// <summary>Últimas linhas de log (diagnóstico).</summary>
    internal string RecentOutput => string.Join(Environment.NewLine, _recent);

    /// <summary>
    /// Inicia a supervisão e espera a primeira tentativa terminar (<see cref="BridgeState.Running"/>,
    /// <see cref="BridgeState.Attached"/>, <see cref="BridgeState.Crashed"/> — reiniciando sozinho — ou
    /// <see cref="BridgeState.Failed"/>). Não lança por falha do bridge: veja <see cref="State"/> e <see cref="Log"/>.
    /// Chamar de novo com a supervisão ativa só espera a primeira tentativa.
    /// </summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        Task first;
        lock (_gate)
        {
            if (_loop is { IsCompleted: false } && _firstAttempt is not null)
            {
                first = _firstAttempt.Task;
            }
            else
            {
                _cts?.Dispose();
                _cts = new CancellationTokenSource();
                _firstAttempt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _restarts.Clear();
                Volatile.Write(ref _restartCount, 0);
                var token = _cts.Token;
                _loop = Task.Run(() => SuperviseAsync(token), CancellationToken.None);
                first = _firstAttempt.Task;
            }
        }

        await first.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Para a supervisão. Só encerra o processo se <see cref="OwnsProcess"/>; no modo anexado só se desliga.</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        Task? loop;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            loop = _loop;
            cts = _cts;
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (loop is not null)
        {
            await loop.WaitAsync(ct).ConfigureAwait(false);
        }

        _ownsProcess = false;
        _controlAddress = null;
        _gameLinkAddress = null;
        SetState(BridgeState.Stopped);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Emit(SupervisorPrefix + "erro ao parar: " + ex.Message, isError: true);
        }

        _job?.Dispose();
        _job = null;
        lock (_gate)
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    // ------------------------------------------------------------------
    // Laço de supervisão
    // ------------------------------------------------------------------

    private async Task SuperviseAsync(CancellationToken token)
    {
        try
        {
            await SuperviseCoreAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Error($"falha inesperada no supervisor: {ex}");
            SetState(BridgeState.Failed);
        }
        finally
        {
            SignalFirst();
        }
    }

    private async Task SuperviseCoreAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            SetState(BridgeState.Starting);

            if (_options.AttachToExisting)
            {
                var existing = await ProbeExistingAsync(token).ConfigureAwait(false);
                if (existing is not null)
                {
                    _ownsProcess = false;
                    _controlAddress = existing;
                    _gameLinkAddress = null;
                    Info($"já existe um bridge respondendo em {existing}: usando esse (sem iniciar outro).");
                    SetState(BridgeState.Attached);
                    SignalFirst();

                    await MonitorAttachedAsync(existing, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();

                    Error($"o bridge em {existing} parou de responder.");
                    _controlAddress = null;
                    SetState(BridgeState.Crashed);
                    if (!_options.RestartOnCrash)
                    {
                        return;
                    }

                    await Task.Delay(ClampDelay(_options.RestartDelay), token).ConfigureAwait(false);
                    continue;
                }
            }

            var exe = BridgeLocator.FindBridgeExe(_options.ExecutablePath);
            if (exe is null)
            {
                Error(string.IsNullOrWhiteSpace(_options.ExecutablePath)
                    ? $"{BridgeLocator.BridgeExeName} não encontrado (procurado em {BridgeLocator.BridgeExeEnvironmentVariable}, " +
                      $"{Path.Combine(AppContext.BaseDirectory, "bridge")} e bridge/target/ do repositório)."
                    : $"{BridgeLocator.BridgeExeName} não encontrado em {_options.ExecutablePath}.");
                SetState(BridgeState.Failed);
                return;
            }

            await RunOnceAsync(exe, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            SetState(BridgeState.Crashed);
            SignalFirst();
            if (!_options.RestartOnCrash)
            {
                return;
            }

            if (!TryRegisterRestart())
            {
                Error($"o bridge caiu {_options.MaxRestartsPerMinute} vezes em um minuto; não vou reiniciar de novo " +
                      "(veja o log; inicie de novo pelo Studio).");
                SetState(BridgeState.Failed);
                return;
            }

            var delay = ClampDelay(_options.RestartDelay);
            Info($"reiniciando o bridge em {delay.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)} s...");
            await Task.Delay(delay, token).ConfigureAwait(false);
        }
    }

    /// <summary>Roda o bridge uma vez: inicia, espera ficar pronto e depois espera sair (ou o cancelamento).</summary>
    private async Task RunOnceAsync(string exe, CancellationToken token)
    {
        var ready = new TaskCompletionSource<BridgeReadyLine>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = s_utf8,
            StandardErrorEncoding = s_utf8,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory,
        };
        foreach (var arg in _options.Arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        foreach (var (key, value) in _options.EnvironmentVariables)
        {
            if (value is null)
            {
                psi.Environment.Remove(key);
            }
            else
            {
                psi.Environment[key] = value;
            }
        }

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            if (!ready.Task.IsCompleted && BridgeReadyLine.TryParse(e.Data, out var line))
            {
                ready.TrySetResult(line);
            }

            Emit(e.Data, isError: false);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                Emit(e.Data, isError: true);
            }
        };
        process.Exited += (_, _) => exited.TrySetResult();

        Info($"iniciando {exe} {string.Join(' ', _options.Arguments)}".TrimEnd());
        try
        {
            if (!process.Start())
            {
                Error($"não foi possível iniciar {exe}.");
                return;
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            Error($"não foi possível iniciar {exe}: {ex.Message}");
            return;
        }

        _process = process;
        _ownsProcess = true;
        AttachToJob(process);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            var timeout = Task.Delay(ClampTimeout(_options.ReadyTimeout), token);
            var first = await Task.WhenAny(ready.Task, exited.Task, timeout).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            if (first == ready.Task)
            {
                var info = await ready.Task.ConfigureAwait(false);
                _controlAddress = info.ControlAddress;
                _gameLinkAddress = info.GameLink;
                Info($"bridge pronto (PID {SafeId(process)}): controle {info.ControlAddress ?? "-"}, game link {info.GameLink ?? "-"}.");
                SetState(BridgeState.Running);
                SignalFirst();

                await exited.Task.WaitAsync(token).ConfigureAwait(false);
                // O endereço deixa de valer até o próximo MODBRIDGE_READY (quem lê ControlAddress
                // não deve tentar conectar num bridge morto).
                _controlAddress = null;
                _gameLinkAddress = null;
                await DrainAsync(process).ConfigureAwait(false);
                Error($"o bridge saiu (código {SafeExitCode(process)}).");
            }
            else if (first == exited.Task)
            {
                await DrainAsync(process).ConfigureAwait(false);
                Error($"o bridge saiu antes de ficar pronto (código {SafeExitCode(process)}).");
            }
            else
            {
                Error($"o bridge não escreveu {BridgeReadyLine.Prefix} em " +
                      $"{ClampTimeout(_options.ReadyTimeout).TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} s; encerrando o processo.");
            }
        }
        finally
        {
            if (!SafeHasExited(process))
            {
                Kill(process);
                await DrainAsync(process).ConfigureAwait(false);
            }

            _process = null;
        }
    }

    /// <summary>Procura um bridge já respondendo no endereço que o filho usaria. Nulo = nenhum.</summary>
    private async Task<string?> ProbeExistingAsync(CancellationToken token)
    {
        var address = ProbeAddress(_options.Arguments);
        if (address is null)
        {
            return null;
        }

        try
        {
            var options = new ModBridgeClientOptions
            {
                Address = address,
                ConnectTimeout = TimeSpan.FromMilliseconds(1500),
                PipeConnectTimeout = TimeSpan.FromMilliseconds(400),
                DefaultCallTimeout = TimeSpan.FromSeconds(2),
            };
            await using var client = await ModBridgeClient.ConnectAsync(options, token).ConfigureAwait(false);
            return client.Address.ToString();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Modo anexado: pinga o bridge externo até falhar duas vezes seguidas (ou cancelar).</summary>
    private async Task MonitorAttachedAsync(string address, CancellationToken token)
    {
        await using var client = ModBridgeClient.Create(
            Sdk.ControlAddress.Parse(address),
            new ModBridgeClientOptions
            {
                ConnectTimeout = TimeSpan.FromSeconds(2),
                PipeConnectTimeout = TimeSpan.FromMilliseconds(500),
                DefaultCallTimeout = TimeSpan.FromSeconds(3),
            });
        var interval = ClampDelay(_options.AttachedHealthInterval);
        if (interval <= TimeSpan.Zero)
        {
            interval = TimeSpan.FromSeconds(5);
        }

        var failures = 0;
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(interval, token).ConfigureAwait(false);
            try
            {
                await client.PingAsync(null, token).ConfigureAwait(false);
                failures = 0;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                if (++failures >= 2)
                {
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Endereço a sondar para o modo anexado, tirado dos argumentos do bridge: <c>--control-pipe</c> (padrão
    /// <c>modbridge-control</c>) ou, com <c>--no-control-pipe</c>, <c>--control-tcp</c> (padrão
    /// <c>127.0.0.1:47900</c>; porta 0 = nada a sondar).
    /// </summary>
    internal static string? ProbeAddress(IReadOnlyList<string> arguments)
    {
        var pipe = Sdk.ControlAddress.DefaultPipeName;
        var tcp = $"{Sdk.ControlAddress.DefaultTcpHost}:{Sdk.ControlAddress.DefaultTcpPort}";
        var noPipe = false;

        for (var i = 0; i < arguments.Count; i++)
        {
            var a = arguments[i];
            if (TryOption(arguments, ref i, a, "--control-pipe", out var p))
            {
                pipe = p;
            }
            else if (TryOption(arguments, ref i, a, "--control-tcp", out var t))
            {
                tcp = t;
            }
            else if (a == "--no-control-pipe")
            {
                noPipe = true;
            }
        }

        if (!noPipe && !string.IsNullOrWhiteSpace(pipe))
        {
            return $"pipe://{pipe.Trim()}";
        }

        if (string.IsNullOrWhiteSpace(tcp))
        {
            return null;
        }

        tcp = tcp.Trim();
        if (tcp.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase))
        {
            tcp = tcp["tcp://".Length..];
        }

        var colon = tcp.LastIndexOf(':');
        if (colon < 0
            || !int.TryParse(tcp[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port <= 0)
        {
            return null;
        }

        return $"tcp://{tcp}";
    }

    private static bool TryOption(IReadOnlyList<string> args, ref int i, string current, string name, out string value)
    {
        value = string.Empty;
        if (current == name)
        {
            if (i + 1 < args.Count)
            {
                value = args[++i];
                return true;
            }

            return false;
        }

        if (current.StartsWith(name + "=", StringComparison.Ordinal))
        {
            value = current[(name.Length + 1)..];
            return true;
        }

        return false;
    }

    // ------------------------------------------------------------------
    // Utilidades
    // ------------------------------------------------------------------

    private bool TryRegisterRestart()
    {
        var now = DateTime.UtcNow;
        while (_restarts.Count > 0 && now - _restarts.Peek() > TimeSpan.FromMinutes(1))
        {
            _restarts.Dequeue();
        }

        if (_options.MaxRestartsPerMinute > 0 && _restarts.Count >= _options.MaxRestartsPerMinute)
        {
            return false;
        }

        _restarts.Enqueue(now);
        Interlocked.Increment(ref _restartCount);
        return true;
    }

    private void AttachToJob(Process process)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            _job ??= JobObject.Create();
            _job.Assign(process);
            ProcessResponsiveness.Keep(process);
        }
        catch (Exception ex) when (ex is Win32Exception or PlatformNotSupportedException or InvalidOperationException
                                       or DllNotFoundException or EntryPointNotFoundException)
        {
            Warn($"não foi possível vincular o bridge ao app (Job Object): {ex.Message}. Ele ainda é encerrado ao parar.");
        }
    }

    private void SignalFirst() => _firstAttempt?.TrySetResult();

    private void SetState(BridgeState state)
    {
        var old = (BridgeState)Interlocked.Exchange(ref _state, (int)state);
        if (old == state)
        {
            return;
        }

        try
        {
            StateChanged?.Invoke(this, state);
        }
        catch (Exception ex)
        {
            // Um handler com erro não pode derrubar a supervisão.
            Emit(SupervisorPrefix + "erro num handler de StateChanged: " + ex.Message, isError: true);
        }
    }

    private void Info(string message) => Emit(SupervisorPrefix + message, isError: false);

    private void Warn(string message) => Emit(SupervisorPrefix + "aviso: " + message, isError: false);

    private void Error(string message) => Emit(SupervisorPrefix + message, isError: true);

    private void Emit(string text, bool isError)
    {
        var clean = AnsiRegex().Replace(text, string.Empty);
        _recent.Enqueue((isError ? "[err] " : "[out] ") + clean);
        while (_recent.Count > RecentCapacity && _recent.TryDequeue(out _))
        {
        }

        try
        {
            Log?.Invoke(this, new BridgeLogLine(DateTimeOffset.Now, clean, isError));
        }
        catch (Exception)
        {
            // Handler de log com erro: ignora (não há onde mais registrar).
        }
    }

    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.CultureInvariant)]
    private static partial Regex AnsiRegex();

    private static TimeSpan ClampDelay(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero : value;

    private static TimeSpan ClampTimeout(TimeSpan value) =>
        value <= TimeSpan.Zero || value == Timeout.InfiniteTimeSpan ? TimeSpan.FromSeconds(20) : value;

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException
                                       or AggregateException)
        {
        }
    }

    private static async Task DrainAsync(Process process)
    {
        // Espera a saída (e o fim do stdout/stderr assíncronos) por no máximo 5 s.
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or Win32Exception)
        {
        }
    }

    private static bool SafeHasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return true;
        }
    }

    private static string SafeExitCode(Process process)
    {
        try
        {
            return process.ExitCode.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return "?";
        }
    }

    private static string SafeId(Process process)
    {
        try
        {
            return process.Id.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            return "?";
        }
    }
}
