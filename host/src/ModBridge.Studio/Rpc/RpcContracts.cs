using System.Text.Json;
using System.Text.Json.Serialization;
using ModBridge.Studio.Language;
using ModBridge.Studio.Settings;

namespace ModBridge.Studio.Rpc;

// Tipos trocados entre o front-end (wwwroot/js) e o .NET. Serialização: System.Text.Json com
// JsonSerializerDefaults.Web (propriedades em camelCase). Documentados em README.md.

// ---------------------------------------------------------------------- parâmetros (front-end → .NET)

internal sealed record PathParams(string Path);

internal sealed record WriteFileParams(string Path, string Text);

internal sealed record DocumentParams(string Path, string? Text);

internal sealed record PositionParams(string Path, int Line, int Column);

/// <summary>Parâmetros de <c>lang/references</c> (sem <c>includeDeclaration</c> no JSON = verdadeiro).</summary>
internal sealed record ReferencesParams(string Path, int Line, int Column, bool IncludeDeclaration = true);

internal sealed record RangeParams(string Path, int StartLine, int StartColumn, int EndLine, int EndColumn);

internal sealed record OnTypeParams(string Path, int Line, int Column, string Ch);

internal sealed record ResolveCompletionParams(string Path, CompletionItemInfo Item);

internal sealed record PickFolderParams(string? Title, string? InitialDirectory);

internal sealed record CreateProjectParams(string ParentDirectory, string Name, string? Description, string? Language = null);

internal sealed record OpenProjectParams(string Directory);

internal sealed record NewFileParams(string Kind, string ClassName, string? EventType);

internal sealed record RenameParams(string Path, string NewName);

internal sealed record ConnectParams(string? Address);

internal sealed record SelectSessionParams(string? Id);

internal sealed record RunActionParams(string Name, string? Args);

internal sealed record CopyExampleParams(string Id, string TargetDirectory);

internal sealed record DirtyParams(int DirtyCount);

internal sealed record CloseParams(bool Force);

internal sealed record UrlParams(string Url);

internal sealed record EventsConfigParams(bool IncludeEntityUpdates);

internal sealed record RecentParams(string Directory);

/// <summary>Alteração parcial das configurações (campos nulos = sem mudança).</summary>
internal sealed record SettingsPatch(
    bool? CompletionEnabled,
    bool? FormatOnSave,
    string? Theme,
    int? FontSize,
    string? ControlAddress,
    bool? AutoConnect,
    bool? ReopenLastProject,
    bool? AutoRunActiveProject = null,
    bool? CloseToTray = null,
    bool? GameNotifications = null,
    bool? StartWithWindows = null,
    bool? AiEnabled = null,
    string? MotorLlmPath = null,
    bool? StartMotorWithStudio = null,
    string? AutoOpenAiTool = null,
    string? AiDefaultModel = null,
    bool? ModCreationEnabled = null,
    int? TextScale = null,
    bool? CloseOnPlay = null);

/// <summary><c>app/window</c>: <c>minimize</c> | <c>maximize</c> (alterna) | <c>close</c>.</summary>
internal sealed record WindowActionParams(string Action);

/// <summary><c>app/windowState</c>: para os botões da barra de título.</summary>
internal sealed record WindowStateDto(bool Maximized, bool Active);

/// <summary><c>app/setMode</c>: <c>jogar</c> | <c>studio</c>.</summary>
internal sealed record ModeParams(string Mode);

/// <summary><c>games/launch</c> / <c>games/shortcut</c>.</summary>
internal sealed record GameIdParams(string GameId);

/// <summary><c>games/setMod</c>: pasta do projeto (vazia = nenhum mod neste jogo).</summary>
internal sealed record GameModParams(string GameId, string? Directory);

/// <summary><c>mods/list</c>: um projeto que pode rodar num jogo.</summary>
/// <param name="Games">Ids dos jogos (vazio = qualquer um).</param>
/// <param name="Ready">Id do projeto pronto que ele usa, se usa.</param>
/// <param name="Character">Tem o personagem do Cyberpunk para escolher (tela Personagem)?</param>
internal sealed record ModDto(string Directory, string Name, string Description, IReadOnlyList<string> Games, string? Ready, string? Version, bool RequiresAi, int OptionCount, bool Character);

/// <summary><c>app/setActiveProject</c>: pasta do projeto (nula/vazia = nenhum projeto ativo).</summary>
internal sealed record ActiveProjectParams(string? Directory);

/// <summary><c>games/install</c> / <c>games/uninstall</c>: jogo e alvo (<see cref="GameTargetDto.Id"/>).</summary>
internal sealed record GameTargetParams(string GameId, string TargetId);

// ---------------------------------------------------------------------- resultados e notificações (.NET → front-end)

internal sealed record LegendDto(IReadOnlyList<string> TokenTypes, IReadOnlyList<string> TokenModifiers);

/// <param name="StartupProject">Projeto pedido por <c>--project</c> (ou repassado por outra instância) a abrir agora.</param>
/// <param name="Ai">Status da IA local (motor-llm).</param>
/// <param name="OpenAiDialog">A bandeja pediu o diálogo "IA e modelos" enquanto a página não estava pronta: abrir agora.</param>
internal sealed record InitResult(
    string Version,
    bool Debug,
    StudioSettings Settings,
    string SettingsPath,
    LegendDto Legend,
    ProjectInfoDto? Project,
    BridgeStatusDto Bridge,
    SessionDetailsDto? Session,
    RunStateDto Run,
    bool ExamplesAvailable,
    RuntimeStatusDto Runtime,
    IReadOnlyList<GameStatusDto> Games,
    string? StartupProject,
    AiStatusDto Ai,
    bool OpenAiDialog,
    string Mode,
    bool AskMode,
    string? StartPage,
    IReadOnlyList<ConnectorGameDto> Connectors);

