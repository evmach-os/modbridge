using ModBridge.Ai;
using ModBridge.Llm;

namespace ModBridge.Runtime;

/// <summary>Status da IA local (motor-llm) para a bandeja e o Studio.</summary>
/// <param name="Enabled">O monitor está ligado (desligado = nenhuma consulta ao motor).</param>
/// <param name="Available">O motor respondeu na última consulta.</param>
/// <param name="Address">Endereço do motor (<c>pipe://nome</c> ou <c>tcp://host:porta</c>), se conhecido.</param>
/// <param name="MotorVersion">Versão do motor-llm (só com o motor no ar).</param>
/// <param name="DefaultModel">Modelo padrão do motor (só com o motor no ar).</param>
/// <param name="Models">Modelos que o motor conhece (situação, dispositivo, o que aceitam).</param>
/// <param name="Gpus">Placas de vídeo vistas pelo motor (VRAM total/livre).</param>
/// <param name="Sessions">Sessões abertas no motor.</param>
/// <param name="Queued">Pedidos na fila do motor.</param>
/// <param name="Summary">Texto curto em pt-BR (uma linha da dica da bandeja), ex.: <c>"IA: motor-llm fechado"</c>.</param>
/// <param name="CheckedAt">Quando foi a última consulta (ou a última mudança de <paramref name="Enabled"/>).</param>
public sealed record AiStatus(
    bool Enabled,
    bool Available,
    string? Address,
    string? MotorVersion,
    string? DefaultModel,
    IReadOnlyList<LlmModel> Models,
    IReadOnlyList<LlmGpu> Gpus,
    int Sessions,
    int Queued,
    string Summary,
    DateTimeOffset CheckedAt)
{
    /// <summary>Texto do monitor desligado.</summary>
    public const string DisabledSummary = "IA: desligada";

    /// <summary>Texto do motor fora do ar.</summary>
    public const string ClosedSummary = "IA: motor-llm fechado";

    /// <summary>Status do monitor desligado (nenhuma consulta feita).</summary>
    public static AiStatus Disabled(string? address) =>
        new(false, false, address, null, null, Array.Empty<LlmModel>(), Array.Empty<LlmGpu>(), 0, 0, DisabledSummary, DateTimeOffset.Now);

    /// <summary>Status do motor fora do ar (pipe ausente, porta fechada, erro na consulta).</summary>
    public static AiStatus Closed(string? address) =>
        new(true, false, address, null, null, Array.Empty<LlmModel>(), Array.Empty<LlmGpu>(), 0, 0, ClosedSummary, DateTimeOffset.Now);
}

/// <summary>Opções do <see cref="AiStatusMonitor"/>.</summary>
public sealed class AiStatusMonitorOptions
{
    /// <summary>Endereço do motor (<c>pipe://nome</c> | <c>tcp://host:porta</c>); nulo = resolução padrão de <see cref="AiMotors"/>.</summary>
    public string? Address { get; set; }

    /// <summary>Intervalo entre as consultas (<c>Saude</c> do motor; barata). Enquanto um modelo carrega, no máximo 1 s.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Falso = nenhuma consulta ao motor (nem em segundo plano); o status fica "IA: desligada".</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Consulta o motor-llm (<see cref="MotorLlmClient.GetHealthAsync"/>) de tempos em tempos e publica um
/// <see cref="AiStatus"/>: motor no ar, modelos (carregando/prontos), placas e um resumo em pt-BR para a bandeja.
/// Motor fechado = <see cref="AiStatus.Available"/> falso (nunca lança). <see cref="Changed"/> só dispara quando algo
/// muda e sai de threads do pool. Desligado (<see cref="Enabled"/> falso): nenhuma consulta.
/// </summary>
public sealed class AiStatusMonitor : IAsyncDisposable
{
    /// <summary>Tempo máximo de uma consulta (motor travado não pode segurar o laço).</summary>
    private static readonly TimeSpan s_callTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Variação de VRAM livre ignorada ao comparar (outros programas mexem nela o tempo todo).</summary>
    private const ulong VramTolerance = 64UL * 1024 * 1024;

    private readonly AiStatusMonitorOptions _options;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);
    private readonly object _gate = new();

    private AiStatus _current;
    private MotorLlmClient? _motor;
    private CancellationTokenSource? _cts;
    private Task? _pollLoop;
    private volatile bool _enabled;
    private int _disposed;

    /// <summary>Monitor com as opções dadas (nulas = padrão: endereço automático, a cada 3 s, ligado).</summary>
    public AiStatusMonitor(AiStatusMonitorOptions? options = null)
    {
        _options = options ?? new AiStatusMonitorOptions();
        _enabled = _options.Enabled;
        _current = _enabled ? AiStatus.Closed(_options.Address) : AiStatus.Disabled(_options.Address);
    }

    private volatile bool _quiet;

