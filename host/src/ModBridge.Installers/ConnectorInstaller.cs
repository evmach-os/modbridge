namespace ModBridge.Installers;

/// <summary>Um jogo que chega por conector: tudo o que o <see cref="DllGameInstaller"/> precisa saber dele vem do manifesto.</summary>
public sealed class ConnectorInstaller(ConnectorManifest manifest, DllGameInstallerOptions? options = null) : DllGameInstaller(options), IConnectorGame
{
    /// <summary>O manifesto, já conferido.</summary>
    public ConnectorManifest Manifest { get; } = manifest;

    /// <inheritdoc />
    public override string GameId => Manifest.Game;

    /// <inheritdoc />
    public string? FindPayload(string folder) => Plan(folder).Count > 0 ? folder : null;

    /// <inheritdoc />
    protected override string WorkingDirectory(string game) => Manifest.StartsAtRoot ? game : base.WorkingDirectory(game);

    /// <inheritdoc />
    protected override string PackageVersion => Manifest.Version;

    /// <inheritdoc />
    public override string DisplayName => Manifest.Name;

    /// <inheritdoc />
    public override bool HasCoop => Manifest.Coop;

    /// <inheritdoc />
    public override bool HasVr => Manifest.Vr;

    /// <inheritdoc />
    public override bool VrInProgress => Manifest.VrInProgress;

    /// <inheritdoc />
    protected override string AppId => Manifest.Steam;

    /// <inheritdoc />
    protected override string SteamInstallDir => Manifest.Folder;

    /// <inheritdoc />
    protected override string Bin => Manifest.To;

    /// <inheritdoc />
    public override string Executable => Manifest.Executable;

    /// <inheritdoc />
    protected override string Proxy => Manifest.Proxy;

    /// <inheritdoc />
    protected override string Mod => Manifest.Mod;

    /// <inheritdoc />
    protected override IReadOnlyList<string> Programs => Manifest.Programs;

    /// <inheritdoc />
    public override string KnownVersion => Manifest.Versions[0].Label;

    /// <inheritdoc />
    protected override string SavePattern => Manifest.SavePattern;

    /// <inheritdoc />
    public override string Notice => Manifest.Notice;

    /// <inheritdoc />
    public override bool AsksBeforeInstall => Manifest.AsksBeforeInstall;

    /// <inheritdoc />
    protected override string? NoticeTitle => Manifest.NoticeTitle;

    /// <inheritdoc />
    protected override string InstalledText => Manifest.InstalledText ?? base.InstalledText;

    /// <inheritdoc />
    protected override string RemovedText => Manifest.RemovedText ?? base.RemovedText;

    /// <inheritdoc />
    protected override string? KeptText => Manifest.KeptText;

    /// <inheritdoc />
    protected override bool ShowsBodyItems => Manifest.ShowsBodyItems;

    /// <inheritdoc/>
    protected override bool PalmByLook => Manifest.PalmByLook;

    /// <inheritdoc />
    public override bool VrOneEye => Manifest.VrOneEye;

    /// <inheritdoc />
    public override bool HasVrStart => Manifest.VrStart;

    /// <inheritdoc />
    public override bool GameDlss => Manifest.GameDlss;

    /// <inheritdoc />
    protected override bool OnlySteam => Manifest.OnlySteam;

    /// <inheritdoc />
    protected override ConnectorLaunch? VrLaunch => Manifest.Launch;

    /// <inheritdoc />
    protected override ConnectorBuild? Build => Manifest.Build;

    /// <inheritdoc />
    protected override IReadOnlyList<KnownMod> KnownMods => Manifest.Mods;

    /// <inheritdoc />
    public override GameScreen Screen => Manifest.Screen;

    /// <inheritdoc />
    public override IReadOnlyList<GameChoice> Choices => Manifest.Choices;

    /// <inheritdoc />
    /// <remarks>Com um carimbo no manifesto, ele decide; uma versão desconhecida aparece pelo carimbo.</remarks>
    protected override string? ReadVersion(string exe)
    {
        if (Manifest.Versions.All(v => v.Stamp is null))
        {
            return base.ReadVersion(exe);
        }

        var stamp = ExecutableStamp.Read(exe);
        return Manifest.Versions.FirstOrDefault(v => v.Stamp is not null && v.Stamp == stamp)?.Label ?? stamp;
    }

    /// <inheritdoc />
    public override string? KnownAs(string? version) => version is null ? null
        : Manifest.Versions.FirstOrDefault(v => v.Stamp is null ? VersionText.Compare(version, v.File ?? v.Label) == 0 : version == v.Label)?.Label;
}
