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
/// <param name="Conflicts">Outros mods de imagem na pasta.</param>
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
    CyberpunkStart? LastStart,
    IReadOnlyList<string> MissingNvidia,
    IReadOnlyList<string> Conflicts,
    string? BundledPayload);

/// <summary>Dependências trocáveis do <see cref="DllGameInstaller"/> (testes com pastas falsas).</summary>
public sealed class DllGameInstallerOptions
{
    /// <summary>Pasta da Steam (nulo = <see cref="VRChatInstaller.FindSteamDirectory"/>).</summary>
    public Func<string?>? SteamDirectoryLocator { get; init; }

    /// <summary>Versão de um arquivo.</summary>
    public Func<string, string?>? FileVersionReader { get; init; }

    /// <summary>Pasta com as DLLs do pacote (nulo = <see cref="GameInstallers.FindBundledMod(string)"/>).</summary>
    public Func<string?>? BundledPayloadLocator { get; init; }

    /// <summary>A pasta de dados do ModBridge (nulo = a que está em uso).</summary>
    public string? HomeDirectory { get; init; }

    /// <summary>Quando o jogo desta pasta foi aberto (nulo = fechado).</summary>
    public Func<string, DateTime?>? GameStartedAt { get; init; }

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

    /// <summary>Mods de imagem que entram no jogo do mesmo jeito que os quadros gerados.</summary>
    private static readonly string[] s_image = ["dxgi.dll", "d3d11.dll", "d3d9.dll", "ReShade.ini"];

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
    protected virtual string NoticeTitle => $"{DisplayName}: saves";

    /// <summary>A situação de quem está instalado, numa frase.</summary>
    protected virtual string InstalledText => "Instalado.";

    /// <summary>O que dizer depois de remover.</summary>
    protected virtual string RemovedText => "O jogo volta a usar o seu save normal.";

    /// <summary>O que fazer se algo nosso mudou e ficou na pasta.</summary>
    protected virtual string KeptText => "Confira a pasta do jogo.";

    /// <summary>O mod tem VR: a pessoa escolhe entre ele e o monitor.</summary>
    public virtual bool HasVr => false;

    /// <summary>O VR ainda está em desenvolvimento, e a tela diz isso.</summary>
    public virtual bool VrInProgress => false;

    /// <summary>Os textos e o desenho da tela Jogar.</summary>
    public abstract GameScreen Screen { get; }

    /// <summary>Versão do que será instalado.</summary>
    protected virtual string PackageVersion => DllPackage.OwnVersion;

    /// <summary>De onde o jogo espera ser aberto, fora da Steam.</summary>
    protected virtual string WorkingDirectory(string game) => Path.Combine(game, Bin);

    /// <summary>Versão do executável.</summary>
    protected virtual string? ReadVersion(string exe) => (_options.FileVersionReader ?? SkyrimInstaller.ReadFileVersion)(exe);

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

    /// <summary>As escolhas de imagem.</summary>
    public string ConfigFile => Path.Combine(DataDirectory, "vr.toml");

    /// <summary>Log da DLL.</summary>
    public string GameLogFile => Path.Combine(DataDirectory, LogName);

    private DllPackage Package => new(Proxy, Mod, Bin, _options.FileMover, Programs);

