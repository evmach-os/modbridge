using System.Text;
using Microsoft.Data.Sqlite;
using Xunit;

namespace ModBridge.Memory.Tests;

/// <summary>Detalhes do formato JSON: arquivos, nomes saneados, gravação atômica, arquivo estragado ou editado à mão.</summary>
public sealed class JsonFormatTests : IDisposable
{
    private readonly string _root = TestUtil.NewTempDirectory("json");
    private readonly List<string> _warnings = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string MemoryDirectory => Path.Combine(_root, ".state", MemoryOptions.DefaultFolderName);

    public void Dispose() => TestUtil.TryDelete(_root);

    [Fact]
    public async Task File_IsReadableJson_WithOriginalNames_InSanitizedPath()
    {
        await using (var store = NewStore())
        {
            var lia = store.Get("Lia: a Guardiã/2", "Mundo 1 <teste>");
            lia.SetFact("cor favorita", "azul");
            lia.Remember("Vi um dragão", about: ["Steve"], gameDay: 4);
            lia.Met("Steve");
            await store.FlushAsync(Ct);
        }

        var path = Path.Combine(
            MemoryDirectory,
            MemoryNames.SafeFileName("Mundo 1 <teste>"),
            MemoryNames.SafeFileName("Lia: a Guardiã/2") + ".json");
        Assert.True(File.Exists(path), $"arquivo não encontrado: {path}");
        Assert.Empty(Directory.EnumerateFiles(MemoryDirectory, "*.tmp", SearchOption.AllDirectories));

        var text = await File.ReadAllTextAsync(path, Encoding.UTF8, Ct);
        Assert.Contains("\"name\": \"Lia: a Guardiã/2\"", text);
        Assert.Contains("\"formatVersion\": 1", text);
        Assert.Contains("\"cor favorita\": \"azul\"", text);
        Assert.Contains("\"text\": \"Vi um dragão\"", text);
        Assert.Contains("\"gameDay\": 4", text);
        Assert.Contains("\"who\": \"Steve\"", text);
    }

    [Fact]
    public void SafeFileName_IsStableLowercaseAndCollisionFree()
    {
        Assert.Equal("lia", MemoryNames.SafeFileName("Lia"));
        Assert.Equal(MemoryNames.SafeFileName("LIA "), MemoryNames.SafeFileName("lia"));
        Assert.Equal("joão", MemoryNames.SafeFileName("João"));
        Assert.Equal("_global", MemoryNames.SafeFileName(MemoryStore.GlobalWorld));
        Assert.Equal("mock-world", MemoryNames.SafeFileName("mock-world"));
        Assert.StartsWith("con-", MemoryNames.SafeFileName("CON"));
        Assert.NotEqual(MemoryNames.SafeFileName("a/b"), MemoryNames.SafeFileName("a_b"));
        Assert.NotEqual(MemoryNames.SafeFileName("a/b"), MemoryNames.SafeFileName("a:b"));
        Assert.True(MemoryNames.SafeFileName("x<>:\"/\\|?*y").IndexOfAny(Path.GetInvalidFileNameChars()) < 0);
        Assert.True(MemoryNames.SafeFileName(new string('x', 150)).Length <= 70);
    }

    [Fact]
    public async Task CorruptFile_IsSetAside_AndTheMemoryStartsEmpty()
    {
        var path = Path.Combine(MemoryDirectory, "mundo-a", "lia.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "{ isto não é json", Ct);

        await using (var store = NewStore())
        {
            var lia = store.Get("Lia", "mundo-a");
            Assert.Equal(0, lia.EpisodeCount);
            lock (_warnings)
            {
                Assert.Contains(_warnings, w => w.Contains("inválido", StringComparison.Ordinal));
            }

            Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "lia.json.corrompido-*"));
            lia.Remember("Recomeçando");
            await store.FlushAsync(Ct);
        }

        await using (var store = NewStore())
        {
            Assert.Equal(1, store.Get("Lia", "mundo-a").EpisodeCount);
        }
    }

