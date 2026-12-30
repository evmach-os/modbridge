using System.Text.Json;
using ModBridge.Scripting;
using ModBridge.Studio.Language;
using ModBridge.Studio.Services;
using ModBridge.Studio.Settings;

namespace ModBridge.Studio.Rpc;

/// <summary>
/// Todos os métodos JSON-RPC do Studio (lista e formatos em <c>README.md</c>). Cada método tem um handler tipado;
/// o <see cref="JsonRpcHost"/> cuida da serialização, da ordem e do cancelamento.
/// </summary>
internal sealed partial class StudioRpc
{
    private readonly JsonRpcHost _rpc;
    private readonly IStudioShell _shell;
    private readonly SettingsStore _settings;
    private readonly ProjectService _projects;
    private readonly LanguageHost _language;
    private readonly BridgeService _bridge;
    private readonly RunService _run;
    private readonly ExamplesService _examples;
    private readonly RuntimeService _runtime;
    private readonly AiService _ai;
    private readonly AiStudioService _aiStudio;
    private readonly MemoryStudioService _memory;
    private readonly bool _debug;
    private readonly object _notifyLock = new();
    private string? _lastRuntimeJson;
    private string? _lastAiJson;

    public StudioRpc(
        JsonRpcHost rpc,
        IStudioShell shell,
        SettingsStore settings,
        ProjectService projects,
        LanguageHost language,
        BridgeService bridge,
        RunService run,
        ExamplesService examples,
        RuntimeService runtime,
        AiService ai,
        AiStudioService aiStudio,
        MemoryStudioService memory,
        bool debug)
    {
        _rpc = rpc;
        _shell = shell;
        _settings = settings;
        _projects = projects;
        _language = language;
        _bridge = bridge;
        _run = run;
        _examples = examples;
        _runtime = runtime;
        _ai = ai;
        _aiStudio = aiStudio;
        _memory = memory;
        _debug = debug;
        Register();

        // Notificações do segundo plano (saem de threads do pool; o JsonRpcHost leva para o Dispatcher).
        _runtime.StatusChanged += NotifyRuntime;
        _runtime.GamesChanged += games => _rpc.Notify("games/changed", RuntimeService.ToDtos(games));
        _ai.StatusChanged += _ => NotifyAi();
        _ai.LoadProgress += progress => _rpc.Notify("ai/loadProgress", progress);
    }

    /// <summary><c>ai/status</c>, só quando o conteúdo muda.</summary>
    private void NotifyAi()
    {
        AiStatusDto status;
        try
        {
            status = _ai.GetStatus();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("ai/status", ex);
            return;
        }

        var json = JsonSerializer.Serialize(status, JsonRpcHost.JsonOptions);
        lock (_notifyLock)
        {
            if (json == _lastAiJson)
            {
                return;
            }

            _lastAiJson = json;
        }

        _rpc.Notify("ai/status", status);
    }

    /// <summary><c>runtime/changed</c>, só quando o conteúdo muda (o runtime avisa bastante).</summary>
    private void NotifyRuntime()
    {
        RuntimeStatusDto status;
        try
        {
            status = _runtime.GetStatus();
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("runtime/changed", ex);
            return;
        }

        var json = JsonSerializer.Serialize(status, JsonRpcHost.JsonOptions);
        lock (_notifyLock)
        {
            if (json == _lastRuntimeJson)
            {
                return;
            }

            _lastRuntimeJson = json;
        }

        _rpc.Notify("runtime/changed", status);
    }

