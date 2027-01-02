using System.Diagnostics;
using System.Text;

namespace ModBridge.Installers;

/// <summary>Tudo o que o instalador de um jogo que entra por DLL achou (o <see cref="GameInstallStatus"/> é um resumo disto).</summary>
/// <param name="GameDirectory">Pasta do jogo ou nulo.</param>
/// <param name="Chosen">A pasta foi escolhida à mão.</param>
/// <param name="GameFileVersion">Versão do executável.</param>
/// <param name="GameSupported">A versão é a que a DLL conhece.</param>
/// <param name="Files">Arquivos do ModBridge.</param>
/// <param name="Foreign">Arquivos com o nome dos nossos que não são nossos: impedem a instalação.</param>
/// <param name="InstalledVersion">Versão do ModBridge instalada, se conhecida.</param>
/// <param name="Running">O jogo está aberto.</param>
/// <param name="LastStart">A última abertura com o que está instalado agora, ou nulo.</param>
/// <param name="MissingNvidia">Arquivos do DLSS que não achamos neste computador.</param>
/// <param name="Conflicts">Outros mods que podem atrapalhar.</param>
/// <param name="BundledPayload">Pasta com as DLLs do pacote, ou nulo.</param>
public sealed record DllGameDetection(
    string? GameDirectory,
    bool Chosen,
    string? GameFileVersion,
    bool GameSupported,
    ModFilesState Files,
    IReadOnlyList<string> Foreign,
    string? InstalledVersion,
    bool Running,
    ModStart? LastStart,
    IReadOnlyList<string> MissingNvidia,
    IReadOnlyList<ModConflict> Conflicts,
    string? BundledPayload)
{
    /// <summary>Loja, quando o mod só conhece o jogo da Steam e este é de outra; ou nulo.</summary>
    public string? Store { get; init; }

    /// <summary>O jogo mudou de versão depois da instalação.</summary>
    public bool GameUpdated { get; init; }

    /// <summary>O jogo está aberto, mas o ModBridge não entrou nele.</summary>
    public bool NotLoaded { get; init; }

    /// <summary>O programa de VR ativo, ou nulo.</summary>
    public OpenXrRuntimeInfo? OpenXr { get; init; }

    /// <summary>O que foi montado na instalação e está no jogo, pelo nome.</summary>
    public IReadOnlyList<string> Built { get; init; } = [];

    /// <summary>Arquivos do XeSS que faltam para os quadros gerados da Intel.</summary>
    public IReadOnlyList<string> MissingIntel { get; init; } = [];
}

/// <summary>Dependências trocáveis do <see cref="DllGameInstaller"/> (testes com pastas falsas).</summary>
public sealed class DllGameInstallerOptions
{
    /// <summary>Pasta da Steam (nulo = <see cref="SteamLibraries.FindSteam"/>).</summary>
    public Func<string?>? SteamDirectoryLocator { get; init; }

    /// <summary>Versão de um arquivo.</summary>
    public Func<string, string?>? FileVersionReader { get; init; }

    /// <summary>Pasta com as DLLs do pacote (nulo = <see cref="GameInstallers.FindBundledMod(string)"/>).</summary>
    public Func<string?>? BundledPayloadLocator { get; init; }

    /// <summary>A pasta de dados do ModBridge (nulo = a que está em uso).</summary>
    public string? HomeDirectory { get; init; }

    /// <summary>Quando o jogo desta pasta foi aberto (nulo = fechado).</summary>
    public Func<string, DateTime?>? GameStartedAt { get; init; }

    /// <summary>O que uma DLL diz ser (outros mods).</summary>
    public Func<string, string?>? FileDescriptionReader { get; init; }

    /// <summary>O <c>.json</c> do programa de VR ativo.</summary>
    public Func<string?>? OpenXrManifestReader { get; init; }

    /// <summary>A placa de vídeo (nulo = <see cref="GraphicsCard.Here"/>).</summary>
    public Func<GraphicsCard?>? GraphicsCardReader { get; init; }

    /// <summary>Monta um arquivo (nulo = roda a ferramenta do conector).</summary>
    internal BuiltFiles.Builder? FileBuilder { get; init; }

    /// <summary>Abre um programa ou endereço.</summary>
    public Action<ProcessStartInfo>? ProcessStarter { get; init; }

    /// <summary>Põe a cópia temporária no lugar (testes: queda no meio).</summary>
    public Action<string, string>? FileMover { get; init; }
}

