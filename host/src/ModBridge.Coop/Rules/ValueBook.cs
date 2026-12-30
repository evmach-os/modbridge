namespace ModBridge.Coop.Rules;

/// <summary>Até onde as mudanças de um computador já entraram no total: todas até <paramref name="Upto"/>, e estas de depois.</summary>
public sealed record ValueSeen(long Upto, IReadOnlyList<long>? Extras = null)
{
    internal bool Has(long number) => number <= Upto || Extras?.Contains(number) == true;

    internal ValueSeen With(long number)
    {
        var all = new SortedSet<long>(Extras ?? []) { number };
        var upto = Upto;
        while (all.Remove(upto + 1))
        {
            upto++;
        }

        return new ValueSeen(upto, all.Count > 0 ? [.. all] : null);
    }
}

/// <summary>
/// Os números que a sala soma (§26.8): karma, reputação. Ninguém troca o seu número pelo do outro: a sala guarda quanto <b>mudou</b> desde que
/// a campanha começou, e cada save recebe as mudanças dos outros por cima do que já tinha. O host guarda o total. Cada mudança tem dono e
/// número: repetir, cair no meio ou chegar fora de ordem não soma de novo.
/// </summary>
public sealed class ValueBook
{
    /// <summary>Uma mudança ainda não confirmada pelo host.</summary>
    public sealed record Change(long Number, long Delta);

    /// <summary>Uma gravação pedida ao jogo e ainda sem resposta. A mesma, com o mesmo nome, até ele responder.</summary>
    /// <param name="Once">O nome dela, para o jogo não somar duas vezes.</param>
    /// <param name="Delta">Quanto.</param>
    /// <param name="Before">Quanto era antes.</param>
    public sealed record Flight(string Once, long Delta, long Before);

    /// <summary>Um valor como fica no disco.</summary>
    public sealed record Kept(string Key, long Total, long Turn, long? Applied, long Number, IReadOnlyList<Change> Pending, IReadOnlyDictionary<string, ValueSeen> Seen, Flight? Flight);

    private sealed class Sum
    {
        public long Total;
        public long Turn;
        public long? Applied;                                    // quanto do total o save daqui já tem; nulo = ainda não se sabe
        public long Number;                                      // da última mudança feita aqui
        public List<Change> Pending = [];
        public Dictionary<string, ValueSeen> Seen = new(StringComparer.Ordinal);
        public Flight? Flight;
        public bool Unsure;                                      // a gravação é de antes de fechar: não se sabe se valeu
    }

    private const int MaxKeys = 512;
    private const int MaxSources = 64;
    private const int MaxExtras = 256;
    private const long MaxDelta = 1_000_000_000_000;

    private readonly Dictionary<string, Sum> _all = new(StringComparer.Ordinal);
    private long _flights;

    /// <summary>É o livro de quem hospeda.</summary>
    public bool IsHost { get; init; }

    /// <summary>De quem são as mudanças daqui. Aleatório, sem nada da pessoa.</summary>
    public string Source { get; private set; } = NewId()[..12];

    /// <summary>Muda quando há algo a guardar no disco.</summary>
    public long Changes { get; private set; }

    /// <summary>Um nome aleatório.</summary>
    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>O total da sala, com o que ainda está a caminho do host.</summary>
    public long Total(string key) => _all.TryGetValue(key, out var s) ? s.Total + s.Pending.Sum(c => c.Delta) : 0;

    /// <summary>O jogo daqui mudou o número jogando. Devolve o que mandar ao host; nulo = nada a mandar (no host, já entrou no total).</summary>
    public ValueNote? Happened(string key, long delta)
    {
        if (delta is 0 or > MaxDelta or < -MaxDelta || Get(key) is not { } s)
        {
            return null;
        }

        Changes++;
        s.Applied += delta; // o save daqui já o tem
        if (IsHost)
        {
            s.Total += delta;
            s.Turn++;
            s.Applied ??= s.Total;
            return null;
        }

        var change = new Change(++s.Number, delta);
        s.Pending.Add(change);
        return new ValueNote(key, delta, Source, change.Number);
    }

    /// <summary>Host: a mudança de um amigo. Verdadeiro = é nova. Repetida, também merece resposta: o total diz que já entrou.</summary>
    public bool Arrived(ValueNote note)
    {
        ArgumentNullException.ThrowIfNull(note);
        if (!IsHost || note.Key is null || note.Source is not { Length: > 0 and <= 32 } || note.Number <= 0 || note.Delta is 0 or > MaxDelta or < -MaxDelta
            || Get(note.Key) is not { } s)
        {
            return false;
        }

        var seen = s.Seen.GetValueOrDefault(note.Source);
        if (seen?.Has(note.Number) == true || seen?.Extras?.Count >= MaxExtras || (seen is null && s.Seen.Count >= MaxSources))
        {
            return false;
        }

        s.Applied ??= s.Total;
        s.Seen[note.Source] = (seen ?? new ValueSeen(0)).With(note.Number);
        s.Total += note.Delta;
        s.Turn++;
        Changes++;
        return true;
    }

    /// <summary>O que dizer a todos.</summary>
    public TotalNote? Tell(string key) => IsHost && Get(key) is { } s ? new TotalNote(key, s.Total, s.Turn, new Dictionary<string, ValueSeen>(s.Seen, StringComparer.Ordinal)) : null;