/// <summary>Um jogo que chega por conector, para os nomes e filtros da tela.</summary>
/// <param name="Gallery">Aparece sempre nos filtros das galerias.</param>
internal sealed record ConnectorGameDto(string Id, string Name, bool Gallery);

internal sealed record FolderDto(string RelativePath, string Kind, string DisplayName, string Description, bool Exists);

/// <param name="Path">Caminho absoluto.</param>
/// <param name="RelativePath">Relativo ao projeto, com <c>/</c>.</param>
/// <param name="Name">Nome do arquivo.</param>
/// <param name="Group">Tipo da pasta-padrão (<c>main</c>, <c>events</c>, <c>sync-actions</c>, <c>async-actions</c>,
/// <c>brains</c>, <c>connections</c>, <c>shared</c>), <c>root</c> (raiz do projeto) ou <c>other</c>.</param>
/// <param name="EventType">Para <c>events</c>: o tipo do evento da subpasta (<c>todos</c> → <c>*</c>, ex.:
/// <c>entity.todos</c> → <c>entity.*</c>); nulo direto em <c>Eventos/</c>.</param>
/// <param name="EventFolder">Para <c>events</c>: o nome da subpasta (ex.: <c>entity.todos</c>).</param>
/// <param name="Native">Arquivo do nativo usado pelo projeto (<c>"nativeRef"</c>): fica na pasta do app, só leitura
/// (<c>RelativePath</c> relativo à pasta do nativo).</param>
internal sealed record FileDto(
    string Path,
    string RelativePath,
    string Name,
    string Group,
    string? EventType,
    string? EventFolder,
    bool Native = false);

/// <summary>Subpasta de <c>Eventos/</c> e o tipo de evento correspondente (<c>entity.todos</c> ↔ <c>entity.*</c>).</summary>
internal sealed record EventFolderDto(string Folder, string EventType);

/// <param name="Native">O nativo que o projeto usa (<c>"nativeRef"</c>; com <c>error</c> se não foi encontrado), ou nulo.</param>
/// <param name="NativeOrigin">De qual nativo o projeto foi copiado ("tornado seu"), ou nulo.</param>
/// <param name="OptionCount">Quantas opções sem código o projeto tem (as do nativo vinculado ou as de <c>"options"</c>).</param>
/// <param name="IsEmpty">Projeto vazio (sem <c>.cs</c> próprios e sem nativo): pode usar um nativo.</param>
/// <param name="StateDirectory">Pasta de dados do personagem (estado, memória, aprendizado; caminho absoluto):
/// <c>&lt;projeto&gt;/.state</c> ou, vinculado a um nativo, <c>&lt;ModBridgeHome&gt;/nativos/&lt;id&gt;/.state</c>
/// (<c>ScriptProject.StateDirectory</c>). Pode ainda não existir (o projeto nunca rodou).</param>
/// <param name="Language"><c>csharp</c>, <c>lua</c> ou <c>typescript</c>.</param>
internal sealed record ProjectInfoDto(
    string Directory,
    string Name,
    string Description,
    string SdkVersion,
    int TickMs,
    string Session,
    string ManifestPath,
    IReadOnlyList<FolderDto> Folders,
    IReadOnlyList<FileDto> Files,
    IReadOnlyList<EventFolderDto> EventFolders,
    ProjectNativeDto? Native = null,
    NativeOriginDto? NativeOrigin = null,
    int OptionCount = 0,
    bool IsEmpty = false,
    string? StateDirectory = null,
    string Language = "csharp",
    string? NewerOrigin = null);

/// <summary>A API descrita para o editor: <c>modbridge.d.ts</c> e <c>modbridge.lua</c>.</summary>
internal sealed record EditorTypesDto(string TypeScript, string Lua);

internal sealed record ReadFileResult(string Text);

internal sealed record WriteFileResult(ProjectInfoDto? Project, string? Warning);

internal sealed record NewFileResult(string Path);

internal sealed record ProjectChangedDto(IReadOnlyList<string> Paths, bool Full);

internal sealed record SemanticTokensResult(int[] Data);

internal sealed record EventTypeDto(
    string Type,
    string Description,
    string? Capability,
    string Source,
    string Target,
    IReadOnlyList<string> DataKeys,
    string? Payload,
    bool? Available);

internal sealed record EventCatalogResult(bool SessionConnected, string? SessionId, IReadOnlyList<EventTypeDto> Events);

internal sealed record TemplateKindDto(string Kind, string Label, string Folder, string Description);

/// <summary>Um cartão da galeria de exemplos. Os campos de cima são os da versão padrão (a primeira de <paramref name="Versions"/>).</summary>
/// <param name="Level"><c>simples</c> | <c>complexo</c> (pelo número da pasta; igual para todas as versões).</param>
/// <param name="RequiresAi">A versão padrão usa a IA local (categoria <c>ia</c> ou <c>"requiresAi": true</c> no manifesto):
/// só abre com a IA ativa.</param>
/// <param name="Versions">Versões do mesmo exemplo (mesmo número na mesma categoria; ex.: "sem IA" / "com IA"); sempre ao
/// menos uma (a própria).</param>
/// <param name="Games">Jogos em que funciona (o filtro da galeria); vazio = qualquer jogo.</param>
internal sealed record ExampleDto(
    string Id,
    string Name,
    string Description,
    string Summary,
    string Level,
    int FileCount,
    string Group,
    string GroupName,
    int GroupOrder,
    bool RequiresAi,
    IReadOnlyList<ExampleVersionDto> Versions,
    IReadOnlyList<string> Games);

