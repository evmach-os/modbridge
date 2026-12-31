using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Coop.Tests;

public sealed class MenuTests
{
    private readonly Clock _time = new();
    private readonly Door _door = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CoopPlayerView Player(uint id, string name, bool self, bool connected, uint rtt) =>
        new(id, name, self, id == 1, connected, rtt, 0, 1, false, false, "", "", false);

    private static CoopView Room(bool host) => new(
        host, host ? "MB1-SEGREDO" : "", 0, [Player(1, "Ana", host, true, 0), Player(2, "Bia", !host, true, 75), Player(3, new string('é', 200), false, false, 9)],
        new CoopOptions(), host ? [new CoopAskView(7, "Caio", "")] : [], [], [], [], false, null, null, 4);

    [Fact]
    public void TheRoom_BecomesLines_AndTheInviteNeverGoes()
    {
        var menu = MenuDesk.Of(Room(host: true), canOpen: false, canInvite: true);
        Assert.True(menu is { Open: true, CanInvite: true, CanCopy: true, CanOpen: false });
        Assert.True(menu.People[0].Me && !menu.People[0].HasPingMs);
        Assert.Equal(75u, menu.People[1].PingMs);
        Assert.True(menu.People[1] is { HasLoss: true, Loss: 0 } && !menu.People[0].HasLoss);
        Assert.False(menu.People[2].HasPingMs); // ainda ligando
        Assert.All(menu.People, p => Assert.True(System.Text.Encoding.UTF8.GetByteCount(p.Name) <= 128));
        Assert.Equal(("7", "Caio"), (menu.Asks[0].Peer, menu.Asks[0].Name));
        Assert.DoesNotContain("SEGREDO", menu.ToString());

        var guest = MenuDesk.Of(Room(host: false), canOpen: false, canInvite: true);
        Assert.True(guest is { Open: true, CanInvite: false, CanCopy: false });
        Assert.True(MenuDesk.Of(null, canOpen: true, canInvite: true) is { Open: false, CanOpen: true, CanInvite: false });
    }

    [Fact]
    public async Task TheGame_IsToldOnlyWhatChanged_AndAgainFromTimeToTime()
    {
        var desk = new MenuDesk(_door, _time);
        await desk.StepAsync(Ct); // um mod antigo, sem o menu, não recebe nada
        Assert.Empty(_door.Shown);

        _door.Now = new CoopMenu { CanOpen = true };
        await desk.StepAsync(Ct);
        await desk.StepAsync(Ct);
        Assert.Single(_door.Shown);
        _door.Now = new CoopMenu { Open = true };
        await desk.StepAsync(Ct);
        Assert.Equal(2, _door.Shown.Count);
        _time.Advance(MenuDesk.Repeats);
        await desk.StepAsync(Ct);
        Assert.Equal(3, _door.Shown.Count);

        _door.Silent = true;
        _door.Now = new CoopMenu();
        await desk.StepAsync(Ct);
        _door.Silent = false;
        await desk.StepAsync(Ct);
        Assert.Equal(4, _door.Shown.Count);
    }

    [Fact]
    public async Task TheMenu_AsksAndIsAnswered_WithTheReasonWhenItFails()
    {
        var desk = new MenuDesk(_door, _time);
        foreach (var (action, peer) in new[] { ("open", ""), ("invite", ""), ("copy", ""), ("accept", "7"), ("refuse", "8"), ("leave", "") })
        {
            await desk.DoAsync(action, peer, Ct);
        }

        Assert.Equal(["open", "invite", "copy", "7 True", "8 False", "leave"], _door.Done);
        await desk.DoAsync("accept", "x", Ct);
        await desk.DoAsync("de-uma-versão-nova", "", Ct);
        Assert.Equal(6, _door.Done.Count);
        _door.Refusal = "Só quem abriu a sala convida.";
        await desk.DoAsync("invite", "", Ct);
        Assert.Equal("Só quem abriu a sala convida.", _door.Heard[^1]);

        // Cada frase vai uma vez, na ordem, junto da sala como ela está.
        _door.Now = new CoopMenu { Open = true };
        for (var i = 0; i < 6; i++)
        {
            await desk.StepAsync(Ct);
        }

        Assert.All(_door.Shown, s => Assert.True(s.Open));
        Assert.Equal(_door.Heard, _door.Shown.Select(s => s.Notice).Where(n => n.Length > 0));
    }

    private sealed class Door : IMenuDoor
    {
        public CoopMenu? Now { get; set; }

        public bool Silent { get; set; }

        public string? Refusal { get; set; }

        public List<CoopMenu> Shown { get; } = [];

        public List<string> Done { get; } = [];

        public List<string> Heard { get; } = [];

        public CoopMenu? Look() => Now;

        public Task ShowAsync(CoopMenu room, CancellationToken ct)
        {
            if (Silent)
            {
                throw new ModBridgeException("o jogo fechou");
            }

            Shown.Add(room);
            return Task.CompletedTask;
        }

        public Task OpenAsync(CancellationToken ct) => Do("open");

        public Task InviteAsync(CancellationToken ct) => Do("invite");

        public Task CopyAsync(CancellationToken ct) => Do("copy");

        public Task AnswerAsync(uint peer, bool accept, CancellationToken ct) => Do($"{peer} {accept}");

        public Task LeaveAsync(CancellationToken ct) => Do("leave");

        public void Said(string text) => Heard.Add(text);

        private Task Do(string what)
        {
            if (Refusal is { } why)
            {
                throw new InvalidOperationException(why);
            }

            Done.Add(what);
            return Task.CompletedTask;
        }
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
