using ModBridge.Coop.Rules;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Coop.Tests;

/// <summary>As regras das seis formas (§26.8), sem sala: o livro, os valores, a comparação e o registro em disco.</summary>
public sealed class CampaignTests
{
    private static readonly DateTimeOffset s_now = DateTimeOffset.UnixEpoch;

    private static CoopProgressInfo Line(string key, string shape, uint state = 0, uint max = 1) =>
        new(key, shape == CoopProgressShapes.Grant ? CoopProgressKinds.Loot : CoopProgressKinds.Milestone, key, state, max) { Shape = shape, Topic = CoopProgressTopics.Main };

    private static CoopProgressInfo Fate(string choice = "") =>
        Line("destino", CoopProgressShapes.Choice) with { Choice = choice, State = choice.Length > 0 ? 1u : 0, Paths = [new("poupar", "Poupar"), new("matar", "Matar")] };

    private static ProgressMark Chose(string path, string who = "a") => new("destino", 1, who) { Choice = path };

    private static ProgressBook Book(bool host, params CoopProgressInfo[] lines)
    {
        var book = new ProgressBook { IsHost = host };
        Learn(book, lines);
        return book;
    }

    private static void Learn(ProgressBook book, params CoopProgressInfo[] lines) => book.Learn(lines, (CoopProgressInfo _) => true, false, s_now);

    // ------------------------------------------------------------ escolha

    [Fact]
    public void Choice_TheFirstToReachTheHostWins_AndIsNeverSwapped()
    {
        var host = Book(true, Fate());
        Assert.True(host.Arrived(Chose("poupar", "Ana"), true, s_now));
        Assert.False(host.Arrived(Chose("matar", "Bia"), true, s_now));
        Assert.Equal("poupar", host.Winner("destino", "eu")!.Choice);
        Assert.False(host.Arrived(Chose("fugir"), true, s_now), "caminho que não existe");

        // A Bia já tinha escolhido no jogo dela: o save dela fica como está.
        var bia = Book(false, Fate());
        Assert.NotNull(bia.Happened("destino", 1, "Bia", true, s_now, choice: "matar"));
        Assert.True(bia.Arrived(host.Winner("destino", "eu")!, true, s_now));
        Assert.Equal(ProgressResult.Different, bia.Entries.Single().Result);
        Assert.Empty(bia.ToWrite());
    }

    [Fact]
    public void Choice_WhatDependsOnAnotherPath_StaysInTheHostsWorld()
    {
        var after = Line("depois", CoopProgressShapes.Mark) with { Needs = ["destino"] };
        var later = Line("bem-depois", CoopProgressShapes.Mark) with { Needs = ["depois"] };
        var free = Line("solta", CoopProgressShapes.Mark);
        var book = Book(false, Fate("matar"), after, later, free);
        var seen = book.CompareWith([Chose("poupar"), new("depois", 1), new("de-outro-mod", 1)]);
        Assert.Equal(["destino"], seen.Different);
        Assert.Equal((1, 0, 1), (seen.HostAhead, seen.YouAhead, seen.NotHere));
        Assert.Equal("Vocês fizeram uma escolha diferente.", seen.Text);
        foreach (var key in new[] { "depois", "bem-depois", "solta" })
        {
            Assert.True(book.Arrived(new(key, 1, "host"), true, s_now));
        }

        Assert.Equal("solta", Assert.Single(book.ToWrite()).Info.Key);
        Assert.Equal(2, book.Entries.Count(e => e.Result == ProgressResult.HostOnly));
    }

    // ------------------------------------------------------------ etapa

