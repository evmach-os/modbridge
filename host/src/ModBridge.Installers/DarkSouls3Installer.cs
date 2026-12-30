namespace ModBridge.Installers;

/// <summary>
/// Dark Souls III. Com o mod instalado o jogo fica sem internet: no online, qualquer arquivo a mais pode custar a conta.
/// </summary>
public sealed class DarkSouls3Installer(DllGameInstallerOptions? options) : DllGameInstaller(options)
{
    /// <summary>Id do jogo.</summary>
    public const string Id = "darksouls3";

    /// <summary>Executável, em <c>Game</c>.</summary>
    public const string GameExecutable = "DarkSoulsIII.exe";

    /// <summary>Versão conhecida. Tem de acompanhar o <c>KNOWN_VERSIONS</c> da DLL.</summary>
    public const string SupportedGameVersion = "1.15.2";

    /// <summary>Instalador padrão.</summary>
    public DarkSouls3Installer()
        : this(null)
    {
    }

    /// <inheritdoc />
    public override string GameId => Id;

    /// <inheritdoc />
    public override string DisplayName => "Dark Souls III";

    /// <inheritdoc />
    public override bool HasCoop => true;

    /// <inheritdoc />
    public override IReadOnlyList<GameChoice> Choices { get; } =
    [
        new("friend_life", "Vida dos amigos na tela", "Em cima da cabeça, o nome e a barra acompanham o corpo do amigo, também atrás de paredes. Vale na hora, com o jogo aberto",
            [new("corner", "No canto"), new("both", "No canto e em cima da cabeça"), new("head", "Só em cima da cabeça")]),
    ];

    /// <inheritdoc />
    protected override string AppId => "374320";

    /// <inheritdoc />
    protected override string SteamInstallDir => "DARK SOULS III";

    /// <inheritdoc />
    protected override string Bin => "Game";

    /// <inheritdoc />
    public override string Executable => GameExecutable;

    /// <inheritdoc />
    protected override string Proxy => "dinput8.dll";

    /// <summary>De <c>bridge/adapters/darksouls3/dll</c>.</summary>
    protected override string Mod => "modbridge_darksouls3.dll";

    /// <inheritdoc />
    public override string KnownVersion => SupportedGameVersion;

    /// <inheritdoc />
    protected override string SavePattern => "*.sl2";

    /// <inheritdoc />
    protected override string LogName => "modbridge-darksouls3.log";

    /// <inheritdoc />
    public override bool AsksBeforeInstall => true;

    /// <inheritdoc />
    protected override string NoticeTitle => "Dark Souls III offline";

    /// <inheritdoc />
    public override string Notice =>
        "Com o mod instalado, o Dark Souls III joga só offline: o ModBridge fecha a internet para ele, porque mods no online podem banir a conta. "
        + "Para voltar ao online, remova o mod. "
        + "Os saves de jogar com o mod ficam numa pasta do ModBridge. Na primeira vez ela recebe uma cópia dos seus, e os seus não são mais tocados.";

    /// <inheritdoc />
    protected override string InstalledText => "Instalado. O jogo fica só offline.";

    /// <inheritdoc />
    protected override string RemovedText => "O jogo volta a acessar a internet e a usar o seu save normal.";

    /// <inheritdoc />
    protected override string KeptText => "Antes de jogar online, confira a pasta do jogo.";
}
