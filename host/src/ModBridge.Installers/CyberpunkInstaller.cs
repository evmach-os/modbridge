using System.Diagnostics;
using System.Text;

namespace ModBridge.Installers;

/// <summary>Tudo o que o instalador do Cyberpunk achou (o <see cref="GameInstallStatus"/> é um resumo disto).</summary>
/// <param name="GameDirectory">Pasta do jogo, ou nulo.</param>
/// <param name="Chosen">A pasta foi escolhida à mão.</param>
/// <param name="GameFileVersion">Versão do executável (ex.: 3.0.88.65183).</param>
/// <param name="GameVersion">Nome dela (2.51), ou nulo se o ModBridge não a conhece.</param>
/// <param name="Store">Loja, quando não é a Steam (GOG, Epic, Microsoft Store), ou nulo.</param>
/// <param name="Files">Arquivos do ModBridge.</param>
/// <param name="Foreign">Arquivos com o nome dos nossos que não são nossos: ninguém mexe neles, e eles impedem a instalação.</param>
/// <param name="InstalledVersion">Versão do ModBridge instalada, se conhecida.</param>
/// <param name="GameUpdated">O jogo mudou de versão depois da instalação.</param>
/// <param name="VrEnabled">VR (verdadeiro), monitor (falso) ou nunca escolhido (nulo, vale como monitor).</param>
/// <param name="VrConfigFile">O <c>vr.toml</c>.</param>
/// <param name="OpenXr">Runtime OpenXR ativo, ou nulo.</param>
/// <param name="Conflicts">Outros mods que podem atrapalhar.</param>
/// <param name="Running">O jogo está aberto.</param>
/// <param name="LastStart">A última abertura com o que está instalado agora, ou nulo.</param>
/// <param name="NotLoaded">O jogo está aberto, mas o ModBridge não entrou nele.</param>
/// <param name="BundledPayload">Pasta com as DLLs do pacote, ou nulo.</param>
public sealed record CyberpunkDetection(
    string? GameDirectory,
    bool Chosen,
    string? GameFileVersion,
    string? GameVersion,
    string? Store,
    ModFilesState Files,
    IReadOnlyList<string> Foreign,
    string? InstalledVersion,
    bool GameUpdated,
    bool? VrEnabled,
    string VrConfigFile,
    OpenXrRuntimeInfo? OpenXr,
    IReadOnlyList<CyberpunkConflict> Conflicts,
    bool Running,
    CyberpunkStart? LastStart,
    bool NotLoaded,
    string? BundledPayload)
{
    /// <summary>Steam na versão que as DLLs conhecem?</summary>
    public bool GameSupported => GameDirectory is not null && Store is null && GameVersion is not null;

    /// <summary>Personagens do ModBridge que estão no jogo (<c>iris</c>, <c>kael</c>).</summary>
    public IReadOnlyList<string> People { get; init; } = [];
}

/// <summary>Dependências trocáveis do <see cref="CyberpunkInstaller"/> (testes com pastas falsas).</summary>
public sealed class CyberpunkInstallerOptions
{
    /// <summary>Pasta da Steam (nulo = <see cref="VRChatInstaller.FindSteamDirectory"/>).</summary>
    public Func<string?>? SteamDirectoryLocator { get; init; }

    /// <summary>Versão de um executável.</summary>
    public Func<string, string?>? FileVersionReader { get; init; }

    /// <summary>O que uma DLL diz ser (conflitos).</summary>
    public Func<string, string?>? FileDescriptionReader { get; init; }

    /// <summary>Pasta com as DLLs do pacote (nulo = <see cref="GameInstallers.FindBundledMod(string)"/>).</summary>
    public Func<string?>? BundledPayloadLocator { get; init; }

    /// <summary><c>%LOCALAPPDATA%</c> (logs e <c>vr.toml</c>).</summary>
    public string? LocalAppDataDirectory { get; init; }

    /// <summary>O <c>.json</c> do runtime OpenXR ativo.</summary>
    public Func<string?>? OpenXrManifestReader { get; init; }

    /// <summary>Quando o jogo desta pasta foi aberto: nulo = fechado; <see cref="DateTime.MinValue"/> = aberto, hora desconhecida.</summary>
    public Func<string, DateTime?>? GameStartedAt { get; init; }

