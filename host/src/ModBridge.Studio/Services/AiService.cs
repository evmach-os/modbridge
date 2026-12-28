using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using ModBridge.Ai;
using ModBridge.Llm;
using ModBridge.Runtime;
using ModBridge.Scripting;
using ModBridge.Studio.Rpc;
using ModBridge.Studio.Settings;

namespace ModBridge.Studio.Services;

/// <summary>
/// IA local no app (IA-CONTRACTS §5 e §6): o <see cref="AiStatusMonitor"/> (status do motor-llm para a bandeja e o
/// Studio), o caminho do <c>MotorLLM.exe</c> (detectado pelo processo e guardado em
/// <see cref="StudioSettings.MotorLlmPath"/>), abrir o motor, carregar/descarregar modelos (com progresso) e o rastro
/// das chamadas (<see cref="AiTrace.Recorded"/>). Vive enquanto o app vive (janela aberta ou só na bandeja), como o
/// <see cref="RuntimeService"/>. Eventos saem de threads do pool: quem mexe em UI deve levar para o Dispatcher.
/// </summary>
internal sealed class AiService : IAsyncDisposable
{
    /// <summary>Os processos do motor-llm abertos (<c>MotorLLM.exe</c>, ou o nome antigo).</summary>
    private static Process[] MotorProcesses() =>
        [.. MotorLocator.FileNames.SelectMany(name => Process.GetProcessesByName(Path.GetFileNameWithoutExtension(name)))];

    /// <summary>De quanto em quanto tempo o caminho do motor é conferido pelo processo (com o motor no ar).</summary>
    private static readonly TimeSpan s_rescanInterval = TimeSpan.FromMinutes(5);

    private readonly SettingsStore _settings;
    private readonly AiStatusMonitor _monitor;
    private readonly object _lock = new();

    // Protegidos por _lock.
    private DateTime _lastScan = DateTime.MinValue;
    private bool? _lastAvailable;
    private bool _started;
    private bool _disposed;

    public AiService(SettingsStore settings)
    {
        _settings = settings;
        _monitor = new AiStatusMonitor(new AiStatusMonitorOptions { Enabled = settings.Current.AiEnabled });
        _monitor.Changed += OnMonitorChanged;

        // Modelo de IA padrão do ModBridge: vale para o processo antes de qualquer projeto rodar.
        StudioAiDefaults.Apply(settings.Current);
    }

    /// <summary>O status mudou (motor, modelos, fila) ou uma preferência da IA mudou.</summary>
    public event Action<AiStatus>? StatusChanged;

    /// <summary>Progresso do carregamento de um modelo pedido pelo Studio.</summary>
    public event Action<AiLoadProgressDto>? LoadProgress;

    /// <summary>Uma chamada à IA terminou (scripts do Studio ou do projeto ativo, teste de perfil).</summary>
    public event Action<AiCallRecord>? CallRecorded;

    /// <summary>Linha de log (categoria <c>ia</c>): nível, categoria, mensagem.</summary>
    public event Action<ScriptLogLevel, string, string>? LogWritten;

    /// <summary>Janela fechada: consulta o motor bem menos; ao voltar, atualiza na hora.</summary>
    public void SetQuiet(bool quiet) => _monitor.Quiet = quiet;

    /// <summary>Último status do monitor.</summary>
    public AiStatus Status => _monitor.Current;

    /// <summary>IA ligada nas configurações (<see cref="StudioSettings.AiEnabled"/>).</summary>
    public bool Enabled => _settings.Current.AiEnabled;

    // ------------------------------------------------------------------ início / fim

    /// <summary>Primeira consulta ao motor, rastro e, se configurado, abre o motor junto com o app. Nunca lança.</summary>
    public async Task StartAsync()
    {
        lock (_lock)
        {
            if (_started || _disposed)
            {
                return;
            }

            _started = true;
        }

        AiTrace.Recorded += OnTraceRecorded;
        try
        {
            await _monitor.StartAsync();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("iniciar o monitor da IA", ex);
        }

        var settings = _settings.Current;
        if (settings.AiEnabled && settings.StartMotorWithStudio && !_monitor.Current.Available)
        {
            StartMotorCore(automatic: true);
        }

        RaiseStatus(_monitor.Current);
    }

