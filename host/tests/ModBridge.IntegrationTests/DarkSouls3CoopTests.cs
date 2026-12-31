using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ModBridge.Coop;
using ModBridge.Protocol.V1;
using ModBridge.Runtime;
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
    private const uint Lift = 14_000_400;
    private const uint Boss = 14_000_800;
    private const uint Bonfire = 14_000_001;
    private const uint OtherBoss = 13_000_800;
    /// <summary>Um vazio que está de pé no jogo de verdade; o outro só aparece mais tarde na história.</summary>
    private const uint Awake = 0x1004002E;
    private const uint Door = 64_000_250;
    private const uint Item = 54_000_010;
    private const uint OtherItem = 54_000_020;

    /// <summary>Onde o jogo de verdade procura o bridge no teste ao vivo.</summary>
    private static int RealGamePort => int.TryParse(Environment.GetEnvironmentVariable("MODBRIDGE_PORTA_AO_VIVO"), out var port) ? port : 59999;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TwoPlayers_ShareEnemiesBossesAndDoors_EachInTheirOwnSave()
    {
        var bridge = Environment.GetEnvironmentVariable("MODBRIDGE_BRIDGE_EXE");
        var fake = bridge is null ? "" : Path.Combine(FakeGames(bridge!), "almas_falsas.exe");
        Assert.SkipUnless(File.Exists(bridge) && File.Exists(fake), "falta o almas_falsas: compile-o no modbridge-conectores e diga a pasta em MODBRIDGE_FAKE_GAMES");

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
        // Com o `fio` construído (`cargo build -p mb-peer --example fio`), os dois conversam por uma internet de 75 ms.
        var wire = Path.Combine(Path.GetDirectoryName(bridge)!, "examples", "fio.exe");
        var invite = File.Exists(wire) ? await a.ReadLineAsync(wire, room.Invite, "75") : room.Invite;
        var joined = await b.Client.Coop.JoinAsync(new CoopJoinRequest { Session = b.Session.Id, PlayerName = "Bia", Invite = invite }, Ct);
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
        await a.UntilAsync("as almas da Ana", w => w.Souls == 60);
        await b.UntilAsync("as almas da Bia", w => w.Souls == 60);

        // O item que a Ana pega, a Bia também recebe; o que as duas pegam, cada uma tem um só.
        a.Say($"pega {Item}");
        await b.UntilAsync("o item da Ana", w => w.Items!.Contains(Item));
        b.Say($"pega {OtherItem}");
        a.Say($"pega {OtherItem}");
        await Task.Delay(1500, Ct);
        Assert.Equal([Item, OtherItem], (await a.WorldAsync()).Items!);
        Assert.Equal([Item, OtherItem], (await b.WorldAsync()).Items!);

        // O elevador sobe com quem chamou e desce com a outra; quem o recebeu não conta de volta.
        a.Say($"elevador {Lift} 0");
        b.Say($"elevador {Lift} 0");
        await Task.Delay(500, Ct);
        a.Say($"elevador {Lift} 1");
        await b.UntilAsync("o elevador subiu na Bia", w => w.Up!.Contains(Lift));
        await Task.Delay(1000, Ct);
        b.Say($"elevador {Lift} 0");
        await a.UntilAsync("o elevador desceu na Ana", w => !w.Up!.Contains(Lift));
        await Task.Delay(1000, Ct);
        Assert.Equal((0, 0), ((await a.WorldAsync()).Up!.Count, (await b.WorldAsync()).Up!.Count));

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

        // As almas do inimigo saíram uma vez só para cada uma.
        Assert.Equal((60, 60), ((await a.WorldAsync()).Souls, (await b.WorldAsync()).Souls));

        // Saiu: os corpos somem.
        await guest.LeaveAsync();
        await a.UntilAsync("sem o corpo da Bia", w => !w.People.Any(p => p.Made));
        await b.UntilAsync("sem o corpo da Ana", w => !w.People.Any(p => p.Made));
    }

    /// <summary>
    /// Num jogo que conta as áreas carregadas: quem nasce num dos dois nasce no outro pela ficha, no lugar em que o jogo a pôs, e é um só.
    /// </summary>
    [Fact]
    public async Task EnemiesOfTheMap_AreBornInTheOtherGame_WhereTheFirstOnePutThem()
    {
        var bridge = Environment.GetEnvironmentVariable("MODBRIDGE_BRIDGE_EXE");
        var fake = bridge is null ? "" : Path.Combine(FakeGames(bridge!), "almas_falsas.exe");
        Assert.SkipUnless(File.Exists(bridge) && File.Exists(fake), "falta o almas_falsas: compile-o no modbridge-conectores e diga a pasta em MODBRIDGE_FAKE_GAMES");

        await using var a = await Side.OpenAsync(bridge!, fake, "Ana", 0, game: "re4:1");
        await using var b = await Side.OpenAsync(bridge!, fake, "Bia", 1, game: "re4:1");
        a.Say("lugares vila");
        b.Say("lugares vila");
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
        var wire = Path.Combine(Path.GetDirectoryName(bridge)!, "examples", "fio.exe");
        var invite = File.Exists(wire) ? await a.ReadLineAsync(wire, room.Invite, "75") : room.Invite;
        var joined = await b.Client.Coop.JoinAsync(new CoopJoinRequest { Session = b.Session.Id, PlayerName = "Bia", Invite = invite }, Ct);
        await using var guest = b.Play(joined, "Bia");
        guest.Start();
        await a.UntilAsync("o corpo da Bia", w => w.Friend is not null);
        await b.UntilAsync("o corpo da Ana", w => w.Friend is not null);
        // Quem nasce com o lugar já aberto veio de um gatilho.
        await Task.Delay(8_000, Ct);

        static void Born(Side side, uint id, int x)
        {
            side.Say($"ficha {id} {x} 1 4 90 vila papel:7");
            side.Say($"inimigo {id} {x} 1 4 500 c1430 Aranha");
        }

        static string Sheet(uint id, int x) => $"{id} [{x}.0, 1.0, 4.0] 90 vila papel:7";

        // Do gatilho da Bia para a Ana, e da Ana para a Bia.
        const uint Spider = 900, Wave = 901, Off = 902, Beaten = 903, Both = 904;
        Born(b, Spider, 30);
        await a.UntilAsync("a aranha no lugar dela", w => w.Births!.Contains(Sheet(Spider, 30)) && Math.Abs(w[Spider].X - 30) < 1);
        Born(a, Wave, 25);
        await b.UntilAsync("o reforço no lugar dele", w => w.Births!.Contains(Sheet(Wave, 25)) && Math.Abs(w[Wave].X - 25) < 1);

        // Com a cena desligada na Ana, ainda não: o pedido se repete.
        a.Say($"cena-desligada {Off} 1");
        Born(b, Off, 28);
        await a.UntilAsync("pedido duas vezes", w => w.Summoned!.Count(id => id == Off) >= 2);
        Assert.DoesNotContain((await a.WorldAsync()).People, p => p.Id == Off);
        a.Say($"cena-desligada {Off} 0");
        await a.UntilAsync("a cena ligou", w => w.People.Any(p => p.Id == Off && Math.Abs(p.X - 28) < 1));

        // Derrotado na Ana; ela carrega um save em que ele vive.
        a.Say($"derrotou {Beaten}");
        Born(b, Beaten, 27);
        await a.UntilAsync("a recusa", w => w.Summoned!.Contains(Beaten));
        await Task.Delay(3_000, Ct);
        Assert.DoesNotContain((await a.WorldAsync()).People, p => p.Id == Beaten);
        a.Say("outro-save");
        await a.UntilAsync("vive no save novo", w => w.People.Any(p => p.Id == Beaten));

        // Os dois jogos o criam no mesmo instante: é um só.
        Born(a, Both, 26);
        Born(b, Both, 26);
        await Task.Delay(6_000, Ct);
        foreach (var side in new[] { a, b })
        {
            var world = await side.WorldAsync();
            Assert.All(new[] { Spider, Wave, Off, Beaten, Both }, id => Assert.Single(world.People, p => p.Id == id));
            Assert.Single(world.People, p => p.Made); // só o corpo do amigo, e nenhuma cópia de inimigo
        }
    }

    /// <summary>
    /// Com o jogo de verdade no lugar da Bia: aberto por quem testa, com a DLL ligada em <c>MODBRIDGE_GAMELINK=127.0.0.1:59999</c>, no Cemitério
    /// das Cinzas e no save de teste. A pasta de <c>MODBRIDGE_DS3_AO_VIVO</c> recebe o que se vê a cada momento.
    /// </summary>
    [Fact]
    public async Task ARealGame_ReceivesAFriend()
    {
        var bridge = Environment.GetEnvironmentVariable("MODBRIDGE_BRIDGE_EXE");
        var notes = Environment.GetEnvironmentVariable("MODBRIDGE_DS3_AO_VIVO");
        Assert.SkipUnless(File.Exists(bridge) && Directory.Exists(notes), "só com o jogo aberto");
        var fake = Path.Combine(FakeGames(bridge!), "almas_falsas.exe");
        await using var b = await Side.OpenAsync(bridge!, null, "Teste", 0);
        await using var a = await Side.OpenAsync(bridge!, fake, "Ana", 0);
        var real = new Real(b.Session, notes!);
        var me = (await real.Game.PlayerAsync(Ct)).Position;
        string At(double x, double z) => FormattableString.Invariant($"{me.X + x:F2} {me.Y:F2} {me.Z + z:F2}");
        a.Say($"poe {0x10068000u} {At(2, 2)}");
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
        var joined = await b.Client.Coop.JoinAsync(new CoopJoinRequest { Session = b.Session.Id, PlayerName = "Teste", Invite = room.Invite }, Ct);
        await using var guest = b.Play(joined, "Teste");
        guest.Start();
        try
        {
            var body = await real.WaitAsync("o corpo da Ana", n => n.Type == "c1280");
            await a.UntilAsync("o corpo de quem joga", w => w.Friend is not null);
            foreach (var (x, z, seconds) in new[] { (-2.0, 3.0, 1.5), (-3.0, -1.0, 1.5), (2.0, 2.0, 2.0), (2.0, 2.0, 1.0) })
            {
                a.Say($"vai {At(x, z)} {seconds.ToString(CultureInfo.InvariantCulture)}");
                for (var i = 0; i < seconds * 5; i++)
                {
                    await Task.Delay(200, Ct);
                    var now = await real.FindAsync(n => n.Id == body.Id);
                    real.Note($"andando para {x} {z}: {(now is null ? "sumiu" : $"{now.Position.X - me.X:F2} {now.Position.Z - me.Z:F2}")}");
                }
            }

            // Quem abriu o jogo golpeia o inimigo de verdade; a Ana, ao lado dele, golpeia o ar.
            real.Note("golpeie o vazio");
            var near = (await real.FindAsync(n => n.Id == $"0x{Awake:x8}"))!.Position;
            a.Say(FormattableString.Invariant($"poe {Awake} {near.X:F2} {near.Y:F2} {near.Z:F2}"));
            a.Say(FormattableString.Invariant($"poe {0x10068000u} {near.X:F2} {near.Y:F2} {near.Z + 1.5:F2}"));
            await Task.Delay(2500, Ct);
            for (var i = 0; i < 3; i++)
            {
                near = (await real.FindAsync(n => n.Id == $"0x{Awake:x8}"))!.Position;
                var friend = (await real.FindAsync(n => n.Id == body.Id))?.Position;
                real.Note($"vazio em {near}, corpo em {friend}");
                a.Say("ataca");
                await Task.Delay(1500, Ct);
                var now = await real.FindAsync(n => n.Id == $"0x{Awake:x8}");
                real.Note($"a imitação do golpe: vazio com {now?.Health}; no jogo da Ana, {(await a.WorldAsync()).People.First(p => p.Id == Awake).Health}");
            }

            for (var i = 0; i < 150 && (await a.WorldAsync()).People.First(p => p.Id == Awake).Health == 400; i++)
            {
                await Task.Delay(100, Ct);
            }

            real.Note($"depois do golpe de quem joga, no jogo da Ana: {(await a.WorldAsync()).People.First(p => p.Id == Awake).Health}, e aqui {(await real.FindAsync(n => n.Id == $"0x{Awake:x8}"))?.Health}");
            Assert.NotEqual(400, (await a.WorldAsync()).People.First(p => p.Id == Awake).Health);
            a.Say($"golpe {Awake} 100");
            await real.WaitAsync("a vida do inimigo é a do jogo da Ana", n => n.Id == $"0x{Awake:x8}" && n.Health / n.MaxHealth < 0.76);
            a.Say($"golpe {Awake} 900");
            await real.WaitAsync("o inimigo caiu", n => n.Id == $"0x{Awake:x8}" && !n.Alive);
            a.Say($"marca {Door}");
            a.Say($"marca {OtherBoss}");
            await a.UntilAsync("tempo de gravar", _ => guest.View.Progress is { } p && p.Items.Count(i => i.Result == Coop.Rules.ProgressResult.Applied) == 2);
            real.Note("porta e chefe gravados no save de verdade: " + string.Join("; ", guest.View.Progress!.Items.Select(i => i.Name)));
            Assert.True(b.HasCopy);

            // Quem abriu o jogo ainda tem tempo de olhar, andar e golpear.
            var last = "";
            for (var i = 0; i < 400 && !File.Exists(Path.Combine(notes!, "larga-coop")); i++)
            {
                await Task.Delay(100, Ct);
                var w = await a.WorldAsync();
                var line = $"quem joga, no jogo da Ana: {w.Friend?.X - me.X:F1} golpes {w.Friend?.Strikes} marcas {string.Join(',', w.Marks)}";
                if (line != last)
                {
                    real.Note(last = line);
                }
            }

            await guest.LeaveAsync();
            await Task.Delay(700, Ct);
            real.Note((await real.FindAsync(n => n.Id == body.Id)) is null ? "o corpo sumiu no fim" : "O CORPO FICOU");
            Assert.Null(await real.FindAsync(n => n.Id == body.Id));
        }
        finally
        {
            real.Note(string.Join(" | ", guest.View.Lines.Select(l => l.Text)) + " | problema: " + guest.View.Progress?.Problem);
            real.Note(string.Join(" | ", guest.View.Progress?.Items.Select(i => $"{i.Name}: {i.Result}") ?? []));
            real.Note(b.LogText);
        }
    }

    /// <summary>O mesmo, com o jogo de verdade hospedando e a Ana como convidada. Quem abriu o jogo liga nele a marca <c>64000250</c> e derrota o vazio
    /// quando as anotações pedirem.</summary>
    [Fact]
    public async Task ARealGame_HostsAFriend()
    {
        var bridge = Environment.GetEnvironmentVariable("MODBRIDGE_BRIDGE_EXE");
        var notes = Environment.GetEnvironmentVariable("MODBRIDGE_DS3_AO_VIVO");
        Assert.SkipUnless(File.Exists(bridge) && Directory.Exists(notes), "só com o jogo aberto");
        var fake = Path.Combine(FakeGames(bridge!), "almas_falsas.exe");
        await using var b = await Side.OpenAsync(bridge!, null, "Teste", 0);
        await using var a = await Side.OpenAsync(bridge!, fake, "Ana", 0);
        var real = new Real(b.Session, notes!);
        var id = $"0x{Awake:x8}";
        var near = (await real.FindAsync(n => n.Id == id))!.Position;
        string At(double z) => FormattableString.Invariant($"{near.X:F2} {near.Y:F2} {near.Z + z:F2}");
        a.Say($"poe {Awake} {At(0)}");
        a.Say($"poe {0x10068000u} {At(1.5)}");
        var room = await b.Client.Coop.HostAsync(
            new CoopHostRequest { Session = b.Session.Id, PlayerName = "Teste", Port = FreeUdpPort(), Address = "127.0.0.1", MaxPlayers = 2 }, Ct);
        await using var host = b.Play(room, "Teste");
        host.Changed += () =>
        {
            foreach (var ask in host.View.JoinAsks)
            {
                _ = host.ApproveAsync(ask.Peer, true, CancellationToken.None);
            }
        };
        host.Start();
        var joined = await a.Client.Coop.JoinAsync(new CoopJoinRequest { Session = a.Session.Id, PlayerName = "Ana", Invite = room.Invite }, Ct);
        await using var guest = a.Play(joined, "Ana");
        guest.Start();
        try
        {
            var body = await real.WaitAsync("o corpo da Ana no jogo de quem hospeda", n => n.Type == "c1280");
            await a.UntilAsync("o corpo de quem hospeda", w => w.Friend is not null);
            real.Note("no jogo da Ana: " + string.Join(", ", (await a.WorldAsync()).People.Select(p => $"{p.Id:x8} {p.Name} {p.Health}{(p.Friend ? " amigo" : p.Made ? " criado" : "")}")));
            await a.UntilAsync("a vida do inimigo de quem hospeda", w => w[Awake].Health is > 0);
            await Task.Delay(1500, Ct);

            // 100 de 400 no jogo dela é um quarto da vida do inimigo de verdade.
            a.Say($"golpe {Awake} 100");
            await real.WaitAsync("o golpe da Ana feriu o inimigo de verdade", n => n.Id == id && n.Alive && n.Health / n.MaxHealth is > 0.7 and < 0.8);
            real.Note("golpeie o vazio");
            await a.UntilAsync("a morte no jogo de quem hospeda", w => w[Awake].Health <= 0, 45);
            real.Note($"o inimigo caiu nos dois: aqui {(await real.FindAsync(n => n.Id == id))?.Health}, no jogo da Ana {(await a.WorldAsync())[Awake].Health}");
            real.Note("ligue a porta");
            await a.UntilAsync("a porta de quem hospeda", w => w.Marks.Contains(Door), 45);
            real.Note($"a porta de quem hospeda está no save da Ana, com cópia feita: {a.HasCopy}");
            Assert.True(a.HasCopy);
            a.Say($"marca {OtherBoss}");
            await a.UntilAsync("o chefe da Ana no save de verdade", _ => host.View.Progress is { } p && p.Items.Any(i => i.Result == Coop.Rules.ProgressResult.Applied));
            real.Note("a marca da Ana foi gravada no save de quem hospeda");
            Assert.True(b.HasCopy);

            await guest.LeaveAsync();
            await Task.Delay(1500, Ct);
            var left = await real.FindAsync(n => n.Id == body.Id);
            real.Note(left is null ? "o corpo sumiu no fim" : "O CORPO FICOU");
            Assert.Null(left);
        }
        finally
        {
            real.Note(string.Join(" | ", host.View.Lines.Select(l => l.Text)) + " | problema: " + host.View.Progress?.Problem);
            real.Note(string.Join(" | ", host.View.Progress?.Items.Select(i => $"{i.Name}: {i.Result}") ?? []));
        }
    }

    /// <summary>
    /// O jogo de verdade como convidado de uma sala de verdade, com uma internet de mentira no meio (<c>cargo build -p mb-peer --example fio</c>).
    /// Quem testa manda ordens por <c>ordens.txt</c>, na pasta de <c>MODBRIDGE_DS3_AO_VIVO</c>, e lê <c>respostas.txt</c>; <c>rede.txt</c> guarda o que mudou
    /// e quando. A sala continua aberta se o jogo fechar: ao reabrir, <c>entra</c> volta para a mesma. Ordens: <c>ana ...</c> (ao jogo falso),
    /// <c>copia 0xID</c> (o inimigo de verdade, igual no jogo da Ana), <c>vigia 0xID</c>, <c>entra</c>, <c>leva X Y Z</c> (quem joga), <c>nasce TIPO X Y Z</c> (um inimigo dele), <c>conta</c> e
    /// <c>fim</c>. <c>hospeda</c> troca os papéis: a sala passa a ser do jogo de verdade, e a Ana entra nela (<c>hospeda devagar</c>: só
    /// depois de aceita pelo menu do jogo). <c>menu</c> liga a sala ao menu dentro do jogo. Serve também ao Resident Evil 4, com
    /// <c>MODBRIDGE_JOGO_FALSO</c> e <c>MODBRIDGE_PORTA_AO_VIVO</c>.
    /// </summary>
    [Fact]
    public async Task ARealGame_OverAWiredNetwork()
    {
        var bridge = Environment.GetEnvironmentVariable("MODBRIDGE_BRIDGE_EXE");
        var notes = Environment.GetEnvironmentVariable("MODBRIDGE_DS3_AO_VIVO");
        var examples = bridge is null ? "" : Path.Combine(FakeGames(bridge!));
        Assert.SkipUnless(File.Exists(Path.Combine(notes ?? "", "rede-de-verdade")), "só com quem testa mandando as ordens");
        await using var a = await Side.OpenAsync(bridge!, Path.Combine(examples, "almas_falsas.exe"), "Ana", 0);
        await using var b = await Side.OpenAsync(bridge!, null, "Teste", 0, wait: false);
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
        var invite = await a.ReadLineAsync(Path.Combine(examples, "fio.exe"), room.Invite, "75");
        var (orders, answers, log) = (Path.Combine(notes!, "ordens.txt"), Path.Combine(notes!, "respostas.txt"), Path.Combine(notes!, "rede.txt"));
        void Note(string text) => File.AppendAllText(log, $"{DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0:F2} {text}{Environment.NewLine}");
        CoopPlay? guest = null;
        CoopPlay? visitor = null;
        var (watched, last) = (0u, "");
        MenuDesk? menu = null;
        try
        {
            Note("sala aberta");
            await File.WriteAllTextAsync(Path.Combine(notes!, "sala-pronta"), "", Ct);
            while (true)
            {
                await Task.Delay(30, Ct);
                try
                {
                    await (menu?.StepAsync(Ct) ?? Task.CompletedTask);
                }
                catch (ModBridgeException)
                {
                    // o jogo fechou ou está carregando
                }

                if (watched != 0 && guest is not null)
                {
                    try
                    {
                        var id = $"0x{watched:x8}";
                        var here = (await new SessionGame(b.Session).NpcsAsync(Ct)).FirstOrDefault(n => n.Id == id);
                        var there = (await a.WorldAsync()).People.FirstOrDefault(p => p.Id == watched);
                        var now = FormattableString.Invariant($"{id}: aqui {here?.Health}, no host {there?.Health}");
                        if (now != last)
                        {
                            Note(last = now);
                        }
                    }
                    catch (ModBridgeException)
                    {
                        // o jogo fechou ou está carregando
                    }
                }

                if (!File.Exists(orders))
                {
                    continue;
                }

                var said = new List<string>();
                string[] todo;
                try
                {
                    todo = await File.ReadAllLinesAsync(orders, Ct);
                    File.Delete(orders);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    continue; // ainda sendo gravado: fica para a próxima volta
                }

                foreach (var line in todo)
                {
                    var (order, rest) = line.Trim().Split(' ', 2) is [var first, var other] ? (first, other) : (line.Trim(), "");
                    try
                    {
                        switch (order)
                        {
                            case "ana":
                                a.Say(rest);
                                break;
                            case "vigia":
                                (watched, last) = (Convert.ToUInt32(rest, 16), "");
                                break;
                            case "copia":
                                var real = guest is null ? throw new InvalidOperationException("falta entrar") : (await new SessionGame(b.Session).NpcsAsync(Ct)).First(n => n.Id == rest);
                                a.Say(FormattableString.Invariant(
                                    $"inimigo {Convert.ToUInt32(rest, 16)} {real.Position.X:F2} {real.Position.Y:F2} {real.Position.Z:F2} {real.MaxHealth:F0} {real.Extra["record"].AsString()}"));
                                said.Add($"{real.Name} {real.Health}/{real.MaxHealth} em {real.Position}");
                                break;
                            case "entra":
                                if (guest is not null)
                                {
                                    await guest.LeaveAsync();
                                    await guest.DisposeAsync();
                                }

                                await b.FindGameAsync();
                                var joined = await b.Client.Coop.JoinAsync(new CoopJoinRequest { Session = b.Session.Id, PlayerName = "Teste", Invite = invite }, Ct);
                                guest = b.Play(joined, "Teste", "o-mesmo-de-antes");
                                guest.Start();
                                Note($"entrou com a sessão {b.Session.Id}");
                                break;
                            case "leva":
                                var to = rest.Split(' ').Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray();
                                await b.FindGameAsync();
                                await b.Session.Player.TeleportAsync(new Vec3(to[0], to[1], to[2]), ct: Ct);
                                break;
                            case "nasce":
                                var born = rest.Split(' ');
                                double Metres(int i) => double.Parse(born[i], CultureInfo.InvariantCulture);
                                var spawn = new CoopPuppetSpawn { Key = CoopKeys.Enemy(0x4000), Base = born[0], Position = new Vec3(Metres(1), Metres(2), Metres(3)) };
                                said.Add($"{await b.Session.Coop.ControlAsync(new CoopRequest { PuppetSpawn = spawn }, Ct)}");
                                break;
                            case "hospeda":
                                if (guest is not null)
                                {
                                    await guest.LeaveAsync();
                                    await guest.DisposeAsync();
                                }

                                await host.LeaveAsync();
                                await b.FindGameAsync();
                                var mine = await b.Client.Coop.HostAsync(
                                    new CoopHostRequest { Session = b.Session.Id, PlayerName = "Teste", Port = FreeUdpPort(), Address = "127.0.0.1", MaxPlayers = 2 }, Ct);
                                var opened = guest = b.Play(mine, "Teste");
                                opened.Changed += () =>
                                {
                                    foreach (var ask in rest == "devagar" ? [] : opened.View.JoinAsks)
                                    {
                                        _ = opened.ApproveAsync(ask.Peer, true, CancellationToken.None);
                                    }
                                };
                                opened.Start();
                                var through = await b.ReadLineAsync(Path.Combine(examples, "fio.exe"), mine.Invite, "75");
                                var visiting = a.Client.Coop.JoinAsync(new CoopJoinRequest { Session = a.Session.Id, PlayerName = "Ana", Invite = through }, Ct);
                                if (rest == "devagar")
                                {
                                    _ = visiting.ContinueWith(
                                        t =>
                                        {
                                            if (t.IsCompletedSuccessfully)
                                            {
                                                visitor = a.Play(t.Result, "Ana");
                                                visitor.Start();
                                            }

                                            Note(t.IsCompletedSuccessfully ? "a Ana entrou" : $"a Ana não entrou: {t.Exception?.InnerException?.Message}");
                                        },
                                        TaskScheduler.Default);
                                    break;
                                }

                                visitor = a.Play(await visiting, "Ana");
                                visitor.Start();
                                break;
                            case "menu":
                                await b.FindGameAsync();
                                menu = new MenuDesk(new MenuDoor(b.Session, () => guest, () => guest = null, Note));
                                _ = b.HearMenuAsync(menu, Ct);
                                break;
                            case "vr":
                                var seen = (await a.WorldAsync()).Friend?.Vr ?? [];
                                said.Add($"no jogo da Ana chegam cabeça, mão esquerda e direita: {string.Join(' ', seen)}; na sala dela, joga em VR: " +
                                    string.Join(", ", (visitor ?? host).View.Players.Select(p => $"{p.Name} {p.Hands}")));
                                break;
                            case "conta":
                                foreach (var (who, play) in new[] { ("aqui", guest), ("no jogo da Ana", visitor ?? host) })
                                {
                                    said.Add($"{who}: ping {string.Join('/', play?.View.Players.Select(p => p.RttMs) ?? [])} | " +
                                        string.Join("; ", play?.View.Progress?.Items.Select(i => $"{i.Name}={i.Result}") ?? []));
                                    said.Add($"{who}, as falas: " + string.Join(" | ", play?.View.Lines.TakeLast(6).Select(l => l.Text) ?? []) + $" | problema: {play?.View.Problem} {play?.View.Progress?.Problem}");
                                }

                                said.Add($"avisos daqui: {b.LogText}");
                                said.Add($"avisos da Ana: {a.LogText}");
                                said.Add("quem o jogo de verdade vê: " + string.Join(", ", (await b.Session.Npcs.ListAsync(ct: Ct)).Select(p =>
                                    $"{p.Id} {p.Type} {p.Health:F0} {(p.Alive ? "" : "morto ")}{(p.IsHostile ? "inimigo " : "")}em '{p.World}' {p.Position}")));
                                var world = await a.WorldAsync();
                                said.Add($"marcas no jogo da Ana: {string.Join(',', world.Marks)}; itens: {string.Join(',', world.Items ?? [])}; almas {world.Souls}; escondidos: {string.Join(',', world.Hidden ?? [])}; chamados: {string.Join(',', world.Summoned ?? [])}");
                                said.Add(string.Join(", ", world.People.Select(p => $"{p.Id:x8} {p.Name} {p.Health} x {p.X:F1}{(p.Friend ? " amigo" : "")}")));
                                break;
                            case "fim":
                                return;
                        }

                        said.Add($"{order}: feito");
                    }
                    catch (Exception e) when (e is ModBridgeException or InvalidOperationException or TimeoutException)
                    {
                        said.Add($"{order}: {e.Message}");
                    }
                }

                Note(string.Join(" / ", todo));
                await File.WriteAllLinesAsync(answers + ".novo", said, Ct);
                File.Move(answers + ".novo", answers, overwrite: true);
            }
        }
        finally
        {
            Note($"fim. Avisos daqui: {b.LogText}. Do host: {a.LogText}");
            if (visitor is not null)
            {
                await visitor.DisposeAsync();
            }

            if (guest is not null)
            {
                await guest.DisposeAsync();
            }
        }
    }

    /// <summary>O que o menu do jogo pede vale na sala de teste. Nada sai daqui: a loja não abre, e a área de transferência não é tocada.</summary>
    private sealed class MenuDoor(GameSession game, Func<CoopPlay?> room, Action gone, Action<string> note) : IMenuDoor
    {
        public CoopMenu? Look() => game.Capabilities.Has(CapabilityNames.CoopMenu)
            ? MenuDesk.Of(room()?.View, false, game.Capabilities.Has(CapabilityNames.CoopInvite)) : null;

        public Task ShowAsync(CoopMenu now, CancellationToken ct) => game.Coop.ShowMenuAsync(now, ct);

        public Task OpenAsync(CancellationToken ct) => Told("abrir");

        public Task InviteAsync(CancellationToken ct) => Told("convidar");

        public Task CopyAsync(CancellationToken ct) => Told("copiar");

        public async Task AnswerAsync(uint peer, bool accept, CancellationToken ct)
        {
            note($"menu: responder {accept}");
            await (room() ?? throw new InvalidOperationException("Não há sala aberta.")).ApproveAsync(peer, accept, ct);
        }

        public async Task LeaveAsync(CancellationToken ct)
        {
            note("menu: sair");
            if (room() is { } open)
            {
                gone();
                await open.LeaveAsync();
                await open.DisposeAsync();
            }
        }

        public void Said(string text) => note($"menu, dito no jogo: {text}");

        private Task Told(string what)
        {
            note($"menu: {what}");
            return Task.CompletedTask;
        }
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

    private sealed record Person(uint Id, string Name, double X, double Health, bool Friend, bool Made, int Strikes, List<bool>? Vr = null);

    private sealed record World(List<Person> People, List<uint> Marks, List<string> Said, int Souls = 0, List<uint>? Items = null, List<uint>? Up = null, List<uint>? Hidden = null, List<uint>? Summoned = null, List<string>? Births = null)
    {
        public Person this[uint id] => People.First(p => p.Id == id);

        public Person? Friend => People.FirstOrDefault(p => p.Friend);
    }

    /// <summary>O jogo de verdade e as anotações do que se vê nele.</summary>
    private sealed class Real(GameSession session, string notes)
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        public SessionGame Game { get; } = new(session);

        public void Note(string text) => File.AppendAllText(Path.Combine(notes, "vivo-coop.txt"), $"{_clock.Elapsed.TotalSeconds:F1} {text}{Environment.NewLine}");

        public async Task<EntityState?> FindAsync(Func<EntityState, bool> which) => (await Game.NpcsAsync(Ct)).FirstOrDefault(which);

        public async Task<EntityState> WaitAsync(string what, Func<EntityState, bool> which)
        {
            for (var i = 0; i < 200; i++)
            {
                if (await FindAsync(which) is { } found)
                {
                    Note($"{what}: {found.Health}/{found.MaxHealth} em {found.Position}");
                    return found;
                }

                await Task.Delay(100, Ct);
            }

            throw new InvalidOperationException(what);
        }
    }

    /// <summary>A cópia do save, numa pasta do teste.</summary>
    private sealed class Copier(string root) : ICoopSaves
    {
        public Task<string> CopyAsync(CoopSaveSource? game, CancellationToken ct) => game is null
            ? throw new IOException("sem a pasta dos saves")
            : Task.FromResult(SaveBackups.Create("darksouls3", game.Directory, game.Files, root, DateTimeOffset.Now).Folder);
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

        public static async Task<Side> OpenAsync(string bridge, string? fake, string name, int x, bool wait = true, string? game = null)
        {
            var side = new Side { _game = game };
            var (control, link) = (FreeTcpPort(), fake is null ? RealGamePort : FreeTcpPort());
            Directory.CreateDirectory(side.Saves);
            await File.WriteAllTextAsync(Path.Combine(side.Saves, "DS30000.sl2"), "save de mentira", Ct);
            var process = side.Run(bridge,
                "--no-prompt", "--no-media", "--no-vrchat", "--control-tcp", $"127.0.0.1:{control}", "--gamelink", $"127.0.0.1:{link}",
                "--control-pipe", $"modbridge-test-{Guid.NewGuid():N}");
            process.OutputDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            if (fake is not null)
            {
                side.Run(fake, $"127.0.0.1:{link}", name, x.ToString(CultureInfo.InvariantCulture));
            }

            side.Client = await ModBridgeClient.ConnectAsync(
                new ModBridgeClientOptions { Address = $"tcp://127.0.0.1:{control}", ConnectTimeout = TimeSpan.FromSeconds(30) }, Ct);
            if (wait)
            {
                await side.FindGameAsync();
            }

            return side;
        }

        /// <summary>O que a pessoa escolhe no menu dentro do jogo.</summary>
        public async Task HearMenuAsync(MenuDesk desk, CancellationToken ct)
        {
            await foreach (var e in Session.SubscribeAsync(EventFilter.ForTypes(EventTypes.CoopMenu), ct))
            {
                await desk.DoAsync(e.GetString("action") ?? "", e.GetString("peer") ?? "", ct);
            }
        }

        /// <summary>O jogo ligado agora: cada vez que ele abre é outra sessão.</summary>
        public async Task FindGameAsync()
        {
            for (var i = 0; ; i++)
            {
                try
                {
                    Session = await Client.GetSessionAsync(null, Ct);
                    return;
                }
                catch (ModBridgeException) when (i < 100)
                {
                    await Task.Delay(100, Ct);
                }
            }
        }

        /// <summary>Abre um programa de apoio, que fica aberto, e lê a primeira linha dele.</summary>
        public async Task<string> ReadLineAsync(string exe, params string[] args) =>
            await Run(exe, args).StandardOutput.ReadLineAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct) ?? "";

        public CoopPlay Play(CoopRoom room, string name, string? token = null)
        {
            var me = new CoopSelf { Name = name, Token = token ?? Guid.NewGuid().ToString("N") };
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

        public string LogText
        {
            get
            {
                lock (_log)
                {
                    return string.Join(" | ", _log);
                }
            }
        }

        public void Say(string line) => Game.StandardInput.WriteLine(line);

        public async Task<World> WorldAsync()
        {
            Say("ver");
            var line = await Game.StandardOutput.ReadLineAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
            return JsonSerializer.Deserialize<World>(line!, s_json)!;
        }

        public async Task<World> UntilAsync(string what, Func<World, bool> ready, int seconds = 20)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                var world = await WorldAsync();
                if (ready(world))
                {
                    return world;
                }

                if (clock.Elapsed > TimeSpan.FromSeconds(seconds))
                {
                    lock (_log)
                    {
                        Assert.Fail($"{what}: {JsonSerializer.Serialize(world)}{Environment.NewLine}{string.Join(Environment.NewLine, _log)}");
                    }
                }

                await Task.Delay(50, Ct);
            }
        }

        private string? _game;

        private Process Run(string exe, params string[] args)
        {
            var info = new ProcessStartInfo(exe, args)
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            };
            info.Environment["MODBRIDGE_HOME"] = _home;
            info.Environment["MODBRIDGE_SAVES_FALSOS"] = Saves;
            info.Environment.Remove("MODBRIDGE_CONTROL");
            if (_game is not null)
            {
                info.Environment["MODBRIDGE_JOGO_FALSO"] = _game;
            }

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
