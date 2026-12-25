using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;

namespace ModBridge.Memory;

/// <summary>
/// Memória persistente de um personagem num mundo (ou global): fatos, episódios (lembranças), relações e um resumo dos
/// episódios antigos. Vem de <see cref="MemoryStore.Get"/> (nos scripts, <c>ctx.Memory("Lia")</c>); a mesma instância
/// para o mesmo (mundo, nome) enquanto o store existir — inclusive depois de um hot reload. Thread-safe. Cada mudança
/// é gravada sozinha alguns segundos depois (<see cref="MemoryOptions.AutosaveDelay"/>), ao parar e ao recarregar.
/// Nada do script fica guardado aqui: valores de fatos viram JSON na hora.
/// </summary>
public sealed class CharacterMemory
{
    /// <summary>Notas guardadas por relação (as mais antigas saem).</summary>
    public const int MaxRelationshipNotes = 5;

    /// <summary>Tamanho máximo do texto de um episódio (o resto é cortado).</summary>
    public const int MaxEpisodeTextLength = 4000;

    /// <summary>Tamanho máximo do resumo.</summary>
    public const int MaxSummaryLength = 4000;

    private const int MaxDescribedFacts = 30;
    private const int MaxDescribedRelationships = 5;
    private const int MaxDescribedEpisodeLength = 280;

    private readonly object _lock = new();
    private readonly MemoryStore _store;
    private readonly Dictionary<string, JsonElement> _facts = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _factOrder = [];
    private readonly List<MemoryEpisode> _episodes = [];
    private readonly Dictionary<string, Relationship> _relationships = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _compactGate = new(1, 1);
    private string? _summary;
    private long _nextEpisodeId = 1;
    private DateTimeOffset? _updatedAt;
    private long _changeVersion;
    private long _savedVersion;
    private bool _persisted;
    private int _compactionQueued;

    internal CharacterMemory(MemoryStore store, string world, string name, MemoryData? data)
    {
        _store = store;
        World = world;
        Name = name;
        IsGlobal = MemoryNames.IsGlobal(world);
        if (data is null)
        {
            return;
        }

        _persisted = true;
        _summary = data.Summary;
        _nextEpisodeId = data.NextEpisodeId;
        _updatedAt = data.UpdatedAt;
        foreach (var (key, value) in data.Facts)
        {
            if (_facts.TryAdd(key, value))
            {
                _factOrder.Add(key);
            }
        }

        _episodes.AddRange(data.Episodes);
        foreach (var relationship in data.Relationships)
        {
            _relationships.TryAdd(relationship.Who, relationship);
        }
    }

    /// <summary>Nome do personagem (como foi escrito na primeira vez).</summary>
    public string Name { get; }

    /// <summary>Mundo (<see cref="MemoryStore.GlobalWorld"/> para as globais).</summary>
    public string World { get; }

    /// <summary>Vale para todos os mundos (<c>ctx.Memory(nome, global: true)</c>)?</summary>
    public bool IsGlobal { get; }

    /// <summary>Última mudança (nulo se nunca mudou).</summary>
    public DateTimeOffset? UpdatedAt
    {
        get
        {
            lock (_lock)
            {
                return _updatedAt;
            }
        }
    }

    /// <summary>Resumo dos episódios antigos (feito pela IA na compactação); nulo se ainda não há.</summary>
    public string? Summary
    {
        get
        {
            lock (_lock)
            {
                return _summary;
            }
        }
    }

    // ------------------------------------------------------------------ fatos

    /// <summary>Cópia dos fatos (chave sem diferenciar maiúsculas → valor JSON).</summary>
    public IReadOnlyDictionary<string, JsonElement> Facts
    {
        get
        {
            lock (_lock)
            {
                return CopyFactsLocked();
            }
        }
    }