    /// <summary>Abre um programa ou endereço.</summary>
    public Action<ProcessStartInfo>? ProcessStarter { get; init; }

    /// <summary>Põe a cópia temporária no lugar (testes: queda no meio).</summary>
    public Action<string, string>? FileMover { get; init; }

    /// <summary>Monta o pacote de um personagem (nulo = o <c>mb-archive</c> do pacote).</summary>
    internal CyberpunkPeople.Builder? PeopleBuilder { get; init; }
}

/// <summary>
/// Cyberpunk 2077: acha o jogo em qualquer biblioteca da Steam ou na pasta escolhida, confere a
/// versão do executável e põe, atualiza, conserta ou tira de <c>bin\x64</c> a proxy (<see cref="ProxyDll"/>) e a DLL do ModBridge
/// (<see cref="PayloadDll"/>). Com o jogo aberto, recusa. Arquivo que não é nosso nunca é trocado nem apagado
/// (<see cref="DllManifest"/>). A escolha entre VR e monitor fica fora da pasta do jogo e não exige reinstalar.
/// </summary>
public sealed class CyberpunkInstaller : IConnectorGame
{
    /// <summary>Id do jogo.</summary>
    public const string Id = "cyberpunk";

    /// <summary>App id na Steam.</summary>
    public const string SteamAppId = "1091500";

    /// <summary>Endereço que abre o jogo pela Steam.</summary>
    public const string SteamLaunchUrl = "steam://rungameid/" + SteamAppId;

    /// <summary>Argumentos do próprio jogo: sem a janela da CD Projekt RED e sem a tela "aperte um botão".</summary>
    public const string SkipLauncher = "--launcher-skip -skipStartScreen";

    /// <summary>Executável, em <c>bin\x64</c>.</summary>
    public const string GameExecutable = "Cyberpunk2077.exe";

    /// <summary>DLL que o jogo carrega sozinho (<c>bridge/crates/mb-proxy</c>).</summary>
    public const string ProxyDll = "hid.dll";

    /// <summary>DLL do ModBridge, carregada pela proxy (<c>bridge/adapters/cyberpunk/dll</c>).</summary>
    public const string PayloadDll = "modbridge_cyberpunk.dll";

    /// <summary>Versão conhecida, como o jogo a mostra.</summary>
    public const string SupportedGameVersion = "2.51";

    /// <summary>A mesma versão no executável. Tem de acompanhar o <c>KNOWN_VERSIONS</c> da DLL.</summary>
    public const string SupportedFileVersion = "3.0.88.65183";

    /// <summary>Pasta do jogo na frente da busca na Steam (testes).</summary>
    public const string GameDirectoryEnvironmentVariable = "MB_CYBERPUNK_DIR";

    /// <summary>Id do único alvo (a pasta do jogo).</summary>
    public const string TargetId = "game";

    private const string SteamInstallDir = "Cyberpunk 2077";
    private const string Bin = @"bin\x64";

    private readonly CyberpunkInstallerOptions _options;
    private readonly Lock _writing = new();

    /// <summary>Instalador padrão.</summary>
    public CyberpunkInstaller()
        : this((CyberpunkInstallerOptions?)null)
    {
    }

    /// <summary>Instalador de um conector.</summary>
    public CyberpunkInstaller(ConnectorManifest manifest)
        : this((CyberpunkInstallerOptions?)null) => Manifest = manifest;

    /// <summary>Instalador com dependências próprias (testes).</summary>
    public CyberpunkInstaller(CyberpunkInstallerOptions? options) => _options = options ?? new CyberpunkInstallerOptions();

    /// <inheritdoc />
    public ConnectorManifest Manifest { get; init; } = Connectors.Find(Id)!;

    /// <inheritdoc />
    public string? FindPayload(string folder) => Plan(folder).Count > 0 ? folder : null;

    /// <inheritdoc />
    public string GameId => Id;

    /// <inheritdoc />
    public string DisplayName => "Cyberpunk 2077";

    /// <inheritdoc />
    public bool HasCoop => true;

    /// <summary>Pasta escolhida à mão no Studio (nulo = procurar na Steam). Se o jogo sair dela, volta a valer a busca.</summary>
    public string? ChosenDirectory { get; set; }

