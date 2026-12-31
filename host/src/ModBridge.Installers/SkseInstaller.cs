using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ModBridge.Installers;

/// <summary>De onde vem o SKSE64 que o instalador copia para a pasta do jogo.</summary>
public enum SkseSource
{
    /// <summary>O arquivo oficial (<c>skse64_2_03_01.7z</c>) que o usuário baixou do Nexus (ou a pasta já extraída).</summary>
    Archive,

    /// <summary>O build do código-fonte oficial (tag fixada) que vem no pacote do ModBridge (<c>mod/skse/</c>).</summary>
    Bundled,
}

/// <summary>Situação do SKSE64 na pasta do jogo.</summary>
public enum SkseState
{
    /// <summary>Sem <c>skse64_loader.exe</c>.</summary>
    Missing,

    /// <summary>Há um SKSE, mas para outra versão do jogo (sem <c>skse64_1_7_104.dll</c>).</summary>
    OtherRuntime,

    /// <summary>SKSE para a versão suportada (<c>skse64_loader.exe</c> + <c>skse64_1_7_104.dll</c>).</summary>
    Installed,
}

/// <summary>Loja de onde veio a instalação do jogo (pelos arquivos que cada uma deixa na pasta do jogo).</summary>
public enum GameStore
{
    /// <summary>Steam (<c>steam_api64.dll</c>): a única suportada.</summary>
    Steam,

    /// <summary>GOG (<c>Galaxy64.dll</c>, <c>goggame-*.info</c>).</summary>
    Gog,

    /// <summary>Epic Games Store (<c>.egstore</c>, <c>EOSSDK-Win64-Shipping.dll</c>).</summary>
    Epic,

    /// <summary>Microsoft Store / Game Pass (<c>appxmanifest.xml</c>, <c>MicrosoftGame.config</c>).</summary>
    MicrosoftStore,

    /// <summary>Não deu para saber.</summary>
    Unknown,
}

/// <summary>Tudo o que o instalador do jogo achou (o <see cref="GameInstallStatus"/> é um resumo disto).</summary>
/// <param name="GameDirectory">Pasta do jogo (com <c>o executável</c>), ou nulo se não achou.</param>
/// <param name="GameVersion">Versão do <c>o executável</c> (ex.: 1.7.104), se deu para ler.</param>
/// <param name="Store">Loja da instalação.</param>
/// <param name="Skse">Situação do SKSE.</param>
/// <param name="SkseVersion">Versão do SKSE instalado (ex.: 2.3.1), se deu para ler.</param>
/// <param name="OtherSkseRuntimes">Versões do jogo dos <c>skse64_1_*.dll</c> achados que não são a suportada.</param>
/// <param name="SkseInstalledByModBridge">O SKSE foi instalado pelo ModBridge (está no manifesto)?</param>
/// <param name="ModInstalled">Os arquivos do ModBridge estão na pasta do jogo?</param>
/// <param name="InstalledVersion">Versão do ModBridge instalada, se conhecida.</param>
/// <param name="ModFromManifest">A instalação do ModBridge está no manifesto (falso = copiada à mão / deploy de desenvolvimento).</param>
/// <param name="PluginActive"><c>ModBridge.esp</c> ativo no <c>Plugins.txt</c>?</param>
/// <param name="PluginsFile">Caminho do <c>Plugins.txt</c>.</param>
/// <param name="AlwaysActive"><c>bAlwaysActive=1</c> vale (Custom.ini, senão jogo.ini)?</param>
/// <param name="AlwaysActiveFile">Arquivo onde o instalador grava o <c>bAlwaysActive</c> (Custom.ini).</param>
/// <param name="SkseArchives">Arquivos oficiais do SKSE achados em Downloads.</param>
/// <param name="BundledSkse">Pasta do build do SKSE que vem no pacote (nulo = não veio).</param>
/// <param name="BundledSkseHasScripts">O build do pacote traz os scripts Papyrus do SKSE (<c>Data/Scripts/*.pex</c>)?</param>
/// <param name="BundledPayload">Pasta com os arquivos do ModBridge no pacote (nulo = não veio).</param>
/// <param name="BundledVersion">Versão do ModBridge no pacote (versão do <c>ModBridge.dll</c>), se conhecida.</param>
/// <param name="Outdated">Os arquivos instalados são diferentes dos do pacote?</param>
/// <param name="SupportedVersion">A versão do jogo que o conector pede.</param>
public sealed record SkseDetection(
    string? GameDirectory,
    string? GameVersion,
    GameStore Store,
    SkseState Skse,
    string? SkseVersion,
    IReadOnlyList<string> OtherSkseRuntimes,
    bool SkseInstalledByModBridge,
    bool ModInstalled,
    string? InstalledVersion,
    bool ModFromManifest,
    bool PluginActive,
    string PluginsFile,
    bool AlwaysActive,
    string AlwaysActiveFile,
    IReadOnlyList<string> SkseArchives,
    string? BundledSkse,
    bool BundledSkseHasScripts,
    string? BundledPayload,
    string? BundledVersion,
    bool Outdated,
    string SupportedVersion)
{
    /// <summary>O jogo foi achado?</summary>
    public bool GameFound => GameDirectory is not null;

    /// <summary>Steam na versão suportada (<see cref="SkseInstaller.SupportedGameVersion"/>)?</summary>
    public bool GameSupported => GameFound && Store == GameStore.Steam && string.Equals(GameVersion, SupportedVersion, StringComparison.Ordinal);

    /// <summary>Dá para abrir o jogo pelo SKSE?</summary>
    public bool CanLaunch => GameSupported && Skse == SkseState.Installed;
}

/// <summary>Dependências trocáveis do <see cref="SkseInstaller"/> (testes com pastas falsas, outras instalações).</summary>
public sealed class SkseInstallerOptions
{
    /// <summary>Pasta da Steam (nulo = <see cref="SteamLibraries.FindSteam"/>: registro do Windows e pasta padrão).</summary>
    public Func<string?>? SteamDirectoryLocator { get; init; }

    /// <summary>Versão de um executável/DLL (nulo = <see cref="FileVersionInfo"/>; texto como "1.7.104.0" ou "0, 2, 3, 1").</summary>
    public Func<string, string?>? FileVersionReader { get; init; }

    /// <summary>Pasta com os arquivos do ModBridge (nulo = <see cref="GameInstallers.FindBundledMod(string)"/>).</summary>
    public Func<string?>? BundledPayloadLocator { get; init; }

    /// <summary>Pasta com o build do SKSE (nulo = <see cref="GameInstallers.FindBundledSkse(Manifest)"/>).</summary>
    public Func<string?>? BundledSkseLocator { get; init; }

    /// <summary><c>%LOCALAPPDATA%</c> (onde fica <c>o jogo\Plugins.txt</c>).</summary>
    public string? LocalAppDataDirectory { get; init; }

    /// <summary>Pasta Documentos (onde fica <c>My Games\o jogo\*.ini</c>).</summary>
    public string? DocumentsDirectory { get; init; }

    /// <summary>Pastas onde procurar o arquivo oficial do SKSE (nulo = <c>%USERPROFILE%\Downloads</c>).</summary>
    public IReadOnlyList<string>? DownloadDirectories { get; init; }

    /// <summary>Inicia um processo (nulo = <see cref="Process.Start(ProcessStartInfo)"/>). Devolve se iniciou.</summary>
    public Func<ProcessStartInfo, bool>? ProcessStarter { get; init; }

    /// <summary>O jogo está aberto? (nulo = procura o processo <c>o do jogo</c>).</summary>
    public Func<bool>? GameRunning { get; init; }
}