    private void Register()
    {
        // app / configurações / diálogos
        _rpc.Handle<InitResult>("app/init", InitAsync);
        _rpc.On<DirtyParams>("app/dirty", p => _shell.SetDirtyCount(p.DirtyCount));
        _rpc.On<DirtyParams>("app/closeCancelled", p =>
        {
            _shell.SetDirtyCount(p.DirtyCount);
            _shell.CancelCloseRequest();
        });
        _rpc.On<WindowActionParams>("app/window", p => _shell.WindowAction(p.Action));
        _rpc.Handle<ModeParams, object?>("app/setMode", async (p, ct) =>
        {
            var mode = StudioMode.Normalize(p.Mode) ?? throw new StudioException("Modo desconhecido.");
            if (mode != _shell.Mode)
            {
                await CloseProjectAsync(ct);
            }

            _settings.Update(s => s.Mode = mode);
            _shell.SetMode(mode);
            return null;
        });
        _rpc.Handle<CloseParams, object?>("app/close", (p, _) => Done(() => _shell.RequestClose(p.Force)));
        _rpc.Handle<bool>("app/openDevTools", _ => Task.FromResult(_shell.OpenDevTools()));
        _rpc.Handle<UrlParams, object?>("app/openExternal", (p, _) => Done(() => _shell.OpenExternal(p.Url)));
        _rpc.Handle<PathParams, object?>("app/revealInExplorer", (p, _) => Done(() => _shell.RevealInExplorer(p.Path)));
        _rpc.Handle<SettingsPatch, StudioSettings>("settings/update", UpdateSettingsAsync);
        _rpc.Handle<RecentParams, StudioSettings>("settings/removeRecent", (p, _) => Task.FromResult(_settings.RemoveRecent(p.Directory)));
        _rpc.Handle<PickFolderParams, string?>("dialog/pickFolder", (p, _) => Task.FromResult(_shell.PickFolder(p.Title, p.InitialDirectory)));
        _rpc.Handle<PickFileParams, PathResultDto>("dialog/pickFile", (p, _) => Task.FromResult(new PathResultDto(_shell.PickFile(p.Title, FileFilters.ToWpf(p.Filters)))));
        _rpc.Handle<SaveFileParams, PathResultDto>("dialog/saveFile", (p, _) =>
            Task.FromResult(new PathResultDto(_shell.SaveFile(p.Title, p.DefaultName, FileFilters.ToWpf(p.Filters)))));

        // projeto
        _rpc.Handle<CreateProjectParams, ProjectInfoDto>("project/create", CreateProjectAsync);
        _rpc.Handle<OpenProjectParams, ProjectInfoDto>("project/open", OpenProjectAsync);
        _rpc.Handle<object?>("project/close", CloseProjectAsync);
        _rpc.Handle<ProjectInfoDto?>("project/info", _ => Task.FromResult(_projects.GetInfo()));

        // arquivos
        _rpc.Handle<PathParams, ReadFileResult>("fs/read", (p, _) => Task.FromResult(new ReadFileResult(_projects.ReadFile(p.Path))));
        _rpc.Handle<WriteFileParams, WriteFileResult>("fs/write", (p, _) => Task.FromResult(_projects.WriteFile(p.Path, p.Text ?? string.Empty)));
        _rpc.Handle<NewFileParams, NewFileResult>("fs/newFile", (p, _) => Task.FromResult(_projects.CreateFile(p.Kind, p.ClassName, p.EventType)));
        _rpc.Handle<RenameParams, NewFileResult>("fs/rename", (p, _) => Task.FromResult(new NewFileResult(_projects.RenameFile(p.Path, p.NewName))));
        _rpc.Handle<PathParams, object?>("fs/delete", (p, _) => Done(() => _projects.DeleteFile(p.Path)));

        // catálogo, modelos, exemplos
        _rpc.Handle<EventCatalogResult>("catalog/events", _ => Task.FromResult(GetEventCatalog()));
        _rpc.Handle<IReadOnlyList<TemplateKindDto>>("catalog/templates", _ => Task.FromResult(GetTemplateKinds()));
        _rpc.Handle<IReadOnlyList<ExampleDto>>("examples/list", _ => Task.Run(() => _examples.List()));
        _rpc.Handle<CopyExampleParams, ProjectInfoDto>("examples/copy", CopyExampleAsync);

        // nativos (projetos prontos do app) e opções sem código (StudioRpc.Natives.cs)
        RegisterNatives();
        RegisterState();

        // mods da pessoa e o mod de cada jogo (StudioRpc.Mods.cs)
        RegisterMods();

        // arquivos de IA dos projetos e "Abrir com IA" (StudioRpc.AiFiles.cs)
        RegisterAiFiles();

        // pasta de dados do personagem: abrir no Explorer (StudioRpc.Data.cs)
        RegisterData();

        // aba "Planos" (plans/*): ao vivo com o projeto rodando; parado, do que está gravado (StudioRpc.Plans.cs)
        RegisterPlans();

        // documentos do editor (notificações, em ordem)
        _rpc.On<DocumentParams>("doc/open", p => _language.OpenDocument(p.Path, p.Text ?? string.Empty));
        _rpc.On<DocumentParams>("doc/change", p => _language.ChangeDocument(p.Path, p.Text ?? string.Empty));
        _rpc.On<DocumentParams>("doc/close", p => _language.CloseDocument(p.Path));

        // serviços de linguagem
        _rpc.Handle<EditorTypesDto>("lang/types", _ => Task.Run(() => new EditorTypesDto(EditorTypes.TypeScript, EditorTypes.Lua)));
        _rpc.Handle<PathParams, SemanticTokensResult>("lang/semanticTokens", async (p, ct) =>
            new SemanticTokensResult(await _language.GetSemanticTokensAsync(p.Path, ct)));
        _rpc.Handle<PathParams, IReadOnlyList<DiagnosticInfo>>("lang/diagnostics", (p, ct) => _language.GetDiagnosticsAsync(p.Path, ct));
        _rpc.Handle<IReadOnlyList<DiagnosticInfo>>("lang/projectDiagnostics", ct => _language.GetProjectDiagnosticsAsync(ct));
        _rpc.Handle<PathParams, IReadOnlyList<TextEditInfo>>("lang/format", (p, ct) => _language.FormatDocumentAsync(p.Path, ct));
        _rpc.Handle<RangeParams, IReadOnlyList<TextEditInfo>>("lang/formatRange", (p, ct) => _language.FormatRangeAsync(p, ct));
        _rpc.Handle<OnTypeParams, IReadOnlyList<TextEditInfo>>("lang/formatOnType", FormatOnTypeAsync);
        _rpc.Handle<PositionParams, CompletionListInfo>("lang/completions", (p, ct) => _language.GetCompletionsAsync(p.Path, p.Line, p.Column, ct));
        _rpc.Handle<ResolveCompletionParams, CompletionItemInfo>("lang/resolveCompletion", (p, ct) => _language.ResolveCompletionAsync(p.Path, p.Item, ct));
        _rpc.Handle<PositionParams, SignatureHelpInfo?>("lang/signatureHelp", (p, ct) => _language.GetSignatureHelpAsync(p.Path, p.Line, p.Column, ct));
        _rpc.Handle<PositionParams, HoverInfo?>("lang/hover", (p, ct) => _language.GetHoverAsync(p.Path, p.Line, p.Column, ct));
        _rpc.Handle<PositionParams, IReadOnlyList<NavigationTarget>>("lang/definition", (p, ct) => _language.GetDefinitionsAsync(p.Path, p.Line, p.Column, ct));
        _rpc.Handle<PositionParams, IReadOnlyList<NavigationTarget>>("lang/implementations", (p, ct) => _language.GetImplementationsAsync(p.Path, p.Line, p.Column, ct));
        _rpc.Handle<ReferencesParams, IReadOnlyList<NavigationTarget>>("lang/references", (p, ct) =>
            _language.GetReferencesAsync(p.Path, p.Line, p.Column, p.IncludeDeclaration, ct));
        _rpc.Handle<PathParams, MetadataDocumentInfo?>("lang/metadataDocument", (p, ct) => _language.GetMetadataDocumentAsync(p.Path, ct));

        // bridge / sessão / eventos
        _rpc.Handle<BridgeStatusDto>("bridge/status", _ => Task.FromResult(_bridge.GetStatus()));
        _rpc.Handle<ConnectParams, BridgeStatusDto>("bridge/connect", (p, ct) => _bridge.ConnectAsync(p.Address, ct));
        _rpc.Handle<BridgeStatusDto>("bridge/disconnect", _ => _bridge.DisconnectAsync());
        _rpc.Handle<SessionDetailsDto?>("session/details", _ => Task.FromResult(_bridge.GetSessionDetails()));
        _rpc.Handle<SelectSessionParams, SessionDetailsDto?>("session/select", (p, ct) => _bridge.SelectSessionAsync(p.Id, ct));
        _rpc.Handle<EventsConfigParams, object?>("events/configure", (p, _) => Done(() => _bridge.ConfigureEvents(p.IncludeEntityUpdates)));

        // execução
        _rpc.Handle<RunStateDto>("run/state", _ => Task.FromResult(_run.GetState()));
        _rpc.Handle<RunStateDto>("run/start", ct => _run.StartAsync(ct));
        _rpc.Handle<RunStateDto>("run/stop", _ => _run.StopAsync());
        _rpc.Handle<BuildResultDto?>("run/reload", ct => _run.ReloadAsync(ct));
        _rpc.Handle<ActionsResultDto>("run/actions", _ => Task.FromResult(_run.GetActions()));
        _rpc.Handle<RunActionParams, RunActionResult>("run/action", (p, ct) => _run.RunActionAsync(p.Name, p.Args, ct));

        // segundo plano: bridge supervisionado, projeto ativo (agente), jogos e mods, controle virtual
        _rpc.Handle<RuntimeStatusDto>("runtime/status", _ => Task.FromResult(_runtime.GetStatus()));
        _rpc.Handle<IReadOnlyList<ConsoleLineDto>>("runtime/log", _ => Task.FromResult(_runtime.GetRecentLog()));
        _rpc.Handle<RuntimeStatusDto>("runtime/restartBridge", _ => _runtime.RestartBridgeAsync());
        _rpc.Handle<ActiveProjectParams, RuntimeStatusDto>("app/setActiveProject", (p, _) => _runtime.SetActiveProjectAsync(p.Directory));
        _rpc.Handle<RuntimeStatusDto>("agent/start", _ => _runtime.StartAgentByUserAsync());
        _rpc.Handle<RuntimeStatusDto>("agent/stop", _ => StopActiveProjectAsync());
        _rpc.Handle<GamesStatusDto>("games/status", ct => _runtime.GetGamesAsync(refresh: false, ct));
        _rpc.Handle<GamesStatusDto>("games/refresh", ct => _runtime.GetGamesAsync(refresh: true, ct));
        _rpc.Handle<GameTargetParams, InstallResultDto>("games/install", (p, ct) => _runtime.InstallModAsync(p.GameId, p.TargetId, ct));
        _rpc.Handle<GameTargetParams, InstallResultDto>("games/uninstall", (p, ct) => _runtime.UninstallModAsync(p.GameId, p.TargetId, ct));
        _rpc.Handle<SkyrimInstallSkseParams, InstallResultDto>("skyrim/installSkse", (p, ct) => _runtime.InstallSkseAsync(p.Source, p.ArchivePath, ct));
        _rpc.Handle<SkyrimAlwaysActiveParams, InstallResultDto>("skyrim/setAlwaysActive", (p, ct) => _runtime.SetSkyrimAlwaysActiveAsync(p.Enabled, ct));
        _rpc.Handle<SkyrimAllowRemoteDesktopParams, InstallResultDto>("skyrim/setAllowRemoteDesktop", (p, ct) => _runtime.SetSkyrimAllowRemoteDesktopAsync(p.Enabled, ct));
        _rpc.Handle<InstallResultDto>("skyrim/launch", ct => _runtime.LaunchSkyrimAsync(ct));
        _rpc.Handle<CyberpunkVrParams, InstallResultDto>("cyberpunk/setVr", (p, ct) => _runtime.SetCyberpunkVrAsync(p.Enabled, ct));
        _rpc.Handle<CyberpunkVrStartParams, InstallResultDto>("cyberpunk/setVrStart", (p, ct) => _runtime.SetCyberpunkVrStartAsync(p, ct));
        _rpc.Handle<MonitorPlayParams, InstallResultDto>("cyberpunk/setMonitorPlay", (p, ct) => _runtime.SetCyberpunkMonitorPlayAsync(p, ct));
        _rpc.Handle<CyberpunkVrPlayParams, InstallResultDto>("cyberpunk/setVrPlay", (p, ct) => _runtime.SetCyberpunkVrPlayAsync(p, ct));
        _rpc.Handle<InstallResultDto>("cyberpunk/enterVr", ct => _runtime.EnterCyberpunkVrAsync(ct));
        _rpc.Handle<VrHeadsetDto>("cyberpunk/headset", ct => _runtime.FindHeadsetAsync(ct));
        _rpc.Handle<CyberpunkDirectoryParams, InstallResultDto>("cyberpunk/setDirectory", (p, ct) => _runtime.SetCyberpunkDirectoryAsync(p.Directory, ct));
        _rpc.Handle<DllGameVrParams, InstallResultDto>("dllGame/setVr", (p, ct) => _runtime.SetDllGameVrAsync(p, ct));
        _rpc.Handle<DllGameVrPlayParams, InstallResultDto>("dllGame/setVrPlay", (p, ct) => _runtime.SetDllGameVrPlayAsync(p, ct));
        _rpc.Handle<DllGameParams, InstallResultDto>("dllGame/enterVr", (p, ct) => _runtime.EnterDllGameVrAsync(p, ct));
        _rpc.Handle<DllGameChoiceParams, InstallResultDto>("dllGame/setChoice", (p, ct) => _runtime.SetDllGameChoiceAsync(p, ct));
        _rpc.Handle<DllGameMonitorParams, InstallResultDto>("dllGame/setMonitorPlay", (p, ct) => _runtime.SetDllGameMonitorPlayAsync(p, ct));
        _rpc.Handle<DllGameDirectoryParams, InstallResultDto>("dllGame/setDirectory", (p, ct) => _runtime.SetDllGameDirectoryAsync(p, ct));
        _rpc.Handle<DllGameDirectoryParams, InstallResultDto>("dllGame/findNvidia", (p, ct) => _runtime.FindDllGameNvidiaAsync(p, ct));
        _rpc.Handle<InstallResultDto>("cyberpunk/launch", ct => _runtime.LaunchCyberpunkAsync(ct));
        _rpc.Handle<GamepadStatusDto>("gamepad/status", ct => _runtime.GetGamepadStatusAsync(ct));
        _rpc.Handle<GamepadInstallResultDto>("gamepad/install", ct => _runtime.InstallGamepadDriverAsync(ct));

        // IA local (motor-llm): status, modelos, perfis do projeto, teste, rastro e cérebros
        _rpc.Handle<AiStatusDto>("ai/status", _ => Task.FromResult(_ai.GetStatus()));
        _rpc.Handle<AiStatusDto>("ai/refresh", ct => _ai.RefreshAsync(ct));
        _rpc.Handle<AiLoadModelParams, AiStatusDto>("ai/loadModel", (p, ct) => _ai.LoadModelAsync(p.Model, p.Device, p.Residency, ct));
        _rpc.Handle<AiModelParams, AiStatusDto>("ai/unloadModel", (p, ct) => _ai.UnloadModelAsync(p.Model, ct));
        _rpc.Handle<AiStartMotorResultDto>("ai/startMotor", _ => Task.FromResult(_ai.StartMotor()));
        // modelos online: o aceite mora no motor (fonte única); o Studio mostra o texto dele e registra a decisão
        _rpc.Handle<AiOnlineStatusDto>("ai/online", ct => _ai.GetOnlineAsync(ct));
        _rpc.Handle<AiOnlineConsentParams, AiOnlineStatusDto>("ai/acceptOnline", (p, ct) => _ai.AcceptOnlineAsync(p.TextVersion, ct));
        _rpc.Handle<AiOnlineStatusDto>("ai/revokeOnline", ct => _ai.RevokeOnlineAsync(ct));
        _rpc.Handle<AiProfilesDto>("ai/profiles", _ => Task.Run(() => _aiStudio.GetProfiles()));
        _rpc.Handle<AiProfilesDto, AiProfilesDto>("ai/saveProfiles", (p, _) => Task.Run(() => _aiStudio.SaveProfiles(p)));
        _rpc.Handle<AiTestParams, AiTestResultDto>("ai/test", (p, ct) => _aiStudio.TestAsync(p, ct));
        _rpc.Handle<AiTraceParams, IReadOnlyList<AiCallDto>>("ai/trace", (p, _) => Task.Run(() => _aiStudio.GetTrace(p.Max)));
        _rpc.Handle<object?>("ai/clearTrace", _ => Done(() => _aiStudio.ClearTrace()));
        _rpc.Handle<IReadOnlyList<BrainInfoDto>>("run/brains", _ => Task.Run(() => _aiStudio.ListBrains()));
        _rpc.Handle<BrainControlParams, IReadOnlyList<BrainInfoDto>>("run/brainControl", (p, _) => Task.Run(() => _aiStudio.ControlBrain(p.Name, p.Action)));

        // aprendizado (painel "Aprendizado", learning/*): ao vivo com o projeto rodando; parado, do que está gravado
        new LearningStudioService(_projects, _run, _runtime).Register(_rpc);

        // memória dos personagens (aba Memória do painel IA): ao vivo com o projeto aberto rodando; senão, do disco
        _rpc.Handle<MemoryListDto>("memory/list", ct => _memory.ListAsync(ct));
        _rpc.Handle<MemoryKeyParams, MemorySnapshotDto?>("memory/get", (p, ct) => _memory.GetAsync(p, ct));
        _rpc.Handle<MemoryFactParams, MemorySnapshotDto?>("memory/deleteFact", (p, ct) => _memory.DeleteFactAsync(p, ct));
        _rpc.Handle<MemoryEpisodeParams, MemorySnapshotDto?>("memory/deleteEpisode", (p, ct) => _memory.DeleteEpisodeAsync(p, ct));
        _rpc.Handle<MemoryRelationshipParams, MemorySnapshotDto?>("memory/deleteRelationship", (p, ct) => _memory.DeleteRelationshipAsync(p, ct));
        _rpc.Handle<MemoryKeyParams, MemoryListDto>("memory/clear", (p, ct) => _memory.ClearAsync(p, ct));
    }