    /// <summary>
    /// <c>%LOCALAPPDATA%\ModBridge</c>. Sempre a do Windows, mesmo com a pasta de dados do Studio em outro lugar: é nela que as DLLs,
    /// dentro do jogo, procuram a configuração e gravam os logs.
    /// </summary>
    public string DataDirectory => Path.Combine(
        _options.LocalAppDataDirectory
        ?? Environment.GetEnvironmentVariable("LOCALAPPDATA")
        ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ModBridge");

    /// <summary>Onde fica a escolha entre VR e monitor (chave <c>enabled</c>).</summary>
    public string VrConfigFile => Path.Combine(DataDirectory, "cyberpunk", "vr.toml");

    /// <summary>Log da leitura do jogo.</summary>
    public string GameLogFile => Path.Combine(DataDirectory, "cyberpunk", "modbridge-cyberpunk.log");

    /// <summary>Os lugares do <c>modbridge.log</c>: a pasta do jogo e, se ela não aceitar escrita, a de dados.</summary>
    private string[] ProxyLogFiles(string game) => [Path.Combine(game, Bin, "modbridge.log"), Path.Combine(DataDirectory, "modbridge.log")];

    /// <summary>O <c>modbridge.log</c> escrito por último (relatório do diagnóstico), ou nulo.</summary>
    public string? LastProxyLog() =>
        FindGame(null).Game is { } game ? ProxyLogFiles(game).Where(File.Exists).MaxBy(File.GetLastWriteTimeUtc) : null;

    // ------------------------------------------------------------------ detecção

    /// <inheritdoc />
    /// <remarks><paramref name="gameDirectory"/> pode ser a pasta do jogo, a <c>bin\x64</c> dela ou uma biblioteca da Steam.</remarks>
    public GameInstallStatus Detect(string? gameDirectory = null) => ToStatus(Inspect(gameDirectory));

    /// <summary>Detecção completa. Só leitura.</summary>
    public CyberpunkDetection Inspect(string? gameDirectory = null)
    {
        var (game, chosen) = FindGame(gameDirectory);
        var payload = Payload();
        var vr = CyberpunkVrConfig.Get(VrConfigFile);
        var openXr = OpenXrRuntimes.Describe(_options.OpenXrManifestReader is { } read ? read() : OpenXrRuntimes.ActiveManifest());
        if (game is null)
        {
            return new CyberpunkDetection(null, false, null, null, null, ModFilesState.None, [], null, false, vr, VrConfigFile, openXr, [],
                false, null, false, payload);
        }

        var bin = Path.Combine(game, Bin);
        var fileVersion = ReadVersion(Path.Combine(bin, GameExecutable));
        var manifest = DllManifest.Load(bin);
        var (state, foreign) = Package.Examine(bin, manifest, payload);
        if (state == ModFilesState.Complete && payload is not null && CyberpunkPeople.Stale(payload, game, fileVersion))
        {
            state = ModFilesState.Outdated;
        }

        var started = GameStartedAt(game);
        var last = state == ModFilesState.None ? null : CyberpunkLogs.LastStart(ProxyLogFiles(game), GameLogFile);
        if (last is not null && manifest is not null && last.At.ToUniversalTime() < manifest.InstalledAt)
        {
            last = null; // de antes desta instalação: não diz nada sobre ela
        }

        // Aberto há mais de 20 s sem uma linha da proxy: ela não entrou.
        var notLoaded = state != ModFilesState.None && started is { } s && s != DateTime.MinValue
                        && DateTime.Now - s > TimeSpan.FromSeconds(20) && (last is null || last.At < s.AddSeconds(-2));
        return new CyberpunkDetection(
            game,
            chosen,
            fileVersion,
            fileVersion == SupportedFileVersion ? SupportedGameVersion : null,
            OtherStore(game),
            state,
            foreign,
            state == ModFilesState.None ? null : manifest?.Version,
            state != ModFilesState.None && manifest?.GameVersion is { } before && fileVersion is not null && before != fileVersion,
            vr,
            VrConfigFile,
            openXr,
            CyberpunkConflicts.Find(game, _options.FileDescriptionReader ?? CyberpunkConflicts.Describe),
            started is not null,
            last,
            notLoaded,
            payload)
        {
            People = CyberpunkPeople.Ready(game),
        };
    }

    private GameInstallStatus ToStatus(CyberpunkDetection d)
    {
        if (d.GameDirectory is not { } game)
        {
            return new GameInstallStatus(
                InstallState.NotDetected,
                "Cyberpunk 2077 não encontrado nas bibliotecas da Steam. Se ele estiver em outro lugar, escolha a pasta.",
                [],
                null)
            {
                BundledVersion = d.BundledPayload is null ? null : Manifest.Version,
            };
        }

        var installed = d.Files != ModFilesState.None;
        var target = new GameInstallTarget(TargetId, $"Cyberpunk 2077 {d.GameVersion ?? d.GameFileVersion}".TrimEnd(), Path.Combine(game, Bin), null)
        {
            InstalledModFile = installed ? Path.Combine(game, Bin, PayloadDll) : null,
            InstalledModVersion = installed ? d.InstalledVersion ?? "instalado" : null,
            GameVersion = d.GameVersion ?? d.GameFileVersion,
        };
        var (state, message) = d switch
        {
            { Store: { } store } => (InstallState.UnsupportedVersion,
                $"Este Cyberpunk é da {store}. Por enquanto o ModBridge só conhece o da Steam; nele, nada é instalado."),
            { GameVersion: null } => (InstallState.UnsupportedVersion,
                (d.GameUpdated ? "O jogo foi atualizado" : "O jogo está numa versão que o ModBridge não conhece")
                + $" (executável {d.GameFileVersion ?? "sem versão"}; o ModBridge conhece a {SupportedGameVersion}). "
                + (installed ? "O VR e o ModBridge não ligam, e o jogo abre normalmente. Espere uma versão nova do ModBridge." : "Nada é instalado.")),
            { Foreign.Count: > 0 } => (installed ? InstallState.Outdated : InstallState.GameFound,
                $"Já existe {string.Join(" e ", d.Foreign)} em {Bin}, e não é o do ModBridge. Não mexemos no que não é nosso: "
                + "remova o mod que usa esse arquivo (ou renomeie-o) e tente de novo."),
            { Files: ModFilesState.None } => (InstallState.GameFound, "Jogo encontrado. O ModBridge não está instalado."),
            { Files: ModFilesState.Incomplete } => (InstallState.Outdated,
                "A instalação está incompleta: parou no meio, ou o antivírus tirou um arquivo. Repare para corrigir."),
            { Files: ModFilesState.Outdated } => (InstallState.Outdated, "Há uma versão diferente do mod neste ModBridge. Atualize."),
            _ => (InstallState.Installed, $"Instalado, em modo {(d.VrEnabled == true ? "VR" : "monitor")}."),
        };
        return new GameInstallStatus(state, message, installed || (d.GameSupported && d.Foreign.Count == 0) ? [target] : [], null)
        {
            InstalledVersion = installed ? d.InstalledVersion : null,
            InstalledPath = target.InstalledModFile,
            BundledVersion = d.BundledPayload is null ? null : Manifest.Version,
            Notes = Notes(d),
        };
    }

    private static List<GameNote> Notes(CyberpunkDetection d)
    {
        var notes = new List<GameNote>();
        if (d.Files != ModFilesState.None)
        {
            if (d.VrEnabled == true)
            {
                notes.Add(d.OpenXr switch
                {
                    null => new("vr", "Cyberpunk em VR", "Nenhum programa de VR ativo no Windows. Abra o do seu headset e defina-o como runtime OpenXR; até lá, o jogo abre no monitor.", true),
                    { Exists: false } x => new("vr", "Cyberpunk em VR", $"O programa de VR ativo ({x.Name}) não está mais no computador. Defina outro como runtime OpenXR.", true),
                    { } x => new("vr", "Cyberpunk em VR", $"Vai usar o {x.Name}.", false),
                });
            }

            if (StartNote(d) is { } start)
            {
                notes.Add(start);
            }
        }

        notes.AddRange(d.Conflicts.Select(c => new GameNote("mod:" + c.Id, $"Cyberpunk: {c.Name}", c.Text, d.Files != ModFilesState.None)));
        return notes;
    }

    private static GameNote? StartNote(CyberpunkDetection d)
    {
        const string title = "Cyberpunk: última abertura";
        if (d.NotLoaded)
        {
            return new GameNote("start", title, "O jogo está aberto, mas o ModBridge não entrou nele. Feche o jogo, repare a instalação e veja se outro mod atrapalha.", true);
        }

        return d.LastStart switch
        {
            null => null,
            { On: false } s => new GameNote("start", title, "O ModBridge não ligou. " + (s.Reason ?? "O log não diz o motivo."), true),
            { Reason: { } reason } => new GameNote("start", title, "O ModBridge ligou, mas algo falhou. " + reason, true),
            { VrOn: false } s when d.VrEnabled == true => new GameNote("start", title, "O ModBridge ligou, mas o VR não. " + s.VrReason, true),
            { VrOn: true } => new GameNote("start", title, "O ModBridge e o VR ligaram.", false),
            _ => new GameNote("start", title, "O ModBridge ligou.", false),
        };
    }

    // ------------------------------------------------------------------ instalar / remover

    /// <inheritdoc />
    /// <remarks>Também atualiza e conserta. <paramref name="modFile"/> é a pasta com <c>bin\x64\*.dll</c>.</remarks>
    public Task<InstallResult> InstallAsync(GameInstallTarget target, string modFile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Task.Run(() => Guarded(target, "instalar", game => Install(game, modFile, ct)), ct);
    }

    /// <inheritdoc />
    /// <remarks>Tira só o que é nosso e não mudou. Os logs e o <c>vr.toml</c> ficam.</remarks>
    public Task<InstallResult> UninstallAsync(GameInstallTarget target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Task.Run(() => Guarded(target, "remover", Uninstall), ct);
    }

    private InstallResult Guarded(GameInstallTarget target, string what, Func<string, InstallResult> action)
    {
        if (FindGame(target.ModsDirectory).Game is not { } game)
        {
            return Fail($"O {GameExecutable} não está mais em {target.ModsDirectory}.");
        }

        if (GameStartedAt(game) is not null)
        {
            return Fail("O Cyberpunk está aberto. Feche o jogo e tente de novo.");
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
        if (Package.Install(bin, payload, d.GameFileVersion, ct, Manifest.Version) is { } why)
        {
            return Fail(why);
        }

        var people = CyberpunkPeople.Install(payload, game, d.GameFileVersion, _options.PeopleBuilder);
        var verb = d.Files switch
        {
            ModFilesState.None => "instalado",
            ModFilesState.Incomplete => "consertado",
            _ => "atualizado",
        };
        return new InstallResult(true, $"ModBridge {verb} no Cyberpunk, em modo {(d.VrEnabled == true ? "VR" : "monitor")}."
            + (people is null ? string.Empty : " " + people), Path.Combine(bin, PayloadDll));
    }

    private InstallResult Uninstall(string game)
    {
        var bin = Path.Combine(game, Bin);
        var kept = Package.Uninstall(bin, Payload(), () => CyberpunkPeople.Remove(game));
        return new InstallResult(true, "ModBridge removido do Cyberpunk."
            + (kept.Count > 0 ? $" {string.Join(" e ", kept)} ficou, porque não é o que instalamos." : string.Empty), null);
    }

    private static InstallResult Fail(string message) => new(false, message, null);

    // ------------------------------------------------------------------ modo, pasta e abrir

    /// <summary>Como o VR começa.</summary>
    public CyberpunkVrStart VrStart => CyberpunkVrConfig.GetStart(VrConfigFile);

    /// <summary>Muda como o VR começa. Vale na próxima abertura; mudar <see cref="CyberpunkVrStart.Enter"/> vale na hora.</summary>
    public Task<InstallResult> SetVrStartAsync(Func<CyberpunkVrStart, CyberpunkVrStart> change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        return WriteVrAsync(() => CyberpunkVrConfig.SetStart(VrConfigFile, change(VrStart)), ct);
    }

    /// <summary>Como se joga em VR.</summary>
    public CyberpunkVrPlay VrPlay => CyberpunkVrConfig.GetPlay(VrConfigFile);

    /// <summary>Muda como se joga em VR; nulo = não muda. Vale na hora, mesmo com o jogo aberto.</summary>
    public Task<InstallResult> SetVrPlayAsync(bool? performance, bool? walkByHand, string? hud, string? frames = null, string? dlss = null, bool? ownDlss = null, string? latency = null, bool? followBody = null, double? sharpness = null, bool? manualReload = null, bool? bodyItems = null, bool? palmByLook = null, bool? keepWeapon = null, CancellationToken ct = default) =>
        WriteVrAsync(() => CyberpunkVrConfig.SetPlay(VrConfigFile, performance, walkByHand, hud, frames, dlss, ownDlss, latency, followBody, sharpness, manualReload, bodyItems, palmByLook, keepWeapon), ct);

    /// <summary>O que vale com o jogo no monitor.</summary>
    public MonitorPlay MonitorPlay => CyberpunkVrConfig.GetMonitor(VrConfigFile);

    /// <summary>Muda o que vale no monitor; nulo = não muda. Vale na hora, mesmo com o jogo aberto.</summary>
    public Task<InstallResult> SetMonitorPlayAsync(string? frames = null, string? dlss = null, bool? ownDlss = null, string? latency = null, double? sharpness = null, CancellationToken ct = default) =>
        WriteVrAsync(() => CyberpunkVrConfig.SetMonitor(VrConfigFile, frames, dlss, ownDlss, latency, sharpness: sharpness), ct);

    private Task<InstallResult> WriteVrAsync(Action write, CancellationToken ct) => Task.Run(() =>
    {
        lock (_writing)
        {
            try
            {
                write();
                return new InstallResult(true, "Escolha guardada.", VrConfigFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                return Fail($"Não foi possível gravar {VrConfigFile}: {ex.Message}");
            }
        }
    }, ct);

    /// <summary>Com o jogo aberto, liga o VR de novo depois de alguém sair dele.</summary>
    public async Task<InstallResult> EnterVrAsync(CancellationToken ct = default)
    {
        if (FindGame(null).Game is not { } game || GameStartedAt(game) is null)
        {
            return Fail("O Cyberpunk não está aberto.");
        }

        var on = CyberpunkVrConfig.Get(VrConfigFile) == true ? new InstallResult(true, string.Empty, null) : await SetVrAsync(true, ct).ConfigureAwait(false);
        var result = on.Success ? await SetVrStartAsync(s => s with { Enter = s.Enter + 1 }, ct).ConfigureAwait(false) : on;
        return result.Success ? new InstallResult(true, "Ligando o VR no jogo aberto. Ponha o headset.", VrConfigFile) : result;
    }

    /// <summary>Escolhe VR ou monitor. Vale na próxima abertura do jogo, sem reinstalar.</summary>
    public Task<InstallResult> SetVrAsync(bool enabled, CancellationToken ct = default) => Task.Run(() =>
    {
        lock (_writing)
        {
            try
            {
                CyberpunkVrConfig.Set(VrConfigFile, enabled);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Fail($"Não foi possível gravar {VrConfigFile}: {ex.Message}");
            }
            catch (DecoderFallbackException)
            {
                return Fail($"{VrConfigFile} não está em UTF-8. Salve-o de novo em UTF-8 ou apague-o.");
            }
        }

        var game = FindGame(null).Game;
        return new InstallResult(true, $"Modo {(enabled ? "VR" : "monitor")} escolhido."
            + (game is not null && GameStartedAt(game) is not null ? " Vale quando você fechar e abrir o jogo." : string.Empty), VrConfigFile);
    }, ct);

    /// <summary>Pasta do jogo a partir do que o usuário escolheu (o jogo, a <c>bin\x64</c> ou uma biblioteca), ou nulo.</summary>
    public string? ResolveGameDirectory(string directory) => FindIn(directory);

    /// <summary>Abre pela Steam; um jogo fora de uma biblioteca dela abre pelo executável.</summary>
    public InstallResult Launch()
    {
        if (FindGame(null).Game is not { } game)
        {
            return Fail("Cyberpunk 2077 não encontrado.");
        }

        if (GameStartedAt(game) is not null)
        {
            return Fail("O Cyberpunk já está aberto.");
        }

        var exe = Path.Combine(game, Bin, GameExecutable);
        var steam = game.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase);
        var start = Start(game, exe, steam);
        try
        {
            (_options.ProcessStarter ?? (psi => Process.Start(psi)?.Dispose()))(start);
            return new InstallResult(true, steam ? "Abrindo o Cyberpunk pela Steam…" : "Abrindo o Cyberpunk…", exe);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return Fail($"Não foi possível abrir o jogo: {ex.Message}" + (steam ? " A Steam está instalada?" : string.Empty));
        }
    }

    /// <summary>
    /// Em VR, sem a janela da CD Projekt RED: com o headset na cabeça ninguém a vê. Continua pela Steam, que sincroniza os saves. No
    /// monitor, ou com mods do próprio jogo (é essa janela que os liga), abre como sempre.
    /// </summary>
    private ProcessStartInfo Start(string game, string exe, bool steam)
    {
        var direct = CyberpunkVrConfig.Get(VrConfigFile) == true && !HasOwnMods(game);
        if (!steam)
        {
            return new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)!, Arguments = direct ? SkipLauncher : string.Empty };
        }

        var program = (_options.SteamDirectoryLocator is { } locate ? locate() : VRChatInstaller.FindSteamDirectory()) is { } dir ? Path.Combine(dir, "steam.exe") : null;
        return direct && File.Exists(program)
            ? new ProcessStartInfo(program!) { UseShellExecute = true, Arguments = $"-applaunch {SteamAppId} {SkipLauncher}" }
            : new ProcessStartInfo(SteamLaunchUrl) { UseShellExecute = true };
    }