/// <summary>
/// o jogo (Steam, appid 489830; docs/propostas/PLANO-SKYRIM.md §4): acha o jogo nas bibliotecas da Steam,
/// lê a versão do <c>o executável</c> (só a <see cref="SupportedGameVersion"/> é suportada; GOG, Epic e Microsoft Store
/// não), detecta o SKSE64 e, com o aceite do usuário (como o ViGEmBus), instala o SKSE a partir do arquivo oficial ou do
/// build do código-fonte oficial que vem no pacote. Instalar copia os arquivos do ModBridge para a pasta do jogo e ativa o
/// <c>ModBridge.esp</c> no <c>Plugins.txt</c>; tudo vai para um manifesto (<see cref="SkseInstall"/>), e desinstalar
/// remove só o que está nele. Também oferece <c>bAlwaysActive=1</c> e "Abrir com SKSE".
/// </summary>
public sealed class SkseInstaller : IConnectorGame
{
    /// <summary>A versão do jogo para a qual o mod e o SKSE foram feitos: a primeira do conector.</summary>
    public string SupportedGameVersion => Manifest.Versions[0].Label;

    /// <summary>O SKSE que o conector pede.</summary>
    public ConnectorSkse Skse => Manifest.Skse!;

    /// <summary>
    /// Variável de ambiente com a pasta do jogo, na frente da busca na Steam (a mesma do <c>tools/mb-avatar</c>): instalação fora do
    /// padrão ou uma pasta de teste.
    /// </summary>
    private string GameDirectoryEnvironmentVariable => $"MB_{GameId.ToUpperInvariant().Replace('-', '_')}_DIR";

    /// <summary>Carregador do SKSE (abre o jogo com o SKSE).</summary>
    public const string SkseLoader = "skse64_loader.exe";

    /// <summary>DLL do SKSE para a versão suportada.</summary>
    private string SkseRuntimeDll => $"skse64_{SupportedGameVersion.Replace('.', '_')}.dll";

    /// <summary>Página oficial do SKSE.</summary>
    public const string SkseSiteUrl = "https://skse.silverlock.org/";

    /// <summary>Plugin do ModBridge (ativado no <c>Plugins.txt</c>).</summary>
    public const string PluginFile = "ModBridge.esp";

    /// <summary>Id do único alvo de instalação (a pasta do jogo).</summary>
    public const string TargetId = "game";

    // O arquivo oficial é conferido pelo conteúdo: o carregador e a DLL da versão do jogo, com a versão pedida.
    private IEnumerable<string> ArchivePatterns => new[] { ".7z", ".zip" }.Select(e => Path.GetFileNameWithoutExtension(Skse.Archive) + "*" + e);

    private readonly SkseInstallerOptions _options;
    private readonly Func<string, string?> _versionReader;

    /// <summary>Instalador de um conector.</summary>
    /// <param name="manifest">O conector.</param>
    /// <param name="options">Dependências próprias (testes, instalações fora do padrão); nulo = as deste computador.</param>
    public SkseInstaller(ConnectorManifest manifest, SkseInstallerOptions? options = null)
    {
        Manifest = manifest;
        _options = options ?? new SkseInstallerOptions();
        _versionReader = _options.FileVersionReader ?? GameFiles.Version;
    }

    /// <inheritdoc />
    public ConnectorManifest Manifest { get; }

    /// <inheritdoc />
    public string? FindPayload(string folder) => SksePayload.Plan(folder).Count > 0 ? folder : null;

    /// <inheritdoc />
    public string GameId => Manifest.Game;

    /// <inheritdoc />
    public string DisplayName => Manifest.Name;

    /// <inheritdoc />
    public bool HasCoop => Manifest.Coop;

    /// <summary>Mensagem para uma versão do jogo diferente da suportada (roteiro R10).</summary>
    public string UnsupportedVersionMessage(string? version) =>
        $"{DisplayName} {version ?? "(versão desconhecida)"} ainda não suportado (ModBridge suporta {SupportedGameVersion}).";

    // ------------------------------------------------------------------
    // Detecção
    // ------------------------------------------------------------------

    /// <inheritdoc />
    /// <remarks>
    /// <paramref name="gameDirectory"/>, se informado, é a pasta do jogo (com <c>o executável</c>) ou uma biblioteca da
    /// Steam. Sem ele, procura nas bibliotecas da Steam.
    /// </remarks>
    public GameInstallStatus Detect(string? gameDirectory = null) => ToStatus(Inspect(gameDirectory));

    /// <summary>Detecção completa (jogo, loja, versão, SKSE, ModBridge, <c>Plugins.txt</c>, INI, arquivos do pacote).</summary>
    public SkseDetection Inspect(string? gameDirectory = null)
    {
        var game = FindGameDirectory(gameDirectory);
        var pluginsFile = PluginsFilePath;
        var iniFile = CustomIniPath;
        var bundledPayload = Safe(() => _options.BundledPayloadLocator is { } p ? p() : GameInstallers.FindBundledMod(GameId));
        if (bundledPayload is not null && SksePayload.Plan(bundledPayload).Count == 0)
        {
            bundledPayload = null;
        }

        var bundledSkse = Safe(() => _options.BundledSkseLocator is { } s ? s() : GameInstallers.FindBundledSkse(Manifest));
        if (bundledSkse is not null && FindSkseRoot(bundledSkse) is null)
        {
            bundledSkse = null;
        }

        var bundledHasScripts = bundledSkse is not null
                                && Directory.Exists(Path.Combine(FindSkseRoot(bundledSkse)!, "Data", "Scripts"))
                                && Directory.EnumerateFiles(Path.Combine(FindSkseRoot(bundledSkse)!, "Data", "Scripts"), "*.pex").Any();
        var bundledVersion = bundledPayload is null ? null : PayloadVersion(bundledPayload);
        var archives = FindSkseArchives();
        var alwaysActive = IsAlwaysActive();

        if (game is null)
        {
            return new SkseDetection(
                null, null, GameStore.Unknown, SkseState.Missing, null, [], false, false, null, false,
                PluginsTxt.IsActive(pluginsFile, PluginFile), pluginsFile, alwaysActive, iniFile, archives, bundledSkse,
                bundledHasScripts, bundledPayload, bundledVersion, false, SupportedGameVersion);
        }

        var store = DetectStore(game);
        var gameVersion = NormalizeGameVersion(_versionReader(Path.Combine(game, Manifest.Executable)));

        var loader = File.Exists(Path.Combine(game, SkseLoader));
        var runtimeDll = Path.Combine(game, SkseRuntimeDll);
        var others = ListSkseRuntimes(game).Where(v => v != SupportedGameVersion).ToList();
        var skse = !loader ? SkseState.Missing : File.Exists(runtimeDll) ? SkseState.Installed : SkseState.OtherRuntime;
        var skseVersion = skse == SkseState.Installed ? NormalizeSkseVersion(_versionReader(runtimeDll)) : null;

        var manifest = SkseInstall.Load(game);
        var mod = manifest?.Mod;
        bool modInstalled;
        string? installedVersion;
        var outdated = false;
        if (mod is not null)
        {
            modInstalled = mod.Files.Any(f => File.Exists(Path.Combine(game, f.Path)));
            installedVersion = mod.Version;
            if (modInstalled && bundledPayload is not null)
            {
                outdated = IsDifferent(game, mod, bundledPayload);
            }
        }
        else
        {
            // Sem manifesto: arquivos copiados à mão (ou pelo deploy de desenvolvimento).
            var dll = Path.Combine(game, SksePayload.PluginsFolder, SksePayload.PluginDll);
            modInstalled = File.Exists(dll) || File.Exists(Path.Combine(game, "Data", PluginFile));
            installedVersion = File.Exists(dll) ? NormalizeGameVersion(_versionReader(dll)) : null;
        }

        return new SkseDetection(
            game,
            gameVersion,
            store,
            skse,
            skseVersion,
            others,
            manifest?.Skse is not null,
            modInstalled,
            installedVersion,
            mod is not null,
            PluginsTxt.IsActive(pluginsFile, PluginFile),
            pluginsFile,
            alwaysActive,
            iniFile,
            archives,
            bundledSkse,
            bundledHasScripts,
            bundledPayload,
            bundledVersion,
            outdated,
            SupportedGameVersion);
    }

