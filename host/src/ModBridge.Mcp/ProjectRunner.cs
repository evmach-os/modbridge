using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModBridge.Mcp.Rpc;
using ModBridge.Runtime;
using ModBridge.Scripting;
using ModBridge.Sdk;

namespace ModBridge.Mcp;

/// <summary>Pedido de <c>rodar_projeto</c>.</summary>
/// <param name="Seconds">Quanto tempo observar.</param>
/// <param name="Mock">No jogo simulado (bridge próprio com <c>--mock</c>) em vez do jogo conectado.</param>
/// <param name="Keep">Continuar rodando depois de devolver (até <c>parar_projeto</c>).</param>
/// <param name="SessionId">Sessão de jogo (nulo = a do manifesto, senão a única/primeira).</param>
internal sealed record RunRequest(int Seconds, bool Mock, bool Keep, string? SessionId);

/// <summary>
/// <c>rodar_projeto</c>/<c>parar_projeto</c>: no máximo uma execução por servidor; recusa se o projeto já roda em outro
/// lugar (marcador <see cref="ProjectRunMarker"/>: Studio, segundo plano, ModBridge.Host, outro MCP).
/// </summary>
internal sealed class ProjectRunner : IAsyncDisposable
{
    /// <summary>Tempo máximo de uma execução que continua depois da chamada (<c>manter_rodando</c>).</summary>
    public static readonly TimeSpan MaxKeepAlive = TimeSpan.FromMinutes(30);

    private readonly McpProjectContext _context;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private McpRun? _active;
    private string? _lastSummary;

    public ProjectRunner(McpProjectContext context)
    {
        _context = context;
    }

    /// <summary>A execução deste servidor em andamento (nula = nenhuma).</summary>
    public McpRun? Active
    {
        get
        {
            var run = Volatile.Read(ref _active);
            return run is { IsStopped: false } ? run : null;
        }
    }

    public async Task<JsonObject> RunAsync(RunRequest request, CancellationToken ct)
    {
        McpRun run;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Active is { } mine)
            {
                throw new McpToolException(
                    $"O projeto já está rodando por este servidor MCP desde {mine.StartedAt:HH:mm:ss} ({(mine.Mock ? "jogo simulado" : "jogo")}).",
                    new JsonObject
                    {
                        ["recusado"] = true,
                        ["rodandoPor"] = ProjectRunOwners.Mcp,
                        ["sugestao"] = "Use ler_logs, estado_do_jogo ou enviar_chat com ele rodando; parar_projeto para parar antes de rodar de novo.",
                    });
            }

            if (ProjectRunMarker.TryRead(_context.ProjectDirectory) is { } other)
            {
                throw Refusal(other);
            }