/// <summary>Uma versão de um cartão da galeria (<c>id</c> é o que vai em <c>examples/copy</c>).</summary>
/// <param name="Label"><c>sem IA</c> | <c>com IA</c> (ou o nome da pasta sem o número, se duas versões tiverem o mesmo).</param>
/// <param name="Language"><c>csharp</c> | <c>lua</c> | <c>typescript</c>: a aba da galeria em que ela aparece.</param>
internal sealed record ExampleVersionDto(
    string Id,
    string Label,
    string Name,
    string Description,
    string Summary,
    int FileCount,
    bool RequiresAi,
    string Language);

internal sealed record SessionDto(string Id, string Game, string GameVersion, long ConnectedAtMs);

internal sealed record CapabilityDto(string Name, int Version, string? Params);

internal sealed record SessionDetailsDto(string Id, string Game, string GameVersion, IReadOnlyList<CapabilityDto> Capabilities);

/// <param name="State"><c>disconnected</c> | <c>connecting</c> | <c>connected</c>.</param>
internal sealed record BridgeStatusDto(
    string State,
    string? Address,
    string? Error,
    IReadOnlyList<SessionDto> Sessions,
    string? SelectedSession,
    bool AutoRetry);

/// <param name="State"><c>stopped</c> | <c>starting</c> | <c>running</c> | <c>stopping</c>.</param>
internal sealed record RunStateDto(
    string State,
    int Version,
    string? SessionId,
    string? ProjectDirectory,
    long? StartedAtMs,
    string? Message);

internal sealed record BuildDiagnosticDto(string? File, string Id, string Severity, string Message, int Line, int Column);

internal sealed record ComponentDto(string Kind, string Name, string TypeName, string? File, string? EventType);

internal sealed record BuildResultDto(
    bool Success,
    int Version,
    long DurationMs,
    IReadOnlyList<BuildDiagnosticDto> Diagnostics,
    IReadOnlyList<ComponentDto> Components);

internal sealed record ScriptErrorDto(
    string Script,
    string Phase,
    string ExceptionType,
    string Message,
    string Details,
    string? File,
    int? Line,
    long Time);

internal sealed record ActionDto(string Name, string Kind, string? File, string? TypeName, string? Description);

internal sealed record ActionsResultDto(bool Running, IReadOnlyList<ActionDto> Actions);

internal sealed record RunActionResult(long ElapsedMs);

internal sealed record ConsoleLineDto(long Time, string Level, string Category, string Message);

internal sealed record ConsoleBatchDto(IReadOnlyList<ConsoleLineDto> Lines, int Dropped);

internal sealed record EventDto(
    long TimestampMs,
    string Time,
    string Type,
    string Session,
    string? Source,
    string? Target,
    IReadOnlyDictionary<string, string> Data,
    string Text);

internal sealed record EventBatchDto(IReadOnlyList<EventDto> Events, int Dropped);

internal sealed record CloseRequestedDto(int DirtyCount);

// ---------------------------------------------------------------------- execução em segundo plano (CONTRACTS §8)

/// <summary>Bridge supervisionado + projeto ativo (agente) + preferências da bandeja.</summary>
/// <param name="BridgeState"><c>stopped</c> | <c>starting</c> | <c>running</c> | <c>attached</c> | <c>crashed</c> | <c>failed</c>.</param>
/// <param name="BridgeOwned">O bridge é processo filho do Studio (falso = anexado a um bridge externo).</param>
/// <param name="BridgeMessage">Último erro do supervisor (ex.: executável não encontrado), se houver.</param>
/// <param name="AgentState"><c>off</c> (sem agente) | <c>paused</c> (execução manual em andamento) | <c>idle</c> |
/// <c>waitingForBridge</c> | <c>waitingForGame</c> | <c>running</c> | <c>error</c>.</param>
/// <param name="AgentProject">Projeto que o agente roda agora: o do jogo aberto, ou o ativo.</param>
/// <param name="GameMods">Mod escolhido por jogo (id → pasta; vazio = nenhum; ausente = o projeto ativo).</param>
/// <param name="ManualRunProject">Projeto da execução manual (F5) em andamento, se houver.</param>
internal sealed record RuntimeStatusDto(
    string BridgeState,
    bool BridgeOwned,
    string? ControlAddress,
    string? GameLinkAddress,
    string? BridgeMessage,
    string AgentState,
    string? AgentSessionId,
    string? ActiveProject,
    string? ActiveProjectName,
    bool AutoRun,
    bool ManualRun,
    string? ManualRunProject,
    string? ManualRunSession,
    bool StartWithWindows,
    bool CloseToTray,
    bool GameNotifications,
    bool GamepadInstalling,
    string? AgentProject,
    string? AgentProjectName,
    IReadOnlyDictionary<string, string> GameMods);

/// <summary>Status de um jogo (<c>GameStatus</c> do Runtime).</summary>
/// <param name="State"><c>modNotInstalled</c> | <c>modInstalled</c> | <c>connected</c> | <c>scriptsRunning</c>.</param>
internal sealed record GameStatusDto(
    string GameId,
    string DisplayName,
    string State,
    bool ModInstalled,
    string? ModVersion,
    string? InstalledPath,
    bool Connected,
    string? SessionId,
    string? GameVersion,
    IReadOnlyList<string> Sides,
    long? ConnectedSinceMs,
    bool ScriptsRunning,
    string Summary);

/// <summary>Lugar onde o mod pode ser instalado (ex.: perfil Fabric do Minecraft).</summary>
internal sealed record GameTargetDto(
    string Id,
    string DisplayName,
    string ModsDirectory,
    string? LoaderVersion,
    string? InstalledModFile,
    string? InstalledModVersion,
    string? GameVersion);

