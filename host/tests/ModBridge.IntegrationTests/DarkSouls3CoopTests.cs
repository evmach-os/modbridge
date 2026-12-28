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
/// O co-op do Dark Souls III inteiro, menos o jogo: dois bridges, a sala em 127.0.0.1, as regras de verdade e, dos dois lados, um jogo
/// de mentira com o mesmo código da DLL (<c>cargo build -p mb-darksouls3-coop --example almas_falsas</c>). Sem ele, o teste é pulado.
/// </summary>
public sealed class DarkSouls3CoopTests
{
    private const uint Hollow = 0x10040044;
    private const uint Boss = 14_000_800;
    private const uint Bonfire = 14_000_001;
    private const uint Door = 64_000_250;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TwoPlayers_ShareEnemiesBossesAndDoors_EachInTheirOwnSave()
    {
        var bridge = Environment.GetEnvironmentVariable("MODBRIDGE_BRIDGE_EXE");
        var fake = bridge is null ? "" : Path.Combine(Path.GetDirectoryName(bridge)!, "examples", "almas_falsas.exe");
        Assert.SkipUnless(File.Exists(bridge) && File.Exists(fake), "falta o almas_falsas ao lado do bridge de MODBRIDGE_BRIDGE_EXE");

        await using var a = await Side.OpenAsync(bridge!, fake, "Ana", 0);
        await using var b = await Side.OpenAsync(bridge!, fake, "Bia", 1);
        var room = await a.Client.Coop.HostAsync(
            new CoopHostRequest { Session = a.Session.Id, PlayerName = "Ana", Port = FreeUdpPort(), Address = "127.0.0.1", MaxPlayers = 2 }, Ct);
        await using var host = a.Play(room, "Ana");
        host.Changed += () =>
        {
            foreach (var ask in host.View.JoinAsks)
            {
                _ = host.ApproveAsync(ask.Peer, true, CancellationToken.None);
            }
        };
        host.Start();
        var joined = await b.Client.Coop.JoinAsync(new CoopJoinRequest { Session = b.Session.Id, PlayerName = "Bia", Invite = room.Invite }, Ct);
        await using var guest = b.Play(joined, "Bia");
        guest.Start();

        // O corpo de cada um no jogo do outro.
        await a.UntilAsync("o corpo da Bia", w => w.Friend is not null);
        await b.UntilAsync("o corpo da Ana", w => w.Friend is not null);
        a.Say("vai 4 0 0 1");
        await b.UntilAsync("a Ana andou", w => Math.Abs(w.Friend!.X - 4) < 0.7);

        // A Bia fere e derrota o inimigo: vale a vida do jogo da Ana, e ele cai nos dois.
        await Task.Delay(1500, Ct);
        b.Say($"golpe {Hollow} 100");
        await a.UntilAsync("o golpe chegou", w => w[Hollow].Health == 300);
        await b.UntilAsync("a vida da Ana", w => w[Hollow].Health == 300);
        a.Say($"golpe {Hollow} 100");
        await b.UntilAsync("o golpe da Ana", w => w[Hollow].Health == 200);
        b.Say($"golpe {Hollow} 900");
        await a.UntilAsync("caiu no jogo da Ana", w => w[Hollow].Health == 0);
        await b.UntilAsync("caiu no jogo da Bia", w => w[Hollow].Health == 0);

        // O chefe da Ana e a porta da Bia valem para as duas; a fogueira, com o jogo carregando, espera.
        a.Say($"marca {Boss}");
        await b.UntilAsync("o chefe no save da Bia", w => w.Marks.Contains(Boss));
        b.Say($"marca {Door}");
        await a.UntilAsync("a porta no save da Ana", w => w.Marks.Contains(Door));
        b.Say("carrega 1");
        await Task.Delay(300, Ct);
        a.Say($"marca {Bonfire}");
        await Task.Delay(1500, Ct);
        Assert.DoesNotContain(Bonfire, (await b.WorldAsync()).Marks);
        b.Say("carrega 0");
        await b.UntilAsync("a fogueira depois de carregar", w => w.Marks.Contains(Bonfire));
        Assert.True(b.HasCopy, "a cópia do save vem antes da primeira gravação");
        Assert.DoesNotContain(host.View.Log, l => l.Text.Contains("erro", StringComparison.OrdinalIgnoreCase));

        // Saiu: os corpos somem.
        await guest.LeaveAsync();
        await a.UntilAsync("sem o corpo da Bia", w => !w.People.Any(p => p.Made));
        await b.UntilAsync("sem o corpo da Ana", w => !w.People.Any(p => p.Made));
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

    private sealed record Person(uint Id, string Name, double X, double Health, bool Friend, bool Made);

    private sealed record World(List<Person> People, List<uint> Marks, List<string> Said)
    {
        public Person this[uint id] => People.First(p => p.Id == id);

        public Person? Friend => People.FirstOrDefault(p => p.Friend);
    }

    /// <summary>Um dos computadores.</summary>
    private sealed class Side : IAsyncDisposable
    {
        private static readonly JsonSerializerOptions s_json = new() { PropertyNameCaseInsensitive = true };
        private readonly List<Process> _processes = [];
        private readonly List<string> _log = [];
        private readonly string _home = Path.Combine(Path.GetTempPath(), "modbridge-tests", "ds3-coop-" + Guid.NewGuid().ToString("N"));

        public ModBridgeClient Client { get; private set; } = null!;

        public GameSession Session { get; private set; } = null!;

        public bool HasCopy => Directory.Exists(Copies) && Directory.EnumerateFiles(Copies, "DS30000.sl2", SearchOption.AllDirectories).Any();

        private string Saves => Path.Combine(_home, "saves");

        private string Copies => Path.Combine(_home, "copias");

        private Process Game => _processes[1];

        public static async Task<Side> OpenAsync(string bridge, string fake, string name, int x)
        {
            var side = new Side();
            var (control, link) = (FreeTcpPort(), FreeTcpPort());
            Directory.CreateDirectory(side.Saves);
            await File.WriteAllTextAsync(Path.Combine(side.Saves, "DS30000.sl2"), "save de mentira", Ct);
            var process = side.Run(bridge,
                "--no-prompt", "--no-media", "--no-vrchat", "--control-tcp", $"127.0.0.1:{control}", "--gamelink", $"127.0.0.1:{link}",
                "--control-pipe", $"modbridge-test-{Guid.NewGuid():N}");
            process.OutputDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            side.Run(fake, $"127.0.0.1:{link}", name, x.ToString(CultureInfo.InvariantCulture));
            side.Client = await ModBridgeClient.ConnectAsync(
                new ModBridgeClientOptions { Address = $"tcp://127.0.0.1:{control}", ConnectTimeout = TimeSpan.FromSeconds(30) }, Ct);
            for (var i = 0; ; i++)
            {
                try
                {
                    side.Session = await side.Client.GetSessionAsync("darksouls3-1", Ct);
                    return side;
                }
                catch (ModBridgeException) when (i < 100)
                {
                    await Task.Delay(100, Ct);
                }
            }
        }

        public CoopPlay Play(CoopRoom room, string name)
        {
            var me = new CoopSelf { Name = name, Token = Guid.NewGuid().ToString("N") };
            var play = new CoopPlay(new SessionGame(Session), new BridgeLink(Client), room, me, new CoopOptions(), saves: new Copier(Copies));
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

        private Process Run(string exe, params string[] args)
        {
            var info = new ProcessStartInfo(exe, args)
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            };
            info.Environment["MODBRIDGE_HOME"] = _home;
            info.Environment["MODBRIDGE_SAVES_FALSOS"] = Saves;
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
}