/// <summary>
/// Um jogo sem carregador de mods, na Steam ou na pasta escolhida: põe ao lado do executável a proxy, que o jogo abre sozinho, e a DLL do
/// ModBridge. Cada jogo diz os nomes, a versão e os textos dele; o resto é igual para todos.
/// </summary>
public abstract class DllGameInstaller : IGameModInstaller, IGameSaves
{
    /// <summary>Id do único alvo (a pasta do jogo).</summary>
    public const string TargetId = "game";

    /// <summary>Os quadros gerados da Intel e a baixa latência que eles exigem.</summary>
    private static readonly string[] s_xess = ["libxell.dll", "libxess_fg.dll"];

    private readonly DllGameInstallerOptions _options;
    private readonly Lock _writing = new();

    /// <summary>Instalador com dependências próprias (testes).</summary>
    protected DllGameInstaller(DllGameInstallerOptions? options) => _options = options ?? new DllGameInstallerOptions();

    // ------------------------------------------------------------------ o que cada jogo diz

    /// <inheritdoc />
    public abstract string GameId { get; }

    /// <inheritdoc />
    public abstract string DisplayName { get; }

    /// <inheritdoc />
    public virtual bool HasCoop => false;

    /// <summary>App id na Steam.</summary>
    protected abstract string AppId { get; }

    /// <summary>Pasta do jogo em <c>steamapps\common</c>.</summary>
    protected abstract string SteamInstallDir { get; }

    /// <summary>Pasta do executável e das DLLs, dentro da do jogo.</summary>
    protected abstract string Bin { get; }

    /// <summary>Executável, em <see cref="Bin"/>.</summary>
    public abstract string Executable { get; }

    /// <summary>DLL que o jogo carrega sozinho.</summary>
    protected abstract string Proxy { get; }

    /// <summary>DLL do ModBridge.</summary>
    protected abstract string Mod { get; }

    /// <summary>Outros programas nossos que vão junto.</summary>
    protected virtual IReadOnlyList<string> Programs => [];

    /// <summary>Versão do jogo que a DLL conhece. Com mais de uma, a recomendada.</summary>
    public abstract string KnownVersion { get; }

    /// <summary>A versão conhecida que esta é, ou nulo se a DLL não a conhece.</summary>
    public virtual string? KnownAs(string? version) => version is not null && VersionText.Compare(version, KnownVersion) == 0 ? KnownVersion : null;

    /// <summary>Extensão dos saves.</summary>
    protected abstract string SavePattern { get; }

    /// <summary>Nome do log da DLL na pasta de dados.</summary>
    protected virtual string LogName => $"modbridge-{GameId}.log";

    /// <summary>O que a pessoa precisa saber antes de instalar.</summary>
    public abstract string Notice { get; }

    /// <summary>Instalar muda algo fora do mod (como perder o online): só com o sim da pessoa, nunca pelo atalho.</summary>
    public virtual bool AsksBeforeInstall => false;

    /// <summary>Título do aviso.</summary>
    protected virtual string? NoticeTitle => null;

    /// <summary>A situação de quem está instalado, numa frase.</summary>
    protected virtual string InstalledText => HasVr ? $"Instalado, em modo {(VrEnabled ? "VR" : "monitor")}." : "Instalado.";

    /// <summary>O que dizer depois de remover.</summary>
    protected virtual string RemovedText => "O jogo volta a usar o seu save normal.";

    /// <summary>O que fazer se algo com o nome dos nossos mudou e ficou na pasta. Com um texto, a remoção conta como não terminada.</summary>
    protected virtual string? KeptText => null;

    /// <summary>O mod tem VR: a pessoa escolhe entre ele e o monitor.</summary>
    public virtual bool HasVr => false;

    /// <summary>Em VR, os equipamentos aparecem no corpo se a pessoa não escolheu.</summary>
    protected virtual bool ShowsBodyItems => true;

    /// <summary>Em VR, o painel da palma abre só com o olhar se a pessoa não escolheu.</summary>
    protected virtual bool PalmByLook => false;

    /// <summary>Em VR, aceita desenhar um olho e refazer o outro.</summary>
    public virtual bool VrOneEye => false;

    /// <summary>Tem escolhas de como o VR começa (<see cref="VrStart"/>).</summary>
    public virtual bool HasVrStart => false;

    /// <summary>O jogo traz DLSS e Reflex próprios, que continuam como opção.</summary>
    public virtual bool GameDlss => false;

    /// <summary>O mod só conhece o jogo vendido na Steam.</summary>
    protected virtual bool OnlySteam => false;