/// <summary>Resultado de <c>IGameModInstaller.Detect</c>.</summary>
/// <param name="State"><c>notDetected</c> | <c>gameFound</c> | <c>loaderMissing</c> | <c>installed</c> | <c>outdated</c> |
/// <c>notSupportedYet</c> | <c>notRequired</c> | <c>unsupportedVersion</c>.</param>
/// <param name="BundledModFile">Arquivo do mod que vem no pacote (nulo = não veio; instalar fica indisponível).</param>
internal sealed record GameInstallDto(
    string State,
    string Message,
    string? HelpUrl,
    string? InstalledVersion,
    string? InstalledPath,
    string? BundledVersion,
    string? BundledModFile,
    IReadOnlyList<GameTargetDto> Targets);

/// <summary>Um cartão do painel "Jogos e mods": status ao vivo + detecção do instalador (nulo para jogos sem
/// instalador, ex.: <c>mock</c>).</summary>
/// <param name="Skyrim">Detalhes do Skyrim (SKSE, Plugins.txt, bAlwaysActive, "Abrir com SKSE"); nulo nos outros jogos.</param>
/// <param name="Cyberpunk">Detalhes do Cyberpunk (VR ou monitor, outros mods, última abertura); nulo nos outros jogos.</param>
/// <param name="DllGame">Detalhes de um jogo que entra por DLL (imagem, arquivos da NVIDIA, última abertura); nulo nos outros jogos.</param>
/// <param name="Art">O desenho do jogo, em <c>data:</c>.</param>
/// <param name="Removing">O que muda ao remover o mod.</param>
internal sealed record GameCardDto(string GameId, string DisplayName, GameStatusDto? Status, GameInstallDto? Install, SkyrimCardDto? Skyrim = null, CyberpunkCardDto? Cyberpunk = null, DllGameCardDto? DllGame = null, string? Art = null, string? Removing = null);

/// <summary>Parte do cartão do Cyberpunk no painel "Jogos e mods" (<c>CyberpunkInstaller.Inspect</c>).</summary>
/// <param name="Chosen">A pasta foi escolhida à mão.</param>
/// <param name="Files"><c>none</c> | <c>complete</c> | <c>outdated</c> | <c>incomplete</c>.</param>
/// <param name="Foreign">Arquivos com o nome dos nossos que são de outro mod.</param>
/// <param name="VrEnabled">VR, monitor ou nulo (nunca escolhido = monitor).</param>
/// <param name="OpenXr">Programa de VR ativo no Windows, ou nulo.</param>
/// <param name="NotLoaded">O jogo está aberto, mas o ModBridge não entrou nele.</param>
/// <param name="LastStart">Última abertura desde a instalação, ou nulo.</param>
/// <param name="People">Personagens do ModBridge que estão no jogo (<c>iris</c>, <c>kael</c>).</param>
internal sealed record CyberpunkCardDto(
    string? GameDirectory,
    bool Chosen,
    string? GameVersion,
    bool GameSupported,
    string Files,
    IReadOnlyList<string> Foreign,
    bool? VrEnabled,
    string? OpenXr,
    bool OpenXrExists,
    IReadOnlyList<CyberpunkConflictDto> Conflicts,
    bool Running,
    bool NotLoaded,
    CyberpunkStartDto? LastStart,
    bool ContinueLast = true,
    bool MenuOnMonitor = false,
    IReadOnlyList<string>? People = null,
    bool Performance = false,
    bool WalkByHand = false,
    string Hud = "wrist",
    string Frames = "off",
    string Dlss = "game",
    bool OwnDlss = true,
    double Sharpness = 0,
    string Latency = "on",
    ModBridge.Installers.MonitorPlay? Monitor = null,
    bool FollowBody = true,
    bool ManualReload = true,
    bool BodyItems = false,
    bool PalmByLook = false,
    bool KeepWeapon = false);

/// <summary>Parte do cartão de um jogo que entra por DLL (<c>DllGameInstaller.Inspect</c>).</summary>
internal sealed record DllGameCardDto(
    string? GameDirectory,
    bool Chosen,
    string? GameVersion,
    bool GameSupported,
    string SupportedGameVersion,
    string Files,
    IReadOnlyList<string> Foreign,
    bool Running,
    CyberpunkStartDto? LastStart,
    IReadOnlyList<string> MissingNvidia,
    IReadOnlyList<string> Conflicts,
    string Notice,
    bool AsksBeforeInstall,
    ModBridge.Installers.MonitorPlay Monitor,
    string? SavesDirectory,
    IReadOnlyList<ModBridge.Installers.GameChoice> Choices,
    IReadOnlyDictionary<string, string> ChoiceValues,
    ModBridge.Installers.GameScreen Screen,
    DllGameVrDto? Vr = null);

/// <summary>O VR de um jogo que entra por DLL; nulo no cartão = o jogo não tem.</summary>
/// <param name="Enabled">VR; senão, monitor.</param>
/// <param name="OpenXr">Programa de VR ativo no Windows, ou nulo.</param>
/// <param name="Play">Como se joga em VR.</param>
/// <param name="InProgress">O VR deste jogo ainda está em desenvolvimento.</param>
internal sealed record DllGameVrDto(bool Enabled, string? OpenXr, bool OpenXrExists, ModBridge.Installers.CyberpunkVrPlay Play, bool InProgress);

/// <summary><c>dllGame/setVr</c>: verdadeiro = VR; falso = monitor.</summary>
internal sealed record DllGameVrParams(string GameId, bool Enabled);

/// <summary><c>dllGame/enterVr</c>.</summary>
internal sealed record DllGameParams(string GameId);

/// <summary><c>dllGame/setVrPlay</c>: nulo = não muda.</summary>
internal sealed record DllGameVrPlayParams(string GameId, bool? Performance = null, bool? WalkByHand = null, string? Hud = null, string? Frames = null, string? Dlss = null, bool? OwnDlss = null, string? Latency = null, bool? FollowBody = null, double? Sharpness = null, bool? ManualReload = null, bool? BodyItems = null, bool? PalmByLook = null, bool? KeepWeapon = null);

