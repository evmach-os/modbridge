using System.Text.Json;

namespace ModBridge.Memory;

/// <summary>Conteúdo de uma memória como vai para o disco (cópia feita sob a trava da memória; só dados imutáveis).</summary>
internal sealed class MemoryData
{
    public required string World { get; init; }

    public required string Name { get; init; }

    public string? Summary { get; set; }

    /// <summary>Fatos na ordem em que foram gravados (chaves únicas sem diferenciar maiúsculas).</summary>
    public List<KeyValuePair<string, JsonElement>> Facts { get; } = [];

    /// <summary>Episódios do mais antigo (menor ID) para o mais novo.</summary>
    public List<MemoryEpisode> Episodes { get; } = [];

    public List<Relationship> Relationships { get; } = [];

    /// <summary>Próximo ID de episódio (nunca reaproveita IDs, nem depois de esquecer ou compactar).</summary>
    public long NextEpisodeId { get; set; } = 1;

    public DateTimeOffset? UpdatedAt { get; set; }

    public bool IsGlobal => MemoryNames.IsGlobal(World);

    public MemoryInfo ToInfo() =>
        new(World, Name, IsGlobal, Facts.Count, Episodes.Count, Relationships.Count, !string.IsNullOrWhiteSpace(Summary), UpdatedAt);

    /// <summary>Acerta o que veio do disco: episódios em ordem de ID e <see cref="NextEpisodeId"/> acima do maior ID.</summary>
    public void Normalize()
    {
        Episodes.Sort((a, b) => a.Id.CompareTo(b.Id));
        var maxId = Episodes.Count == 0 ? 0 : Episodes[^1].Id;
        if (NextEpisodeId <= maxId)
        {
            NextEpisodeId = maxId + 1;
        }

        if (NextEpisodeId < 1)
        {
            NextEpisodeId = 1;
        }
    }
}

/// <summary>Onde as memórias moram (um arquivo JSON por memória ou um banco SQLite). Chamado sob a trava de E/S do store.</summary>
internal interface IMemoryBackend
{
    /// <summary>Pasta ou arquivo (para mensagens).</summary>
    string Location { get; }

    /// <summary>Lê uma memória; nulo se não existe.</summary>
    MemoryData? Load(string world, string name);

    /// <summary>Grava (substitui) uma memória inteira, de forma atômica.</summary>
    void Save(MemoryData data);

    /// <summary>Apaga uma memória; falso se não existia.</summary>
    bool Delete(string world, string name);

    /// <summary>Todas as memórias gravadas.</summary>
    IReadOnlyList<MemoryInfo> List();
}