    [Fact]
    public void Stage_GoesOneAtATime_AndWaitsForWhatComesBefore()
    {
        var first = Line("chave", CoopProgressShapes.Mark);
        var quest = Line("missao", CoopProgressShapes.Stage, 1, 5) with { Needs = ["chave"] };
        var book = Book(false, first, quest);
        Assert.True(book.Arrived(new("missao", 4, "a"), true, s_now));
        Assert.Empty(book.ToWrite());
        Assert.True(book.Arrived(new("chave", 1, "a"), true, s_now));
        Assert.True(book.Written(Assert.Single(book.ToWrite()).Info.Key, true, s_now));
        var steps = new List<uint>();
        while (book.ToWrite() is [var next])
        {
            steps.Add(next.Step);
            Assert.Equal(next.Step == 4, book.Written("missao", true, s_now));
        }

        Assert.Equal([2, 3, 4], steps);
        Assert.Equal("1", book.Entries.First(e => e.Info.Key == "missao").Before);
    }

    [Fact]
    public void Stage_ANewRound_WinsOverWhatWasAhead_AndOnlyTheHostStartsIt()
    {
        var chapter = Line("capitulo", CoopProgressShapes.Stage, 9, 16) with { Jump = true };
        var host = Book(true, chapter);
        Assert.False(host.Arrived(new("capitulo", 2, "a") { Round = 1 }, true, s_now), "um convidado não volta a sala");
        var back = host.Happened("capitulo", 2, "host", true, s_now, round: 1)!;
        Assert.Equal((1u, 2u), (back.Round, back.State));

        var guest = Book(false, chapter);
        Assert.True(guest.Arrived(back, true, s_now));
        Assert.Equal((1u, 2u), (Assert.Single(guest.ToWrite()).Round, guest.ToWrite()[0].Step));
        Assert.False(guest.Arrived(new("capitulo", 12, "a"), true, s_now), "chegou atrasado, da vez anterior");
        guest.Written("capitulo", true, s_now);
        Assert.True(guest.Arrived(new("capitulo", 3, "a") { Round = 1 }, true, s_now), "e a sala volta a avançar dali");

        // O registro de outro dia começa as passagens do zero, e sem o que ficou para trás.
        Learn(guest, chapter with { Round = 1, State = 3 });
        var next = Book(false, chapter with { State = 3 });
        next.Recall(guest.Keep(), guest.Order);
        Assert.Equal((0u, 3u), (next.Entries.Single().Round, next.Entries.Single().State));
        Assert.Empty(next.ToWrite());
    }

    // ------------------------------------------------------------ grupo

    [Fact]
    public void Group_TheHostsIsTheOnlyOne()
    {
        var party = Line("grupo", CoopProgressShapes.Group);
        IReadOnlyList<CoopMember> with = [new("ana", "Ana"), new("bob", "Bob")], without = [new("bob", "Bob"), new("ana", "Ana", "dead")];
        var (host, guest) = (Book(true, party), Book(false, party with { Members = with }));
        Assert.Null(guest.Gathered("grupo", with, "eu", true, s_now));
        Assert.NotNull(host.Gathered("grupo", with, "host", true, s_now));
        Assert.Null(host.Gathered("grupo", [.. with.Reverse()], "host", true, s_now));
        var news = host.Gathered("grupo", without, "host", true, s_now)!;
        Assert.False(host.Arrived(news with { Members = with }, true, s_now), "o de um convidado não vale");
        Assert.True(guest.Arrived(news, true, s_now));
        Assert.Equal(without, Assert.Single(guest.ToWrite()).Members);
        guest.Written("grupo", true, s_now);
        Assert.False(guest.Arrived(news, true, s_now));
    }

    // ------------------------------------------------------------ gravar e reler