            var project = _context.LoadProject();
            run = await McpRun.StartAsync(_context, project, request, ct).ConfigureAwait(false);
            Volatile.Write(ref _active, run);
        }
        finally
        {
            _gate.Release();
        }

        if (!run.Compiled)
        {
            await StopRunAsync(run, "a compilação falhou").ConfigureAwait(false);
            return run.Summary();
        }

        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct, run.Stopping))
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(request.Seconds), wait.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Parado no meio (parar_projeto, tempo máximo): o resumo diz o motivo.
            }
            catch (OperationCanceledException)
            {
                if (!request.Keep)
                {
                    await StopRunAsync(run, "a chamada foi cancelada").ConfigureAwait(false);
                }

                throw;
            }
        }

        if (request.Keep && !run.IsStopped)
        {
            run.ScheduleAutoStop(
                MaxKeepAlive,
                () => StopRunAsync(run, $"tempo máximo de {MaxKeepAlive.TotalMinutes:0} min rodando depois da chamada"));
            return run.Summary();
        }

        await StopRunAsync(run, null).ConfigureAwait(false);
        return run.Summary();
    }

    public async Task<JsonObject> StopAsync()
    {
        var run = Volatile.Read(ref _active);
        if (run is null || run.IsStopped)
        {
            var result = new JsonObject { ["parado"] = false };
            var other = ProjectRunMarker.TryRead(_context.ProjectDirectory);
            if (other is not null && !(other.Owner == ProjectRunOwners.Mcp && other.ProcessId == Environment.ProcessId))
            {
                result["mensagem"] =
                    $"Nada rodando por este servidor MCP. O projeto está rodando {ProjectRunOwners.Describe(other.Owner)}: o MCP só para o que " +
                    "ele mesmo iniciou. " + HowToStop(other.Owner);
                result["rodandoPor"] = other.Owner;
            }
            else
            {
                result["mensagem"] = "Nada rodando por este servidor MCP.";
            }

            if (_lastSummary is not null)
            {
                result["ultimaExecucao"] = _lastSummary;
            }

            return result;
        }

        await StopRunAsync(run, "parar_projeto").ConfigureAwait(false);
        var summary = run.Summary();
        summary["parado"] = true;
        return summary;
    }

    /// <summary>Estado da execução deste servidor (para info_projeto/ler_logs), ou nulo.</summary>
    public JsonObject? DescribeActive()
    {
        var run = Active;
        return run is null
            ? null
            : new JsonObject
            {
                ["modo"] = run.Mock ? "mock (jogo simulado)" : "jogo",
                ["desde"] = run.StartedAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                ["sessao"] = run.Session.Id,
            };
    }

    public async ValueTask DisposeAsync()
    {
        var run = Interlocked.Exchange(ref _active, null);
        if (run is not null)
        {
            await run.StopAsync("servidor MCP encerrando").ConfigureAwait(false);
        }
    }

    private async Task StopRunAsync(McpRun run, string? reason)
    {
        Interlocked.CompareExchange(ref _active, null, run);
        await run.StopAsync(reason).ConfigureAwait(false);
        _lastSummary = run.ShortSummary();
    }

    private static McpToolException Refusal(ProjectRunInfo other)
    {
        var since = other.StartedAt is { } s ? $" desde {s.ToLocalTime():HH:mm:ss}" : string.Empty;
        var details = new JsonObject
        {
            ["recusado"] = true,
            ["rodandoPor"] = other.Owner,
            ["sugestao"] = "Use ler_logs para ver o que ele está fazendo (e estado_do_jogo / enviar_chat para interagir). " + HowToStop(other.Owner),
        };
        if (other.ProcessId > 0)
        {
            details["pid"] = other.ProcessId;
        }

        if (!string.IsNullOrEmpty(other.SessionId))
        {
            details["sessao"] = other.SessionId;
        }

        return new McpToolException(
            $"O projeto já está rodando {ProjectRunOwners.Describe(other.Owner)}{since}: não vou rodar uma segunda cópia " +
            "(as duas agiriam no mesmo jogo e gravariam o mesmo estado e a mesma memória).",
            details);
    }

    private static string HowToStop(string owner) => owner switch
    {
        ProjectRunOwners.Studio => "Para rodar por aqui, pare a execução no Studio (Shift+F5).",
        ProjectRunOwners.Background =>
            "Para rodar por aqui, pare o projeto ativo no ModBridge (bandeja → Projeto ativo → Parar) ou desligue " +
            "\"rodar o projeto ativo automaticamente\".",
        ProjectRunOwners.Mcp => "Outra ferramenta de IA (outro servidor MCP) está rodando o projeto: pare por ela (parar_projeto).",
        ProjectRunOwners.Host => "Pare o ModBridge.Host (Ctrl+C no terminal dele).",
        _ => "Pare a outra execução antes.",
    };
}

/// <summary>Uma execução do projeto feita pelo servidor MCP (no jogo conectado ou num bridge próprio com <c>--mock</c>).</summary>
internal sealed class McpRun
{
    private const int MaxRecentEvents = 25;
    private const int MaxErrors = 20;

