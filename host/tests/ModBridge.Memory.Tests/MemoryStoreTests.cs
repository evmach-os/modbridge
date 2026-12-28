using System.Text.Json;
using Xunit;

namespace ModBridge.Memory.Tests;

/// <summary>Os mesmos testes da memória nos dois formatos (JSON e SQLite).</summary>
public sealed class JsonMemoryStoreTests : MemoryStoreTestsBase
{
    protected override MemoryStorage Storage => MemoryStorage.Json;

    [Fact]
    public async Task Closing_WaitsForAFileSomeoneElseIsHolding()
    {
        var store = NewStore();
        var lia = store.Get("Lia", "mundo-a");
        lia.Remember("primeiro");
        await store.FlushAsync(TestContext.Current.CancellationToken);
        lia.Remember("segundo");

        var file = Directory.EnumerateFiles(Root, "*.json", SearchOption.AllDirectories).Single();
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var closing = store.DisposeAsync().AsTask();
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.False(closing.IsCompleted);
        await held.DisposeAsync();
        await closing;

        await using var again = NewStore();
        Assert.Equal(2, again.Get("Lia", "mundo-a").EpisodeCount);
    }
}

/// <summary>Os mesmos testes da memória nos dois formatos (JSON e SQLite).</summary>
public sealed class SqliteMemoryStoreTests : MemoryStoreTestsBase
{
    protected override MemoryStorage Storage => MemoryStorage.Sqlite;
}

/// <summary>
/// Contrato do <see cref="MemoryStore"/> e da <see cref="CharacterMemory"/>, independente do formato: fatos, episódios,
/// busca, relações, texto para a IA, gravação, lista, apagar, compactação, escopo por mundo e concorrência.
/// </summary>
public abstract class MemoryStoreTestsBase : IDisposable
{
    private const string WorldA = "mundo-a";
    private const string WorldB = "mundo-b";

