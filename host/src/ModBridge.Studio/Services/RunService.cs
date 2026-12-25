using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModBridge.Scripting;
using ModBridge.Sdk;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>
/// Execução integrada: <see cref="ProjectHost"/> do projeto aberto na sessão escolhida, laço de ticks
/// (<c>tickMs</c> do manifesto), bomba de eventos, hot reload (o host observa a pasta), "Executar ação" e
/// notificações de compilação/erros para o front-end. Tudo fora da thread da UI (sem SynchronizationContext: o
/// código dos scripts nunca volta para a UI).
/// <para>
/// <b>Um executor por vez</b> (com o <see cref="RuntimeService"/>): Executar (F5) para o agente do projeto ativo antes
/// de iniciar aqui; quando esta execução termina (Shift+F5, sessão caiu, outro projeto aberto...), o agente volta se o
/// projeto ativo estiver para rodar automaticamente. Compilações, erros e eventos do agente também aparecem nos
/// painéis (<see cref="ReportAgentBuild"/>, <see cref="ReportAgentScriptError"/>).
/// </para>
/// </summary>
internal sealed partial class RunService : IAsyncDisposable
{
    private readonly ProjectService _projects;
    private readonly BridgeService _bridge;
    private readonly JsonRpcHost _rpc;
    private readonly ConsoleSink _console;
    private readonly RuntimeService _runtime;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _lock = new();

    private ProjectHost? _host;
    private CancellationTokenSource? _cts;
    private Task? _tickTask;
    private Task? _pumpTask;
    private string _state = "stopped";
    private string? _sessionId;
    private string? _projectDirectory;
    private DateTimeOffset? _startedAt;
    private string? _message;
    private int _version;
    private ProjectBuildResult? _lastReported;
    private IReadOnlyList<ProjectComponentInfo> _components = [];

    public RunService(ProjectService projects, BridgeService bridge, JsonRpcHost rpc, ConsoleSink console, RuntimeService runtime)
    {
        _projects = projects;
        _bridge = bridge;
        _rpc = rpc;
        _console = console;
        _runtime = runtime;
        _bridge.ClientDropped += reason => _ = StopAsync("conexão com o bridge encerrada (" + reason + ")");
        _bridge.SessionChanged += OnSessionChanged;
    }

    private ProjectHost? CurrentHost
    {
        get
        {
            lock (_lock)
            {
                return _host;
            }
        }
    }

    /// <summary>Host da execução pelo Studio (F5) em andamento (nulo = parado). Para o painel IA (cérebros).</summary>
    public ProjectHost? Host => CurrentHost;

    /// <summary>A execução pelo Studio começou (host novo) ou terminou (nulo). Sai da thread de quem iniciou/parou.</summary>
    public event Action<ProjectHost?>? HostChanged;

    /// <summary>Confere o projeto antes de rodar; recusar é lançar exceção (painel "Criar mod": aviso de segurança).</summary>
    public Action<ScriptProject>? StartGuard { get; set; }

    /// <summary>Erro de script da execução pelo Studio, desde o OnStart. Sai de qualquer thread.</summary>
    public event Action<ScriptErrorEventArgs>? ScriptErrorSeen;

    public RunStateDto GetState()
    {
        lock (_lock)
        {
            return new RunStateDto(
                _state,
                _version,
                _sessionId,
                _projectDirectory,
                _startedAt?.ToUnixTimeMilliseconds(),
                _message);
        }
    }

    // ------------------------------------------------------------------ executar / parar / recarregar