    /// <summary>
    /// Parar o projeto ativo: o agente (até o usuário pedir Executar) e, se o Studio estiver rodando o mesmo projeto
    /// pelo F5, essa execução também (sem retomar o agente).
    /// </summary>
    public async Task<RuntimeStatusDto> StopActiveProjectAsync()
    {
        var status = await _runtime.StopAgentByUserAsync();
        var running = _run.RunningProjectDirectory;
        if (running is not null && PathUtil.SamePath(running, status.ActiveProject))
        {
            await _run.StopAsync("projeto ativo parado");
            status = _runtime.GetStatus();
        }

        return status;
    }

    // ------------------------------------------------------------------ handlers

    private Task<InitResult> InitAsync(CancellationToken ct)
    {
        // Página (re)carregada: o que estava aberto no editor volta ao texto do disco.
        _language.RevertAllOpen();
        var version = ModBridge.Runtime.Updates.ReleaseVersion.Current.ToString();
        return Task.FromResult(new InitResult(
            version,
            _debug,
            _settings.Current,
            _settings.FilePath,
            LanguageHost.Legend,
            _projects.GetInfo(),
            _bridge.GetStatus(),
            _bridge.GetSessionDetails(),
            _run.GetState(),
            _examples.Available,
            _runtime.GetStatus(),
            RuntimeService.ToDtos(_runtime.Games),
            _shell.TakeStartupProject(),
            _ai.GetStatus(),
            _shell.TakePendingAiDialog(),
            _shell.Mode,
            _shell.AskMode,
            _shell.TakeStartPage(),
            [.. ModBridge.Installers.Connectors.All.Select(c => new ConnectorGameDto(c.Game, c.Name, c.Gallery))]));
    }