    protected MemoryStoreTestsBase()
    {
        Root = TestUtil.NewTempDirectory(GetType().Name);
        Clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 20, 14, 30, 0, TimeSpan.Zero));
    }

    protected abstract MemoryStorage Storage { get; }

    protected string Root { get; }

    protected ManualTimeProvider Clock { get; }

    protected List<string> Warnings { get; } = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        TestUtil.TryDelete(Root);
        GC.SuppressFinalize(this);
    }

    // ------------------------------------------------------------------ fatos

    [Fact]
    public async Task Facts_SetGetRemove_CaseInsensitive_WithTypedValues()
    {
        await using var store = NewStore();
        var lia = store.Get("Lia", WorldA);

        lia.SetFact("Cor favorita", "azul");
        lia.SetFact("nivel", 3);
        lia.SetFact("casa", new Ponto(10, 64, -3));
        lia.SetFact("itens", new[] { "espada", "pão" });
        lia.SetFact("nada", null);

        Assert.Equal("azul", lia.GetFact<string>("cor FAVORITA"));
        Assert.Equal(3, lia.GetFact<int>("NIVEL"));
        Assert.Equal(new Ponto(10, 64, -3), lia.GetFact<Ponto>("casa"));
        Assert.Equal(["espada", "pão"], lia.GetFact<List<string>>("itens"));
        Assert.Null(lia.GetFact<string>("nada"));
        Assert.True(lia.HasFact("nada"));
        Assert.Equal(42, lia.GetFact("inexistente", 42));
        Assert.Equal(-1, lia.GetFact("cor favorita", -1)); // não converte: valor reserva
        Assert.Equal(5, lia.Facts.Count);
        Assert.True(lia.Facts.ContainsKey("COR FAVORITA"));
        Assert.Equal(JsonValueKind.Number, lia.Facts["nivel"].ValueKind);

        lia.SetFact("nivel", 4);
        Assert.Equal(4, lia.GetFact<int>("nivel"));
        Assert.True(lia.RemoveFact("Nivel"));
        Assert.False(lia.RemoveFact("nivel"));
        Assert.False(lia.HasFact("nivel"));

        Assert.Throws<ArgumentException>(() => lia.SetFact("  ", 1));
        Assert.Throws<ArgumentException>(() => lia.SetFact("ruim", new Action(() => { })));
    }

    [Fact]
    public async Task Facts_AreJsonCopies_NotLiveObjects()
    {
        await using var store = NewStore();
        var lia = store.Get("Lia", WorldA);
        var lista = new List<int> { 1 };
        lia.SetFact("lista", lista);
        lista.Add(2);

        Assert.Equal([1], lia.GetFact<List<int>>("lista"));
        var element = lia.GetFact<JsonElement>("lista");
        Assert.Equal(JsonValueKind.Array, element.ValueKind);
    }

    // ------------------------------------------------------------------ episódios

    [Fact]
    public async Task Episodes_RememberRecentForget()
    {
        await using var store = NewStore();
        var lia = store.Get("Lia", WorldA);

        var first = lia.Remember("Acordei na vila", kind: "rotina", about: [" Steve ", "steve", ""], importance: 5, source: "teste", gameDay: 3);
        Clock.Advance(TimeSpan.FromMinutes(5));
        var second = lia.Remember("  Fui à mina  ");
        Clock.Advance(TimeSpan.FromMinutes(5));
        var third = lia.Remember("Voltei para casa", importance: double.NaN);

        Assert.Equal([1L, 2L, 3L], new[] { first.Id, second.Id, third.Id });
        Assert.Equal(1.0, first.Importance);
        Assert.Equal(0.5, third.Importance);
        Assert.Equal(["Steve"], first.About);
        Assert.Equal("rotina", first.Kind);
        Assert.Equal("teste", first.Source);
        Assert.Equal(3L, first.GameDay);
        Assert.Equal("Fui à mina", second.Text);
        Assert.Equal(Clock.GetUtcNow(), third.Time);
        Assert.Equal([3L, 2L], lia.Recent(2).Select(e => e.Id));

        Assert.True(lia.Forget(2));
        Assert.False(lia.Forget(2));
        Assert.False(lia.Forget(99));
        Assert.Equal(2, lia.EpisodeCount);
        Assert.Throws<ArgumentException>(() => lia.Remember("   "));

        // IDs nunca se repetem, nem depois de esquecer.
        Assert.Equal(4L, lia.Remember("Mais uma").Id);
    }

    [Fact]
    public async Task Recall_IgnoresAccentsCaseAndStopWords()
    {
        await using var store = NewStore();
        var lia = store.Get("Lia", WorldA);
        var espada = lia.Remember("Lia achou uma ESPADA de diamante na caverna");
        lia.Remember("Choveu o dia todo");
        lia.Remember("O ferreiro consertou a picareta");

        Assert.Equal(espada.Id, lia.Recall("espáda DIAMÂNTE").First().Id);
        Assert.Equal([espada.Id], lia.Recall("o que você lembra da caverna?").Select(e => e.Id));
        Assert.Equal([espada.Id], lia.Recall("diamantes").Select(e => e.Id)); // mesma raiz
        Assert.Empty(lia.Recall("dragão"));

        // Só palavras vazias = sem consulta: devolve as mais importantes/recentes.
        Assert.Equal(3, lia.Recall("o que de", max: 10).Count);
        Assert.Single(lia.Recall(max: 1));
        Assert.Empty(lia.Recall("caverna", max: 0));
    }

    [Fact]
    public async Task Recall_About_FiltersByTagOrNameInText()
    {
        await using var store = NewStore();
        var lia = store.Get("Lia", WorldA);
        var bolo = lia.Remember("Ele me deu um bolo", about: ["Steve"]);
        lia.Remember("Alex quebrou a porta", about: ["Alex"]);
        var mina = lia.Remember("Encontrei o steve na mina");

        Assert.Equal([bolo.Id, mina.Id], lia.Recall(about: "STEVE").Select(e => e.Id).Order());
        Assert.Equal([bolo.Id], lia.Recall("bolo", about: "Steve").Select(e => e.Id));
        Assert.Empty(lia.Recall("bolo", about: "Alex"));
    }

    [Fact]
    public async Task Recall_PrefersRecentAndImportant()
    {
        await using var store = NewStore();
        var lia = store.Get("Lia", WorldA);
        lia.Remember("vi uma ovelha");
        Clock.Advance(TimeSpan.FromHours(1));
        var newer = lia.Remember("vi uma ovelha");
        Assert.Equal(newer.Id, lia.Recall("ovelha")[0].Id);

        var other = store.Get("Bob", WorldA);
        var important = other.Remember("o lobo me atacou", importance: 1.0);
        Clock.Advance(TimeSpan.FromHours(1));
        other.Remember("um lobo passou longe", importance: 0.1);
        Assert.Equal(important.Id, other.Recall("lobo")[0].Id);
    }

    // ------------------------------------------------------------------ relações

    [Fact]
    public async Task Relationships_AdjustClampsMetCountsAndNotesKeepLastFive()
    {
        await using var store = NewStore();
        var lia = store.Get("Lia", WorldA);

        var unknown = lia.About("Steve");
        Assert.Equal(0, unknown.Affinity);
        Assert.Equal(0, unknown.Meetings);
        Assert.Empty(lia.Relationships); // About não cria nada

        Assert.Equal(0.7, lia.Adjust("Steve", 0.7, "salvou minha vida").Affinity, 6);
        Assert.Equal(1.0, lia.Adjust("steve", 0.7, "me deu diamantes").Affinity, 6);
        Assert.Equal(-1.0, lia.Adjust("STEVE", -3).Affinity, 6);
        for (var i = 0; i < 5; i++)
        {
            lia.Adjust("Steve", 0, $"nota {i}");
        }

        Assert.Equal(["nota 0", "nota 1", "nota 2", "nota 3", "nota 4"], lia.About("steve").Notes);
        Assert.Equal("Steve", lia.About("STEVE").Who);

        var firstMeeting = Clock.GetUtcNow();
        lia.Met("Steve");
        Clock.Advance(TimeSpan.FromHours(2));
        var met = lia.Met("steve");
        Assert.Equal(2, met.Meetings);
        Assert.Equal(firstMeeting, met.FirstSeen);
        Assert.Equal(Clock.GetUtcNow(), met.LastSeen);

        lia.Met("Alex");
        Assert.Equal(["Alex", "Steve"], lia.Relationships.Select(r => r.Who));
        Assert.True(lia.ForgetRelationship("STEVE"));
        Assert.False(lia.ForgetRelationship("Steve"));
        Assert.Throws<ArgumentOutOfRangeException>(() => lia.Adjust("Alex", double.NaN));
        Assert.Throws<ArgumentException>(() => lia.Met(" "));
    }

    // ------------------------------------------------------------------ texto para a IA

    [Fact]
    public async Task Describe_WritesPortugueseContext()
    {
        await using var store = NewStore();
        var lia = store.Get("Lia", WorldA);
        Assert.Equal("Nenhuma lembrança ainda.", lia.Describe());

        lia.SetFact("cor favorita", "azul");
        lia.SetFact("conversas", 3);
        lia.SetFact("tem casa", true);
        lia.Adjust("Steve", 0.4, "me deu pão");
        lia.Met("Steve");
        lia.Remember("Steve me deu pão quentinho", about: ["Steve"], gameDay: 12);
        Clock.Advance(TimeSpan.FromHours(1));
        lia.Remember("Choveu muito na vila");

        var text = lia.Describe(about: "Steve", query: "pão");
        Assert.Contains("Fatos: conversas = 3; cor favorita = azul; tem casa = sim.", text);
        Assert.Contains("Relação com Steve: gosta (afinidade +0,40), 1 encontro, visto por último em 20/12 14:30. Notas: me deu pão.", text);
        Assert.Contains("Lembranças relevantes:", text);
        Assert.Contains("- [20/12 14:30 · dia 12] Steve me deu pão quentinho (sobre Steve)", text);
        Assert.Contains("Lembranças recentes:", text);
        Assert.Contains("- [20/12 15:30] Choveu muito na vila", text);
        Assert.True(
            text.IndexOf("Lembranças relevantes:", StringComparison.Ordinal) < text.IndexOf("Lembranças recentes:", StringComparison.Ordinal));

        var general = lia.Describe();
        Assert.Contains("Relações: Steve (gosta, 1 encontro).", general);
        Assert.Contains("Lembranças:", general);
        Assert.DoesNotContain("relevantes", general);

        Assert.Contains("Relação com Alex: nenhuma ainda", lia.Describe(about: "Alex"));
        Assert.DoesNotContain("Lembranças", lia.Describe(maxEpisodes: 0));
    }

    // ------------------------------------------------------------------ gravação

    [Fact]
    public async Task Autosave_WritesAfterTheDelay()
    {
        await using var store = NewStore(autosave: TimeSpan.FromMilliseconds(150));
        var lia = store.Get("Lia", WorldA);
        lia.SetFact("humor", "feliz");
        lia.Remember("Primeira lembrança");
        lia.Adjust("Steve", 0.1);

        var saved = await TestUtil.PollAsync(
            async () =>
            {
                await using var other = NewStore();
                var snapshot = await other.GetSnapshotAsync(WorldA, "Lia", Ct);
                return snapshot is { Episodes.Count: 1, Facts.Count: 1, Relationships.Count: 1 };
            },
            TimeSpan.FromSeconds(10),
            Ct);
        Assert.True(saved, "a gravação automática não gravou");

        // Mudança nova: grava de novo sozinha.
        lia.Remember("Segunda lembrança");
        Assert.True(await TestUtil.PollAsync(
            async () =>
            {
                await using var other = NewStore();
                return (await other.GetSnapshotAsync(WorldA, "Lia", Ct))?.Episodes.Count == 2;
            },
            TimeSpan.FromSeconds(10),
            Ct));
    }

    [Fact]
    public async Task AutosaveOff_WritesOnlyOnFlushOrDispose()
    {
        var store = NewStore(autosave: TimeSpan.Zero);
        store.Get("Lia", WorldA).Remember("Só na hora de fechar");
        await Task.Delay(300, Ct);
        await using (var other = NewStore())
        {
            Assert.Null(await other.GetSnapshotAsync(WorldA, "Lia", Ct));
        }

        await store.DisposeAsync();
        await using var reopened = NewStore();
        Assert.Equal(1, reopened.Get("Lia", WorldA).EpisodeCount);
    }

    [Fact]
    public async Task Flush_ThenReopen_ReadsEverythingBack()
    {
        DateTimeOffset metAt;
        await using (var store = NewStore())
        {
            var lia = store.Get("Lia", WorldA);
            lia.SetFact("cor favorita", "azul");
            lia.SetFact("casa", new Ponto(1.5, 64, -3));
            lia.Remember("Steve me deu um bolo", kind: "presente", about: ["Steve"], importance: 0.8, source: "script", gameDay: 7);
            lia.Remember("Choveu");
            lia.Remember("Construí uma ponte");
            lia.Forget(2);
            lia.Adjust("Steve", 0.3, "bolo");
            metAt = Clock.GetUtcNow();
            lia.Met("Steve");
            await lia.SaveAsync(Ct);
            await store.FlushAsync(Ct);
        }

        await using (var store = NewStore())
        {
            var lia = store.Get("lia", "MUNDO-A");
            Assert.Equal("Lia", lia.Name);
            Assert.Equal(WorldA, lia.World);
            Assert.False(lia.IsGlobal);
            Assert.Equal("azul", lia.GetFact<string>("Cor Favorita"));
            Assert.Equal(new Ponto(1.5, 64, -3), lia.GetFact<Ponto>("casa"));
            Assert.Equal(2, lia.EpisodeCount);
            var cake = lia.Recall("bolo").Single();
            Assert.Equal(1L, cake.Id);
            Assert.Equal("Steve me deu um bolo", cake.Text);
            Assert.Equal("presente", cake.Kind);
            Assert.Equal(["Steve"], cake.About);
            Assert.Equal(0.8, cake.Importance, 6);
            Assert.Equal("script", cake.Source);
            Assert.Equal(7L, cake.GameDay);
            Assert.Equal(metAt, cake.Time);
            var steve = lia.About("steve");
            Assert.Equal(0.3, steve.Affinity, 6);
            Assert.Equal(1, steve.Meetings);
            Assert.Equal(metAt, steve.FirstSeen);
            Assert.Equal(metAt, steve.LastSeen);
            Assert.Equal(["bolo"], steve.Notes);
            Assert.NotNull(lia.UpdatedAt);

            // Os IDs continuam de onde pararam.
            Assert.Equal(4L, lia.Remember("Depois de reabrir").Id);
        }
    }

    [Fact]
    public async Task List_Snapshot_And_Delete()
    {
        await using (var store = NewStore())
        {
            store.Get("Lia", WorldA).Remember("Oi");
            store.Get("Bob", MemoryStore.GlobalWorld).SetFact("profissão", "ferreiro");
            await store.FlushAsync(Ct);
        }

        await using (var store = NewStore())
        {
            store.Get("Zed", WorldA).SetFact("novo", true); // aberta, ainda não gravada
            store.Get("Vazio", WorldA);                    // aberta, sem nada: não aparece

            var list = await store.ListAsync(Ct);
            Assert.Equal(3, list.Count);
            var lia = Assert.Single(list, i => i.Name == "Lia");
            Assert.Equal(WorldA, lia.World);
            Assert.Equal(1, lia.Episodes);
            Assert.False(lia.IsGlobal);
            var bob = Assert.Single(list, i => i.Name == "Bob");
            Assert.True(bob.IsGlobal);
            Assert.Equal(MemoryStore.GlobalWorld, bob.World);
            Assert.Equal(1, bob.Facts);
            Assert.Single(list, i => i.Name == "Zed" && i.Facts == 1);
            Assert.True(list[^1].IsGlobal, "as globais vêm por último");

            var snapshot = await store.GetSnapshotAsync(WorldA, "LIA", Ct);
            Assert.NotNull(snapshot);
            Assert.Equal("Lia", snapshot.Name);
            Assert.Equal("Oi", Assert.Single(snapshot.Episodes).Text);
            Assert.Null(await store.GetSnapshotAsync(WorldA, "ninguém", Ct));
            Assert.Null(await store.GetSnapshotAsync(WorldA, "Vazio", Ct));

            var opened = store.Get("Lia", WorldA);
            Assert.True(await store.DeleteAsync(WorldA, "lia", Ct));
            Assert.False(await store.DeleteAsync(WorldA, "Lia", Ct));
            Assert.Null(await store.GetSnapshotAsync(WorldA, "Lia", Ct));
            Assert.Equal(0, opened.EpisodeCount); // quem segurava a memória vê ela vazia
            Assert.Same(opened, store.Get("Lia", WorldA));

            Assert.True(await store.DeleteAsync(WorldA, "Zed", Ct)); // só aberta: também conta
            Assert.DoesNotContain(await store.ListAsync(Ct), i => i.Name is "Lia" or "Zed");
            await store.FlushAsync(Ct);
        }

        await using (var store = NewStore())
        {
            var list = await store.ListAsync(Ct);
            Assert.Equal(["Bob"], list.Select(i => i.Name));
        }
    }

    [Fact]
    public async Task Clear_EmptiesTheMemory_ButItStillExists()
    {
        await using (var store = NewStore())
        {
            var lia = store.Get("Lia", WorldA);
            lia.SetFact("a", 1);
            lia.Remember("x");
            lia.Met("Steve");
            lia.Clear();
            Assert.Empty(lia.Facts);
            Assert.Equal(0, lia.EpisodeCount);
            Assert.Empty(lia.Relationships);
            Assert.Null(lia.Summary);
            await store.FlushAsync(Ct);
        }

        await using (var store = NewStore())
        {
            var info = Assert.Single(await store.ListAsync(Ct));
            Assert.Equal(0, info.Facts + info.Episodes + info.Relationships);
            Assert.Equal(0, store.Get("Lia", WorldA).EpisodeCount);
        }
    }

    // ------------------------------------------------------------------ compactação

    [Fact]
    public async Task Compaction_WithoutSummarizer_KeepsNewestAndMostImportant()
    {
        await using var store = NewStore(max: 10, keep: 4);
        var lia = store.Get("Lia", WorldA);
        for (var i = 1; i <= 11; i++)
        {
            lia.Remember($"episódio {i}", importance: i == 2 ? 1.0 : 0.5);
        }

        Assert.True(await TestUtil.PollAsync(() => lia.EpisodeCount == 4, TimeSpan.FromSeconds(10), Ct), "não compactou");
        Assert.Equal([2L, 9L, 10L, 11L], lia.Recent(10).Select(e => e.Id).Order());
        Assert.Null(lia.Summary);
    }

    [Fact]
    public async Task Compaction_WithSummarizer_RunsInBackground_AndReplacesOldEpisodes()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<(string Name, string? Previous, long[] Ids)>();
        MemorySummarizer summarizer = async (name, previous, episodes, ct) =>
        {
            lock (calls)
            {
                calls.Add((name, previous, episodes.Select(e => e.Id).ToArray()));
            }

            await gate.Task.WaitAsync(ct);
            return previous is null ? "Lia conheceu Steve." : previous + " Depois, construiu uma ponte.";
        };

        await using var store = NewStore(max: 10, keep: 4, summarizer: summarizer);
        var lia = store.Get("Lia", WorldA);
        for (var i = 1; i <= 11; i++)
        {
            lia.Remember($"episódio {i}");
        }

        // Remember não espera o resumo.
        Assert.True(await TestUtil.PollAsync(() => { lock (calls) { return calls.Count == 1; } }, TimeSpan.FromSeconds(10), Ct));
        Assert.Equal(11, lia.EpisodeCount);
        gate.SetResult();

        Assert.True(await TestUtil.PollAsync(() => lia.EpisodeCount == 4, TimeSpan.FromSeconds(10), Ct), "não compactou");
        Assert.Equal("Lia conheceu Steve.", lia.Summary);
        Assert.Equal("Lia", calls[0].Name);
        Assert.Null(calls[0].Previous);
        Assert.Equal([1L, 2L, 3L, 4L, 5L, 6L, 7L], calls[0].Ids);
        Assert.Equal([8L, 9L, 10L, 11L], lia.Recent(10).Select(e => e.Id).Order());
        Assert.StartsWith("Resumo: Lia conheceu Steve.", lia.Describe());

        // Manual: compacta o que passa de KeepAfterCompaction e passa o resumo anterior.
        lia.Remember("episódio 12");
        lia.Remember("episódio 13");
        await lia.CompactAsync(Ct);
        Assert.Equal(2, calls.Count);
        Assert.Equal("Lia conheceu Steve.", calls[1].Previous);
        Assert.Equal([8L, 9L], calls[1].Ids);
        Assert.Equal(4, lia.EpisodeCount);
        Assert.Equal("Lia conheceu Steve. Depois, construiu uma ponte.", lia.Summary);

        await store.FlushAsync(Ct);
        await using var reopened = NewStore(max: 10, keep: 4);
        var again = reopened.Get("Lia", WorldA);
        Assert.Equal("Lia conheceu Steve. Depois, construiu uma ponte.", again.Summary);
        Assert.True((await reopened.ListAsync(Ct)).Single().HasSummary);
    }

    [Fact]
    public async Task Compaction_SummarizerFailsOrReturnsNothing_FallsBackToTrim()
    {
        MemorySummarizer failing = (_, _, _, _) => throw new InvalidOperationException("motor fora do ar");
        await using (var store = NewStore(max: 10, keep: 4, summarizer: failing))
        {
            var lia = store.Get("Lia", WorldA);
            for (var i = 1; i <= 11; i++)
            {
                lia.Remember($"episódio {i}");
            }

            Assert.True(await TestUtil.PollAsync(() => lia.EpisodeCount == 4, TimeSpan.FromSeconds(10), Ct));
            Assert.Null(lia.Summary);
            lock (Warnings)
            {
                Assert.Contains(Warnings, w => w.Contains("motor fora do ar", StringComparison.Ordinal));
            }
        }

        MemorySummarizer empty = (_, _, _, _) => Task.FromResult<string?>(null);
        await using (var store = NewStore(max: 10, keep: 4, summarizer: empty))
        {
            var bob = store.Get("Bob", WorldA);
            for (var i = 1; i <= 6; i++)
            {
                bob.Remember($"episódio {i}");
            }

            await bob.CompactAsync(Ct);
            Assert.Equal(4, bob.EpisodeCount);
            Assert.Null(bob.Summary);
        }
    }

    // ------------------------------------------------------------------ escopo

    [Fact]
    public async Task Global_And_PerWorld_AreSeparate()
    {
        await using (var store = NewStore())
        {
            var a = store.Get("Lia", WorldA);
            var b = store.Get("Lia", WorldB);
            var global = store.Get("Lia", MemoryStore.GlobalWorld);

            Assert.NotSame(a, b);
            Assert.NotSame(a, global);
            Assert.Same(a, store.Get("lia", "MUNDO-A"));
            Assert.Same(global, store.Get("LIA", "_GLOBAL"));
            Assert.True(global.IsGlobal);
            Assert.Equal(MemoryStore.GlobalWorld, global.World);
            Assert.False(a.IsGlobal);

            a.SetFact("onde", "a");
            b.SetFact("onde", "b");
            global.SetFact("onde", "todos");
            await store.FlushAsync(Ct);
        }

        await using (var store = NewStore())
        {
            Assert.Equal("a", store.Get("Lia", WorldA).GetFact<string>("onde"));
            Assert.Equal("b", store.Get("Lia", WorldB).GetFact<string>("onde"));
            Assert.Equal("todos", store.Get("Lia", MemoryStore.GlobalWorld).GetFact<string>("onde"));
            var list = await store.ListAsync(Ct);
            Assert.Equal(3, list.Count);
            Assert.Single(list, i => i.IsGlobal);
        }
    }

    [Fact]
    public async Task Get_RejectsEmptyNames()
    {
        await using var store = NewStore();
        Assert.Throws<ArgumentException>(() => store.Get("", WorldA));
        Assert.Throws<ArgumentException>(() => store.Get("Lia", "  "));
    }

    // ------------------------------------------------------------------ concorrência

    [Fact]
    public async Task Concurrency_ParallelWritesAndFlushes_AreConsistent()
    {
        const int Workers = 8;
        const int PerWorker = 50;
        await using (var store = NewStore(autosave: TimeSpan.FromMilliseconds(20), max: 10_000, keep: 5_000))
        {
            using var stop = new CancellationTokenSource();
            var flusher = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    await store.FlushAsync(Ct);
                    await Task.Delay(5, Ct);
                }
            }, Ct);

            var workers = Enumerable.Range(0, Workers).Select(w => Task.Run(() =>
            {
                for (var i = 0; i < PerWorker; i++)
                {
                    var lia = store.Get("Lia", WorldA);
                    lia.Remember($"trabalhador {w} passo {i}");
                    lia.SetFact($"w{w}", i);
                    lia.Adjust("Steve", 0.001);
                    _ = lia.Describe(query: "passo");
                    _ = lia.Recall("trabalhador");
                }
            }, Ct)).ToArray();

            await Task.WhenAll(workers);
            stop.Cancel();
            await flusher;

            var memory = store.Get("Lia", WorldA);
            Assert.Equal(Workers * PerWorker, memory.EpisodeCount);
            var ids = memory.Recent(int.MaxValue).Select(e => e.Id).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
            Assert.Equal(Workers * PerWorker, ids.Max());
            Assert.Equal(Workers, memory.Facts.Count);
            Assert.Equal(Workers * PerWorker * 0.001, memory.About("Steve").Affinity, 3);
        }

        // Com o limite padrão (300), abrir já começaria a resumir os 400 em segundo plano.
        await using (var store = NewStore(max: 10_000, keep: 5_000))
        {
            Assert.Equal(Workers * PerWorker, store.Get("Lia", WorldA).EpisodeCount);
        }
    }

    // ------------------------------------------------------------------ ajudantes

    protected MemoryOptions CreateOptions(
        TimeSpan? autosave = null,
        int max = 300,
        int keep = 150,
        MemorySummarizer? summarizer = null) => new()
    {
        Directory = Path.Combine(Root, ".state", MemoryOptions.DefaultFolderName),
        Storage = Storage,
        AutosaveDelay = autosave ?? TimeSpan.Zero,
        MaxEpisodes = max,
        KeepAfterCompaction = keep,
        TimeProvider = Clock,
        Summarizer = summarizer,
        Log = message =>
        {
            lock (Warnings)
            {
                Warnings.Add(message);
            }
        },
    };

    protected MemoryStore NewStore(
        TimeSpan? autosave = null,
        int max = 300,
        int keep = 150,
        MemorySummarizer? summarizer = null) => new(CreateOptions(autosave, max, keep, summarizer));
}