/// <summary><c>dllGame/setDirectory</c> (nulo = voltar a procurar na Steam) e <c>dllGame/findNvidia</c> (nulo = nos jogos da Steam).</summary>
internal sealed record DllGameDirectoryParams(string GameId, string? Directory = null);

/// <summary><c>dllGame/setChoice</c>: uma escolha que só aquele jogo tem.</summary>
internal sealed record DllGameChoiceParams(string GameId, string Key, string Value);

/// <summary><c>dllGame/setMonitorPlay</c>: nulo = não muda.</summary>
internal sealed record DllGameMonitorParams(string GameId, string? Frames = null, string? Dlss = null, bool? OwnDlss = null, string? Latency = null, bool? Fill = null, double? Sharpness = null);

/// <summary><c>cyberpunk/setMonitorPlay</c>: nulo = não muda. <c>Fill</c> não vale nele.</summary>
internal sealed record MonitorPlayParams(string? Frames = null, string? Dlss = null, bool? OwnDlss = null, string? Latency = null, bool? Fill = null, double? Sharpness = null);

/// <summary><c>cyberpunk/setVrStart</c>: nulo = não muda.</summary>
internal sealed record CyberpunkVrStartParams(bool? ContinueLast = null, bool? MenuOnMonitor = null);

/// <summary><c>cyberpunk/setVrPlay</c>: nulo = não muda.</summary>
internal sealed record CyberpunkVrPlayParams(bool? Performance = null, bool? WalkByHand = null, string? Hud = null, string? Frames = null, string? Dlss = null, bool? OwnDlss = null, string? Latency = null, bool? FollowBody = null, double? Sharpness = null, bool? ManualReload = null, bool? BodyItems = null, bool? PalmByLook = null, bool? KeepWeapon = null);

/// <summary><c>cyberpunk/headset</c>.</summary>
/// <param name="State"><c>connected</c> | <c>missing</c> | <c>unknown</c> (este programa de VR não diz sem abrir).</param>
/// <param name="Name">Nome do headset, se conectado.</param>
internal sealed record VrHeadsetDto(string State, string? Name);

internal sealed record CyberpunkConflictDto(string Name, string Text, IReadOnlyList<string> Files);

internal sealed record CyberpunkStartDto(long AtMs, bool On, string? Reason, bool? VrOn, string? VrReason, string LogFile);

/// <summary><c>cyberpunk/setVr</c>: verdadeiro = VR; falso = monitor.</summary>
internal sealed record CyberpunkVrParams(bool Enabled);

/// <summary><c>cyberpunk/setDirectory</c>: nulo = voltar a procurar na Steam.</summary>
internal sealed record CyberpunkDirectoryParams(string? Directory);

/// <summary>Parte do cartão do Skyrim no painel "Jogos e mods" (<c>SkyrimInstaller.Inspect</c>).</summary>
/// <param name="GameSupported">Steam na versão suportada.</param>
/// <param name="Store"><c>steam</c> | <c>gog</c> | <c>epic</c> | <c>microsoftStore</c> | <c>unknown</c>.</param>
/// <param name="Skse"><c>missing</c> | <c>otherRuntime</c> | <c>installed</c>.</param>
/// <param name="SkseArchives">Arquivos oficiais do SKSE achados em Downloads (o mais novo primeiro).</param>
/// <param name="BundledSkse">Há o build do SKSE do código-fonte oficial no pacote.</param>
internal sealed record SkyrimCardDto(
    string? GameDirectory,
    string? GameVersion,
    string SupportedGameVersion,
    bool GameSupported,
    string Store,
    string Skse,
    string? SkseVersion,
    string SupportedSkseVersion,
    bool SkseInstalledByModBridge,
    IReadOnlyList<string> SkseArchives,
    string SkseArchiveName,
    string SkseNexusUrl,
    bool BundledSkse,
    bool BundledSkseHasScripts,
    bool PluginActive,
    string PluginsFile,
    bool AlwaysActive,
    string AlwaysActiveFile,
    bool CanLaunch,
    bool AllowRemoteDesktop = false,
    bool RemoteSession = false);

/// <summary><c>skyrim/installSkse</c>: <c>archive</c> (arquivo oficial; caminho nulo = o achado em Downloads) ou
/// <c>bundled</c> (build do código-fonte oficial que vem no pacote).</summary>
internal sealed record SkyrimInstallSkseParams(string Source, string? ArchivePath);

/// <summary><c>skyrim/setAlwaysActive</c>.</summary>
internal sealed record SkyrimAlwaysActiveParams(bool Enabled);

/// <summary><c>skyrim/setAllowRemoteDesktop</c>.</summary>
internal sealed record SkyrimAllowRemoteDesktopParams(bool Enabled);

internal sealed record GamesStatusDto(IReadOnlyList<GameCardDto> Games, string BridgeState);

internal sealed record InstallResultDto(bool Success, string Message, string? InstalledPath);

/// <summary>Controle virtual (ViGEmBus), pelo <c>Input.GetInputStatus</c> do bridge.</summary>
/// <param name="BridgeReachable">O bridge respondeu (falso = status desconhecido; veja <paramref name="Error"/>).</param>
/// <param name="CliAvailable">O <c>modbridge.exe</c> (instalador do driver) foi encontrado.</param>
internal sealed record GamepadStatusDto(
    bool BridgeReachable,
    bool Gamepad,
    bool Keyboard,
    bool Mouse,
    string? Reason,
    string? DriverVersion,
    string? Error,
    bool CliAvailable,
    bool Installing);

internal sealed record GamepadInstallResultDto(bool Success, int ExitCode, string Message, bool BridgeRestarted);

/// <summary><c>app/openProject</c> (.NET → front-end): abrir este projeto (outra instância, <c>--project</c>, bandeja).</summary>
internal sealed record OpenProjectRequestDto(string Directory);