    private async Task<StudioSettings> UpdateSettingsAsync(SettingsPatch patch, CancellationToken ct)
    {
        // Iniciar com o Windows: o registro é a fonte da verdade (falha = erro para o usuário, nada gravado).
        if (patch.StartWithWindows is { } startWithWindows && startWithWindows != _settings.Current.StartWithWindows)
        {
            _runtime.SetStartWithWindows(startWithWindows);
        }

        var before = _settings.Current;
        var updated = ApplySettingsPatch(patch);
        if (updated.AutoRunActiveProject != before.AutoRunActiveProject)
        {
            await _runtime.OnAutoRunChangedAsync();
        }

        if (updated.AiEnabled != before.AiEnabled
            || updated.StartMotorWithStudio != before.StartMotorWithStudio
            || !string.Equals(updated.MotorLlmPath, before.MotorLlmPath, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(updated.AiDefaultModel, before.AiDefaultModel, StringComparison.Ordinal))
        {
            _ai.ApplySettings();
        }

        NotifyRuntime();
        return updated;
    }

    private StudioSettings ApplySettingsPatch(SettingsPatch patch)
    {
        var addressChanged = false;
        if (patch.ControlAddress is not null)
        {
            var address = patch.ControlAddress.Trim();
            if (address.Length > 0 && !ModBridge.Sdk.ControlAddress.TryParse(address, out _))
            {
                throw new StudioException("Endereço inválido. Use pipe://nome ou tcp://host:porta (vazio = automático).");
            }

            addressChanged = !string.Equals(address, _settings.Current.ControlAddress, StringComparison.Ordinal);
        }

        var motorPath = patch.MotorLlmPath?.Trim().Trim('"');
        if (!string.IsNullOrEmpty(motorPath))
        {
            if (!motorPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(motorPath))
            {
                throw new StudioException($"Motor-llm não encontrado: {motorPath}. Informe o caminho do MotorLLM.exe (vazio = detectar sozinho).");
            }
        }

        // Ferramenta aberta sozinha ao abrir um projeto: vazio/"none" = nenhuma; senão, uma das do "Abrir com IA".
        var autoOpen = patch.AutoOpenAiTool is null ? null : AiToolsService.NormalizeChoice(patch.AutoOpenAiTool) ?? AiToolsService.NoTool;
        if (autoOpen is not null && autoOpen != AiToolsService.NoTool && !AiToolsService.IsKnown(autoOpen))
        {
            throw new StudioException($"Ferramenta de IA desconhecida: {patch.AutoOpenAiTool} (conhecidas: {string.Join(", ", AiToolsService.KnownIds)}).");
        }

        // Modelo de IA padrão do ModBridge: qualquer nome (o motor pode estar fechado); vazio = o padrão do motor-llm.
        if (StudioAiDefaults.Validate(patch.AiDefaultModel) is { } modelError)
        {
            throw new StudioException(modelError);
        }

        var updated = _settings.Update(s =>
        {
            if (autoOpen is not null)
            {
                s.AutoOpenAiTool = autoOpen == AiToolsService.NoTool ? string.Empty : autoOpen;
            }

            if (patch.AiDefaultModel is { } defaultModel)
            {
                s.AiDefaultModel = StudioAiDefaults.Normalize(defaultModel);
            }

            if (patch.CompletionEnabled is { } completion)
            {
                s.CompletionEnabled = completion;
            }

            if (patch.FormatOnSave is { } formatOnSave)
            {
                s.FormatOnSave = formatOnSave;
            }

            if (patch.Theme is { } theme)
            {
                s.Theme = theme;
            }

            if (patch.FontSize is { } fontSize)
            {
                s.FontSize = fontSize;
            }

            if (patch.ControlAddress is { } address)
            {
                s.ControlAddress = address.Trim();
            }

            if (patch.AutoConnect is { } autoConnect)
            {
                s.AutoConnect = autoConnect;
            }

            if (patch.ReopenLastProject is { } reopen)
            {
                s.ReopenLastProject = reopen;
            }

            if (patch.AutoRunActiveProject is { } autoRun)
            {
                s.AutoRunActiveProject = autoRun;
            }

            if (patch.CloseToTray is { } closeToTray)
            {
                s.CloseToTray = closeToTray;
            }

            if (patch.GameNotifications is { } gameNotifications)
            {
                s.GameNotifications = gameNotifications;
            }

            if (patch.AiEnabled is { } aiEnabled)
            {
                s.AiEnabled = aiEnabled;
            }

            if (motorPath is not null)
            {
                s.MotorLlmPath = motorPath;
            }

            if (patch.StartMotorWithStudio is { } startMotor)
            {
                s.StartMotorWithStudio = startMotor;
            }

            if (patch.ModCreationEnabled is { } modCreation)
            {
                s.ModCreationEnabled = modCreation;
            }

            s.TextScale = patch.TextScale ?? s.TextScale;
            s.CloseOnPlay = patch.CloseOnPlay ?? s.CloseOnPlay;
        });

        _language.CompletionEnabled = updated.CompletionEnabled;
        _shell.ApplyTheme(updated.Theme);
        _shell.ApplyTextScale(updated.TextScale);
        if (addressChanged && _bridge.Client is not null)
        {
            // Reconecta no endereço novo (em segundo plano).
            _ = _bridge.ConnectAsync(null, CancellationToken.None);
        }

        return updated;
    }

    private async Task<ProjectInfoDto> OpenProjectAsync(OpenProjectParams p, CancellationToken ct)
    {
        await _run.StopAsync("outro projeto foi aberto");
        return await _projects.OpenAsync(p.Directory, ct);
    }

    private async Task<ProjectInfoDto> CreateProjectAsync(CreateProjectParams p, CancellationToken ct)
    {
        await _run.StopAsync("outro projeto foi aberto");
        return await _projects.CreateAsync(p.ParentDirectory, p.Name, p.Description, p.Language, ct);
    }

    private async Task<ProjectInfoDto> CopyExampleAsync(CopyExampleParams p, CancellationToken ct)
    {
        var aiActive = await IsAiActiveForExampleAsync(p.Id, ct);
        var target = await Task.Run(() => _examples.CopyTo(p.Id, p.TargetDirectory, aiActive), ct);
        _projects.AiFiles.NoteExampleCopy(target, p.Id); // a categoria do exemplo (minecraft/...) vira o jogo dos arquivos de IA
        await _run.StopAsync("outro projeto foi aberto");
        return await _projects.OpenAsync(target, ct);
    }

    // Exemplo que usa a IA local (categoria "ia" ou "requiresAi": true) só com a IA ativa — a mesma regra da galeria.
    private async Task<bool> IsAiActiveForExampleAsync(string id, CancellationToken ct)
    {
        var aiActive = IsAiActive();
        if (!aiActive && await Task.Run(() => _examples.RequiresAi(id), ct))
        {
            // O status pode estar alguns segundos atrasado (o monitor consulta a cada 3 s): confere agora.
            try
            {
                await _ai.RefreshAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                StudioDiagnostics.Write("examples/copy: ai/refresh", ex);
            }

            aiActive = IsAiActive();
        }

        return aiActive;
    }

    /// <summary>IA local ativa: ligada e o motor-llm respondendo (o mesmo que a barra de status mostra como aberto).</summary>
    private bool IsAiActive()
    {
        var status = _ai.Status;
        return status.Enabled && status.Available;
    }

    private async Task<object?> CloseProjectAsync(CancellationToken ct)
    {
        await _run.StopAsync("projeto fechado");
        _projects.Close();
        return null;
    }

    private Task<IReadOnlyList<TextEditInfo>> FormatOnTypeAsync(OnTypeParams p, CancellationToken ct)
    {
        var typed = string.IsNullOrEmpty(p.Ch) ? '\n' : p.Ch[0];
        if (typed == '\r')
        {
            typed = '\n';
        }

        return _language.FormatOnTypeAsync(p.Path, p.Line, p.Column, typed, ct);
    }

    private EventCatalogResult GetEventCatalog()
    {
        var session = _bridge.Session;
        HashSet<string>? available = null;
        if (session is not null)
        {
            available = new HashSet<string>(
                EventCatalog.ForCapabilities(session.Capabilities.Names).Select(e => e.Type),
                StringComparer.Ordinal);
        }

        var events = EventCatalog.All
            .Select(e => new EventTypeDto(
                e.Type,
                e.Description,
                e.Capability,
                e.Source,
                e.Target,
                e.DataKeys,
                e.Payload,
                available is null ? null : available.Contains(e.Type)))
            .ToList();
        return new EventCatalogResult(session is not null, session?.Id, events);
    }

    private static IReadOnlyList<TemplateKindDto> GetTemplateKinds() =>
    [
        new(ProjectTemplates.Main, "Ação principal", ProjectTemplates.FolderFor(ProjectTemplates.Main),
            "Script com OnStart/OnTick/OnEvent/OnStop: a lógica que roda o tempo todo."),
        new(ProjectTemplates.Event, "Ação de evento", "Eventos/<tipo>",
            "Reage a um tipo de evento do jogo ([OnEvent(\"tipo\")] : IEventHandler)."),
        new(ProjectTemplates.SyncAction, "Ação síncrona", ProjectTemplates.FolderFor(ProjectTemplates.SyncAction),
            "Ação nomeada que roda inteira dentro do tick ([Action] : ISyncAction)."),
        new(ProjectTemplates.AsyncAction, "Ação assíncrona", ProjectTemplates.FolderFor(ProjectTemplates.AsyncAction),
            "Ação nomeada que pode esperar o jogo e durar vários ticks ([Action] : IAsyncAction)."),
        .. BrainTemplateKind(),
        .. ReflexTemplateKind(),
        new(ProjectTemplates.Connection, "Conexão", ProjectTemplates.FolderFor(ProjectTemplates.Connection),
            "Quando a sessão do jogo conecta ou cai (IConnectionHandler)."),
        new(ProjectTemplates.Shared, "Compartilhado", ProjectTemplates.FolderFor(ProjectTemplates.Shared),
            "Código comum (helpers, tipos) usado pelas outras pastas."),
    ];

    /// <summary>Tipo <c>reflex</c>: "Reflexo" em <c>Reflexos/</c>, quando o <see cref="ProjectTemplates"/> tiver o modelo.</summary>
    private static IEnumerable<TemplateKindDto> ReflexTemplateKind()
    {
        const string Reflex = "reflex";
        if (!ProjectTemplates.Kinds.Contains(Reflex, StringComparer.Ordinal))
        {
            yield break;
        }

        string folder;
        try
        {
            folder = ProjectTemplates.FolderFor(Reflex);
        }
        catch (ArgumentException)
        {
            folder = "Reflexos";
        }

        yield return new TemplateKindDto(
            Reflex,
            "Reflexo",
            folder,
            "Cérebro reativo: decide em milissegundos, sem a IA local, e aprende com o que acontece depois ([Reflex]).");
    }

    /// <summary>Tipo <c>brain</c> (IA-CONTRACTS §4): "Cérebro" em <c>Cerebros/</c>, se o <see cref="ProjectTemplates"/> o conhece.</summary>
    private static IEnumerable<TemplateKindDto> BrainTemplateKind()
    {
        const string Brain = "brain";
        if (!ProjectTemplates.Kinds.Contains(Brain, StringComparer.Ordinal))
        {
            yield break;
        }

        string folder;
        try
        {
            folder = ProjectTemplates.FolderFor(Brain);
        }
        catch (ArgumentException)
        {
            folder = "Cerebros";
        }

        yield return new TemplateKindDto(
            Brain,
            "Cérebro",
            folder,
            "IA local: a cada ciclo percebe o jogo, pede uma decisão ao modelo e age ([Brain] : Brain<T>).");
    }

    private static Task<object?> Done(Action action)
    {
        action();
        return Task.FromResult<object?>(null);
    }
}