    /// <summary>
    /// Ninguém olhando (janela fechada, só a bandeja): consulta bem menos. Ao voltar, atualiza na hora.
    /// </summary>
    public bool Quiet
    {
        get => _quiet;
        set
        {
            var woke = _quiet && !value;
            _quiet = value;
            if (woke)
            {
                Wake();
            }
        }
    }

    /// <summary>Último status calculado.</summary>
    public AiStatus Current => Volatile.Read(ref _current);

    /// <summary>O status mudou (motor abriu/fechou, modelo carregou/descarregou, progresso, fila...).</summary>
    public event EventHandler<AiStatus>? Changed;

    /// <summary>
    /// Liga/desliga as consultas. Desligar publica "IA: desligada" na hora e não consulta mais o motor; ligar acorda o
    /// laço para consultar já (sem o monitor rodando, o status novo vem no próximo <see cref="RefreshAsync"/>).
    /// </summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
            {
                return;
            }

            _enabled = value;
            if (!value)
            {
                Publish(AiStatus.Disabled(Current.Address ?? _options.Address));
            }
            else
            {
                // A próxima volta do laço consulta o motor (sem o laço: RefreshAsync).
                Wake();
            }
        }
    }

    /// <summary>Faz a primeira consulta (se ligado) e começa a vigiar em segundo plano.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        CancellationToken token;
        lock (_gate)
        {
            if (_cts is not null)
            {
                return;
            }

            _cts = new CancellationTokenSource();
            token = _cts.Token;
        }

        await RefreshCoreAsync(ct).ConfigureAwait(false);

        lock (_gate)
        {
            if (_cts is null || _cts.IsCancellationRequested)
            {
                return; // parado enquanto a primeira consulta rodava
            }

            _pollLoop = Task.Run(() => PollLoopAsync(token), CancellationToken.None);
        }
    }

    /// <summary>Consulta o motor agora (ex.: depois de carregar um modelo). Desligado: só republica "desligada".</summary>
    public Task RefreshAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return RefreshCoreAsync(ct);
    }

    /// <summary>Para de vigiar (o último <see cref="Current"/> continua disponível).</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        CancellationTokenSource? cts;
        Task? poll;
        lock (_gate)
        {
            cts = _cts;
            poll = _pollLoop;
            _cts = null;
            _pollLoop = null;
        }

        if (cts is null)
        {
            return;
        }

        cts.Cancel();
        try
        {
            await (poll ?? Task.CompletedTask).WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            cts.Dispose();
            DetachMotor();
        }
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
        catch (Exception)
        {
            // Descartando: nada a fazer.
        }
    }

    // ------------------------------------------------------------------
    // Laço
    // ------------------------------------------------------------------

    private async Task PollLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await _wake.WaitAsync(NextInterval(), token).ConfigureAwait(false);
                await RefreshCoreAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // O laço nunca para por erro: a próxima volta tenta de novo.
            }
        }
    }

    /// <summary>Intervalo da próxima consulta: mais curto enquanto algum modelo carrega (progresso na barra).</summary>
    private TimeSpan NextInterval()
    {
        var interval = _options.PollInterval > TimeSpan.Zero ? _options.PollInterval : TimeSpan.FromSeconds(3);
        if (_enabled && Current.Models.Any(m => m.IsLoading) && interval > TimeSpan.FromSeconds(1))
        {
            interval = TimeSpan.FromSeconds(1);
        }

        return _quiet ? interval * 10 : interval;
    }

    private void Wake()
    {
        if (_wake.CurrentCount == 0)
        {
            _wake.Release();
        }
    }

    private async Task RefreshCoreAsync(CancellationToken ct)
    {
        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_enabled)
            {
                Publish(AiStatus.Disabled(Current.Address ?? _options.Address));
                return;
            }

            var status = await QueryAsync(ct).ConfigureAwait(false);

            // Desligado enquanto a consulta rodava: vale o "desligada" (já publicado pelo Enabled).
            Publish(_enabled ? status : AiStatus.Disabled(status.Address ?? _options.Address));
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>Uma consulta ao motor; fora do ar (ou erro) = <see cref="AiStatus.Closed"/>.</summary>
    private async Task<AiStatus> QueryAsync(CancellationToken ct)
    {
        MotorLlmClient motor;
        try
        {
            motor = AttachMotor();
        }
        catch (Exception)
        {
            // Endereço inválido nas opções: nunca vai responder.
            return AiStatus.Closed(_options.Address);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(s_callTimeout);
        try
        {
            var health = await motor.GetHealthAsync(timeout.Token).ConfigureAwait(false);
            return Build(health, AddressOf(motor), DateTimeOffset.Now);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Pipe ausente, porta fechada, motor travado (timeout), versão incompatível...: "fechado".
            return AiStatus.Closed(AddressOf(motor));
        }
    }

    private string? AddressOf(MotorLlmClient motor) => motor.Address?.ToString() ?? _options.Address ?? AiMotors.DefaultAddress;

    /// <summary>Cliente do motor do endereço configurado (um por processo, de <see cref="AiMotors"/>).</summary>
    private MotorLlmClient AttachMotor()
    {
        lock (_gate)
        {
            if (_motor is not null)
            {
                return _motor;
            }
        }

        var motor = AiMotors.Get(string.IsNullOrWhiteSpace(_options.Address) ? null : _options.Address);
        lock (_gate)
        {
            if (_motor is null)
            {
                _motor = motor;
                // O motor empurra mudanças de modelo pelo canal (quando há canal aberto): consulta na hora.
                motor.ModelChanged += OnModelChanged;
            }

            return _motor;
        }
    }

    private void DetachMotor()
    {
        MotorLlmClient? motor;
        lock (_gate)
        {
            motor = _motor;
            _motor = null;
        }

        if (motor is not null)
        {
            // O cliente é compartilhado (AiMotors): só sai da escuta, nunca descarta.
            motor.ModelChanged -= OnModelChanged;
        }
    }

    private void OnModelChanged(object? sender, LlmModel model) => Wake();

    private void Publish(AiStatus next)
    {
        var previous = Interlocked.Exchange(ref _current, next);
        if (Same(previous, next))
        {
            return;
        }

        var handler = Changed;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, next);
        }
        catch (Exception)
        {
            // Handler do app com erro não pode parar o monitor.
        }
    }

    // ------------------------------------------------------------------
    // Lógica pura (testável sem motor)
    // ------------------------------------------------------------------

    /// <summary>Monta o status a partir da resposta de <c>Saude</c>.</summary>
    internal static AiStatus Build(LlmHealth health, string? address, DateTimeOffset checkedAt)
    {
        var models = health.Models ?? Array.Empty<LlmModel>();
        var gpus = health.Gpus ?? Array.Empty<LlmGpu>();
        var defaultModel = models.FirstOrDefault(m => m.IsDefault)?.Name;
        return new AiStatus(
            true,
            true,
            address,
            string.IsNullOrWhiteSpace(health.MotorVersion) ? null : health.MotorVersion,
            defaultModel,
            models,
            gpus,
            health.Sessions,
            health.Queued,
            Summarize(models),
            checkedAt);
    }

    /// <summary>
    /// Resumo (motor no ar): <c>"IA: carregando X (40%)"</c> se algum modelo carrega; senão <c>"IA: pronta — X na VRAM
    /// (gpu:0)"</c> com o modelo padrão (ou o primeiro pronto); senão <c>"IA: motor-llm aberto, nenhum modelo
    /// carregado"</c>.
    /// </summary>
    internal static string Summarize(IReadOnlyList<LlmModel> models)
    {
        var loading = models.FirstOrDefault(m => m.IsLoading);
        if (loading is not null)
        {
            return $"IA: carregando {loading.Name} ({Percent(loading.Progress)}%)";
        }

        var ready = models.FirstOrDefault(m => m.IsDefault && m.IsReady) ?? models.FirstOrDefault(m => m.IsReady);
        if (ready is not null)
        {
            var where = string.Equals(ready.State, "NaVram", StringComparison.Ordinal) ? "na VRAM" : "na RAM";
            var device = string.IsNullOrWhiteSpace(ready.Device) ? string.Empty : $" ({ready.Device})";
            return $"IA: pronta — {ready.Name} {where}{device}";
        }

        return "IA: motor-llm aberto, nenhum modelo carregado";
    }

    /// <summary>Progresso 0–1 (ou já em %) → inteiro 0–100.</summary>
    internal static int Percent(float progress)
    {
        if (float.IsNaN(progress) || progress <= 0)
        {
            return 0;
        }

        var value = progress <= 1f ? progress * 100f : progress;
        return (int)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 100);
    }

    /// <summary>Dois status iguais para a bandeja/Studio (ignora a hora e pequenas variações de VRAM livre)?</summary>
    internal static bool Same(AiStatus a, AiStatus b)
    {
        if (a.Enabled != b.Enabled
            || a.Available != b.Available
            || a.Sessions != b.Sessions
            || a.Queued != b.Queued
            || !string.Equals(a.Address, b.Address, StringComparison.Ordinal)
            || !string.Equals(a.MotorVersion, b.MotorVersion, StringComparison.Ordinal)
            || !string.Equals(a.DefaultModel, b.DefaultModel, StringComparison.Ordinal)
            || !string.Equals(a.Summary, b.Summary, StringComparison.Ordinal)
            || a.Models.Count != b.Models.Count
            || a.Gpus.Count != b.Gpus.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Models.Count; i++)
        {
            if (!Equals(a.Models[i], b.Models[i]))
            {
                return false;
            }
        }

        for (var i = 0; i < a.Gpus.Count; i++)
        {
            var x = a.Gpus[i];
            var y = b.Gpus[i];
            var freeDelta = x.VramFree > y.VramFree ? x.VramFree - y.VramFree : y.VramFree - x.VramFree;
            if (x.Index != y.Index
                || x.VramTotal != y.VramTotal
                || freeDelta > VramTolerance
                || !string.Equals(x.Name, y.Name, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
