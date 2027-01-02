using System.Collections.Concurrent;
using System.Threading.Channels;
using Google.Protobuf;
using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Coop.Tests;

/// <summary>A sala que existe antes, durante e depois do jogo.</summary>
public sealed partial class PlayTests
{
    public static TheoryData<int[]> Orders => new([1, 2, 3], [3, 2, 1], [2, 1, 3], [3, 1, 2]);

    [Theory]
    [MemberData(nameof(Orders))]
    public async Task Lobby_WhoeverOpensTheGameFirst_AllEndUpTogether(int[] order)
    {
        await using var house = new House(3);
        await house.Until(() => house.Views.All(v => v.Players.Count == 3 && v.Players.All(p => p.Stage == CoopStage.Closed)), "a sala sem jogo");
        Assert.All(house.Views, v => Assert.False(v.Playing));
        Assert.Contains("Abra o jogo", house.View(2).Missing);

        foreach (var peer in order)
        {
            house[peer].Go(CoopStage.Menu);
            await house.Until(() => house.Views.All(v => v.Players.Single(p => p.Id == peer).Stage == CoopStage.Menu), "todos veem o menu dele");
            house[peer].Go(CoopStage.World);
        }

        await house.TogetherAsync();
        Assert.All(house.Views, v => Assert.Null(v.Missing));
        if (order[0] != 1)
        {
            Assert.Contains(house[order[0]].Said, t => t.Contains("você entra no mundo dele sozinho", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public async Task Lobby_FullRoom_OverASlowNet(int people)
    {
        await using var house = new House(people, delayMs: 75, jitterMs: 10);
        for (var peer = people; peer >= 1; peer--)
        {
            house[peer].Go(CoopStage.World);
        }

        await house.TogetherAsync();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public async Task Lobby_WhoStartsListeningLate_StillEntersTheGame(int lost)
    {
        // O host conta tudo assim que alguém entra, e o ModBridge de quem entrou pode ainda não estar escutando.
        await using var house = new House(2, lostAtFirst: lost, playing: true);
        await house.Until(
            () =>
            {
                house.Time.Advance(TimeSpan.FromSeconds(1));
                return house.Views.All(v => v.Playing);
            },
            "os dois na partida");
        await house.TogetherAsync();
    }

    [Fact]
    public async Task Lobby_GuestClosesTheGame_StaysInTheRoom_AndComesBackAlone()
    {
        await using var house = await House.PlayingAsync(3);
        house[2].Go(CoopStage.Closed);
        await house.Until(() => !house.View(2).Playing && house.Views.All(v => v.Players.Single(p => p.Id == 2) is { Stage: CoopStage.Closed, Playing: false }), "todos sabem que fechou");
        await house.Until(() => house[1].Game.Notices.Contains("J2 saiu do jogo, mas continua na sala."), "o aviso no jogo do host");
        Assert.True(house.View(1).Playing && house.View(3).Playing, "os outros seguem");
        Assert.Equal(3, house.View(3).Players.Count);
        await house.Until(() => house[1].Game.Did(r => r.PuppetRemove?.Key == CoopKeys.Player(2)), "o corpo dele some");

        house[2].Go(CoopStage.World);
        await house.TogetherAsync();
        Assert.Equal(2, house[2].Opened);
        Assert.Empty(house.Ended);
    }

    [Fact]
    public async Task Lobby_HostLeavesTheWorld_TheOthersWait_AndGoBackToHim()
    {
        await using var house = await House.PlayingAsync(3);
        house[1].Go(CoopStage.Menu);
        await house.Until(() => house.Views.All(v => !v.Playing), "ninguém joga sem o host");
        await house.Until(() => house[2].Said.Any(t => t.Contains("J1 saiu do jogo. A sala continua", StringComparison.Ordinal)), "o aviso no jogo da Bia");
        Assert.Contains("J1 ainda não carregou", house.View(3).Missing);
        Assert.True(house[2].Game.Did(r => r.Reset is not null), "o jogo dela volta ao normal");

        house[1].Go(CoopStage.World);
        await house.TogetherAsync();
        Assert.Empty(house.Ended);
    }

    [Fact]
    public async Task Lobby_HostWhoNeverComesBack_IsNotWaitedForever()
    {
        await using var house = await House.PlayingAsync(2);
        house[1].Go(CoopStage.Closed);
        await house.Until(() => !house.View(2).Playing, "sem partida");
        house.Time.Advance(StageRules.HostPatience - TimeSpan.FromMinutes(1));
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Empty(house.Ended);
        house.Time.Advance(TimeSpan.FromMinutes(2));
        await house.Until(() => house.Ended.Any(e => e.Peer == 2 && e.Why.Contains("muito tempo", StringComparison.Ordinal)), "a Bia sai, com o motivo");
    }

    [Fact]
    public async Task Lobby_LoadingAnArea_DoesNotStopTheGame_ButAnotherSaveDoes()
    {
        await using var house = await House.PlayingAsync(2);
        house[2].Go(CoopStage.Loading);
        await house.Until(() => house.View(1).Players.Single(p => p.Id == 2).Stage == CoopStage.Loading, "o host vê que carrega");
        Assert.True(house.View(2).Playing);
        Assert.True(house.View(1).Players.Single(p => p.Id == 2).Playing);

        house[2].Save = "outro";
        house[2].Go(CoopStage.World);
        await house.Until(() => house[2].Opened == 2, "uma partida nova, com a cópia do outro save");
        await house.TogetherAsync();

        house[1].Save = "outro do host";
        await house.Until(() => house[1].Opened == 2 && house[2].Opened == 3, "o host trocou: todos recomeçam");
        await house.TogetherAsync();
    }

    [Fact]
    public async Task Lobby_EveryoneGoesToAnotherGame_InTheSameRoom()
    {
        await using var house = await House.PlayingAsync(2);
        house[1].Go(CoopStage.Closed);
        house[1].Title = "outro";
        house[1].Go(CoopStage.World);
        await house.Until(() => !house.View(2).Playing && house.View(2).Missing?.Contains("jogo (host: outro; você: jogo)", StringComparison.Ordinal) == true, "o motivo, enquanto só um trocou");

        house[2].Go(CoopStage.Closed);
        house[2].Title = "outro";
        house[2].Go(CoopStage.World);
        await house.TogetherAsync();
        Assert.Equal(2, house[2].Opened);
        Assert.Empty(house.Ended);
    }

    [Fact]
    public async Task Lobby_ADifferentVersion_IsToldWhenTheGameOpens_AndOnlyThatPersonWaits()
    {
        await using var house = new House(3);
        house[2].Version = "9.9";
        for (var peer = 1; peer <= 3; peer++)
        {
            house[peer].Go(CoopStage.World);
        }

        await house.Until(() => house.View(1).Playing && house.View(3).Playing && house.View(2).Missing?.Contains("versão do jogo (host: 2.5; você: 9.9)", StringComparison.Ordinal) == true, "o motivo");
        await house.Until(() => house.View(1).Players.Single(p => p.Id == 2).Problem is not null, "o host também vê");
        Assert.Equal(0, house[2].Opened);

        house[2].Go(CoopStage.Closed);
        house[2].Version = "2.5"; // atualizou
        house[2].Go(CoopStage.World);
        await house.TogetherAsync();
    }

    [Fact]
    public async Task Lobby_WithoutTheSaveCopy_NoOneEnters_AndItTriesAgain()
    {
        await using var house = new House(2);
        house[2].Refusal = "Não foi possível copiar os seus saves.";
        house[1].Go(CoopStage.World);
        house[2].Go(CoopStage.World);
        await house.Until(() => house.View(2).Problem?.Contains("copiar", StringComparison.Ordinal) == true, "o motivo na tela");
        Assert.False(house.View(1).Players.Single(p => p.Id == 2).Playing);
        house[2].Refusal = null;
        house.Time.Advance(TimeSpan.FromSeconds(20));
        await house.TogetherAsync();
    }

    [Fact]
    public async Task Lobby_ChatReachesWhoIsPlaying_AndWhoIsNot()
    {
        await using var house = new House(3);
        house[1].Go(CoopStage.World);
        house[2].Go(CoopStage.World);
        await house.Until(() => house.Sees(1, 2) && house.Sees(2, 1), "dois jogando, o Caio só na sala");
        house.Lobby(3).Chat("já abro");
        house[2].Game.Emit(EventTypes.PlayerChat, "jogador", "", ("message", "!sala vem logo"));
        await house.Until(() => house.Views.All(v => v.Lines.Count(l => l is { Who: "J3", Text: "já abro" }) == 1 && v.Lines.Count(l => l is { Who: "J2", Text: "vem logo" }) == 1), "uma vez em cada tela");
        await house.Until(() => house[1].Said.Contains("J3: já abro"), "e dentro do jogo do host");
    }

    [Fact]
    public async Task Lobby_WhoAsksToEnter_IsAlsoToldInsideTheHostsGame_Once()
    {
        await using var house = await House.PlayingAsync(2);
        house.Ask(9, "Duda");
        house.Ask(9, "Duda");
        await house.Until(() => house.View(1).JoinAsks.Any(a => a.Peer == 9), "o pedido na tela");
        await house.Until(() => house[1].Said.Any(t => t.StartsWith("Duda quer entrar", StringComparison.Ordinal)), "e dentro do jogo");
        house.Lobby(1).Chat("depois do pedido");
        await house.Until(() => house.View(2).Lines.Any(l => l.Text == "depois do pedido"), "a fila andou");
        Assert.Single(house[1].Said, t => t.StartsWith("Duda quer entrar", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Lobby_ADropAndReturn_IsToldEverythingAgain()
    {
        await using var house = await House.PlayingAsync(2);
        house.Online(2, false);
        await house.Until(() => house.View(1).Players.Single(p => p.Id == 2) is { Connected: false }, "caiu");
        house[1].Go(CoopStage.Menu); // o aviso se perde
        await house.Until(() => !house.View(1).Playing, "o host saiu do mundo");
        house.Online(2, true);
        await house.Until(() => !house.View(2).Playing, "a Bia soube ao voltar");
        house[1].Go(CoopStage.World);
        await house.TogetherAsync();
    }

    [Fact]
    public async Task Lobby_RulesBeforeTheGame_AreInTheInvite_AndOnEveryScreen()
    {
        await using var house = new House(2);
        await house.Until(() => house.Card?.About?.Game == "jogo", "o convite sem jogo aberto");
        house.Lobby(1).SetOptions(new() { FriendlyFire = true });
        house.Lobby(2).SetOptions(new() { DownedSeconds = 11 });
        await house.Until(() => house.Card?.Options?.FriendlyFire == true && house.View(2).Options is { FriendlyFire: true, DownedSeconds: 60 }, "só as do host valem");
    }

    [Theory]
    [InlineData(true, true, CoopStage.Closed, 0, CoopStage.World)]
    [InlineData(true, false, CoopStage.Closed, 0, CoopStage.Menu)]
    [InlineData(true, false, CoopStage.World, 5, CoopStage.Loading)]
    [InlineData(true, false, CoopStage.Loading, 89, CoopStage.Loading)]
    [InlineData(true, false, CoopStage.Loading, 91, CoopStage.Menu)]
    [InlineData(false, false, CoopStage.World, 1, CoopStage.Closed)]
    public void Stage_ComesFromWhatTheGameAnswers(bool open, bool player, CoopStage before, int silent, CoopStage now) =>
        Assert.Equal(now, StageRules.Next(open, player, before, TimeSpan.FromSeconds(silent)));

    /// <summary>Uma sala de mentira, em que cada pessoa abre e fecha o jogo quando quer.</summary>
    private sealed class House : IAsyncDisposable
    {
        private readonly List<Channel<CoopUpdate>> _inbox = [];
        private readonly List<Channel<(DateTime Due, CoopUpdate What)>> _wires = [];
        private readonly HashSet<int> _offline = [];
        private readonly List<Seat> _seats = [];
        private readonly List<CoopLobby> _lobbies = [];
        private readonly Random _random = new(7);
        private readonly int _delay;
        private readonly int _jitter;
        private int _lost;

        /// <param name="people">Quantos.</param>
        /// <param name="delayMs">O atraso da rede.</param>
        /// <param name="jitterMs">A oscilação dele.</param>
        /// <param name="lostAtFirst">Quantas mensagens do host se perdem no começo, com o convidado ainda sem escutar.</param>
        /// <param name="playing">Os jogos já estavam abertos, com o personagem no mundo, antes da sala.</param>
        public House(int people, int delayMs = 0, int jitterMs = 0, int lostAtFirst = 0, bool playing = false)
        {
            _lost = lostAtFirst;
            (_delay, _jitter) = (delayMs, jitterMs);
            for (var peer = 1; peer <= people; peer++)
            {
                _inbox.Add(Channel.CreateUnbounded<CoopUpdate>());
                _wires.Add(Channel.CreateUnbounded<(DateTime, CoopUpdate)>());
                _seats.Add(new Seat(this, (uint)peer));
                if (playing)
                {
                    _seats[^1].Go(CoopStage.World);
                }
            }

            for (var peer = 1; peer <= people; peer++)
            {
                var at = peer;
                _ = Task.Run(() => CarryAsync(at));
                var lobby = new CoopLobby(_seats[at - 1], new Link(this, at), Room(at), _seats[at - 1].Here, new(), Time, TimeSpan.FromMilliseconds(20));
                lobby.Closed += why => Ended.Enqueue((at, why));
                _lobbies.Add(lobby);
            }

            _lobbies.ForEach(l => l.Start());
            Everyone();
        }

        public Clock Time { get; } = new();

        public ConcurrentQueue<(int Peer, string Why)> Ended { get; } = [];

        public CoopRoomCard? Card { get; private set; }

        public Seat this[int peer] => _seats[peer - 1];

        public IEnumerable<CoopView> Views => _lobbies.Select(l => l.View);

        public CoopLobby Lobby(int peer) => _lobbies[peer - 1];

        public CoopView View(int peer) => Lobby(peer).View;

        public static async Task<House> PlayingAsync(int people)
        {
            var house = new House(people);
            house._seats.ForEach(s => s.Go(CoopStage.World));
            await house.TogetherAsync();
            return house;
        }

        /// <summary>Todos na mesma partida, um vendo o corpo do outro.</summary>
        public async Task TogetherAsync()
        {
            await Until(() => Views.All(v => v.Playing && v.Players.Count == _seats.Count && v.Players.All(p => p.Playing) && v.InRegion | v.IsHost), "todos na mesma partida");
            await Until(() => Enumerable.Range(1, _seats.Count).All(me => Enumerable.Range(1, _seats.Count).All(o => o == me || Sees(me, o))), "um vendo o corpo do outro");
        }

        public bool Sees(int me, int other) => this[me].Game.Did(r => r.PuppetSpawn?.Key == CoopKeys.Player((uint)other));

        public void Online(int peer, bool on)
        {
            lock (_offline)
            {
                _ = on ? _offline.Remove(peer) : _offline.Add(peer);
            }

            Everyone();
        }

        public void Ask(uint peer, string name) => _inbox[0].Writer.TryWrite(new CoopUpdate { JoinAsked = new CoopJoinAsked { Peer = peer, Name = name } });

        public async Task Until(Func<bool> done, string what)
        {
            for (var i = 0; i < 1500; i++)
            {
                if (done())
                {
                    return;
                }

                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            Assert.Fail($"não aconteceu: {what}. {string.Join(" | ", Views.Select(v => $"{v.Playing} {v.Missing} {v.Problem} [{string.Join(",", v.Players.Select(p => $"{p.Id}:{p.Stage}:{p.Playing}"))}]"))}");
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var lobby in _lobbies)
            {
                await lobby.DisposeAsync();
            }

            _wires.ForEach(w => w.Writer.TryComplete());
        }

        private bool Up(int peer)
        {
            lock (_offline)
            {
                return !_offline.Contains(peer);
            }
        }

        private void Everyone()
        {
            for (var peer = 1; peer <= _seats.Count; peer++)
            {
                _inbox[peer - 1].Writer.TryWrite(new CoopUpdate { Room = Room(peer) });
            }
        }

        private CoopRoom Room(int self)
        {
            var room = new CoopRoom { Role = self == 1 ? CoopRole.Host : CoopRole.Guest, SelfPeer = (uint)self, MaxPlayers = 8, Session = _seats[self - 1].Attached };
            room.Peers.AddRange(Enumerable.Range(1, _seats.Count).Select(n => new CoopPeer { Id = (uint)n, Name = $"J{n}", Self = n == self, Ready = n == self || (Up(n) && (n != 1 || Up(self))) }));
            return room;
        }

        // Com garantia e em ordem, como na sala de verdade; só o atraso muda.
        private async Task CarryAsync(int peer)
        {
            await foreach (var (due, what) in _wires[peer - 1].Reader.ReadAllAsync())
            {
                if (due - DateTime.UtcNow is { Ticks: > 0 } wait)
                {
                    await Task.Delay(wait);
                }

                _inbox[peer - 1].Writer.TryWrite(what);
            }
        }

        private void Send(int from, int to, string topic, byte[] data)
        {
            if (from == 1 && Interlocked.Decrement(ref _lost) >= 0)
            {
                return;
            }

            int wait;
            lock (_random)
            {
                wait = _delay + _random.Next(-_jitter, _jitter + 1);
            }

            var message = new CoopMessage { Peer = (uint)from, Topic = topic, Data = ByteString.CopyFrom(data) };
            _wires[to - 1].Writer.TryWrite((DateTime.UtcNow.AddMilliseconds(wait), new CoopUpdate { Message = message }));
        }

        /// <summary>O computador de alguém.</summary>
        public sealed class Seat(House house, uint peer) : ICoopSeat
        {
            private volatile CoopStage _stage;

            public Game Game { get; private set; } = NewGame("2.5");

            public ConcurrentQueue<string> Said { get; } = [];

            public string Save { get; set; } = "save";

            public string Version { get; set; } = "2.5";

            public string Title { get; set; } = "jogo";

            public string? Refusal { get; set; }

            public string Attached { get; set; } = "";

            public int Opened { get; private set; }

            public CoopHere Here => _stage == CoopStage.Closed
                ? new(_stage, "", "", CoopRequirements.Closed(Title, "1.2.3"), new(Title, "", "1.2.3", new()))
                : new(_stage, $"{Title}-{peer}", _stage == CoopStage.Menu ? "" : Save,
                    new Dictionary<string, string> { ["jogo"] = Title, ["ModBridge"] = "1.2.3", ["versão do jogo"] = Version }, Game.About);

            public void Go(CoopStage stage)
            {
                if (_stage == CoopStage.Closed && stage != CoopStage.Closed)
                {
                    var old = Game;
                    Game = NewGame(Version);
                    old.Notices.ToList().ForEach(Game.Notices.Enqueue);
                }

                _stage = stage;
            }

            public Task<CoopHere> LookAsync(CancellationToken ct) => Task.FromResult(Here);

            public Task<CoopPlay> OpenAsync(ICoopLink link, CoopRoom room, CoopOptions options, CancellationToken ct)
            {
                if (Refusal is not null)
                {
                    throw new IOException(Refusal);
                }

                Opened++;
                return Task.FromResult(new CoopPlay(Game, link, room, new CoopSelf { Name = $"J{peer}", Token = $"codigo-de-teste-{peer}" }, options, clock: house.Time, saves: Game));
            }

            public Task SayAsync(string text, CancellationToken ct)
            {
                Said.Enqueue(text);
                return Task.CompletedTask;
            }

            private static Game NewGame(string version) => new() { About = new("jogo", version, "1.2.3", new(true, true)) };
        }

        private sealed class Link(House house, int self) : ICoopLink
        {
            public Task SendAsync(uint peer, string topic, ReadOnlyMemory<byte> data, CancellationToken ct)
            {
                Assert.True(self == 1 || peer == 1, "convidado só fala com o host");
                foreach (var to in Enumerable.Range(1, house._seats.Count).Where(n => n != self && (peer == 0 || n == peer)))
                {
                    if (house.Up(to) && house.Up(self))
                    {
                        house.Send(self, to, topic, data.ToArray());
                    }
                    else if (peer != 0)
                    {
                        throw new ModBridgeException($"J{to} caiu");
                    }
                }

                return Task.CompletedTask;
            }

            public IAsyncEnumerable<CoopUpdate> WatchAsync(CancellationToken ct) => house._inbox[self - 1].Reader.ReadAllAsync(ct);

            public Task DescribeAsync(ReadOnlyMemory<byte> rules, CancellationToken ct)
            {
                Assert.Equal(1, self);
                house.Card = CoopRoomCard.Read(new CoopInviteInfo { Rules = ByteString.CopyFrom(rules.Span) });
                return Task.CompletedTask;
            }

            public Task ApproveAsync(uint peer, bool accept, CancellationToken ct) => Task.CompletedTask;

            public Task KickAsync(uint peer, CancellationToken ct) => Task.CompletedTask;

            public Task LeaveAsync(CancellationToken ct) => Task.CompletedTask;

            public Task AttachAsync(string session, IReadOnlyDictionary<string, string> needs, CancellationToken ct)
            {
                house[self].Attached = session;
                house._inbox[self - 1].Writer.TryWrite(new CoopUpdate { Room = house.Room(self) });
                return Task.CompletedTask;
            }
        }
    }
}
