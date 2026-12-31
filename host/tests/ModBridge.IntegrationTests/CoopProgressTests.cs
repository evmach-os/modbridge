using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ModBridge.Coop;
using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Runtime;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// O progresso dividido de ponta a ponta (CONTRACTS §26.8): dois bridges de verdade, cada um com o jogo simulado, e a sala em
/// 127.0.0.1. Quem joga é <c>/mb progress</c>; os saves são de mentira.
/// </summary>
public sealed class CoopProgressTests
{
    private const string Door = "mock:door:cellar";
    private const string Lever = "mock:lever:bridge";
    private const string Boss = "mock:boss:giant";
    private const string Scene = "mock:scene:crypt";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TwoPlayers_ShareDoorsAndBosses_EachInTheirOwnSave()
    {
        await using var ana = new Side("Ana");
        await using var bia = new Side("Bia");
        await ana.OpenAsync();
        await bia.OpenAsync();
        await bia.DoAsync(Door); // de antes da sala: continua só dela

        var room = await ana.Session.Client.Coop.HostAsync(
            new CoopHostRequest { Session = ana.Session.Id, PlayerName = "Ana", Port = FreeUdpPort(), Address = "127.0.0.1", MaxPlayers = 2 }, Ct);
        await using var host = ana.Play(room);
        host.Changed += () =>
        {
            foreach (var ask in host.View.JoinAsks)
            {
                _ = host.ApproveAsync(ask.Peer, true, CancellationToken.None);
            }
        };
        host.Start();
        await using var guest = bia.Play(await bia.Session.Client.Coop.JoinAsync(
            new CoopJoinRequest { Session = bia.Session.Id, PlayerName = "Bia", Invite = room.Invite }, Ct));
        guest.Start();
        await UntilAsync("as duas na sala", () => Task.FromResult(host.View.Players.Count == 2 && host.View.Players.All(p => p.Connected)), host, guest);
        await UntilAsync("os dois mundos lidos", () => Task.FromResult(host.View.Progress!.Ready && guest.View.Progress!.Ready), host, guest);

        // O chefe da Bia cai no mundo da Ana; a alavanca da Ana, no da Bia.
        await bia.DoAsync(Boss);
        await UntilAsync("o chefe no save da Ana", async () => await ana.StateAsync(Boss) == 1, host, guest);
        await ana.DoAsync($"{Lever} 2");
        await UntilAsync("a alavanca no save da Bia", async () => await bia.StateAsync(Lever) == 2, host, guest);
        Assert.Equal(0u, await ana.StateAsync(Door));

        await UntilAsync("o resumo", () => Task.FromResult(host.View.Progress!.Items.Count == 2 && guest.View.Progress!.Items.Count == 2), host, guest);
        Assert.Equal([(Lever, "Ana", ProgressResult.Sent), (Boss, "Bia", ProgressResult.Applied)], host.View.Progress!.Items.Select(i => (i.Key, i.By, i.Result)));
        Assert.Equal([(Lever, "Ana", ProgressResult.Applied), (Boss, "Bia", ProgressResult.Sent)], guest.View.Progress!.Items.Select(i => (i.Key, i.By, i.Result)));
        Assert.Single(SaveBackups.List(ana.Copies));
        Assert.Single(SaveBackups.List(bia.Copies));

        // Fora da sala, cada um volta a ser só de si.
        await guest.LeaveAsync();
        await ana.DoAsync("mock:shortcut:tower");
        await Task.Delay(500, Ct);
        Assert.Equal(0u, await bia.StateAsync("mock:shortcut:tower"));
    }

    [Fact]
    public async Task TwoWorlds_ShareACampaign_AndTheSceneWaitsForThePlace()
    {
        await using var ana = new Side("Ana");
        await using var bia = new Side("Bia");
        await ana.OpenAsync();
        await bia.OpenAsync();
        var room = await ana.Session.Client.Coop.HostAsync(
            new CoopHostRequest { Session = ana.Session.Id, PlayerName = "Ana", Port = FreeUdpPort(), Address = "127.0.0.1", MaxPlayers = 2 }, Ct);
        await using var host = ana.Play(room, new CoopOptions { ShareKarma = true });
        host.Changed += () => host.View.JoinAsks.ToList().ForEach(ask => _ = host.ApproveAsync(ask.Peer, true, CancellationToken.None));
        host.Start();
        await using var guest = bia.Play(await bia.Session.Client.Coop.JoinAsync(
            new CoopJoinRequest { Session = bia.Session.Id, PlayerName = "Bia", Invite = room.Invite }, Ct));
        guest.Start();
        await UntilAsync("os dois mundos comparados", () => Task.FromResult(host.View.Progress!.Ready && guest.View.Progress is { Ready: true, Comparison: not null } && guest.View.Options.ShareKarma), host, guest);
        await UntilAsync("o karma da sala", () => Task.FromResult(guest.View.Progress!.Values.Count == 1), host, guest);

        await bia.DoAsync("away");
        Assert.True((await bia.LineAsync(Scene)) is { Together: true, IsReady: false });
        await ana.DoAsync(Scene);
        await ana.DoAsync("mock:story 3");
        await UntilAsync("a história no save da Bia", async () => await bia.StateAsync("mock:story") == 3, host, guest);
        await Task.Delay(1500, Ct);
        Assert.Equal(0u, await bia.StateAsync(Scene)); // o lugar não carregou no dela
        await bia.DoAsync("there");
        await UntilAsync("a cena no save da Bia", async () => await bia.StateAsync(Scene) == 1, host, guest);

        await bia.DoAsync("mock:choice:giant spare");
        await bia.DoAsync("mock:karma -5");
        await UntilAsync("a escolha e o karma no save da Ana",
            async () => (await ana.LineAsync("mock:choice:giant")).Choice == "spare" && (await ana.LineAsync("mock:karma")).Value == -5, host, guest);
        await ana.DoAsync("mock:party ana=dead");
        await UntilAsync("o grupo no save da Bia", async () => (await bia.LineAsync("mock:party")).Members.Single().State == "dead", host, guest);
        await Task.Delay(1500, Ct);
        Assert.Equal((-5, -5), ((await ana.LineAsync("mock:karma")).Value, (await bia.LineAsync("mock:karma")).Value));
    }