    /// <summary>Como abrir em VR; nulo = como sempre.</summary>
    protected virtual ConnectorLaunch? VrLaunch => null;

    /// <summary>O que montar na instalação; nulo = nada.</summary>
    protected virtual ConnectorBuild? Build => null;

    /// <summary>Outros mods deste jogo que se conhece.</summary>
    protected virtual IReadOnlyList<KnownMod> KnownMods => [];

    /// <summary>O VR ainda está em desenvolvimento, e a tela diz isso.</summary>
    public virtual bool VrInProgress => false;

    /// <summary>Os textos e o desenho da tela Jogar.</summary>
    public abstract GameScreen Screen { get; }

    /// <summary>Versão do que será instalado.</summary>
    protected virtual string PackageVersion => DllPackage.OwnVersion;

    /// <summary>De onde o jogo espera ser aberto, fora da Steam.</summary>
    protected virtual string WorkingDirectory(string game) => Path.Combine(game, Bin);

    /// <summary>Versão do executável.</summary>
    protected virtual string? ReadVersion(string exe) => (_options.FileVersionReader ?? GameFiles.Version)(exe);

    /// <summary>Pasta escolhida à mão no Studio (nulo = procurar na Steam).</summary>
    public string? ChosenDirectory { get; set; }

    /// <summary>A pasta de dados que a pessoa escolheu. O jogo a conhece pelo <see cref="GameHome"/>.</summary>
    private string Home => _options.HomeDirectory ?? GameHome.Current;

    /// <summary>Configuração, logs e arquivos da NVIDIA.</summary>
    public string DataDirectory => Path.Combine(Home, GameId);

    /// <summary>Os saves de jogar com o mod, na pasta de dados. Quem a cria e a enche é a DLL, na primeira abertura. O save normal do jogo nunca
    /// é tocado.</summary>
    public string SavesDirectory => Path.Combine(Home, "saves", GameId);

    /// <inheritdoc />
    public GameSaves? FindSaves() => Directory.Exists(SavesDirectory) ? new GameSaves(SavesDirectory, SavePattern) : null;

    /// <summary>As escolhas da pessoa neste jogo.</summary>
    public string ConfigFile => Path.Combine(DataDirectory, "vr.toml");

    /// <summary>Log da DLL.</summary>
    public string GameLogFile => Path.Combine(DataDirectory, LogName);

    private DllPackage Package => new(Proxy, Mod, Bin, _options.FileMover, Programs);

    // Se a pasta do jogo não aceita escrita, a proxy escreve na de dados de costume: ela ainda não leu qual é a da pessoa.
    private string[] ProxyLogFiles(string game) =>
        [Path.Combine(game, Bin, DllPackage.LogName), Path.Combine(_options.HomeDirectory ?? GameHome.Usual, DllPackage.LogName)];

    /// <summary>O <c>modbridge.log</c> escrito por último (diagnóstico), ou nulo.</summary>
    public string? LastProxyLog() =>
        FindGame(null).Game is { } game ? ProxyLogFiles(game).Where(File.Exists).MaxBy(File.GetLastWriteTimeUtc) : null;

    /// <summary>Os arquivos do pacote. Vazio se faltar um dos nossos.</summary>
    internal IReadOnlyList<(string Source, string Name)> Plan(string payload) => Package.Plan(payload);

    // ------------------------------------------------------------------ detecção

    /// <inheritdoc />
    public GameInstallStatus Detect(string? gameDirectory = null) => ToStatus(Inspect(gameDirectory));

