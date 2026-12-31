using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ModBridge.Coop;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// O co-op do Cyberpunk inteiro, menos o jogo: dois bridges, a sala em 127.0.0.1, as regras de verdade e, dos dois lados, um jogo de
/// mentira com o mesmo código da DLL (<c>cargo build -p mb-cyberpunk-coop --example jogo_falso</c>). Sem ele, o teste é pulado.
/// </summary>
public sealed class CyberpunkCoopTests
{
    private const int Thug = 0x20;
    private const int Boss = 0x21;
    private const string Chest = "64";
    private const string QuestChest = "65";
    private const string Medicine = "90628141458";
    private const string Pistol = "103941575327";
    private const string Chip = "21474836482";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TwoPlayers_ShareEnemiesAndLoot_ButNeverMissions()
    {
        var bridge = Environment.GetEnvironmentVariable("MODBRIDGE_BRIDGE_EXE");
        var fake = bridge is null ? "" : Path.Combine(FakeGames(bridge!), "jogo_falso.exe");
        Assert.SkipUnless(File.Exists(bridge) && File.Exists(fake), "falta o jogo_falso: compile-o no modbridge-conectores e diga a pasta em MODBRIDGE_FAKE_GAMES");

        await using var a = await Side.OpenAsync(bridge!, fake, "a", 0);
        await using var b = await Side.OpenAsync(bridge!, fake, "b", 1);
        var room = await a.Client.Coop.HostAsync(
            new CoopHostRequest { Session = a.Session.Id, PlayerName = "Ana", Port = FreeUdpPort(), Address = "127.0.0.1", MaxPlayers = 2 }, Ct);
        var rules = new CoopOptions { Loot = LootShare.First, Money = MoneyShare.Split };
        await using var host = a.Play(room, "Ana", rules);
        host.Changed += () =>
        {
            foreach (var ask in host.View.JoinAsks)
            {
                _ = host.ApproveAsync(ask.Peer, true, CancellationToken.None);
            }
        };
        host.Start();
        var joined = await b.Client.Coop.JoinAsync(new CoopJoinRequest { Session = b.Session.Id, PlayerName = "Bia", Invite = room.Invite }, Ct);
        await using var guest = b.Play(joined, "Bia", new CoopOptions());
        guest.Start();

        // O corpo de cada um no jogo do outro, protegido.
        await a.UntilAsync("o corpo da Bia", w => w.Npcs.Any(n => n is { Ours: true, Immortal: true, Name: "Bia" }));
        await b.UntilAsync("o corpo da Ana", w => w.Npcs.Any(n => n is { Ours: true, Immortal: true, Name: "Ana" }));
        a.Say("anda 2");
        await b.UntilAsync("a Ana andou", w => Math.Abs(w.Npcs.First(n => n.Name == "Ana").X - 2) < 0.7);

        // A Bia mata o inimigo comum: quem decide é o jogo da Ana, e ele morre nos dois, sem contar como golpe de nenhum.
        await b.UntilAsync("o inimigo ligado", w => w[Thug].Immortal);
        b.Say($"golpe {Thug} 60");
        await a.UntilAsync("o golpe chegou", w => w[Thug].Health is > 30 and < 50);
        await b.UntilAsync("a vida do host", w => w[Thug].Health is > 30 and < 50);
        b.Say($"golpe {Thug} 500");
        await a.UntilAsync("morreu no host", w => w[Thug] is { Health: 0, Mine: false, Closed: true });
        await b.UntilAsync("morreu no convidado", w => w[Thug] is { Health: 0, Mine: false, Closed: true });

        // Quem pega primeiro leva a pistola; o dinheiro é dividido; o chip da missão não vai para o convidado.
        b.Say("anda 3");
        await Task.Delay(500, Ct);
        b.Say("abre");
        var bag = await b.UntilAsync("o saque da Bia", w => w.Money > 0);
        Assert.Equal(25, bag.Money);
        Assert.Equal(1, bag.Bag[Pistol]);
        Assert.False(bag.Bag.ContainsKey(Chip));
        await a.UntilAsync("a pistola saiu do corpo da Ana", w => !w[Thug].Loot.ContainsKey("Pistola"));
        a.Say("anda 3");
        await Task.Delay(500, Ct);
        a.Say("abre");
        bag = await a.UntilAsync("o saque da Ana", w => w.Money > 0);
        Assert.Equal(25, bag.Money);
        Assert.False(bag.Bag.ContainsKey(Pistol));
        Assert.True(bag.Bag.ContainsKey(Chip), "o chip é da missão da Ana");

        // O baú comum é travado nos dois e dividido, aqui pela mão do VR; o de missão, só no convidado, e fica com o host.
        await b.UntilAsync("os baús da Bia travados", w => w.Chests[Chest].Closed && w.Chests[QuestChest].Closed);
        Assert.True((await a.UntilAsync("o baú da Ana travado", w => w.Chests[Chest].Closed)).Chests is { } ana && !ana[QuestChest].Closed);
        b.Say("anda 20");
        await Task.Delay(500, Ct);
        b.Say("mao 20.3 -0.8 0.9");
        bag = await b.UntilAsync("o remédio da Bia", w => w.Bag.ContainsKey(Medicine));
        Assert.Equal((2, 0), (bag.Bag[Medicine], bag.Chests[Chest].Left));
        await a.UntilAsync("o remédio saiu do baú da Ana", w => w.Chests[Chest].Left == 0);
        b.Say("anda 30");
        await Task.Delay(500, Ct);
        b.Say("abre");
        bag = await b.UntilAsync("o aviso do baú de missão", w => w.Notices.Any(n => n.StartsWith("Isto é de uma missão", StringComparison.Ordinal)));
        Assert.Equal((2, 2), (bag.Bag[Medicine], bag.Chests[QuestChest].Left));
        Assert.Contains("Ana", bag.Marks);
        await a.UntilAsync("a Ana soube da Bia", w => w.Notices.Contains("Bia está na partida."));

        // O alvo da missão: no jogo da Bia o dela não é tocado, e o da Ana não morre pela mão da Bia.
        var doubled = await b.UntilAsync("a cópia do alvo", w => w.Npcs.Any(n => n is { Ours: true, Immortal: true } && n.Name != "Ana"));
        var copy = doubled.Npcs.First(n => n.Ours && n.Name != "Ana").Id;
        for (var i = 0; i < 4; i++)
        {
            b.Say($"golpe {copy} 500");
            await Task.Delay(700, Ct);
        }

        var world = await a.UntilAsync("o alvo sobrevive", w => w[Boss].Health <= 1);
        Assert.Equal(1, world[Boss].Health);
        Assert.Equal(100, (await b.WorldAsync())[Boss].Health);

        // Saiu: os corpos somem e nada fica preso.
        await guest.LeaveAsync();
        await a.UntilAsync("sem o corpo da Bia", w => !w.Npcs.Any(n => n.Ours));
        await b.UntilAsync("tudo solto", w => !w.Npcs.Any(n => n.Ours || n.Immortal || n.Closed) && !w.Chests.Values.Any(c => c.Closed) && w.Marks.Count == 0);
        await a.UntilAsync("o aviso da saída", w => w.Notices.Contains("Bia saiu da sala."));
    }