    /// <summary>Convidado: o total do host. Verdadeiro = algo mudou.</summary>
    public bool Told(TotalNote note)
    {
        ArgumentNullException.ThrowIfNull(note);
        if (IsHost || note.Key is null || Get(note.Key) is not { } s || note.Turn < s.Turn)
        {
            return false;
        }

        var before = (s.Total, s.Pending.Count, s.Applied);
        if (note.Seen?.GetValueOrDefault(Source) is { } seen)
        {
            s.Pending.RemoveAll(c => seen.Has(c.Number));
        }

        (s.Total, s.Turn) = (note.Total, note.Turn);
        s.Applied ??= Total(note.Key); // quem acabou de entrar: o que veio antes não é dele, e o que ele fez já está no save
        var changed = before != (s.Total, s.Pending.Count, s.Applied);
        Changes += changed ? 1 : 0;
        return changed;
    }

    /// <summary>O que o host ainda não confirmou, para mandar de novo.</summary>
    public IReadOnlyList<ValueNote> Unconfirmed() =>
        [.. _all.SelectMany(p => p.Value.Pending.Select(c => new ValueNote(p.Key, c.Delta, Source, c.Number))).OrderBy(n => n.Number)];

    /// <summary>O que falta somar no save daqui; nulo = nada. Pedir de novo antes da resposta devolve o mesmo.</summary>
    /// <param name="key">O valor.</param>
    /// <param name="here">Quanto é agora no save.</param>
    /// <param name="low">O mínimo do jogo.</param>
    /// <param name="high">O máximo do jogo.</param>
    public Flight? Due(string key, long here, long low, long high)
    {
        if (!_all.TryGetValue(key, out var s) || s.Applied is not { } applied)
        {
            return null;
        }

        if (s.Unsure && s.Flight is { } old)
        {
            // Fechou entre o pedido e a resposta. O save diz: se ainda é o de antes, não valeu.
            s.Unsure = false;
            if (here != old.Before || Math.Clamp(old.Before + old.Delta, low, high) == old.Before)
            {
                Landed(key);
                applied = s.Applied!.Value;
            }
        }

        if (s.Flight is null && Total(key) - applied is not 0 and var due)
        {
            s.Flight = new Flight($"{Source}:{++_flights}", due, here);
            Changes++;
        }

        return s.Flight;
    }

    /// <summary>O jogo somou.</summary>
    public void Landed(string key)
    {
        if (_all.TryGetValue(key, out var s) && s.Flight is { } flight)
        {
            s.Applied += flight.Delta;
            s.Flight = null;
            Changes++;
        }
    }

    /// <summary>A pessoa (ou a sala) deixou de dividir este: o que passar enquanto isso não é dela, nem ao ligar de novo.</summary>
    public void Leave(string key)
    {
        if (_all.TryGetValue(key, out var s) && s.Flight is null && (s.Applied is not null || s.Pending.Count > 0))
        {
            s.Applied = null;
            s.Pending.Clear();
            Changes++;
        }
    }

    /// <summary>Convidado: o que os outros mudarem agora não é para o save daqui, mas o que se faz aqui ainda vai ao host.</summary>
    public void Skip(string key)
    {
        if (_all.TryGetValue(key, out var s) && s is { Flight: null, Applied: not null })
        {
            s.Applied = null;
            Changes++;
        }
    }

    /// <summary>Falta somar algo aqui, e ainda não se pediu ao jogo?</summary>
    public bool IsBehind(string key) => _all.TryGetValue(key, out var s) && s is { Flight: null, Applied: { } applied } && Total(key) != applied;

    /// <summary>Host: volta a dividir a partir do total de agora.</summary>
    public void Join(string key)
    {
        if (IsHost && Get(key) is { Applied: null } s)
        {
            s.Applied = s.Total;
        }
    }

    /// <summary>O que guardar no disco.</summary>
    public (string Source, long Flights, IReadOnlyList<Kept> Values) Keep() =>
        (Source, _flights, [.. _all.Select(p => new Kept(p.Key, p.Value.Total, p.Value.Turn, p.Value.Applied, p.Value.Number, [.. p.Value.Pending], new Dictionary<string, ValueSeen>(p.Value.Seen), p.Value.Flight))]);

    /// <summary>O registro de outro dia. Vem antes de qualquer total do host.</summary>
    public void Recall(string source, long flights, IEnumerable<Kept> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        // O que se fez aqui antes de saber de que campanha a sala é continua valendo, com números novos.
        var mine = _all.SelectMany(p => p.Value.Pending.Select(c => (p.Key, c))).OrderBy(x => x.c.Number).ToList();
        _all.Clear();
        (Source, _flights) = (source is { Length: > 0 and <= 32 } ? source : Source, flights);
        foreach (var k in values.Where(k => k.Key is not null).Take(MaxKeys))
        {
            _all[k.Key] = new Sum
            {
                Total = k.Total, Turn = k.Turn, Applied = k.Applied, Number = k.Number, Pending = [.. k.Pending ?? []], Flight = k.Flight, Unsure = k.Flight is not null,
                Seen = new(k.Seen ?? new Dictionary<string, ValueSeen>(), StringComparer.Ordinal),
            };
        }

        foreach (var (key, change) in mine)
        {
            _ = Happened(key, change.Delta);
        }

        Changes++;
    }

    private Sum? Get(string key)
    {
        if (!_all.TryGetValue(key, out var s) && _all.Count < MaxKeys && key.Length is > 0 and <= 128)
        {
            _all[key] = s = new Sum();
        }

        return s;
    }
}
