using ModBridge.Memory;
using ModBridge.Studio.Services;
using Xunit;

namespace ModBridge.Studio.Tests;

/// <summary>
/// Aba Memória do Studio (<see cref="MemoryBrowser"/> / <see cref="MemoryAccess"/>, compilados do código do Studio):
/// com o projeto parado, um <see cref="MemoryStore"/> temporário na pasta do projeto lê o JSON gravado pelo projeto,
/// lista, apaga um item e limpa; ao vivo, limpar esvazia a mesma instância que os scripts usam.
/// </summary>
public sealed class MemoryBrowserTests
{
    private const string World = "mundo-teste";

    private static CancellationToken Ct => TestUtil.Ct;

    [Fact]
    public async Task NothingSaved_ListIsEmpty_AndNothingIsCreated()
    {
        using var project = new TempProject();

        await using (var access = MemoryAccess.OpenTemporary(project.Root))
        {
            Assert.Null(access.Store);
            Assert.False(access.Live);
            Assert.Equal("disk", access.Source);
            Assert.Equal(MemoryStorage.Json, access.Storage);
            Assert.Equal(".state/memoria", access.Location);
            Assert.Null(access.Warning);
            Assert.Empty(await MemoryBrowser.ListAsync(access.Store, Ct));
            Assert.Null(await MemoryBrowser.GetAsync(access.Store, World, "Lia", Ct));
            Assert.False(await MemoryBrowser.DeleteFactAsync(access.Store, World, "Lia", "cor", Ct));
            Assert.False(await MemoryBrowser.ClearAsync(access.Store, World, "Lia", Ct));
        }

        Assert.False(Directory.Exists(Path.Combine(project.Root, ".state", "memoria")));
    }

    [Fact]
    public async Task TemporaryStore_OnJsonFolder_ListsGetsDeletesItemsAndClears()
    {
        using var project = new TempProject();
        var episodeId = await SeedAsync(project.Root);
        Assert.True(MemoryBrowser.HasData(MemoryBrowser.ProjectOptions(project.Root).Options));

        await using (var access = MemoryAccess.OpenTemporary(project.Root))
        {
            Assert.NotNull(access.Store);
            Assert.Equal("disk", access.Source);

            // Lista: por mundo, as globais por último.
            var list = await MemoryBrowser.ListAsync(access.Store, Ct);
            Assert.Equal(2, list.Count);
            var lia = list[0];
            Assert.False(lia.IsGlobal);
            Assert.Equal(World, lia.World);
            Assert.Equal("Lia", lia.Name);
            Assert.Equal(2, lia.Facts);
            Assert.Equal(2, lia.Episodes);
            Assert.Equal(2, lia.Relationships);
            Assert.True(list[1].IsGlobal);
            Assert.Equal(MemoryStore.GlobalWorld, list[1].World);

            // Detalhe (nome sem diferenciar maiúsculas).
            var snapshot = await MemoryBrowser.GetAsync(access.Store, World, "lia", Ct);
            Assert.NotNull(snapshot);
            Assert.Equal(2, snapshot.Facts.Count);
            Assert.Contains(snapshot.Episodes, e => e.Id == episodeId && e.Kind == "presente");

            // Apagar um item de cada tipo.
            Assert.True(await MemoryBrowser.DeleteFactAsync(access.Store, World, "Lia", "COR FAVORITA", Ct));
            Assert.False(await MemoryBrowser.DeleteFactAsync(access.Store, World, "Lia", "não existe", Ct));
            Assert.True(await MemoryBrowser.DeleteEpisodeAsync(access.Store, World, "Lia", episodeId, Ct));
            Assert.False(await MemoryBrowser.DeleteEpisodeAsync(access.Store, World, "Lia", episodeId, Ct));
            Assert.True(await MemoryBrowser.DeleteRelationshipAsync(access.Store, World, "Lia", "steve", Ct));
            Assert.False(await MemoryBrowser.DeleteRelationshipAsync(access.Store, "outro-mundo", "Lia", "Alex", Ct));

            snapshot = await MemoryBrowser.GetAsync(access.Store, World, "Lia", Ct);
            Assert.NotNull(snapshot);
            Assert.Single(snapshot.Facts);
            Assert.DoesNotContain(snapshot.Episodes, e => e.Id == episodeId);
            Assert.Single(snapshot.Episodes);
            Assert.Equal("Alex", Assert.Single(snapshot.Relationships).Who, ignoreCase: true);

            // Olhar uma memória que não existe não a cria.
            Assert.Null(await MemoryBrowser.GetAsync(access.Store, World, "Ninguem", Ct));
            Assert.Equal(2, (await MemoryBrowser.ListAsync(access.Store, Ct)).Count);
        }

        // As remoções foram gravadas: um store novo (como o do projeto ao iniciar) vê o mesmo.
        await using (var access = MemoryAccess.OpenTemporary(project.Root))
        {
            var lia = (await MemoryBrowser.ListAsync(access.Store, Ct))[0];
            Assert.Equal(1, lia.Facts);
            Assert.Equal(1, lia.Episodes);
            Assert.Equal(1, lia.Relationships);

            // Limpar apaga a memória do disco.
            Assert.True(await MemoryBrowser.ClearAsync(access.Store, World, "Lia", Ct));
            Assert.False(await MemoryBrowser.ClearAsync(access.Store, World, "Lia", Ct));
            var remaining = Assert.Single(await MemoryBrowser.ListAsync(access.Store, Ct));
            Assert.True(remaining.IsGlobal);
        }

        await using (var access = MemoryAccess.OpenTemporary(project.Root))
        {
            var remaining = Assert.Single(await MemoryBrowser.ListAsync(access.Store, Ct));
            Assert.True(remaining.IsGlobal);
        }
    }

