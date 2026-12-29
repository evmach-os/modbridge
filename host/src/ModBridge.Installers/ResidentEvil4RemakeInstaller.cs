namespace ModBridge.Installers;

/// <summary>Resident Evil 4, o remake: VR ou monitor, com DLSS, quadros gerados e baixa latência.</summary>
public sealed class ResidentEvil4RemakeInstaller(DllGameInstallerOptions? options) : DllGameInstaller(options)
{
    /// <summary>Id do jogo. O de 2005 é <see cref="ResidentEvil4Installer.Id"/>.</summary>
    public const string Id = "re4";

    /// <summary>Data da compilação e tamanho na memória da versão conhecida. Tem de acompanhar o <c>KNOWN</c> da DLL.</summary>
    private const string KnownStamp = "69A8F652-E405000";

    /// <summary>Instalador padrão.</summary>
    public ResidentEvil4RemakeInstaller()
        : this(null)
    {
    }

    /// <inheritdoc />
    public override string GameId => Id;

    /// <inheritdoc />
    public override string DisplayName => "Resident Evil 4 (remake)";

    /// <inheritdoc />
    public override bool HasCoop => true;

    /// <inheritdoc />
    protected override string AppId => "2050650";

    /// <inheritdoc />
    protected override string SteamInstallDir => "RESIDENT EVIL 4  BIOHAZARD RE4";

    /// <summary>O executável fica na própria pasta do jogo.</summary>
    protected override string Bin => string.Empty;

    /// <inheritdoc />
    public override string Executable => "re4.exe";

    /// <inheritdoc />
    protected override string Proxy => "dinput8.dll";

    /// <summary>De <c>bridge/adapters/re4/dll</c>.</summary>
    protected override string Mod => "modbridge_re4.dll";

    /// <summary>O número da compilação na Steam.</summary>
    public override string KnownVersion => "22377325";

    /// <inheritdoc />
    protected override string SavePattern => "*.bin";

    /// <inheritdoc />
    protected override string LogName => "modbridge-re4.log";

    /// <inheritdoc />
    public override bool HasVr => true;

    /// <inheritdoc />
    public override IReadOnlyList<GameChoice> Choices { get; } =
    [
        new("scenes", "Cenas do jogo em VR", "Em volta de você: a cena acontece em 3D, e você olha para onde quiser. Vale ao abrir o jogo de novo",
            [new("3d", "Em volta de você"), new("screen", "Numa tela parada")]),
        new("laser", "Laser na arma, em VR", "Desligado, você mira pela alça e pela massa da arma. O laser comprado no jogo aparece de qualquer jeito",
            [new("false", "Desligado"), new("true", "Ligado")], Section: "comfort"),
    ];

    /// <inheritdoc />
    public override string Notice =>
        "Com o mod, você joga em VR ou no monitor. Os saves de jogar com o mod ficam numa pasta do ModBridge, fora da nuvem da Steam. "
        + "Na primeira vez ela recebe uma cópia dos seus, e os seus não são mais tocados.";

    /// <inheritdoc />
    protected override string? ReadVersion(string exe)
    {
        var stamp = ExecutableStamp.Read(exe);
        return stamp == KnownStamp ? KnownVersion : stamp;
    }
}