// ---------------------------------------------------------------------- IA local (IA-CONTRACTS §6)

/// <summary><c>ai/loadModel</c>: modelo, placa (<c>gpu:0</c> | <c>gpu:1</c> | <c>cpu</c>; nula = a do motor) e residência
/// (<c>default</c> | <c>disk</c> | <c>ram</c> | <c>vram</c>; nula = padrão).</summary>
internal sealed record AiLoadModelParams(string Model, string? Device, string? Residency);

/// <summary><c>ai/unloadModel</c>.</summary>
internal sealed record AiModelParams(string Model);

/// <summary><c>ai/trace</c>: quantas chamadas (nulo = 100; máximo 200).</summary>
internal sealed record AiTraceParams(int? Max);

/// <summary><c>ai/test</c>: perfil (nulo = o padrão do projeto), texto e o que juntar (só com sessão de jogo).</summary>
internal sealed record AiTestParams(string? Profile, string? Prompt, bool WithScreen, bool WithContext);

/// <summary><c>run/brainControl</c>: <c>start</c> | <c>stop</c> | <c>wake</c> | <c>dryRunOn</c> | <c>dryRunOff</c>.</summary>
internal sealed record BrainControlParams(string Name, string Action);

/// <summary>Um modelo do motor-llm.</summary>
/// <param name="State">Nome da situação no motor: <c>Desconhecida</c>, <c>Ausente</c>, <c>NoDisco</c>, <c>Carregando</c>,
/// <c>NaRam</c>, <c>NaVram</c>, <c>Erro</c> ou <c>Online</c> (modelo online pronto).</param>
/// <param name="Progress">Progresso do carregamento (0–1).</param>
/// <param name="IsOnline">Modelo online (<c>provedor:modelo</c>): roda numa API externa e os dados saem do computador. O motor
/// só lista os online com o aceite registrado nele.</param>
/// <param name="Provider">Provedor do modelo online (<c>anthropic</c>, <c>openai</c>…); vazio = local.</param>
internal sealed record AiModelDto(
    string Name,
    string State,
    string Device,
    bool IsDefault,
    bool Image,
    bool Json,
    bool Tools,
    bool Thinking,
    bool Audio,
    bool Video,
    bool IsReady,
    bool IsLoading,
    float Progress,
    ulong BytesVram,
    ulong BytesRam,
    string? Error,
    bool IsOnline = false,
    string Provider = "");

/// <summary>Placa de vídeo vista pelo motor (bytes).</summary>
internal sealed record AiGpuDto(int Index, string Name, ulong VramTotal, ulong VramFree);

/// <summary>Status da IA local (<c>AiStatus</c> do Runtime) + o que o Studio sabe do executável do motor.</summary>
/// <param name="MotorPath">Caminho conhecido do <c>MotorLLM.exe</c> (nulo = desconhecido).</param>
/// <param name="CanStartMotor">Motor fechado e caminho conhecido: "Abrir motor-llm" funciona.</param>
/// <param name="StartMotorWithStudio">Opção "abrir o motor-llm junto com o ModBridge".</param>
internal sealed record AiStatusDto(
    bool Enabled,
    bool Available,
    string? Address,
    string? MotorVersion,
    string? DefaultModel,
    IReadOnlyList<AiModelDto> Models,
    IReadOnlyList<AiGpuDto> Gpus,
    int Sessions,
    int Queued,
    string Summary,
    string? MotorPath,
    bool CanStartMotor,
    bool StartMotorWithStudio);

/// <summary><c>ai/loadProgress</c> (.NET → front-end): etapa e progresso (0–1) do carregamento de um modelo.</summary>
/// <param name="Done">Terminou (com sucesso ou não); <paramref name="Error"/> diz o motivo da falha.</param>
internal sealed record AiLoadProgressDto(string Model, string Stage, float Progress, bool Done = false, string? Error = null);

/// <summary><c>ai/acceptOnline</c>: a versão do texto do aceite que o usuário leu (a de <see cref="AiOnlineStatusDto.TextVersion"/>).</summary>
internal sealed record AiOnlineConsentParams(uint TextVersion);

/// <summary>Um provedor de modelos online, como o motor informa (a chave nunca sai do motor: só se há uma).</summary>
/// <param name="Id"><c>anthropic</c> | <c>openai</c> | <c>xai</c> | <c>nvidia</c> | <c>google</c> | <c>deepseek</c> | <c>minimax</c> |
/// <c>zai</c> | <c>openrouter</c>.</param>
/// <param name="Name">Nome para a tela (ex.: <c>Anthropic (Claude)</c>).</param>
/// <param name="HasKey">Há chave configurada no motor (Modelos › Online › Provedores, na tela do motor).</param>
/// <param name="Recommended">Modelos recomendados, já como <c>provedor:modelo</c>.</param>
internal sealed record AiOnlineProviderDto(string Id, string Name, bool HasKey, IReadOnlyList<string> Recommended);

/// <summary>
/// <c>ai/online</c>, <c>ai/acceptOnline</c>, <c>ai/revokeOnline</c>: o consentimento dos modelos online como o MOTOR guarda (a
/// fonte única) e os provedores. O Studio mostra <see cref="Title"/>/<see cref="Text"/> sem mudar uma palavra.
/// </summary>
/// <param name="Supported">O motor tem modelos online (protocolo v3); falso num motor anterior ou fechado.</param>
/// <param name="Accepted">O usuário aceitou o envio de dados para fora (na versão atual do texto).</param>
/// <param name="AcceptedAt">Quando aceitou (ms desde 1970, UTC; nulo = não aceito).</param>
/// <param name="AcceptedBy">Onde aceitou: <c>painel</c> (tela do motor) ou <c>grpc:modbridge-studio</c>.</param>
/// <param name="RevokedAt">A última revogação (ms desde 1970, UTC; nulo = nunca).</param>
/// <param name="TextVersion">A versão do texto: volta em <c>ai/acceptOnline</c>.</param>
/// <param name="Title">Título do diálogo do aceite.</param>
/// <param name="Text">Texto do aceite (parágrafos separados por linha em branco).</param>
/// <param name="Error">Por que não deu para consultar (motor fechado, IA desligada…); nulo = consultou.</param>
internal sealed record AiOnlineStatusDto(
    bool Supported,
    bool Accepted,
    long? AcceptedAt,
    string? AcceptedBy,
    long? RevokedAt,
    uint TextVersion,
    string Title,
    string Text,
    IReadOnlyList<AiOnlineProviderDto> Providers,
    string? Error = null);

