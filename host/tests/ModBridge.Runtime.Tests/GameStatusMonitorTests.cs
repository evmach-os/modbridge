using ModBridge.Installers;
using ModBridge.Protocol.V1;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>Junção instalação + sessões do <see cref="GameStatusMonitor"/> (lógica pura, sem bridge).</summary>
public sealed class GameStatusMonitorTests
{
    private static readonly DateTimeOffset s_t0 = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);

    private static InstallSnapshot Minecraft(InstallState state, string? version = null, string? path = null) =>
        new("minecraft", "Minecraft", new GameInstallStatus(state, "msg", [], null)
        {
            InstalledVersion = version,
            InstalledPath = path,
        });

    private static InstallSnapshot ComingSoon(string id, string name) =>
        new(id, name, new GameInstallStatus(InstallState.NotSupportedYet, "em breve", [], null));

    private static SessionSnapshot Session(string id, string game, string? version, DateTimeOffset? since, params string[] sides) =>
        new(id, game, version, sides, since);

    [Fact]
    public void ModInstalled_GameClosed()
    {
        var list = GameStatusMonitor.Compute([Minecraft(InstallState.Installed, "0.1.0", @"C:\mods\modbridge-0.1.0.jar")], [], null);

        var s = Assert.Single(list);
        Assert.Equal(GameLinkState.ModInstalled, s.State);
        Assert.True(s.ModInstalled);
        Assert.Equal("0.1.0", s.ModVersion);
        Assert.Equal(@"C:\mods\modbridge-0.1.0.jar", s.InstalledPath);
        Assert.False(s.Connected);
        Assert.Null(s.SessionId);
        Assert.Empty(s.Sides);
        Assert.Equal("Minecraft: mod instalado, jogo fechado", s.Summary);
    }

    [Fact]
    public void ModNotInstalled_Summaries()
    {
        Assert.Equal(
            "Minecraft: mod não instalado",
            Assert.Single(GameStatusMonitor.Compute([Minecraft(InstallState.GameFound)], [], null)).Summary);
        Assert.Equal(
            "Minecraft: mod não instalado (falta o Fabric Loader)",
            Assert.Single(GameStatusMonitor.Compute([Minecraft(InstallState.LoaderMissing)], [], null)).Summary);
        Assert.Equal(
            "Minecraft: jogo não encontrado",
            Assert.Single(GameStatusMonitor.Compute([Minecraft(InstallState.NotDetected)], [], null)).Summary);

        var bg3 = Assert.Single(GameStatusMonitor.Compute([ComingSoon("bg3", "Baldur's Gate 3")], [], null));
        Assert.Equal(GameLinkState.ModNotInstalled, bg3.State);
        Assert.Equal("Baldur's Gate 3: ainda não suportado (em breve)", bg3.Summary);
    }

    [Fact]
    public void Outdated_CountsAsInstalled()
    {
        var s = Assert.Single(GameStatusMonitor.Compute([Minecraft(InstallState.Outdated, "0.0.9")], [], null));

        Assert.Equal(GameLinkState.ModInstalled, s.State);
        Assert.True(s.ModInstalled);
        Assert.Equal("Minecraft: mod instalado 0.0.9 (desatualizado), jogo fechado", s.Summary);
    }

    [Fact]
    public void Connected_BothSides_ScriptsRunning()
    {
        var sessions = new[] { Session("minecraft-1", "minecraft", "26.4.1", s_t0, "client", "server") };

        var s = Assert.Single(GameStatusMonitor.Compute(
            [Minecraft(InstallState.Installed, "0.1.0")],
            sessions,
            id => id == "minecraft-1"));

        Assert.Equal(GameLinkState.ScriptsRunning, s.State);
        Assert.True(s.Connected);
        Assert.True(s.ScriptsRunning);
        Assert.Equal("minecraft-1", s.SessionId);
        Assert.Equal("26.4.1", s.GameVersion);
        Assert.Equal(new[] { "client", "server" }, s.Sides.ToArray());
        Assert.Equal(s_t0, s.ConnectedSince!.Value);
        Assert.Equal("Minecraft 26.4.1: conectado (cliente + servidor) — scripts rodando", s.Summary);
    }

    [Fact]
    public void Connected_ClientOnly_NoScripts_EvenWithoutModOnDisk()
    {
        var sessions = new[] { Session("minecraft-1", "Minecraft", "26.4.1", s_t0, "client") };

        var s = Assert.Single(GameStatusMonitor.Compute([Minecraft(InstallState.GameFound)], sessions, _ => false));

        Assert.Equal(GameLinkState.Connected, s.State);
        Assert.False(s.ModInstalled); // disco não achou, mas o mod está rodando (pasta fora do padrão)
        Assert.False(s.ScriptsRunning);
        Assert.Equal("Minecraft 26.4.1: conectado (cliente)", s.Summary);
    }

    [Fact]
    public void Connected_BothSideValue_ShowsClientPlusServer()
    {
        var s = Assert.Single(GameStatusMonitor.Compute(
            [Minecraft(InstallState.Installed)],
            [Session("minecraft-1", "minecraft", null, null, "both")],
            null));

        Assert.Equal("Minecraft: conectado (cliente + servidor)", s.Summary);
    }

    [Fact]
    public void SessionsWithoutInstaller_AreReported()
    {
        var list = GameStatusMonitor.Compute(
            [Minecraft(InstallState.NotDetected), ComingSoon("bg3", "Baldur's Gate 3")],
            [Session("mock-1", "mock", "0.1.0", s_t0), Session("zz-1", "zzgame", null, null)],
            id => id == "mock-1");

        Assert.Equal(new[] { "minecraft", "bg3", "mock", "zzgame" }, list.Select(s => s.GameId).ToArray());
        var mock = list[2];
        Assert.Equal("Mock (simulado)", mock.DisplayName);
        Assert.Equal(GameLinkState.ScriptsRunning, mock.State);
        Assert.False(mock.ModInstalled);
        Assert.Equal("Mock (simulado) 0.1.0: conectado — scripts rodando", mock.Summary);
        Assert.Equal("zzgame: conectado", list[3].Summary);
    }

    [Fact]
    public void SeveralSessions_PrefersTheOneRunningScripts_ThenTheOldest()
    {
        var sessions = new[]
        {
            Session("minecraft-2", "minecraft", "26.4.1", s_t0.AddMinutes(5)),
            Session("minecraft-1", "minecraft", "26.4.1", s_t0),
        };

        Assert.Equal(
            "minecraft-1",
            Assert.Single(GameStatusMonitor.Compute([Minecraft(InstallState.Installed)], sessions, null)).SessionId);
        Assert.Equal(
            "minecraft-2",
            Assert.Single(GameStatusMonitor.Compute([Minecraft(InstallState.Installed)], sessions, id => id == "minecraft-2")).SessionId);
    }

    [Fact]
    public void ThrowingScriptsCallback_IsTreatedAsNotRunning()
    {
        var s = Assert.Single(GameStatusMonitor.Compute(
            [Minecraft(InstallState.Installed)],
            [Session("minecraft-1", "minecraft", "26.4.1", s_t0)],
            _ => throw new InvalidOperationException("boom")));

        Assert.Equal(GameLinkState.Connected, s.State);
    }

    [Fact]
    public void Diff_ReportsConnectDisconnectAndSessionSwap()
    {
        var installs = new[] { Minecraft(InstallState.Installed) };
        var none = GameStatusMonitor.Compute(installs, [], null);
        var one = GameStatusMonitor.Compute(installs, [Session("minecraft-1", "minecraft", "26.4.1", s_t0), Session("mock-1", "mock", null, s_t0)], null);
        var swapped = GameStatusMonitor.Compute(installs, [Session("minecraft-2", "minecraft", "26.4.1", s_t0.AddMinutes(1))], null);

        var (c1, d1) = GameStatusMonitor.Diff(none, one);
        Assert.Equal(new[] { "minecraft", "mock" }, c1.Select(s => s.GameId).ToArray());
        Assert.Empty(d1);

        var (c2, d2) = GameStatusMonitor.Diff(one, swapped);
        Assert.Equal("minecraft-2", Assert.Single(c2).SessionId);
        Assert.Equal(new[] { "minecraft-1", "mock-1" }, d2.Select(s => s.SessionId).ToArray());

        var (c3, d3) = GameStatusMonitor.Diff(swapped, none);
        Assert.Empty(c3);
        Assert.Equal("minecraft-2", Assert.Single(d3).SessionId);

        var (c4, d4) = GameStatusMonitor.Diff(one, one);
        Assert.Empty(c4);
        Assert.Empty(d4);
    }

    [Fact]
    public void SameList_ComparesSidesByContent()
    {
        var a = GameStatusMonitor.Compute([Minecraft(InstallState.Installed)], [Session("m-1", "minecraft", "26.4.1", s_t0, "client")], null);
        var b = GameStatusMonitor.Compute([Minecraft(InstallState.Installed)], [Session("m-1", "minecraft", "26.4.1", s_t0, "client")], null);
        var c = GameStatusMonitor.Compute([Minecraft(InstallState.Installed)], [Session("m-1", "minecraft", "26.4.1", s_t0, "client", "server")], null);

        Assert.True(GameStatusMonitor.SameList(a, b));
        Assert.False(GameStatusMonitor.SameList(a, c));
    }

    [Fact]
    public void SessionSnapshot_FromProtocol()
    {
        var info = new SessionInfo
        {
            Id = "minecraft-1",
            Game = "minecraft",
            GameVersion = "26.4.1",
            ConnectedAtMs = s_t0.ToUnixTimeMilliseconds(),
        };
        info.Sides.Add(Side.Server);
        info.Sides.Add(Side.Client);
        info.Sides.Add(Side.Client);

        var snap = SessionSnapshot.From(info);

        Assert.Equal("minecraft-1", snap.Id);
        Assert.Equal("26.4.1", snap.GameVersion);
        Assert.Equal(s_t0, snap.ConnectedSince!.Value);
        Assert.Equal(new[] { "client", "server" }, snap.Sides.ToArray());
        Assert.Equal(new[] { "both" }, GameStatusMonitor.SidesOf([Side.Both, Side.Unspecified]).ToArray());
        Assert.Null(SessionSnapshot.From(new SessionInfo { Id = "x", Game = "mock" }).ConnectedSince);
    }

    [Fact]
    public async Task Monitor_WithoutBridge_ReportsInstallOnly_AndNeverThrows()
    {
        var installer = new FakeInstaller("minecraft", "Minecraft", InstallState.Installed, "0.1.0");
        await using var monitor = new GameStatusMonitor(
            new GameStatusMonitorOptions
            {
                ControlAddress = $"pipe://modbridge-test-ausente-{Guid.NewGuid():N}",
                PollInterval = TimeSpan.FromMilliseconds(200),
            },
            () => [installer]);
        IReadOnlyList<GameStatus>? changed = null;
        monitor.Changed += (_, list) => changed = list;

        await monitor.StartAsync(TestUtil.Ct);

        var s = Assert.Single(monitor.Current);
        Assert.Equal(GameLinkState.ModInstalled, s.State);
        Assert.Equal("Minecraft: mod instalado, jogo fechado", s.Summary);
        Assert.NotNull(changed);
        Assert.Equal(1, installer.DetectCalls);

        installer.State = InstallState.GameFound;
        await monitor.RefreshAsync(TestUtil.Ct);
        Assert.Equal(GameLinkState.ModNotInstalled, Assert.Single(monitor.Current).State);
        Assert.Equal(2, installer.DetectCalls);

        await monitor.StopAsync(TestUtil.Ct);
    }

    /// <summary>Instalador falso com estado mutável.</summary>
    private sealed class FakeInstaller(string gameId, string displayName, InstallState state, string? version) : IGameModInstaller
    {
        private int _detectCalls;

        public string GameId => gameId;

        public string DisplayName => displayName;

        public InstallState State { get; set; } = state;

        public int DetectCalls => Volatile.Read(ref _detectCalls);

        public GameInstallStatus Detect(string? gameDirectory = null)
        {
            Interlocked.Increment(ref _detectCalls);
            return new GameInstallStatus(State, "falso", [], null) { InstalledVersion = version };
        }

        public Task<InstallResult> InstallAsync(GameInstallTarget target, string modFile, CancellationToken ct = default) =>
            Task.FromResult(new InstallResult(true, "ok", modFile));

        public Task<InstallResult> UninstallAsync(GameInstallTarget target, CancellationToken ct = default) =>
            Task.FromResult(new InstallResult(true, "ok", null));
    }
}
