using System.IO;
using System.Windows;
using System.Windows.Threading;
using ModBridge.Runtime;
using ModBridge.Studio.Services;
using ModBridge.Studio.Settings;

namespace ModBridge.Studio;

/// <summary>
/// Aplicativo WPF do ModBridge (um único <c>ModBridge.exe</c>): instância única, bridge supervisionado + projeto
/// ativo em segundo plano (<see cref="RuntimeService"/>), status da IA local (<see cref="AiService"/>), ícone na
/// bandeja (<see cref="TrayIcon"/>) e a janela do Studio (<see cref="global::ModBridge.Studio.MainWindow"/>), que pode
/// ficar escondida na bandeja.
/// </summary>
public partial class App : Application, ITrayHost, IAppHost
{
    private SingleInstance? _instance;
    private SettingsStore? _settings;
    private RuntimeService? _runtime;
    private AiService? _ai;
    private AudioStudioService? _audio;
    private global::ModBridge.Studio.MainWindow? _window;
    private TrayIcon? _tray;
    private bool _exiting;

    /// <summary>Primeira vez numa pasta nova, com configurações na pasta de antes: oferece trazê-las.</summary>
    private static void OfferOldSettings()
    {
        try
        {
            var (now, before) = (ModBridgeHome.Directory, ModBridgeHome.Resolve(null));
            if ((!ModBridgeHome.IsPortable && now != ModBridgeHome.SharedDirectory) || !PortableImport.IsAvailable(now, before))
            {
                return;
            }

            var answer = MessageBox.Show(
                $"Esta cópia do ModBridge guarda tudo em {now}.\n\n"
                + $"Quer trazer as configurações, o áudio, os avatares e a memória dos personagens que você já usava?\n\nEles são copiados de {before}, que fica como está.",
                "ModBridge",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes)
            {
                PortableImport.Import(now, before, MotorLocator.Beside(Environment.ProcessPath) is not null);
            }
            else
            {
                PortableImport.Decline(now);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StudioDiagnostics.Write("trazer as configurações de antes", ex);
        }
    }

    /// <summary><c>ModBridge.exe compilar &lt;pasta&gt;</c>: compila o mod, guarda e sai, sem janela (RuntimeService.CompileElsewhereAsync).</summary>
    internal const string CompileCommand = "compilar";

    private async Task CompileAndExitAsync(string project)
    {
        var done = false;
        try
        {
            done = await Task.Run(() => ModBridge.Scripting.ProjectHost.CompileAheadAsync(project, RuntimeService.CompiledDirectory));
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("compilar o mod", ex);
        }

        Shutdown(done ? 0 : 1);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // A pasta de dados já escolhida ("dados" ao lado do ModBridge.exe ou a do ProgramData): antes de tudo — log, configurações e o bridge filho
        // (que herda MODBRIDGE_HOME) passam a usar essa pasta.
        var homeKnown = ModBridgeHome.ApplyKnownLocation();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            StudioDiagnostics.Write("erro não tratado", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            StudioDiagnostics.Write("tarefa com erro não observado", args.Exception);
            args.SetObserved();
        };
        global::ModBridge.Runtime.ConnectorKnowledge.Use();
        base.OnStartup(e);

        // "ModBridge.exe mcp --project <pasta>": servidor MCP das ferramentas de IA por stdio — sem janela, sem bandeja,
        // sem WebView e fora da instância única (App.Mcp.cs).
        var link = StartupOptions.IsLink(e.Args);
        if (!link && global::ModBridge.Mcp.McpProgram.IsMcpCommand(e.Args))
        {
            StartMcpServer(e.Args);
            return;
        }

        if (!link && e.Args is [CompileCommand, var project])
        {
            _ = CompileAndExitAsync(project);
            return;
        }

        // A versão nova diz quem é antes de entrar no lugar desta (Updater.ProbeCommand).
        if (!link && e.Args is [ModBridge.Runtime.Updates.Updater.ProbeCommand, var answer])
        {
            File.WriteAllText(answer, ModBridge.Runtime.Updates.ReleaseVersion.Current.ToString());
            Shutdown(0);
            return;
        }

        var startup = StartupOptions.Parse(e.Args);
        using (var self = System.Diagnostics.Process.GetCurrentProcess())
        {
            ProcessResponsiveness.Keep(self);
        }


        // 1. Instância única: a segunda repassa os argumentos (mostrar a janela / abrir o projeto) e sai.
        try
        {
            _instance = SingleInstance.TryAcquire(RuntimeService.TestInstance ?? "default", startup.ToArgs(), OnSecondInstance);
            if (_instance is null)
            {
                Shutdown(0);
                return;
            }
        }
        catch (Exception ex)
        {
            // Sem a trava (ex.: mutex inacessível): segue como instância normal.
            StudioDiagnostics.Write("instância única", ex);
        }

        // Ninguém escolheu ainda. Quem já usava e abre com o Windows, na bandeja, segue na pasta de antes, sem pergunta no logon.
        if (!homeKnown && !(startup.Tray && PortableImport.HasSettings(ModBridgeHome.Directory)) && !DataLocationWindow.Ask())
        {
            Shutdown(0);
            return;
        }

        if (!startup.Tray)
        {
            OfferOldSettings();
        }

        // Antes de qualquer leitura dos conectores: uma troca pode ter parado no meio.
        new ModBridge.Runtime.Updates.ConnectorStore(ModBridge.Installers.Connectors.StoreDirectory).Recover();
        _settings = new SettingsStore();
        _runtime = new RuntimeService(_settings);
        _ai = new AiService(_settings);
        _audio = new AudioStudioService(_runtime);

        try
        {
            _tray = new TrayIcon(this, _runtime, _ai, _audio);
        }
        catch (Exception ex)
        {
            // Sem bandeja, fechar a janela encerra o app (IAppHost.TrayAvailable = falso).
            StudioDiagnostics.Write("ícone da bandeja", ex);
            _tray = null;
        }

        _window = new global::ModBridge.Studio.MainWindow(_settings, _runtime, _ai, _audio, this, startup.ProjectDirectory, startup.Mode ?? (startup.Play is null ? null : StudioMode.Play));
        this.MainWindow = _window;
        _window.Closed += OnMainWindowClosed;
        if (startup.Invite is { } invite)
        {
            _window.OpenInviteFromShell(invite);
        }

        _runtime.StatusChanged += () => OnUi(() => _tray?.Refresh());
        _runtime.GamesChanged += _ => OnUi(() => _tray?.Refresh());
        _runtime.GameConnected += status => OnUi(() => _tray?.NotifyGame(status, connected: true, GameNotificationsEnabled()));
        _runtime.GameConnected += _ => OnUi(() => _window?.OnGameConnected());
        _runtime.GameDisconnected += status => OnUi(() => _tray?.NotifyGame(status, connected: false, GameNotificationsEnabled()));
        _ai.StatusChanged += _ => OnUi(() => _tray?.Refresh());
        _audio.Changed += () => OnUi(() => _tray?.Refresh());

        // --tray: só a bandeja (a janela e o WebView2 só são criados ao abrir o Studio).
        if ((!startup.Tray && startup.Play is null) || _tray is null)
        {
            _window.Show();
        }

        // 2–4. Bridge (processo filho), monitor de jogos e agente do projeto ativo, em segundo plano.
        _ = StartRuntimeAsync(_runtime, startup.Play);

        // 5. IA local: status do motor-llm (e abrir o motor junto, se configurado).
        _ = StartAiAsync(_ai);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Logoff/desligamento: sai sem perguntar nada (o Job Object derruba o bridge junto com o app).
        _window?.PrepareForSessionEnd();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Garante que o ícone sai da bandeja (senão fica um "fantasma" até passar o mouse).
        _tray?.Dispose();
        _tray = null;
        _instance?.Dispose();
        _instance = null;
        base.OnExit(e);
    }

    private async Task StartRuntimeAsync(RuntimeService runtime, string? play)
    {
        try
        {
            await runtime.StartAsync();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("iniciar o segundo plano", ex);
        }

        if (play is not null)
        {
            await PlayAsync(play);
        }
    }

    /// <summary>O atalho de um jogo: abre sem janela. O que faltar aparece na tela Jogar.</summary>
    private async Task PlayAsync(string game)
    {
        string problem;
        try
        {
            var result = await _runtime!.PlayAsync(game, CancellationToken.None);
            if (result.Success)
            {
                OnUi(() => _tray?.ShowNotification("ModBridge", result.Message));
                return;
            }

            problem = result.Message;
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("abrir o jogo pelo atalho", ex);
            problem = Rpc.JsonRpcHost.Describe(ex);
        }

        OnUi(() =>
        {
            _window?.OpenPageFromShell("jogar");
            _tray?.ShowNotification("O jogo não abriu", problem, System.Windows.Forms.ToolTipIcon.Warning);
        });
    }

    private static async Task StartAiAsync(AiService ai)
    {
        try
        {
            await ai.StartAsync();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("iniciar a IA local", ex);
        }
    }

    private bool GameNotificationsEnabled() => _settings?.Current.GameNotifications ?? true;

    private void OnUi(Action action)
    {
        if (_exiting || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        Dispatcher.InvokeAsync(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("bandeja", ex);
            }
        });
    }

