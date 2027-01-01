using System.Collections.Concurrent;
using System.Threading.Channels;
using Google.Protobuf;
using ModBridge.Coop.Meeting;
using ModBridge.Protocol.V1;
using Xunit;

namespace ModBridge.Coop.Tests;

/// <summary>O encontro pelo link, com um serviço de mentira que segue o contrato do de verdade.</summary>
public sealed class MeetingTests
{
    private const string Code = FakeMeetingService.Code;
    private static readonly byte[] s_key = [.. Enumerable.Range(1, 16).Select(n => (byte)(n * 15))];
    private static readonly string s_keyText = InviteLink.KeyText(s_key);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Errors_WhenTheTwoDoNotFindEachOther_TellWhatToDo_AndHideTheTechnicalPart()
    {
        const string Path = "não consegui ligar os dois computadores (endereço visto de fora: IPv4 sim, IPv6 não; sinal do outro lado: sim; servidor de passagem: sem)";
        var none = MeetingErrors.NotLinked(Path, noRelay: true, hidden: false);
        Assert.Contains("o servidor de passagem está desligado", none, StringComparison.Ordinal);
        Assert.Contains("convite por código", none, StringComparison.Ordinal);
        Assert.Contains("não mostrar o seu endereço", MeetingErrors.NotLinked(Path, noRelay: true, hidden: true), StringComparison.Ordinal);
        Assert.Contains("nem pelo servidor de passagem", MeetingErrors.NotLinked(Path, noRelay: false, hidden: false), StringComparison.Ordinal);
        Assert.All(new[] { none, MeetingErrors.NotLinked(Path, false, false) }, t => Assert.DoesNotContain("IPv", t, StringComparison.Ordinal));
        Assert.Equal("A sala está cheia.", MeetingErrors.NotLinked("A sala está cheia.", noRelay: true, hidden: false)); // outro motivo passa como veio
    }

