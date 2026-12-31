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

    /// <summary>Já valeu aqui, mas o save carregado ao reabrir a sala é de antes: espera a pessoa pedir (<see cref="ProgressBook.Recover"/>).</summary>
    Missing,

    /// <summary>Fica só no mundo de quem hospeda: o jogo não a divide, a sala só ajuda o host, ou depende de uma escolha diferente.</summary>
    HostOnly,

    /// <summary>Uma escolha: aqui o caminho tomado é outro, e não se troca.</summary>
    Different,

    /// <summary>O jogo disse que gravou, e ao reler não estava lá: não se tenta mais até o fim da sala.</summary>
    Quarantined,
}

/// <summary>
/// O progresso desta sala (§26.8): o que cada um fez desde que ela abriu, nunca o save inteiro. A regra é uma só: <b>vale o
/// maior estado</b>. Por isso ordem e repetição não importam, dois que fazem a mesma coisa não brigam, e nada volta atrás.
/// <para>
/// O jogo que publica pelas seis formas ganha mais três regras. A etapa cresce dentro de uma <b>passagem</b> da história, e só quem hospeda
/// começa outra. A escolha é de quem chegou primeiro ao host. O grupo é o do host. O valor fica em <see cref="ValueBook"/>.
/// </para>
/// </summary>
public sealed partial class ProgressBook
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

        /// <summary>A passagem da história de <see cref="State"/>.</summary>
        public uint Round { get; internal set; }

        /// <summary>Numa escolha, o caminho da sala.</summary>
        public string Choice { get; internal set; } = "";

        /// <summary>Num grupo, quem está nele no jogo do host.</summary>
        public IReadOnlyList<CoopMember> Members { get; internal set; } = [];

        /// <summary>O que pedir ao jogo agora: uma etapa por vez, quando ele não sabe ir direto.</summary>
        public uint Step { get; internal set; }

        /// <summary>Como estava no save daqui antes da primeira gravação; nulo = nada foi gravado.</summary>
        public string? Before { get; internal set; }

        internal long Order { get; set; }

        internal DateTimeOffset? CheckAt { get; set; }

        internal int Strikes { get; set; }

        internal bool Warned { get; set; }
    }

    // Como a coisa está neste save.
    private readonly record struct Standing(uint Round, uint State, string Choice, IReadOnlyList<CoopMember> Members)
    {
        public static readonly Standing None = new(0, 0, "", []);

        public override string ToString() => Choice.Length > 0 ? Choice : Members.Count > 0 ? string.Join(" ", Members.Select(m => $"{m.Id}:{m.State}"))
            : Round > 0 ? $"{Round}/{State}" : $"{State}";
    }

    /// <summary>Uma marca como fica no disco.</summary>
    /// <remarks><c>Before</c>: como estava aqui antes.</remarks>
    public sealed record Kept(
        string Key, string Kind, string Shape, string Name, uint State, string Who, DateTimeOffset At, ProgressResult Result, bool Old, long Order,
        string Choice = "", IReadOnlyList<CoopMember>? Members = null, string? Before = null);

    private const int MaxKey = 128;
    private const int MaxName = 80;
    private const int MaxLearned = 4096;
    private const int MaxStrikes = 2;

    /// <summary>Quanto o jogo tem para mostrar o que acabou de gravar.</summary>
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(2);

    private readonly Dictionary<string, CoopProgressInfo> _known = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Standing> _here = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Entry> _room = new(StringComparer.Ordinal);
    private readonly HashSet<string> _recalled = new(StringComparer.Ordinal);   // do disco, ainda não comparadas com o save
    private readonly HashSet<string> _apart = new(StringComparer.Ordinal);      // escolhas em que o host tomou outro caminho

    /// <summary>É o livro de quem hospeda: a palavra dele vale nas escolhas, nos grupos e nas passagens.</summary>
    public bool IsHost { get; init; }

    /// <summary>A sala só ajuda o host: aqui nada é gravado, fora o que se entrega a cada um.</summary>
    public bool HelpsHost { get; set; }

    /// <summary>Muda quando há algo a guardar no disco.</summary>
    public long Changes { get; private set; }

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
    /// <param name="now">Agora, para conferir o que foi gravado.</param>
    public void Learn(IEnumerable<CoopProgressInfo> marks, Func<string, bool> wanted, bool open = false, DateTimeOffset now = default)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        Learn(marks, info => wanted(info.Kind), open, now);
    }

    /// <inheritdoc cref="Learn(IEnumerable{CoopProgressInfo}, Func{string, bool}, bool, DateTimeOffset)"/>
    public void Learn(IEnumerable<CoopProgressInfo> marks, Func<CoopProgressInfo, bool> wanted, bool open, DateTimeOffset now)
    {
        Open = open;
        ArgumentNullException.ThrowIfNull(marks);
        ArgumentNullException.ThrowIfNull(wanted);
        foreach (var mark in marks)
        {
            _known[mark.Key] = mark;
            _here[mark.Key] = new Standing(mark.Round, mark.State, mark.Choice, mark.Members);
            if (_room.GetValueOrDefault(mark.Key) is not { } entry)
            {
                continue;
            }

            entry.Info = mark;
            if (_recalled.Remove(mark.Key))
            {
                Compare(entry);
            }
            else if (entry.Result is ProgressResult.Applied or ProgressResult.Already or ProgressResult.Waiting)
            {
                Check(entry, wanted(mark), now);
            }
        }
    }

    // A primeira leitura depois de reabrir a sala: quem manda é o save do jogo.
    private void Compare(Entry entry)
    {
        if (Holds(entry))
        {
            entry.Result = entry.Result is ProgressResult.Waiting or ProgressResult.Missing ? ProgressResult.Already : entry.Result;
        }
        else if (IsDifferent(entry))
        {
            Settle(entry, ProgressResult.Different);
        }
        else if (entry.Result is ProgressResult.Applied or ProgressResult.Already or ProgressResult.Sent)
        {
            if (entry.Info.Shaped)
            {
                Settle(entry, ProgressResult.Missing);
            }
            else
            {
                _room.Remove(entry.Info.Key); // o jogo de antes das formas começa cada sala do que o save tem
                Changes++;
            }
        }
    }

    private void Check(Entry entry, bool wanted, DateTimeOffset now)
    {
        if (Holds(entry))
        {
            if (entry.CheckAt <= now)
            {
                (entry.CheckAt, entry.Strikes) = (null, 0);
            }

            if (entry.Result == ProgressResult.Waiting && entry.Info.Shaped)
            {
                Settle(entry, ProgressResult.Already);
            }

            return;
        }

        if (entry.Result == ProgressResult.Waiting || !wanted || entry.CheckAt > now)
        {
            return;
        }

        if (IsDifferent(entry))
        {
            Settle(entry, ProgressResult.Different);
        }
        else if (entry.CheckAt is not null && ++entry.Strikes >= MaxStrikes)
        {
            entry.CheckAt = null;
            Settle(entry, ProgressResult.Quarantined);
        }
        else
        {
            entry.CheckAt = null;
            Settle(entry, ProgressResult.Waiting); // o save anterior não tem o que veio da sala, ou a gravação não pegou
        }
    }

    /// <summary>Há gravação à espera de conferência.</summary>
    public bool HasChecks(DateTimeOffset now) => _room.Values.Any(e => e.CheckAt <= now);

    /// <summary>O save daqui já tem o que a sala tem?</summary>
    private bool Holds(Entry entry)
    {
        var here = Here(entry.Info.Key);
        return entry.Info.Shape switch
        {
            CoopProgressShapes.Choice => here.Choice == entry.Choice,
            CoopProgressShapes.Group => CoopMember.Same(here.Members, entry.Members),
            _ => !Ahead(entry.Round, entry.State, here),
        };
    }

    private bool IsDifferent(Entry entry) =>
        entry.Info.Shape == CoopProgressShapes.Choice && Here(entry.Info.Key).Choice is { Length: > 0 } mine && mine != entry.Choice;

    // Numa passagem maior, qualquer estado está adiante de todos os da anterior.
    private static bool Ahead(uint round, uint state, Standing of) => round > of.Round || (round == of.Round && state > of.State);

    private void Settle(Entry entry, ProgressResult result)
    {
        if (entry.Result != result)
        {
            entry.Result = result;
            Changes++;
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
    /// lido em <c>Learn</c> não conta: a leitura pode chegar antes do aviso, e o jogo só avisa o que mudou jogando.</summary>
    public ProgressMark? Happened(string key, uint state, string self, bool share, DateTimeOffset now, uint round = 0, string choice = "")
    {
        if (!_known.TryGetValue(key, out var info) || info.Shape is CoopProgressShapes.Value or CoopProgressShapes.Group)
        {
            return null;
        }

        var entry = _room.GetValueOrDefault(key);
        if (info.Shape == CoopProgressShapes.Choice)
        {
            if (!IsPath(info, choice))
            {
                return null;
            }

            state = 1;
            _here[key] = Here(key) with { State = 1, Choice = choice };
            if (entry is not null)
            {
                // Um amigo escolheu antes: a sala fica com a dele, e aqui fica a da pessoa.
                Settle(entry, entry.Choice != choice ? ProgressResult.Different : entry.Result == ProgressResult.Waiting ? ProgressResult.Already : entry.Result);
                return null;
            }
        }
        else
        {
            if (state == 0 || state > info.Max)
            {
                return null;
            }

            if (Ahead(round, state, Here(key)))
            {
                _here[key] = Here(key) with { Round = round, State = state };
            }

            if (entry is not null && !Ahead(round, state, Of(entry)))
            {
                Settle(entry, entry.Result is ProgressResult.Waiting && !Ahead(entry.Round, entry.State, new(round, state, "", [])) ? ProgressResult.Already : entry.Result);
                return null;
            }
        }

        if (!share)
        {
            return null;
        }

        Raise(info, new(round, state, choice, []), self, ProgressResult.Sent, now);
        return new ProgressMark(key, state, self, info.Kind, info.Name, Act: info.Act, Detail: info.Detail) { Round = round, Choice = choice };
    }

    /// <summary>Host: o grupo no jogo daqui agora. Devolve o que contar à sala; nulo = é o que ela já sabe.</summary>
    public ProgressMark? Gathered(string key, IReadOnlyList<CoopMember> members, string self, bool share, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(members);
        if (!IsHost || !share || !_known.TryGetValue(key, out var info) || info.Shape != CoopProgressShapes.Group)
        {
            return null;
        }

        _here[key] = Here(key) with { Members = members };
        if (_room.GetValueOrDefault(key) is { } entry && CoopMember.Same(entry.Members, members))
        {
            return null;
        }

        Raise(info, new(0, 1, "", members), self, ProgressResult.Sent, now);
        return ToMark(_room[key]);
    }

    /// <summary>Alguém da sala fez isto. Verdadeiro = é novidade (o host repassa).</summary>
    public bool Arrived(ProgressMark mark, bool wanted, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(mark);
        if (mark.Key is null || !_known.TryGetValue(mark.Key, out var info) || !Fits(info, mark))
        {
            return false;
        }

        var to = new Standing(mark.Round, mark.State, mark.Choice ?? "", mark.Members ?? []);
        var entry = _room.GetValueOrDefault(mark.Key);
        var here = Here(mark.Key);
        bool holds;
        switch (info.Shape)
        {
            case CoopProgressShapes.Choice:
                // Vale a primeira que chegou ao host, contando a do save dele. No convidado, a palavra do host troca a que ainda estava a caminho.
                if (IsHost ? entry is not null || here.Choice.Length > 0 : entry?.Choice == to.Choice)
                {
                    return false;
                }

                if (here.Choice.Length > 0 && here.Choice != to.Choice)
                {
                    Raise(info, to, mark.Who ?? "", ProgressResult.Different, now, mark.Old);
                    return true;
                }

                holds = here.Choice == to.Choice;
                break;
            case CoopProgressShapes.Group:
                if (IsHost || (entry is not null && CoopMember.Same(entry.Members, to.Members)))
                {
                    return false;
                }

                holds = CoopMember.Same(here.Members, to.Members);
                break;
            default:
                if (entry is not null && !Ahead(to.Round, to.State, Of(entry)))
                {
                    return false;
                }

                holds = !Ahead(to.Round, to.State, here);
                break;
        }

        Raise(info, to, mark.Who ?? "", holds ? ProgressResult.Already : !wanted ? ProgressResult.Off : IsHostOnly(info) ? ProgressResult.HostOnly : ProgressResult.Waiting, now, mark.Old);
        return true;
    }

    private bool Fits(CoopProgressInfo info, ProgressMark mark) => info.Shape switch
    {
        CoopProgressShapes.Value => false,
        CoopProgressShapes.Choice => IsPath(info, mark.Choice),
        CoopProgressShapes.Group => mark.Members is { Count: <= CoopMember.Max },
        // Só quem hospeda leva a sala de volta: um convidado não começa outra passagem.
        _ => mark.State > 0 && mark.State <= info.Max && (!IsHost || mark.Round <= Round),
    };

    private static bool IsPath(CoopProgressInfo info, string? choice) =>
        choice is { Length: > 0 and <= MaxKey } && (info.Paths.Count == 0 || info.Paths.Any(p => p.Id == choice));

    /// <summary>Em que passagem o jogo daqui está.</summary>
    public uint Round => _here.Count == 0 ? 0 : _here.Values.Max(h => h.Round);

    /// <summary>A escolha que vale na sala, para quem mandou outra; nulo = não há.</summary>
    public ProgressMark? Winner(string? key, string self)
    {
        if (key is null || !_known.TryGetValue(key, out var info) || info.Shape != CoopProgressShapes.Choice)
        {
            return null;
        }

        return _room.GetValueOrDefault(key) is { } entry ? ToMark(entry)
            : Here(key).Choice is { Length: > 0 } mine ? new ProgressMark(key, 1, self, info.Kind, info.Name, true, info.Act, info.Detail) { Choice = mine }
            : null;
    }

    /// <summary>As escolhas em que o host tomou outro caminho, vistas ao comparar as campanhas. O que depende delas fica só no mundo dele.</summary>
    public void SetApart(IEnumerable<string> keys)
    {
        _apart.Clear();
        _apart.UnionWith(keys);
    }

    private bool IsHostOnly(CoopProgressInfo info) =>
        info.Apply == CoopProgressApplies.Never || (HelpsHost && info.Kind != CoopProgressKinds.Loot) || DependsOnAnother(info, 0);

    // Depende de uma escolha que aqui foi outra, direta ou indiretamente.
    private bool DependsOnAnother(CoopProgressInfo info, int depth) => depth < 16 && info.Needs.Any(need =>
    {
        var (key, _) = Need(need);
        return _apart.Contains(key) || _room.GetValueOrDefault(key)?.Result == ProgressResult.Different
            || (_known.TryGetValue(key, out var before) && before != info && DependsOnAnother(before, depth + 1));
    });

    private static (string Key, string Want) Need(string need) => need.LastIndexOf('=') is > 0 and var at ? (need[..at], need[(at + 1)..]) : (need, "");

    private bool Met(string need)
    {
        var (key, want) = Need(need);
        var here = Here(key);
        return want.Length == 0 ? here.State > 0 || here.Choice.Length > 0
            : _known.GetValueOrDefault(key)?.Shape == CoopProgressShapes.Choice ? here.Choice == want
            : uint.TryParse(want, out var least) && here.State >= least;
    }

    /// <summary>O que dá para gravar agora no save daqui: com o que vem antes já feito, e uma etapa por vez.</summary>
    public IReadOnlyList<Entry> ToWrite()
    {
        var ready = new List<Entry>();
        foreach (var entry in _room.Values.Where(e => e.Result == ProgressResult.Waiting).OrderBy(e => e.Order))
        {
            var (info, here) = (entry.Info, Here(entry.Info.Key));
            entry.Step = entry.State;
            if (info.Shaped)
            {
                if (IsHostOnly(info))
                {
                    Settle(entry, ProgressResult.HostOnly);
                    continue;
                }

                // Outra passagem: quem leva a história até lá é a etapa. O resto espera o jogo chegar.
                if (!info.Needs.All(Met) || (info.Shape != CoopProgressShapes.Stage && entry.Round > Round))
                {
                    continue;
                }

                if (info.Shape == CoopProgressShapes.Stage && !info.Jump && entry.Round == here.Round)
                {
                    entry.Step = Math.Min(entry.State, here.State + 1);
                }
            }

            ready.Add(entry);
        }

        return ready;
    }

    /// <summary>A resposta do jogo a uma gravação. Verdadeiro = terminou (não falta outra etapa).</summary>
    public bool Written(string key, bool applied, DateTimeOffset now = default)
    {
        if (_room.GetValueOrDefault(key) is not { Result: ProgressResult.Waiting } entry)
        {
            return false;
        }

        Changes++;
        if (!applied)
        {
            entry.Result = ProgressResult.Refused;
            return true;
        }

        var here = Here(key);
        entry.Before ??= here.ToString();
        var step = entry.Step > 0 ? entry.Step : entry.State;
        _here[key] = entry.Info.Shape is CoopProgressShapes.Choice or CoopProgressShapes.Group ? Of(entry)
            : Ahead(entry.Round, step, here) ? here with { Round = entry.Round, State = step } : here;
        if (step < entry.State)
        {
            return false;
        }

        entry.Result = ProgressResult.Applied;
        entry.CheckAt = entry.Info.Shaped ? now + SettleTime : null;
        return true;
    }

    /// <summary>A pessoa quer de novo o que o save carregado não tem. Devolve quantas.</summary>
    public int Recover()
    {
        var all = _room.Values.Where(e => e.Result == ProgressResult.Missing).ToList();
        all.ForEach(e => Settle(e, ProgressResult.Waiting));
        return all.Count;
    }

    /// <summary>A pessoa ainda não viu a cena que conta isto?</summary>
    public bool IsSpoiler(CoopProgressInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return info.Seen.Length > 0 && !Met(info.Seen);
    }

    /// <summary>O nome para mostrar de uma chave.</summary>
    public string NameOf(string key) => _known.GetValueOrDefault(key)?.Name ?? "";

    /// <summary>A pessoa deixou de receber estes: o que esperava não é mais gravado.</summary>
    public void Drop(Func<CoopProgressInfo, bool> which)
    {
        foreach (var entry in _room.Values.Where(e => e.Result == ProgressResult.Waiting && which(e.Info)))
        {
            Settle(entry, ProgressResult.Off);
        }
    }

    /// <summary>O mundo daqui inteiro, para quem entra: portas, chefes e lugares de descanso já feitos. Os itens não: foram de quem jogava. Os
    /// valores também não: cada um tem o seu.</summary>
    public IReadOnlyList<ProgressMark> World(string self) =>
        [.. _known.Values.Where(k => k.Kind != CoopProgressKinds.Loot && k.Shape is not (CoopProgressShapes.Value or CoopProgressShapes.Group))
            .Select(k => (Info: k, Here: Here(k.Key))).Where(k => k.Here.State > 0 || k.Here.Choice.Length > 0)
            .Select(k => new ProgressMark(k.Info.Key, k.Here.Choice.Length > 0 ? 1 : Math.Min(k.Here.State, k.Info.Max), self, k.Info.Kind, k.Info.Name, true, k.Info.Act, k.Info.Detail)
            {
                Round = k.Here.Round,
                Choice = k.Here.Choice,
            })];

    /// <summary>Host: os grupos como estão na sala.</summary>
    public IReadOnlyList<ProgressMark> Groups() => Marks(e => e.Info.Shape == CoopProgressShapes.Group);

    /// <summary>O que mudou depois deste ponto. Fica de fora o que é de uma passagem que já acabou.</summary>
    public IReadOnlyList<ProgressMark> Since(long order) => Marks(e => e.Order > order && e.Round >= Here(e.Info.Key).Round);

    /// <summary>O que foi feito aqui.</summary>
    public IReadOnlyList<ProgressMark> Mine() => Marks(e => e.Result == ProgressResult.Sent && e.Info.Shape != CoopProgressShapes.Group);

    private IReadOnlyList<ProgressMark> Marks(Func<Entry, bool> wanted) => [.. _room.Values.Where(wanted).OrderBy(e => e.Order).Select(ToMark)];

    private static ProgressMark ToMark(Entry e) => new(e.Info.Key, e.State, e.Who, e.Info.Kind, e.Info.Name, e.Old, e.Info.Act, e.Info.Detail)
    {
        Round = e.Round,
        Choice = e.Choice,
        Members = e.Members.Count > 0 || e.Info.Shape == CoopProgressShapes.Group ? e.Members : null,
    };

    /// <summary>Tudo que este jogo divide, como a sala o conhece.</summary>
    public IEnumerable<CoopProgressInfo> Known => _known.Values;

    /// <summary>A linha desta chave; nulo = este jogo não a divide.</summary>
    public CoopProgressInfo? InfoOf(string? key) => key is not null ? _known.GetValueOrDefault(key) : null;

    /// <summary>O tipo de uma marca; nulo = este jogo não a divide.</summary>
    public string? KindOf(string? key) => InfoOf(key)?.Kind;

    /// <summary>O que guardar no disco. O que é de uma passagem que já acabou não vai.</summary>
    public IReadOnlyList<Kept> Keep() =>
        [.. _room.Values.Where(e => e.Round >= Here(e.Info.Key).Round).OrderBy(e => e.Order).Select(e => new Kept(
            e.Info.Key, e.Info.Kind, e.Info.Shape, e.Info.Name, e.State, e.Who, e.At, e.Result, e.Old, e.Order, e.Choice, e.Members.Count > 0 ? e.Members : null, e.Before))];

    /// <summary>O registro de outro dia. As passagens recomeçam do zero com a sala; a quarentena acabou com ela.</summary>
    public void Recall(IEnumerable<Kept> all, long order)
    {
        ArgumentNullException.ThrowIfNull(all);
        // O que se fez nesta sala antes de saber de que campanha ela era fica por cima.
        var mine = _room.Values.OrderBy(e => e.Order).ToList();
        _room.Clear();
        foreach (var k in all.Where(k => k.Key is { Length: > 0 and <= MaxKey }).Take(MaxLearned))
        {
            var info = _known.GetValueOrDefault(k.Key) ?? new CoopProgressInfo(k.Key, k.Kind ?? "", Clean(k.Name), 0, uint.MaxValue) { Shape = k.Shape ?? "" };
            var entry = _room[k.Key] = new Entry(info)
            {
                State = k.State, Who = Clean(k.Who), At = k.At, Old = k.Old, Order = k.Order, Choice = k.Choice ?? "", Members = k.Members ?? [], Before = k.Before,
                Result = k.Result == ProgressResult.Quarantined ? ProgressResult.Waiting : k.Result,
            };
            if (_known.ContainsKey(k.Key))
            {
                Compare(entry);
            }
            else
            {
                _recalled.Add(k.Key);
            }
        }

        Order = Math.Max(Order, order);
        foreach (var e in mine)
        {
            var to = Of(e);
            if (_room.GetValueOrDefault(e.Info.Key) is not { } old || Ahead(to.Round, to.State, Of(old)) || e.Info.Shape is CoopProgressShapes.Choice or CoopProgressShapes.Group)
            {
                e.Order = ++Order;
                _room[e.Info.Key] = e;
                _recalled.Remove(e.Info.Key);
            }
        }

        Changes++;
    }

    private Standing Here(string key) => _here.TryGetValue(key, out var here) ? here : Standing.None;

    private static Standing Of(Entry e) => new(e.Round, e.State, e.Choice, e.Members);

    private void Raise(CoopProgressInfo info, Standing to, string who, ProgressResult result, DateTimeOffset now, bool old = false)
    {
        if (!_room.TryGetValue(info.Key, out var entry))
        {
            _room[info.Key] = entry = new Entry(info);
        }

        _recalled.Remove(info.Key);
        entry.Info = info;
        (entry.Round, entry.State, entry.Choice, entry.Members) = (to.Round, to.State, to.Choice, to.Members);
        (entry.Who, entry.Result, entry.At, entry.Old, entry.Order) = (who, result, now, old, ++Order);
        (entry.CheckAt, entry.Strikes, entry.Warned, entry.Step) = (null, 0, false, 0);
        Changes++;
    }
}
