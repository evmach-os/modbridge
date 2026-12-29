using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Coop.Tests;

public sealed class InviteTests
{
    private readonly Clock _time = new();
    private readonly Door _door = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnAcceptedInvite_WaitsForTheGame_AndEntersOnce()
    {
        var desk = new InviteDesk(_door, _time);
        await desk.StepAsync(Ct);
        Assert.Empty(_door.Said);

        _door.Arrived = "MB1-A";
        await desk.StepAsync(Ct);
        await desk.StepAsync(Ct);
        Assert.True(desk.Waiting);
        Assert.Contains("terminar de abrir", Assert.Single(_door.Said));

        _door.Ready = true;
        await desk.StepAsync(Ct);
        await desk.StepAsync(Ct);
        Assert.Equal(["MB1-A"], _door.Joined);
        Assert.False(desk.Waiting);
    }

    [Fact]
    public async Task ARefusal_IsTold_AndNotRepeated()
    {
        var desk = new InviteDesk(_door, _time);
        (_door.Arrived, _door.Ready, _door.Refusal) = ("MB1-A", true, "A sala está cheia.");
        await desk.StepAsync(Ct);
        await desk.StepAsync(Ct);
        Assert.Single(_door.Joined);
        Assert.Contains("cheia", _door.Said[^1]);
    }

    [Fact]
    public async Task InARoom_TheInviteIsNotUsed()
    {
        var desk = new InviteDesk(_door, _time);
        (_door.Arrived, _door.Ready, _door.InRoom) = ("MB1-A", true, true);
        await desk.StepAsync(Ct);
        _door.InRoom = false;
        await desk.StepAsync(Ct);
        Assert.Empty(_door.Joined);
        Assert.Contains("já está numa sala", Assert.Single(_door.Said));
    }

    [Fact]
    public async Task AnOldInvite_IsForgotten_AndASilentGameIsNoError()
    {
        var desk = new InviteDesk(_door, _time);
        _door.Arrived = "MB1-A";
        await desk.StepAsync(Ct);
        _time.Advance(InviteDesk.Keeps + InviteDesk.Every);
        (_door.Ready, _door.Silent) = (true, true);
        await desk.StepAsync(Ct);
        Assert.Empty(_door.Joined);
        Assert.False(desk.Waiting);
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class Door : IInviteDoor
    {
        public string? Arrived { get; set; }

        public bool Ready { get; set; }

        public bool Silent { get; set; }

        public string? Refusal { get; set; }

        public List<string> Joined { get; } = [];

        public List<string> Said { get; } = [];

        public bool InRoom { get; set; }

        public bool Busy => false;

        public Task<string?> TakeAsync(CancellationToken ct)
        {
            var arrived = Silent ? throw new ModBridgeException("o jogo fechou") : Arrived;
            Arrived = null;
            return Task.FromResult(arrived);
        }

        public Task<bool> ReadyAsync(CancellationToken ct) => Task.FromResult(Ready);

        public Task JoinAsync(string invite, CancellationToken ct)
        {
            Joined.Add(invite);
            return Refusal is null ? Task.CompletedTask : throw new InvalidOperationException(Refusal);
        }

        public void Say(string text) => Said.Add(text);
    }
}
