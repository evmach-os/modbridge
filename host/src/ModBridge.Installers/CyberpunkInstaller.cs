using System.Diagnostics;
using System.Text;

namespace ModBridge.Installers;

/// <summary>Situação dos arquivos do ModBridge na pasta do jogo.</summary>
public enum CyberpunkFilesState
{
    /// <summary>Nada nosso.</summary>
    None,

    /// <summary>Tudo no lugar e igual ao do pacote.</summary>
    Complete,

    /// <summary>Tudo no lugar, mas de outra versão do ModBridge.</summary>
    Outdated,

    /// <summary>Falta arquivo, ou a instalação parou no meio.</summary>
    Incomplete,
}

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
    CyberpunkFilesState Files,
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
/// (<see cref="CyberpunkManifest"/>). A escolha entre VR e monitor fica fora da pasta do jogo e não exige reinstalar.
/// </summary>
public sealed class CyberpunkInstaller : IGameModInstaller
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
    private static readonly string[] s_required = [PayloadDll, ProxyDll];

    private readonly CyberpunkInstallerOptions _options;
    private readonly Lock _writing = new();

    /// <summary>Instalador padrão.</summary>
    public CyberpunkInstaller()
        : this(null)
    {
    }

    /// <summary>Instalador com dependências próprias (testes).</summary>
    public CyberpunkInstaller(CyberpunkInstallerOptions? options) => _options = options ?? new CyberpunkInstallerOptions();

    /// <inheritdoc />
    public string GameId => Id;

    /// <inheritdoc />
    public string DisplayName => "Cyberpunk 2077";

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
            return new CyberpunkDetection(null, false, null, null, null, CyberpunkFilesState.None, [], null, false, vr, VrConfigFile, openXr, [],
                false, null, false, payload);
        }

        var bin = Path.Combine(game, Bin);
        var fileVersion = ReadVersion(Path.Combine(bin, GameExecutable));
        var manifest = CyberpunkManifest.Load(bin);
        var bundled = payload is null ? [] : Plan(payload).ToDictionary(p => p.Name, p => SkyrimFileOps.Sha256(p.Source), StringComparer.OrdinalIgnoreCase);
        var (state, foreign) = Examine(bin, manifest, bundled);
        if (state == CyberpunkFilesState.Complete && payload is not null && CyberpunkPeople.Stale(payload, game, fileVersion))
        {
            state = CyberpunkFilesState.Outdated;
        }

        var started = GameStartedAt(game);
        var last = state == CyberpunkFilesState.None ? null : CyberpunkLogs.LastStart(ProxyLogFiles(game), GameLogFile);
        if (last is not null && manifest is not null && last.At.ToUniversalTime() < manifest.InstalledAt)
        {
            last = null; // de antes desta instalação: não diz nada sobre ela
        }

        // Aberto há mais de 20 s sem uma linha da proxy: ela não entrou.
        var notLoaded = state != CyberpunkFilesState.None && started is { } s && s != DateTime.MinValue
                        && DateTime.Now - s > TimeSpan.FromSeconds(20) && (last is null || last.At < s.AddSeconds(-2));
        return new CyberpunkDetection(
            game,
            chosen,
            fileVersion,
            fileVersion == SupportedFileVersion ? SupportedGameVersion : null,
            OtherStore(game),
            state,
            foreign,
            state == CyberpunkFilesState.None ? null : manifest?.Version,
            state != CyberpunkFilesState.None && manifest?.GameVersion is { } before && fileVersion is not null && before != fileVersion,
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

    private static (CyberpunkFilesState State, List<string> Foreign) Examine(
        string bin, CyberpunkManifest? manifest, IReadOnlyDictionary<string, string> bundled)
    {
        var foreign = new List<string>();
        int ours = 0, missing = 0, different = 0;
        var names = s_required.Union(bundled.Keys, StringComparer.OrdinalIgnoreCase)
            .Union(manifest?.Files.Select(f => f.Name) ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            var path = Path.Combine(bin, name);
            if (!File.Exists(path))
            {
                // DLL que só o pacote novo tem: falta de verdade, mas é atualização, não conserto.
                if (manifest?.Find(name) is null && !s_required.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    different++;
                }
                else
                {
                    missing++;
                }

                continue;
            }

            var hash = SkyrimFileOps.Sha256(path);
            var same = bundled.TryGetValue(name, out var wanted) && string.Equals(wanted, hash, StringComparison.OrdinalIgnoreCase);
            if (!same && manifest?.Find(name)?.Owns(hash) != true)
            {
                foreign.Add(name);
                continue;
            }

            ours++;
            different += bundled.Count > 0 && !same ? 1 : 0;
        }

        var state = manifest is null && ours == 0 ? CyberpunkFilesState.None
            : missing > 0 || foreign.Count > 0 || manifest?.Pending == true ? CyberpunkFilesState.Incomplete
            : different > 0 ? CyberpunkFilesState.Outdated
            : CyberpunkFilesState.Complete;
        return (state, foreign);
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
                BundledVersion = d.BundledPayload is null ? null : OwnVersion,
            };
        }

        var installed = d.Files != CyberpunkFilesState.None;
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
            { Files: CyberpunkFilesState.None } => (InstallState.GameFound, "Jogo encontrado. O ModBridge não está instalado."),
            { Files: CyberpunkFilesState.Incomplete } => (InstallState.Outdated,
                "A instalação está incompleta: parou no meio, ou o antivírus tirou um arquivo. Repare para corrigir."),
            { Files: CyberpunkFilesState.Outdated } => (InstallState.Outdated, "Há uma versão diferente do mod neste ModBridge. Atualize."),
            _ => (InstallState.Installed, $"Instalado, em modo {(d.VrEnabled == true ? "VR" : "monitor")}."),
        };
        return new GameInstallStatus(state, message, installed || (d.GameSupported && d.Foreign.Count == 0) ? [target] : [], null)
        {
            InstalledVersion = installed ? d.InstalledVersion : null,
            InstalledPath = target.InstalledModFile,
            BundledVersion = d.BundledPayload is null ? null : OwnVersion,
            Notes = Notes(d),
        };
    }

    private static List<GameNote> Notes(CyberpunkDetection d)
    {
        var notes = new List<GameNote>();
        if (d.Files != CyberpunkFilesState.None)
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

        notes.AddRange(d.Conflicts.Select(c => new GameNote("mod:" + c.Id, $"Cyberpunk: {c.Name}", c.Text, d.Files != CyberpunkFilesState.None)));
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
            try
            {
                return action(game);
            }
            catch (UnauthorizedAccessException)
            {
                // O Windows também responde "acesso negado" quando o arquivo só está em uso.
                return Fail($"Não foi possível {what}: " + (CanWrite(Path.Combine(game, Bin))
                    ? "outro programa está usando os arquivos. Feche o jogo e a Steam e tente de novo."
                    : $"o Windows não deixou gravar em {Path.Combine(game, Bin)}. "
                      + "Confira se o antivírus bloqueou ou abra o ModBridge como administrador só para isto."));
            }
            catch (IOException ex)
            {
                return Fail($"Não foi possível {what}: {ex.Message} Feche o jogo e a Steam e tente de novo.");
            }
        }
    }

    private static bool CanWrite(string directory)
    {
        try
        {
            using var probe = new FileStream(
                Path.Combine(directory, Guid.NewGuid().ToString("N") + CyberpunkManifest.TempSuffix), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private InstallResult Install(string game, string payload, CancellationToken ct)
    {
        var d = Inspect(game);
        if (!d.GameSupported)
        {
            return Fail(ToStatus(d).Message);
        }

        var plan = Directory.Exists(payload) ? Plan(payload) : [];
        if (plan.Count == 0)
        {
            return Fail($"Faltam {PayloadDll} e {ProxyDll} em {payload}.");
        }

        var bin = Path.Combine(game, Bin);
        var before = CyberpunkManifest.Load(bin);
        var next = new CyberpunkManifest { Version = OwnVersion, InstalledAt = DateTime.UtcNow, GameVersion = d.GameFileVersion, Pending = true };
        foreach (var (source, name) in plan)
        {
            var old = before?.Find(name);
            var entry = new CyberpunkManifest.Entry { Name = name, Sha256 = CyberpunkManifest.Hash(source) };
            var path = Path.Combine(bin, name);
            if (File.Exists(path) && CyberpunkManifest.Hash(path) is var now && !entry.Owns(now) && old?.Owns(now) != true)
            {
                return Fail($"Já existe {name} em {bin}, e não é o do ModBridge. Nada foi copiado: remova o mod que usa esse arquivo e tente de novo.");
            }

            entry.Older = old is null ? [] : [old.Sha256, .. old.Older];
            next.Files.Add(entry);
        }

        // Nossos que não vêm mais no pacote: continuam anotados até sair.
        var gone = before?.Files.Where(f => next.Find(f.Name) is null).ToList() ?? [];
        next.Files.AddRange(gone);

        ct.ThrowIfCancellationRequested();
        next.Save(bin);
        foreach (var (source, name) in plan)
        {
            var temp = Path.Combine(bin, name + CyberpunkManifest.TempSuffix);
            Clear(temp);
            File.Copy(source, temp, overwrite: true);
            File.SetAttributes(temp, FileAttributes.Normal);
            if (!next.Find(name)!.Owns(CyberpunkManifest.Hash(temp)))
            {
                throw new IOException($"{name} mudou durante a cópia.");
            }
        }

        // Todas copiadas e conferidas: agora só troca. A proxy é a última, porque sem ela o jogo ignora as outras.
        foreach (var (_, name) in plan)
        {
            var path = Path.Combine(bin, name);
            Clear(path);
            (_options.FileMover ?? ((from, to) => File.Move(from, to, overwrite: true)))(path + CyberpunkManifest.TempSuffix, path);
        }

        foreach (var file in gone)
        {
            RemoveOurs(bin, file);
            next.Files.Remove(file);
        }

        foreach (var file in next.Files)
        {
            file.Older = [];
        }

        next.Pending = false;
        next.InstalledAt = DateTime.UtcNow;
        next.Save(bin);
        File.Delete(Path.Combine(bin, CyberpunkManifest.DevFileName));
        var people = CyberpunkPeople.Install(payload, game, d.GameFileVersion, _options.PeopleBuilder);
        var verb = d.Files switch
        {
            CyberpunkFilesState.None => "instalado",
            CyberpunkFilesState.Incomplete => "consertado",
            _ => "atualizado",
        };
        return new InstallResult(true, $"ModBridge {verb} no Cyberpunk, em modo {(d.VrEnabled == true ? "VR" : "monitor")}."
            + (people is null ? string.Empty : " " + people), Path.Combine(bin, PayloadDll));
    }

    private InstallResult Uninstall(string game)
    {
        var bin = Path.Combine(game, Bin);
        var manifest = CyberpunkManifest.Load(bin) ?? new CyberpunkManifest();

        // Copiadas à mão, sem manifesto: só as idênticas às do pacote.
        foreach (var (source, name) in Payload() is { } payload ? Plan(payload) : [])
        {
            if (manifest.Find(name) is null)
            {
                manifest.Files.Add(new CyberpunkManifest.Entry { Name = name, Sha256 = CyberpunkManifest.Hash(source) });
            }
        }

        var kept = new List<string>();
        foreach (var file in manifest.Files.OrderBy(f => string.Equals(f.Name, ProxyDll, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList())
        {
            Clear(Path.Combine(bin, file.Name + CyberpunkManifest.TempSuffix), delete: true);
            if (!RemoveOurs(bin, file))
            {
                kept.Add(file.Name);
            }
        }

        CyberpunkPeople.Remove(game);

        // Por último: se algo acima falhar, o manifesto continua dizendo o que falta tirar.
        File.Delete(Path.Combine(bin, CyberpunkManifest.FileName + CyberpunkManifest.TempSuffix));
        File.Delete(Path.Combine(bin, CyberpunkManifest.FileName));
        File.Delete(Path.Combine(bin, CyberpunkManifest.DevFileName));
        return new InstallResult(true, "ModBridge removido do Cyberpunk."
            + (kept.Count > 0 ? $" {string.Join(" e ", kept)} ficou, porque não é o que instalamos." : string.Empty), null);
    }

    /// <summary>Apaga o arquivo se o conteúdo for nosso. Falso = é de outro e ficou.</summary>
    private static bool RemoveOurs(string bin, CyberpunkManifest.Entry file)
    {
        var path = Path.Combine(bin, file.Name);
        if (!File.Exists(path))
        {
            return true;
        }

        if (!file.Owns(CyberpunkManifest.Hash(path)))
        {
            return false;
        }

        Clear(path, delete: true);
        return true;
    }

    /// <summary>Tira o "somente leitura" de um arquivo nosso e, se pedido, o apaga.</summary>
    private static void Clear(string path, bool delete = false)
    {
        if (!File.Exists(path))
        {
            return;
        }

        if (File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }

        if (delete)
        {
            File.Delete(path);
        }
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
    public Task<InstallResult> SetVrPlayAsync(bool? performance, bool? walkByHand, string? hud, string? frames = null, string? dlss = null, bool? ownDlss = null, string? latency = null, CancellationToken ct = default) =>
        WriteVrAsync(() => CyberpunkVrConfig.SetPlay(VrConfigFile, performance, walkByHand, hud, frames, dlss, ownDlss, latency), ct);

    /// <summary>O que vale com o jogo no monitor.</summary>
    public CyberpunkMonitorPlay MonitorPlay => CyberpunkVrConfig.GetMonitor(VrConfigFile);

    /// <summary>Muda o que vale no monitor; nulo = não muda. Vale na hora, mesmo com o jogo aberto.</summary>
    public Task<InstallResult> SetMonitorPlayAsync(string? frames = null, string? dlss = null, bool? ownDlss = null, string? latency = null, CancellationToken ct = default) =>
        WriteVrAsync(() => CyberpunkVrConfig.SetMonitor(VrConfigFile, frames, dlss, ownDlss, latency), ct);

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
        if (steam is null || !Directory.Exists(steam))
        {
            return (null, false);
        }

        // Primeiro a biblioteca em que a Steam diz que o jogo está; em outra pode ter sobrado uma pasta antiga.
        return (VRChatInstaller.ListSteamLibraries(steam)
            .Select(library => Path.Combine(library, "steamapps"))
            .Select(apps => (Apps: apps, Dir: SkyrimInstaller.ReadInstallDir(Path.Combine(apps, $"appmanifest_{SteamAppId}.acf"))))
            .OrderBy(l => l.Dir is null)
            .Select(l => Path.Combine(l.Apps, "common", l.Dir ?? SteamInstallDir))
            .FirstOrDefault(IsGame), false);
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

    /// <summary>As DLLs do pacote (<c>&lt;pasta&gt;\bin\x64\*.dll</c>), com a proxy por último. Vazio se faltar uma das duas nossas.</summary>
    internal static IReadOnlyList<(string Source, string Name)> Plan(string payload)
    {
        var bin = Path.Combine(payload, Bin);
        if (!s_required.All(n => File.Exists(Path.Combine(bin, n))))
        {
            return [];
        }

        return [.. Directory.EnumerateFiles(bin, "*.dll").Select(f => (Source: f, Name: Path.GetFileName(f)))
            .OrderBy(f => string.Equals(f.Name, ProxyDll, StringComparison.OrdinalIgnoreCase)).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>As DLLs não têm versão própria: vale a do ModBridge que as trouxe.</summary>
    private static string OwnVersion => typeof(CyberpunkInstaller).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private DateTime? GameStartedAt(string game)
    {
        if (_options.GameStartedAt is { } custom)
        {
            return custom(game);
        }

        DateTime? started = null;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(GameExecutable)))
        {
            using (process)
            {
                try
                {
                    // Outra instalação aberta não segura os arquivos desta.
                    if (process.MainModule?.FileName is not { } file || IsUnder(file, game))
                    {
                        started = process.StartTime;
                    }
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    started ??= DateTime.MinValue; // sem acesso ao processo: na dúvida, está aberto
                }
            }
        }

        return started;
    }

    private static bool IsUnder(string file, string directory) =>
        file.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
