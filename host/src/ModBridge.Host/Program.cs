using ModBridge.Host;
using ModBridge.Scripting;
using ModBridge.Sdk;

// ModBridge.Host: conecta no bridge (tenta até conseguir), espera uma sessão, carrega os scripts (avulsos ou um
// projeto), entrega eventos e ticks, recarrega ao salvar e encerra limpo no Ctrl+C (OnStop + estado salvo).

// "ModBridge.Host mcp --project <pasta>": o mesmo servidor MCP do ModBridge.exe (stdio; stdout só do protocolo).
if (ModBridge.Mcp.McpProgram.IsMcpCommand(args))
{
    return await ModBridge.Mcp.McpProgram.RunAsync(args);
}

ModBridge.Runtime.ConnectorKnowledge.Use();
HostOptions options;
try
{
    options = HostOptions.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine();
    Console.Error.WriteLine(HostOptions.Usage);
    return 2;
}

if (options.ShowHelp)
{
    Console.WriteLine(HostOptions.Usage);
    return 0;
}

var log = new ConsoleLog("host", options.Verbose ? ScriptLogLevel.Debug : ScriptLogLevel.Info);
using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    if (shutdown.IsCancellationRequested)
    {
        // Segundo Ctrl+C: deixa o processo morrer.
        return;
    }

    e.Cancel = true;
    log.Info("Ctrl+C: encerrando (OnStop + estado salvo)... aperte de novo para forçar.");
    shutdown.Cancel();
};

try
{
    return await HostApp.RunAsync(options, log, shutdown.Token);
}
catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
{
    log.Info("encerrado.");
    return 0;
}
catch (Exception ex)
{
    log.Error("erro fatal", ex);
    return 1;
}

namespace ModBridge.Host
{
    /// <summary>Fluxo principal do host.</summary>
    internal static class HostApp
    {
        public static async Task<int> RunAsync(HostOptions options, ConsoleLog log, CancellationToken ct)
        {
            // Modo projeto: --project, ou --scripts apontando para uma pasta com modbridge.project.json.
            string? projectDir = null;
            if (options.ProjectDirectory is { } projectArg)
            {
                projectDir = Path.GetFullPath(projectArg);
            }
            else if (options.ScriptsDirectory is { } scriptsArg && ScriptProject.IsProject(scriptsArg))
            {
                projectDir = Path.GetFullPath(scriptsArg);
            }

            if (projectDir is not null)
            {
                return await RunProjectAsync(options, projectDir, log, ct);
            }

            var scriptsDir = options.ScriptsDirectory is { } dir ? Path.GetFullPath(dir) : FindDefaultScriptsDirectory();
            log.Info($"ModBridge.Host {typeof(HostOptions).Assembly.GetName().Version?.ToString(3)} — scripts em {scriptsDir}");

            await using var client = await ConnectWithRetryAsync(options, log, ct);
            log.Info($"conectado ao bridge em {client.Address}.");

            var session = await WaitForSessionAsync(client, options.SessionId, log, ct);
            log.Info($"sessão {session.Id}: {session.Game} {session.GameVersion} — {session.Capabilities.Count} capacidade(s): {session.Capabilities}");

            var hostOptions = new ScriptHostOptions
            {
                ScriptsDirectory = scriptsDir,
                WatchForChanges = !options.NoWatch && !options.Once,
                StateDirectory = options.PersistState && !options.Once ? Path.Combine(scriptsDir, ".state") : null,
                Log = log.ForCategory("scripts"),
            };

            await using var scripts = new ScriptHost(client, session, hostOptions);
            await scripts.StartAsync(ct);

            using var run = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var filter = new EventFilter();
            var pump = scripts.PumpEventsAsync(
                filter,
                e =>
                {
                    if (options.PrintEvents)
                    {
                        Console.WriteLine("  evento " + e);
                    }

                    if (e.Is(EventTypes.SessionOpened) || e.Is(EventTypes.SessionClosed))
                    {
                        _ = HandleSessionChangeAsync(client, scripts, options.SessionId, e, log, run.Token);
                    }
                },
                run.Token);

            var tickInterval = TimeSpan.FromMilliseconds(options.TickMs);
            var ticks = await scripts.RunTickLoopAsync(tickInterval, options.Once ? options.OnceTicks : 0, ct);
            if (options.Once)
            {
                // Dá um tick de folga para o último ser processado antes de parar.
                await Task.Delay(tickInterval, CancellationToken.None);
            }

            run.Cancel();
            try
            {
                await pump;
            }
            catch (OperationCanceledException)
            {
            }

            await scripts.StopAsync(CancellationToken.None);
            log.Info($"host encerrado após {ticks} tick(s); erros de script: {scripts.ErrorCount}; recargas: {scripts.ReloadCount}.");
            return options.Once && scripts.ErrorCount > 0 ? 1 : 0;
        }