    /// <summary>
    /// Grava um fato (substitui o anterior). O valor precisa ser serializável em JSON (números, textos, bools, listas,
    /// dicionários, records...) e é convertido na hora; <c>null</c> grava JSON nulo. Ex.:
    /// <c>lia.SetFact("cor favorita", "azul")</c>, <c>lia.SetFact("casa", new Vec3 { X = 10, Y = 64, Z = -3 })</c>.
    /// </summary>
    /// <exception cref="ArgumentException">Chave vazia ou valor não serializável.</exception>
    public void SetFact(string key, object? value)
    {
        var clean = CleanKey(key);
        var element = MemoryJson.ToElement(value, nameof(value));
        lock (_lock)
        {
            if (!_facts.ContainsKey(clean))
            {
                _factOrder.Add(clean);
            }

            _facts[clean] = element;
            TouchLocked();
        }

        _store.OnChanged(this);
    }

    /// <summary>
    /// Lê um fato no tipo pedido; <paramref name="fallback"/> se não existe ou não converte. Ex.:
    /// <c>var vezes = lia.GetFact("conversas", 0);</c>, <c>var casa = lia.GetFact&lt;Vec3&gt;("casa");</c>.
    /// </summary>
    public T? GetFact<T>(string key, T? fallback = default)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return fallback;
        }

        JsonElement element;
        lock (_lock)
        {
            if (!_facts.TryGetValue(key.Trim(), out element))
            {
                return fallback;
            }
        }

        return MemoryJson.TryConvert<T>(element, out var value) ? value : fallback;
    }

    /// <summary>O fato existe?</summary>
    public bool HasFact(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        lock (_lock)
        {
            return _facts.ContainsKey(key.Trim());
        }
    }

    /// <summary>Apaga um fato; falso se não existia.</summary>
    public bool RemoveFact(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        lock (_lock)
        {
            if (!_facts.Remove(key.Trim()))
            {
                return false;
            }

            _factOrder.RemoveAll(k => string.Equals(k, key.Trim(), StringComparison.OrdinalIgnoreCase));
            TouchLocked();
        }

        _store.OnChanged(this);
        return true;
    }

    // ------------------------------------------------------------------ episódios

    /// <summary>Quantos episódios a memória tem agora.</summary>
    public int EpisodeCount
    {
        get
        {
            lock (_lock)
            {
                return _episodes.Count;
            }
        }
    }

    /// <summary>
    /// Guarda uma lembrança. Ex.: <c>lia.Remember("Steve me deu um bolo", kind: "presente", about: ["Steve"], importance: 0.8)</c>.
    /// Passou de <see cref="MemoryOptions.MaxEpisodes"/>, a memória compacta em segundo plano (sem esperar aqui).
    /// </summary>
    /// <param name="text">O que aconteceu (até <see cref="MaxEpisodeTextLength"/> caracteres).</param>
    /// <param name="kind">Tipo livre (ex.: <c>conversa</c>, <c>combate</c>).</param>
    /// <param name="about">De quem/do que fala (nomes ou IDs).</param>
    /// <param name="importance">0 a 1 (0,5 = normal; 1 = nunca esquecer se der).</param>
    /// <param name="source">Quem anotou (ex.: <c>script</c>, <c>ia</c>).</param>
    /// <param name="gameDay">Dia do jogo, se souber.</param>
    /// <exception cref="ArgumentException">Texto vazio.</exception>
    public MemoryEpisode Remember(
        string text,
        string? kind = null,
        IEnumerable<string>? about = null,
        double importance = 0.5,
        string? source = null,
        long? gameDay = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var clean = text.Trim();
        if (clean.Length == 0)
        {
            throw new ArgumentException("O texto da lembrança está vazio.", nameof(text));
        }

        if (clean.Length > MaxEpisodeTextLength)
        {
            clean = MemoryText.Truncate(clean, MaxEpisodeTextLength);
        }

        var aboutList = MemoryText.CleanList(about);
        var cleanImportance = double.IsFinite(importance) ? Math.Clamp(importance, 0, 1) : 0.5;
        MemoryEpisode episode;
        bool compact;
        lock (_lock)
        {
            var now = _store.Now;
            episode = new MemoryEpisode(
                _nextEpisodeId++,
                now,
                clean,
                MemoryText.CleanOptional(kind),
                aboutList,
                cleanImportance,
                MemoryText.CleanOptional(source),
                gameDay);
            _episodes.Add(episode);
            TouchLocked(now);
            compact = _episodes.Count > _store.MaxEpisodes;
        }

        _store.OnChanged(this);
        if (compact)
        {
            _store.RequestCompaction(this);
        }

        return episode;
    }

    /// <summary>Os episódios mais recentes, do mais novo para o mais antigo.</summary>
    public IReadOnlyList<MemoryEpisode> Recent(int max = 10)
    {
        lock (_lock)
        {
            return RecentLocked(max, null);
        }
    }

    /// <summary>
    /// Busca lembranças. Com <paramref name="query"/>: as que têm as palavras da consulta (sem diferenciar acento nem
    /// maiúsculas, ignorando palavras vazias como "o", "de", "que"; mesma raiz conta: "pedra" acha "pedras"), mais
    /// importantes e mais recentes primeiro. Sem consulta: as mais importantes e recentes. <paramref name="about"/> filtra
    /// as que falam de alguém (pelo <see cref="MemoryEpisode.About"/> ou pelo nome no texto).
    /// </summary>
    /// <param name="query">Texto livre (ex.: a fala do jogador). Nulo ou só palavras vazias = sem consulta.</param>
    /// <param name="about">Só lembranças sobre esta pessoa/coisa (nome ou ID).</param>
    /// <param name="max">Quantas no máximo.</param>
    /// <returns>Da mais relevante para a menos relevante.</returns>
    public IReadOnlyList<MemoryEpisode> Recall(string? query = null, string? about = null, int max = 8)
    {
        lock (_lock)
        {
            return RecallLocked(query, about, max);
        }
    }

    /// <summary>Esquece um episódio; falso se não existia.</summary>
    public bool Forget(long episodeId)
    {
        lock (_lock)
        {
            var index = _episodes.FindIndex(e => e.Id == episodeId);
            if (index < 0)
            {
                return false;
            }

            _episodes.RemoveAt(index);
            TouchLocked();
        }

        _store.OnChanged(this);
        return true;
    }

    // ------------------------------------------------------------------ relações

    /// <summary>Relações, por nome.</summary>
    public IReadOnlyList<Relationship> Relationships
    {
        get
        {
            lock (_lock)
            {
                return SortedRelationshipsLocked();
            }
        }
    }

    /// <summary>O que o personagem acha de alguém (padrão: afinidade 0, nenhum encontro; não cria nada).</summary>
    public Relationship About(string who)
    {
        var clean = CleanWho(who);
        lock (_lock)
        {
            return _relationships.TryGetValue(clean, out var relationship)
                ? relationship
                : new Relationship(clean, 0, 0, null, null, []);
        }
    }

    /// <summary>
    /// Muda a afinidade com alguém (soma <paramref name="delta"/>, limitado a [-1, 1]). <paramref name="reason"/> vira uma
    /// nota da relação (guarda as últimas <see cref="MaxRelationshipNotes"/>). Ex.: <c>lia.Adjust("Steve", +0.1, "me deu pão")</c>.
    /// </summary>
    /// <exception cref="ArgumentException">Nome vazio.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="delta"/> não é um número.</exception>
    public Relationship Adjust(string who, double delta, string? reason = null)
    {
        var clean = CleanWho(who);
        if (!double.IsFinite(delta))
        {
            throw new ArgumentOutOfRangeException(nameof(delta), delta, "A mudança de afinidade precisa ser um número.");
        }

        var note = MemoryText.CleanOptional(reason, 300);
        Relationship updated;
        lock (_lock)
        {
            var current = _relationships.TryGetValue(clean, out var existing)
                ? existing
                : new Relationship(clean, 0, 0, null, null, []);
            var notes = current.Notes;
            if (note is not null)
            {
                notes = current.Notes.Append(note).TakeLast(MaxRelationshipNotes).ToArray();
            }

            updated = current with
            {
                Affinity = Math.Round(Math.Clamp(current.Affinity + delta, -1, 1), 6),
                Notes = notes,
            };
            _relationships[current.Who] = updated;
            TouchLocked();
        }

        _store.OnChanged(this);
        return updated;
    }

    /// <summary>Registra um encontro com alguém: encontros + 1, visto agora (e primeiro encontro, se for o caso).</summary>
    /// <exception cref="ArgumentException">Nome vazio.</exception>
    public Relationship Met(string who)
    {
        var clean = CleanWho(who);
        Relationship updated;
        lock (_lock)
        {
            var now = _store.Now;
            var current = _relationships.TryGetValue(clean, out var existing)
                ? existing
                : new Relationship(clean, 0, 0, null, null, []);
            updated = current with
            {
                Meetings = current.Meetings == int.MaxValue ? int.MaxValue : current.Meetings + 1,
                FirstSeen = current.FirstSeen ?? now,
                LastSeen = now,
            };
            _relationships[current.Who] = updated;
            TouchLocked(now);
        }

        _store.OnChanged(this);
        return updated;
    }

    /// <summary>Esquece a relação com alguém; falso se não existia.</summary>
    public bool ForgetRelationship(string who)
    {
        if (string.IsNullOrWhiteSpace(who))
        {
            return false;
        }

        lock (_lock)
        {
            if (!_relationships.Remove(who.Trim()))
            {
                return false;
            }

            TouchLocked();
        }

        _store.OnChanged(this);
        return true;
    }

    // ------------------------------------------------------------------ resumo e compactação

    /// <summary>
    /// Compacta agora: os episódios além dos <see cref="MemoryOptions.KeepAfterCompaction"/> mais novos viram resumo
    /// (<see cref="MemoryOptions.Summarizer"/>, a IA) ou, sem resumidor (ou se ele não respondeu), saem os mais velhos e
    /// menos importantes. Acontece sozinho quando passa de <see cref="MemoryOptions.MaxEpisodes"/>.
    /// </summary>
    public async Task CompactAsync(CancellationToken ct = default)
    {
        await _compactGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await CompactCoreAsync(onlyIfOverLimit: false, ct).ConfigureAwait(false);
        }
        finally
        {
            _compactGate.Release();
        }
    }

    // ------------------------------------------------------------------ texto para a IA

    /// <summary>
    /// A memória em texto pt-BR curto, para o contexto da IA: resumo, fatos, a relação com <paramref name="about"/> (ou as
    /// principais relações), lembranças relevantes à <paramref name="query"/> (ou sobre <paramref name="about"/>) e as
    /// recentes, com datas curtas (<c>20/12 14:30</c>, fuso local).
    /// </summary>
    /// <param name="about">Com quem o personagem está falando (nome ou ID).</param>
    /// <param name="query">O assunto (ex.: a fala do jogador).</param>
    /// <param name="maxEpisodes">Lembranças no total (relevantes + recentes).</param>
    public string Describe(string? about = null, string? query = null, int maxEpisodes = 8)
    {
        var zone = _store.LocalTimeZone;
        var who = string.IsNullOrWhiteSpace(about) ? null : about.Trim();
        var sb = new StringBuilder();
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(_summary))
            {
                sb.Append("Resumo: ").AppendLine(_summary.Trim());
            }

            if (_facts.Count > 0)
            {
                var facts = _factOrder
                    .Where(_facts.ContainsKey)
                    .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                    .Take(MaxDescribedFacts)
                    .Select(k => $"{k} = {MemoryText.FormatValue(_facts[k])}");
                sb.Append("Fatos: ").AppendJoin("; ", facts);
                if (_facts.Count > MaxDescribedFacts)
                {
                    sb.Append("; (+").Append(_facts.Count - MaxDescribedFacts).Append(" fatos)");
                }

                sb.AppendLine(".");
            }

            if (who is not null)
            {
                sb.Append("Relação com ").Append(who).Append(": ");
                sb.AppendLine(_relationships.TryGetValue(who, out var relationship)
                    ? DescribeRelationship(relationship, zone)
                    : "nenhuma ainda (nunca se encontraram).");
            }
            else if (_relationships.Count > 0)
            {
                var top = _relationships.Values
                    .OrderByDescending(r => Math.Abs(r.Affinity))
                    .ThenByDescending(r => r.Meetings)
                    .ThenBy(r => r.Who, StringComparer.OrdinalIgnoreCase)
                    .Take(MaxDescribedRelationships)
                    .Select(r => $"{r.Who} ({MemoryText.Feeling(r.Affinity)}, {MemoryText.Meetings(r.Meetings)})");
                sb.Append("Relações: ").AppendJoin("; ", top);
                if (_relationships.Count > MaxDescribedRelationships)
                {
                    sb.Append("; (+").Append(_relationships.Count - MaxDescribedRelationships).Append(')');
                }

                sb.AppendLine(".");
            }

            // Orçamento de lembranças: ~1/3 para as recentes; o resto para as relevantes à consulta e as sobre `about`.
            var budget = Math.Max(0, maxEpisodes);
            var hasQuery = MemoryText.Keywords(query).Count > 0;
            var focus = budget > 0 && (hasQuery || who is not null) ? Math.Max(1, budget - Math.Max(1, budget / 3)) : 0;
            var aboutBudget = who is null ? 0 : hasQuery ? Math.Max(1, focus / 3) : focus;
            var relevantBudget = hasQuery ? Math.Max(1, focus - aboutBudget) : 0;

            List<MemoryEpisode> relevant = hasQuery ? RecallLocked(query, null, relevantBudget) : [];
            var used = relevant.Select(e => e.Id).ToHashSet();
            List<MemoryEpisode> aboutWho = who is null
                ? []
                : RecallLocked(null, who, aboutBudget + used.Count).Where(e => !used.Contains(e.Id)).Take(aboutBudget).ToList();
            used.UnionWith(aboutWho.Select(e => e.Id));
            var recent = RecentLocked(budget - relevant.Count - aboutWho.Count, used);

            AppendEpisodes(sb, "Lembranças relevantes:", relevant, zone);
            AppendEpisodes(sb, $"Lembranças sobre {who}:", aboutWho, zone);
            AppendEpisodes(sb, relevant.Count + aboutWho.Count > 0 ? "Lembranças recentes:" : "Lembranças:", recent, zone);
        }

        var text = sb.ToString().TrimEnd();
        return text.Length == 0 ? "Nenhuma lembrança ainda." : text;
    }

    // ------------------------------------------------------------------ tudo

    /// <summary>Apaga tudo (fatos, episódios, relações e resumo). A memória continua existindo, vazia.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _facts.Clear();
            _factOrder.Clear();
            _episodes.Clear();
            _relationships.Clear();
            _summary = null;
            TouchLocked();
        }

        _store.OnChanged(this);
    }

    /// <summary>Grava agora (se mudou desde a última gravação).</summary>
    /// <exception cref="IOException">Não deu para gravar.</exception>
    public Task SaveAsync(CancellationToken ct = default) => _store.SaveAsync(this, ct);

    /// <summary>Cópia completa da memória agora.</summary>
    public MemorySnapshot Snapshot()
    {
        lock (_lock)
        {
            return new MemorySnapshot(
                World,
                Name,
                IsGlobal,
                _summary,
                CopyFactsLocked(),
                _episodes.ToArray(),
                SortedRelationshipsLocked(),
                _updatedAt);
        }
    }

    /// <inheritdoc />
    public override string ToString() => IsGlobal ? $"{Name} (global)" : $"{Name} ({World})";

    // ------------------------------------------------------------------ interno (store)

    /// <summary>Tem algo guardado (ou tinha no disco)?</summary>
    internal bool Exists
    {
        get
        {
            lock (_lock)
            {
                return _persisted || _changeVersion != _savedVersion || HasContentLocked();
            }
        }
    }

    /// <summary>Mudou desde a última gravação?</summary>
    internal bool IsDirty
    {
        get
        {
            lock (_lock)
            {
                return _changeVersion != _savedVersion;
            }
        }
    }

    internal MemoryInfo Info()
    {
        lock (_lock)
        {
            return new MemoryInfo(World, Name, IsGlobal, _facts.Count, _episodes.Count, _relationships.Count,
                !string.IsNullOrWhiteSpace(_summary), _updatedAt);
        }
    }

    /// <summary>Copia o conteúdo para gravar, se mudou. <paramref name="version"/> vai para <see cref="MarkSaved"/>.</summary>
    internal bool TryCapture([NotNullWhen(true)] out MemoryData? data, out long version)
    {
        lock (_lock)
        {
            if (_changeVersion == _savedVersion)
            {
                data = null;
                version = 0;
                return false;
            }

            version = _changeVersion;
            data = new MemoryData
            {
                World = World,
                Name = Name,
                Summary = _summary,
                NextEpisodeId = _nextEpisodeId,
                UpdatedAt = _updatedAt,
            };
            foreach (var key in _factOrder)
            {
                if (_facts.TryGetValue(key, out var value))
                {
                    data.Facts.Add(new KeyValuePair<string, JsonElement>(key, value));
                }
            }

            data.Episodes.AddRange(_episodes);
            data.Relationships.AddRange(SortedRelationshipsLocked());
            return true;
        }
    }

    /// <summary>A versão <paramref name="version"/> foi gravada.</summary>
    internal void MarkSaved(long version)
    {
        lock (_lock)
        {
            if (version > _savedVersion)
            {
                _savedVersion = version;
            }

            _persisted = true;
        }
    }

    /// <summary>A memória foi apagada do disco: esvazia sem marcar como alterada. Devolve se havia algo.</summary>
    internal bool ResetAfterDelete()
    {
        lock (_lock)
        {
            var had = _persisted || HasContentLocked();
            _facts.Clear();
            _factOrder.Clear();
            _episodes.Clear();
            _relationships.Clear();
            _summary = null;
            _updatedAt = null;
            _changeVersion++;
            _savedVersion = _changeVersion;
            _persisted = false;
            return had;
        }
    }

    /// <summary>Marca a compactação automática como pedida; falso se já há uma na fila.</summary>
    internal bool TryQueueCompaction() => Interlocked.CompareExchange(ref _compactionQueued, 1, 0) == 0;

    /// <summary>Compactação automática (pedida por <see cref="Remember"/>), em segundo plano. Nunca lança.</summary>
    internal async Task RunQueuedCompactionAsync(CancellationToken ct)
    {
        try
        {
            await _compactGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await CompactCoreAsync(onlyIfOverLimit: true, ct).ConfigureAwait(false);
            }
            finally
            {
                _compactGate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Store descartado: compacta na próxima vez.
        }
        catch (Exception ex)
        {
            _store.Warn($"compactação da memória de {Name} falhou: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref _compactionQueued, 0);
        }
    }

    // ------------------------------------------------------------------ privado

    private async Task CompactCoreAsync(bool onlyIfOverLimit, CancellationToken ct)
    {
        var keep = _store.KeepAfterCompaction;
        string? previousSummary;
        List<MemoryEpisode> old;
        lock (_lock)
        {
            if ((onlyIfOverLimit && _episodes.Count <= _store.MaxEpisodes) || _episodes.Count <= keep)
            {
                return;
            }

            old = _episodes.Take(_episodes.Count - keep).ToList();
            previousSummary = _summary;
        }

        var summarizer = _store.Options.Summarizer;
        if (summarizer is not null)
        {
            string? summary = null;
            try
            {
                summary = await summarizer(Name, previousSummary, old, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _store.Warn($"resumo da memória de {Name} falhou ({ex.Message}); cortando as lembranças mais velhas.");
            }

            if (!string.IsNullOrWhiteSpace(summary))
            {
                var ids = old.Select(e => e.Id).ToHashSet();
                lock (_lock)
                {
                    _episodes.RemoveAll(e => ids.Contains(e.Id));
                    _summary = MemoryText.Truncate(summary.Trim(), MaxSummaryLength);
                    TouchLocked();
                }

                _store.OnChanged(this);
                return;
            }
        }

        ct.ThrowIfCancellationRequested();
        if (TrimOldest(keep))
        {
            _store.OnChanged(this);
        }
    }

    /// <summary>
    /// Sem resumo: fica com <paramref name="keep"/> episódios — a metade mais nova sempre, e do resto os de maior
    /// importância (com um pouco de peso para os mais novos).
    /// </summary>
    private bool TrimOldest(int keep)
    {
        lock (_lock)
        {
            if (_episodes.Count <= keep)
            {
                return false;
            }

            var protectedCount = keep / 2;
            var pool = _episodes.Take(_episodes.Count - protectedCount).ToList();
            var slots = keep - protectedCount;
            var n = pool.Count;
            var kept = pool
                .Select((e, i) => (Episode: e, Score: (e.Importance * 0.7) + ((n <= 1 ? 1.0 : i / (double)(n - 1)) * 0.3)))
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.Episode.Id)
                .Take(slots)
                .Select(x => x.Episode.Id)
                .ToHashSet();
            var removed = pool.Where(e => !kept.Contains(e.Id)).Select(e => e.Id).ToHashSet();
            _episodes.RemoveAll(e => removed.Contains(e.Id));
            TouchLocked();
            return removed.Count > 0;
        }
    }

    private List<MemoryEpisode> RecallLocked(string? query, string? about, int max)
    {
        if (max <= 0 || _episodes.Count == 0)
        {
            return [];
        }

        var keywords = MemoryText.Keywords(query);
        var aboutKey = string.IsNullOrWhiteSpace(about) ? null : MemoryText.Normalize(about.Trim());
        var aboutTokens = aboutKey is null ? null : MemoryText.Tokens(about);
        var count = _episodes.Count;
        var scored = new List<(MemoryEpisode Episode, double Score)>();
        for (var i = 0; i < count; i++)
        {
            var e = _episodes[i];
            var tokens = MemoryText.Tokens(e.Text);
            if (aboutKey is not null && !IsAbout(e, tokens, aboutKey, aboutTokens!))
            {
                continue;
            }

            var recency = (i + 1) / (double)count;
            double score;
            if (keywords.Count > 0)
            {
                if (e.Kind is not null)
                {
                    tokens.AddRange(MemoryText.Tokens(e.Kind));
                }

                foreach (var a in e.About)
                {
                    tokens.AddRange(MemoryText.Tokens(a));
                }

                var relevance = MemoryText.Relevance(keywords, tokens);
                if (relevance <= 0)
                {
                    continue;
                }

                score = relevance + (e.Importance * 0.25) + (recency * 0.15);
            }
            else
            {
                score = (e.Importance * 0.5) + (recency * 0.5);
            }

            scored.Add((e, score));
        }

        return scored
            .OrderByDescending(s => s.Score)
            .ThenByDescending(s => s.Episode.Id)
            .Take(max)
            .Select(s => s.Episode)
            .ToList();
    }

    private static bool IsAbout(MemoryEpisode e, List<string> textTokens, string aboutKey, List<string> aboutTokens)
    {
        foreach (var a in e.About)
        {
            if (string.Equals(MemoryText.Normalize(a), aboutKey, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return aboutTokens.Count > 0 && aboutTokens.All(textTokens.Contains);
    }

    private List<MemoryEpisode> RecentLocked(int max, HashSet<long>? exclude)
    {
        var result = new List<MemoryEpisode>();
        for (var i = _episodes.Count - 1; i >= 0 && result.Count < max; i--)
        {
            var e = _episodes[i];
            if (exclude is null || !exclude.Contains(e.Id))
            {
                result.Add(e);
            }
        }

        return result;
    }

    private Dictionary<string, JsonElement> CopyFactsLocked() => new(_facts, StringComparer.OrdinalIgnoreCase);

    private Relationship[] SortedRelationshipsLocked() =>
        _relationships.Values.OrderBy(r => r.Who, StringComparer.OrdinalIgnoreCase).ToArray();

    private bool HasContentLocked() =>
        _facts.Count > 0 || _episodes.Count > 0 || _relationships.Count > 0 || !string.IsNullOrWhiteSpace(_summary);

    private void TouchLocked(DateTimeOffset? now = null)
    {
        _updatedAt = now ?? _store.Now;
        _changeVersion++;
    }

    private static string DescribeRelationship(Relationship r, TimeZoneInfo zone)
    {
        var sb = new StringBuilder();
        sb.Append(MemoryText.Feeling(r.Affinity))
            .Append(" (afinidade ").Append(MemoryText.Affinity(r.Affinity)).Append("), ")
            .Append(MemoryText.Meetings(r.Meetings));
        if (r.LastSeen is { } last)
        {
            sb.Append(", visto por último em ").Append(MemoryText.ShortDate(last, zone));
        }

        sb.Append('.');
        if (r.Notes.Count > 0)
        {
            sb.Append(" Notas: ").AppendJoin("; ", r.Notes).Append('.');
        }

        return sb.ToString();
    }

    private static void AppendEpisodes(StringBuilder sb, string title, List<MemoryEpisode> episodes, TimeZoneInfo zone)
    {
        if (episodes.Count == 0)
        {
            return;
        }

        sb.AppendLine(title);
        foreach (var e in episodes.OrderBy(e => e.Id))
        {
            AppendEpisode(sb, e, zone);
        }
    }

    private static void AppendEpisode(StringBuilder sb, MemoryEpisode e, TimeZoneInfo zone)
    {
        sb.Append("- [").Append(MemoryText.ShortDate(e.Time, zone));
        if (e.GameDay is { } day)
        {
            sb.Append(" · dia ").Append(day);
        }

        sb.Append("] ").Append(MemoryText.Truncate(e.Text, MaxDescribedEpisodeLength));
        if (e.About.Count > 0)
        {
            sb.Append(" (sobre ").AppendJoin(", ", e.About).Append(')');
        }

        sb.AppendLine();
    }

    private static string CleanKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var clean = key.Trim();
        if (clean.Length == 0)
        {
            throw new ArgumentException("A chave do fato está vazia.", nameof(key));
        }

        if (clean.Length > MemoryNames.MaxLength)
        {
            throw new ArgumentException($"A chave do fato passa de {MemoryNames.MaxLength} caracteres.", nameof(key));
        }

        return clean;
    }

    private static string CleanWho(string who)
    {
        ArgumentNullException.ThrowIfNull(who);
        var clean = who.Trim();
        if (clean.Length == 0)
        {
            throw new ArgumentException("O nome de quem está vazio.", nameof(who));
        }

        return clean.Length > MemoryNames.MaxLength ? clean[..MemoryNames.MaxLength] : clean;
    }
}