    private GameInstallStatus ToStatus(SkseDetection d)
    {
        if (!d.GameFound)
        {
            return new GameInstallStatus(
                InstallState.NotDetected,
                $"{DisplayName} não encontrado nas bibliotecas da Steam. Instale o jogo pela Steam (appid " +
                $"{Manifest.Steam}) e abra-o uma vez, ou informe a pasta do jogo. Só a versão da Steam é suportada.",
                [],
                $"https://store.steampowered.com/app/{Manifest.Steam}/")
            {
                BundledVersion = d.BundledVersion,
            };
        }

        // Alvo: a pasta do jogo. Só aparece quando dá para instalar ou quando há o que remover.
        var target = new GameInstallTarget(
            TargetId,
            $"{DisplayName} (Steam) {d.GameVersion ?? "?"}",
            Path.Combine(d.GameDirectory!, "Data"),
            d.Skse == SkseState.Installed ? $"SKSE {d.SkseVersion ?? "?"}" : null)
        {
            InstalledModFile = d.ModInstalled ? InstalledMarker(d.GameDirectory!) : null,
            InstalledModVersion = d.ModInstalled ? d.InstalledVersion ?? "instalado" : null,
            GameVersion = d.GameVersion,
        };
        IReadOnlyList<GameInstallTarget> removable = d.ModInstalled ? [target] : [];

        if (d.Store != GameStore.Steam)
        {
            var store = d.Store switch
            {
                GameStore.Gog => "da GOG",
                GameStore.Epic => "da Epic Games Store",
                GameStore.MicrosoftStore => "da Microsoft Store / Game Pass",
                _ => "que não parece ser da Steam (falta o steam_api64.dll)",
            };
            return new GameInstallStatus(
                InstallState.UnsupportedVersion,
                $"{DisplayName} {store} em {d.GameDirectory}: não suportado. O ModBridge usa o SKSE64, que só acompanha a versão " +
                "da Steam (o build para GOG fica atrás e não há SKSE para Epic e Microsoft Store).",
                removable,
                SkseSiteUrl)
            {
                BundledVersion = d.BundledVersion,
                InstalledVersion = d.ModInstalled ? d.InstalledVersion : null,
            };
        }

        if (!d.GameSupported)
        {
            return new GameInstallStatus(
                InstallState.UnsupportedVersion,
                UnsupportedVersionMessage(d.GameVersion) + " Depois de uma atualização da Steam o SKSE e o ModBridge " +
                "precisam de uma versão nova; até lá, nada é instalado e o jogo abre normalmente sem o ModBridge.",
                removable,
                SkseSiteUrl)
            {
                BundledVersion = d.BundledVersion,
                InstalledVersion = d.ModInstalled ? d.InstalledVersion : null,
            };
        }

        if (d.Skse != SkseState.Installed)
        {
            var what = d.Skse == SkseState.Missing
                ? "O SKSE64 (loader de mods do jogo) não está instalado."
                : $"O SKSE64 instalado é para outra versão do jogo ({string.Join(", ", d.OtherSkseRuntimes.DefaultIfEmpty("?"))}).";
            var options = new List<string>();
            if (d.SkseArchives.Count > 0)
            {
                options.Add($"do arquivo oficial achado em {d.SkseArchives[0]}");
            }
            else
            {
                options.Add($"do arquivo oficial {Skse.Archive} (baixe no Nexus e escolha o arquivo)");
            }

            if (d.BundledSkse is not null)
            {
                options.Add($"do build do código-fonte oficial que vem no ModBridge (SKSE {Skse.Version})");
            }

            return new GameInstallStatus(
                InstallState.LoaderMissing,
                $"{what} O ModBridge instala o SKSE {Skse.Version} com o seu aceite, a partir " +
                $"{string.Join(" ou ", options)}.",
                removable,
                Skse.Page)
            {
                BundledVersion = d.BundledVersion,
                InstalledVersion = d.ModInstalled ? d.InstalledVersion : null,
            };
        }

        if (!d.ModInstalled)
        {
            return new GameInstallStatus(
                InstallState.GameFound,
                $"{DisplayName} {d.GameVersion} (Steam) com SKSE {d.SkseVersion ?? "?"} em {d.GameDirectory}. O ModBridge não está " +
                "instalado.",
                [target],
                null)
            {
                BundledVersion = d.BundledVersion,
            };
        }

        var state = d.Outdated ? InstallState.Outdated : InstallState.Installed;
        var message = d.Outdated
            ? $"ModBridge instalado em {d.GameDirectory}, mas diferente do que vem no pacote" +
              $"{(d.BundledVersion is null ? string.Empty : $" ({d.BundledVersion})")}: atualize."
            : $"ModBridge {d.InstalledVersion ?? string.Empty} instalado em {d.GameDirectory}.".Replace("  ", " ", StringComparison.Ordinal);
        if (!d.ModFromManifest)
        {
            message += " (Copiado sem o instalador: remover apaga os arquivos do ModBridge pelo nome.)";
        }

        if (!d.PluginActive)
        {
            message += $" {PluginFile} não está ativo no Plugins.txt: instale de novo para ativar.";
        }

        message += " Abra o jogo pelo SKSE (botão \"Abrir com SKSE\").";
        return new GameInstallStatus(state, message, [target], null)
        {
            InstalledVersion = d.InstalledVersion,
            InstalledPath = target.InstalledModFile,
            BundledVersion = d.BundledVersion,
        };
    }

    // ------------------------------------------------------------------
    // Instalar / remover o ModBridge
    // ------------------------------------------------------------------