    private static bool HasOwnMods(string game)
    {
        try
        {
            return Directory.EnumerateFiles(Path.Combine(game, "mods"), "info.json", SearchOption.AllDirectories).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ localização

    private (string? Game, bool Chosen) FindGame(string? directory)
    {
        if (!string.IsNullOrWhiteSpace(directory))
        {
            return (FindIn(directory), false);
        }

        if (ChosenDirectory is { Length: > 0 } chosen && FindIn(chosen) is { } picked)
        {
            return (picked, true);
        }

        if (_options.SteamDirectoryLocator is null
            && Environment.GetEnvironmentVariable(GameDirectoryEnvironmentVariable) is { Length: > 0 } forced)
        {
            return (FindIn(forced), false);
        }

        var steam = _options.SteamDirectoryLocator is { } locate ? locate() : VRChatInstaller.FindSteamDirectory();
        return (SteamGame.Find(steam, SteamAppId, SteamInstallDir, IsGame), false);
    }

    private static string? FindIn(string directory) =>
        SkyrimInstaller.NormalizePath(directory) is not { } dir
            ? null
            : new[]
            {
                dir,
                Path.GetFullPath(Path.Combine(dir, "..", "..")), // a bin\x64
                Path.GetFullPath(Path.Combine(dir, "..")), // a bin
                Path.Combine(dir, "steamapps", "common", SteamInstallDir),
                Path.Combine(dir, "common", SteamInstallDir),
            }.FirstOrDefault(IsGame);

    private static bool IsGame(string directory) => File.Exists(Path.Combine(directory, Bin, GameExecutable));

    /// <summary>Loja, se não for a Steam: a leitura do jogo confere o executável da Steam.</summary>
    private static string? OtherStore(string game) =>
        Directory.EnumerateFiles(game, "goggame-*.info").Any() ? "GOG"
        : Directory.Exists(Path.Combine(game, ".egstore")) ? "Epic Games"
        : game.Contains(@"\XboxGames\", StringComparison.OrdinalIgnoreCase) || File.Exists(Path.Combine(game, "MicrosoftGame.config")) ? "Microsoft Store"
        : null;

    private string? ReadVersion(string exe) => (_options.FileVersionReader ?? SkyrimInstaller.ReadFileVersion)(exe);

    private string? Payload()
    {
        var payload = _options.BundledPayloadLocator is { } locate ? locate() : GameInstallers.FindBundledMod(Id);
        return payload is not null && Plan(payload).Count > 0 ? payload : null;
    }

    /// <summary>As DLLs do pacote (<c>&lt;pasta&gt;\bin\x64\*.dll</c>). Vazio se faltar uma das duas nossas.</summary>
    internal static IReadOnlyList<(string Source, string Name)> Plan(string payload) => new DllPackage(ProxyDll, PayloadDll, Bin, null).Plan(payload);

    private DllPackage Package => new(ProxyDll, PayloadDll, Bin, _options.FileMover);

    private DateTime? GameStartedAt(string game) =>
        _options.GameStartedAt is { } custom ? custom(game) : SteamGame.StartedAt(GameExecutable, game);
}