    public async Task<RunStateDto> StartAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        // Execução manual "aberta" no RuntimeService (agente parado); se não chegar a rodar, o agente volta no finally.
        var manualPending = false;
        try
        {
            if (CurrentHost is not null)
            {
                return GetState();
            }

            var project = _projects.Current;
            var root = _projects.Root;
            if (project is null || root is null)
            {
                throw new StudioException("Abra um projeto antes de executar.");
            }

            // Relê o manifesto (tickMs/sessão podem ter mudado no editor).
            project.ReloadManifest();
            StartGuard?.Invoke(project);

            // Um executor por vez: F5 pausa o projeto ativo em segundo plano (agente) antes de rodar aqui.
            manualPending = true;
            if (await _runtime.BeginManualRunAsync(root))
            {
                _console.Info(
                    "studio",
                    "Projeto ativo em segundo plano pausado durante a execução pelo Studio (Shift+F5 para parar; ele volta sozinho se estiver para rodar automaticamente).");
            }

            var session = await _bridge.EnsureSessionAsync(project.Manifest.Session, ct);
            var client = _bridge.Client ?? throw new StudioException("Sem conexão com o bridge.");

            SetState("starting", session.Id, root, null);
            _console.Info("studio", $"Executando '{project.Manifest.Name}' na sessão {session.Id}...");

            ProjectHost host;
            try
            {
                host = new ProjectHost(client, session, new ProjectHostOptions
                {
                    ProjectDirectory = root,
                    WatchForChanges = true,
                    Log = _console.CreateLog("projeto"),
                    RunOwner = ProjectRunOwners.Studio, // .state/execucao.json: o servidor MCP vê que está rodando
                    Voice = _runtime.Voice,
                });
            }
            catch (Exception ex)
            {
                SetState("stopped", null, null, "Falha ao preparar o projeto: " + JsonRpcHost.Describe(ex));
                throw new StudioException("Falha ao preparar o projeto: " + JsonRpcHost.Describe(ex));
            }

            host.Built += OnBuilt;
            host.ScriptError += OnScriptError;

            ProjectBuildResult result;
            try
            {
                result = await Task.Run(() => host.StartAsync(CancellationToken.None), CancellationToken.None);
            }
            catch (Exception ex)
            {
                await ShutdownHostAsync(host, null, null, null);
                SetState("stopped", null, null, "Falha ao iniciar: " + JsonRpcHost.Describe(ex));
                throw new StudioException("Falha ao iniciar o projeto: " + JsonRpcHost.Describe(ex));
            }

            ReportBuild(result);

            // Compilação falhou: o host continua observando a pasta; nada roda até a próxima compilação que der
            // certo (salvar a correção basta).
            string? waitingMessage = null;
            if (!result.Success)
            {
                waitingMessage = "Sem versão ativa: corrija os erros (painel Problemas) e salve; o projeto recarrega sozinho.";
                _console.Warn("studio", waitingMessage);
            }

            var cts = new CancellationTokenSource();
            var token = cts.Token;
            var tickMs = Math.Max(1, host.Project.Manifest.TickMs);
            var tickTask = Task.Run(() => host.RunTickLoopAsync(TimeSpan.FromMilliseconds(tickMs), 0, token), CancellationToken.None);
            var pumpTask = Task.Run(() => PumpLoopAsync(host, token), CancellationToken.None);
            lock (_lock)
            {
                _host = host;
                _cts = cts;
                _tickTask = tickTask;
                _pumpTask = pumpTask;
                _version = result.Version;
                _startedAt = DateTimeOffset.Now;
            }

            _ = ObserveTickLoopAsync(tickTask, host);
            RaiseHostChanged(host);
            SetState("running", session.Id, root, waitingMessage);
            _runtime.SetManualRunSession(session.Id);
            manualPending = false; // agora quem encerra a execução manual é o StopAsync
            if (result.Success)
            {
                _console.Info("studio", $"Em execução (versão {result.Version}, tick de {tickMs} ms). Salvar um arquivo recarrega o projeto.");
            }

            return GetState();
        }
        finally
        {
            if (manualPending)
            {
                // Não chegou a rodar (sem sessão, falha ao preparar/iniciar): o agente volta, se for o caso. Ainda com
                // o _gate, para um F5 logo em seguida não se cruzar com esta volta.
                try
                {
                    await _runtime.EndManualRunAsync();
                }
                catch (Exception ex)
                {
                    StudioDiagnostics.Write("retomar o agente", ex);
                }
            }

            _gate.Release();
        }
    }

    /// <param name="reason">Motivo (Console e estado).</param>
    /// <param name="resumeAgent">Depois de parar, o projeto ativo volta a rodar em segundo plano (se estiver para rodar
    /// automaticamente). Falso só ao fechar o app.</param>
    public async Task<RunStateDto> StopAsync(string? reason = null, bool resumeAgent = true)
    {
        await _gate.WaitAsync();
        try
        {
            ProjectHost? host;
            CancellationTokenSource? cts;
            Task? tick;
            Task? pump;
            lock (_lock)
            {
                host = _host;
                cts = _cts;
                tick = _tickTask;
                pump = _pumpTask;
                _host = null;
                _cts = null;
                _tickTask = null;
                _pumpTask = null;
            }

            if (host is null)
            {
                return GetState();
            }

            RaiseHostChanged(null);
            SetState("stopping", GetState().SessionId, GetState().ProjectDirectory, null);
            await ShutdownHostAsync(host, cts, tick, pump);
            _console.Info("studio", reason is null ? "Execução parada." : "Execução parada: " + reason + ".");
            SetState("stopped", null, null, reason);

            // Um executor por vez: terminada a execução manual, o agente do projeto ativo pode voltar (ainda com o
            // _gate, para um F5 logo em seguida não se cruzar com a volta do agente).
            try
            {
                await _runtime.EndManualRunAsync(resumeAgent);
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("retomar o agente", ex);
            }

            return GetState();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Projeto da execução manual em andamento (nulo = parado).</summary>
    public string? RunningProjectDirectory
    {
        get
        {
            lock (_lock)
            {
                return _host is null ? null : _projectDirectory;
            }
        }
    }

    public async Task<BuildResultDto?> ReloadAsync(CancellationToken ct)
    {
        var host = CurrentHost ?? throw new StudioException("O projeto não está em execução (F5 para executar).");
        var result = await Task.Run(() => host.ReloadAsync(ct), ct);
        var dto = ReportBuild(result);
        lock (_lock)
        {
            if (result.Success)
            {
                _version = result.Version;
                _message = null;
            }
        }

        NotifyState();
        return dto;
    }

    // ------------------------------------------------------------------ ações

    public ActionsResultDto GetActions()
    {
        ProjectHost? host;
        IReadOnlyList<ProjectComponentInfo> components;
        lock (_lock)
        {
            host = _host;
            components = _components;
        }

        // Em execução: a lista do host (com descrição). Parado: a última compilação bem-sucedida.
        if (host is not null)
        {
            try
            {
                var live = host.ListActions();
                if (live.Count > 0)
                {
                    return new ActionsResultDto(true, live
                        .Select(a => new ActionDto(
                            a.Name,
                            a.Kind,
                            NormalizeFile(a.File),
                            components.FirstOrDefault(c => c.Name == a.Name && c.Kind is "sync-action" or "async-action")?.TypeName,
                            a.Description))
                        .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                        .ToList());
                }
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("listar ações", ex);
            }
        }

        var actions = components
            .Where(c => c.Kind is "sync-action" or "async-action")
            .Select(c => new ActionDto(c.Name, c.Kind == "sync-action" ? "sync" : "async", NormalizeFile(c.File), c.TypeName, null))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new ActionsResultDto(host is not null, actions);
    }

    public async Task<RunActionResult> RunActionAsync(string name, string? argsJson, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new StudioException("Escolha uma ação.");
        }

        var host = CurrentHost ?? throw new StudioException("Execute o projeto (F5) para chamar ações.");
        ActionArgs args;
        try
        {
            args = ActionArgs.FromJson(argsJson);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            throw new StudioException("Argumentos inválidos: " + ex.Message + " Exemplo: {\"vezes\": 2, \"nome\": \"Ana\"}");
        }

        _console.Info("ação", $"Executando '{name}'...");
        var sw = Stopwatch.StartNew();
        try
        {
            await Task.Run(() => host.RunActionAsync(name, args, ct), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _console.Warn("ação", $"'{name}' cancelada.");
            throw;
        }
        catch (Exception ex)
        {
            _console.Error("ação", $"'{name}' falhou: {JsonRpcHost.Describe(ex)}");
            throw new StudioException($"'{name}' falhou: {JsonRpcHost.Describe(ex)}");
        }

        _console.Info("ação", $"'{name}' concluída em {sw.ElapsedMilliseconds} ms.");
        return new RunActionResult(sw.ElapsedMilliseconds);
    }

    // ------------------------------------------------------------------ eventos do host

    private void OnBuilt(object? sender, ProjectBuildResult result)
    {
        try
        {
            ReportBuild(result);
            if (result.Success && ReferenceEquals(sender, CurrentHost))
            {
                lock (_lock)
                {
                    _version = result.Version;
                    _message = null;
                }

                NotifyState();
            }
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("Built", ex);
        }
    }

    private void OnScriptError(object? sender, ScriptErrorEventArgs e)
    {
        try
        {
            ScriptErrorSeen?.Invoke(e);
            var (file, line) = FindLocation(e);
            _rpc.Notify("run/scriptError", new ScriptErrorDto(
                e.Script,
                e.Phase,
                e.ExceptionType,
                e.Message,
                e.Details,
                file,
                line,
                DateTimeOffset.Now.ToUnixTimeMilliseconds()));
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("ScriptError", ex);
        }
    }

    // ------------------------------------------------------------------ projeto ativo (agente em segundo plano)

    /// <summary>
    /// Compilação do projeto ativo rodando no agente: Console sempre; painel Problemas (<c>run/built</c>) só se for o
    /// projeto aberto no Studio (os links de arquivo só abrem dentro do projeto aberto).
    /// </summary>
    public void ReportAgentBuild(ProjectBuildResult result, string projectDirectory)
    {
        try
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(projectDirectory));
            if (PathUtil.SamePath(projectDirectory, _projects.Root))
            {
                _rpc.Notify("run/built", ToDto(result, projectDirectory));
            }

            var errors = result.Diagnostics.Count(d => d.Severity == ScriptDiagnosticSeverity.Error);
            var warnings = result.Diagnostics.Count(d => d.Severity == ScriptDiagnosticSeverity.Warning);
            if (result.Success)
            {
                _console.Info(
                    "agente",
                    $"Projeto ativo \"{name}\": versão {result.Version} compilada em {(long)result.Duration.TotalMilliseconds} ms, "
                    + $"{result.Components.Count} componente(s)" + (warnings > 0 ? $", {warnings} aviso(s)." : "."));
                return;
            }

            _console.Error("agente", $"Projeto ativo \"{name}\": a compilação falhou com {errors} erro(s). Corrija e salve (recompila sozinho).");
            foreach (var diagnostic in result.Diagnostics.Where(d => d.Severity == ScriptDiagnosticSeverity.Error).Take(30))
            {
                _console.Error("agente", FormatDiagnostic(diagnostic, projectDirectory));
            }
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("AgentBuilt", ex);
        }
    }

    /// <summary>Erro de execução de um script do projeto ativo (agente) → Console (<c>run/scriptError</c>).</summary>
    public void ReportAgentScriptError(ScriptErrorEventArgs e, string projectDirectory)
    {
        try
        {
            string? file = null;
            int? line = null;
            var root = _projects.Root;
            if (root is not null && PathUtil.SamePath(projectDirectory, root))
            {
                (file, line) = FindStackLocation(e, root);
            }

            _rpc.Notify("run/scriptError", new ScriptErrorDto(
                "agente: " + e.Script,
                e.Phase,
                e.ExceptionType,
                e.Message,
                e.Details,
                file,
                line,
                DateTimeOffset.Now.ToUnixTimeMilliseconds()));
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("AgentScriptError", ex);
        }
    }

    private void OnSessionChanged(GameSession? session)
    {
        string? runningSession;
        lock (_lock)
        {
            runningSession = _host is null ? null : _sessionId;
        }

        if (runningSession is not null && !string.Equals(runningSession, session?.Id, StringComparison.Ordinal))
        {
            _ = StopAsync(session is null ? "a sessão do jogo foi encerrada" : "outra sessão foi escolhida");
        }
    }

    private BuildResultDto ReportBuild(ProjectBuildResult result)
    {
        var dto = ToDto(result);
        lock (_lock)
        {
            if (_lastReported is { } last
                && (ReferenceEquals(last, result)
                    || (last.Version == result.Version && last.Success == result.Success && last.Duration == result.Duration)))
            {
                return dto;
            }

            _lastReported = result;
            if (result.Success)
            {
                _components = result.Components;
            }
        }

        _rpc.Notify("run/built", dto);
        var errors = result.Diagnostics.Count(d => d.Severity == ScriptDiagnosticSeverity.Error);
        var warnings = result.Diagnostics.Count(d => d.Severity == ScriptDiagnosticSeverity.Warning);
        if (result.Success)
        {
            _console.Info(
                "compilação",
                $"Versão {result.Version} compilada em {(long)result.Duration.TotalMilliseconds} ms: {result.Components.Count} componente(s)"
                + (warnings > 0 ? $", {warnings} aviso(s)." : "."));
        }
        else
        {
            var running = CurrentHost is not null;
            _console.Error(
                "compilação",
                $"A compilação falhou com {errors} erro(s)." + (running ? " A versão anterior continua rodando." : string.Empty));
            foreach (var diagnostic in result.Diagnostics.Where(d => d.Severity == ScriptDiagnosticSeverity.Error).Take(30))
            {
                _console.Error("compilação", FormatDiagnostic(diagnostic));
            }
        }

        return dto;
    }

    // ------------------------------------------------------------------ interno

    private async Task PumpLoopAsync(ProjectHost host, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await host.PumpEventsAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                _console.Warn("studio", "Assinatura de eventos do projeto caiu: " + JsonRpcHost.Describe(ex) + " Tentando de novo...");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ObserveTickLoopAsync(Task tickTask, ProjectHost host)
    {
        try
        {
            await tickTask;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(CurrentHost, host))
            {
                _console.Error("studio", "O laço de ticks parou: " + JsonRpcHost.Describe(ex));
                await StopAsync("erro no laço de ticks");
            }
        }
    }

    private async Task ShutdownHostAsync(ProjectHost host, CancellationTokenSource? cts, Task? tick, Task? pump)
    {
        host.Built -= OnBuilt;
        host.ScriptError -= OnScriptError;
        await Task.Run(async () =>
        {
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

            try
            {
                await Task.WhenAll(tick ?? Task.CompletedTask, pump ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception)
            {
                // Cancelamento/erros já reportados; timeout: segue parando.
            }

            try
            {
                await host.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception ex)
            {
                _console.Warn("studio", "Erro ao parar o projeto: " + JsonRpcHost.Describe(ex));
            }

            try
            {
                await host.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception ex)
            {
                _console.Warn("studio", "Erro ao descartar o host do projeto: " + JsonRpcHost.Describe(ex));
            }

            cts?.Dispose();
        });
    }

    private void SetState(string state, string? sessionId, string? projectDirectory, string? message)
    {
        lock (_lock)
        {
            _state = state;
            _sessionId = sessionId;
            _projectDirectory = projectDirectory;
            _message = message;
            if (state == "stopped")
            {
                _startedAt = null;
            }
        }

        NotifyState();
    }

    private void NotifyState() => _rpc.Notify("run/state", GetState());

    private void RaiseHostChanged(ProjectHost? host)
    {
        try
        {
            HostChanged?.Invoke(host);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("HostChanged", ex);
        }
    }

    private BuildResultDto ToDto(ProjectBuildResult result, string? root = null) => new(
        result.Success,
        result.Version,
        (long)result.Duration.TotalMilliseconds,
        result.Diagnostics
            .Select(d => new BuildDiagnosticDto(
                NormalizeFile(d.FilePath, root),
                d.Id,
                d.Severity switch
                {
                    ScriptDiagnosticSeverity.Error => "error",
                    ScriptDiagnosticSeverity.Warning => "warning",
                    _ => "info",
                },
                d.Message,
                d.Line,
                d.Column))
            .ToList(),
        result.Components
            .Select(c => new ComponentDto(c.Kind, c.Name, c.TypeName, NormalizeFile(c.File, root), c.EventType))
            .ToList());

    private string FormatDiagnostic(ScriptDiagnostic d, string? root = null)
    {
        var file = NormalizeFile(d.FilePath, root) ?? "<projeto>";
        var kind = d.Severity == ScriptDiagnosticSeverity.Error ? "erro" : d.Severity == ScriptDiagnosticSeverity.Warning ? "aviso" : "info";
        return $"{file}({d.Line},{d.Column}): {kind} {d.Id}: {d.Message}";
    }

    /// <summary>
    /// Caminho absoluto (relativos são resolvidos a partir de <paramref name="rootOverride"/> ou, sem ele, da pasta do
    /// projeto aberto).
    /// </summary>
    private string? NormalizeFile(string? file, string? rootOverride = null)
    {
        if (string.IsNullOrWhiteSpace(file))
        {
            return null;
        }

        try
        {
            if (Path.IsPathRooted(file))
            {
                return Path.GetFullPath(file);
            }

            var root = rootOverride ?? _projects.Root;
            return root is null ? file : Path.GetFullPath(Path.Combine(root, file));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return file;
        }
    }

    [GeneratedRegex(@"\s(?:in|em)\s+(?<file>[A-Za-z]:\\.+?\.cs):(?:line|linha)\s+(?<line>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex StackLocationRegex();

    /// <summary>Arquivo:linha do erro: a primeira linha da pilha dentro do projeto; senão o arquivo do componente.</summary>
    private (string? File, int? Line) FindLocation(ScriptErrorEventArgs e)
    {
        // Vinculado a um nativo: o código (e a pilha) está na pasta do nativo.
        var root = _projects.Current?.SourceDirectory ?? _projects.Root;
        var fromStack = FindStackLocation(e, root);
        if (fromStack.File is not null)
        {
            return fromStack;
        }

        IReadOnlyList<ProjectComponentInfo> components;
        lock (_lock)
        {
            components = _components;
        }

        var component = components.FirstOrDefault(c =>
            string.Equals(c.Name, e.Script, StringComparison.Ordinal)
            || string.Equals(c.TypeName, e.Script, StringComparison.Ordinal)
            || c.TypeName.EndsWith("." + e.Script, StringComparison.Ordinal));
        return (NormalizeFile(component?.File), null);
    }

    /// <summary>Primeira linha da pilha do .NET dentro de <paramref name="root"/> (arquivo absoluto + linha).</summary>
    private static (string? File, int? Line) FindStackLocation(ScriptErrorEventArgs e, string? root)
    {
        if (root is null)
        {
            return (null, null);
        }

        foreach (Match match in StackLocationRegex().Matches(e.Details ?? string.Empty))
        {
            var file = match.Groups["file"].Value.Trim();
            try
            {
                if (PathUtil.IsInside(root, file) && int.TryParse(match.Groups["line"].Value, out var line))
                {
                    return (Path.GetFullPath(file), line);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Caminho estranho na pilha: tenta a próxima linha.
            }
        }

        return (null, null);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopAsync("Studio fechando", resumeAgent: false).WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("parar ao fechar", ex);
        }
    }
}