    [Fact]
    public void Link_RoundTrip_WithAndWithoutVersion()
    {
        foreach (var version in new[] { "0.8.0", "0.8.0-beta.2", "" })
        {
            var share = InviteLink.ToShare($"https://exemplo.com.br/jogo#c.{Code}", s_key, version);
            var link = InviteLink.FromPasted($"  {share}\n");
            Assert.Equal(new InviteLink(Code, s_keyText, version), link);
            Assert.Equal(s_key, InviteLink.KeyBytes(link!.Key));
            var opened = $"modbridge://convite/{Code}/{s_keyText}" + (version.Length == 0 ? "" : "/v" + version);
            Assert.Equal(link, InviteLink.FromProtocol(opened));
            Assert.Equal(opened, link.ToProtocol());
            Assert.DoesNotContain(s_keyText, link.ToString());
        }

        var whole = InviteLink.FromPasted(InviteLink.ToShare($"https://a/jogo#c.{Code}", s_key, "0.8.0-beta.2", "jogo-antigo", "1.0.6.x"));
        Assert.Equal(new InviteLink(Code, s_keyText, "0.8.0-beta.2", "jogo-antigo", "1.0.6.x"), whole);
        Assert.Equal($"modbridge://convite/{Code}/{s_keyText}/v0.8.0-beta.2/jjogo-antigo/k1.0.6.x", whole!.ToProtocol());
        Assert.Equal(whole, InviteLink.FromProtocol(whole.ToProtocol()));
        Assert.Equal(whole with { Game = "", GameVersion = "" }, InviteLink.FromPasted(InviteLink.ToShare($"https://a/jogo#c.{Code}", s_key, "0.8.0-beta.2", "Um <b>", "1")));
        Assert.Equal("", InviteLink.FromPasted(InviteLink.ToShare($"https://a/jogo#c.{Code}", s_key, "0.0.0-dev"))!.Version);
        Assert.Equal(new InviteLink(Code, ""), InviteLink.FromProtocol($"modbridge://convite/{Code}"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("modbridge://")]
    [InlineData("modbridge://abrir/abcdefghijklmnopqrstuv0123")]
    [InlineData("modbridge://convite/curto")]
    [InlineData("modbridge://convite/ABCDEFGHIJKLMNOPQRSTUV0123")]
    [InlineData("modbridge://convite/abcdefghijklmnopqrstuv0123/chave")]
    [InlineData("modbridge://convite/abcdefghijklmnopqrstuv0123?play=skyrim")]
    [InlineData("modbridge://convite/abcdefghijklmnopqrstuv0123\n")]
    [InlineData("modbridge://convite/abcdefghijklmnopqrstuv0123\" --play skyrim")]
    [InlineData("modbridge://convite/../abcdefghijklmnopqrstuv0123")]
    [InlineData("modbridge://convite/abcdefghijklmnopqrstuv0123/AAAAAAAAAAAAAAAAAAAAAA/v1.0")]
    [InlineData("modbridge://convite/abcdefghijklmnopqrstuv0123/AAAAAAAAAAAAAAAAAAAAAA/v1.0.0-beta.1 -x")]
    [InlineData("modbridge://convite/abcdefghijklmnopqrstuv0123/AAAAAAAAAAAAAAAAAAAAAA/k1.0")]
    [InlineData("modbridge://convite/abcdefghijklmnopqrstuv0123/AAAAAAAAAAAAAAAAAAAAAA/jskyrim/k1.0/x")]
    [InlineData("https://exemplo.com/outra#c.abcdefghijklmnopqrstuv0123.AAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    public void Link_AnythingElse_IsIgnored(string? text)
    {
        Assert.Null(InviteLink.FromProtocol(text));
        Assert.Null(InviteLink.FromPasted(text) is { } l && !text!.EndsWith('\n') ? l : null);
    }

    [Theory]
    [InlineData("https://gamer.exemplo.com.br/qualquer?x=1", "https://gamer.exemplo.com.br/")]
    [InlineData("http://127.0.0.1:18090", "http://127.0.0.1:18090/")]
    [InlineData("http://exemplo.com", null)]
    [InlineData("https://ana:senha@exemplo.com", null)]
    [InlineData("file:///c:/x", null)]
    [InlineData("", null)]
    public void Server_OnlyHttps_ExceptOnThisComputer(string text, string? clean) => Assert.Equal(clean, MeetingClient.Clean(text)?.AbsoluteUri);

    [Fact]
    public async Task Link_FromTheHostToTheGuest_WithTheHostsApproval()
    {
        await using var w = new World();
        var link = await w.OpenAsync();
        await using var guest = await w.AskAsync(link, "Bia");
        var admitted = guest.AdmittedAsync(Ct);
        await World.Until(() => w.Host.Pending.Count == 1, "o pedido chega");
        Assert.Null(w.Host.Pending[0].Conta);
        Assert.False(admitted.IsCompleted, "ninguém entra sozinho");

        await w.Host.ApproveAsync(w.Host.Pending[0].PessoaId, true, Ct);
        var meeting = await admitted.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(2u, meeting.Slot);
        Assert.Equal(s_key, meeting.Key.ToByteArray());
        Assert.Equal(["stun:exemplo:3478"], meeting.Reach.Stun);
        Assert.Equal(16, meeting.Reach.Relay.Ticket.Length);
        Assert.Equal(w.GuestBridge.Fingerprint, w.HostBridge.Expected[2]);
        await World.Until(() => w.HostBridge.Reaches.Any(r => r.Relay is not null), "o relé do host");

        // Sinais nos dois sentidos, sem o serviço ver a chave.
        w.GuestBridge.Emit(1, [7, 7]);
        await World.Until(() => w.HostBridge.Heard.Contains("2:0707"), "convidado → host");
        w.HostBridge.Emit(2, [8]);
        await World.Until(() => w.GuestBridge.Heard.Contains("1:08"), "host → convidado");
        Assert.DoesNotContain(w.Service.Bodies, b => b.Contains(s_keyText, StringComparison.Ordinal) || b.Contains(Convert.ToBase64String(s_key), StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARefusal_IsTold()
    {
        await using var w = new World();
        await using var guest = await w.AskAsync(await w.OpenAsync(), "Bia");
        var admitted = guest.AdmittedAsync(Ct);
        await World.Until(() => w.Host.Pending.Count == 1, "o pedido chega");
        await w.Host.ApproveAsync(w.Host.Pending[0].PessoaId, false, Ct);
        var refused = await Assert.ThrowsAsync<MeetingException>(() => admitted.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.Contains("não aceitou", refused.Message);
        Assert.Empty(w.HostBridge.Expected);
    }

    [Fact]
    public async Task WithoutARelay_TheDirectWayIsStillTried()
    {
        await using var w = new World();
        w.Service.Relay = false;
        await using var guest = await w.AskAsync(await w.OpenAsync(), "Bia");
        var admitted = guest.AdmittedAsync(Ct);
        await w.AcceptAsync();
        var meeting = await admitted.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Null(meeting.Reach.Relay);
        Assert.True(guest.NoRelay);
    }

    [Fact]
    public async Task ADirectInvite_GetsTheKeyFromTheHost()
    {
        await using var w = new World();
        var link = await w.OpenAsync();
        await using var guest = await w.AskAsync(link with { Key = "" }, "Bia");
        var admitted = guest.AdmittedAsync(Ct);
        await w.AcceptAsync();
        Assert.Equal(s_key, (await admitted.WaitAsync(TimeSpan.FromSeconds(8), Ct)).Key.ToByteArray());
    }

    [Fact]
    public async Task TheServiceRestarts_TheSameRoomComesBack()
    {
        await using var w = new World();
        await using var guest = await w.AskAsync(await w.OpenAsync(), "Bia");
        var admitted = guest.AdmittedAsync(Ct);
        await w.AcceptAsync();
        await admitted.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await World.Until(() => w.HostBridge.Reaches.Any(r => r.Relay is not null), "o relé do host");
        var tickets = w.Service.Tickets;
        w.Service.Restart();
        await World.Until(() => w.Service.Resumed == 1 && w.Service.Tickets >= tickets + 2, "a sala de volta e bilhetes novos dos dois lados", 15);
        Assert.Null(w.Host.Ended);
        Assert.Null(guest.Ended);
        Assert.Equal(w.GuestBridge.Fingerprint, w.HostBridge.Expected[2]);
        w.GuestBridge.Emit(1, [9]);
        await World.Until(() => w.HostBridge.Heard.Contains("2:09"), "os sinais voltam", 15);
    }

    [Fact]
    public async Task SomeoneTheServiceLost_ButStillConnected_IsNotCut_AndSomeoneRemovedIs()
    {
        await using var w = new World();
        var guest = await w.AskAsync(await w.OpenAsync(), "Bia");
        var admitted = guest.AdmittedAsync(Ct);
        await w.AcceptAsync();
        await admitted.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        w.HostBridge.Connected(2);
        await Task.Delay(100, Ct);
        w.Service.Drop(2);
        await Task.Delay(500, Ct);
        Assert.True(w.HostBridge.Expected.ContainsKey(2), "o jogo dela segue");
        w.HostBridge.Connected();
        w.Service.Touch();
        await World.Until(() => !w.HostBridge.Expected.ContainsKey(2), "saiu de verdade");
        await guest.DisposeAsync();
    }

    [Fact]
    public async Task TheRoomSeesOneListOfAsks_AndKickingRemovesFromBoth()
    {
        await using var w = new World();
        var link = await w.OpenAsync();
        var inner = new Inner();
        var joined = new MeetingLink(inner);
        await joined.UseAsync(w.Host);
        List<CoopUpdate> seen = [];
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var reading = Task.Run(
            async () =>
            {
                await foreach (var u in joined.WatchAsync(stop.Token))
                {
                    lock (seen)
                    {
                        seen.Add(u);
                    }
                }
            },
            Ct);
        CoopJoinAsked? Asked()
        {
            lock (seen)
            {
                return seen.LastOrDefault(u => u.JoinAsked is not null)?.JoinAsked;
            }
        }

        await using var guest = await w.AskAsync(link, "Bia");
        var admitted = guest.AdmittedAsync(Ct);
        await World.Until(() => Asked() is not null, "o pedido como qualquer outro");
        Assert.Equal(("Bia", "convidado sem conta"), (Asked()!.Name, Asked()!.Address));
        await joined.ApproveAsync(Asked()!.Peer, true, Ct);
        await admitted.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Empty(inner.Approved);
        await joined.ApproveAsync(3, true, Ct);
        Assert.Equal([3u], inner.Approved);

        var room = new CoopRoom();
        room.Peers.Add(new CoopPeer { Id = 5, Slot = 2, Ready = true });
        inner.Updates.Writer.TryWrite(new CoopUpdate { Room = room });
        await Task.Delay(100, Ct);
        await joined.KickAsync(5, Ct);
        Assert.Equal([5u], inner.Kicked);
        await World.Until(() => guest.Ended is not null, "saiu do serviço também");
        Assert.True(guest.Removed);

        // O adeus pode se perder: quem o host tirou sai mesmo assim.
        var there = new MeetingLink(new Inner());
        await there.UseAsync(guest);
        await foreach (var u in there.WatchAsync(Ct))
        {
            Assert.Contains("tirou você", u.Closed.Reason);
            break;
        }

        await joined.LeaveAsync(Ct);
        Assert.True(w.Service.Over);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
    }

    [Fact]
    public async Task Errors_AreWords_WithoutAddresses()
    {
        using var client = new MeetingClient(new Uri("https://servico.exemplo/"), new Broken());
        var error = await Assert.ThrowsAsync<MeetingException>(() => client.PreviewAsync(Code, Ct));
        Assert.Contains("não respondeu", error.Message);
        Assert.DoesNotContain("servico", error.ToString());
        await using var w = new World();
        await w.OpenAsync();
        var wrong = await Assert.ThrowsAsync<MeetingException>(() => w.Client.PreviewAsync(Code[..25] + "x", Ct));
        Assert.Contains("não vale mais", wrong.Message);
    }

    private sealed class Broken : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("servico.exemplo:443 recusou");
    }

    private sealed class Inner : ICoopLink
    {
        public Channel<CoopUpdate> Updates { get; } = Channel.CreateUnbounded<CoopUpdate>();

        public List<uint> Approved { get; } = [];

        public List<uint> Kicked { get; } = [];

        public Task SendAsync(uint peer, string topic, ReadOnlyMemory<byte> data, CancellationToken ct) => Task.CompletedTask;

        public IAsyncEnumerable<CoopUpdate> WatchAsync(CancellationToken ct) => Updates.Reader.ReadAllAsync(ct);

        public Task ApproveAsync(uint peer, bool accept, CancellationToken ct)
        {
            Approved.Add(peer);
            return Task.CompletedTask;
        }

        public Task KickAsync(uint peer, CancellationToken ct)
        {
            Kicked.Add(peer);
            return Task.CompletedTask;
        }

        public Task DescribeAsync(ReadOnlyMemory<byte> rules, CancellationToken ct) => Task.CompletedTask;

        public Task LeaveAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeBridge(char print) : IMeetingBridge
    {
        private readonly Channel<CoopUpdate> _updates = Channel.CreateUnbounded<CoopUpdate>();

        public string Fingerprint { get; } = new(print, 64);

        public ConcurrentDictionary<uint, string> Expected { get; } = [];

        public ConcurrentQueue<CoopReach> Reaches { get; } = [];

        public ConcurrentQueue<string> Heard { get; } = [];

        public void Emit(uint to, byte[] data) => _updates.Writer.TryWrite(new CoopUpdate { Signal = new CoopSignal { Slot = to, Data = ByteString.CopyFrom(data) } });

        public void Connected(params uint[] slots)
        {
            var room = new CoopRoom();
            room.Peers.AddRange(slots.Select(s => new CoopPeer { Id = s, Slot = s, Ready = true }));
            _updates.Writer.TryWrite(new CoopUpdate { Room = room });
        }

        public Task<string> IdentifyAsync(CancellationToken ct) => Task.FromResult(Fingerprint);

        public Task ReachAsync(CoopReach reach, CancellationToken ct)
        {
            Reaches.Enqueue(reach);
            return Task.CompletedTask;
        }

        public Task ExpectAsync(uint slot, string fingerprint, CancellationToken ct)
        {
            _ = fingerprint.Length == 0 ? Expected.TryRemove(slot, out _) : (Expected[slot] = fingerprint).Length > 0;
            return Task.CompletedTask;
        }

        public Task SignalAsync(uint slot, ReadOnlyMemory<byte> data, CancellationToken ct)
        {
            Heard.Enqueue($"{slot}:{Convert.ToHexString(data.Span)}");
            return Task.CompletedTask;
        }

        public IAsyncEnumerable<CoopUpdate> WatchAsync(CancellationToken ct) => _updates.Reader.ReadAllAsync(ct);
    }

    private sealed class World : IAsyncDisposable
    {
        public World() => Client = new MeetingClient(new Uri("https://servico.exemplo/"), Service);

        public FakeMeetingService Service { get; } = new();

        public MeetingClient Client { get; }

        public FakeBridge HostBridge { get; } = new('a');

        public FakeBridge GuestBridge { get; } = new('b');

        public MeetingRoom Host { get; private set; } = null!;

        public async Task<InviteLink> OpenAsync()
        {
            var room = new CoopRoom { Fingerprint = HostBridge.Fingerprint, Key = ByteString.CopyFrom(s_key), MaxPlayers = 4 };
            Host = await MeetingRoom.HostAsync(Client, HostBridge, room, "Jogo", "Ana", true, false, Ct);
            return InviteLink.FromPasted(await Host.LinkAsync("0.8.0", "jogo-2005", "1.15.2", Ct))!;
        }

        public Task<MeetingRoom> AskAsync(InviteLink link, string name) => MeetingRoom.AskAsync(Client, GuestBridge, link, name, false, Ct);

        public async Task AcceptAsync()
        {
            await Until(() => Host.Pending.Count == 1, "o pedido chega");
            await Host.ApproveAsync(Host.Pending[0].PessoaId, true, Ct);
        }

        public static async Task Until(Func<bool> done, string what, int seconds = 5)
        {
            for (var i = 0; i < seconds * 100; i++)
            {
                if (done())
                {
                    return;
                }

                await Task.Delay(10, Ct);
            }

            Assert.Fail($"não aconteceu: {what}");
        }

        public async ValueTask DisposeAsync()
        {
            if (Host is not null)
            {
                await Host.DisposeAsync();
            }

            Client.Dispose();
        }
    }
}