    private static readonly Regex s_stackLocation = new(
        @"(?:\bin|\bem) (?<file>[^\r\n]+?\.cs):(?:line|linha) (?<line>\d+)|(?<file>[^\s:""<>|?*]+\.(?:lua|ts|js)):(?<line>\d+)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly McpProjectContext _context;
    private readonly CancellationTokenSource _stopping = new();
    private readonly RunLog _log;
    private readonly ConcurrentDictionary<string, int> _eventCounts = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _recentEvents = new();
    private readonly ConcurrentQueue<ScriptErrorEventArgs> _errors = new();
    private int _eventTotal;
    private int _errorTotal;
    private int _stopped;
    private MockGame? _mock;
    private ModBridgeClient? _client;
    private GameSession? _session;
    private ProjectHost? _host;
    private Task? _tick;
    private Task? _pump;
    private string? _nativeRoot;
    private ProjectBuildResult? _firstBuild;
    private ProjectBuildResult? _lastBuild;

    private McpRun(McpProjectContext context, RunRequest request)
    {
        _context = context;
        Mock = request.Mock;
        Keep = request.Keep;
        _log = new RunLog(context.Log);
    }

    public bool Mock { get; }

    public bool Keep { get; }

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;

    public DateTimeOffset? StoppedAt { get; private set; }

    public string? StopReason { get; private set; }

    public bool IsStopped => Volatile.Read(ref _stopped) != 0;

    public CancellationToken Stopping => _stopping.Token;

    public GameSession Session => _session ?? throw new InvalidOperationException("execução sem sessão");

    public bool Compiled => _firstBuild?.Success == true;

    public static async Task<McpRun> StartAsync(McpProjectContext context, ScriptProject project, RunRequest request, CancellationToken ct)
    {
        var run = new McpRun(context, request);
        try
        {
            if (request.Mock)
            {
                await run.StartMockBridgeAsync(ct).ConfigureAwait(false);
            }
            else
            {
                await run.ConnectToGameAsync(project, request.SessionId, ct).ConfigureAwait(false);
            }

            run._nativeRoot = project.IsLinked ? project.SourceDirectory : null;
            var host = new ProjectHost(run._client!, run._session!, new ProjectHostOptions
            {
                ProjectDirectory = context.ProjectDirectory,
                WatchForChanges = false,
                // Jogo simulado: estado e memória numa pasta temporária (não sujam os do projeto).
                PersistState = !request.Mock,
                StateDirectory = run._mock?.StateDirectory,
                Log = run._log,
                RunOwner = ProjectRunOwners.Mcp,
            });
            run._host = host;
            host.Built += (_, rebuilt) => Volatile.Write(ref run._lastBuild, rebuilt);
            host.ScriptError += (_, error) => run.OnScriptError(error);
            host.EventReceived += (_, gameEvent) => run.OnEvent(gameEvent);

            context.Log.Info($"rodar_projeto: {(request.Mock ? "jogo simulado" : "jogo")} na sessão {run.Session.Id} ({run.Session.Game}).");
            var build = await host.StartAsync(ct).ConfigureAwait(false);
            run._firstBuild = build;
            Interlocked.CompareExchange(ref run._lastBuild, build, null);
            if (build.Success)
            {
                var manifestTick = host.Project.Manifest.TickMs;
                var tickMs = Math.Clamp(manifestTick <= 0 ? 50 : manifestTick, 1, 10_000);
                var token = run._stopping.Token;
                run._tick = Task.Run(() => host.RunTickLoopAsync(TimeSpan.FromMilliseconds(tickMs), 0, token), CancellationToken.None);
                run._pump = Task.Run(() => host.PumpEventsAsync(token), CancellationToken.None);
            }

            return run;
        }
        catch
        {
            await run.StopAsync("falha ao iniciar").ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Para tudo (laços, OnStop, estado salvo, cliente, bridge simulado). Pode ser chamado mais de uma vez.</summary>
    public async Task StopAsync(string? reason)
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        StopReason ??= reason;
        StoppedAt = DateTimeOffset.Now;
        try
        {
            _stopping.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        var loops = new[] { _tick, _pump }.Where(t => t is not null).Cast<Task>().ToArray();
        if (loops.Length > 0)
        {
            await QuietlyAsync("laços", () => Task.WhenAll(loops).WaitAsync(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        }

        if (_host is { } host)
        {
            await QuietlyAsync("parar o projeto", () => host.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15))).ConfigureAwait(false);
            await QuietlyAsync("descartar o projeto", () => host.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        }

        if (_mock is { } mock)
        {
            await QuietlyAsync("jogo simulado", () => mock.DisposeAsync().AsTask()).ConfigureAwait(false); // cliente, bridge e pasta temporária
        }
        else if (_client is { } client)
        {
            await QuietlyAsync("cliente do bridge", () => client.DisposeAsync().AsTask()).ConfigureAwait(false);
        }

        _context.Log.Info($"execução parada ({StopReason ?? "fim do tempo pedido"}).");
    }

    /// <summary>Para sozinha depois de <paramref name="max"/> (execução que continuou depois da chamada).</summary>
    public void ScheduleAutoStop(TimeSpan max, Func<Task> stop)
    {
        var token = _stopping.Token;
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await Task.Delay(max, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                try
                {
                    await stop().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _context.Log.Warn("parada automática: " + ex.Message);
                }
            },
            CancellationToken.None);
    }

    /// <summary>Resumo para a IA: compilação, componentes, erros, eventos e o fim do log.</summary>
    public JsonObject Summary()
    {
        var build = Volatile.Read(ref _lastBuild) ?? _firstBuild;
        var end = StoppedAt ?? DateTimeOffset.Now;
        var errorTotal = Volatile.Read(ref _errorTotal);
        var result = new JsonObject
        {
            ["ok"] = Compiled && errorTotal == 0,
            ["modo"] = Mock ? "mock (jogo simulado)" : "jogo",
            ["sessao"] = _session is null ? null : GameAccess.SessionJson(_session),
            ["rodando"] = !IsStopped,
            ["segundosRodando"] = Math.Round((end - StartedAt).TotalSeconds, 1),
            ["compilou"] = build?.Success ?? false,
            ["versao"] = build?.Version ?? 0,
        };

        if (build is not null)
        {
            var diagnostics = new JsonArray();
            foreach (var d in build.Diagnostics
                         .Where(x => x.Severity != ScriptDiagnosticSeverity.Info)
                         .OrderByDescending(x => x.Severity)
                         .Take(20))
            {
                diagnostics.Add(ProjectVerifier.FromScript(_context, d, _nativeRoot));
            }

            if (diagnostics.Count > 0)
            {
                result["diagnosticos"] = diagnostics;
            }

            var components = new JsonArray();
            foreach (var c in build.Components.Take(40))
            {
                components.Add(c.EventType is { Length: > 0 } eventType ? $"{c.Kind}: {c.Name} ({eventType})" : $"{c.Kind}: {c.Name}");
            }

            result["componentes"] = components;
        }

        var errors = new JsonArray();
        foreach (var e in _errors.ToArray().TakeLast(8))
        {
            var error = new JsonObject
            {
                ["componente"] = e.Script,
                ["fase"] = e.Phase,
                ["erro"] = $"{e.ExceptionType}: {Trim(e.Message, 300)}",
            };
            if (LocateInStack(e.Details) is { } where)
            {
                error["onde"] = where;
            }

            errors.Add(error);
        }

        result["errosDeScript"] = new JsonObject { ["total"] = errorTotal, ["ultimos"] = errors };

        var byType = new JsonObject();
        foreach (var (type, count) in _eventCounts.ToArray().OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(15))
        {
            byType[type] = count;
        }

        var recent = new JsonArray();
        foreach (var line in _recentEvents.ToArray().TakeLast(10))
        {
            recent.Add(line);
        }

        result["eventos"] = new JsonObject
        {
            ["total"] = Volatile.Read(ref _eventTotal),
            ["porTipo"] = byType,
            ["ultimos"] = recent,
        };

        var log = new JsonArray();
        foreach (var line in _log.Tail(60))
        {
            log.Add(line);
        }

        result["log"] = log;
        if (IsStopped && StopReason is not null)
        {
            result["parouPorque"] = StopReason;
        }

        result["dica"] = !Compiled
            ? "Não compilou: corrija os diagnosticos (local = arquivo:linha:coluna) e rode de novo; verificar_projeto mostra os mesmos erros sem rodar."
            : errorTotal > 0
                ? "Houve erros de script: veja errosDeScript (onde = arquivo:linha) e ler_logs."
                : !IsStopped
                    ? $"Continua rodando (até parar_projeto ou {ProjectRunner.MaxKeepAlive.TotalMinutes:0} min): use enviar_chat, estado_do_jogo e ler_logs."
                    : Mock
                        ? "Rodou no jogo simulado sem erros. O mock não tem tudo do jogo real: com o jogo aberto, rode com mock=false."
                        : "Rodou no jogo sem erros de script.";
        return result;
    }

    /// <summary>Uma linha para "última execução".</summary>
    public string ShortSummary() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{StartedAt:HH:mm:ss} {(Mock ? "mock" : "jogo")}: {(Compiled ? "compilou" : "não compilou")}, " +
            $"{Volatile.Read(ref _errorTotal)} erro(s) de script, {Volatile.Read(ref _eventTotal)} evento(s); {StopReason ?? "fim do tempo pedido"}.");

    // ------------------------------------------------------------------ início

    private async Task StartMockBridgeAsync(CancellationToken ct)
    {
        try
        {
            _mock = await MockGame.StartAsync("mcp", _context.BridgeExecutable, ct).ConfigureAwait(false);
        }
        catch (MockGameException ex)
        {
            throw ex.BridgeLog.Count == 0
                ? new McpToolException(ex.Message)
                : new McpToolException(
                    ex.Message, new JsonObject { ["logDoBridge"] = new JsonArray([.. ex.BridgeLog.Select(l => (JsonNode)l)]) });
        }

        _client = _mock.Client;
        _session = _mock.Session;
    }

    private async Task ConnectToGameAsync(ScriptProject project, string? sessionId, CancellationToken ct)
    {
        try
        {
            _client = await ModBridgeClient.ConnectAsync(
                    new ModBridgeClientOptions { Address = _context.ResolveControlAddress(), ConnectTimeout = TimeSpan.FromSeconds(3) },
                    ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ModBridgeException or FormatException)
        {
            throw GameAccess.BridgeDown(ex);
        }

        var wanted = !string.IsNullOrWhiteSpace(sessionId)
            ? sessionId
            : string.IsNullOrWhiteSpace(project.Manifest.Session) ? null : project.Manifest.Session;
        var sessions = await _client.ListSessionsAsync(ct).ConfigureAwait(false);
        var info = GameAccess.Pick(sessions, wanted, game: null, out var reason)
                   ?? throw new McpToolException(reason, new JsonObject { ["sessoes"] = GameAccess.Describe(sessions) });
        _session = await _client.GetSessionAsync(info.Id, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ observação

    private void OnScriptError(ScriptErrorEventArgs e)
    {
        Interlocked.Increment(ref _errorTotal);
        _errors.Enqueue(e);
        while (_errors.Count > MaxErrors && _errors.TryDequeue(out _))
        {
        }
    }

    private void OnEvent(GameEvent e)
    {
        Interlocked.Increment(ref _eventTotal);
        _eventCounts.AddOrUpdate(e.Type, 1, (_, n) => n + 1);
        _recentEvents.Enqueue(Trim(e.ToString(), 220));
        while (_recentEvents.Count > MaxRecentEvents && _recentEvents.TryDequeue(out _))
        {
        }
    }

    /// <summary>Primeiro <c>arquivo.cs:linha</c> da pilha, relativo ao projeto.</summary>
    private string? LocateInStack(string? details)
    {
        if (string.IsNullOrEmpty(details))
        {
            return null;
        }

        var match = s_stackLocation.Match(details);
        return match.Success
            ? $"{_context.Relative(match.Groups["file"].Value.Trim(), _nativeRoot, "(nativo) ")}:{match.Groups["line"].Value}"
            : null;
    }

    private async Task QuietlyAsync(string what, Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _context.Log.Warn($"ao parar ({what}): {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static string Trim(string text, int max) => text.Length <= max ? text : text[..max] + "…";
}

/// <summary>Log em memória de uma execução do MCP (as últimas linhas, informação para cima); avisos e erros vão também para o log do servidor.</summary>
internal sealed class RunLog : IScriptLog
{
    private const int MaxLines = 600;
    private const int MaxLineChars = 2000;

    private readonly ConcurrentQueue<string> _lines;
    private readonly string _category;
    private readonly McpLog _server;

    public RunLog(McpLog server)
        : this(new ConcurrentQueue<string>(), "projeto", server)
    {
    }

    private RunLog(ConcurrentQueue<string> lines, string category, McpLog server)
    {
        _lines = lines;
        _category = category;
        _server = server;
    }

    public void Write(ScriptLogLevel level, string message)
    {
        if (level < ScriptLogLevel.Info)
        {
            return;
        }

        var tag = level switch
        {
            ScriptLogLevel.Info => "inf",
            ScriptLogLevel.Warning => "AVS",
            _ => "ERR",
        };
        var text = message.Length <= MaxLineChars ? message : message[..MaxLineChars] + "…";
        _lines.Enqueue(string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:HH:mm:ss.fff} {tag} [{_category}] {text}"));
        while (_lines.Count > MaxLines && _lines.TryDequeue(out _))
        {
        }

        if (level >= ScriptLogLevel.Warning)
        {
            _server.Warn($"projeto [{_category}] {text}");
        }
    }

    public IScriptLog ForCategory(string category) => new RunLog(_lines, category, _server);

    public IReadOnlyList<string> Tail(int max)
    {
        var all = _lines.ToArray();
        return all.Length <= max ? all : all[^max..];
    }
}