/// <summary><c>ai/startMotor</c>.</summary>
internal sealed record AiStartMotorResultDto(bool Started, string Message);

/// <summary>Um perfil de IA (<c>ai.profiles</c> do manifesto), no formato do JSON do manifesto.</summary>
/// <param name="SystemPrompt">System do perfil (JSON: <c>system</c>; o nome evita conflito com o namespace System).</param>
/// <param name="TimeoutMs">Tempo máximo de uma chamada (0 = o padrão, 20 s).</param>
internal sealed record AiProfileDto(
    string Name,
    string? Model,
    string? Device,
    bool Preload,
    [property: JsonPropertyName("system")] string? SystemPrompt,
    int? MaxTokens,
    float? Temperature,
    bool? Think,
    int Priority,
    int ImageTokens,
    int ContextTokens,
    int ConversationTokens,
    IReadOnlyList<string>? Fallback,
    int TimeoutMs,
    int MaxCallsPerMinute);

/// <summary><c>ai/profiles</c> / <c>ai/saveProfiles</c>: a seção <c>ai</c> do manifesto do projeto aberto.</summary>
/// <param name="FromProject">Veio do projeto aberto (falso = sem projeto: o padrão, que não pode ser salvo).</param>
/// <param name="Warning">Aviso ao ler (ex.: seção <c>ai</c> com erro no manifesto; o Studio mostra o padrão).</param>
internal sealed record AiProfilesDto(
    string? DefaultProfile,
    string? Address,
    bool Trace,
    IReadOnlyList<AiProfileDto>? Profiles,
    bool FromProject,
    string? Warning = null);

/// <summary><c>ai/test</c>: resposta do teste de um perfil.</summary>
/// <param name="Outcome"><c>ok</c> | <c>fallback</c> | <c>error</c> | <c>timeout</c> | <c>unavailable</c> | <c>rateLimited</c>.</param>
/// <param name="TraceId">Id no rastro (painel IA → Chamadas); nulo sem sessão (teste direto no motor).</param>
/// <param name="Note">Observação (ex.: sem sessão de jogo, o teste foi sem print e sem contexto).</param>
/// <param name="ConsentRequired">Falhou porque o modelo é online e o aceite dos modelos online não foi dado no motor: o
/// Studio oferece o diálogo do aceite.</param>
internal sealed record AiTestResultDto(
    string? Text,
    string Profile,
    string? Model,
    long ElapsedMs,
    string Outcome,
    string? Error,
    long? TraceId,
    string? Note,
    bool ConsentRequired = false);

/// <summary>Chamada de ferramenta feita pelo modelo.</summary>
internal sealed record AiToolCallDto(string Name, string ArgumentsJson, string Result, bool Executed, long ElapsedMs, string? Error);

/// <summary>Uma chamada à IA (<c>AiCallRecord</c>) para o painel IA → Chamadas.</summary>
/// <param name="Time">Quando (ms desde 1970, UTC).</param>
/// <param name="Image">Primeira imagem como <c>data:image/jpeg;base64,...</c> (nula se não houve ou já saiu do anel).</param>
/// <param name="Provider">Provedor do modelo online que respondeu (<c>anthropic</c>…); vazio = modelo local.</param>
/// <param name="CostUsd">Custo estimado da chamada em US$ (modelo online; nulo = local ou desconhecido).</param>
internal sealed record AiCallDto(
    long Id,
    long Time,
    string Source,
    string SessionId,
    string Profile,
    string Model,
    string Kind,
    string System,
    string Context,
    string Prompt,
    int ImageCount,
    string? Image,
    string? Response,
    string? Thinking,
    IReadOnlyList<AiToolCallDto> ToolCalls,
    int? PromptTokens,
    int? GeneratedTokens,
    long? TtftMs,
    long ElapsedMs,
    string Outcome,
    string? Error,
    string? Tag,
    string Provider = "",
    double? CostUsd = null);

/// <summary><c>ai/trace</c> (.NET → front-end): chamadas novas, em lotes a cada 250 ms.</summary>
internal sealed record AiTraceBatchDto(IReadOnlyList<AiCallDto> Calls, int Dropped);

/// <summary>Um cérebro do projeto em execução (<c>BrainInfo</c>).</summary>
/// <param name="File">Arquivo do cérebro (caminho absoluto, se conhecido).</param>
/// <param name="LastCycleAtMs">Último ciclo (ms desde 1970, UTC).</param>
internal sealed record BrainInfoDto(
    string Name,
    string TypeName,
    string? File,
    string? Profile,
    int EveryMs,
    IReadOnlyList<string> WakeOn,
    bool Running,
    bool DryRun,
    long Cycles,
    long? LastCycleAtMs,
    string? LastOutcome,
    string? LastDecision,
    string? Description);