        /// <summary>Modo projeto: <see cref="ProjectHost"/> com laço de ticks e bomba de eventos.</summary>
        private static async Task<int> RunProjectAsync(HostOptions options, string projectDir, ConsoleLog log, CancellationToken ct)
        {
            ScriptProject project;
            try
            {
                project = ScriptProject.Load(projectDir);
            }
            catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                log.Error(ex.Message);
                return 2;
            }

            var manifest = project.Manifest;
            log.Info($"ModBridge.Host {typeof(HostOptions).Assembly.GetName().Version?.ToString(3)} — projeto '{manifest.Name}' em {project.Directory}");

            await using var client = await ConnectWithRetryAsync(options, log, ct);
            log.Info($"conectado ao bridge em {client.Address}.");

            var wantedSession = options.SessionId ?? (string.IsNullOrEmpty(manifest.Session) ? null : manifest.Session);
            var session = await WaitForSessionAsync(client, wantedSession, log, ct);
            log.Info($"sessão {session.Id}: {session.Game} {session.GameVersion} — {session.Capabilities.Count} capacidade(s): {session.Capabilities}");

            var hostOptions = new ProjectHostOptions
            {
                ProjectDirectory = project.Directory,
                WatchForChanges = !options.NoWatch && !options.Once,
                PersistState = options.PersistState && !options.Once,
                Log = log.ForCategory("projeto"),
            };

            await using var host = new ProjectHost(client, session, hostOptions);
            if (options.PrintEvents)
            {
                host.EventReceived += (_, e) => Console.WriteLine("  evento " + e);
            }

            var build = await host.StartAsync(ct);
            LogBrains(host, log);

            using var run = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var pump = host.PumpEventsAsync(run.Token);

            var tickMs = options.TickMsSpecified ? options.TickMs : host.Project.Manifest.TickMs;
            var tickInterval = TimeSpan.FromMilliseconds(Math.Max(1, tickMs));
            var ticks = await host.RunTickLoopAsync(tickInterval, options.Once ? options.OnceTicks : 0, ct);
            if (options.Once)
            {
                // Dá um tick de folga para o último ser processado antes de parar.
                await Task.Delay(tickInterval, CancellationToken.None);
            }

            run.Cancel();
            try
            {
                await pump;
            }
            catch (OperationCanceledException)
            {
            }

            await host.StopAsync(CancellationToken.None);
            log.Info(
                $"host encerrado após {ticks} tick(s); versão {host.LastBuild?.Version ?? 0}; "
                + $"erros: {host.ErrorCount}; recargas: {host.ReloadCount}.");
            return options.Once && (host.ErrorCount > 0 || !build.Success) ? 1 : 0;
        }

