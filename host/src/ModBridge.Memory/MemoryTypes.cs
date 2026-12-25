using System.Text.Json;

namespace ModBridge.Memory;

/// <summary>Formato em disco das memórias de um projeto.</summary>
public enum MemoryStorage
{
    /// <summary>
    /// Um arquivo JSON por memória (padrão): <c>&lt;pasta&gt;/&lt;mundo&gt;/&lt;nome&gt;.json</c>. Simples, legível e editável à mão.
    /// </summary>
    Json = 0,

    /// <summary>Um banco SQLite por projeto (<c>memoria.db</c>). Melhor para muitas memórias ou muitos episódios.</summary>
    Sqlite = 1,
}

/// <summary>
/// Resume episódios antigos de uma memória (normalmente pela IA local). Recebe o resumo anterior (ou nulo) e os episódios
/// que vão sair; devolve o novo resumo, que substitui o anterior. Nulo ou vazio = não deu para resumir (a memória então
/// corta os episódios mais velhos e menos importantes).
/// </summary>
/// <param name="characterName">Nome do personagem dono da memória.</param>
/// <param name="previousSummary">Resumo atual (nulo se ainda não há).</param>
/// <param name="episodes">Episódios a resumir, do mais antigo para o mais novo.</param>
/// <param name="ct">Cancelado quando o <see cref="MemoryStore"/> é descartado.</param>
public delegate Task<string?> MemorySummarizer(
    string characterName,
    string? previousSummary,
    IReadOnlyList<MemoryEpisode> episodes,
    CancellationToken ct);

/// <summary>Resumo de uma memória para listas (painel "Memória" do Studio).</summary>
/// <param name="World">Mundo (<see cref="MemoryStore.GlobalWorld"/> para as globais).</param>
/// <param name="Name">Nome do personagem.</param>
/// <param name="IsGlobal">Vale para todos os mundos?</param>
/// <param name="Facts">Quantidade de fatos.</param>
/// <param name="Episodes">Quantidade de episódios.</param>
/// <param name="Relationships">Quantidade de relações.</param>
/// <param name="HasSummary">Tem resumo (episódios antigos resumidos)?</param>
/// <param name="UpdatedAt">Última mudança (nulo se nunca mudou).</param>
public sealed record MemoryInfo(
    string World,
    string Name,
    bool IsGlobal,
    int Facts,
    int Episodes,
    int Relationships,
    bool HasSummary,
    DateTimeOffset? UpdatedAt);

/// <summary>Cópia completa de uma memória num instante (para mostrar ou exportar; não muda depois).</summary>
/// <param name="World">Mundo (<see cref="MemoryStore.GlobalWorld"/> para as globais).</param>
/// <param name="Name">Nome do personagem.</param>
/// <param name="IsGlobal">Vale para todos os mundos?</param>
/// <param name="Summary">Resumo dos episódios antigos (nulo se não há).</param>
/// <param name="Facts">Fatos (chave sem diferenciar maiúsculas → valor JSON).</param>
/// <param name="Episodes">Episódios, do mais antigo para o mais novo.</param>
/// <param name="Relationships">Relações, por nome.</param>
/// <param name="UpdatedAt">Última mudança.</param>
public sealed record MemorySnapshot(
    string World,
    string Name,
    bool IsGlobal,
    string? Summary,
    IReadOnlyDictionary<string, JsonElement> Facts,
    IReadOnlyList<MemoryEpisode> Episodes,
    IReadOnlyList<Relationship> Relationships,
    DateTimeOffset? UpdatedAt);

/// <summary>Uma lembrança (episódio) do personagem.</summary>
/// <param name="Id">Identificador dentro da memória (crescente; nunca reaproveitado).</param>
/// <param name="Time">Quando foi lembrado (relógio do computador, UTC).</param>
/// <param name="Text">O que aconteceu, em texto livre.</param>
/// <param name="Kind">Tipo livre (ex.: <c>conversa</c>, <c>combate</c>, <c>presente</c>); nulo = sem tipo.</param>
/// <param name="About">De quem/do que fala (nomes ou IDs), para <see cref="CharacterMemory.Recall"/> com <c>about</c>.</param>
/// <param name="Importance">Importância de 0 a 1 (0,5 = normal). Pesa na busca e na compactação.</param>
/// <param name="Source">Quem anotou (ex.: <c>script</c>, <c>ia</c>); livre.</param>
/// <param name="GameDay">Dia do jogo, se o script informar.</param>
public sealed record MemoryEpisode(
    long Id,
    DateTimeOffset Time,
    string Text,
    string? Kind,
    IReadOnlyList<string> About,
    double Importance,
    string? Source,
    long? GameDay);

/// <summary>O que o personagem acha de alguém.</summary>
/// <param name="Who">Nome ou ID de quem (como foi escrito na primeira vez).</param>
/// <param name="Affinity">Afinidade de -1 (detesta) a 1 (adora); 0 = neutro.</param>
/// <param name="Meetings">Quantas vezes se encontraram (<see cref="CharacterMemory.Met"/>).</param>
/// <param name="FirstSeen">Primeiro encontro.</param>
/// <param name="LastSeen">Último encontro.</param>
/// <param name="Notes">Motivos das últimas mudanças de afinidade (no máximo <see cref="CharacterMemory.MaxRelationshipNotes"/>, a mais nova por último).</param>
public sealed record Relationship(
    string Who,
    double Affinity,
    int Meetings,
    DateTimeOffset? FirstSeen,
    DateTimeOffset? LastSeen,
    IReadOnlyList<string> Notes);
