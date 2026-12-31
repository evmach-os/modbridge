using System.Collections.Concurrent;
using System.Threading.Channels;
using Google.Protobuf;
using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Coop.Tests;

/// <summary>Uma campanha inteira de mentira (§26.8) numa sala de 2 a 8, com queda, outro dia e escolhas opostas.</summary>
public sealed class CampaignPlayTests
{
    private const string Story = "historia";
    private const string Fate = "destino";
    private const string After = "vinganca";
    private const string Karma = "karma";
    private const string Party = "grupo";
    private const string Boss = "chefe";
    private const string Key = "chave";
    private const string Scene = "cena";
    private const string Door = "porta";

    private static CoopOptions Shared => new() { ShareKarma = true };

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(8)]
    public async Task EveryShape_ReachesEveryone_WithFalls_AndNothingTwice(int people)
    {
        await using var disk = new Disk();
        await using var room = await Room.OpenAsync(people, Shared, disk);
        room[2].Boss();
        room[people].Stage(3);
        room[1].Add(5);
        room[2].Add(-2);
        await room.Until(g => g.Save.Boss && g.Save.Stage == 3 && g.Save.Karma == g.Save.Start + 3 && g.Save.Keys == 1, "o chefe, a história e o karma");

        // Um cai; o jogo dele segue, e a sala também.
        await room.LeaveAsync(2);
        room[1].Choose("matar");
        room[1].Group("dead");
        room[1].Add(10);
        await room.Until(g => g == room[2] || (g.Save.Fate == "matar" && g.Save.Ana == "dead" && g.Save.Karma == g.Save.Start + 13), "o resto sem ele");
        Assert.Equal("", room[2].Save.Fate);
        room.Enter(2);
        await room.Until(g => g.Save.Fate == "matar" && g.Save.Ana == "dead" && g.Save.Karma == g.Save.Start + 13, "ele alcança");
        await room.SettleAsync();
        Assert.All(room.Games, g => Assert.Equal((1, g.Save.Start + 13, 3u), (g.Save.Keys, g.Save.Karma, g.Save.Stage)));
        Assert.All(room.Games, g => Assert.Equal(g.Steps.Order(), g.Steps)); // uma etapa por vez, sem voltar
        Assert.All(room.Games, g => Assert.All(g.Steps, s => Assert.InRange(s, 1u, 3u)));
    }

    [Fact]
    public async Task OppositeChoices_TheFirstOneStays_AndTheOtherKeepsHisOwn()
    {
        await using var room = await Room.OpenAsync(3, Shared);
        room[2].Choose("poupar");
        room[3].Choose("matar"); // no mesmo instante
        await room.Until(g => g.Save.Fate.Length > 0, "todos com uma escolha");
        await room.SettleAsync();
        var won = room[1].Save.Fate;
        Assert.Equal(("poupar", "matar"), (room[2].Save.Fate, room[3].Save.Fate));
        var other = won == "poupar" ? 3 : 2;
        Assert.Equal(ProgressResult.Different, room.Plays[other - 1].View.Progress!.Items.Single(i => i.Key == Fate).Result);
        Assert.Contains(room[other].Notices, t => t.Contains("na sala vale a escolha", StringComparison.Ordinal));
        Assert.Contains(room[1].Notices, t => t.Contains("Isto fecha: A vingança", StringComparison.Ordinal));
        // O que depende da escolha não entra no save de quem escolheu outra coisa.
        room[1].Follow();
        await room.Until(g => g == room[other] || g.Save.After, "o que vem depois");
        await room.SettleAsync();
        Assert.False(room[other].Save.After);
        Assert.Equal(ProgressResult.HostOnly, room.Plays[other - 1].View.Progress!.Items.Single(i => i.Key == After).Result);
    }

    [Fact]
    public async Task AnotherDay_TheRoomGoesOnFromWhereItStopped()
    {
        await using var disk = new Disk();
        var saves = new List<Save>();
        await using (var room = await Room.OpenAsync(3, Shared, disk))
        {
            room[1].Stage(2);
            room[2].Boss();
            room[3].Add(4);
            await room.Until(g => g.Save.Boss && g.Save.Stage == 2 && g.Save.Karma == g.Save.Start + 4 && g.Save.Keys == 1, "o primeiro dia");
            await room.LeaveAsync(3);
            room[1].Stage(3);
            room[1].Add(1);
            await room.Until(g => g == room[3] || (g.Save.Stage == 3 && g.Save.Karma == g.Save.Start + 5), "sem o terceiro");
            await room.SettleAsync();
            saves.AddRange(room.Games.Select(g => g.Save));
        }

        await using (var room = await Room.OpenAsync(3, Shared, disk, saves))
        {
            await room.Until(g => g.Save.Stage == 3 && g.Save.Karma == g.Save.Start + 5, "o terceiro recebe só o que faltava");
            room[2].Add(1);
            await room.Until(g => g.Save.Karma == g.Save.Start + 6, "e a sala continua somando");
            await room.SettleAsync();
            Assert.All(room.Games, g => Assert.Equal((1, g.Save.Start + 6), (g.Save.Keys, g.Save.Karma)));
            Assert.DoesNotContain(room[2].Requests.SelectMany(r => r.ProgressApply?.Marks ?? []), m => m.Key is Boss or Key or Story);
        }

        // Um save de antes: a sala mostra o que falta, e só grava quando a pessoa pede.
        saves[1] = saves[1] with { Boss = false };
        await using (var room = await Room.OpenAsync(3, Shared, disk, saves))
        {
            await room.Until(() => room.Plays[1].View.Progress is { Missing: 1 }, "o que falta");
            await room.SettleAsync();
            Assert.False(room[2].Save.Boss);
            room.Plays[1].RecoverProgress();
            await room.Until(g => g.Save.Boss, "gravado de novo");
        }
    }

    [Fact]
    public async Task AnOldConnector_InTheSameRoom_StillSharesWhatItAlwaysDid()
    {
        await using var room = await Room.OpenAsync(3, Shared, old: 2);
        room[2].Boss();
        await room.Until(g => g.Save.Boss, "o chefe do jogo antigo nos três");
        room[1].Stage(2);
        room[1].Choose("matar");
        room[1].Add(3);
        await room.Until(g => g == room[2] || g.Save is { Stage: 2, Fate: "matar" }, "as formas novas entre os outros");
        await room.SettleAsync();
        Assert.All(room[2].Requests.SelectMany(r => r.ProgressApply?.Marks ?? []), m =>
            Assert.Equal((Boss, 0u, "", 0L, "", 0), (m.Key, m.Round, m.Choice, m.Delta, m.Once, m.Members.Count)));
        Assert.Null(room.Plays[1].View.Problem);
    }

    [Fact]
    public async Task HelpingTheHost_OnlyTheHostsSaveMoves_ButEachOneTakesHisKey()
    {
        await using var room = await Room.OpenAsync(3, new() { Advance = CoopAdvance.HelpHost, ShareKarma = true });
        await room.Until(() => room.Plays.All(p => p.View.Options.Advance == CoopAdvance.HelpHost), "a regra nos três");
        await room.SettleAsync();
        room[2].Boss();
        room[2].Add(5);
        await room.Until(() => room[1].Save.Boss && room.Games.All(g => g.Save.Keys == 1), "o host avança, e a chave é de todos");
        await room.SettleAsync();
        Assert.False(room[3].Save.Boss);
        Assert.Equal(room[3].Save.Start, room[3].Save.Karma);
        Assert.Equal(room[1].Save.Start, room[1].Save.Karma); // neste modo o karma é de cada um
    }

    [Fact]
    public async Task Karma_IsOfEachOne_UntilTheRoomSaysOtherwise()
    {
        await using var room = await Room.OpenAsync(2, new());
        room[1].Add(9);
        room[1].Boss();
        await room.Until(g => g.Save.Boss, "o chefe");
        await room.SettleAsync();
        Assert.Equal(room[2].Save.Start, room[2].Save.Karma);
        room.Plays[0].SetOptions(Shared);
        await room.Until(() => room.Plays[1].View.Options.ShareKarma, "a regra nova");
        await room.SettleAsync();
        room[1].Add(1);
        await room.Until(() => room[2].Save.Karma == room[2].Save.Start + 1, "só o que veio depois");
    }

    [Fact]
    public async Task OnEntering_TheTwoCampaignsAreCompared()
    {
        List<Save> saves = [new() { Boss = true, Stage = 3, Fate = "matar" }, new() { Stage = 1 }, new() { Boss = true, Stage = 3, Fate = "poupar" }];
        await using var room = await Room.OpenAsync(3, new(), saves: saves);
        await room.Until(() => room.Plays.Skip(1).All(p => p.View.Progress?.Comparison is not null), "a comparação");
        Assert.Null(room.Plays[0].View.Progress!.Comparison);
        Assert.Equal("O host está adiante em 3 coisas da história.", room.Plays[1].View.Progress!.Comparison!.Text);
        Assert.Equal(["O destino"], room.Plays[2].View.Progress!.Comparison!.Different);
        Assert.Contains(CoopProgressTopics.Karma, room.Plays[1].View.Progress!.Topics);
    }

    /// <summary>Os dois mundos ligados: um dispara a cena e abre a porta, e o lugar ainda não carregou no do outro.</summary>
    [Theory]
    [InlineData(1, 2, true)]   // o jogo mostra a linha, e responde "ainda não"
    [InlineData(2, 1, true)]
    [InlineData(1, 2, false)]  // o jogo só mostra a linha depois de carregar o lugar
    [InlineData(2, 1, false)]
    public async Task ASceneOfAPlaceNotLoadedYet_Waits_AndComesOnce(int who, int far, bool listed)
    {
        await using var room = await Room.OpenAsync(2, new(), far: far, listed: listed);
        room[who].Watch();
        room[who].Open();
        await room.SettleAsync();
        Assert.False(room[far].Save.Scene || room[far].Save.Door);
        room[far].Load();
        await room.Until(g => g.Save.Scene && g.Save.Door, "a cena e a porta depois de carregar");
        await room.SettleAsync();
        Assert.Equal([Scene, Door], room[far].Written.Order());
        Assert.Empty(room[who].Written);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    [InlineData(8, 5)]
    public async Task AScene_WaitsForEveryone_AndBeginsInAllAtOnce(int people, int first)
    {
        await using var room = await Room.OpenAsync(people, new());
        room[first].Reach();
        await room.Until(() => room.Plays[0].View.Progress!.Together is [{ } s] && s.Missing.Count == people - 1, "a sala sabe quem falta");
        await room.Until(() => room.Games.All(g => g == room[first] || g.Notices.Any(t => t.Contains($"J{first} chegou a uma cena", StringComparison.Ordinal))), "os outros avisados");
        Assert.All(room.Games, g => Assert.False(g.Save.Scene));
        foreach (var game in room.Games.Where(g => g != room[first]))
        {
            game.Reach();
        }

        await room.Until(g => g.Save.Scene, "a cena em todos");
        await room.SettleAsync();
        Assert.All(room.Games, g => Assert.Equal(1, g.Scenes));
        Assert.All(room.Games, g => Assert.Equal([Scene], g.Written));
        Assert.Empty(room.Plays[0].View.Progress!.Together);
    }

    [Fact]
    public async Task AScene_DoesNotWaitForever_NorForWhoFell_NorForWhoSawIt()
    {
        // O 3 já a viu; o 4 tem um conector de antes; o 5 cai no meio da espera; o 2 está longe e não vem.
        List<Save> saves = [new(), new(), new() { Scene = true }, new(), new()];
        await using var room = await Room.OpenAsync(5, new(), saves: saves, old: 4, far: 2);
        room[1].Reach();
        await room.Until(() => room.Plays[0].View.Progress!.Together is [{ } s] && s.Missing.SequenceEqual(["J2", "J5"]), "só faltam o 2 e o 5");
        await room.LeaveAsync(5);
        await room.Until(() => room.Plays[0].View.Progress!.Together is [{ } s] && s.Missing.SequenceEqual(["J2"]), "só falta o 2");
        Assert.False(room[1].Save.Scene);
        await room.Until(() => room[1].Save.Scene, "o tempo acabou, e ela começa");
        await room.SettleAsync();
        Assert.False(room[2].Save.Scene);
        room[2].Load();
        await room.Until(() => room[2].Save.Scene, "quem estava longe a recebe quando o lugar carrega");
        Assert.Equal((1, 0), (room[1].Scenes, room[2].Scenes));
    }

    [Fact]
    public async Task AScene_DoesNotWaitForWhoDied()
    {
        await using var room = await Room.OpenAsync(3, new(), respawn: true);
        room[2].Die();
        await room.Until(g => g.Fallen == 1 || g == room[2], "os outros sabem que ela morreu");
        var since = room.Now;
        room[1].Reach();
        await room.Until(() => room.Plays[0].View.Progress!.Together is [{ } s] && s.Missing.SequenceEqual(["J3"]), "só falta o 3");
        room[3].Reach();
        await room.Until(() => room[1].Save.Scene && room[3].Save.Scene, "a cena nos dois que podem chegar");
        Assert.InRange(room.Now - since, TimeSpan.Zero, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task AScene_WaitsAgainForWhoCameBackInTime()
    {
        await using var room = await Room.OpenAsync(3, new(), respawn: true);
        room[2].Die();
        await room.Until(g => g.Fallen == 1 || g == room[2], "os outros sabem que ela morreu");
        room[1].Reach();
        room[2].ComeBack();
        await room.Until(g => g.Fallen == 0, "ela voltou");
        room[3].Reach();
        await room.Until(() => room.Plays[0].View.Progress!.Together is [{ } s] && s.Missing.SequenceEqual(["J2"]), "agora falta ela");
        Assert.All(room.Games, g => Assert.False(g.Save.Scene));
        room[2].Reach();
        await room.Until(g => g.Save.Scene, "a cena nos três");
    }

    [Fact]
    public async Task AScene_WhoArrivesAfterItBegan_WaitsForNobody()
    {
        await using var room = await Room.OpenAsync(2, new() { Advance = CoopAdvance.HelpHost });
        room[1].Reach();
        await room.Until(() => room[1].Save.Scene, "o host não espera para sempre");
        await room.SettleAsync();
        Assert.False(room[2].Save.Scene); // só ajuda o host: a história não entra no save dele
        room[2].Reach();
        await room.Until(() => room[2].Save.Scene, "a dele começa na hora");
        Assert.Equal(1, room[2].Scenes);
    }

    [Fact]
    public async Task TheHostGoesBack_AndEveryoneFollows()
    {
        await using var room = await Room.OpenAsync(3, new(), jump: true);
        room[1].Stage(3);
        await room.Until(g => g.Save.Stage == 3, "o capítulo 3");
        room[1].Stage(1, round: 1);
        await room.Until(g => g.Save is { Stage: 1, Round: 1 }, "de volta ao 1");
        room[2].Stage(2, round: 1);
        await room.Until(g => g.Save is { Stage: 2, Round: 1 }, "e adiante de novo");
        await room.SettleAsync();
        Assert.All(room.Games, g => Assert.Equal((2u, 1u), (g.Save.Stage, g.Save.Round)));
    }

    private sealed class Disk : IAsyncDisposable
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("mb-campanhas").FullName;

        public ValueTask DisposeAsync()
        {
            Directory.Delete(Folder, true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed record Save
    {
        public bool Boss { get; init; }

        public bool After { get; init; }

        public bool Scene { get; init; }

        public bool Door { get; init; }

        public uint Stage { get; init; }

        public uint Round { get; init; }

        public string Fate { get; init; } = "";

        public string Ana { get; init; } = "in";

        public long Start { get; init; }

        public long Karma { get; init; }

        public int Keys { get; init; }
    }

    private sealed class Clock : TimeProvider
    {
        private long _ahead;

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref _ahead));

        public void Advance(double seconds) => Interlocked.Add(ref _ahead, TimeSpan.FromSeconds(seconds).Ticks);
    }

    private sealed class Room : IAsyncDisposable
    {
        private readonly List<Channel<CoopUpdate>> _inbox = [];
        private readonly HashSet<int> _away = [];
        private readonly Clock _clock = new();
        private readonly Disk? _disk;
        private readonly CoopOptions _options;

        private Room(CoopOptions options, Disk? disk) => (_options, _disk) = (options, disk);

        public List<Game> Games { get; } = [];

        public List<CoopPlay> Plays { get; } = [];

        public Game this[int peer] => Games[peer - 1];

        public DateTimeOffset Now => _clock.GetUtcNow();

        /// <param name="old">Quem tem um conector de antes das formas.</param>
        /// <param name="far">Quem ainda não carregou o lugar da cena e da porta.</param>
        /// <param name="listed">O jogo mostra as linhas de um lugar que não carregou.</param>
        /// <param name="jump">A história sabe ir direto a uma etapa.</param>
        /// <param name="respawn">Quem morre espera a sala.</param>
        public static async Task<Room> OpenAsync(int people, CoopOptions options, Disk? disk = null, IReadOnlyList<Save>? saves = null, int old = 0, bool jump = false, int far = 0, bool listed = true, bool respawn = false)
        {
            var room = new Room(options, disk);
            for (var peer = 1; peer <= people; peer++)
            {
                room.Games.Add(new Game { Old = peer == old, Jump = jump, Loaded = peer != far, Listed = listed, Respawn = respawn, Save = saves?[peer - 1] ?? new() { Start = peer * 10, Karma = peer * 10 } });
                room._inbox.Add(Channel.CreateUnbounded<CoopUpdate>());
                room.Plays.Add(room.Play(peer));
            }

            room.Tell();
            room.Plays.ForEach(p => p.Start());
            await room.Until(() => room.Plays.All(p => p.View.Progress!.Ready), "o progresso lido");
            await room.SettleAsync(); // e o convidado apresentado
            return room;
        }

        public async Task LeaveAsync(int peer)
        {
            lock (_away)
            {
                _away.Add(peer);
            }

            Tell();
            await Plays[peer - 1].DisposeAsync();
        }

        public void Enter(int peer)
        {
            lock (_away)
            {
                _away.Remove(peer);
            }

            _inbox[peer - 1] = Channel.CreateUnbounded<CoopUpdate>();
            Plays[peer - 1] = Play(peer);
            Tell();
            Plays[peer - 1].Start();
        }

        public Task Until(Func<Game, bool> all, string what) => Until(() => Games.All(all), what);

        public async Task Until(Func<bool> done, string what)
        {
            for (var i = 0; i < 1500; i++)
            {
                if (done())
                {
                    return;
                }

                _clock.Advance(0.1);
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            Assert.Fail($"não aconteceu: {what}. {string.Join(" | ", Games.Zip(Plays, (g, p) => $"{g.Save} {p.View.Problem} {p.View.Progress?.Problem} [{string.Join(",", p.View.Progress!.Items.Select(i => $"{i.Key}:{i.State}:{i.Result}"))}]"))}");
        }

        /// <summary>Tempo para o que não devia acontecer acontecer: quase um minuto de sala.</summary>
        public async Task SettleAsync()
        {
            for (var i = 0; i < 25; i++)
            {
                _clock.Advance(2);
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var play in Plays)
            {
                await play.DisposeAsync();
            }
        }

        private CoopPlay Play(int peer) => new(
            this[peer], new Link(this, peer), State(peer), new CoopSelf { Name = $"J{peer}", Token = $"codigo-de-teste-{peer}" }, _options, clock: _clock, saves: this[peer],
            campaignPath: _disk is null ? null : CampaignFile.PathOf(_disk.Folder, "jogo", $"save-{peer}"));

        private void Tell()
        {
            for (var peer = 1; peer <= Games.Count; peer++)
            {
                _inbox[peer - 1].Writer.TryWrite(new CoopUpdate { Room = State(peer) });
            }
        }

        private bool Here(int peer)
        {
            lock (_away)
            {
                return !_away.Contains(peer);
            }
        }

        private CoopRoom State(int self)
        {
            var room = new CoopRoom { Role = self == 1 ? CoopRole.Host : CoopRole.Guest, SelfPeer = (uint)self, MaxPlayers = 8 };
            room.Peers.AddRange(Enumerable.Range(1, Games.Count).Where(Here).Select(n => new CoopPeer { Id = (uint)n, Name = $"J{n}", Self = n == self, Ready = true }));
            return room;
        }

        private sealed class Link(Room room, int self) : ICoopLink
        {
            public Task SendAsync(uint peer, string topic, ReadOnlyMemory<byte> data, CancellationToken ct)
            {
                Assert.True(self == 1 || peer == 1, "convidado só fala com o host");
                foreach (var to in Enumerable.Range(1, room.Games.Count).Where(n => n != self && (peer == 0 || n == peer) && room.Here(n) && room.Here(self)))
                {
                    room._inbox[to - 1].Writer.TryWrite(new CoopUpdate { Message = new CoopMessage { Peer = (uint)self, Topic = topic, Data = ByteString.CopyFrom(data.Span) } });
                }

                return Task.CompletedTask;
            }

            public IAsyncEnumerable<CoopUpdate> WatchAsync(CancellationToken ct) => room._inbox[self - 1].Reader.ReadAllAsync(ct);

            public Task DescribeAsync(ReadOnlyMemory<byte> rules, CancellationToken ct) => Task.CompletedTask;

            public Task ApproveAsync(uint peer, bool accept, CancellationToken ct) => Task.CompletedTask;

            public Task KickAsync(uint peer, CancellationToken ct) => Task.CompletedTask;

            public Task LeaveAsync(CancellationToken ct) => Task.CompletedTask;
        }
    }

    /// <summary>Um jogo com uma campanha pequena, que confere o que lhe pedem como o conector faria.</summary>
    private sealed class Game : ICoopGame, ICoopSaves
    {
        private readonly Channel<GameEvent> _events = Channel.CreateUnbounded<GameEvent>();
        private readonly Lock _gate = new();
        private readonly HashSet<string> _once = [];
        private volatile bool _loaded;
        private volatile bool _held;
        private Save _save = new();

        public bool Old { get; init; }

        public bool Jump { get; init; }

        public bool Listed { get; init; } = true;

        public bool Loaded { init => _loaded = value; }

        /// <summary>A cena e a porta que a sala gravou aqui.</summary>
        public ConcurrentQueue<string> Written { get; } = [];

        public required Save Save
        {
            get
            {
                lock (_gate)
                {
                    return _save;
                }
            }
            init => _save = value;
        }

        public bool Respawn { get; init; }

        public CoopAbout About => new("jogo", "1", "1", new CoopSupport(Bodies: false, Combat: false, Progress: true, Respawn: Respawn));

        /// <summary>Quantos amigos a sala diz que estão mortos.</summary>
        public int Fallen => Requests.LastOrDefault(r => r.Respawn is not null)?.Respawn.Fallen.Count ?? 0;

        public void Die() => _events.Writer.TryWrite(new GameEvent(new Event { Type = EventTypes.CoopFell, Source = new EntityRef { Id = "jogador" }, Data = { ["place"] = Value.From("casa") } }));

        public void ComeBack() => _events.Writer.TryWrite(new GameEvent(new Event { Type = EventTypes.CoopReturned, Source = new EntityRef { Id = "jogador" } }));

        public ConcurrentQueue<CoopRequest> Requests { get; } = [];

        public ConcurrentQueue<string> Notices { get; } = [];

        /// <summary>As etapas da história que a sala gravou aqui.</summary>
        public ConcurrentQueue<uint> Steps { get; } = [];

        public void Boss()
        {
            Do(s => s with { Boss = true }, Data.Boss, ("state", 1L));
            if (!Old)
            {
                Do(s => s with { Keys = s.Keys + 1 }, Data.Key, ("state", 1L));
            }
        }

        public void Load() => _loaded = true;

        /// <summary>Quantas vezes a cena tocou aqui.</summary>
        public int Scenes { get; private set; }

        /// <summary>O jogador chegou à cena: o jogo a segura e avisa.</summary>
        public void Reach()
        {
            _held = true;
            Do(s => s, Scene, ("ready", true));
        }

        public void Watch() => Do(s => s with { Scene = true }, Scene, ("state", 1L));

        public void Open() => Do(s => s with { Door = true }, Door, ("state", 1L));

        public void Follow() => Do(s => s with { After = true }, Data.After, ("state", 1L));

        public void Stage(uint state, uint round = 0) => Do(s => s with { Stage = state, Round = round }, Data.Story, ("state", (long)state), ("round", (long)round));

        public void Choose(string path) => Do(s => s with { Fate = path }, Data.Fate, ("choice", path));

        public void Add(long by) => Do(s => s with { Karma = s.Karma + by }, Data.Karma, ("delta", by));

        public void Group(string ana)
        {
            Do(s => s with { Ana = ana }, Data.Party, ("members", Members(ana)));
        }

        private static class Data
        {
            public const string Boss = CampaignPlayTests.Boss, Key = CampaignPlayTests.Key, Story = CampaignPlayTests.Story, Fate = CampaignPlayTests.Fate,
                After = CampaignPlayTests.After, Karma = CampaignPlayTests.Karma, Party = CampaignPlayTests.Party;
        }

        private void Do(Func<Save, Save> what, string key, params (string Key, object Value)[] data)
        {
            lock (_gate)
            {
                _save = what(_save);
            }

            var e = new Event { Type = EventTypes.CoopProgress, Source = new EntityRef { Id = "jogador" } };
            foreach (var (name, value) in data.Append(("key", key)))
            {
                e.Data[name] = value as Value ?? Value.From(value);
            }

            _events.Writer.TryWrite(new GameEvent(e));
        }

        private static Value Map(params (string Key, object Value)[] fields)
        {
            var map = new ValueMap();
            foreach (var (key, value) in fields)
            {
                map.Fields[key] = value as Value ?? Value.From(value);
            }

            return new Value { MapValue = map };
        }

        private static Value List(params Value[] all)
        {
            var list = new ValueList();
            list.Values.AddRange(all);
            return new Value { ListValue = list };
        }

        private static Value Members(string ana) => List(Map(("id", "ana"), ("name", "Ana"), ("state", ana)));

        private static Value Line(string key, string shape, string topic, string name, params (string, object)[] more) =>
            Map([("key", key), ("shape", shape), ("topic", topic), ("name", name), .. more]);

        private Value Marks(Save s) => Old
            ? List(Map(("key", Data.Boss), ("kind", "milestone"), ("name", "O chefe"), ("state", s.Boss ? 1L : 0L), ("max", 1L)))
            : List([
                Line(Data.Boss, "mark", "boss", "O chefe", ("state", s.Boss ? 1L : 0L)),
                Line(Data.Key, "grant", "items", "A chave", ("state", s.Keys > 0 ? 1L : 0L)),
                Line(Data.Story, "stage", "main", "A história", ("state", (long)s.Stage), ("round", (long)s.Round), ("max", 5L), ("jump", Jump)),
                Line(Data.Fate, "choice", "main", "O destino", ("choice", s.Fate), ("closes", List(Value.From(Data.After))),
                    ("paths", List(Map(("id", "poupar"), ("name", "poupar")), Map(("id", "matar"), ("name", "matar"))))),
                Line(Data.After, "mark", "side", "A vingança", ("state", s.After ? 1L : 0L), ("needs", List(Value.From(Data.Fate)))),
                Line(Data.Karma, "value", "karma", "Karma", ("value", s.Karma), ("low", -1000L), ("high", 1000L)),
                Line(Data.Party, "group", "allies", "O grupo", ("members", Members(s.Ana))),
                .. Listed || _loaded
                    ? new[]
                    {
                        Line(Scene, "mark", "main", "A cripta", ("state", s.Scene ? 1L : 0L), ("together", true), ("ready", _held)),
                        Line(Door, "mark", "world", "", ("state", s.Door ? 1L : 0L)),
                    }
                    : [],
            ]);

        public Task<CommandReply> ControlAsync(CoopRequest request, CancellationToken ct)
        {
            Requests.Enqueue(request.Clone());
            var reply = new CommandReply();
            lock (_gate)
            {
                if (request.ProgressWatch is not null)
                {
                    reply.Data["marks"] = Marks(_save);
                }
                else if (request.ProgressApply is { } apply)
                {
                    reply.Data["applied"] = List([.. apply.Marks.Where(Write).Select(m => Value.From(m.Key))]);
                }
            }

            return Task.FromResult(reply);
        }

        private bool Write(CoopProgressMark m)
        {
            switch (m.Key)
            {
                case Scene or Door when !_loaded:
                    return false;
                case Scene:
                    Written.Enqueue(m.Key);
                    _save = _save with { Scene = true };
                    if (_held)
                    {
                        _held = false;
                        Scenes++;
                        Do(s => s, Scene, ("state", 1L));
                    }

                    return true;
                case Door:
                    Written.Enqueue(m.Key);
                    _save = _save with { Door = true };
                    return true;
                case Data.Boss:
                    _save = _save with { Boss = true };
                    return true;
                case Data.Key:
                    _save = _save with { Keys = _save.Keys + 1 }; // conta quantas vezes a sala a entregou
                    return true;
                case Data.After:
                    _save = _save with { After = true };
                    return true;
                case Data.Story:
                    Steps.Enqueue(m.State);
                    _save = _save with { Stage = m.State, Round = m.Round };
                    return true;
                case Data.Fate:
                    Assert.Equal("", _save.Fate); // a sala nunca troca um caminho
                    _save = _save with { Fate = m.Choice };
                    return true;
                case Data.Karma:
                    if (_once.Add(m.Once))
                    {
                        _save = _save with { Karma = _save.Karma + m.Delta };
                    }

                    return true;
                default:
                    _save = _save with { Ana = m.Members.Single().State };
                    return true;
            }
        }

        public Task<string> CopyAsync(CoopSaveSource? game, CancellationToken ct) => Task.FromResult("cópia");

        public Task<EntityState> PlayerAsync(CancellationToken ct) => Task.FromResult(new EntityState { Ref = new EntityRef { Id = "jogador" }, Position = new Vec3(0, 0, 0), World = "mapa", Health = 100, MaxHealth = 100, Alive = true });

        public Task<IReadOnlyList<EntityState>> NpcsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<EntityState>>([]);

        public Task<IReadOnlyList<EntityState>> CompanionsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<EntityState>>([]);

        public Task<IReadOnlyList<WorldObject>> LootablesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<WorldObject>>([]);

        public Task<WorldState> WorldAsync(CancellationToken ct) => Task.FromResult(new WorldState { World = "mapa", SaveId = "save", DayLengthMs = 86_400_000 });

        public Task SetTimeAsync(long timeOfDayMs, CancellationToken ct) => Task.CompletedTask;

        public Task SetWeatherAsync(string weather, CancellationToken ct) => Task.CompletedTask;

        public Task TeleportAsync(string? entityId, Vec3 position, float yaw, string world, CancellationToken ct) => Task.CompletedTask;

        public Task DespawnAsync(string entityId, CancellationToken ct) => Task.CompletedTask;

        public Task NoticeAsync(string text, CancellationToken ct)
        {
            Notices.Enqueue(text);
            return Task.CompletedTask;
        }

        public Task VoiceAsync(string entityId, CompanionVoiceChunk chunk, CancellationToken ct) => Task.CompletedTask;

        public Task<bool> HasHandsAsync(CancellationToken ct) => Task.FromResult(false);

        public IAsyncEnumerable<GameEvent> EventsAsync(CancellationToken ct) => _events.Reader.ReadAllAsync(ct);
    }
}
