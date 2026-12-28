using System.Collections.Concurrent;
using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.Coop.Tests;

/// <summary>O progresso dividido (§26.8) numa sala de três, cada um com o seu save.</summary>
public sealed partial class PlayTests
{
    private static readonly CoopSupport s_onlyProgress = new(Bodies: false, Combat: false, Progress: true);

    [Fact]
    public async Task Progress_GoesToEveryone_Once_WithACopyOfTheSaveBefore()
    {
        await using var party = await Party.OpenProgressAsync();
        party[2].Does("chefe", 1);
        await party.Until(() => party[1].Save["chefe"] == 1 && party[3].Save["chefe"] == 1, "o chefe derrotado nos três");
        party[1].Does("porta", 1);
        await party.Until(() => party[2].Save["porta"] == 1 && party[3].Save["porta"] == 1, "a porta aberta nos três");

        Assert.All(party.Games, g => Assert.True(g.CopiedFirst, "cópia antes da gravação"));
        Assert.Equal([1, 1, 1], party.Games.Select(g => g.Copies));
        Assert.All(party.Games.SelectMany(g => g.Requests), r => Assert.True(r.ProgressApply is not null || r.ProgressWatch is not null || r.Reset is not null, r.ToString()));
        await party.Until(() => party.Plays[2].View.Progress!.Items.Count == 2, "o resumo");
        var items = party.Plays[2].View.Progress!.Items;
        Assert.Equal([("porta", "J1", ProgressResult.Applied), ("chefe", "J2", ProgressResult.Applied)], items.Select(i => (i.Key, i.By, i.Result)));
        Assert.Contains(party[3].Notices, t => t.StartsWith("J2: chefe", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Progress_NothingGoesBack_AndTheUnknownIsRefused()
    {
        await using var party = await Party.OpenProgressAsync();
        party[3].Save["alavanca"] = 2; // já estava adiante no save dela
        party[2].Does("inventada", 1);
        party[2].Does("alavanca", 9);
        party[2].Does("alavanca", 1);
        await party.Until(() => party[1].Save["alavanca"] == 1, "a alavanca no host");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(2u, party[3].Save["alavanca"]);
        Assert.False(party[1].Save.ContainsKey("inventada"));
        Assert.Single(party.Plays[0].View.Progress!.Items);
    }

    [Fact]
    public async Task Progress_EachPersonChoosesWhatToShare()
    {
        await using var party = await Party.OpenProgressAsync();
        party.Plays[2].SetSharing(world: false, milestones: true);
        await party.Until(() => party.Plays[2].View.Progress is { World: false, Milestones: true }, "a escolha");
        party[2].Does("porta", 1);
        party[3].Does("alavanca", 1);
        party[2].Does("chefe", 1);
        await party.Until(() => party[3].Save["chefe"] == 1 && party[1].Save["porta"] == 1, "o chefe chega");
        Assert.Equal((0u, 0u, 0u), (party[3].Save["porta"], party[1].Save["alavanca"], party[2].Save["alavanca"]));
        Assert.Equal(ProgressResult.Off, party.Plays[2].View.Progress!.Items.Single(i => i.Key == "porta").Result);
    }

    [Fact]
    public async Task Progress_NothingIsWritten_UntilTheSaveIsCopied()
    {
        await using var party = await Party.OpenProgressAsync(p => p[3].CopyFails = true);
        party[1].Does("chefe", 1);
        await party.Until(() => party[2].Save["chefe"] == 1 && party.Plays[2].View.Progress!.Problem is not null, "o aviso");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(party[3].Did(r => r.ProgressApply is not null));
        Assert.Contains("não foi possível copiar", party.Plays[2].View.Progress!.Problem, StringComparison.Ordinal);
        Assert.Equal(ProgressResult.Waiting, party.Plays[2].View.Progress!.Items.Single().Result);
    }

    [Fact]
    public async Task Progress_WhoReturnsGetsWhatWasMissed_AndNeverWhatCameBeforeThem()
    {
        await using var party = await Party.OpenProgressAsync();
        party[3].Save["porta"] = 1; // de antes da sala: só dela
        await party.DropAsync(3);
        party[2].Does("chefe", 1);
        await party.Until(() => party[1].Save["chefe"] == 1, "o chefe no host");
        party.Return(3);
        await party.Until(() => party[3].Save["chefe"] == 1, "o que perdeu");
        Assert.Equal((0u, 0u), (party[1].Save["porta"], party[2].Save["porta"]));
    }

    [Fact]
    public async Task Progress_StopsWhileAnotherSaveIsLoaded()
    {
        await using var party = await Party.OpenProgressAsync();
        party[2].SaveId = "outro";
        party[1].Does("chefe", 1);
        await party.Until(() => party.Plays[1].View.Progress!.Problem?.StartsWith("Outro save", StringComparison.Ordinal) == true, "o aviso");
        party[2].Does("porta", 1);
        await party.Until(() => party[3].Save["chefe"] == 1, "a outra recebe");
        Assert.Equal((0u, 0u), (party[2].Save["chefe"], party[1].Save["porta"]));
        party[2].SaveId = "save";
        await party.Until(() => party[2].Save["chefe"] == 1, "de volta ao save certo");
    }

    [Fact]
    public void Book_KeepsTheHighestState_InAnyOrder()
    {
        var now = DateTimeOffset.UnixEpoch;
        CoopProgressInfo lever = new("alavanca", CoopProgressKinds.World, "Alavanca", 0, 3);
        ProgressMark[] marks = [new("alavanca", 1, "a"), new("alavanca", 3, "b"), new("alavanca", 2, "c"), new("alavanca", 3, "d"), new("nada", 1), new("alavanca", 4), new("alavanca", 0)];
        foreach (var order in new[] { marks, [.. marks.Reverse()] })
        {
            var book = new ProgressBook();
            book.Learn([lever], _ => true);
            foreach (var mark in order)
            {
                book.Arrived(mark, true, now);
            }

            Assert.Equal(3u, Assert.Single(book.ToWrite()).State);
            book.Written("alavanca", true);
            Assert.Empty(book.ToWrite());
            Assert.Null(book.Happened("alavanca", 2, "eu", true, now));
            book.Learn([lever with { State = 1 }], _ => true); // carregou um save anterior
            Assert.Single(book.ToWrite());
            book.Written("alavanca", true);
            book.Learn([lever], _ => false);
            Assert.Empty(book.ToWrite());
        }
    }

    [Fact]
    public void Book_TellsTheRoom_EvenWhenTheListIsReadBeforeTheNews()
    {
        var now = DateTimeOffset.UnixEpoch;
        CoopProgressInfo lever = new("alavanca", CoopProgressKinds.World, "Alavanca", 0, 2);
        var book = new ProgressBook();
        book.Learn([lever], _ => true);
        book.Learn([lever with { State = 2 }], _ => true); // a releitura passou na frente dos dois avisos

        Assert.Equal(1u, book.Happened("alavanca", 1, "eu", true, now)!.State);
        Assert.Equal(2u, book.Happened("alavanca", 2, "eu", true, now)!.State);
        Assert.Null(book.Happened("alavanca", 2, "eu", true, now));
    }

    [Fact]
    public void Book_AcceptsAMarkFromAnUnloadedArea_OnlyWhenTheGameSaysSo()
    {
        var now = DateTimeOffset.UnixEpoch;
        CoopProgressInfo boss = new("chefe", CoopProgressKinds.Milestone, "Chefe", 0, 1);
        ProgressMark door = new("porta-longe", 1, "a", CoopProgressKinds.World, "Porta\nlonge");
        foreach (var open in new[] { false, true })
        {
            var book = new ProgressBook();
            book.Learn([boss], _ => true, open);
            book.Meet(door.Key, door.Kind, door.Name);
            book.Meet("sem-tipo", "outro", "x");
            Assert.Null(book.KindOf("sem-tipo"));
            Assert.Equal(open, book.Arrived(door, true, now));
            Assert.False(book.Arrived(door with { State = 2 }, true, now));
        }

        var mine = new ProgressBook();
        mine.Learn([boss], _ => true, open: true);
        mine.Meet(door.Key, door.Kind, door.Name);
        Assert.Equal(door with { Who = "eu", Name = "Portalonge" }, mine.Happened(door.Key, 1, "eu", true, now));
        Assert.Equal("Portalonge", Assert.Single(mine.Since(0)).Name);
    }

    private sealed partial class Game : ICoopSaves
    {
        private static readonly (string Key, string Kind, uint Max)[] s_marks =
            [("porta", CoopProgressKinds.World, 1), ("alavanca", CoopProgressKinds.World, 2), ("chefe", CoopProgressKinds.Milestone, 1)];

        public ConcurrentDictionary<string, uint> Save { get; } = new(s_marks.Select(m => KeyValuePair.Create(m.Key, 0u)));

        public volatile string SaveId = "save";

        public volatile bool CopyFails;

        public volatile int Copies;

        public volatile bool CopiedFirst = true;

        /// <summary>O jogador faz isto no mundo dele.</summary>
        public void Does(string key, uint state)
        {
            if (Save.ContainsKey(key))
            {
                Save[key] = Math.Max(Save[key], state);
            }

            Emit(EventTypes.CoopProgress, "jogador", "", ("key", key), ("kind", "world"), ("name", key), ("state", (long)state));
        }

        public Task<string> CopyAsync(CoopSaveSource? game, CancellationToken ct)
        {
            if (CopyFails)
            {
                throw new IOException("disco cheio");
            }

            Assert.Equal(new CoopSaveSource("pasta", "*.sav"), game);
            Copies++;
            return Task.FromResult("cópia");
        }

        private void Progress(CoopRequest request, CommandReply reply)
        {
            if (request.ProgressWatch is not null)
            {
                var list = new ValueList();
                foreach (var (key, kind, max) in s_marks)
                {
                    var map = new ValueMap();
                    map.Fields["key"] = Value.From(key);
                    map.Fields["kind"] = Value.From(kind);
                    map.Fields["name"] = Value.From(key);
                    map.Fields["state"] = Value.From((long)Save[key]);
                    map.Fields["max"] = Value.From((long)max);
                    list.Values.Add(new Value { MapValue = map });
                }

                reply.Data["marks"] = new Value { ListValue = list };
                reply.Data["saves"] = Value.From("pasta");
                reply.Data["save_files"] = Value.From("*.sav");
            }
            else if (request.ProgressApply is { } apply)
            {
                CopiedFirst &= Copies > 0;
                var applied = new ValueList();
                foreach (var mark in apply.Marks)
                {
                    Save[mark.Key] = Math.Max(Save[mark.Key], mark.State);
                    applied.Values.Add(Value.From(mark.Key));
                }

                reply.Data["applied"] = new Value { ListValue = applied };
            }
        }
    }
}