    private static uint FreeUdpPort()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return (uint)((IPEndPoint)socket.Client.LocalEndPoint!).Port;
    }

    private static int FreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed record Npc(long Id, string Name, double X, double Health, bool Ours, bool Immortal, bool Closed, bool Mine, Dictionary<string, int> Loot);

    private sealed record Box(bool Closed, int Left);

    private sealed record World(List<Npc> Npcs, Dictionary<string, int> Bag, int Money, Dictionary<string, Box> Chests, List<string> Notices, List<string> Marks)
    {
        public Npc this[int id] => Npcs.First(n => n.Id == id);
    }

    /// <summary>Um dos computadores.</summary>
    private sealed class Side : IAsyncDisposable
    {
        private static readonly JsonSerializerOptions s_json = new() { PropertyNameCaseInsensitive = true };
        private readonly List<Process> _processes = [];
        private readonly List<string> _log = [];

        public ModBridgeClient Client { get; private set; } = null!;

        public GameSession Session { get; private set; } = null!;

        private Process Game => _processes[1];

        public static async Task<Side> OpenAsync(string bridge, string fake, string name, int x)
        {
            var side = new Side();
            var (control, link) = (FreeTcpPort(), FreeTcpPort());
            var home = Path.Combine(Path.GetTempPath(), "modbridge-tests", "coop-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(home);
            var process = side.Run(bridge, home,
                "--no-prompt", "--no-media", "--no-vrchat", "--control-tcp", $"127.0.0.1:{control}", "--gamelink", $"127.0.0.1:{link}",
                "--control-pipe", $"modbridge-test-{Guid.NewGuid():N}");
            process.OutputDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            side.Run(fake, home, $"127.0.0.1:{link}", name, x.ToString(CultureInfo.InvariantCulture));
            side.Client = await ModBridgeClient.ConnectAsync(
                new ModBridgeClientOptions { Address = $"tcp://127.0.0.1:{control}", ConnectTimeout = TimeSpan.FromSeconds(30) }, Ct);
            for (var i = 0; ; i++)
            {
                try
                {
                    side.Session = await side.Client.GetSessionAsync("cyberpunk-1", Ct);
                    return side;
                }
                catch (ModBridgeException) when (i < 100)
                {
                    await Task.Delay(100, Ct);
                }
            }
        }

        public CoopPlay Play(CoopRoom room, string name, CoopOptions options)
        {
            var play = new CoopPlay(new SessionGame(Session), new BridgeLink(Client), room, new CoopSelf { Name = name, Token = Guid.NewGuid().ToString("N") }, options);
            play.Log += text =>
            {
                lock (_log)
                {
                    _log.Add(text);
                }
            };
            return play;
        }

        public void Say(string line) => Game.StandardInput.WriteLine(line);

        public async Task<World> WorldAsync()
        {
            Say("ver");
            var line = await Game.StandardOutput.ReadLineAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
            return JsonSerializer.Deserialize<World>(line!, s_json)!;
        }

        public async Task<World> UntilAsync(string what, Func<World, bool> ready)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                var world = await WorldAsync();
                if (ready(world))
                {
                    return world;
                }

                if (clock.Elapsed > TimeSpan.FromSeconds(20))
                {
                    lock (_log)
                    {
                        Assert.Fail($"{what}: {JsonSerializer.Serialize(world)}{Environment.NewLine}{string.Join(Environment.NewLine, _log)}");
                    }
                }

                await Task.Delay(50, Ct);
            }
        }

        private Process Run(string exe, string home, params string[] args)
        {
            var info = new ProcessStartInfo(exe, args)
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            };
            info.Environment["MODBRIDGE_HOME"] = home;
            info.Environment.Remove("MODBRIDGE_CONTROL");
            var process = Process.Start(info)!;
            _processes.Add(process);
            return process;
        }

        public async ValueTask DisposeAsync()
        {
            if (Client is not null)
            {
                await Client.DisposeAsync();
            }

            foreach (var p in _processes)
            {
                p.Kill(entireProcessTree: true);
                p.Dispose();
            }
        }
    }

    // Os jogos de mentira moram no repositório dos conectores.
    private static string FakeGames(string bridge) =>
        Environment.GetEnvironmentVariable("MODBRIDGE_FAKE_GAMES") is { Length: > 0 } folder ? folder : Path.Combine(Path.GetDirectoryName(bridge)!, "examples");
}
