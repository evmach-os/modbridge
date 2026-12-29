using System.Diagnostics;
using ModBridge.Coop;
using ModBridge.Coop.Meeting;
using ModBridge.Coop.Rules;
using ModBridge.Coop.Tests;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// A sala pelo link com dois bridges de verdade e nenhum jogo aberto. O serviço é o de mentira ou, com <c>MODBRIDGE_CONVITES=http://127.0.0.1:porta</c>,
/// o de verdade rodando neste computador (e aí também pelo relé dele). <c>MODBRIDGE_PING_DE_TESTE=75</c> afasta as duas casas.
/// </summary>
public sealed class CoopMeetingTests
{
    private static readonly string? s_server = Environment.GetEnvironmentVariable("MODBRIDGE_CONVITES");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheRoomLivesWithoutAGame_AndTheLinkBringsTheFriend()
    {
        using var service = new FakeMeetingService { Relay = false, Stun = [] };
        await MeetAsync(service, relayOnly: false, "Direct");
    }

    [Fact]
    public async Task OnlyByTheRelay()
    {
        Assert.SkipUnless(s_server is not null, "o relé de verdade fica no serviço de MODBRIDGE_CONVITES");
        await MeetAsync(null, relayOnly: true, "Relay");
    }

    private static async Task MeetAsync(FakeMeetingService? service, bool relayOnly, string path)
    {
        await using var a = new BridgeFixture();
        await using var b = new BridgeFixture();
        await a.InitializeAsync();
        a.SkipIfUnavailable();
        await b.InitializeAsync();
        MeetingClient Meetings() => s_server is null
            ? new MeetingClient(new Uri("https://servico.exemplo/"), service)
            : new MeetingClient(MeetingClient.Clean(s_server) ?? throw new InvalidOperationException("MODBRIDGE_CONVITES"));
        using var hostService = Meetings();
        using var guestService = Meetings();

        // A Ana abre a sala com o jogo fechado e copia o link.
        var (hostSeat, guestSeat) = (new Seat(), new Seat());
        var here = await hostSeat.LookAsync(Ct);
        var request = new CoopHostRequest { Session = "", PlayerName = "Ana", MaxPlayers = 4 };
        request.Requirements.Add(here.Needs.ToDictionary());
        var room = await a.Client.Coop.HostAsync(request, Ct);
        Assert.Equal((64, 16), (room.Fingerprint.Length, room.Key.Length));
        List<string> steps = [];
        var hostLink = new MeetingLink(new BridgeLink(a.Client));
        var hosting = await MeetingRoom.HostAsync(hostService, new BridgeMeeting(a.Client), room, "Jogo", "Ana", true, relayOnly, Ct);
        hosting.Log += steps.Add;
        await hostLink.UseAsync(hosting);
        await using var host = new CoopLobby(hostSeat, hostLink, room, here, new CoopOptions());
        host.Start();
        var link = InviteLink.FromPasted(await hosting.LinkAsync("0.8.0", "jogo", "", Ct));
        Assert.NotNull(link);

        // A Bia olha a sala e pede para entrar; só entra quando a Ana aceita.
        Assert.Equal("Jogo", (await guestService.PreviewAsync(link.Code, Ct)).Jogo);
        await using var asking = await MeetingRoom.AskAsync(guestService, new BridgeMeeting(b.Client), link, "Bia", relayOnly, Ct);
        asking.Log += steps.Add;
        var admitted = asking.AdmittedAsync(Ct);
        await UntilAsync("o pedido da Bia", () => host.View.JoinAsks.Count == 1, steps);
        Assert.Equal("convidado sem conta", host.View.JoinAsks[0].Detail);
        Assert.False(admitted.IsCompleted);
        var watch = Stopwatch.StartNew();
        await host.ApproveAsync(host.View.JoinAsks[0].Peer, true, Ct);
        var meeting = await admitted.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var join = new CoopJoinRequest { Session = "", PlayerName = "Bia", Meeting = meeting };
        join.Requirements.Add((await guestSeat.LookAsync(Ct)).Needs.ToDictionary());
        CoopRoom joined;
        try
        {
            joined = await b.Client.Coop.JoinAsync(join, Ct);
        }
        catch (ModBridgeException ex)
        {
            Assert.Fail($"{ex.Message} | {string.Join(" | ", steps)}");
            return;
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{path}: do aceite à entrada, {watch.ElapsedMilliseconds} ms");
        var guestLink = new MeetingLink(new BridgeLink(b.Client));
        await guestLink.UseAsync(asking);
        await using var guest = new CoopLobby(guestSeat, guestLink, joined, await guestSeat.LookAsync(Ct), new CoopOptions());
        guest.Start();
        CoopPlayerView? Bia() => host.View.Players.FirstOrDefault(p => p.Name == "Bia" && p.Connected);
        await UntilAsync("a Bia na sala, pelo caminho certo", () => Bia()?.Path == path, steps);
        if (Environment.GetEnvironmentVariable("MODBRIDGE_PING_DE_TESTE") is not null)
        {
            await UntilAsync("o ping medido", () => Bia()?.RttMs > 0, steps);
        }

        await UntilAsync("cada um sabe que o jogo do outro está fechado", () => Bia()?.Stage == CoopStage.Closed && guest.View.Players.Any(p => p.Name == "Ana" && p.Connected), steps);
        TestContext.Current.TestOutputHelper?.WriteLine($"{path}: {Bia()!.RttMs} ms de ida e volta");

        // Conversam, sem jogo nenhum.
        guest.Chat("cheguei");
        await UntilAsync("a conversa", () => host.View.Lines.Any(l => l is { Who: "Bia", Text: "cheguei" }), steps);

        // Tirada da sala, sai das duas e não volta pelo mesmo certificado.
        var closed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        guest.Closed += why => closed.TrySetResult(why);
        await host.KickAsync(Bia()!.Id, Ct);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await UntilAsync("a sala sem a Bia", () => host.View.Players.Count == 1, steps);
        await host.LeaveAsync();
        await guestLink.DisposeAsync();
    }

    private static async Task UntilAsync(string what, Func<bool> done, List<string> steps)
    {
        for (var i = 0; i < 200; i++)
        {
            if (done())
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        Assert.Fail($"não aconteceu: {what} | {string.Join(" | ", steps)}");
    }

    private sealed class Seat : ICoopSeat
    {
        private readonly CoopHere _closed = new(
            CoopStage.Closed, "", "", CoopRequirements.Closed("jogo", "0.8.0"), new CoopAbout("jogo", "", "0.8.0", new CoopSupport()));

        public Task<CoopHere> LookAsync(CancellationToken ct) => Task.FromResult(_closed);

        public Task<CoopPlay> OpenAsync(ICoopLink link, CoopRoom room, CoopOptions options, CancellationToken ct) => throw new InvalidOperationException("não há jogo");

        public Task SayAsync(string text, CancellationToken ct) => Task.CompletedTask;
    }
}