    [Fact]
    public async Task HandEditedFile_IsAccepted()
    {
        var path = Path.Combine(MemoryDirectory, "mundo-a", "lia.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, """
            {
              // comentário de quem editou
              "name": "Lia",
              "world": "mundo-a",
              "facts": { "cor": "verde", "nivel": 2 },
              "episodes": [
                { "text": "Escrito à mão" },
                { "text": "Vi um lobo", "importance": 0.9, "about": "Steve" },
                { "importance": 1 },
              ],
              "relationships": [ { "who": "Steve", "affinity": 5 } ]
            }
            """, Ct);

        await using var store = NewStore();
        var lia = store.Get("LIA", "mundo-a");
        Assert.Equal("Lia", lia.Name);
        Assert.Equal("verde", lia.GetFact<string>("cor"));
        Assert.Equal(2, lia.GetFact<int>("nivel"));
        Assert.Equal([1L, 2L], lia.Recent(10).Select(e => e.Id).Order());
        Assert.Equal(["Steve"], lia.Recall("lobo").Single().About);
        Assert.Equal(1.0, lia.About("steve").Affinity);
        Assert.Equal(3L, lia.Remember("Nova").Id);
    }

    private MemoryStore NewStore() => new(new MemoryOptions
    {
        Directory = MemoryDirectory,
        Storage = MemoryStorage.Json,
        AutosaveDelay = TimeSpan.Zero,
        Log = message =>
        {
            lock (_warnings)
            {
                _warnings.Add(message);
            }
        },
    });
}

/// <summary>Detalhes do formato SQLite: onde fica o banco, quando é criado, tabelas, arquivo livre depois.</summary>
public sealed class SqliteFormatTests : IDisposable
{
    private readonly string _root = TestUtil.NewTempDirectory("sqlite");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => TestUtil.TryDelete(_root);

    [Fact]
    public void DatabasePath_SitsNextToTheMemoryFolder()
    {
        var state = Path.Combine(_root, ".state");
        Assert.Equal(
            Path.Combine(state, "memoria.db"),
            new MemoryOptions { Directory = Path.Combine(state, "memoria") }.DatabasePath);
        Assert.Equal(
            Path.Combine(state, "memoria.db"),
            new MemoryOptions { Directory = state }.DatabasePath);
        Assert.Equal(
            Path.Combine(state, "memoria.db"),
            new MemoryOptions { Directory = Path.Combine(state, "memoria") + Path.DirectorySeparatorChar }.DatabasePath);
        Assert.Equal(Path.Combine(state, "memoria"), MemoryOptions.DefaultDirectory(state));
    }

    [Fact]
    public async Task Database_IsCreatedOnFirstWrite_WithTables_AndReleasedAfterDispose()
    {
        var options = new MemoryOptions
        {
            Directory = MemoryOptions.DefaultDirectory(Path.Combine(_root, ".state")),
            Storage = MemoryStorage.Sqlite,
            AutosaveDelay = TimeSpan.Zero,
        };
        var db = options.DatabasePath;

        await using (var store = new MemoryStore(options))
        {
            Assert.Equal(db, store.Location);
            var lia = store.Get("Lia", "mundo-a");
            Assert.Empty(await store.ListAsync(Ct));
            Assert.False(File.Exists(db), "só ler não deveria criar o banco");

            lia.SetFact("cor", "azul");
            lia.Remember("Oi", about: ["Steve"]);
            lia.Adjust("Steve", 0.2, "simpático");
            await store.FlushAsync(Ct);
            Assert.True(File.Exists(db));
            Assert.False(Directory.Exists(options.Directory), "o SQLite não usa a pasta dos JSON");
        }

        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
        {
            connection.Open();
            Assert.Equal(1L, Count(connection, "memories"));
            Assert.Equal(1L, Count(connection, "facts"));
            Assert.Equal(1L, Count(connection, "episodes"));
            Assert.Equal(1L, Count(connection, "relationships"));
        }

        // Sem pool de conexões: o arquivo fica livre (dá para apagar a pasta do projeto).
        File.Delete(db);
        Assert.False(File.Exists(db));
    }

    private static long Count(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long)command.ExecuteScalar()!;
    }
}

/// <summary>Texto da memória: normalização, palavras de busca, raiz, formatação pt-BR.</summary>
public sealed class MemoryTextTests
{
    [Fact]
    public void Normalize_RemovesAccentsAndCase()
    {
        Assert.Equal("acao cao n e", MemoryText.Normalize("Ação ÇÃO Ñ É"));
        Assert.Equal(string.Empty, MemoryText.Normalize(string.Empty));
    }

    [Fact]
    public void Keywords_DropPortugueseStopWords()
    {
        Assert.Equal(["espada", "diamante"], MemoryText.Keywords("O que você lembra da ESPADA de diamante?"));
        Assert.Empty(MemoryText.Keywords("o que é isso?"));
        Assert.Equal(["dia", "7"], MemoryText.Keywords("dia 7"));
    }

    [Fact]
    public void SameRoot_MatchesPluralsAndVerbForms()
    {
        Assert.True(MemoryText.SameRoot("pedra", "pedras"));
        Assert.True(MemoryText.SameRoot("construir", "construiu"));
        Assert.False(MemoryText.SameRoot("gato", "gata"));
        Assert.False(MemoryText.SameRoot("mar", "mares"));
    }

    [Fact]
    public void Formatting_IsPortuguese()
    {
        Assert.Equal("+0,40", MemoryText.Affinity(0.4));
        Assert.Equal("-0,25", MemoryText.Affinity(-0.25));
        Assert.Equal("0,00", MemoryText.Affinity(0));
        Assert.Equal("gosta muito", MemoryText.Feeling(0.8));
        Assert.Equal("neutro", MemoryText.Feeling(0));
        Assert.Equal("detesta", MemoryText.Feeling(-1));
        Assert.Equal("nenhum encontro", MemoryText.Meetings(0));
        Assert.Equal("1 encontro", MemoryText.Meetings(1));
        Assert.Equal("3 encontros", MemoryText.Meetings(3));
        Assert.Equal(
            "20/12 11:30",
            MemoryText.ShortDate(new DateTimeOffset(2026, 12, 20, 14, 30, 0, TimeSpan.Zero), TimeZoneInfo.CreateCustomTimeZone("BRT", TimeSpan.FromHours(-3), "BRT", "BRT")));
    }
}