    public async ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        AiTrace.Recorded -= OnTraceRecorded;
        _monitor.Changed -= OnMonitorChanged;
        try
        {
            await _monitor.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("parar o monitor da IA", ex);
        }
    }

    /// <summary>
    /// As configurações da IA mudaram (<c>aiEnabled</c>, <c>motorLlmPath</c>, <c>startMotorWithStudio</c>,
    /// <c>aiDefaultModel</c>).
    /// </summary>
    public void ApplySettings()
    {
        var settings = _settings.Current;
        if (StudioAiDefaults.Apply(settings))
        {
            WriteLog(
                ScriptLogLevel.Info,
                AiMotors.DefaultModel is { } model
                    ? $"Modelo de IA padrão do ModBridge: {model} (perfis sem modelo e opções \"Modelo de IA\" no padrão; vale no próximo pedido, também nos projetos rodando)."
                    : "Modelo de IA padrão do ModBridge: o padrão do motor-llm.");
        }

        var wasEnabled = _monitor.Enabled;
        _monitor.Enabled = settings.AiEnabled;
        if (settings.AiEnabled && !wasEnabled)
        {
            WriteLog(ScriptLogLevel.Info, "IA local ligada: consultando o motor-llm.");
            _ = RefreshQuietlyAsync();
        }
        else if (!settings.AiEnabled && wasEnabled)
        {
            WriteLog(ScriptLogLevel.Info, "IA local desligada: o ModBridge não consulta mais o motor-llm (os scripts ainda podem usá-lo).");
        }

        RaiseStatus(_monitor.Current);
    }

    // ------------------------------------------------------------------ status

    /// <summary>Status para o front-end (com o caminho do motor e se dá para abri-lo).</summary>
    public AiStatusDto GetStatus() => ToDto(_monitor.Current);

    /// <summary>Consulta o motor agora.</summary>
    public async Task<AiStatusDto> RefreshAsync(CancellationToken ct)
    {
        await _monitor.RefreshAsync(ct);
        return GetStatus();
    }

    /// <summary><see cref="AiStatus"/> → DTO (camelCase), com o caminho do motor e as preferências da IA.</summary>
    public AiStatusDto ToDto(AiStatus s)
    {
        var settings = _settings.Current;
        var path = KnownMotorPath(settings);
        return new AiStatusDto(
            s.Enabled,
            s.Available,
            s.Address,
            s.MotorVersion,
            s.DefaultModel,
            s.Models.Select(ToModelDto).ToList(),
            s.Gpus.Select(g => new AiGpuDto(g.Index, g.Name, g.VramTotal, g.VramFree)).ToList(),
            s.Sessions,
            s.Queued,
            s.Summary,
            path,
            !s.Available && path is not null,
            settings.StartMotorWithStudio);
    }

    private static AiModelDto ToModelDto(LlmModel m) => new(
        m.Name,
        m.State,
        m.Device,
        m.IsDefault,
        m.Image,
        m.Json,
        m.Tools,
        m.Thinking,
        m.Audio,
        m.Video,
        m.IsReady,
        m.IsLoading,
        m.Progress,
        m.BytesVram,
        m.BytesRam,
        string.IsNullOrWhiteSpace(m.Error) ? null : m.Error,
        m.IsOnline,
        m.Provider ?? string.Empty);

    // ------------------------------------------------------------------ modelos online (consentimento no motor)

    /// <summary>Quem registra o aceite no motor (ele guarda como <c>grpc:modbridge-studio</c>).</summary>
    public const string ConsentOrigin = "modbridge-studio";

    /// <summary>
    /// O consentimento dos modelos online (com o texto do aceite) e os provedores, perguntados ao MOTOR — a fonte única:
    /// o Studio não guarda o aceite. Motor fechado, IA desligada ou motor sem modelos online: <c>Supported</c> falso e
    /// <c>Error</c> com o motivo (nunca lança).
    /// </summary>
    public async Task<AiOnlineStatusDto> GetOnlineAsync(CancellationToken ct)
    {
        if (!_settings.Current.AiEnabled)
        {
            return OnlineUnavailable("A IA local está desligada (Configurações → IA local).");
        }

        try
        {
            var status = await Task.Run(() => AiMotors.Get(null).GetOnlineStatusAsync(ct), ct);
            return status.Supported
                ? ToOnlineDto(status)
                : OnlineUnavailable("Este motor-llm não tem modelos online (atualize o MotorLLM).");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OnlineUnavailable(DescribeMotorError(ex, "O motor não informou os modelos online"));
        }
    }

    /// <summary>
    /// Registra NO MOTOR que o usuário aceitou o envio de dados para fora (depois de ler o texto da versão
    /// <paramref name="textVersion"/>, vindo de <see cref="GetOnlineAsync"/>). Vale para todos os programas conectados.
    /// </summary>
    public Task<AiOnlineStatusDto> AcceptOnlineAsync(uint textVersion, CancellationToken ct)
    {
        if (textVersion == 0)
        {
            throw new StudioException("Versão do texto do aceite inválida: abra o aceite de novo.");
        }

        return DecideOnlineAsync(
            motor => motor.AcceptOnlineConsentAsync(textVersion, ConsentOrigin, ct),
            "aceitar os modelos online",
            $"Modelos online aceitos no motor-llm (texto versão {textVersion}): os modelos online podem ser usados — os dados desses pedidos saem do computador.");
    }

    /// <summary>Revoga NO MOTOR o aceite: os pedidos online param na hora e o padrão online do motor volta para o local.</summary>
    public Task<AiOnlineStatusDto> RevokeOnlineAsync(CancellationToken ct) =>
        DecideOnlineAsync(
            motor => motor.RevokeOnlineConsentAsync(ConsentOrigin, ct),
            "revogar os modelos online",
            "Aceite dos modelos online revogado no motor-llm: nada mais sai do computador; perfis online passam para a reserva.");

    private async Task<AiOnlineStatusDto> DecideOnlineAsync(Func<MotorLlmClient, Task<LlmOnlineStatus>> decide, string what, string done)
    {
        EnsureEnabled();
        LlmOnlineStatus status;
        try
        {
            status = await Task.Run(() => decide(AiMotors.Get(null)));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var message = DescribeMotorError(ex, $"Não foi possível {what}");
            WriteLog(ScriptLogLevel.Error, message);
            throw new StudioException(message);
        }

        WriteLog(ScriptLogLevel.Info, done);
        // a lista de modelos muda (os online aparecem/somem): o status sai de novo para a barra e o diálogo
        _ = RefreshQuietlyAsync();
        return ToOnlineDto(status);
    }

    private static AiOnlineStatusDto ToOnlineDto(LlmOnlineStatus s) => new(
        s.Supported,
        s.Consent.Accepted,
        s.Consent.AcceptedAt?.ToUnixTimeMilliseconds(),
        string.IsNullOrWhiteSpace(s.Consent.AcceptedBy) ? null : s.Consent.AcceptedBy,
        s.Consent.RevokedAt?.ToUnixTimeMilliseconds(),
        s.Consent.TextVersion,
        s.Consent.Title ?? string.Empty,
        s.Consent.Text ?? string.Empty,
        s.Providers.Select(p => new AiOnlineProviderDto(p.Id, p.Name, p.HasKey, p.Recommended.ToList())).ToList());

    private static AiOnlineStatusDto OnlineUnavailable(string error) =>
        new(false, false, null, null, null, 0, string.Empty, string.Empty, [], error);

    // ------------------------------------------------------------------ modelos

    /// <summary>Carrega um modelo no motor (até ficar pronto), avisando o progresso por <see cref="LoadProgress"/>.</summary>
    public async Task<AiStatusDto> LoadModelAsync(string model, string? device, string? residency, CancellationToken ct)
    {
        model = (model ?? string.Empty).Trim();
        if (model.Length == 0)
        {
            throw new StudioException("Informe o modelo a carregar.");
        }

        EnsureEnabled();
        var where = string.IsNullOrWhiteSpace(device) ? null : device.Trim();
        var mode = ParseResidency(residency);
        var motor = AiMotors.Get(null);
        WriteLog(ScriptLogLevel.Info, $"Carregando {model}{(where is null ? string.Empty : " em " + where)}...");
        RaiseLoadProgress(new AiLoadProgressDto(model, "pedido", 0));
        var progress = new CallbackProgress<LlmLoadProgress>(p =>
            RaiseLoadProgress(new AiLoadProgressDto(model, p.Stage ?? string.Empty, p.Progress)));
        try
        {
            await Task.Run(() => motor.LoadModelAsync(model, where, mode, progress, ct), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            RaiseLoadProgress(new AiLoadProgressDto(model, "cancelado", 0, Done: true, Error: "Cancelado."));
            throw;
        }
        catch (Exception ex)
        {
            var message = DescribeMotorError(ex, $"O motor não carregou {model}");
            RaiseLoadProgress(new AiLoadProgressDto(model, "erro", 0, Done: true, Error: message));
            WriteLog(ScriptLogLevel.Error, message);
            _ = RefreshQuietlyAsync();
            throw new StudioException(message);
        }

        RaiseLoadProgress(new AiLoadProgressDto(model, "pronto", 1, Done: true));
        WriteLog(ScriptLogLevel.Info, $"{model} carregado.");
        return await RefreshAsync(CancellationToken.None);
    }

    /// <summary>Descarrega um modelo do motor (libera VRAM/RAM).</summary>
    public async Task<AiStatusDto> UnloadModelAsync(string model, CancellationToken ct)
    {
        model = (model ?? string.Empty).Trim();
        if (model.Length == 0)
        {
            throw new StudioException("Informe o modelo a descarregar.");
        }

        EnsureEnabled();
        var motor = AiMotors.Get(null);
        try
        {
            await Task.Run(() => motor.UnloadModelAsync(model, ct), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var message = DescribeMotorError(ex, $"O motor não descarregou {model}");
            WriteLog(ScriptLogLevel.Error, message);
            throw new StudioException(message);
        }

        WriteLog(ScriptLogLevel.Info, $"{model} descarregado.");
        return await RefreshAsync(CancellationToken.None);
    }

    private void EnsureEnabled()
    {
        if (!_settings.Current.AiEnabled)
        {
            throw new StudioException("A IA local está desligada (Configurações → IA local): ligue-a para gerenciar os modelos.");
        }
    }

    private static string DescribeMotorError(Exception ex, string prefix) => ex switch
    {
        LlmUnavailableException => "O motor-llm está fechado. Abra-o (\"Abrir motor-llm\") e tente de novo.",
        _ => $"{prefix}: {JsonRpcHost.Describe(ex)}",
    };

    private static LlmResidency ParseResidency(string? text) => (text ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "" or "default" or "padrao" or "padrão" => LlmResidency.Default,
        "disk" or "disco" => LlmResidency.Disk,
        "ram" => LlmResidency.Ram,
        "vram" => LlmResidency.Vram,
        _ => throw new StudioException($"Residência desconhecida: {text}. Use default, disk, ram ou vram."),
    };

    // ------------------------------------------------------------------ processo do motor

    /// <summary>Abre o <c>MotorLLM.exe</c> do caminho configurado/detectado (botão, bandeja).</summary>
    public AiStartMotorResultDto StartMotor() => StartMotorCore(automatic: false);

    private AiStartMotorResultDto StartMotorCore(bool automatic)
    {
        if (_monitor.Current.Available)
        {
            return new AiStartMotorResultDto(false, "O motor-llm já está aberto.");
        }

        if (IsMotorProcessRunning())
        {
            return new AiStartMotorResultDto(false, "O motor-llm já está rodando (ainda iniciando?): aguarde alguns segundos.");
        }

        var path = KnownMotorPath(_settings.Current);
        if (path is null)
        {
            var unknown = "Não sei onde está o motor-llm: abra o MotorLLM.exe uma vez (o ModBridge guarda o caminho) "
                          + "ou informe o caminho em Configurações → IA local.";
            if (!automatic)
            {
                WriteLog(ScriptLogLevel.Warning, unknown);
            }

            return new AiStartMotorResultDto(false, unknown);
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty,
            });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            var failed = $"Não foi possível abrir o motor-llm ({path}): {ex.Message}";
            WriteLog(ScriptLogLevel.Error, failed);
            return new AiStartMotorResultDto(false, failed);
        }

        WriteLog(ScriptLogLevel.Info, automatic
            ? $"Abrindo o motor-llm junto com o ModBridge ({path})."
            : $"Abrindo o motor-llm ({path}).");
        _ = WatchStartAsync();
        return new AiStartMotorResultDto(true, "Abrindo o motor-llm: ele aparece como pronto em alguns segundos.");
    }

    /// <summary>Depois de abrir o motor: consulta algumas vezes para o status mudar logo.</summary>
    private async Task WatchStartAsync()
    {
        foreach (var delay in new[] { 1500, 3000, 5000, 10000 })
        {
            try
            {
                await Task.Delay(delay);
                await _monitor.RefreshAsync();
                if (_monitor.Current.Available)
                {
                    return;
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("consultar o motor depois de abrir", ex);
            }
        }
    }

    /// <summary>Caminho do motor nas configurações, ou o que veio ao lado do ModBridge.exe.</summary>
    private static string? KnownMotorPath(StudioSettings settings) =>
        MotorLocator.Find(settings.MotorLlmPath, Environment.ProcessPath);

    private static bool IsMotorProcessRunning()
    {
        Process[] processes;
        try
        {
            processes = MotorProcesses();
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        foreach (var p in processes)
        {
            p.Dispose();
        }

        return processes.Length > 0;
    }

    /// <summary>Caminho do <c>MotorLLM.exe</c> rodando agora (nulo = não está rodando ou sem acesso).</summary>
    internal static string? FindRunningMotorPath()
    {
        Process[] processes;
        try
        {
            processes = MotorProcesses();
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        try
        {
            foreach (var process in processes)
            {
                string? file = null;
                try
                {
                    file = process.MainModule?.FileName;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // Processo elevado ou de outra arquitetura: tenta pelo nome da imagem (acesso limitado basta).
                    file = QueryImagePath(process);
                }

                if (!string.IsNullOrWhiteSpace(file) && File.Exists(file))
                {
                    return Path.GetFullPath(file);
                }
            }
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }

        return null;
    }

    /// <summary>Motor no ar: guarda o caminho do executável (se mudou), no máximo a cada 5 min.</summary>
    private void RememberMotorPath()
    {
        var settings = _settings.Current;
        var known = KnownMotorPath(settings);
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            if (known is not null && now - _lastScan < s_rescanInterval)
            {
                return;
            }

            _lastScan = now;
        }

        string? found;
        try
        {
            found = FindRunningMotorPath();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("procurar o processo do motor-llm", ex);
            return;
        }

        if (found is null || PathUtil.SamePath(found, known))
        {
            return;
        }

        _settings.Update(s => s.MotorLlmPath = found);
        WriteLog(ScriptLogLevel.Info, $"Motor-llm encontrado em {found} (guardado para \"Abrir motor-llm\").");
        RaiseStatus(_monitor.Current);
    }

    private static string? QueryImagePath(Process process)
    {
        const uint ProcessQueryLimitedInformation = 0x1000;
        IntPtr handle;
        try
        {
            handle = OpenProcess(ProcessQueryLimitedInformation, false, process.Id);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new char[1024];
            var size = buffer.Length;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? new string(buffer, 0, size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, [Out] char[] exeName, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    // ------------------------------------------------------------------ eventos

    private void OnMonitorChanged(object? sender, AiStatus status)
    {
        bool? previous;
        lock (_lock)
        {
            previous = _lastAvailable;
            _lastAvailable = status.Enabled ? status.Available : null;
        }

        if (status.Enabled && previous is not null && previous != status.Available)
        {
            WriteLog(ScriptLogLevel.Info, status.Available
                ? $"Motor-llm aberto{(status.MotorVersion is null ? string.Empty : " (versão " + status.MotorVersion + ")")}: {status.Summary}"
                : "Motor-llm fechado: os scripts usam a reserva (Fallback / ...OrDefault) até ele voltar.");
        }

        if (status.Available)
        {
            // Fora da thread do monitor: listar processos pode demorar um pouco.
            _ = Task.Run(RememberMotorPath);
        }

        RaiseStatus(status);
    }

    private void OnTraceRecorded(AiCallRecord record)
    {
        try
        {
            CallRecorded?.Invoke(record);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("CallRecorded", ex);
        }
    }

    private async Task RefreshQuietlyAsync()
    {
        try
        {
            await _monitor.RefreshAsync();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("consultar o motor-llm", ex);
        }
    }

    private void RaiseStatus(AiStatus status)
    {
        try
        {
            StatusChanged?.Invoke(status);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("StatusChanged (IA)", ex);
        }
    }

    private void RaiseLoadProgress(AiLoadProgressDto progress)
    {
        try
        {
            LoadProgress?.Invoke(progress);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("LoadProgress", ex);
        }
    }

    private void WriteLog(ScriptLogLevel level, string message)
    {
        try
        {
            LogWritten?.Invoke(level, "ia", message);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("LogWritten (IA)", ex);
        }
    }

    /// <summary><see cref="IProgress{T}"/> que chama na hora, na thread de quem informa (sem SynchronizationContext).</summary>
    private sealed class CallbackProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value)
        {
            try
            {
                report(value);
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("progresso do carregamento", ex);
            }
        }
    }
}