/// <summary><c>run/brainCycle</c> (.NET → front-end): um ciclo de cérebro terminou (<c>BrainCycleInfo</c>).</summary>
/// <param name="Outcome"><c>acted</c> | <c>dryRun</c> | <c>skipped</c> | <c>fallback</c> | <c>noAction</c> | <c>error</c> |
/// <c>cancelled</c> | <c>rateLimited</c>.</param>
/// <param name="Time">Quando o Studio recebeu (ms desde 1970, UTC).</param>
internal sealed record BrainCycleDto(
    string Brain,
    long Number,
    string TriggerKind,
    string? EventType,
    string Outcome,
    string? Decision,
    long ThinkMs,
    long ActMs,
    string? Error,
    long? TraceId,
    long Time);

// ---------------------------------------------------------------------- pasta de dados do personagem

/// <summary><c>project/openDataFolder</c>: o que abrir no Explorer do Windows.</summary>
/// <param name="Target"><c>state</c> (padrão: a pasta de dados inteira) | <c>memory</c> (a pasta <c>memoria</c>, no JSON,
/// ou o arquivo <c>memoria.db</c>, no SQLite) | <c>learning</c> (a pasta <c>aprendizado</c>).</param>
internal sealed record DataFolderParams(string? Target);

/// <summary>Resposta de <c>project/openDataFolder</c>.</summary>
/// <param name="Path">O que foi aberto: a pasta, ou o arquivo (selecionado na pasta dele).</param>
/// <param name="StateDirectory">A pasta de dados do projeto aberto (ver <see cref="ProjectInfoDto.StateDirectory"/>).</param>
/// <param name="Found">O alvo pedido já existia. Falso = nada gravado ainda: abriu a pasta de dados no lugar.</param>
/// <param name="Created">A pasta de dados não existia e foi criada (vazia) para poder abrir.</param>
/// <param name="Storage"><c>json</c> | <c>sqlite</c>: formato da memória e do aprendizado (seção <c>memory</c> do manifesto).</param>
internal sealed record DataFolderResultDto(string Path, string StateDirectory, bool Found, bool Created, string Storage);

// ---------------------------------------------------------------------- memória dos personagens (ModBridge.Memory)

/// <summary><c>memory/get</c> e <c>memory/clear</c>: a memória de um personagem (mundo como veio em <c>memory/list</c>;
/// a global usa <c>_global</c>).</summary>
internal sealed record MemoryKeyParams(string World, string Name);

/// <summary><c>memory/deleteFact</c>.</summary>
internal sealed record MemoryFactParams(string World, string Name, string Key);

/// <summary><c>memory/deleteEpisode</c>.</summary>
internal sealed record MemoryEpisodeParams(string World, string Name, long Id);

/// <summary><c>memory/deleteRelationship</c>.</summary>
internal sealed record MemoryRelationshipParams(string World, string Name, string Who);

/// <summary>Resumo de uma memória (<c>MemoryInfo</c>) para a lista da aba Memória.</summary>
/// <param name="UpdatedAtMs">Última mudança (ms desde 1970, UTC); nula se nunca mudou.</param>
internal sealed record MemoryInfoDto(
    string World,
    string Name,
    bool IsGlobal,
    int Facts,
    int Episodes,
    int Relationships,
    bool HasSummary,
    long? UpdatedAtMs);

/// <summary><c>memory/list</c> / <c>memory/clear</c>: as memórias do projeto aberto.</summary>
/// <param name="Source"><c>none</c> (sem projeto) | <c>running</c> (o <c>ProjectHost</c> do projeto aberto está rodando
/// no Studio — F5 ou segundo plano: ao vivo) | <c>disk</c> (projeto parado: lido do disco; vazio se nada foi gravado).</param>
/// <param name="Storage"><c>json</c> | <c>sqlite</c> (nulo sem projeto).</param>
/// <param name="Location">Onde fica (relativo ao projeto, ex.: <c>.state/memoria</c> ou <c>.state/memoria.db</c>).</param>
/// <param name="Memories">Ordem: por mundo (as globais por último), depois por nome.</param>
/// <param name="Warning">Aviso (ex.: seção <c>memory</c> do manifesto com erro: vale o padrão, JSON).</param>
internal sealed record MemoryListDto(
    string? ProjectDirectory,
    string Source,
    string? Storage,
    string? Location,
    IReadOnlyList<MemoryInfoDto> Memories,
    string? Warning);

/// <summary>Um fato (chave → valor JSON).</summary>
internal sealed record MemoryFactDto(string Key, JsonElement Value);

/// <summary>Um episódio (<c>MemoryEpisode</c>).</summary>
/// <param name="Time">Quando (ms desde 1970, UTC).</param>
/// <param name="Importance">0–1.</param>
internal sealed record MemoryEpisodeDto(
    long Id,
    long Time,
    string Text,
    string? Kind,
    IReadOnlyList<string> About,
    double Importance,
    string? Source,
    long? GameDay);

/// <summary>Uma relação (<c>Relationship</c>).</summary>
/// <param name="Affinity">De -1 (inimizade) a 1 (amizade).</param>
/// <param name="Notes">Últimas notas (motivos das mudanças).</param>
internal sealed record MemoryRelationshipDto(
    string Who,
    double Affinity,
    int Meetings,
    long? FirstSeenMs,
    long? LastSeenMs,
    IReadOnlyList<string> Notes);

/// <summary><c>memory/get</c> e as remoções de item: a memória inteira de um personagem (<c>MemorySnapshot</c>).</summary>
/// <param name="Episodes">Mais novos primeiro.</param>
/// <param name="Relationships">Por afinidade (maior primeiro).</param>
/// <param name="Source"><c>running</c> | <c>disk</c> (como em <see cref="MemoryListDto"/>).</param>
internal sealed record MemorySnapshotDto(
    string World,
    string Name,
    bool IsGlobal,
    string? Summary,
    IReadOnlyList<MemoryFactDto> Facts,
    IReadOnlyList<MemoryEpisodeDto> Episodes,
    IReadOnlyList<MemoryRelationshipDto> Relationships,
    long? UpdatedAtMs,
    string Source);