    /// <summary>Detecção completa. Só leitura.</summary>
    public DllGameDetection Inspect(string? gameDirectory = null)
    {
        var (game, chosen) = FindGame(gameDirectory);
        var payload = Payload();
        if (game is null)
        {
            return new DllGameDetection(null, false, null, false, ModFilesState.None, [], null, false, null, [], [], payload);
        }

        var bin = Path.Combine(game, Bin);
        var version = ReadVersion(Path.Combine(bin, Executable));
        var manifest = DllManifest.Load(bin);
        var (state, foreign) = Package.Examine(bin, manifest, payload);
        if (state == ModFilesState.Complete && payload is not null && BuildIn(game) is { } build && BuiltFiles.Stale(build, payload, version))
        {
            state = ModFilesState.Outdated;
        }

        var started = GameStartedAt(game);
        var last = state == ModFilesState.None ? null : ModLogs.LastStart(ProxyLogFiles(game), GameLogFile, Executable, Mod);
        if (last is not null && manifest is not null && last.At.ToUniversalTime() < manifest.InstalledAt)
        {
            last = null; // de antes desta instalação
        }

        // Aberto há mais de 20 s sem uma linha da proxy: ela não entrou.
        var notLoaded = state != ModFilesState.None && started is { } s && s != DateTime.MinValue
                        && DateTime.Now - s > TimeSpan.FromSeconds(20) && (last is null || last.At < s.AddSeconds(-2));
        var store = OnlySteam ? OtherStore(game) : null;
        return new DllGameDetection(
            game,
            chosen,
            version,
            KnownAs(version) is not null && store is null,
            state,
            foreign,
            state == ModFilesState.None ? null : manifest?.Version,
            started is not null,
            last,
            GameDlss ? [] : Useful(NvidiaFiles.Missing(bin, DataDirectory)), // o jogo que tem o dele já traz os arquivos
            ModConflicts.Find(game, Bin, Proxy, KnownMods, HasVr, _options.FileDescriptionReader ?? ModConflicts.Describe),
            payload)
        {
            Store = store,
            GameUpdated = state != ModFilesState.None && manifest?.GameVersion is { } before && version is not null && before != version,
            NotLoaded = notLoaded,
            OpenXr = HasVr ? OpenXrRuntimes.Describe(_options.OpenXrManifestReader is { } read ? read() : OpenXrRuntimes.ActiveManifest()) : null,
            Built = BuildIn(game) is { } place ? BuiltFiles.Ready(place) : [],
            MissingIntel = [.. s_xess.Where(name => !File.Exists(Path.Combine(bin, name)) && !File.Exists(Path.Combine(DataDirectory, name)))],
        };
    }

    /// <summary>A placa de vídeo, ou nulo se não deu para saber.</summary>
    public GraphicsCard? Card => _options.GraphicsCardReader is { } read ? read() : GraphicsCard.Here;

    /// <summary>Destes arquivos da NVIDIA, os que servem à placa: não se pede o que ela não usa.</summary>
    private IReadOnlyList<string> Useful(IReadOnlyList<string> names) =>
        Card is not { } card ? names : [.. names.Where(name => name == NvidiaFiles.Frames ? card.Frames : card.Dlss)];

    private BuiltFiles.Place? BuildIn(string game) => Build is { } build ? new BuiltFiles.Place(build, game, Path.Combine(game, Bin)) : null;