    [Fact]
    public void WhatTheGameSaysItWrote_AndDidNot_IsTriedTwice_ThenSetAside_UntilTheRoomEnds()
    {
        var line = Line("porta", CoopProgressShapes.Mark);
        var book = Book(false, line);
        book.Arrived(new("porta", 1, "a"), true, s_now);
        for (var time = 0; time < 2; time++)
        {
            var at = s_now.AddSeconds(10 * time);
            book.Written(Assert.Single(book.ToWrite()).Info.Key, true, at);
            book.Learn([line], (CoopProgressInfo _) => true, false, at.AddSeconds(1));
            Assert.Empty(book.ToWrite()); // o jogo ainda tem tempo
            Assert.True(book.HasChecks(at.AddSeconds(3)));
            book.Learn([line], (CoopProgressInfo _) => true, false, at.AddSeconds(3));
        }

        Assert.Equal(ProgressResult.Quarantined, book.Entries.Single().Result);
        Assert.Empty(book.ToWrite());
        var next = Book(false, line);
        next.Recall(book.Keep(), book.Order);
        Assert.Single(next.ToWrite());
    }

    [Fact]
    public void TheOldConnector_KeepsItsRules()
    {
        CoopProgressInfo lever = new("alavanca", CoopProgressKinds.World, "Alavanca", 0, 3) { Needs = ["nada"] };
        var book = Book(false, lever);
        book.Arrived(new("alavanca", 3, "a"), true, s_now);
        Assert.Equal(3u, Assert.Single(book.ToWrite()).Step); // direto, sem depender de nada
        for (var i = 0; i < 4; i++)
        {
            book.Written("alavanca", true, s_now);
            book.Learn([lever], (CoopProgressInfo _) => true, false, s_now.AddMinutes(i));
            Assert.Single(book.ToWrite()); // carregou um save anterior: de novo, sem quarentena
        }
    }

    [Fact]
    public void AnOlderSave_OnAnotherDay_IsShown_AndOnlyWrittenWhenAsked()
    {
        var (boss, key) = (Line("chefe", CoopProgressShapes.Mark), Line("chave", CoopProgressShapes.Grant));
        var book = Book(false, boss, key);
        book.Arrived(new("chefe", 1, "a"), true, s_now);
        book.Arrived(new("chave", 1, "a"), true, s_now);
        book.Written("chefe", true, s_now);
        var next = Book(false, boss, key);
        next.Recall(book.Keep(), book.Order);
        Assert.Equal("chave", Assert.Single(next.ToWrite()).Info.Key); // ainda não tinha sido entregue
        Assert.False(next.Arrived(new("chefe", 1, "a"), true, s_now), "o host repete, e nada muda");
        Assert.Equal(1, next.Recover());
        Assert.Equal(2, next.ToWrite().Count);
    }

    // ------------------------------------------------------------ valores

