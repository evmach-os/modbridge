using System.Text.Json.Serialization;
using ModBridge.Sdk;

namespace ModBridge.Coop.Rules;

/// <summary>O que houve com uma marca neste computador.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProgressResult>))]
public enum ProgressResult
{
    /// <summary>Foi feita aqui e contada à sala.</summary>
    Sent,

    /// <summary>Veio de um amigo e já vale no save daqui.</summary>
    Applied,

    /// <summary>Veio de um amigo, mas aqui já estava feita.</summary>
    Already,

    /// <summary>Veio de um amigo e espera o jogo (ou a cópia do save).</summary>
    Waiting,

    /// <summary>A pessoa escolheu não receber este tipo.</summary>
    Off,

    /// <summary>O jogo daqui não aceitou.</summary>
    Refused,
}

/// <summary>
/// O progresso desta sala (§26.8): o que cada um fez desde que ela abriu, nunca o save inteiro. A regra é uma só: <b>vale o
/// maior estado</b>. Por isso ordem e repetição não importam, dois que fazem a mesma coisa não brigam, e nada volta atrás.
/// </summary>
public sealed class ProgressBook
{
    /// <summary>Uma marca da sala.</summary>
    public sealed class Entry
    {
        internal Entry(CoopProgressInfo info) => Info = info;

        /// <summary>O que é.</summary>
        public CoopProgressInfo Info { get; internal set; }

        /// <summary>O estado na sala.</summary>
        public uint State { get; internal set; }

        /// <summary>O nome de quem o levou até aí. O número não serve: outra pessoa pode ganhá-lo depois.</summary>
        public string Who { get; internal set; } = "";

        /// <summary>Quando.</summary>
        public DateTimeOffset At { get; internal set; }

        /// <summary>O que houve aqui.</summary>
        public ProgressResult Result { get; internal set; }

        /// <summary>Já era assim no mundo do host quando se entrou na sala.</summary>
        public bool Old { get; internal set; }

        internal long Order { get; set; }
    }

    private const int MaxKey = 128;
    private const int MaxName = 80;
    private const int MaxLearned = 4096;

    private readonly Dictionary<string, CoopProgressInfo> _known = new(StringComparer.Ordinal);
    private readonly Dictionary<string, uint> _here = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Entry> _room = new(StringComparer.Ordinal);

    /// <summary>O jogo já disse o que divide?</summary>
    public bool Ready => _known.Count > 0;

    /// <summary>O jogo aceita marcas fora da lista: as de uma área que ainda não carregou.</summary>
    public bool Open { get; private set; }

    /// <summary>Cresce a cada mudança.</summary>
    public long Order { get; private set; }

    /// <summary>As marcas da sala, da mais nova para a mais antiga.</summary>
    public IEnumerable<Entry> Entries => _room.Values.OrderByDescending(e => e.Order);

    /// <summary>O que o jogo divide e como está o save daqui. De novo a cada tanto: o jogador pode ter carregado um save anterior.</summary>
    /// <param name="marks">O catálogo do jogo.</param>
    /// <param name="wanted">A pessoa recebe este tipo?</param>
    /// <param name="open">Ver <see cref="Open"/>.</param>
    public void Learn(IEnumerable<CoopProgressInfo> marks, Func<string, bool> wanted, bool open = false)
    {
        Open = open;
        ArgumentNullException.ThrowIfNull(marks);
        ArgumentNullException.ThrowIfNull(wanted);
        foreach (var mark in marks)
        {
            _known[mark.Key] = mark;
            _here[mark.Key] = mark.State;
            if (_room.GetValueOrDefault(mark.Key) is { Result: ProgressResult.Applied or ProgressResult.Already } entry && entry.State > mark.State && wanted(mark.Kind))
            {
                entry.Result = ProgressResult.Waiting; // o save anterior não tem o que veio da sala
            }
        }
    }

    /// <summary>Uma marca que o jogo ainda não listou. Só vale com <see cref="Open"/>, só "feita" e com tipo e nome; quem confere o resto é
    /// o jogo, ao gravar.</summary>
    public void Meet(string? key, string? kind, string? name, string? act = null, string? detail = null)
    {
        if (Open && key is { Length: > 0 and <= MaxKey } && kind is CoopProgressKinds.World or CoopProgressKinds.Milestone or CoopProgressKinds.Loot
            && !_known.ContainsKey(key) && _known.Count < MaxLearned)
        {
            var shown = Clean(name);
            _known[key] = new CoopProgressInfo(key, kind, shown.Length > 0 || name == "" ? shown : key, 0, 1) { Act = Clean(act), Detail = Clean(detail) };
        }
    }