    private string[] ProxyLogFiles(string game) =>
        [Path.Combine(game, Bin, DllPackage.LogName), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModBridge", "modbridge.log")];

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
        var last = state == ModFilesState.None ? null : CyberpunkLogs.LastStart(ProxyLogFiles(game), string.Empty, Executable, Mod);
        if (last is not null && manifest is not null && last.At.ToUniversalTime() < manifest.InstalledAt)
        {
            last = null; // de antes desta instalação
        }

        return new DllGameDetection(
            game,
            chosen,
            version,
            KnownAs(version) is not null,
            state,
            foreign,
            state == ModFilesState.None ? null : manifest?.Version,
            GameStartedAt(game) is not null,
            last,
            NvidiaFiles.Missing(bin, DataDirectory),
            [.. s_image.Where(f => File.Exists(Path.Combine(bin, f)))],
            payload);
    }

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
        var target = new GameInstallTarget(TargetId, $"{DisplayName} {d.GameFileVersion}".TrimEnd(), bin, null)
        {
            InstalledModFile = installed ? Path.Combine(bin, Mod) : null,
            InstalledModVersion = installed ? d.InstalledVersion ?? "instalado" : null,
            GameVersion = d.GameFileVersion,
        };
        var (state, message) = d switch
        {
            { GameSupported: false } => (InstallState.UnsupportedVersion,
                $"O ModBridge conhece a versão {KnownVersion}, e este jogo é a {d.GameFileVersion ?? "sem versão"}. "
                + (installed ? "O mod não liga, e o jogo abre normalmente." : "Nada é instalado.")),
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
            Notes = installed ? Notes(d) : [],
        };
    }

    private List<GameNote> Notes(DllGameDetection d)
    {
        var notes = new List<GameNote> { new(AsksBeforeInstall ? "offline" : "saves", NoticeTitle, Notice, false) };
        if (d.LastStart is { } start)
        {
            var title = $"{DisplayName}: última abertura";
            notes.Add(start switch
            {
                { On: false } => new("start", title, "O ModBridge não ligou. " + (start.Reason ?? "O log não diz o motivo."), true),
                { Reason: { } reason } => new("start", title, "O ModBridge ligou, mas algo falhou. " + reason, true),
                _ => new("start", title, "O ModBridge ligou.", false),
            });
        }

        if (d.MissingNvidia.Count > 0)
        {
            notes.Add(new("nvidia", $"{DisplayName}: DLSS",
                $"Falta {string.Join(" e ", d.MissingNvidia)}, da NVIDIA. Sem isso, a Reprojeção e a baixa latência funcionam; o DLSS, não.", false));
        }

        if (d.Conflicts.Count > 0)
        {
            notes.Add(new("image", $"{DisplayName}: outro mod de imagem",
                $"{string.Join(" e ", d.Conflicts)} na pasta do jogo. Se a imagem falhar, teste sem ele.", true));
        }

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
            var kept = Package.Uninstall(Path.Combine(game, Bin), Payload(), () => GameHome.Forget(Path.Combine(game, Bin)));
            return kept.Count > 0
                ? Fail($"{string.Join(" e ", kept)} mudou depois da instalação e ficou na pasta. {KeptText}")
                : new InstallResult(true, $"ModBridge removido. {RemovedText} "
                    + $"Os saves de jogar com o mod continuam em {SavesDirectory}.", null);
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

        var verb = d.Files switch
        {
            ModFilesState.None => "instalado",
            ModFilesState.Incomplete => "consertado",
            _ => "atualizado",
        };
        return new InstallResult(true, $"ModBridge {verb}. {Notice}", Path.Combine(bin, Mod));
    }

    // ------------------------------------------------------------------ imagem

    /// <summary>DLSS, quadros gerados, baixa latência e janela.</summary>
    public MonitorPlay MonitorPlay => CyberpunkVrConfig.GetMonitor(ConfigFile);

    /// <summary>Muda a imagem; nulo = não muda. Vale na hora, mesmo com o jogo aberto.</summary>
    public Task<InstallResult> SetMonitorPlayAsync(string? frames = null, string? dlss = null, bool? ownDlss = null, string? latency = null, bool? fill = null, double? sharpness = null, CancellationToken ct = default) =>
        WriteAsync(() => CyberpunkVrConfig.SetMonitor(ConfigFile, frames, dlss, ownDlss, latency, fill, sharpness), ct);

    private Task<InstallResult> WriteAsync(Action write, CancellationToken ct, string done = "Escolha guardada.") => Task.Run(() =>
    {
        lock (_writing)
        {
            try
            {
                write();
                return new InstallResult(true, done, ConfigFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                return Fail($"Não foi possível gravar {ConfigFile}: {ex.Message}");
            }
        }
    }, ct);

    // ------------------------------------------------------------------ VR

    /// <summary>Joga em VR? Sem escolha, no monitor.</summary>
    public bool VrEnabled => HasVr && CyberpunkVrConfig.Get(ConfigFile) == true;

    /// <summary>Como se joga em VR.</summary>
    public CyberpunkVrPlay VrPlay => CyberpunkVrConfig.GetPlay(ConfigFile, bodyItems: true);

    /// <summary>Escolhe VR ou monitor. Vale na próxima abertura do jogo, sem reinstalar.</summary>
    public async Task<InstallResult> SetVrAsync(bool enabled, CancellationToken ct = default)
    {
        NeedsVr();
        var result = await WriteAsync(() => CyberpunkVrConfig.Set(ConfigFile, enabled), ct, $"Modo {(enabled ? "VR" : "monitor")} escolhido.").ConfigureAwait(false);
        return result.Success && IsRunning() ? result with { Message = result.Message + " Vale quando você fechar e abrir o jogo." } : result;
    }

    /// <summary>Muda como se joga em VR; nulo = não muda. Vale na hora, mesmo com o jogo aberto.</summary>
    public Task<InstallResult> SetVrPlayAsync(bool? performance = null, bool? walkByHand = null, string? hud = null, string? frames = null, string? dlss = null, bool? ownDlss = null, string? latency = null, bool? followBody = null, double? sharpness = null, bool? manualReload = null, bool? bodyItems = null, bool? palmByLook = null, bool? keepWeapon = null, CancellationToken ct = default)
    {
        NeedsVr();
        return WriteAsync(() => CyberpunkVrConfig.SetPlay(ConfigFile, performance, walkByHand, hud, frames, dlss, ownDlss, latency, followBody, sharpness, manualReload, bodyItems, palmByLook, keepWeapon), ct);
    }

    /// <summary>Com o jogo aberto, liga o VR de novo depois de alguém sair dele.</summary>
    public Task<InstallResult> EnterVrAsync(CancellationToken ct = default)
    {
        NeedsVr();
        return !IsRunning() ? Task.FromResult(Fail($"{DisplayName} não está aberto.")) : WriteAsync(() =>
        {
            CyberpunkVrConfig.Set(ConfigFile, true);
            var start = CyberpunkVrConfig.GetStart(ConfigFile);
            CyberpunkVrConfig.SetStart(ConfigFile, start with { Enter = start.Enter + 1 });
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
    public IReadOnlyDictionary<string, string> Chosen => Choices.ToDictionary(c => c.Key, c => CyberpunkVrConfig.GetGameChoice(ConfigFile, c));

    /// <summary>Guarda uma escolha de <see cref="Choices"/>.</summary>
    public async Task<InstallResult> SetChoiceAsync(string key, string value, CancellationToken ct = default)
    {
        var choice = Choices.FirstOrDefault(c => c.Key == key) ?? throw new ArgumentException($"Escolha desconhecida: {key}", nameof(key));
        return await WriteAsync(() => CyberpunkVrConfig.SetGameChoice(ConfigFile, choice, value), ct).ConfigureAwait(false);
    }

    /// <summary>Procura os arquivos do DLSS nos jogos da Steam, ou em <paramref name="directory"/>, e copia para a nossa pasta de dados.</summary>
    public Task<InstallResult> FindNvidiaAsync(string? directory = null, CancellationToken ct = default) => Task.Run(() =>
    {
        IReadOnlyList<string> roots = directory is { Length: > 0 } ? [directory]
            : Steam() is { } steam ? [.. VRChatInstaller.ListSteamLibraries(steam).Select(l => Path.Combine(l, "steamapps", "common"))] : [];
        lock (_writing)
        {
            try
            {
                var missing = NvidiaFiles.Bring(DataDirectory, roots, _options.FileVersionReader, ct);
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

    private void TellHome(string bin) => GameHome.Tell(bin, Home, GameId, Path.Combine("saves", GameId));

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
            (_options.ProcessStarter ?? (psi => Process.Start(psi)?.Dispose()))(steam
                ? new ProcessStartInfo("steam://rungameid/" + AppId) { UseShellExecute = true }
                : new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = WorkingDirectory(game) });
            return new InstallResult(true, $"Abrindo {DisplayName}…", exe);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return Fail($"Não foi possível abrir o jogo: {ex.Message}" + (steam ? " A Steam está instalada?" : string.Empty));
        }
    }

    private static InstallResult Fail(string message) => new(false, message, null);

    private string? Steam() => _options.SteamDirectoryLocator is { } locate ? locate() : VRChatInstaller.FindSteamDirectory();

    private (string? Game, bool Chosen) FindGame(string? directory) =>
        !string.IsNullOrWhiteSpace(directory) ? (FindIn(directory), false)
        : ChosenDirectory is { Length: > 0 } chosen && FindIn(chosen) is { } picked ? (picked, true)
        : (SteamGame.Find(Steam(), AppId, SteamInstallDir, IsGame), false);

    private string? FindIn(string directory) =>
        SkyrimInstaller.NormalizePath(directory) is not { } dir
            ? null
            : new[]
            {
                dir,
                Path.GetFullPath(Path.Combine(dir, "..")), // a do executável
                Path.Combine(dir, "steamapps", "common", SteamInstallDir),
                Path.Combine(dir, "common", SteamInstallDir),
            }.FirstOrDefault(IsGame);

    private bool IsGame(string directory) => File.Exists(Path.Combine(directory, Bin, Executable));

    private string? Payload()
    {
        var payload = _options.BundledPayloadLocator is { } locate ? locate() : GameInstallers.FindBundledMod(GameId);
        return payload is not null && Plan(payload).Count > 0 ? payload : null;
    }

    private DateTime? GameStartedAt(string game) =>
        _options.GameStartedAt is { } custom ? custom(game) : SteamGame.StartedAt(Executable, game);
}