    /// <inheritdoc />
    /// <remarks><paramref name="modFile"/> é a pasta com os arquivos do ModBridge (<see cref="SksePayload"/>).</remarks>
    public Task<InstallResult> InstallAsync(GameInstallTarget target, string modFile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Task.Run(() => Install(target, modFile, ct), ct);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Remove só o que o manifesto registra (devolvendo os arquivos substituídos), tira o <c>ModBridge.esp</c> do
    /// <c>Plugins.txt</c> e desfaz o <c>bAlwaysActive</c>. O SKSE instalado pelo ModBridge também sai, a menos que haja
    /// outros plugins do SKSE (de outros mods) na pasta. O save continua carregando (docs/jogos).
    /// </remarks>
    public Task<InstallResult> UninstallAsync(GameInstallTarget target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Task.Run(() => Uninstall(target, ct), ct);
    }

    private InstallResult Install(GameInstallTarget target, string modFile, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var game = GameDirectoryOf(target);
        if (game is null)
        {
            return new InstallResult(false, $"Pasta do jogo não encontrada ({target.ModsDirectory}).", null);
        }

        var d = Inspect(game);
        if (!d.GameSupported)
        {
            return new InstallResult(false, ToStatus(d).Message, null);
        }

        if (d.Skse != SkseState.Installed)
        {
            return new InstallResult(false, "Instale o SKSE64 primeiro (botão \"Instalar SKSE…\"): sem ele o ModBridge não carrega.", null);
        }

        if (string.IsNullOrWhiteSpace(modFile) || !Directory.Exists(modFile))
        {
            return new InstallResult(false, $"Pasta com os arquivos do ModBridge não encontrada: {modFile}", null);
        }

        var plan = SksePayload.Plan(modFile);
        if (plan.Count == 0)
        {
            return new InstallResult(false, $"Nenhum arquivo do ModBridge em {modFile} (esperado Data\\SKSE\\Plugins\\ModBridge.dll...).", null);
        }

        // A escolha "permitir pela área de trabalho remota" fica no ModBridge.toml instalado: o pacote traz false.
        var allowRemote = GetAllowRemoteDesktop(game);
        var manifest = SkseInstall.Load(game) ?? new SkseInstall();
        var previous = (manifest.Mod?.Files ?? [])
            .GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var section = new SkseInstall.ModSection
        {
            Version = PayloadVersion(modFile),
            InstalledAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            Plugins = manifest.Mod?.Plugins ?? [],
        };

        try
        {
            foreach (var item in plan)
            {
                ct.ThrowIfCancellationRequested();
                previous.TryGetValue(item.Relative, out var before);
                section.Files.Add(SkseFiles.CopyIn(game, item.Source, item.Relative, before));

                // Grava a cada arquivo: se algo falhar no meio, desinstalar ainda sabe o que tirar.
                manifest.Mod = Merge(section, previous.Values);
                manifest.Save(game);
            }

            // Arquivos de uma versão anterior que não vêm mais no pacote.
            var removed = 0;
            foreach (var old in previous.Values.Where(o => plan.All(p => !p.Relative.Equals(o.Path, StringComparison.OrdinalIgnoreCase))))
            {
                SkseFiles.RemoveInstalled(game, old);
                removed++;
            }

            var pluginsFile = PluginsFilePath;
            foreach (var plugin in plan.Where(p => SksePayload.IsGamePlugin(p.Relative)).Select(p => Path.GetFileName(p.Relative)))
            {
                PluginsTxt.Activate(pluginsFile, plugin);
                if (!section.Plugins.Contains(plugin, StringComparer.OrdinalIgnoreCase))
                {
                    section.Plugins.Add(plugin);
                }
            }

            manifest.Mod = section;
            manifest.Save(game);
            if (allowRemote)
            {
                WriteAllowRemoteDesktop(game, true);
            }

            var msg = $"ModBridge {section.Version ?? string.Empty} instalado em {game} ({plan.Count} arquivo(s))".Replace("  ", " ", StringComparison.Ordinal);
            if (removed > 0)
            {
                msg += $"; {removed} arquivo(s) antigo(s) removido(s)";
            }

            msg += section.Plugins.Count > 0 ? $"; {string.Join(", ", section.Plugins)} ativado no Plugins.txt." : ".";
            msg += " Abra o jogo pelo SKSE (botão \"Abrir com SKSE\").";
            return new InstallResult(true, msg, Path.Combine(game, plan[0].Relative));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new InstallResult(
                false,
                $"Não foi possível instalar em {game}: {ex.Message} Feche o jogo e tente de novo (o que já foi copiado " +
                "está no manifesto: \"Remover\" desfaz).",
                null);
        }
    }

    /// <summary>O jogo desta pasta está aberto agora? (nulo = o que <see cref="Inspect"/> acha).</summary>
    public bool IsGameRunning(string? gameDirectory = null)
    {
        if (_options.GameRunning is { } custom)
        {
            return custom();
        }

        var game = FindGameDirectory(gameDirectory);
        var running = false;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Manifest.Executable)))
        {
            using (process)
            {
                running |= game is null || !IsFromAnotherFolder(process, game);
            }
        }

        return running;
    }

    /// <summary>O processo é de outra instalação? Na dúvida (sem acesso ao processo), não.</summary>
    private static bool IsFromAnotherFolder(Process process, string game)
    {
        try
        {
            return process.MainModule?.FileName is { } file
                   && !string.Equals(Path.GetDirectoryName(file), game, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>A pasta com a descrição do plugin que recebe os avatares; nula = o mod não os aceita, ou o conector não está neste computador.</summary>
    public string? AvatarPlugin => Skse.Avatars is { } folder && Manifest.Source.Length > 0 && Path.Combine(Manifest.Source, folder) is var plugin && Directory.Exists(plugin) ? plugin : null;

    /// <summary>Os registros que o mod deixa na pasta do jogo em Documentos, para o relatório de diagnóstico.</summary>
    public IEnumerable<(string Name, string Path)> Logs =>
    [
        ($"{GameId}-plugin.log", Path.Combine(IniDirectory, "SKSE", "ModBridge.log")),
        ($"{GameId}-link.log", Path.Combine(IniDirectory, "SKSE", "ModBridge.shim.log")),
    ];

    /// <summary>
    /// Copia os avatares e objetos do usuário (<paramref name="dataRoot"/>: <c>meshes</c> e <c>textures</c>, no formato da pasta <c>Data</c>) e o
    /// <c>ModBridge.esp</c> que os inclui, por cima de um ModBridge já instalado. Recusa com o jogo aberto. O que for tirado da
    /// lista sai da pasta do jogo; um <c>*.physics.json</c> ao lado de um .nif que continua é mantido.
    /// </summary>
    public Task<InstallResult> InstallAvatarsAsync(string dataRoot, string espFile, string? gameDirectory = null, CancellationToken ct = default) =>
        Task.Run(() => InstallAvatars(dataRoot, espFile, gameDirectory, ct), ct);

    private InstallResult InstallAvatars(string dataRoot, string espFile, string? gameDirectory, CancellationToken ct)
    {
        var d = Inspect(gameDirectory);
        if (d.GameDirectory is not { } game)
        {
            return new InstallResult(false, $"{DisplayName} não encontrado.", null);
        }

        if (!d.ModInstalled)
        {
            return new InstallResult(false, "O ModBridge ainda não está instalado no jogo: instale-o em \"Jogos e mods\" e envie de novo.", null);
        }

        if (IsGameRunning(game))
        {
            return new InstallResult(false, "O jogo está aberto e segura os arquivos do mod: feche o jogo e clique em \"Copiar para o jogo\".", null);
        }

        const string EspRelative = @"Data\" + PluginFile;
        var manifest = SkseInstall.Load(game) ?? new SkseInstall();
        var previous = (manifest.Avatars?.Files ?? []).ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var plan = SksePayload.Plan(dataRoot).Where(p => p.Relative.Contains(@"\modbridge\avatar\", StringComparison.OrdinalIgnoreCase)
                                                               || p.Relative.Contains(@"\modbridge\objeto\", StringComparison.OrdinalIgnoreCase)).ToList();
        var section = new SkseInstall.ModSection { InstalledAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) };
        try
        {
            foreach (var (source, relative) in plan)
            {
                ct.ThrowIfCancellationRequested();
                section.Files.Add(SkseFiles.CopyIn(game, source, relative, previous.GetValueOrDefault(relative)));
                manifest.Avatars = Merge(section, previous.Values);
                manifest.Save(game);
            }

            // O .esp do pacote continua registrado em Mod (com o hash do pacote): a troca não conta como instalação desatualizada.
            var espEntry = previous.GetValueOrDefault(EspRelative)
                           ?? manifest.Mod?.Files.FirstOrDefault(f => f.Path.Equals(EspRelative, StringComparison.OrdinalIgnoreCase));
            var copied = SkseFiles.CopyIn(game, espFile, EspRelative, espEntry);
            if (manifest.Mod is null)
            {
                section.Files.Add(copied);
            }

            var kept = section.Files.Select(f => Path.GetDirectoryName(f.Path)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var old in previous.Values.Where(o => section.Files.All(f => !f.Path.Equals(o.Path, StringComparison.OrdinalIgnoreCase))
                                                           && !o.Path.Equals(EspRelative, StringComparison.OrdinalIgnoreCase)))
            {
                if (old.Path.EndsWith(".physics.json", StringComparison.OrdinalIgnoreCase) && kept.Contains(Path.GetDirectoryName(old.Path)!))
                {
                    section.Files.Add(old);
                    continue;
                }

                SkseFiles.RemoveInstalled(game, old);
            }

            manifest.Avatars = section.Files.Count > 0 ? section : null;
            manifest.Save(game);
            return new InstallResult(true, $"Avatares e objetos copiados para {game} ({plan.Count} arquivo(s)) e {PluginFile} atualizado.", Path.Combine(game, EspRelative));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new InstallResult(false, $"Não foi possível copiar os avatares e objetos para {game}: {ex.Message}", null);
        }
    }

    private static SkseInstall.ModSection Merge(SkseInstall.ModSection current, IEnumerable<SkseInstall.FileEntry> previous)
    {
        // Durante a instalação: os arquivos novos + os antigos ainda não substituídos (para não perder a cópia do original).
        var merged = new SkseInstall.ModSection
        {
            Version = current.Version,
            InstalledAt = current.InstalledAt,
            Plugins = current.Plugins,
            Files = [.. current.Files],
        };
        foreach (var old in previous)
        {
            if (!merged.Files.Any(f => f.Path.Equals(old.Path, StringComparison.OrdinalIgnoreCase)))
            {
                merged.Files.Add(old);
            }
        }

        return merged;
    }

    private InstallResult Uninstall(GameInstallTarget target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var game = GameDirectoryOf(target);
        if (game is null)
        {
            return new InstallResult(false, $"Pasta do jogo não encontrada ({target.ModsDirectory}).", null);
        }

        var manifest = SkseInstall.Load(game);
        var notes = new List<string>();
        var removedFiles = 0;
        try
        {
            // 0. Avatares do usuário (os originais continuam na pasta de dados do ModBridge).
            if (manifest?.Avatars is { } avatars)
            {
                foreach (var file in avatars.Files)
                {
                    if (SkseFiles.RemoveInstalled(game, file))
                    {
                        removedFiles++;
                    }
                }

                manifest.Avatars = null;
                manifest.Save(game);
            }

            // 1. Arquivos do ModBridge.
            var plugins = new List<string> { PluginFile };
            if (manifest?.Mod is { } mod)
            {
                foreach (var file in mod.Files)
                {
                    ct.ThrowIfCancellationRequested();
                    if (SkseFiles.RemoveInstalled(game, file))
                    {
                        removedFiles++;
                    }
                }

                plugins.AddRange(mod.Plugins);
                manifest.Mod = null;
                manifest.Save(game);
            }
            else
            {
                // Sem manifesto (copiado à mão / deploy de desenvolvimento): só os nomes que são do ModBridge.
                foreach (var path in SksePayload.KnownInstalledFiles(game))
                {
                    File.Delete(path);
                    SkseFiles.DeleteEmptyDirectories(Path.GetDirectoryName(path)!, Path.Combine(game, "Data"));
                    removedFiles++;
                }
            }

            foreach (var plugin in plugins.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (PluginsTxt.Remove(PluginsFilePath, plugin))
                {
                    notes.Add($"{plugin} desativado no Plugins.txt");
                }
            }

            // 2. bAlwaysActive gravado pelo ModBridge.
            if (manifest?.Ini is { } ini)
            {
                GameIni.Set(ini.File, "General", "bAlwaysActive", ini.Previous);
                manifest.Ini = null;
                manifest.Save(game);
                notes.Add("bAlwaysActive desfeito");
            }

            // 3. SKSE instalado pelo ModBridge, se nenhum outro mod depender dele.
            if (manifest?.Skse is { } skse)
            {
                var others = OtherSksePlugins(game);
                if (others.Count == 0)
                {
                    foreach (var file in skse.Files)
                    {
                        SkseFiles.RemoveInstalled(game, file);
                    }

                    manifest.Skse = null;
                    manifest.Save(game);
                    notes.Add($"SKSE {skse.Version ?? string.Empty} instalado pelo ModBridge removido".Replace("  ", " ", StringComparison.Ordinal));
                }
                else
                {
                    notes.Add($"o SKSE ficou (usado por outros mods: {string.Join(", ", others.Take(3))})");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new InstallResult(false, $"Não foi possível remover de {game}: {ex.Message} Feche o jogo e tente de novo.", null);
        }

        var message = removedFiles == 0 && notes.Count == 0
            ? $"Nada do ModBridge em {game}."
            : $"ModBridge removido de {game} ({removedFiles} arquivo(s)){(notes.Count > 0 ? "; " + string.Join("; ", notes) : string.Empty)}. " +
              "Os saves continuam carregando sem o mod.";
        return new InstallResult(true, message, null);
    }

    // ------------------------------------------------------------------
    // SKSE
    // ------------------------------------------------------------------

    /// <summary>
    /// Instala o SKSE64 <see cref="Skse.Version"/> na pasta do jogo (o aceite do usuário é pedido antes, no
    /// Studio). <paramref name="archivePath"/>: o <c>.7z</c>/<c>.zip</c> oficial ou a pasta já extraída (com
    /// <see cref="SkseSource.Archive"/>). Copia o loader, a DLL e <c>Data\</c> (scripts Papyrus do SKSE), guardando cópia
    /// do que for substituído, e registra no manifesto.
    /// </summary>
    public Task<InstallResult> InstallSkseAsync(SkseSource source, string? archivePath, string? gameDirectory = null, CancellationToken ct = default) =>
        Task.Run(() => InstallSkse(source, archivePath, gameDirectory, ct), ct);

    private InstallResult InstallSkse(SkseSource source, string? archivePath, string? gameDirectory, CancellationToken ct)
    {
        var d = Inspect(gameDirectory);
        if (!d.GameSupported)
        {
            return new InstallResult(false, ToStatus(d).Message, null);
        }

        var game = d.GameDirectory!;
        string? temp = null;
        try
        {
            string? from;
            string origin;
            if (source == SkseSource.Bundled)
            {
                from = d.BundledSkse;
                origin = "build do código-fonte oficial";
                if (from is null)
                {
                    return new InstallResult(false, "O build do SKSE não veio neste pacote (em desenvolvimento: scripts/fetch-deps.ps1).", null);
                }
            }
            else
            {
                origin = "arquivo oficial";
                if (string.IsNullOrWhiteSpace(archivePath))
                {
                    archivePath = d.SkseArchives.FirstOrDefault();
                }

                if (string.IsNullOrWhiteSpace(archivePath) || (!File.Exists(archivePath) && !Directory.Exists(archivePath)))
                {
                    return new InstallResult(false, $"Arquivo do SKSE não encontrado: {archivePath ?? Skse.Archive}. Baixe {Skse.Archive} em {Skse.Page}.", null);
                }

                if (Directory.Exists(archivePath))
                {
                    from = archivePath;
                }
                else
                {
                    temp = Path.Combine(Path.GetTempPath(), $"modbridge-skse-{Guid.NewGuid():N}");
                    var error = SkseFiles.Extract(archivePath, temp);
                    if (error is not null)
                    {
                        return new InstallResult(false, error, null);
                    }

                    from = temp;
                }
            }

            ct.ThrowIfCancellationRequested();
            var root = FindSkseRoot(from);
            if (root is null)
            {
                return new InstallResult(false, $"{SkseLoader} não está em {archivePath ?? from}: não parece ser o SKSE64.", null);
            }

            var dll = Path.Combine(root, SkseRuntimeDll);
            if (!File.Exists(dll))
            {
                var runtimes = ListSkseRuntimes(root);
                return new InstallResult(
                    false,
                    $"Esse SKSE é para outra versão do jogo ({(runtimes.Count > 0 ? string.Join(", ", runtimes) : "?")}); o " +
                    $"ModBridge precisa do SKSE {Skse.Version} para o jogo {SupportedGameVersion} ({Skse.Archive}).",
                    null);
            }

            var version = NormalizeSkseVersion(_versionReader(dll));
            if (version is not null && VersionText.Compare(version, Skse.Version) < 0)
            {
                return new InstallResult(false, $"Esse SKSE é a versão {version}; o ModBridge precisa da {Skse.Version} ({Skse.Archive}).", null);
            }

            var files = new List<(string Source, string Relative)>
            {
                (Path.Combine(root, SkseLoader), SkseLoader),
                (dll, SkseRuntimeDll),
            };
            var data = Path.Combine(root, "Data");
            if (Directory.Exists(data))
            {
                foreach (var file in Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories))
                {
                    files.Add((file, Path.Combine("Data", Path.GetRelativePath(data, file))));
                }
            }

            var manifest = SkseInstall.Load(game) ?? new SkseInstall();
            var previous = (manifest.Skse?.Files ?? [])
                .GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var section = new SkseInstall.SkseSection
            {
                Version = version ?? Skse.Version,
                Source = source == SkseSource.Bundled ? "bundled" : "archive",
                InstalledAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            };
            foreach (var (src, relative) in files)
            {
                ct.ThrowIfCancellationRequested();
                previous.TryGetValue(relative, out var before);
                section.Files.Add(SkseFiles.CopyIn(game, src, relative, before));
                manifest.Skse = section;
                manifest.Save(game);
            }

            var message = $"SKSE {section.Version} instalado em {game} ({origin}, {files.Count} arquivo(s)).";
            if (!Directory.Exists(data))
            {
                // TODO(fase-8, skyrim): o build do pacote sem Creation Kit sai sem os .pex do SKSE; decidir se o pacote
                // passa a exigir os scripts (o CI não tem o Creation Kit).
                message += " Atenção: sem os scripts Papyrus do SKSE (Data\\Scripts). Partes do ModBridge que dependem deles " +
                           $"não funcionam; prefira o arquivo oficial {Skse.Archive}.";
            }

            return new InstallResult(true, message, Path.Combine(game, SkseLoader));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new InstallResult(false, $"Não foi possível instalar o SKSE em {game}: {ex.Message} Feche o jogo e tente de novo.", null);
        }
        finally
        {
            if (temp is not null)
            {
                try
                {
                    Directory.Delete(temp, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    // ------------------------------------------------------------------
    // bAlwaysActive e "Abrir com SKSE"
    // ------------------------------------------------------------------

    /// <summary>
    /// Liga ou desliga <c>bAlwaysActive=1</c> (seção <c>[General]</c>): o jogo continua rodando sem foco, o que é
    /// necessário com o Studio na frente. Grava no <c>Custom.ini</c> (Documentos\My Games\o jogo):
    /// o jogo lê o <c>ini do jogo</c> e depois o <c>Custom.ini</c>, que sobrepõe o primeiro e nunca é reescrito pelo
    /// launcher nem pelo jogo (o <c>ini do jogo</c> volta ao padrão quando o launcher restaura as configurações). O valor
    /// anterior fica no manifesto e é devolvido ao desinstalar.
    /// </summary>
    public Task<InstallResult> SetAlwaysActiveAsync(bool enabled, string? gameDirectory = null, CancellationToken ct = default) =>
        Task.Run(() => SetAlwaysActive(enabled, gameDirectory), ct);

    private InstallResult SetAlwaysActive(bool enabled, string? gameDirectory)
    {
        var game = FindGameDirectory(gameDirectory);
        if (game is null)
        {
            return new InstallResult(false, $"{DisplayName} não encontrado.", null);
        }

        var file = CustomIniPath;
        try
        {
            var manifest = SkseInstall.Load(game) ?? new SkseInstall();
            if (enabled)
            {
                manifest.Ini ??= new SkseInstall.IniSection { File = file, Previous = GameIni.Get(file, "General", "bAlwaysActive") };
                GameIni.Set(file, "General", "bAlwaysActive", "1");
            }
            else
            {
                // Volta ao que era antes do ModBridge; sem registro, grava 0 (o jogo.ini pode ter 1).
                var restore = manifest.Ini is { } ini ? ini.Previous : "0";
                if (restore == "1")
                {
                    restore = "0";
                }

                GameIni.Set(file, "General", "bAlwaysActive", restore);
                manifest.Ini = null;
            }

            manifest.Save(game);
            return new InstallResult(
                true,
                enabled
                    ? $"bAlwaysActive=1 gravado em {file}: o jogo continua rodando sem foco."
                    : $"bAlwaysActive desligado em {file}: o jogo pausa quando perde o foco.",
                file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new InstallResult(false, $"Não foi possível gravar {file}: {ex.Message}", null);
        }
    }

    // ------------------------------------------------------------------
    // Área de Trabalho Remota ([game] allow_remote_desktop no ModBridge.toml)
    // ------------------------------------------------------------------

    /// <summary>Esta sessão do Windows é de Área de Trabalho Remota? (o jogo recusa abrir nela)</summary>
    public static bool IsRemoteSession()
    {
        try
        {
            return GetSystemMetrics(SmRemoteSession) != 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// <c>allow_remote_desktop</c> do <c>ModBridge.toml</c> instalado (<c>[game]</c>; o nome antigo em <c>[dev]</c> ainda vale).
    /// Falso sem o arquivo.
    /// </summary>
    public bool GetAllowRemoteDesktop(string? gameDirectory = null)
    {
        var game = FindGameDirectory(gameDirectory);
        if (game is null)
        {
            return false;
        }

        var toml = Path.Combine(game, SksePayload.PluginsFolder, SksePayload.PluginToml);
        var value = GameIni.Get(toml, "game", RemoteDesktopKey) ?? GameIni.Get(toml, "dev", RemoteDesktopKey);
        value = value?.Split('#')[0].Trim().Trim('"');
        return value is "true" or "1";
    }

    /// <summary>
    /// Liga ou desliga <c>[game] allow_remote_desktop</c> no <c>ModBridge.toml</c> instalado: com <c>true</c> o jogo abre também
    /// numa sessão de Área de Trabalho Remota. Atualizar o mod mantém a escolha (<see cref="InstallAsync"/>). Recusa com o jogo
    /// aberto (o plugin lê o arquivo ao carregar).
    /// </summary>
    public Task<InstallResult> SetAllowRemoteDesktopAsync(bool enabled, string? gameDirectory = null, CancellationToken ct = default) =>
        Task.Run(() => SetAllowRemoteDesktop(enabled, gameDirectory), ct);

    private InstallResult SetAllowRemoteDesktop(bool enabled, string? gameDirectory)
    {
        var game = FindGameDirectory(gameDirectory);
        if (game is null)
        {
            return new InstallResult(false, $"{DisplayName} não encontrado.", null);
        }

        var toml = Path.Combine(game, SksePayload.PluginsFolder, SksePayload.PluginToml);
        if (!File.Exists(toml))
        {
            return new InstallResult(false, "O ModBridge ainda não está instalado no jogo: a escolha vale ao instalar.", null);
        }

        try
        {
            WriteAllowRemoteDesktop(game, enabled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new InstallResult(false, $"Não foi possível gravar {toml}: {ex.Message}", null);
        }

        var running = IsGameRunning(game) ? " Vale na próxima vez que o jogo abrir." : string.Empty;
        return new InstallResult(
            true,
            (enabled
                ? "O jogo vai abrir também pela Área de Trabalho Remota."
                : "O jogo volta a recusar a Área de Trabalho Remota (padrão do jogo).") + running,
            toml);
    }

    /// <summary>Grava a chave em <c>[game]</c> e tira o nome antigo de <c>[dev]</c> (que a chave nova sobrepõe de todo jeito).</summary>
    private static void WriteAllowRemoteDesktop(string game, bool enabled)
    {
        var toml = Path.Combine(game, SksePayload.PluginsFolder, SksePayload.PluginToml);
        GameIni.Set(toml, "dev", RemoteDesktopKey, null);
        GameIni.Set(toml, "game", RemoteDesktopKey, enabled ? "true" : "false");
    }

    private const string RemoteDesktopKey = "allow_remote_desktop";
    private const int SmRemoteSession = 0x1000;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    /// <summary>Abre o jogo pelo <c>skse64_loader.exe</c> (na pasta do jogo), o único jeito de carregar o ModBridge.</summary>
    public InstallResult Launch()
    {
        var d = Inspect();
        if (!d.GameFound)
        {
            return new InstallResult(false, $"{DisplayName} não encontrado.", null);
        }

        if (!d.CanLaunch)
        {
            return new InstallResult(false, d.GameSupported ? "O SKSE64 não está instalado: instale-o primeiro." : ToStatus(d).Message, null);
        }

        var loader = Path.Combine(d.GameDirectory!, SkseLoader);
        var psi = new ProcessStartInfo(loader) { WorkingDirectory = d.GameDirectory!, UseShellExecute = false };
        try
        {
            var started = _options.ProcessStarter is { } start ? start(psi) : StartProcess(psi);
            return started
                ? new InstallResult(true, $"Abrindo o {DisplayName} pelo SKSE…" + (d.ModInstalled ? string.Empty : " (o ModBridge não está instalado)"), loader)
                : new InstallResult(false, $"Não foi possível iniciar {loader}.", null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new InstallResult(false, $"Não foi possível iniciar {loader}: {ex.Message}", null);
        }
    }

    private static bool StartProcess(ProcessStartInfo psi)
    {
        using var process = Process.Start(psi);
        return process is not null;
    }

    // ------------------------------------------------------------------
    // Localização
    // ------------------------------------------------------------------

    /// <summary><c>%LOCALAPPDATA%\o jogo\Plugins.txt</c>.</summary>
    public string PluginsFilePath => Path.Combine(
        _options.LocalAppDataDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Skse.UserFolder,
        "Plugins.txt");

    /// <summary>Pasta dos INI: <c>Documentos\My Games\o jogo</c>.</summary>
    public string IniDirectory => Path.Combine(
        _options.DocumentsDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "My Games",
        Skse.UserFolder);

    /// <summary>Onde o instalador grava o <c>bAlwaysActive</c> (veja <see cref="SetAlwaysActiveAsync"/>).</summary>
    public string CustomIniPath => Path.Combine(IniDirectory, Skse.Ini + "Custom.ini");

    private bool IsAlwaysActive()
    {
        var value = GameIni.Get(CustomIniPath, "General", "bAlwaysActive")
                    ?? GameIni.Get(Path.Combine(IniDirectory, Skse.Ini + ".ini"), "General", "bAlwaysActive");
        return value == "1";
    }

    /// <summary>Pasta do jogo: a informada (pasta do jogo ou biblioteca da Steam) ou a achada nas bibliotecas da Steam.</summary>
    private string? FindGameDirectory(string? gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) && _options.SteamDirectoryLocator is null)
        {
            gameDirectory = Environment.GetEnvironmentVariable(GameDirectoryEnvironmentVariable);
        }

        if (!string.IsNullOrWhiteSpace(gameDirectory))
        {
            var dir = GameFiles.Normalize(gameDirectory);
            if (dir is null)
            {
                return null;
            }

            foreach (var candidate in new[]
                     {
                         dir,
                         Path.Combine(dir, "steamapps", "common", Manifest.Folder),
                         Path.Combine(dir, "common", Manifest.Folder),
                     })
            {
                if (File.Exists(Path.Combine(candidate, Manifest.Executable)))
                {
                    return candidate;
                }
            }

            return null;
        }

        string? steam;
        try
        {
            steam = _options.SteamDirectoryLocator is { } locate ? locate() : SteamLibraries.FindSteam();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }

        return SteamGame.Find(steam is null ? null : GameFiles.Normalize(steam), Manifest.Steam, Manifest.Folder, dir => File.Exists(Path.Combine(dir, Manifest.Executable)));
    }

    /// <summary>Loja pelos arquivos que cada uma deixa na pasta do jogo.</summary>
    internal static GameStore DetectStore(string game)
    {
        bool Has(string name) => File.Exists(Path.Combine(game, name)) || Directory.Exists(Path.Combine(game, name));

        if (Has("appxmanifest.xml") || Has("MicrosoftGame.config")
            || game.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)
            || game.Contains(@"\XboxGames\", StringComparison.OrdinalIgnoreCase))
        {
            return GameStore.MicrosoftStore;
        }

        if (Has("Galaxy64.dll") || SafeAny(() => Directory.EnumerateFiles(game, "goggame-*.info")))
        {
            return GameStore.Gog;
        }

        if (Has(".egstore") || Has("EOSSDK-Win64-Shipping.dll"))
        {
            return GameStore.Epic;
        }

        return Has("steam_api64.dll") ? GameStore.Steam : GameStore.Unknown;
    }

    /// <summary>Versões do jogo dos <c>skse64_1_X_Y.dll</c> de uma pasta (ex.: <c>skse64_1_6_1170.dll</c> → 1.6.1170).</summary>
    internal static IReadOnlyList<string> ListSkseRuntimes(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateFiles(directory, "skse64_1_*.dll")
                .Select(f => Path.GetFileNameWithoutExtension(f)["skse64_".Length..].Replace('_', '.'))
                .Where(v => VersionText.TryParseNumbers(v, out _))
                .OrderByDescending(v => v, Comparer<string>.Create(VersionText.Compare))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Pasta (a própria ou uma subpasta até 3 níveis) com o <c>skse64_loader.exe</c>, ou nulo.</summary>
    internal static string? FindSkseRoot(string directory)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((directory, 0));
        while (queue.Count > 0)
        {
            var (dir, depth) = queue.Dequeue();
            if (!Directory.Exists(dir))
            {
                continue;
            }

            if (File.Exists(Path.Combine(dir, SkseLoader)))
            {
                return dir;
            }

            if (depth >= 3)
            {
                continue;
            }

            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir).Where(s => !Path.GetFileName(s).Equals("src", StringComparison.OrdinalIgnoreCase)))
                {
                    queue.Enqueue((sub, depth + 1));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return null;
    }

    /// <summary>Arquivos oficiais do SKSE (<c>skse64_2_03_01*.7z</c>) nas pastas de download, o mais novo primeiro.</summary>
    private IReadOnlyList<string> FindSkseArchives()
    {
        var dirs = _options.DownloadDirectories
                   ?? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")];
        var found = new List<FileInfo>();
        foreach (var dir in dirs.Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d)))
        {
            foreach (var pattern in ArchivePatterns)
            {
                try
                {
                    found.AddRange(new DirectoryInfo(dir).EnumerateFiles(pattern));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        return found.OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.FullName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Outros plugins do SKSE (DLLs que não são do ModBridge) em <c>Data\SKSE\Plugins</c>.</summary>
    private static IReadOnlyList<string> OtherSksePlugins(string game)
    {
        var dir = Path.Combine(game, SksePayload.PluginsFolder);
        if (!Directory.Exists(dir))
        {
            return [];
        }

        return Directory.EnumerateFiles(dir, "*.dll")
            .Select(Path.GetFileName)
            .Where(n => !string.Equals(n, SksePayload.PluginDll, StringComparison.OrdinalIgnoreCase))
            .Select(n => n!)
            .ToList();
    }

    private bool IsDifferent(string game, SkseInstall.ModSection mod, string payload)
    {
        var plan = SksePayload.Plan(payload);
        if (plan.Count != mod.Files.Count)
        {
            return true;
        }

        foreach (var item in plan)
        {
            var entry = mod.Files.FirstOrDefault(f => f.Path.Equals(item.Relative, StringComparison.OrdinalIgnoreCase));
            if (entry?.Sha256 is null || !File.Exists(Path.Combine(game, entry.Path)))
            {
                return true;
            }

            try
            {
                if (!string.Equals(GameFiles.Sha256(item.Source), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>Versão do <c>ModBridge.dll</c> da pasta de arquivos, se houver.</summary>
    private string? PayloadVersion(string payload)
    {
        var dll = SksePayload.Plan(payload)
            .FirstOrDefault(p => Path.GetFileName(p.Relative).Equals(SksePayload.PluginDll, StringComparison.OrdinalIgnoreCase));
        return string.IsNullOrEmpty(dll.Source) ? null : NormalizeGameVersion(_versionReader(dll.Source));
    }

    private static string InstalledMarker(string game)
    {
        var dll = Path.Combine(game, SksePayload.PluginsFolder, SksePayload.PluginDll);
        return File.Exists(dll) ? dll : Path.Combine(game, "Data", PluginFile);
    }

    private string? GameDirectoryOf(GameInstallTarget target)
    {
        var data = GameFiles.Normalize(target.ModsDirectory);
        var game = data is null ? null : Path.GetDirectoryName(data);
        return game is not null && File.Exists(Path.Combine(game, Manifest.Executable)) ? game : null;
    }

    /// <summary>"1.7.104.0" → "1.7.104" (três primeiras partes numéricas).</summary>
    internal static string? NormalizeGameVersion(string? raw)
    {
        var parts = ParseVersionParts(raw);
        return parts.Count == 0 ? null : string.Join('.', parts.Take(3));
    }

    /// <summary>
    /// Versão do SKSE a partir do recurso de versão da DLL: o SKSE grava "0, 2, 3, 1" (0, maior, menor, beta) → "2.3.1".
    /// </summary>
    internal static string? NormalizeSkseVersion(string? raw)
    {
        var parts = ParseVersionParts(raw);
        if (parts.Count == 0)
        {
            return null;
        }

        if (parts.Count == 4 && parts[0] == 0)
        {
            parts = parts.Skip(1).ToList();
        }

        return string.Join('.', parts.Take(3));
    }

    private static List<int> ParseVersionParts(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var result = new List<int>();
        foreach (var piece in raw.Split(['.', ',', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(piece, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                break;
            }

            result.Add(n);
        }

        return result;
    }

    private static string? Safe(Func<string?> f)
    {
        try
        {
            return f();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static bool SafeAny(Func<IEnumerable<string>> f)
    {
        try
        {
            return f().Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>
/// Arquivos do ModBridge para o jogo (pasta <c>games/&lt;jogo&gt;/dist/</c> no desenvolvimento, <c>mod/</c> no pacote).
/// Layout preferido: o da pasta do jogo (<c>Data\SKSE\Plugins\ModBridge.dll</c>, <c>ModBridge.toml</c>,
/// <c>Data\Scripts\MB_*.pex</c>, <c>Data\ModBridge.esp</c>, <c>Data\Meshes\ModBridge\...</c>, <c>Data\Textures\ModBridge\...</c>).
/// Também aceita os arquivos soltos na raiz (DLL/toml → <c>Data\SKSE\Plugins</c>, <c>.pex</c> → <c>Data\Scripts</c>,
/// <c>.esp/.esl/.esm/.bsa</c> → <c>Data</c>; pastas <c>Meshes</c>, <c>Textures</c>, <c>Scripts</c>, <c>Interface</c> →
/// <c>Data\...</c>). A subpasta <c>skse/</c> (build do SKSE no pacote) e arquivos do SKSE nunca entram.
/// </summary>
internal static class SksePayload
{
    /// <summary>Pasta dos plugins do SKSE, relativa à pasta do jogo.</summary>
    public const string PluginsFolder = @"Data\SKSE\Plugins";

    /// <summary>DLL do plugin do ModBridge.</summary>
    public const string PluginDll = "ModBridge.dll";

    /// <summary>Configuração do plugin, ao lado da DLL.</summary>
    public const string PluginToml = "ModBridge.toml";

    private static readonly string[] s_dataFolders = ["Meshes", "Textures", "Scripts", "Interface", "Sound"];
    private static readonly string[] s_gamePluginExtensions = [".esp", ".esl", ".esm"];

    /// <summary>(arquivo de origem, destino relativo à pasta do jogo), em ordem estável.</summary>
    public static IReadOnlyList<(string Source, string Relative)> Plan(string root)
    {
        var plan = new List<(string Source, string Relative)>();
        if (!Directory.Exists(root))
        {
            return plan;
        }

        try
        {
            var data = Path.Combine(root, "Data");
            if (Directory.Exists(data))
            {
                foreach (var file in Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories))
                {
                    plan.Add((file, Path.Combine("Data", Path.GetRelativePath(data, file))));
                }
            }

            foreach (var file in Directory.EnumerateFiles(root))
            {
                var name = Path.GetFileName(file);
                var ext = Path.GetExtension(name).ToLowerInvariant();
                string? folder = ext switch
                {
                    ".dll" or ".toml" when name.StartsWith("ModBridge", StringComparison.OrdinalIgnoreCase) => PluginsFolder,
                    ".pex" => @"Data\Scripts",
                    ".esp" or ".esl" or ".esm" or ".bsa" => "Data",
                    _ => null,
                };
                if (folder is not null)
                {
                    plan.Add((file, Path.Combine(folder, name)));
                }
            }

            foreach (var sub in s_dataFolders)
            {
                var dir = Path.Combine(root, sub);
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    plan.Add((file, Path.Combine("Data", sub, Path.GetRelativePath(dir, file))));
                }
            }

            // Desenvolvimento: a saída do mb-avatar fica em dist/avatar/{meshes,textures}; no pacote, o publish.ps1 já a leva
            // para Data. Só o que o jogo lê: as prévias (.png) e os trechos do ESP ficam de fora.
            foreach (var (sub, target) in new[] { ("meshes", "Meshes"), ("textures", "Textures") })
            {
                var dir = Path.Combine(root, "avatar", sub);
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    if (file.EndsWith(".nif", StringComparison.OrdinalIgnoreCase)
                        || file.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)
                        || file.EndsWith(".physics.json", StringComparison.OrdinalIgnoreCase)
                        || file.EndsWith(".mouth.json", StringComparison.OrdinalIgnoreCase)) // a boca que mexe com a voz
                    {
                        plan.Add((file, Path.Combine("Data", target, Path.GetRelativePath(dir, file))));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return plan
            .Where(p => !IsExcluded(p.Relative))
            .GroupBy(p => p.Relative, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(p => p.Relative, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary><c>.esp/.esl/.esm</c> direto em <c>Data\</c> (vai para o <c>Plugins.txt</c>)?</summary>
    public static bool IsGamePlugin(string relative) =>
        string.Equals(Path.GetDirectoryName(relative), "Data", StringComparison.OrdinalIgnoreCase)
        && s_gamePluginExtensions.Contains(Path.GetExtension(relative), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Arquivos do ModBridge achados pelo nome (instalação sem manifesto): <c>Data\SKSE\Plugins\ModBridge.*</c>,
    /// <c>Data\Scripts\MB_*.pex</c>, <c>Data\ModBridge.esp</c> e as pastas <c>Meshes\ModBridge</c>/<c>Textures\ModBridge</c>.
    /// </summary>
    public static IReadOnlyList<string> KnownInstalledFiles(string game)
    {
        var result = new List<string>();
        void AddFiles(string dir, string pattern, SearchOption option = SearchOption.TopDirectoryOnly)
        {
            if (Directory.Exists(dir))
            {
                result.AddRange(Directory.EnumerateFiles(dir, pattern, option));
            }
        }

        AddFiles(Path.Combine(game, PluginsFolder), "ModBridge.*");
        AddFiles(Path.Combine(game, "Data", "Scripts"), "MB_*.pex");
        AddFiles(Path.Combine(game, "Data", "Scripts", "Source"), "MB_*.psc");
        AddFiles(Path.Combine(game, "Data"), "ModBridge.es?");
        AddFiles(Path.Combine(game, "Data", "Meshes", "ModBridge"), "*", SearchOption.AllDirectories);
        AddFiles(Path.Combine(game, "Data", "Textures", "ModBridge"), "*", SearchOption.AllDirectories);
        return result;
    }

    private static bool IsExcluded(string relative)
    {
        var name = Path.GetFileName(relative);
        return name.StartsWith("skse64_", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
               || relative.StartsWith(SkseInstall.Folder, StringComparison.OrdinalIgnoreCase);
    }
}