    private static string Clean(string? text) => new string([.. (text ?? "").Where(c => !char.IsControl(c)).Take(MaxName)]).Trim();

    /// <summary>O jogo daqui avisou. Devolve o que contar à sala; nulo = nada (a sala já sabia ou a pessoa não divide isto). O estado
    /// lido em <see cref="Learn"/> não conta: a leitura pode chegar antes do aviso, e o jogo só avisa o que mudou jogando.</summary>
    public ProgressMark? Happened(string key, uint state, string self, bool share, DateTimeOffset now)
    {
        if (!_known.TryGetValue(key, out var info) || state == 0 || state > info.Max)
        {
            return null;
        }

        _here[key] = Math.Max(Here(key), state);
        var entry = _room.GetValueOrDefault(key);
        if (entry?.State >= state)
        {
            entry.Result = entry.Result is ProgressResult.Waiting && state >= entry.State ? ProgressResult.Already : entry.Result;
            return null;
        }

        if (!share)
        {
            return null;
        }

        Raise(info, state, self, ProgressResult.Sent, now);
        return new ProgressMark(key, state, self, info.Kind, info.Name, Act: info.Act, Detail: info.Detail);
    }

    /// <summary>Alguém da sala fez isto. Verdadeiro = é novidade (o host repassa).</summary>
    public bool Arrived(ProgressMark mark, bool wanted, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(mark);
        if (mark.Key is null || !_known.TryGetValue(mark.Key, out var info) || mark.State == 0 || mark.State > info.Max
            || _room.GetValueOrDefault(mark.Key)?.State >= mark.State)
        {
            return false;
        }

        Raise(info, mark.State, mark.Who ?? "", Here(mark.Key) >= mark.State ? ProgressResult.Already : wanted ? ProgressResult.Waiting : ProgressResult.Off, now, mark.Old);
        return true;
    }

    /// <summary>O que falta gravar no save daqui.</summary>
    public IReadOnlyList<Entry> ToWrite() => [.. _room.Values.Where(e => e.Result == ProgressResult.Waiting).OrderBy(e => e.Order)];

    /// <summary>A resposta do jogo a uma gravação.</summary>
    public void Written(string key, bool applied)
    {
        if (_room.GetValueOrDefault(key) is { Result: ProgressResult.Waiting } entry)
        {
            entry.Result = applied ? ProgressResult.Applied : ProgressResult.Refused;
            _here[key] = applied ? Math.Max(Here(key), entry.State) : Here(key);
        }
    }

    /// <summary>A pessoa deixou de receber este tipo: o que esperava não é mais gravado.</summary>
    public void Drop(string kind)
    {
        foreach (var entry in _room.Values.Where(e => e.Result == ProgressResult.Waiting && e.Info.Kind == kind))
        {
            entry.Result = ProgressResult.Off;
        }
    }

    /// <summary>O mundo daqui inteiro, para quem entra: portas, chefes e lugares de descanso já feitos. Os itens não: foram de quem jogava.</summary>
    public IReadOnlyList<ProgressMark> World(string self) =>
        [.. _known.Values.Where(k => k.Kind != CoopProgressKinds.Loot && Here(k.Key) > 0)
            .Select(k => new ProgressMark(k.Key, Math.Min(Here(k.Key), k.Max), self, k.Kind, k.Name, true, k.Act, k.Detail))];

    /// <summary>O que mudou depois deste ponto.</summary>
    public IReadOnlyList<ProgressMark> Since(long order) => Marks(e => e.Order > order);

    /// <summary>O que foi feito aqui.</summary>
    public IReadOnlyList<ProgressMark> Mine() => Marks(e => e.Result == ProgressResult.Sent);

    private IReadOnlyList<ProgressMark> Marks(Func<Entry, bool> wanted) =>
        [.. _room.Values.Where(wanted).OrderBy(e => e.Order).Select(e => new ProgressMark(e.Info.Key, e.State, e.Who, e.Info.Kind, e.Info.Name, e.Old, e.Info.Act, e.Info.Detail))];

    /// <summary>O tipo de uma marca; nulo = este jogo não a divide.</summary>
    public string? KindOf(string? key) => key is not null && _known.TryGetValue(key, out var info) ? info.Kind : null;

    private uint Here(string key) => _here.GetValueOrDefault(key);

    private void Raise(CoopProgressInfo info, uint state, string who, ProgressResult result, DateTimeOffset now, bool old = false)
    {
        if (!_room.TryGetValue(info.Key, out var entry))
        {
            _room[info.Key] = entry = new Entry(info);
        }

        (entry.State, entry.Who, entry.Result, entry.At, entry.Old, entry.Order) = (state, who, result, now, old, ++Order);
    }
}