    [Fact]
    public async Task LiveStore_ClearEmptiesTheSameInstance_AndIsNotDisposed()
    {
        using var project = new TempProject();
        await using var store = new MemoryStore(MemoryBrowser.ProjectOptions(project.Root).Options);
        var lia = store.Get("Lia", World);
        lia.SetFact("cor favorita", "azul");
        lia.Remember("Steve me deu uma maçã", kind: "presente", about: ["Steve"], importance: 0.8);
        lia.Adjust("Steve", 0.4, "deu uma maçã");
        await lia.SaveAsync(Ct);

        await using (var access = MemoryAccess.ForLive(store, project.Root))
        {
            Assert.True(access.Live);
            Assert.Equal("running", access.Source);
            Assert.Equal(".state/memoria", access.Location);
            Assert.True(await MemoryBrowser.DeleteFactAsync(access.Store, World, "Lia", "cor favorita", Ct));
            Assert.False(lia.HasFact("cor favorita"));

            Assert.True(await MemoryBrowser.ClearAsync(access.Store, World, "Lia", Ct));

            // A instância dos scripts ficou vazia (e continua valendo); a memória sai da lista.
            Assert.Empty(lia.Facts);
            Assert.Equal(0, lia.EpisodeCount);
            Assert.Empty(lia.Relationships);
            Assert.Empty(await MemoryBrowser.ListAsync(access.Store, Ct));
        }

        // O acesso ao vivo não descarta o store do host: os scripts seguem gravando na mesma instância.
        store.Get("Lia", World).SetFact("depois", true);
        Assert.True(lia.HasFact("depois"));
    }

    [Fact]
    public void ProjectOptions_WithoutSection_IsJsonInStateMemoria()
    {
        using var project = new TempProject();

        var (options, warning) = MemoryBrowser.ProjectOptions(project.Root);

        Assert.Null(warning);
        Assert.Equal(MemoryStorage.Json, options.Storage);
        Assert.Equal(Path.Combine(project.Root, ".state", "memoria"), Path.GetFullPath(options.Directory));
        Assert.Equal(".state/memoria", MemoryBrowser.RelativeLocation(project.Root, options));
        Assert.False(MemoryBrowser.HasData(options));
    }

    [Fact]
    public async Task ProjectOptions_SqliteSection_PointsToMemoriaDb_AndOpensNothingWithoutIt()
    {
        using var project = new TempProject();
        project.Write("modbridge.project.json", """
            {
              "formatVersion": 1, "name": "Teste", "description": "", "sdkVersion": "0.1", "tickMs": 50, "session": "",
              "memory": { "storage": "sqlite", "autosaveSeconds": 5, "maxEpisodes": 120 }
            }
            """);

        var (options, warning) = MemoryBrowser.ProjectOptions(project.Root);

        Assert.Null(warning);
        Assert.Equal(MemoryStorage.Sqlite, options.Storage);
        Assert.Equal(120, options.MaxEpisodes);
        Assert.Equal(".state/memoria.db", MemoryBrowser.RelativeLocation(project.Root, options));
        Assert.False(MemoryBrowser.HasData(options));

        await using var access = MemoryAccess.OpenTemporary(project.Root);
        Assert.Null(access.Store);
        Assert.Equal(MemoryStorage.Sqlite, access.Storage);
        Assert.Equal(".state/memoria.db", access.Location);
        Assert.False(File.Exists(Path.Combine(project.Root, ".state", "memoria.db")));
    }

    [Fact]
    public async Task ProjectOptions_InvalidManifest_FallsBackToJson()
    {
        using var project = new TempProject();
        project.Write("modbridge.project.json", "{ isto não é json");

        var (options, warning) = MemoryBrowser.ProjectOptions(project.Root);

        Assert.Equal(MemoryStorage.Json, options.Storage);
        Assert.NotNull(warning);
        await using var access = MemoryAccess.OpenTemporary(project.Root);
        Assert.Null(access.Store);
        Assert.Equal(warning, access.Warning);
    }

    /// <summary>Grava (como o projeto faria) a Lia em <see cref="World"/> e uma Lia global. Devolve o id do 1º episódio.</summary>
    private static async Task<long> SeedAsync(string projectDirectory)
    {
        await using var store = new MemoryStore(MemoryBrowser.ProjectOptions(projectDirectory).Options);
        var lia = store.Get("Lia", World);
        lia.SetFact("cor favorita", "azul");
        lia.SetFact("idade", 7);
        var gift = lia.Remember("Steve me deu uma maçã", kind: "presente", about: ["Steve"], importance: 0.8);
        lia.Remember("Choveu o dia todo", kind: "clima", importance: 0.2);
        lia.Adjust("Steve", 0.4, "deu uma maçã");
        lia.Met("Alex");

        var global = store.Get("Lia", MemoryStore.GlobalWorld);
        global.SetFact("nome completo", "Lia da Silva");

        await store.FlushAsync(Ct);
        return gift.Id;
    }
}
