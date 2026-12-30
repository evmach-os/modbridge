using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Navigation;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using ModBridge.Studio.Rpc;
using ModBridge.Studio.Services;
using ModBridge.Studio.Settings;
using ModBridge.Runtime;

namespace ModBridge.Studio;

/// <summary>
/// Janela do Studio: um WebView2 ocupando tudo, servindo <c>&lt;saída&gt;/wwwroot</c> em
/// <c>https://studio.modbridge/</c> (host virtual, sem rede). Compõe os serviços e a ponte JSON-RPC.
/// Dois modos: <c>studio</c> (criar) e <c>jogar</c> (sem editor nem Roslyn; escondida, solta o WebView2 inteiro).
/// Com "fechar para a bandeja" ligado, fechar só esconde (o bridge e o projeto ativo continuam); Sair (bandeja)
/// encerra de verdade, perguntando antes se houver arquivos não salvos.
/// </summary>
public partial class MainWindow : Window, IStudioShell
{
    private const string VirtualHost = "studio.modbridge";
    private const string Origin = "https://" + VirtualHost + "/";
    private const string WebView2DownloadUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";

#if DEBUG
    private const bool DebugBuild = true;
#else
    private const bool DebugBuild = false;
#endif

    private readonly SettingsStore _settings;
    private readonly JsonRpcHost _rpc;
    private readonly ConsoleSink _console;
    private readonly LanguageHost _language;
    private readonly ProjectService _projects;
    private readonly BridgeService _bridge;
    private readonly RunService _run;
    private readonly ExamplesService _examples;
    private readonly StudioRpc _studioRpc;
    private readonly RuntimeService _runtime;
    private readonly AiService _ai;
    private readonly AiStudioService _aiStudio;
    private readonly CodingService _coding;
    private readonly ModCreationService _mods;
    private readonly BlenderService _blender;
    private readonly VideoPreview _videoPreview = new();
    private readonly MemoryStudioService _memory;
    private readonly IAppHost _app;

    private int _dirtyCount;
    private bool _closeConfirmed;
    private DateTime? _closeRequestedAt;
    private bool _shutdownStarted;
    private bool _shutdownDone;
    private bool _webReady;
    private bool _coreConfigured;
    private bool _autoConnectStarted;
    private readonly CoopStudioService _coop;
    private readonly UpdateStudioService _updates;
    private readonly ConnectorStudioService _connectors;
    private readonly PerformanceStudioService _performance;

    /// <summary>
    /// No modo jogar a tela se desenha sem a placa de vídeo, que fica toda para o jogo: são uns 95 MB a menos (de 280 para 186), e a
    /// tela não gasta mais processador. Vale até o programa fechar, mesmo trocando de modo: o WebView2 não aceita mudar isto aberto.
    /// </summary>
    private readonly bool _withoutGpu;
    private bool _exitRequested;
    private bool _pageReady;
    private string? _pendingProject;
    private bool _pendingAiDialog;
    private string? _pendingPage;
    private WebView2? _web;
    private string _mode;
    private readonly bool _modeGiven;
    private WindowState _restoreState = WindowState.Normal;