    /// <summary>Outra execução do ModBridge.exe repassou os argumentos (thread do pool).</summary>
    private void OnSecondInstance(string[] args)
    {
        OnUi(() =>
        {
            var options = StartupOptions.Parse(args);
            if (_window is null)
            {
                return;
            }

            if (options.Invite is { } invite)
            {
                _window.OpenInviteFromShell(invite);
            }
            else if (options.Play is { } game)
            {
                _ = PlayAsync(game);
            }
            else if (options.ProjectDirectory is not null)
            {
                _window.OpenProjectFromShell(options.ProjectDirectory);
            }
            else if (options.Mode is { } mode)
            {
                _window.RequestMode(mode);
            }
            else if (!options.Tray)
            {
                _window.ShowStudio();
            }

            // Só --tray (ex.: iniciar com o Windows com o app já aberto): nada a fazer.
        });
    }

    private void OnMainWindowClosed(object? sender, EventArgs e) => _ = ExitAsync();

    /// <summary>A janela fechou de verdade (Sair, ou fechar sem a opção "fechar para a bandeja"): encerra tudo.</summary>
    private async Task ExitAsync()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        _tray?.Dispose();
        _tray = null;
        if (_audio is { } audio)
        {
            try
            {
                // Primeiro o microfone: fecha antes de qualquer outra coisa.
                await audio.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("encerrar a escuta", ex);
            }
        }