    /// <summary>A loja de onde o jogo veio, se não for a Steam.</summary>
    private static string? OtherStore(string game) =>
        Directory.EnumerateFiles(game, "goggame-*.info").Any() ? "GOG"
        : Directory.Exists(Path.Combine(game, ".egstore")) ? "Epic Games"
        : game.Contains(@"\XboxGames\", StringComparison.OrdinalIgnoreCase) || File.Exists(Path.Combine(game, "MicrosoftGame.config")) ? "Microsoft Store"
        : null;

    private GameInstallStatus ToStatus(DllGameDetection d)
    {
        var bundled = d.BundledPayload is null ? null : PackageVersion;
        if (d.GameDirectory is not { } game)
        {
            return new GameInstallStatus(InstallState.NotDetected,
                $"{DisplayName} não encontrado nas bibliotecas da Steam. Se ele estiver em outro lugar, escolha a pasta.", [], null) { BundledVersion = bundled };
        }

        var installed = d.Files != ModFilesState.None;
        var bin = Path.Combine(game, Bin);
        var target = new GameInstallTarget(TargetId, $"{DisplayName} {KnownAs(d.GameFileVersion) ?? d.GameFileVersion}".TrimEnd(), bin, null)
        {
            InstalledModFile = installed ? Path.Combine(bin, Mod) : null,
            InstalledModVersion = installed ? d.InstalledVersion ?? "instalado" : null,
            GameVersion = KnownAs(d.GameFileVersion) ?? d.GameFileVersion,
        };
        var (state, message) = d switch
        {
            { Store: { } store } => (InstallState.UnsupportedVersion,
                $"Este jogo é da {store}. Por enquanto o ModBridge só conhece o da Steam; nele, nada é instalado."),
            { GameSupported: false } => (InstallState.UnsupportedVersion,
                $"{(d.GameUpdated ? "O jogo foi atualizado. " : string.Empty)}O ModBridge conhece a versão {KnownVersion}, e este jogo é a {d.GameFileVersion ?? "sem versão"}. "
                + (installed ? "O mod não liga, e o jogo abre normalmente. Espere uma versão nova do mod." : "Nada é instalado.")),
            { Foreign.Count: > 0 } => (installed ? InstallState.Outdated : InstallState.GameFound,
                $"Já existe {string.Join(" e ", d.Foreign)} em {bin}, e não é o do ModBridge (outros mods usam esse nome, como o Mod Engine). Não mexemos no que não é nosso: "
                + "remova o outro mod e tente de novo."),
            { Files: ModFilesState.None } => (InstallState.GameFound, "Jogo encontrado. O ModBridge não está instalado. " + Notice),
            { Files: ModFilesState.Incomplete } => (InstallState.Outdated,
                "A instalação está incompleta: parou no meio, ou o antivírus tirou um arquivo. Repare para corrigir."),
            { Files: ModFilesState.Outdated } => (InstallState.Outdated, "Há uma versão diferente do mod neste ModBridge. Atualize."),
            _ => (InstallState.Installed, InstalledText),
        };
        return new GameInstallStatus(state, message, installed || (d.GameSupported && d.Foreign.Count == 0) ? [target] : [], null)
        {
            InstalledVersion = installed ? d.InstalledVersion : null,
            InstalledPath = target.InstalledModFile,
            BundledVersion = bundled,
            Notes = Notes(d),
        };
    }

    private List<GameNote> Notes(DllGameDetection d)
    {
        var others = d.Conflicts.Select(c => new GameNote("mod:" + c.Id, $"{DisplayName}: {c.Name}", c.Text, d.Files != ModFilesState.None));
        if (d.Files == ModFilesState.None)
        {
            return [.. others];
        }

        var notes = new List<GameNote>();
        if (AsksBeforeInstall || FindSaves() is not null)
        {
            notes.Add(new(AsksBeforeInstall ? "offline" : "saves", NoticeTitle ?? $"{DisplayName}: saves", Notice, false));
        }

        if (VrEnabled)
        {
            var title = $"{DisplayName} em VR";
            notes.Add(d.OpenXr switch
            {
                null => new("vr", title, "Nenhum programa de VR ativo no Windows. Abra o do seu headset e defina-o como runtime OpenXR; até lá, o jogo abre no monitor.", true),
                { Exists: false } x => new("vr", title, $"O programa de VR ativo ({x.Name}) não está mais no computador. Defina outro como runtime OpenXR.", true),
                { } x => new("vr", title, $"Vai usar o {x.Name}.", false),
            });
        }

        if (d.NotLoaded)
        {
            notes.Add(new("start", $"{DisplayName}: última abertura", "O jogo está aberto, mas o ModBridge não entrou nele. Feche o jogo, repare a instalação e veja se outro mod atrapalha.", true));
        }
        else if (d.LastStart is { } start)
        {
            var title = $"{DisplayName}: última abertura";
            notes.Add(start switch
            {
                { On: false } => new("start", title, "O ModBridge não ligou. " + (start.Reason ?? "O log não diz o motivo."), true),
                { Reason: { } reason } => new("start", title, "O ModBridge ligou, mas algo falhou. " + reason, true),
                { VrOn: false } when VrEnabled => new("start", title, "O ModBridge ligou, mas o VR não. " + start.VrReason, true),
                { VrOn: true } => new("start", title, "O ModBridge e o VR ligaram.", false),
                _ => new("start", title, "O ModBridge ligou.", false),
            });
        }

        if (d.MissingNvidia.Count > 0)
        {
            notes.Add(new("nvidia", $"{DisplayName}: DLSS",
                $"Falta {string.Join(" e ", d.MissingNvidia)}, da NVIDIA. Sem isso, a Reprojeção e a baixa latência funcionam; o DLSS, não.", false));
        }

        if (d.MissingIntel.Count > 0 && MonitorPlay.Frames == "xess")
        {
            notes.Add(new("intel", $"{DisplayName}: XeSS",
                $"Falta {string.Join(" e ", d.MissingIntel)}, da Intel. Até lá, a Reprojeção faz os quadros.", false));
        }

        notes.AddRange(others);
        return notes;
    }

    // ------------------------------------------------------------------ instalar / remover

    /// <inheritdoc />
    /// <remarks>Também atualiza e conserta. <paramref name="modFile"/> é a pasta com as DLLs.</remarks>
    public Task<InstallResult> InstallAsync(GameInstallTarget target, string modFile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Task.Run(() => Guarded(target, "instalar", game => Install(game, modFile, ct)), ct);
    }

    /// <inheritdoc />
    /// <remarks>Tira só o que é nosso e não mudou. As escolhas e os saves ficam.</remarks>
    public Task<InstallResult> UninstallAsync(GameInstallTarget target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Task.Run(() => Guarded(target, "remover", game =>
        {
            var kept = Package.Uninstall(Path.Combine(game, Bin), Payload(), () =>
            {
                if (BuildIn(game) is { } build)
                {
                    BuiltFiles.Remove(build);
                }

                GameHome.Forget(Path.Combine(game, Bin));
            });
            var stayed = kept.Count > 0 ? $"{string.Join(" e ", kept)} ficou na pasta, porque mudou depois da instalação. " : string.Empty;
            return stayed.Length > 0 && KeptText is { } warning
                ? Fail(stayed + warning)
                : new InstallResult(true, $"ModBridge removido. {stayed}{RemovedText}"
                    + (Directory.Exists(SavesDirectory) ? $" Os saves de jogar com o mod continuam em {SavesDirectory}." : string.Empty), null);
        }), ct);
    }

    private InstallResult Guarded(GameInstallTarget target, string what, Func<string, InstallResult> action)
    {
        if (FindGame(target.ModsDirectory).Game is not { } game)
        {
            return Fail($"O {Executable} não está mais em {target.ModsDirectory}.");
        }

        if (GameStartedAt(game) is not null)
        {
            return Fail($"{DisplayName} está aberto. Feche o jogo e tente de novo.");
        }

        lock (_writing)
        {
            return DllPackage.Guarded(Path.Combine(game, Bin), what, () => action(game));
        }
    }

    private InstallResult Install(string game, string payload, CancellationToken ct)
    {
        var d = Inspect(game);
        if (!d.GameSupported)
        {
            return Fail(ToStatus(d).Message);
        }

        var bin = Path.Combine(game, Bin);
        if (Package.Install(bin, payload, d.GameFileVersion, ct, PackageVersion) is { } why)
        {
            return Fail(why);
        }

        TellHome(bin);
        var built = BuildIn(game) is { } build ? BuiltFiles.Install(build, payload, d.GameFileVersion, _options.FileBuilder) : null;

        var verb = d.Files switch
        {
            ModFilesState.None => "instalado",
            ModFilesState.Incomplete => "consertado",
            _ => "atualizado",
        };
        return new InstallResult(true, $"ModBridge {verb}. {Notice}" + (built is null ? string.Empty : " " + built), Path.Combine(bin, Mod));
    }

    // ------------------------------------------------------------------ imagem

    /// <summary>DLSS, quadros gerados, baixa latência e janela.</summary>
    public MonitorPlay MonitorPlay => VrConfig.GetMonitor(ConfigFile);

    /// <summary>Muda a imagem; nulo = não muda. Vale na hora, mesmo com o jogo aberto.</summary>
    public Task<InstallResult> SetMonitorPlayAsync(string? frames = null, string? dlss = null, bool? ownDlss = null, string? latency = null, bool? fill = null, double? sharpness = null, CancellationToken ct = default) =>
        WriteAsync(() => VrConfig.SetMonitor(ConfigFile, frames, dlss, ownDlss, latency, fill, sharpness), ct);

    private Task<InstallResult> WriteAsync(Action write, CancellationToken ct, string done = "Escolha guardada.") => Task.Run(() =>
    {
        lock (_writing)
        {
            try
            {
                write();
                return new InstallResult(true, done, ConfigFile);
            }
            catch (DecoderFallbackException)
            {
                return Fail($"{ConfigFile} não está em UTF-8. Salve-o de novo em UTF-8 ou apague-o.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Fail($"Não foi possível gravar {ConfigFile}: {ex.Message}");
            }
        }
    }, ct);

    // ------------------------------------------------------------------ VR

    /// <summary>Joga em VR? Sem escolha, no monitor.</summary>
    public bool VrEnabled => HasVr && VrConfig.Get(ConfigFile) == true;

    /// <summary>Como se joga em VR.</summary>
    public VrPlay VrPlay => VrConfig.GetPlay(ConfigFile, ShowsBodyItems, PalmByLook);

    /// <summary>Como o VR começa.</summary>
    public VrStart VrStart => VrConfig.GetStart(ConfigFile);

    /// <summary>Muda como o VR começa; nulo = não muda. Vale na próxima abertura.</summary>
    public Task<InstallResult> SetVrStartAsync(bool? continueLast = null, bool? menuOnMonitor = null, CancellationToken ct = default)
    {
        NeedsVr();
        return WriteAsync(() =>
        {
            var start = VrStart;
            VrConfig.SetStart(ConfigFile, start with { ContinueLast = continueLast ?? start.ContinueLast, MenuOnMonitor = menuOnMonitor ?? start.MenuOnMonitor });
        }, ct);
    }

    /// <summary>Escolhe VR ou monitor. Vale na próxima abertura do jogo, sem reinstalar.</summary>
    public async Task<InstallResult> SetVrAsync(bool enabled, CancellationToken ct = default)
    {
        NeedsVr();
        var result = await WriteAsync(() => VrConfig.Set(ConfigFile, enabled), ct, $"Modo {(enabled ? "VR" : "monitor")} escolhido.").ConfigureAwait(false);
        return result.Success && IsRunning() ? result with { Message = result.Message + " Vale quando você fechar e abrir o jogo." } : result;
    }

    /// <summary>Muda como se joga em VR; nulo = não muda. Vale na hora, mesmo com o jogo aberto.</summary>
    public Task<InstallResult> SetVrPlayAsync(bool? performance = null, bool? walkByHand = null, string? hud = null, string? frames = null, string? dlss = null, bool? ownDlss = null, string? latency = null, bool? followBody = null, double? sharpness = null, bool? manualReload = null, bool? bodyItems = null, bool? palmByLook = null, bool? keepWeapon = null, CancellationToken ct = default)
    {
        NeedsVr();
        return WriteAsync(() => VrConfig.SetPlay(ConfigFile, performance, walkByHand, hud, frames, dlss, ownDlss, latency, followBody, sharpness, manualReload, bodyItems, palmByLook, keepWeapon), ct);
    }

    /// <summary>Com o jogo aberto, liga o VR de novo depois de alguém sair dele.</summary>
    public Task<InstallResult> EnterVrAsync(CancellationToken ct = default)
    {
        NeedsVr();
        return !IsRunning() ? Task.FromResult(Fail($"{DisplayName} não está aberto.")) : WriteAsync(() =>
        {
            VrConfig.Set(ConfigFile, true);
            var start = VrConfig.GetStart(ConfigFile);
            VrConfig.SetStart(ConfigFile, start with { Enter = start.Enter + 1 });
        }, ct, "Ligando o VR no jogo aberto. Ponha o headset.");
    }

    private void NeedsVr()
    {
        if (!HasVr)
        {
            throw new InvalidOperationException($"{DisplayName} não tem VR.");
        }
    }

    private bool IsRunning() => FindGame(null).Game is { } game && GameStartedAt(game) is not null;

    /// <summary>O que só este jogo tem a escolher, além da imagem.</summary>
    public virtual IReadOnlyList<GameChoice> Choices => [];

    /// <summary>O valor de cada escolha de <see cref="Choices"/>.</summary>
    public IReadOnlyDictionary<string, string> Chosen => Choices.ToDictionary(c => c.Key, c => VrConfig.GetGameChoice(ConfigFile, c));

    /// <summary>Guarda uma escolha de <see cref="Choices"/>.</summary>
    public async Task<InstallResult> SetChoiceAsync(string key, string value, CancellationToken ct = default)
    {
        var choice = Choices.FirstOrDefault(c => c.Key == key) ?? throw new ArgumentException($"Escolha desconhecida: {key}", nameof(key));
        return await WriteAsync(() => VrConfig.SetGameChoice(ConfigFile, choice, value), ct).ConfigureAwait(false);
    }

    /// <summary>Procura os arquivos do DLSS nos jogos da Steam, ou em <paramref name="directory"/>, e copia para a nossa pasta de dados.</summary>
    public Task<InstallResult> FindNvidiaAsync(string? directory = null, CancellationToken ct = default) => Task.Run(() =>
    {
        IReadOnlyList<string> roots = directory is { Length: > 0 } ? [directory]
            : Steam() is { } steam ? [.. SteamLibraries.List(steam).Select(l => Path.Combine(l, "steamapps", "common"))] : [];
        lock (_writing)
        {
            try
            {
                var missing = Useful(NvidiaFiles.Bring(DataDirectory, roots, _options.FileVersionReader, ct));
                return missing.Count == 0
                    ? new InstallResult(true, "Arquivos do DLSS prontos. Se o jogo estiver aberto, abra-o de novo.", DataDirectory)
                    : Fail($"Não achei {string.Join(" e ", missing)} {(directory is null ? "nos seus jogos da Steam" : "nessa pasta")}. "
                           + "Eles vêm com jogos que têm DLSS; escolha a pasta de um deles.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Fail("Não foi possível copiar os arquivos do DLSS: " + ex.Message);
            }
        }
    }, ct);

    // ------------------------------------------------------------------ pasta e abrir

    /// <summary>Pasta do jogo a partir do que o usuário escolheu (o jogo, a do executável ou uma biblioteca), ou nulo.</summary>
    public string? ResolveGameDirectory(string directory) => FindIn(directory);

    private void TellHome(string bin) => GameHome.Tell(bin, Home, _options.HomeDirectory is null ? GameHome.Usual : null, GameId, Path.Combine("saves", GameId));

    /// <summary>Abre pela Steam; fora de uma biblioteca dela, pelo executável.</summary>
    public InstallResult Launch()
    {
        if (FindGame(null).Game is not { } game)
        {
            return Fail($"{DisplayName} não encontrado.");
        }

        if (GameStartedAt(game) is not null)
        {
            return Fail($"{DisplayName} já está aberto.");
        }

        var exe = Path.Combine(game, Bin, Executable);
        if (DllManifest.Load(Path.GetDirectoryName(exe)!) is not null)
        {
            try
            {
                lock (_writing)
                {
                    TellHome(Path.GetDirectoryName(exe)!);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Fail($"Não foi possível preparar os seus saves: {ex.Message}");
            }
        }

        var steam = game.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase);
        try
        {
            (_options.ProcessStarter ?? (psi => Process.Start(psi)?.Dispose()))(HowToStart(game, exe, steam));
            return new InstallResult(true, $"Abrindo {DisplayName}…", exe);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return Fail($"Não foi possível abrir o jogo: {ex.Message}" + (steam ? " A Steam está instalada?" : string.Empty));
        }
    }

    /// <summary>Em VR, com os argumentos do conector. Continua pela Steam, que sincroniza os saves.</summary>
    private ProcessStartInfo HowToStart(string game, string exe, bool steam)
    {
        var arguments = VrLaunch is { } launch && VrEnabled && !(launch.Unless is { } unless && HasFile(game, unless)) ? launch.VrArguments : null;
        if (!steam)
        {
            return new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = WorkingDirectory(game), Arguments = arguments ?? string.Empty };
        }

        var program = arguments is not null && Steam() is { } dir ? Path.Combine(dir, "steam.exe") : null;
        return File.Exists(program)
            ? new ProcessStartInfo(program!) { UseShellExecute = true, Arguments = $"-applaunch {AppId} {arguments}" }
            : new ProcessStartInfo("steam://rungameid/" + AppId) { UseShellExecute = true };
    }

    /// <summary>Há na pasta do jogo um arquivo assim? Cada parte do caminho pode ter <c>*</c>.</summary>
    private static bool HasFile(string game, string pattern)
    {
        try
        {
            var parts = pattern.Split(Path.DirectorySeparatorChar);
            IEnumerable<string> folders = [game];
            foreach (var part in parts[..^1])
            {
                folders = folders.SelectMany(f => Directory.EnumerateDirectories(f, part));
            }

            return folders.SelectMany(f => Directory.EnumerateFiles(f, parts[^1])).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static InstallResult Fail(string message) => new(false, message, null);

    private string? Steam() => _options.SteamDirectoryLocator is { } locate ? locate() : SteamLibraries.FindSteam();

    private (string? Game, bool Chosen) FindGame(string? directory) =>
        !string.IsNullOrWhiteSpace(directory) ? (FindIn(directory), false)
        : ChosenDirectory is { Length: > 0 } chosen && FindIn(chosen) is { } picked ? (picked, true)
        : (SteamGame.Find(Steam(), AppId, SteamInstallDir, IsGame), false);

    private string? FindIn(string directory) =>
        GameFiles.Normalize(directory) is not { } dir
            ? null
            : ((string[])
            [
                dir,
                .. Bin.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)
                    .Select((_, i) => Path.GetFullPath(Path.Combine([dir, .. Enumerable.Repeat("..", i + 1)]))), // a do executável, ou uma no caminho
                Path.Combine(dir, "steamapps", "common", SteamInstallDir),
                Path.Combine(dir, "common", SteamInstallDir),
            ]).FirstOrDefault(IsGame);

    private bool IsGame(string directory) => File.Exists(Path.Combine(directory, Bin, Executable));

    private string? Payload()
    {
        var payload = _options.BundledPayloadLocator is { } locate ? locate() : GameInstallers.FindBundledMod(GameId);
        return payload is not null && Plan(payload).Count > 0 ? payload : null;
    }

    private DateTime? GameStartedAt(string game) =>
        _options.GameStartedAt is { } custom ? custom(game) : SteamGame.StartedAt(Executable, game);
}
