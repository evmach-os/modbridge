using System.Diagnostics;
using System.Text;

namespace ModBridge.Installers;

/// <summary>Tudo o que o instalador do Dark Souls III achou (o <see cref="GameInstallStatus"/> é um resumo disto).</summary>
/// <param name="GameDirectory">Pasta do jogo (a que tem <c>Game</c> dentro), ou nulo.</param>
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
public sealed record DarkSouls3Detection(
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

/// <summary>Dependências trocáveis do <see cref="DarkSouls3Installer"/> (testes com pastas falsas).</summary>
public sealed class DarkSouls3InstallerOptions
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
/// Dark Souls III: acha o jogo na Steam ou na pasta escolhida e põe em <c>Game</c> a proxy (<see cref="ProxyDll"/>) e a DLL do ModBridge
/// (<see cref="PayloadDll"/>). Com o mod instalado o jogo fica sem internet: no online, qualquer arquivo a mais pode custar a conta.
/// </summary>
public sealed class DarkSouls3Installer : IGameModInstaller, IGameSaves
{
    /// <summary>Id do jogo.</summary>
    public const string Id = "darksouls3";

    /// <summary>App id na Steam.</summary>
    public const string SteamAppId = "374320";

    /// <summary>Executável, em <c>Game</c>.</summary>
    public const string GameExecutable = "DarkSoulsIII.exe";

    /// <summary>DLL que o jogo carrega sozinho (<c>bridge/crates/mb-proxy</c>).</summary>
    public const string ProxyDll = "dinput8.dll";

    /// <summary>DLL do ModBridge (<c>bridge/adapters/darksouls3/dll</c>).</summary>
    public const string PayloadDll = "modbridge_darksouls3.dll";

    /// <summary>Versão conhecida. Tem de acompanhar o <c>KNOWN_VERSIONS</c> da DLL.</summary>
    public const string SupportedGameVersion = "1.15.2";

    /// <summary>Id do único alvo (a pasta do jogo).</summary>
    public const string TargetId = "game";

    /// <summary>O que a pessoa precisa saber antes de instalar.</summary>
    public const string OfflineNotice =
        "Com o mod instalado, o Dark Souls III joga só offline: o ModBridge fecha a internet para ele, porque mods no online podem banir a conta. "
        + "Para voltar ao online, remova o mod. "
        + "Os saves de jogar com o mod ficam numa pasta do ModBridge. Na primeira vez ela recebe uma cópia dos seus, e os seus não são mais tocados.";

    private const string SteamInstallDir = "DARK SOULS III";
    private const string Bin = "Game";

    /// <summary>Mods de imagem que entram no jogo do mesmo jeito que os quadros gerados.</summary>
    private static readonly string[] s_image = ["dxgi.dll", "d3d11.dll", "ReShade.ini"];

    private readonly DarkSouls3InstallerOptions _options;
    private readonly Lock _writing = new();

    /// <summary>Instalador padrão.</summary>
    public DarkSouls3Installer()
        : this(null)
    {
    }

    /// <summary>Instalador com dependências próprias (testes).</summary>
    public DarkSouls3Installer(DarkSouls3InstallerOptions? options) => _options = options ?? new DarkSouls3InstallerOptions();

    /// <inheritdoc />
    public string GameId => Id;

    /// <inheritdoc />
    public string DisplayName => "Dark Souls III";

    /// <summary>Pasta escolhida à mão no Studio (nulo = procurar na Steam).</summary>
    public string? ChosenDirectory { get; set; }

    /// <summary>A pasta de dados que a pessoa escolheu. O jogo a conhece pelo <see cref="GameHome"/>.</summary>
    private string Home => _options.HomeDirectory ?? GameHome.Current;

    /// <summary>Configuração, logs e arquivos da NVIDIA.</summary>
    public string DataDirectory => Path.Combine(Home, Id);

    /// <summary>Os saves de jogar com o mod: <c>saves\darksouls3</c> na pasta de dados. Quem a cria e a enche é a DLL, na primeira abertura. O save
    /// normal do jogo (<c>%APPDATA%\DarkSoulsIII</c>) nunca é tocado.</summary>
    public string SavesDirectory => Path.Combine(Home, "saves", Id);

    /// <inheritdoc />
    public GameSaves? FindSaves() => Directory.Exists(SavesDirectory) ? new GameSaves(SavesDirectory, "*.sl2") : null;

    /// <summary>As escolhas de imagem.</summary>
    public string ConfigFile => Path.Combine(DataDirectory, "vr.toml");

    /// <summary>Log da DLL.</summary>
    public string GameLogFile => Path.Combine(DataDirectory, "modbridge-darksouls3.log");

    private DllPackage Package => new(ProxyDll, PayloadDll, Bin, _options.FileMover);

    private string[] ProxyLogFiles(string game) =>
        [Path.Combine(game, Bin, "modbridge.log"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModBridge", "modbridge.log")];

    /// <summary>O <c>modbridge.log</c> escrito por último (diagnóstico), ou nulo.</summary>
    public string? LastProxyLog() =>
        FindGame(null).Game is { } game ? ProxyLogFiles(game).Where(File.Exists).MaxBy(File.GetLastWriteTimeUtc) : null;

    /// <summary>As DLLs do pacote (<c>&lt;pasta&gt;\Game\*.dll</c>). Vazio se faltar uma das duas nossas.</summary>
    internal static IReadOnlyList<(string Source, string Name)> Plan(string payload) => new DllPackage(ProxyDll, PayloadDll, Bin, null).Plan(payload);

    // ------------------------------------------------------------------ detecção

    /// <inheritdoc />
    public GameInstallStatus Detect(string? gameDirectory = null) => ToStatus(Inspect(gameDirectory));

    /// <summary>Detecção completa. Só leitura.</summary>
    public DarkSouls3Detection Inspect(string? gameDirectory = null)
    {
        var (game, chosen) = FindGame(gameDirectory);
        var payload = Payload();
        if (game is null)
        {
            return new DarkSouls3Detection(null, false, null, false, ModFilesState.None, [], null, false, null, [], [], payload);
        }

        var bin = Path.Combine(game, Bin);
        var version = ReadVersion(Path.Combine(bin, GameExecutable));
        var manifest = DllManifest.Load(bin);
        var (state, foreign) = Package.Examine(bin, manifest, payload);
        var last = state == ModFilesState.None ? null : CyberpunkLogs.LastStart(ProxyLogFiles(game), string.Empty, GameExecutable, PayloadDll);
        if (last is not null && manifest is not null && last.At.ToUniversalTime() < manifest.InstalledAt)
        {
            last = null; // de antes desta instalação
        }

        return new DarkSouls3Detection(
            game,
            chosen,
            version,
            version is not null && VersionText.Compare(version, SupportedGameVersion) == 0,
            state,
            foreign,
            state == ModFilesState.None ? null : manifest?.Version,
            GameStartedAt(game) is not null,
            last,
            NvidiaFiles.Missing(bin, DataDirectory),
            [.. s_image.Where(f => File.Exists(Path.Combine(bin, f)))],
            payload);
    }

    private static GameInstallStatus ToStatus(DarkSouls3Detection d)
    {
        var bundled = d.BundledPayload is null ? null : DllPackage.OwnVersion;
        if (d.GameDirectory is not { } game)
        {
            return new GameInstallStatus(InstallState.NotDetected,
                "Dark Souls III não encontrado nas bibliotecas da Steam. Se ele estiver em outro lugar, escolha a pasta.", [], null) { BundledVersion = bundled };
        }

        var installed = d.Files != ModFilesState.None;
        var bin = Path.Combine(game, Bin);
        var target = new GameInstallTarget(TargetId, $"Dark Souls III {d.GameFileVersion}".TrimEnd(), bin, null)
        {
            InstalledModFile = installed ? Path.Combine(bin, PayloadDll) : null,
            InstalledModVersion = installed ? d.InstalledVersion ?? "instalado" : null,
            GameVersion = d.GameFileVersion,
        };
        var (state, message) = d switch
        {
            { GameSupported: false } => (InstallState.UnsupportedVersion,
                $"O ModBridge conhece a versão {SupportedGameVersion}, e este jogo é a {d.GameFileVersion ?? "sem versão"}. "
                + (installed ? "O mod não liga, e o jogo abre normalmente." : "Nada é instalado.")),
            { Foreign.Count: > 0 } => (installed ? InstallState.Outdated : InstallState.GameFound,
                $"Já existe {string.Join(" e ", d.Foreign)} em {bin}, e não é o do ModBridge (o Mod Engine usa esse nome). Não mexemos no que não é nosso: "
                + "remova o outro mod e tente de novo."),
            { Files: ModFilesState.None } => (InstallState.GameFound, "Jogo encontrado. O ModBridge não está instalado. " + OfflineNotice),
            { Files: ModFilesState.Incomplete } => (InstallState.Outdated,
                "A instalação está incompleta: parou no meio, ou o antivírus tirou um arquivo. Repare para corrigir."),
            { Files: ModFilesState.Outdated } => (InstallState.Outdated, "Há uma versão diferente do mod neste ModBridge. Atualize."),
            _ => (InstallState.Installed, "Instalado. O jogo fica só offline."),
        };
        return new GameInstallStatus(state, message, installed || (d.GameSupported && d.Foreign.Count == 0) ? [target] : [], null)
        {
            InstalledVersion = installed ? d.InstalledVersion : null,
            InstalledPath = target.InstalledModFile,
            BundledVersion = bundled,
            Notes = installed ? Notes(d) : [],
        };
    }

    private static List<GameNote> Notes(DarkSouls3Detection d)
    {
        var notes = new List<GameNote> { new("offline", "Dark Souls III offline", OfflineNotice, false) };
        if (d.LastStart is { } start)
        {
            const string title = "Dark Souls III: última abertura";
            notes.Add(start switch
            {
                { On: false } => new("start", title, "O ModBridge não ligou. " + (start.Reason ?? "O log não diz o motivo."), true),
                { Reason: { } reason } => new("start", title, "O ModBridge ligou, mas algo falhou. " + reason, true),
                _ => new("start", title, "O ModBridge ligou.", false),
            });
        }

        if (d.MissingNvidia.Count > 0)
        {
            notes.Add(new("nvidia", "Dark Souls III: DLSS",
                $"Falta {string.Join(" e ", d.MissingNvidia)}, da NVIDIA. Sem isso, a Reprojeção e a baixa latência funcionam; o DLSS, não.", false));
        }

        if (d.Conflicts.Count > 0)
        {
            notes.Add(new("image", "Dark Souls III: outro mod de imagem",
                $"{string.Join(" e ", d.Conflicts)} na pasta do jogo. Se a imagem falhar, teste sem ele.", true));
        }

        return notes;
    }

    // ------------------------------------------------------------------ instalar / remover

    /// <inheritdoc />
    /// <remarks>Também atualiza e conserta. <paramref name="modFile"/> é a pasta com <c>Game\*.dll</c>.</remarks>
    public Task<InstallResult> InstallAsync(GameInstallTarget target, string modFile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Task.Run(() => Guarded(target, "instalar", game => Install(game, modFile, ct)), ct);
    }

    /// <inheritdoc />
    /// <remarks>Tira só o que é nosso e não mudou. As escolhas e os logs ficam.</remarks>
    public Task<InstallResult> UninstallAsync(GameInstallTarget target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Task.Run(() => Guarded(target, "remover", game =>
        {
            var kept = Package.Uninstall(Path.Combine(game, Bin), Payload(), () => GameHome.Forget(Path.Combine(game, Bin)));
            return kept.Count > 0
                ? Fail($"{string.Join(" e ", kept)} mudou depois da instalação e ficou na pasta. Antes de jogar online, confira a pasta do jogo.")
                : new InstallResult(true, "ModBridge removido do Dark Souls III. O jogo volta a acessar a internet e a usar o seu save normal. "
                    + $"Os saves de jogar com o mod continuam em {SavesDirectory}.", null);
        }), ct);
    }

    private InstallResult Guarded(GameInstallTarget target, string what, Func<string, InstallResult> action)
    {
        if (FindGame(target.ModsDirectory).Game is not { } game)
        {
            return Fail($"O {GameExecutable} não está mais em {target.ModsDirectory}.");
        }

        if (GameStartedAt(game) is not null)
        {
            return Fail("O Dark Souls III está aberto. Feche o jogo e tente de novo.");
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
        if (Package.Install(bin, payload, d.GameFileVersion, ct) is { } why)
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
        return new InstallResult(true, $"ModBridge {verb} no Dark Souls III. {OfflineNotice}", Path.Combine(bin, PayloadDll));
    }

    // ------------------------------------------------------------------ imagem

    /// <summary>DLSS, quadros gerados, baixa latência e janela.</summary>
    public MonitorPlay MonitorPlay => CyberpunkVrConfig.GetMonitor(ConfigFile);

    /// <summary>Muda a imagem; nulo = não muda. Vale na hora, mesmo com o jogo aberto.</summary>
    public Task<InstallResult> SetMonitorPlayAsync(string? frames = null, string? dlss = null, bool? ownDlss = null, string? latency = null, bool? fill = null, double? sharpness = null, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            lock (_writing)
            {
                try
                {
                    CyberpunkVrConfig.SetMonitor(ConfigFile, frames, dlss, ownDlss, latency, fill, sharpness);
                    return new InstallResult(true, "Escolha guardada.", ConfigFile);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
                {
                    return Fail($"Não foi possível gravar {ConfigFile}: {ex.Message}");
                }
            }
        }, ct);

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

    /// <summary>Pasta do jogo a partir do que o usuário escolheu (o jogo, a <c>Game</c> ou uma biblioteca), ou nulo.</summary>
    public string? ResolveGameDirectory(string directory) => FindIn(directory);

    private void TellHome(string bin) => GameHome.Tell(bin, Home, Id, Path.Combine("saves", Id));

    /// <summary>Abre pela Steam; fora de uma biblioteca dela, pelo executável.</summary>
    public InstallResult Launch()
    {
        if (FindGame(null).Game is not { } game)
        {
            return Fail("Dark Souls III não encontrado.");
        }

        if (GameStartedAt(game) is not null)
        {
            return Fail("O Dark Souls III já está aberto.");
        }

        var exe = Path.Combine(game, Bin, GameExecutable);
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
                ? new ProcessStartInfo("steam://rungameid/" + SteamAppId) { UseShellExecute = true }
                : new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! });
            return new InstallResult(true, "Abrindo o Dark Souls III…", exe);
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
        : (SteamGame.Find(Steam(), SteamAppId, SteamInstallDir, IsGame), false);

    private static string? FindIn(string directory) =>
        SkyrimInstaller.NormalizePath(directory) is not { } dir
            ? null
            : new[]
            {
                dir,
                Path.GetFullPath(Path.Combine(dir, "..")), // a Game
                Path.Combine(dir, "steamapps", "common", SteamInstallDir),
                Path.Combine(dir, "common", SteamInstallDir),
            }.FirstOrDefault(IsGame);

    private static bool IsGame(string directory) => File.Exists(Path.Combine(directory, Bin, GameExecutable));

    private string? ReadVersion(string exe) => (_options.FileVersionReader ?? SkyrimInstaller.ReadFileVersion)(exe);

    private string? Payload()
    {
        var payload = _options.BundledPayloadLocator is { } locate ? locate() : GameInstallers.FindBundledMod(Id);
        return payload is not null && Plan(payload).Count > 0 ? payload : null;
    }

    private DateTime? GameStartedAt(string game) =>
        _options.GameStartedAt is { } custom ? custom(game) : SteamGame.StartedAt(GameExecutable, game);
}