        var runtime = _runtime;
        if (runtime is not null)
        {
            try
            {
                // Agente (OnStop dos scripts), monitor e bridge (só encerra se for nosso).
                await runtime.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15));
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("encerrar o segundo plano", ex);
            }
        }

        var ai = _ai;
        if (ai is not null)
        {
            try
            {
                await ai.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("encerrar a IA local", ex);
            }
        }

        _instance?.Dispose();
        _instance = null;
        if (_window is { } window)
        {
            await window.Updates.FinishAsync(window.Mode);
        }

        Shutdown();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        StudioDiagnostics.Write("erro na interface", e.Exception);
        if (Current?.MainWindow is global::ModBridge.Studio.MainWindow window)
        {
            window.ReportInternalError(e.Exception);
        }

        // O Studio continua aberto: o erro vai para o Console e para %LOCALAPPDATA%\ModBridge\studio.log.
        e.Handled = true;
    }

    // ------------------------------------------------------------------ IAppHost (janela)

    bool IAppHost.TrayAvailable => _tray is not null && !_exiting;

    void IAppHost.ShowNotification(string title, string text) => _tray?.ShowNotification(title, text);

    // ------------------------------------------------------------------ ITrayHost (menu da bandeja)

    void ITrayHost.ShowStudio() => _window?.ShowStudio();

    void ITrayHost.OpenActiveProjectInStudio()
    {
        var active = _runtime?.GetStatus().ActiveProject;
        if (_window is null)
        {
            return;
        }

        if (active is null)
        {
            _window.ShowStudio();
        }
        else
        {
            _window.OpenProjectFromShell(active);
        }
    }

    void ITrayHost.RunActiveProject() => _ = RunActiveProjectAsync();

    void ITrayHost.StopActiveProject() => _ = StopActiveProjectAsync();

    void ITrayHost.SetStartWithWindows(bool enabled)
    {
        try
        {
            _runtime?.SetStartWithWindows(enabled);
        }
        catch (StudioException ex)
        {
            _tray?.ShowNotification("Iniciar com o Windows", ex.Message, System.Windows.Forms.ToolTipIcon.Warning);
        }
    }

    void ITrayHost.Exit() => _window?.RequestExit();

    void ITrayHost.OpenAiDialog() => _window?.OpenAiDialogFromShell();

    void ITrayHost.OpenAudioDialog() => _window?.OpenAudioDialogFromShell();

    void ITrayHost.OpenDiagnostics() => _window?.OpenDiagnosticsFromShell();

    void ITrayHost.StartMotor()
    {
        var ai = _ai;
        if (ai is null)
        {
            return;
        }

        var result = ai.StartMotor();
        _tray?.ShowNotification(
            "IA local",
            result.Message,
            result.Started ? System.Windows.Forms.ToolTipIcon.Info : System.Windows.Forms.ToolTipIcon.Warning);
    }

    private async Task RunActiveProjectAsync()
    {
        var runtime = _runtime;
        if (runtime is null)
        {
            return;
        }

        try
        {
            await runtime.StartAgentByUserAsync();
        }
        catch (StudioException ex)
        {
            _tray?.ShowNotification("Projeto ativo", ex.Message, System.Windows.Forms.ToolTipIcon.Warning);
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("executar o projeto ativo", ex);
        }
    }

    private async Task StopActiveProjectAsync()
    {
        var window = _window;
        if (window is null)
        {
            return;
        }

        try
        {
            await window.Rpc.StopActiveProjectAsync();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("parar o projeto ativo", ex);
        }
    }
}
