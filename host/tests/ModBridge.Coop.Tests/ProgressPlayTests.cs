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
    public async Task Progress_WhatStillWaitsForThePerson_IsNotSaidToBeDone()
    {
        await using var party = await Party.OpenProgressAsync(p => p[3].Waits = "chefe");
        party[2].Does("chefe", 1);
        string[] Told(uint who) => [.. party[who].Notices.Where(t => t.StartsWith("J2: chefe", StringComparison.Ordinal))];
        await party.Until(() => Told(1).Length > 0 && Told(3).Length > 0, "os avisos");
        Assert.Equal("J2: chefe. Agora vale no seu mundo também.", Assert.Single(Told(1)));
        Assert.Equal("J2: chefe. No seu mundo, acontece quando você chegar lá.", Assert.Single(Told(3)));
    }

    [Fact]
    public async Task Notices_TurnedDown_OnlyTheImportantReachTheGame_AndTheRoomKeepsAll()
    {
        await using var party = await Party.OpenProgressAsync();
        party.Plays[2].SetNotices(all: false);
        party[2].Does("porta", 1);
        await party.Until(() => party[1].Notices.Any(t => t.StartsWith("J2: porta", StringComparison.Ordinal)), "quem quer todos vê a porta");
        await party.Until(() => party.Plays[2].View.Lines.Any(l => l.Text.StartsWith("J2: porta", StringComparison.Ordinal)), "a porta na tela da sala");
        party[2].Does("chefe", 1);
        await party.Until(() => party[3].Notices.Any(t => t.StartsWith("J2: chefe", StringComparison.Ordinal)), "o chefe aparece sempre");
        Assert.DoesNotContain(party[3].Notices, t => t.StartsWith("J2: porta", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("boss", CoopProgressKinds.Milestone, true)]
    [InlineData("", CoopProgressKinds.Milestone, true)]
    [InlineData("death", CoopProgressKinds.World, true)]
    [InlineData("rest", CoopProgressKinds.Milestone, false)]
    [InlineData("door", CoopProgressKinds.World, false)]
    [InlineData("key", CoopProgressKinds.World, false)]
    [InlineData("", CoopProgressKinds.Loot, false)]
    public void Notices_WhatIsImportant(string act, string kind, bool matters) =>
        Assert.Equal(matters, DeedWords.Matters(new("k", kind, "Nome", 0, 1) { Act = act }));

    [Theory]
    [InlineData("door", "Muralha", false, "Ana abriu uma porta (Muralha). Está aberta no seu mundo também.")]
    [InlineData("wall", "", false, "Ana abriu uma parede falsa. Está aberta no seu mundo também.")]
    [InlineData("lever", "", true, "Ana puxou uma alavanca. No seu, ela já vai estar puxada quando você chegar lá.")]
    [InlineData("boss", "Gundyr", false, "Ana venceu Gundyr. A vitória vale no seu mundo também.")]
    [InlineData("key", "Chave da igreja", false, "Ana pegou Chave da igreja. Um para você também.")]
    [InlineData("rest", "Torre", false, "Ana liberou o ponto de descanso Torre. Está liberado no seu mundo também.")]
    [InlineData("death", "o ferreiro", true, "No mundo de Ana, o ferreiro morreu. No seu, some quando você voltar ao lugar onde fica.")]
    [InlineData("death", "", false, "No mundo de Ana, um personagem da história morreu. No seu também.")]
    [InlineData("boss", "", false, "Ana: Nome. Agora vale no seu mundo também.")]
    [InlineData("inventada", "x", true, "Ana: Nome. No seu mundo, acontece quando você chegar lá.")]
    public void Progress_TheNotice_SaysWhatWasDone(string act, string detail, bool later, string told) =>
        Assert.Equal(told, DeedWords.Tell("Ana", new("k", CoopProgressKinds.World, "Nome", 0, 1) { Act = act, Detail = detail }, later));

    [Fact]
    public void Book_WhatWasDone_TravelsWithTheMark()
    {
        var (mine, theirs) = (new ProgressBook(), new ProgressBook());
        foreach (var book in new[] { mine, theirs })
        {
            book.Learn([new("chefe", CoopProgressKinds.Milestone, "Chefe", 0, 1)], _ => true, open: true);
        }

        mine.Meet("longe", CoopProgressKinds.World, "Parede", "wall", "Torre");
        var sent = mine.Happened("longe", 1, "Ana", true, DateTimeOffset.UnixEpoch)!;
        theirs.Meet(sent.Key, sent.Kind, sent.Name, sent.Act, sent.Detail);
        Assert.True(theirs.Arrived(sent, true, DateTimeOffset.UnixEpoch));
        Assert.Equal("Ana abriu uma parede falsa (Torre). Está aberta no seu mundo também.", DeedWords.Tell("Ana", theirs.ToWrite().Single().Info, later: false));
    }

    [Fact]
    public async Task Progress_RefusedWhileTheGameLoads_LeavesTheScreen_AsSoonAsItWorks()
    {
        await using var party = await Party.OpenAsync(new(), s_onlyProgress, p => p[1].Loading = true);
        string? Shown() => party.Plays[0].View.Problem;
        await party.Until(() => Shown()?.Contains("carregando", StringComparison.Ordinal) == true, "o aviso");
        party[1].Loading = false;
        await party.Until(() => Shown() is null, "a tela sem o aviso"); // espera menos que os 30 s: saiu porque deu certo
        Assert.True(party.Plays[0].View.Progress!.Ready);
    }

    [Fact]
    public async Task Progress_WithoutAName_ReachesEveryone_WithoutAWord()
    {
        await using var party = await Party.OpenAsync(new(), s_onlyProgress, p => { p[1].Quiet = "porta"; p[2].Quiet = "porta"; p[3].Quiet = "porta"; });
        party[2].Does("porta", 1);
        party[2].Does("chefe", 1);
        await party.Until(() => party[1].Save["porta"] == 1 && party[3].Save["porta"] == 1, "a caixa quebrada nos três");
        await party.Until(() => party[3].Notices.Any(t => t.Contains("chefe", StringComparison.Ordinal)), "o aviso do chefe");
        Assert.All(party.Games, g => Assert.DoesNotContain(g.Notices, t => t.StartsWith("J2: porta", StringComparison.Ordinal) || t.StartsWith("J2: .", StringComparison.Ordinal)));
        Assert.All(party.Plays, p => Assert.DoesNotContain(p.View.Progress!.Items, i => i.Key == "porta"));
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
    public async Task Progress_WithTheHostWorldAsBase_WhoEntersGetsIt_AndLosesNothing()
    {
        await using var party = await Party.OpenAsync(new(), s_onlyProgress with { HostBase = true }, p =>
        {
            p[1].Save["chefe"] = 1;    // de antes da sala
            p[1].Save["alavanca"] = 1;
            p[2].Save["porta"] = 1;    // só da Bia
            p[2].Save["alavanca"] = 2; // mais adiante que a do host
        });
        await party.Until(() => party[2].Save["chefe"] == 1 && party[3].Save["chefe"] == 1 && party[3].Save["alavanca"] == 1, "o mundo do host");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal((1u, 2u, 0u, 0u), (party[2].Save["porta"], party[2].Save["alavanca"], party[1].Save["porta"], party[3].Save["porta"]));
        // O jogo sabe que não foi uma vitória de agora; a que vier depois é.
        Assert.All(party[3].Requests.SelectMany(r => r.ProgressApply?.Marks ?? []), m => Assert.True(m.Old));
        party[1].Does("porta", 1);
        await party.Until(() => party[3].Save["porta"] == 1, "a porta de agora");
        Assert.False(party[3].Requests.SelectMany(r => r.ProgressApply?.Marks ?? []).Last(m => m.Key == "porta").Old);
    }

    [Fact]
    public async Task Progress_WithTheHostWorldAsBase_HelpingOnlyTheHostDoesNotLeaveAnyoneBehind()
    {
        await using var party = await Party.OpenAsync(new() { Advance = CoopAdvance.HelpHost }, s_onlyProgress with { HostBase = true }, p => p[1].Save["chefe"] = 1);
        await party.Until(() => party[2].Save["chefe"] == 1, "o mundo do host");
        party[1].Does("porta", 1);
        await party.Until(() => party[2].Save["porta"] == 1 && party[3].Save["porta"] == 1, "a porta de agora");
    }

    [Fact]
    public async Task Progress_ADoorOfAnAreaTheHostLoadsLater_ReachesWhoIsAlreadyHere()
    {
        await using var party = await Party.OpenAsync(new(), s_onlyProgress with { HostBase = true }, p =>
        {
            p[1].Save["porta"] = 1; // aberta antes da sala, numa área que o jogo do host ainda não carregou
            p[1].Unloaded = "porta";
            p[1].Save["chefe"] = 1;
        });
        await party.Until(() => party[2].Save["chefe"] == 1 && party[3].Save["chefe"] == 1, "o mundo do host");
        Assert.Equal(0u, party[2].Save["porta"]);
        party[1].Unloaded = "";
        await party.Until(() => party[2].Save["porta"] == 1 && party[3].Save["porta"] == 1, "a porta da área que carregou");
        Assert.True(party[3].Requests.SelectMany(r => r.ProgressApply?.Marks ?? []).Last(m => m.Key == "porta").Old);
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

    [Fact]
    public void Book_AnItemIsForWhoIsPlaying_AndNeverPartOfTheWorld()
    {
        var now = DateTimeOffset.UnixEpoch;
        var book = new ProgressBook();
        book.Learn([new("chefe", CoopProgressKinds.Milestone, "Chefe", 1, 1), new("porta", CoopProgressKinds.World, "Porta", 0, 1)], _ => true, open: true);
        book.Meet("item:7", CoopProgressKinds.Loot, "Espada");
        Assert.NotNull(book.Happened("item:7", 1, "eu", true, now));
        Assert.Null(book.Happened("item:7", 1, "eu", true, now));
        Assert.Equal(new ProgressMark("chefe", 1, "eu", CoopProgressKinds.Milestone, "Chefe", true), Assert.Single(book.World("eu")));
        Assert.Equal("item:7", Assert.Single(book.Since(0)).Key); // quem caiu e voltou recebe o que perdeu
    }

    [Fact]
    public async Task Progress_TheHostTakesTheRoomBack_AndOnlyTheHost()
    {
        await using var party = await Party.OpenProgressAsync(p =>
        {
            foreach (var game in p.Games)
            {
                game.Returns = [("volta-1", "Capítulo 1", 1), ("volta-2", "Capítulo 2", 0)];
            }
        }, hostBase: true);
        // Só o que dá para pedir agora, e só na tela de quem hospeda.
        await party.Until(() => party.Plays[0].View.Progress is { Returns.Count: 1 }, "a lista do host");
        Assert.Equal(new CoopReturn("volta-1", "Capítulo 1"), Assert.Single(party.Plays[0].View.Progress!.Returns));
        await party.Until(() => party.Plays[1].View.Progress is { Ready: true }, "o amigo pronto");
        Assert.Empty(party.Plays[1].View.Progress!.Returns);

        party.Plays[1].GoBack("volta-1");
        party.Plays[0].GoBack("volta-2");
        party.Plays[0].GoBack("volta-1");
        await party.Until(() => party[1].WentBack.Count > 0, "o pedido ao jogo do host");
        await party.Until(() => party[1].Notices.Any(t => t.StartsWith("A sala vai voltar ao Capítulo 1", StringComparison.Ordinal)), "o aviso");
        Assert.Equal(["volta-1"], party[1].WentBack);
        Assert.True(party[1].CopiedFirst, "cópia do save antes");
        // O pedido não é progresso: não viaja, e não aparece na lista do que foi feito.
        Assert.Empty(party[2].WentBack);
        Assert.Empty(party.Plays[0].View.Progress!.Items);
    }

    [Fact]
    public async Task Progress_WhoCannotFollowTheRoom_IsToldToTheOthers()
    {
        await using var party = await Party.OpenProgressAsync();
        party[2].Emit(EventTypes.CoopApart, "", "", ("place", "Capítulo 3"));
        await party.Until(() => party[1].Notices.Any(t => t.Contains("não conseguiu abrir o Capítulo 3", StringComparison.Ordinal)), "o aviso a quem hospeda");
        await party.Until(() => party[3].Notices.Any(t => t.Contains("não conseguiu abrir o Capítulo 3", StringComparison.Ordinal)), "o aviso ao outro amigo");
        Assert.DoesNotContain(party[2].Notices, t => t.Contains("não conseguiu abrir", StringComparison.Ordinal));
    }

    private sealed partial class Game : ICoopSaves
    {
        /// <summary>Os capítulos que o jogo lista: a chave, o nome, e se dá para voltar a eles agora.</summary>
        public volatile (string Key, string Name, long Open)[] Returns = [];

        public ConcurrentQueue<string> WentBack { get; } = new();

        private static readonly (string Key, string Kind, uint Max)[] s_marks =
            [("porta", CoopProgressKinds.World, 1), ("alavanca", CoopProgressKinds.World, 2), ("chefe", CoopProgressKinds.Milestone, 1)];

        public ConcurrentDictionary<string, uint> Save { get; } = new(s_marks.Select(m => KeyValuePair.Create(m.Key, 0u)));

        public volatile string SaveId = "save";

        public volatile bool CopyFails;

        /// <summary>Ainda carregando: o jogo recusa o progresso.</summary>
        public volatile bool Loading;

        /// <summary>A marca que, aqui, só acontece quando a pessoa chegar lá.</summary>
        public volatile string Waits = "";

        /// <summary>De uma área que não carregou: não está na lista.</summary>
        public volatile string Unloaded = "";

        /// <summary>A marca sem nome: acontece tanto que não se avisa.</summary>
        public volatile string Quiet = "";

        public volatile int Copies;

        public volatile bool CopiedFirst = true;

        /// <summary>O jogador faz isto no mundo dele.</summary>
        public void Does(string key, uint state)
        {
            if (Save.ContainsKey(key))
            {
                Save[key] = Math.Max(Save[key], state);
            }

            Emit(EventTypes.CoopProgress, "jogador", "", ("key", key), ("kind", "world"), ("name", key == Quiet ? "" : key), ("state", (long)state));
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
                if (Loading)
                {
                    throw new ModBridgeUnavailableException("o jogo está no menu ou carregando");
                }

                var list = new ValueList();
                foreach (var (key, kind, max) in s_marks.Where(m => m.Key != Unloaded))
                {
                    var map = new ValueMap();
                    map.Fields["key"] = Value.From(key);
                    map.Fields["kind"] = Value.From(kind);
                    map.Fields["name"] = Value.From(key == Quiet ? "" : key);
                    map.Fields["state"] = Value.From((long)Save[key]);
                    map.Fields["max"] = Value.From((long)max);
                    list.Values.Add(new Value { MapValue = map });
                }

                foreach (var (key, name, open) in Returns)
                {
                    var map = new ValueMap();
                    map.Fields["key"] = Value.From(key);
                    map.Fields["kind"] = Value.From("back");
                    map.Fields["detail"] = Value.From(name);
                    map.Fields["state"] = Value.From(open);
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
                    if (Returns.Any(r => r.Key == mark.Key))
                    {
                        WentBack.Enqueue(mark.Key);
                        applied.Values.Add(Value.From(mark.Key));
                        continue;
                    }

                    Save[mark.Key] = Math.Max(Save[mark.Key], mark.State);
                    applied.Values.Add(Value.From(mark.Key));
                }

                reply.Data["applied"] = new Value { ListValue = applied };
                var later = new ValueList();
                later.Values.AddRange(apply.Marks.Where(m => m.Key == Waits).Select(m => Value.From(m.Key)));
                reply.Data["later"] = new Value { ListValue = later };
            }
        }
    }
}