    [Fact]
    public void Values_TwoToEightPlayers_WithLossRepeatsAndAnyOrder_EndWithTheSameSum()
    {
        for (var seed = 0; seed < 200; seed++)
        {
            var random = new Random(seed);
            var people = random.Next(2, 9);
            var books = Enumerable.Range(0, people).Select(i => new ValueBook { IsHost = i == 0 }).ToList();
            var save = Enumerable.Range(0, people).Select(i => (long)(i * 100)).ToArray(); // cada um com o seu
            var start = save.ToArray();
            books.ForEach(b => b.Join("karma"));
            var host = books[0];
            foreach (var guest in books.Skip(1))
            {
                guest.Told(host.Tell("karma")!);
            }

            long sum = 0;
            var road = new List<(int To, object What)>();
            for (var turn = 0; turn < 120; turn++)
            {
                var who = random.Next(people);
                if (turn < 80)
                {
                    long delta = random.Next(-9, 10);
                    save[who] += delta;
                    sum += delta;
                    if (books[who].Happened("karma", delta) is { } note)
                    {
                        road.Add((0, note));
                    }
                }

                road.AddRange(books[who].Unconfirmed().Select(n => (0, (object)n)));
                road.Add((random.Next(1, people), host.Tell("karma")!));
                road = [.. road.OrderBy(_ => random.Next())];
                foreach (var (to, what) in road.Take(random.Next(1, 12)).ToList())
                {
                    if (random.Next(4) > 0) // uma em cada quatro se perde
                    {
                        _ = what is ValueNote v ? host.Arrived(v) : books[to].Told((TotalNote)what);
                    }

                    road.Remove((to, what));
                }

                Write(who);
            }

            // O host repete o total a cada 30 s.
            for (var last = 0; last < 2; last++)
            {
                foreach (var guest in books.Skip(1))
                {
                    guest.Unconfirmed().ToList().ForEach(n => host.Arrived(n));
                }

                for (var i = 0; i < people; i++)
                {
                    books[i].Told(host.Tell("karma")!);
                    Write(i);
                }
            }

            Assert.Equal(sum, host.Total("karma"));
            Assert.Equal(start.Select(s => s + sum), save);

            void Write(int i)
            {
                if (books[i].Due("karma", save[i], long.MinValue, long.MaxValue) is { } flight)
                {
                    save[i] += flight.Delta;
                    books[i].Landed("karma");
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Values_ClosedBetweenTheRequestAndTheAnswer_AreAddedExactlyOnce(bool itWorked)
    {
        var host = new ValueBook { IsHost = true };
        host.Join("karma");
        var guest = new ValueBook();
        guest.Told(host.Tell("karma")!);
        host.Happened("karma", 7);
        guest.Told(host.Tell("karma")!);
        var flight = guest.Due("karma", 50, 0, 100)!;
        Assert.Equal(flight, guest.Due("karma", 50, 0, 100)); // sem resposta: o mesmo pedido
        var save = itWorked ? 57 : 50;

        var again = new ValueBook();
        var (source, flights, values) = guest.Keep();
        again.Recall(source, flights, values);
        save += (int)(again.Due("karma", save, 0, 100)?.Delta ?? 0);
        Assert.Equal(57, save);
    }

    [Fact]
    public void Values_WhoEntersLater_OnlyGetsWhatComesNext()
    {
        var host = new ValueBook { IsHost = true };
        host.Join("karma");
        host.Happened("karma", 40);
        var guest = new ValueBook();
        guest.Told(host.Tell("karma")!);
        Assert.Null(guest.Due("karma", 5, 0, 100));
        host.Happened("karma", -3);
        guest.Told(host.Tell("karma")!);
        Assert.Equal(-3, guest.Due("karma", 5, 0, 100)!.Delta);
    }

    // ------------------------------------------------------------ o arquivo

    [Fact]
    public void File_KeepsTheLastCampaigns_AndABrokenOneStartsAgain()
    {
        var folder = Directory.CreateTempSubdirectory("mb-campanha").FullName;
        try
        {
            Assert.Null(CampaignFile.PathOf(folder, "jogo", ""));
            Assert.NotEqual(CampaignFile.PathOf(folder, "jogo", "a:1"), CampaignFile.PathOf(folder, "jogo", "a1"));
            var path = CampaignFile.PathOf(folder, "../jogo", "save 1")!;
            Assert.StartsWith(folder, Path.GetFullPath(path), StringComparison.Ordinal);
            var file = new CampaignFile(path);
            Assert.Null(file.Hosted);
            Campaign One(int n) => new($"{n:D32}", s_now.AddDays(n), n, [], new Dictionary<string, long> { [Campaign.Mask("segredo")] = n }, "x", 0, []);
            file.Save(One(0), hosted: true);
            for (var n = 1; n < 12; n++)
            {
                file.Save(One(n), hosted: false);
            }

            Assert.DoesNotContain("segredo", File.ReadAllText(path), StringComparison.Ordinal);
            var read = new CampaignFile(path);
            Assert.Equal($"{0:D32}", read.Hosted!.Id); // a que este save hospeda nunca sai
            Assert.NotNull(read.Find($"{11:D32}"));
            Assert.Null(read.Find($"{2:D32}"));
            File.WriteAllText(path, "{ metade");
            Assert.Null(new CampaignFile(path).Hosted);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