        /// <summary>Lista os cérebros (<c>[Brain]</c>) da versão carregada: nome, perfil de IA e ritmo.</summary>
        private static void LogBrains(ProjectHost host, ConsoleLog log)
        {
            var brains = host.ListBrains();
            if (brains.Count == 0)
            {
                return;
            }

            log.Info($"{brains.Count} cérebro(s) de IA (motor-llm; sem o motor, cada um usa o próprio Fallback):");
            foreach (var brain in brains)
            {
                var rhythm = brain.EveryMs > 0 ? $"a cada {brain.EveryMs} ms" : "só por evento/manual";
                var wakeOn = brain.WakeOn.Count > 0 ? $"; acorda com {string.Join(", ", brain.WakeOn)}" : string.Empty;
                var flags = (brain.DryRun ? "; só registra (DryRun)" : string.Empty)
                            + (brain.Running ? string.Empty : "; parado");
                log.Info($"  cérebro '{brain.Name}' ({brain.TypeName}): perfil {brain.Profile ?? "padrão do projeto"}, {rhythm}{wakeOn}{flags}");
            }
        }

        private static async Task<ModBridgeClient> ConnectWithRetryAsync(HostOptions options, ConsoleLog log, CancellationToken ct)
        {
            var clientOptions = new ModBridgeClientOptions { Address = options.Control };
            var announced = false;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    return await ModBridgeClient.ConnectAsync(clientOptions, ct);
                }
                catch (ModBridgeException ex)
                {
                    if (!announced)
                    {
                        log.Warn($"bridge indisponível ({ex.Message}); tentando de novo a cada segundo...");
                        announced = true;
                    }
                }
                catch (FormatException ex)
                {
                    throw new ArgumentException(ex.Message, ex);
                }

                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }

        private static async Task<GameSession> WaitForSessionAsync(
            ModBridgeClient client,
            string? sessionId,
            ConsoleLog log,
            CancellationToken ct)
        {
            var announced = false;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    return await client.GetSessionAsync(sessionId, ct);
                }
                catch (ModBridgeFailedPreconditionException ex)
                {
                    throw new InvalidOperationException(ex.Message + " (use --session <id>)", ex);
                }
                catch (ModBridgeException ex)
                {
                    if (!announced)
                    {
                        log.Info($"esperando uma sessão de jogo{(sessionId is null ? string.Empty : $" '{sessionId}'")}... ({ex.Message})");
                        announced = true;
                    }
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            }
        }

        private static async Task HandleSessionChangeAsync(
            ModBridgeClient client,
            ScriptHost scripts,
            string? wantedSession,
            GameEvent e,
            ConsoleLog log,
            CancellationToken ct)
        {
            try
            {
                if (e.Is(EventTypes.SessionClosed))
                {
                    if (e.Session == scripts.Session.Id)
                    {
                        log.Warn($"a sessão {e.Session} fechou; esperando o jogo voltar...");
                    }

                    return;
                }

                if (wantedSession is not null && e.Session != wantedSession)
                {
                    return;
                }

                if (await scripts.Session.IsAliveAsync(ct))
                {
                    return;
                }

                var session = await client.GetSessionAsync(e.Session, ct);
                scripts.Session = session;
                log.Info($"nova sessão {session.Id} ({session.Game}); reiniciando os scripts.");
                await scripts.ReloadAllAsync(force: true, ct);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                log.Warn($"não foi possível trocar de sessão: {ex.Message}");
            }
        }

        /// <summary>Procura <c>host/scripts</c> subindo a partir do diretório atual e da pasta do app.</summary>
        private static string FindDefaultScriptsDirectory()
        {
            foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                var dir = new DirectoryInfo(start);
                for (var depth = 0; dir is not null && depth < 10; depth++, dir = dir.Parent)
                {
                    if (File.Exists(Path.Combine(dir.FullName, "ModBridge.sln"))
                        && Directory.Exists(Path.Combine(dir.FullName, "scripts")))
                    {
                        return Path.Combine(dir.FullName, "scripts");
                    }

                    var hostScripts = Path.Combine(dir.FullName, "host", "scripts");
                    if (Directory.Exists(hostScripts))
                    {
                        return hostScripts;
                    }
                }
            }

            return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "scripts"));
        }
    }
}
