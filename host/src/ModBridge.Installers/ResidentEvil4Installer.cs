namespace ModBridge.Installers;

/// <summary>Resident Evil 4 de 2005 (a versão de 32 bits da Steam): câmera e controles modernos, DLSS e quadros gerados.</summary>
public sealed class ResidentEvil4Installer(DllGameInstallerOptions? options) : DllGameInstaller(options)
{
    /// <summary>Id do jogo. O remake é outro jogo.</summary>
    public const string Id = "re4-2005";

    /// <summary>O programa de 64 bits que faz o DLSS e os quadros gerados (<c>bridge/crates/mb-image-host</c>).</summary>
    public const string ImageProgram = "modbridge-imagem.exe";

    /// <summary>
    /// Data da compilação e tamanho na memória da versão conhecida. O executável diz sempre "1.0.0". Tem de acompanhar o <c>KNOWN</c> da DLL.
    /// </summary>
    private const string KnownStamp = "5A6192E5-137D000";

    /// <summary>Instalador padrão.</summary>
    public ResidentEvil4Installer()
        : this(null)
    {
    }

    /// <inheritdoc />
    public override string GameId => Id;

    /// <inheritdoc />
    public override string DisplayName => "Resident Evil 4 (2005)";

    /// <inheritdoc />
    public override bool HasCoop => true;

    /// <inheritdoc />
    protected override string AppId => "254700";

    /// <inheritdoc />
    protected override string SteamInstallDir => "Resident Evil 4";

    /// <inheritdoc />
    protected override string Bin => "Bin32";

    /// <inheritdoc />
    public override string Executable => "bio4.exe";

    /// <inheritdoc />
    protected override string Proxy => "dinput8.dll";

    /// <summary>De <c>bridge/adapters/re4-2005/dll</c>.</summary>
    protected override string Mod => "modbridge_re4_2005.dll";

    /// <inheritdoc />
    protected override IReadOnlyList<string> Programs => [ImageProgram];

    /// <inheritdoc />
    public override string KnownVersion => "1.1.0";

    /// <inheritdoc />
    protected override string SavePattern => "*.sav";

    /// <inheritdoc />
    protected override string LogName => "modbridge-re4-2005.log";

    /// <inheritdoc />
    public override string Notice =>
        "Com o mod, a câmera fica livre sobre o ombro e Leon anda para onde você aponta, no teclado e mouse ou no controle. "
        + "Os saves e as opções de jogar com o mod ficam numa pasta do ModBridge. Na primeira vez ela recebe uma cópia dos seus, e os seus não são mais tocados.";

    /// <inheritdoc />
    public override IReadOnlyList<GameChoice> Choices { get; } =
    [
        new("controls", "Controles", "Modernos: câmera livre, mira andando, faca rápida e desvio. Clássicos: como no jogo. Vale ao abrir o jogo de novo",
            [new("modern", "Modernos"), new("classic", "Clássicos")]),
        new("foes", "Inimigos adaptados", "Com os controles modernos, eles chegam mais depressa e esperam menos entre os ataques. A vida e o dano não mudam. Vale ao abrir o jogo de novo",
            [new("adapted", "Ligados"), new("original", "Como no jogo")]),
        new("pickup", "Pegar itens", "Direto: munição, granadas, ervas e dinheiro entram sem abrir a tela do item. Pede os controles modernos. Vale ao abrir o jogo de novo",
            [new("direct", "Direto"), new("original", "Como no jogo")]),
        new("aim", "Mirar", string.Empty, [new("hold", "Segurando o botão"), new("tap", "Com um toque")], Group: Commands),
        new("mouse", "Velocidade do mouse", string.Empty, Speeds, Group: Commands),
        new("stick", "Velocidade do analógico", string.Empty, Speeds, Group: Commands),
        new("vertical", "Olhar para cima e para baixo", string.Empty, [new("normal", "Normal"), new("inverted", "Invertido")], Group: Commands),
        GameChoice.ForKey("key_knife", "Faca", 'F', Commands),
        GameChoice.ForKey("key_dodge", "Desviar", 0x20, Commands),
        GameChoice.ForKey("key_grenade", "Granada", 'G', Commands),
        GameChoice.ForKey("key_last", "Arma anterior", 'Q', Commands),
        GameChoice.ForKey("key_side", "Trocar o ombro da câmera", 0x04, Commands),
    ];

    private const string Commands = "Comandos (valem ao abrir o jogo de novo)";

    private static IReadOnlyList<GameChoiceOption> Speeds => [new("100", "Normal"), .. new[] { "40", "60", "80", "125", "150", "200", "300" }.Select(v => new GameChoiceOption(v, v + "%"))];

    /// <summary>O jogo procura os arquivos dele a partir da pasta de cima.</summary>
    protected override string WorkingDirectory(string game) => game;

    /// <inheritdoc />
    protected override string? ReadVersion(string exe)
    {
        var stamp = ExecutableStamp.Read(exe);
        return stamp == KnownStamp ? KnownVersion : stamp;
    }
}
