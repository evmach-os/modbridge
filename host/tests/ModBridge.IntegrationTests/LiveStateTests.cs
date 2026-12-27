using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>O estado em memória compartilhada (CONTRACTS §8.3): quem escreve é a peça em Rust dos jogos, quem lê é o SDK.</summary>
[Collection(BridgeCollection.Name)]
public sealed class LiveStateTests(BridgeFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Live_MatchesTheGame_AndStaysFresh()
    {
        fixture.SkipIfUnavailable();
        var session = fixture.Session;
        var live = await ReadAsync(session);
        var player = await session.Player.GetLocalAsync(Ct);

        Assert.NotNull(live.Player);
        Assert.Equal(player.Id, live.Player.Id);
        Assert.Equal(player.Ref.Session, live.Player.Ref.Session);
        Assert.Equal(player.Name, live.Player.Name);
        Assert.Contains(live.Entities, e => e.IsNpc);
        Assert.Null(live.Get("nao-existe"));

        for (var i = 0; i < 20; i++)
        {
            Assert.InRange(session.Live.Read()!.Age, TimeSpan.Zero, LiveApi.MaxAge);
            await Task.Delay(10, Ct);
        }
    }

    [Fact]
    public async Task Live_SeesACommand_AfterTheNextState()
    {
        fixture.SkipIfUnavailable();
        var session = fixture.Session;
        await ReadAsync(session);
        var before = await session.Player.GetLocalAsync(Ct);
        var to = Vec3Of(before.Position.X + 40, before.Position.Y, before.Position.Z);
        try
        {
            await session.Player.TeleportAsync(to, ct: Ct);
            await WaitAsync(() => Math.Abs(session.Live.Read()!.Player!.Position.X - to.X) < 2, TimeSpan.FromSeconds(5));
        }
        finally
        {
            await session.Player.TeleportAsync(before.Position, ct: Ct);
        }
    }

    private static ModBridge.Protocol.V1.Vec3 Vec3Of(double x, double y, double z) => new() { X = x, Y = y, Z = z };

    private static async Task<LiveState> ReadAsync(GameSession session)
    {
        await WaitAsync(() => session.Live.Read() is not null, TimeSpan.FromSeconds(5));
        return session.Live.Read()!;
    }

    private static async Task WaitAsync(Func<bool> done, TimeSpan limit)
    {
        var start = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(start.Elapsed < limit, $"não aconteceu em {limit.TotalSeconds:0} s");
            await Task.Delay(20, Ct);
        }
    }
}