    /// <summary>"Todos prontos": quem chega primeiro espera, e a cena começa nos dois.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoWorlds_ASceneBeginsWhenBothArrive(bool hostFirst)
    {
        await using var ana = new Side("Ana");
        await using var bia = new Side("Bia");
        await ana.OpenAsync();
        await bia.OpenAsync();
        var room = await ana.Session.Client.Coop.HostAsync(
            new CoopHostRequest { Session = ana.Session.Id, PlayerName = "Ana", Port = FreeUdpPort(), Address = "127.0.0.1", MaxPlayers = 2 }, Ct);
        await using var host = ana.Play(room);
        host.Changed += () => host.View.JoinAsks.ToList().ForEach(ask => _ = host.ApproveAsync(ask.Peer, true, CancellationToken.None));
        host.Start();
        await using var guest = bia.Play(await bia.Session.Client.Coop.JoinAsync(
            new CoopJoinRequest { Session = bia.Session.Id, PlayerName = "Bia", Invite = room.Invite }, Ct));
        guest.Start();
        await UntilAsync("os dois mundos lidos", () => Task.FromResult(host.View.Progress!.Ready && guest.View.Progress is { Ready: true, Comparison: not null }), host, guest);

        var (first, second) = hostFirst ? (ana, bia) : (bia, ana);
        await first.DoAsync("reach");
        await UntilAsync("a sala espera", () => Task.FromResult(host.View.Progress!.Together is [{ Missing.Count: 1 }]), host, guest);
        await Task.Delay(1500, Ct);
        Assert.Equal((0u, 0u), (await ana.StateAsync(Scene), await bia.StateAsync(Scene)));
        await second.DoAsync("reach");
        await UntilAsync("a cena nos dois", async () => await ana.StateAsync(Scene) == 1 && await bia.StateAsync(Scene) == 1, host, guest);
        await UntilAsync("ninguém mais espera", () => Task.FromResult(host.View.Progress!.Together.Count == 0), host, guest);
    }

    [Fact]
    public async Task AnInvite_GoesOutByTheGame_AndIsTakenOnce()
    {
        await using var ana = new Side("Ana");
        await ana.OpenAsync();
        var coop = ana.Session.Coop;
        Assert.Null(await coop.TakeInviteAsync(Ct));
        await coop.InviteAsync("MB1-ABC", Ct);
        Assert.Equal("MB1-ABC", await coop.TakeInviteAsync(Ct));
        Assert.Null(await coop.TakeInviteAsync(Ct));
        await Assert.ThrowsAsync<ModBridgeInvalidArgumentException>(() => coop.InviteAsync(new string('A', 256), Ct));
    }

    private static async Task UntilAsync(string what, Func<Task<bool>> done, params CoopPlay[] plays)
    {
        var clock = Stopwatch.StartNew();
        while (!await done())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(40), $"{what}: {string.Join(" | ", plays.Select(p => $"{p.View.Problem} / {p.View.Progress?.Problem} / {p.View.Progress?.Items.Count}"))}");
            await Task.Delay(100, Ct);
        }
    }

    private static uint FreeUdpPort()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return (uint)((IPEndPoint)socket.Client.LocalEndPoint!).Port;
    }

    /// <summary>Um dos computadores, com o bridge, o jogo e uma pasta de saves de mentira.</summary>
    private sealed class Side(string name) : IAsyncDisposable, ICoopSaves
    {
        private readonly BridgeFixture _bridge = new();
        private readonly string _home = Path.Combine(Path.GetTempPath(), "modbridge-tests", "progresso-" + Guid.NewGuid().ToString("N"));

        public GameSession Session => _bridge.Session;

        public string Copies => Path.Combine(_home, "copias");

        public async Task OpenAsync()
        {
            Directory.CreateDirectory(Path.Combine(_home, "saves"));
            await File.WriteAllTextAsync(Path.Combine(_home, "saves", "a.sav"), name, Ct);
            await _bridge.InitializeAsync();
            _bridge.SkipIfUnavailable();
        }

        public CoopPlay Play(CoopRoom room, CoopOptions? options = null) =>
            new(new SessionGame(Session), new BridgeLink(Session.Client), room, new CoopSelf { Name = name, Token = Guid.NewGuid().ToString("N") }, options ?? new CoopOptions(), saves: this);

        public Task DoAsync(string what) => Session.Player.ChatAsync($"/mb progress {what}", ct: Ct);

        public async Task<uint> StateAsync(string key) => (await LineAsync(key)).State;

        public async Task<CoopProgressInfo> LineAsync(string key) => (await Session.Coop.WatchProgressAsync(ct: Ct)).Marks.Single(m => m.Key == key);

        public Task<string> CopyAsync(CoopSaveSource? game, CancellationToken ct) =>
            Task.FromResult(SaveBackups.Create("mock", Path.Combine(_home, "saves"), "*.sav", Copies, DateTimeOffset.Now).Folder);

        public async ValueTask DisposeAsync()
        {
            await _bridge.DisposeAsync();
            if (Directory.Exists(_home))
            {
                Directory.Delete(_home, recursive: true);
            }
        }
    }
}
