using System.Text.Json;

namespace ModBridge.Memory;

/// <summary>
/// Memórias inteiras de um projeto PARADO, sem depender do formato em disco (JSON ou SQLite): ler todas, trocar todas e juntar
/// duas coleções. É a base do exportar/importar. Com o projeto rodando, as instâncias abertas gravariam por cima.
/// </summary>
public static class MemoryArchive
{
    /// <summary>Todas as memórias gravadas, completas.</summary>
    /// <exception cref="IOException">Não deu para ler.</exception>
    public static IReadOnlyList<MemorySnapshot> Read(MemoryOptions options)
    {
        var backend = Open(options, create: false);
        return backend is null
            ? []
            : backend.List().Select(info => backend.Load(info.World, info.Name)).OfType<MemoryData>().Select(ToSnapshot).ToList();
    }

    /// <summary>Deixa o projeto com exatamente estas memórias.</summary>
    /// <exception cref="IOException">Não deu para gravar.</exception>
    public static void Replace(MemoryOptions options, IReadOnlyList<MemorySnapshot> memories)
    {
        ArgumentNullException.ThrowIfNull(memories);
        var backend = Open(options, create: memories.Count > 0);
        if (backend is null)
        {
            return;
        }

        var keep = memories.Select(KeyOf).ToHashSet(StringComparer.Ordinal);
        foreach (var memory in memories)
        {
            backend.Save(ToData(memory));
        }

        foreach (var info in backend.List().Where(i => !keep.Contains(MemoryNames.Key(i.World, i.Name))))
        {
            backend.Delete(info.World, info.Name);
        }
    }

    /// <summary>
    /// Junta as duas coleções. Do mesmo personagem no mesmo mundo: lembranças e relações das duas; dois valores para o mesmo
    /// fato = o da memória mexida por último. Juntar a mesma coleção de novo não duplica nada.
    /// </summary>
    public static IReadOnlyList<MemorySnapshot> Merge(IReadOnlyList<MemorySnapshot> current, IReadOnlyList<MemorySnapshot> incoming)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(incoming);
        var result = current.ToDictionary(KeyOf, StringComparer.Ordinal);
        foreach (var memory in incoming)
        {
            result[KeyOf(memory)] = result.TryGetValue(KeyOf(memory), out var mine) ? Merge(mine, memory) : memory;
        }

        return result.Values.ToList();
    }

    private static MemorySnapshot Merge(MemorySnapshot a, MemorySnapshot b)
    {
        var (older, newer) = (a.UpdatedAt ?? DateTimeOffset.MinValue) > (b.UpdatedAt ?? DateTimeOffset.MinValue) ? (b, a) : (a, b);
        var facts = new Dictionary<string, JsonElement>(older.Facts, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in newer.Facts)
        {
            facts[key] = value;
        }

        // Os números das lembranças são de cada projeto: juntas, elas ganham números novos, na ordem do tempo.
        var episodes = a.Episodes.Concat(b.Episodes)
            .DistinctBy(e => (e.Time.ToUnixTimeMilliseconds(), e.Text))
            .OrderBy(e => e.Time)
            .Select((e, i) => e with { Id = i + 1 })
            .ToList();
        var relationships = a.Relationships.Concat(b.Relationships)
            .GroupBy(r => r.Who, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Aggregate(Merge))
            .ToList();
        return newer with { Summary = MergeSummary(older.Summary, newer.Summary), Facts = facts, Episodes = episodes, Relationships = relationships };
    }

    private static Relationship Merge(Relationship a, Relationship b)
    {
        var (older, newer) = (a.LastSeen ?? DateTimeOffset.MinValue) > (b.LastSeen ?? DateTimeOffset.MinValue) ? (b, a) : (a, b);
        return newer with
        {
            Meetings = Math.Max(a.Meetings, b.Meetings),
            FirstSeen = older.FirstSeen is { } first && (newer.FirstSeen is not { } other || first < other) ? first : newer.FirstSeen,
            Notes = older.Notes.Concat(newer.Notes).Distinct().TakeLast(CharacterMemory.MaxRelationshipNotes).ToArray(),
        };
    }

    private static string? MergeSummary(string? older, string? newer)
    {
        if (string.IsNullOrWhiteSpace(older) || string.IsNullOrWhiteSpace(newer))
        {
            return string.IsNullOrWhiteSpace(newer) ? older : newer;
        }

        if (newer.Contains(older, StringComparison.Ordinal) || older.Contains(newer, StringComparison.Ordinal))
        {
            return newer.Length >= older.Length ? newer : older;
        }

        // Não cabem os dois: corta o começo do mais antigo.
        var room = CharacterMemory.MaxSummaryLength - newer.Length - 1;
        return room <= 0 ? newer : (older.Length > room ? older[^room..] : older) + "\n" + newer;
    }

    private static string KeyOf(MemorySnapshot memory) => MemoryNames.Key(memory.World, memory.Name);

    private static IMemoryBackend? Open(MemoryOptions options, bool create)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Storage != MemoryStorage.Sqlite)
        {
            return new JsonMemoryBackend(options.Directory, options.Log ?? (_ => { }));
        }

        var path = options.DatabasePath;
        return create || File.Exists(path) ? new SqliteMemoryBackend(path) : null;
    }

    private static MemorySnapshot ToSnapshot(MemoryData data) => new(
        data.World, data.Name, data.IsGlobal, data.Summary, new Dictionary<string, JsonElement>(data.Facts, StringComparer.OrdinalIgnoreCase),
        data.Episodes, data.Relationships, data.UpdatedAt);

    private static MemoryData ToData(MemorySnapshot memory)
    {
        var data = new MemoryData { World = memory.World, Name = memory.Name, Summary = memory.Summary, UpdatedAt = memory.UpdatedAt };
        data.Facts.AddRange(memory.Facts);
        data.Episodes.AddRange(memory.Episodes);
        data.Relationships.AddRange(memory.Relationships);
        data.Normalize();
        return data;
    }
}