    /// <param name="settings">Configurações compartilhadas com o app (bandeja/segundo plano).</param>
    /// <param name="runtime">Bridge supervisionado, projeto ativo e jogos (vive mais que a janela visível).</param>
    /// <param name="ai">IA local: status do motor-llm, modelos, rastro (vive mais que a janela visível).</param>
    /// <param name="audio">A escuta do microfone e do jogo (vive mais que a janela visível).</param>
    /// <param name="app">Bandeja (notificações, se dá para esconder a janela).</param>
    /// <param name="startupProject">Projeto de <c>--project</c>, aberto quando a página carregar.</param>
    /// <param name="mode">Modo pedido por <c>--jogar</c>/<c>--studio</c>; nulo = o guardado nas configurações.</param>
    internal MainWindow(SettingsStore settings, RuntimeService runtime, AiService ai, AudioStudioService audio, IAppHost app, string? startupProject, string? mode)
    {
        _modeGiven = mode is not null;
        _mode = mode ?? StudioMode.Normalize(settings.Current.Mode) ?? StudioMode.Studio;
        InitializeComponent();

        _settings = settings;
        _runtime = runtime;
        _ai = ai;
        _app = app;
        _pendingProject = startupProject;
        _rpc = new JsonRpcHost(Dispatcher, Origin);
        _console = new ConsoleSink(_rpc);
        _withoutGpu = _mode == StudioMode.Play;
        _language = new LanguageHost(_settings.Current.CompletionEnabled) { Enabled = _mode == StudioMode.Studio };
        _projects = new ProjectService(_language, _settings, _rpc, _console);
        _bridge = new BridgeService(_rpc, _settings, _console, () => _runtime.ControlAddress);
        _run = new RunService(_projects, _bridge, _rpc, _console, _runtime);
        _examples = new ExamplesService(Path.Combine(AppContext.BaseDirectory, "examples"));
        _aiStudio = new AiStudioService(_rpc, _ai, _projects, _bridge, _run, _runtime, _console);
        _memory = new MemoryStudioService(_projects, _run, _runtime);
        _studioRpc = new StudioRpc(_rpc, this, _settings, _projects, _language, _bridge, _run, _examples, _runtime, _ai, _aiStudio, _memory, DebugBuild);
        _coding = new CodingService(_rpc, _projects, _aiStudio);
        _mods = new ModCreationService(_rpc, _settings, _projects, _examples, _coding, _run, _bridge, _runtime, _aiStudio);
        _blender = new BlenderService(_rpc, _settings, _aiStudio, _console) { VideoPreview = _videoPreview };
        _ = new SkyrimLiveService(_rpc, _bridge, _memory);
        audio.Register(_rpc);
        _coop = new CoopStudioService(_rpc, _bridge, _console);
        _ = new DiagnosticsStudioService(_rpc, _runtime, _ai, audio, this, () => _coop.Friends);
        _performance = new PerformanceStudioService(_rpc, this, () => _runtime.ControlAddress);
        _connectors = new ConnectorStudioService(_rpc, _runtime);
        _updates = new UpdateStudioService(_rpc, _runtime, WhatIsHappening, () => Dispatcher.InvokeAsync(RequestExit), (title, text) =>
            Dispatcher.InvokeAsync(() =>
            {
                if (!IsVisible)
                {
                    _app.ShowNotification(title, text);
                }
            }));
        _run.HostChanged += audio.SetManualHost;
        _runtime.ReapplySkyrimAvatars = _blender.ReapplyAvatarsAsync;
        _rpc.HandlerFailed += (method, ex) =>
        {
            StudioDiagnostics.Write("rpc " + method, ex);
            _console.Error("studio", $"{method}: {JsonRpcHost.Describe(ex)}");
        };

        // Segundo plano → painéis: log (bridge, agente, instalação), compilações/erros/eventos do projeto ativo, e
        // reconexão do painel Execução quando o bridge supervisionado (re)inicia.
        _runtime.LogWritten += (level, category, message) => _console.Write(level, category, message);
        _runtime.AgentBuilt += (result, directory) => _run.ReportAgentBuild(result, directory);
        _runtime.AgentScriptError += (error, directory) => _run.ReportAgentScriptError(error, directory);
        _runtime.AgentEventReceived += e => _bridge.PublishExternalEvent(e);
        _runtime.BridgeReady += () => _bridge.OnRuntimeBridgeReady();
        _ai.LogWritten += (level, category, message) => _console.Write(level, category, message);

        var settingsNow = _settings.Current;
        Title = StudioMode.AppName(_mode);
        ApplyTheme(settingsNow.Theme);
        ApplyPlacement(settingsNow.Window);
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized)
            {
                _restoreState = WindowState;
            }
        };
        Loaded += OnLoaded;
    }

    internal StudioRpc Rpc => _studioRpc;

    internal UpdateStudioService Updates => _updates;

    private ModBridge.Runtime.Updates.SwapFacts WhatIsHappening()
    {
        ModBridge.Coop.IInviteDoor room = _coop;
        return new(room.Busy, room.InRoom, _coding.IsRunning || _blender.IsRunning, _ai.Status);
    }

    // ------------------------------------------------------------------ bandeja / outra instância

    /// <summary>Mostra e traz a janela para a frente (bandeja, outra instância).</summary>
    internal void ShowStudio()
    {
        if (_shutdownStarted)
        {
            return;
        }

        if (!IsVisible)
        {
            Show();
            Wake();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = _restoreState;
        }

        Activate();
        // Traz para a frente mesmo com outra janela em foco (o clique na bandeja dá esse direito ao app).
        var topmost = Topmost;
        Topmost = true;
        Topmost = topmost;
        Focus();
    }

    /// <summary>Abre um projeto pedido de fora (--project, outra instância, bandeja): pela página, que pergunta o resto.</summary>
    internal void OpenProjectFromShell(string directory)
    {
        if (_mode != StudioMode.Studio)
        {
            _pendingProject = directory;
            SetMode(StudioMode.Studio);
        }

        ShowStudio();
        if (_pageReady)
        {
            _rpc.Notify("app/openProject", new OpenProjectRequestDto(directory));
        }
        else
        {
            _pendingProject = directory;
        }
    }

    // ------------------------------------------------------------------ modo

    public string Mode => _mode;

    public bool AskMode => !_modeGiven && _settings.Current.Mode.Length == 0;

    public void SetMode(string mode)
    {
        if (mode == _mode)
        {
            return;
        }

        _mode = mode;
        _language.Enabled = mode == StudioMode.Studio;
        Title = StudioMode.AppName(mode);
        _dirtyCount = 0;
        if (_webReady)
        {
            _pageReady = false;
            _web?.CoreWebView2?.Reload();
        }
    }

    /// <summary>Outro atalho pediu o outro modo: a página pergunta pelos arquivos não salvos antes de trocar.</summary>
    internal void RequestMode(string mode)
    {
        if (mode != _mode && _pageReady)
        {
            _rpc.Notify("app/requestMode", new ModeParams(mode));
        }
        else
        {
            SetMode(mode);
        }

        ShowStudio();
    }

    /// <summary>Abre uma tela (bandeja, atalho de um jogo que não abriu).</summary>
    internal void OpenPageFromShell(string page)
    {
        _pendingPage = page;
        ShowStudio();
        if (_pageReady)
        {
            _pendingPage = null;
            _rpc.Notify("app/openPage", new { page });
        }
    }

    /// <summary>Um convite de um link: só o mostra. Entrar é um clique da pessoa.</summary>
    internal void OpenInviteFromShell(string invite)
    {
        _coop.Opened(invite);
        OpenPageFromShell("amigos");
    }

    public string? TakeStartPage()
    {
        var page = _pendingPage;
        _pendingPage = null;
        return page;
    }

    /// <summary>
    /// No modo jogar, com um jogo aberto, a janela não faz falta: some e devolve a memória. Com uma sala de co-op ela fica: é nela que
    /// aparecem os pedidos para entrar.
    /// </summary>
    internal void OnGameConnected()
    {
        ModBridge.Coop.IInviteDoor room = _coop;
        if (!room.InRoom && !room.Busy && _mode == StudioMode.Play && _settings.Current.CloseOnPlay && _app.TrayAvailable && IsVisible && !_shutdownStarted)
        {
            SavePlacement();
            Hide();
            Sleep();
        }
    }

    /// <summary>Janela escondida: no modo jogar o WebView2 fecha; no Studio (abas abertas) só solta o que der.</summary>
    private void Sleep()
    {
        SetQuiet(true);
        if (_mode == StudioMode.Play)
        {
            ReleaseWebView();
        }
        else if (_web?.CoreWebView2 is { } core)
        {
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
        }
    }

    private void SetQuiet(bool quiet)
    {
        _runtime.SetQuiet(quiet);
        _ai.SetQuiet(quiet);
        _bridge.SetQuiet(quiet);
    }

    private void Wake()
    {
        SetQuiet(false);
        if (_web?.CoreWebView2 is { } core)
        {
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        else if (IsLoaded && _web is null)
        {
            _ = InitializeWebViewAsync();
        }
    }

    private void ReleaseWebView()
    {
        if (_web is not { } web)
        {
            return;
        }

        _webReady = false;
        _pageReady = false;
        _coreConfigured = false;
        _web = null;
        _rpc.Detach();
        _ = _performance.StopLiveAsync();
        WebHost.Child = null;
        web.Dispose();
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    /// <summary>Abre a tela IA (bandeja).</summary>
    internal void OpenAiDialogFromShell()
    {
        ShowStudio();
        if (_pageReady)
        {
            _rpc.Notify("app/openAiDialog", null);
        }
        else
        {
            _pendingAiDialog = true;
        }
    }

    /// <summary>Abre a tela Áudio (bandeja). Com a página ainda carregando, só mostra o Studio.</summary>
    internal void OpenAudioDialogFromShell()
    {
        ShowStudio();
        if (_pageReady)
        {
            _rpc.Notify("app/openAudioDialog", null);
        }
    }

    /// <summary>Abre o diagnóstico (bandeja). Com a página ainda carregando, só mostra o Studio.</summary>
    internal void OpenDiagnosticsFromShell()
    {
        ShowStudio();
        if (_pageReady)
        {
            _rpc.Notify("app/openDiagnostics", null);
        }
    }

    /// <summary>Sair (bandeja): encerra de verdade, perguntando antes se houver arquivos não salvos.</summary>
    internal void RequestExit()
    {
        if (_shutdownStarted)
        {
            return;
        }

        _exitRequested = true;
        if (_dirtyCount > 0 && _webReady)
        {
            // A pergunta (Salvar tudo / Sair sem salvar / Cancelar) aparece na janela.
            ShowStudio();
        }

        Close();
    }

    /// <summary>Logoff/desligamento do Windows: fechar sem perguntar e sem esconder na bandeja.</summary>
    internal void PrepareForSessionEnd()
    {
        _exitRequested = true;
        _closeConfirmed = true;
    }

    private void HideToTray()
    {
        SavePlacement();
        Hide();
        Sleep();
        if (!_settings.Current.TrayHintShown)
        {
            _settings.Update(s => s.TrayHintShown = true);
            _app.ShowNotification(
                "O ModBridge continua na bandeja",
                "O seu mod continua ligado. Clique no ícone para abrir a janela; para encerrar, use Sair no menu dele.");
        }
    }

    // ------------------------------------------------------------------ WebView2

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await InitializeWebViewAsync();
        if (!_autoConnectStarted && _settings.Current.AutoConnect)
        {
            _autoConnectStarted = true;
            _bridge.StartAutoConnect();
        }
    }

    private async Task InitializeWebViewAsync()
    {
        HideError();

        string? runtimeVersion = null;
        try
        {
            runtimeVersion = CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
        }
        catch (Exception ex) when (ex is COMException or FileNotFoundException or DllNotFoundException or BadImageFormatException)
        {
            StudioDiagnostics.Write("versão do WebView2", ex);
        }

        if (string.IsNullOrEmpty(runtimeVersion))
        {
            ShowRuntimeMissing();
            return;
        }

        var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (!File.Exists(Path.Combine(wwwroot, "index.html")))
        {
            ShowError(
                "Arquivos da interface não encontrados",
                $"Não achei {Path.Combine(wwwroot, "index.html")}. Recompile o projeto ModBridge.Studio (dotnet build) para copiar a pasta wwwroot.");
            return;
        }

        if (!File.Exists(Path.Combine(wwwroot, "monaco", "vs", "loader.js")))
        {
            ShowError(
                "Monaco Editor não encontrado",
                $"Não achei {Path.Combine(wwwroot, "monaco", "vs", "loader.js")}. O build baixa o Monaco do npm na primeira vez (precisa de internet nesse momento); recompile o ModBridge.Studio e veja a saída do build.");
            return;
        }

        try
        {
            var web = _web ??= new WebView2();
            WebHost.Child ??= web;
            ApplyTheme(_theme);
            if (web.CoreWebView2 is null)
            {
                var userData = ModBridgeHome.PathOf("studio-webview");
                Directory.CreateDirectory(userData);
                // Testes automatizados de UI: MODBRIDGE_STUDIO_CDP_PORT=<porta> abre o DevTools Protocol do WebView2
                // só em localhost (o runtime ignora WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS neste cenário).
                var arguments = _withoutGpu ? "--disable-gpu" : "";
                if (int.TryParse(Environment.GetEnvironmentVariable("MODBRIDGE_STUDIO_CDP_PORT"), out var cdpPort)
                    && cdpPort is > 1024 and < 65536)
                {
                    arguments += $" --remote-debugging-port={cdpPort} --remote-debugging-address=127.0.0.1";
                }

                var options = arguments.Length > 0 ? new CoreWebView2EnvironmentOptions(arguments) : null;
                var environment = await CoreWebView2Environment.CreateAsync(null, userData, options);
                await web.EnsureCoreWebView2Async(environment);
            }

            if (!ReferenceEquals(web, _web))
            {
                return; // a janela foi escondida enquanto o WebView2 abria
            }

            var core = web.CoreWebView2 ?? throw new InvalidOperationException("O WebView2 não inicializou.");
            web.ZoomFactor = _settings.Current.TextScale / 100.0;
            ConfigureCore(core, wwwroot);
            _rpc.Attach(core);
            _webReady = true;
            core.Navigate(Origin + "index.html");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowRuntimeMissing();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("iniciar WebView2", ex);
            ShowError("Falha ao iniciar o WebView2", JsonRpcHost.Describe(ex));
        }
    }

    private void ConfigureCore(CoreWebView2 core, string wwwroot)
    {
        if (_coreConfigured)
        {
            return;
        }

        _coreConfigured = true;
        var s = core.Settings;
        s.AreDevToolsEnabled = DebugBuild;
        s.AreDefaultContextMenusEnabled = DebugBuild;
        // F5/Ctrl+R/Ctrl+P etc. do navegador desligados: os atalhos são do Studio (o DevTools abre com Ctrl+Shift+I em Debug, via RPC).
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPinchZoomEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = true;
        s.IsScriptEnabled = true;
        s.IsNonClientRegionSupportEnabled = true; // app-region: drag, na barra de título da página

        core.SetVirtualHostNameToFolderMapping(VirtualHost, wwwroot, CoreWebView2HostResourceAccessKind.DenyCors);
        _videoPreview.Attach(core);
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.PermissionRequested += OnPermissionRequested;
        core.ProcessFailed += OnProcessFailed;
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase))
        {
            // Página (re)carregando: até o próximo app/init, pedidos de abrir projeto ficam guardados.
            _pageReady = false;
            _ = _performance.StopLiveAsync();
            return;
        }

        if (e.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Nunca sai do Studio: links externos vão para o navegador padrão.
        e.Cancel = true;
        OpenExternal(e.Uri);
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        OpenExternal(e.Uri);
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        var ours = e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase);
        e.State = ours && e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead
            ? CoreWebView2PermissionState.Allow
            : CoreWebView2PermissionState.Deny;
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        StudioDiagnostics.Write($"WebView2: processo falhou ({e.ProcessFailedKind})");
        switch (e.ProcessFailedKind)
        {
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                _webReady = false;
                _pageReady = false;
                _rpc.Detach();
                ShowError(
                    "O WebView2 foi encerrado",
                    "O processo do navegador embutido terminou inesperadamente. Os arquivos salvos estão no disco; feche e abra o ModBridge Studio de novo.");
                break;
            case CoreWebView2ProcessFailedKind.RenderProcessExited:
                try
                {
                    _web?.CoreWebView2?.Reload();
                }
                catch (Exception ex) when (ex is InvalidOperationException or COMException)
                {
                    StudioDiagnostics.Write("recarregar página", ex);
                }

                break;
        }
    }

    // ------------------------------------------------------------------ erro (runtime ausente etc.)

    private void ShowRuntimeMissing() => ShowError(
        "O Microsoft Edge WebView2 Runtime não está instalado",
        "O ModBridge Studio usa o WebView2 (o motor do Microsoft Edge) para mostrar o editor. Instale o WebView2 Runtime "
        + "\"Evergreen\" da Microsoft (gratuito; já vem no Windows 11 e na maioria dos Windows 10 atualizados) e clique em "
        + "Tentar de novo. Enquanto isso, o bridge, a bandeja e o projeto ativo continuam funcionando: os jogos conectam "
        + "e os scripts rodam normalmente.",
        showLink: true);

    private void ShowError(string title, string text, bool showLink = false)
    {
        ErrorTitle.Text = title;
        ErrorText.Text = text;
        ErrorLinkBlock.Visibility = showLink ? Visibility.Visible : Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Visible;
        WebHost.Visibility = Visibility.Collapsed;
        RefreshFrame();
    }

    private void HideError()
    {
        ErrorPanel.Visibility = Visibility.Collapsed;
        WebHost.Visibility = Visibility.Visible;
        RefreshFrame();
    }

    private async void OnRetryClick(object sender, RoutedEventArgs e) => await InitializeWebViewAsync();

    private void OnErrorLinkRequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        OpenExternal(e.Uri?.AbsoluteUri ?? WebView2DownloadUrl);
        e.Handled = true;
    }

    /// <summary>Erro inesperado na UI (ver <see cref="App"/>): vai para o Console.</summary>
    internal void ReportInternalError(Exception exception) =>
        _console.Error("studio", "Erro interno: " + JsonRpcHost.Describe(exception));

    // ------------------------------------------------------------------ fechar

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_shutdownDone)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        if (_shutdownStarted)
        {
            return;
        }

        // Fechar a janela (X, Alt+F4) com "fechar para a bandeja": só esconde. Sair (bandeja) segue abaixo.
        if (!_exitRequested && _app.TrayAvailable && _settings.Current.CloseToTray)
        {
            HideToTray();
            return;
        }

        if (!_closeConfirmed && _webReady && _dirtyCount > 0)
        {
            // O front-end pergunta (Salvar tudo / Descartar / Cancelar) e chama app/close {force:true}. Se a página
            // não responder, um segundo clique em fechar pergunta aqui mesmo.
            if (_closeRequestedAt is { } asked && DateTime.UtcNow - asked > TimeSpan.FromSeconds(3))
            {
                var answer = MessageBox.Show(
                    this,
                    $"Há {_dirtyCount} arquivo(s) com alterações não salvas. Fechar mesmo assim e perder as alterações?",
                    "ModBridge Studio",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (answer != MessageBoxResult.Yes)
                {
                    _closeRequestedAt = null;
                    _exitRequested = false;
                    return;
                }
            }
            else
            {
                _closeRequestedAt = DateTime.UtcNow;
                _rpc.Notify("app/closeRequested", new CloseRequestedDto(_dirtyCount));
                return;
            }
        }

        _shutdownStarted = true;
        _updates.Closing();
        SavePlacement();
        _ = ShutdownAndCloseAsync();
    }

    private async Task ShutdownAndCloseAsync()
    {
        try
        {
            var shutdown = Task.Run(async () =>
            {
                await _coop.DisposeAsync();
                await _mods.DisposeAsync();
                await _run.DisposeAsync();
                await _coding.DisposeAsync();
                await _blender.DisposeAsync();
                _aiStudio.Dispose();
                await _bridge.DisposeAsync();
                _projects.Dispose();
                _language.Dispose();
            });
            await Task.WhenAny(shutdown, Task.Delay(TimeSpan.FromSeconds(8)));
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("fechando", ex);
        }

        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnWindowsPreferenceChanged;
        _updates.Dispose();
        _connectors.Dispose();
        _performance.Dispose();
        _console.Dispose();
        _rpc.Detach();
        _shutdownDone = true;
        Close();
    }

    private void ApplyPlacement(WindowPlacement? placement)
    {
        if (placement is null)
        {
            return;
        }

        Width = Math.Max(MinWidth, placement.Width);
        Height = Math.Max(MinHeight, placement.Height);
        var left = SystemParameters.VirtualScreenLeft;
        var top = SystemParameters.VirtualScreenTop;
        var right = left + SystemParameters.VirtualScreenWidth;
        var bottom = top + SystemParameters.VirtualScreenHeight;
        var visible = placement.Left + 120 > left && placement.Left < right - 120
            && placement.Top + 40 > top && placement.Top < bottom - 60;
        if (visible)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = placement.Left;
            Top = placement.Top;
        }

        if (placement.Maximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void SavePlacement()
    {
        try
        {
            if (!IsLoaded)
            {
                // Nunca foi mostrada (iniciou só na bandeja): não há posição a guardar (Left/Top = NaN).
                return;
            }

            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (bounds.IsEmpty || double.IsNaN(bounds.Width) || double.IsNaN(bounds.Left) || double.IsNaN(bounds.Top)
                || bounds.Width < 200 || bounds.Height < 150)
            {
                return;
            }

            var maximized = WindowState == WindowState.Maximized;
            _settings.Update(s => s.Window = new WindowPlacement
            {
                Left = bounds.Left,
                Top = bounds.Top,
                Width = bounds.Width,
                Height = bounds.Height,
                Maximized = maximized,
            });
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("salvar posição da janela", ex);
        }
    }

    // ------------------------------------------------------------------ IStudioShell

    public string? PickFolder(string? title, string? initialDirectory)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = string.IsNullOrWhiteSpace(title) ? "Escolha uma pasta" : title,
            Multiselect = false,
        };
        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    public string? PickFile(string? title, string? filter)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = string.IsNullOrWhiteSpace(title) ? "Escolha um arquivo" : title,
            Filter = string.IsNullOrWhiteSpace(filter) ? "Todos os arquivos (*.*)|*.*" : filter,
            Multiselect = false,
            CheckFileExists = true,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    public string? SaveFile(string? title, string? defaultName, string? filter)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = string.IsNullOrWhiteSpace(title) ? "Salvar como" : title,
            Filter = string.IsNullOrWhiteSpace(filter) ? "Todos os arquivos (*.*)|*.*" : filter,
            FileName = defaultName ?? string.Empty,
            OverwritePrompt = true,
            AddExtension = true,
        };

        // Extensão padrão: a do primeiro filtro ("Nome|*.ext;...").
        var parts = dialog.Filter.Split('|');
        if (parts.Length > 1 && parts[1].Split(';')[0].Trim() is { } pattern && pattern.StartsWith("*.", StringComparison.Ordinal) && pattern != "*.*")
        {
            dialog.DefaultExt = pattern[2..];
        }

        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    public void SetDirtyCount(int count)
    {
        _dirtyCount = Math.Max(0, count);
        if (_dirtyCount == 0)
        {
            _closeRequestedAt = null;
        }
    }

    public void CancelCloseRequest()
    {
        _closeRequestedAt = null;
        _exitRequested = false;
        _updates.CancelClosing();
    }

    public void RequestClose(bool force)
    {
        if (force)
        {
            // Confirmado pela página (resposta ao app/closeRequested): fecha de verdade, não esconde.
            _closeConfirmed = true;
            _exitRequested = true;
        }

        Dispatcher.InvokeAsync(Close);
    }

    public string? TakeStartupProject()
    {
        _pageReady = true;
        Dispatcher.InvokeAsync(NotifyWindowState);
        var project = _pendingProject;
        _pendingProject = null;
        return project;
    }

    public bool TakePendingAiDialog()
    {
        var pending = _pendingAiDialog;
        _pendingAiDialog = false;
        return pending;
    }

    public bool OpenDevTools()
    {
#if DEBUG
        _web?.CoreWebView2?.OpenDevToolsWindow();
        return true;
#else
        return false;
#endif
    }

    public void OpenExternal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            StudioDiagnostics.Write("abrir link", ex);
        }
    }

    public void RevealInExplorer(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }

        try
        {
            if (File.Exists(full))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{full}\"") { UseShellExecute = true });
            }
            else if (Directory.Exists(full))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{full}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            StudioDiagnostics.Write("abrir no Explorer", ex);
        }
    }

}
