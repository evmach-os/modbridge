using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>Os tipos de progresso que um jogo divide (protocolo 1.15, §26.8).</summary>
public static class CoopProgressKinds
{
    /// <summary>O mundo: portas, atalhos, alavancas.</summary>
    public const string World = "world";

    /// <summary>A história: chefe derrotado, lugar de descanso aceso.</summary>
    public const string Milestone = "milestone";

    /// <summary>Um item que o jogo só entrega uma vez: um para cada jogador da sala. Não vem na lista do jogo, só no aviso.</summary>
    public const string Loot = "loot";
}

/// <summary>As seis formas do progresso (§26.8).</summary>
public static class CoopProgressShapes
{
    /// <summary>Feito ou não feito. Feito vence.</summary>
    public const string Mark = "mark";

    /// <summary>Uma etapa de uma história em linha reta. A maior vence, dentro da mesma passagem.</summary>
    public const string Stage = "stage";

    /// <summary>Algo que se entrega uma vez a cada um.</summary>
    public const string Grant = "grant";

    /// <summary>Um caminho entre outros. A primeira que chega a quem hospeda vale, e não troca.</summary>
    public const string Choice = "choice";

    /// <summary>Um número que sobe e desce. Soma-se o que cada um fez.</summary>
    public const string Value = "value";

    /// <summary>Quem está, quem saiu, quem morreu. Vale o de quem hospeda.</summary>
    public const string Group = "group";

    /// <summary>É uma das seis?</summary>
    public static bool Has(string? shape) => shape is Mark or Stage or Grant or Choice or Value or Group;
}

/// <summary>Os assuntos que a pessoa liga e desliga.</summary>
public static class CoopProgressTopics
{
#pragma warning disable CS1591 // os nomes dizem tudo
    public const string World = "world";
    public const string Boss = "boss";
    public const string Main = "main";
    public const string Side = "side";
    public const string Karma = "karma";
    public const string Reputation = "reputation";
    public const string Allies = "allies";
    public const string Items = "items";
#pragma warning restore CS1591
}

/// <summary>Quando algo vindo de fora passa a valer no jogo daqui.</summary>
public static class CoopProgressApplies
{
    /// <summary>Na hora.</summary>
    public const string Now = "now";

    /// <summary>No próximo carregamento.</summary>
    public const string Reload = "reload";

    /// <summary>Quando a pessoa chegar lá.</summary>
    public const string There = "there";

    /// <summary>Nunca: fica só no mundo de quem hospeda.</summary>
    public const string Never = "never";
}

/// <summary>Um caminho de uma escolha.</summary>
/// <param name="Id">O nome dele para o jogo.</param>
/// <param name="Name">O nome para mostrar.</param>
public sealed record CoopBranch(string Id, string Name);

/// <summary>Alguém de um grupo.</summary>
/// <param name="Id">O nome dele para o jogo, igual em todos os computadores.</param>
/// <param name="Name">O nome para mostrar.</param>
/// <param name="State"><c>in</c>, <c>out</c>, ou como ele está: <c>following</c>, <c>waiting</c>, <c>hidden</c>, <c>carried</c>, <c>down</c>, <c>dead</c>.</param>
/// <param name="Owner">De quem ele é agora; vazio = de ninguém em especial.</param>
public sealed record CoopMember(string Id, string Name = "", string State = "in", string Owner = "")
{
    /// <summary>Quantos cabem num grupo.</summary>
    public const int Max = 64;

    /// <summary>O mesmo grupo? A ordem e os nomes para mostrar não contam.</summary>
    public static bool Same(IReadOnlyList<CoopMember> a, IReadOnlyList<CoopMember> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a.Count == b.Count && a.Select(m => (m.Id, m.State, m.Owner)).ToHashSet().SetEquals(b.Select(m => (m.Id, m.State, m.Owner)));
    }

    /// <summary>Lê uma lista de mapas <c>id</c>, <c>name</c>, <c>state</c> e <c>owner</c>.</summary>
    public static IReadOnlyList<CoopMember> Read(Value? list) => [.. CoopProgressCatalog.Maps(list)
        .Select(f => new CoopMember(CoopProgressCatalog.Text(f, "id"), CoopProgressCatalog.Text(f, "name"), CoopProgressCatalog.Text(f, "state") is { Length: > 0 } s ? s : "in", CoopProgressCatalog.Text(f, "owner")))
        .Where(m => m.Id.Length > 0).DistinctBy(m => m.Id).Take(Max)];
}

/// <summary>Uma coisa do jogo que o co-op pode dividir.</summary>
/// <param name="Key">O nome dela, igual em todos os computadores com a mesma versão do jogo.</param>
/// <param name="Kind">Ver <see cref="CoopProgressKinds"/>.</param>
/// <param name="Name">O nome para mostrar.</param>
/// <param name="State">Como está neste save: 0 = como o jogo começa.</param>
/// <param name="Max">O último estado (1 = só "feito").</param>
public sealed record CoopProgressInfo(string Key, string Kind, string Name, uint State, uint Max)
{
    /// <summary>O que se fez, se o jogo disser: <c>door</c>, <c>cell</c>, <c>wall</c>, <c>lever</c>, <c>ladder</c>, <c>bridge</c>, <c>boss</c>,
    /// <c>woke</c>, <c>rest</c> ou <c>death</c>.</summary>
    public string Act { get; init; } = "";

    /// <summary>O nome de quem, ou do lugar.</summary>
    public string Detail { get; init; } = "";

    /// <summary>A forma que o jogo disse (<see cref="CoopProgressShapes"/>); vazio = um conector de antes delas.</summary>
    public string Shape { get; init; } = "";

    /// <summary>O jogo publica pelo formato das seis formas.</summary>
    public bool Shaped => Shape.Length > 0;

    /// <summary>O assunto (<see cref="CoopProgressTopics"/>); vazio = o de <see cref="Kind"/>.</summary>
    public string Topic { get; init; } = "";

    /// <summary>Quando vale no jogo daqui (<see cref="CoopProgressApplies"/>).</summary>
    public string Apply { get; init; } = CoopProgressApplies.Now;

    /// <summary>O que precisa estar feito antes: a chave, ou <c>chave=estado</c>, ou <c>chave=caminho</c> numa escolha.</summary>
    public IReadOnlyList<string> Needs { get; init; } = [];

    /// <summary>As chaves que esta escolha fecha.</summary>
    public IReadOnlyList<string> Closes { get; init; } = [];

    /// <summary>A chave da cena que a pessoa precisa ter visto para o nome disto aparecer; vazio = pode mostrar.</summary>
    public string Seen { get; init; } = "";

    /// <summary>Uma etapa a que o jogo sabe ir direto, sem passar pelas do meio.</summary>
    public bool Jump { get; init; }

    /// <summary>Só deveria começar com todos prontos: uma cena, a porta de um chefe. O jogo a segura e avisa, e a sala diz quando começar.</summary>
    public bool Together { get; init; }

    /// <summary>Com <see cref="Together"/>: o jogo daqui a segura agora, à espera dos outros.</summary>
    public bool IsReady { get; init; }

    /// <summary>A passagem da história em que <see cref="State"/> está: cresce quando a sala volta a um ponto anterior.</summary>
    public uint Round { get; init; }

    /// <summary>Numa escolha, os caminhos.</summary>
    public IReadOnlyList<CoopBranch> Paths { get; init; } = [];

    /// <summary>Numa escolha, o caminho tomado neste save; vazio = ainda nenhum.</summary>
    public string Choice { get; init; } = "";

    /// <summary>Num valor, quanto é neste save.</summary>
    public long Value { get; init; }

    /// <summary>Num valor, o mínimo do jogo.</summary>
    public long Low { get; init; } = long.MinValue;

    /// <summary>Num valor, o máximo do jogo.</summary>
    public long High { get; init; } = long.MaxValue;

    /// <summary>Num grupo, quem o jogo daqui tem.</summary>
    public IReadOnlyList<CoopMember> Members { get; init; } = [];
}

/// <summary>Um capítulo a que a sala pode voltar. Não é algo feito: nunca entra no progresso dividido.</summary>
/// <param name="Key">O que mandar em <see cref="CoopGameApi.ApplyProgressAsync"/>, com o estado 1, para o jogo daqui voltar.</param>
/// <param name="Name">O nome para mostrar.</param>
public sealed record CoopReturn(string Key, string Name);

/// <summary>A resposta de <see cref="CoopGameApi.WatchProgressAsync"/>.</summary>
/// <param name="Marks">Tudo que este jogo aceita dividir, como está agora.</param>
/// <param name="Saves">A pasta dos saves, se o jogo a informa (vazio = não).</param>
/// <param name="SavePattern">O padrão dos arquivos nela (<c>*.sl2</c>).</param>
/// <param name="Open">O jogo aceita também marcas fora da lista: as de uma área que ainda não carregou.</param>
public sealed record CoopProgressCatalog(IReadOnlyList<CoopProgressInfo> Marks, string Saves, string SavePattern, bool Open = false)
{
    private const string BackKind = "back";

    /// <summary>A que capítulos dá para voltar agora, na ordem do jogo. Vazio = o jogo não oferece, ou ainda está no primeiro.</summary>
    public IReadOnlyList<CoopReturn> Returns { get; init; } = [];

    /// <summary>Lê a resposta do jogo; o que vier incompleto fica de fora.</summary>
    public static CoopProgressCatalog Read(CommandReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var marks = new List<CoopProgressInfo>();
        var returns = new List<CoopReturn>();
        if (reply.Data.TryGetValue("marks", out var list) && list.KindCase == Value.KindOneofCase.ListValue)
        {
            foreach (var fields in list.ListValue.Values.Where(v => v.KindCase == Value.KindOneofCase.MapValue).Select(v => v.MapValue.Fields))
            {
                var (key, kind) = (Text(fields, "key"), Text(fields, "kind"));
                if (key.Length > 0 && kind == BackKind)
                {
                    if (Number(fields, "state", 0) == 1 && Text(fields, "detail") is { Length: > 0 } where)
                    {
                        returns.Add(new CoopReturn(key, where));
                    }
                }
                else if (key.Length > 0 && Text(fields, "shape") is { Length: > 0 } shape)
                {
                    if (CoopProgressShapes.Has(shape))
                    {
                        marks.Add(Shaped(fields, key, kind, shape));
                    }
                }
                else if (key.Length > 0 && kind is CoopProgressKinds.World or CoopProgressKinds.Milestone)
                {
                    marks.Add(new CoopProgressInfo(key, kind, fields.ContainsKey("name") ? Text(fields, "name") : key, Number(fields, "state", 0), Math.Max(1, Number(fields, "max", 1)))
                    {
                        Act = Text(fields, "act"),
                        Detail = Text(fields, "detail"),
                    });
                }
            }
        }

        return new CoopProgressCatalog(marks, Text(reply.Data, "saves"), Text(reply.Data, "save_files"), reply.Data.TryGetValue("open", out var open) && open.AsBool() == true) { Returns = returns };
    }

    private static CoopProgressInfo Shaped(IDictionary<string, Value> f, string key, string kind, string shape)
    {
        var topic = Text(f, "topic");
        // O tipo antigo continua dizendo o que se paga e o que se liga: sai do assunto quando o jogo só diz a forma.
        kind = shape == CoopProgressShapes.Grant ? CoopProgressKinds.Loot
            : kind is CoopProgressKinds.World or CoopProgressKinds.Milestone ? kind
            : topic is CoopProgressTopics.World or CoopProgressTopics.Items ? CoopProgressKinds.World
            : CoopProgressKinds.Milestone;
        return new CoopProgressInfo(key, kind, f.ContainsKey("name") ? Text(f, "name") : key, Number(f, "state", 0), Math.Max(1, Number(f, "max", 1)))
        {
            Act = Text(f, "act"),
            Detail = Text(f, "detail"),
            Shape = shape,
            Topic = topic,
            Apply = Text(f, "apply") is var apply && apply is CoopProgressApplies.Reload or CoopProgressApplies.There or CoopProgressApplies.Never ? apply : CoopProgressApplies.Now,
            Needs = Texts(f, "needs"),
            Closes = Texts(f, "closes"),
            Seen = Text(f, "seen"),
            Jump = f.TryGetValue("jump", out var jump) && jump.AsBool() == true,
            Together = f.TryGetValue("together", out var together) && together.AsBool() == true,
            IsReady = f.TryGetValue("ready", out var ready) && ready.AsBool() == true,
            Round = Number(f, "round", 0),
            Paths = [.. Maps(f.TryGetValue("paths", out var paths) ? paths : null)
                .Select(p => new CoopBranch(Text(p, "id"), Text(p, "name") is { Length: > 0 } name ? name : Text(p, "id"))).Where(p => p.Id.Length > 0)],
            Choice = Text(f, "choice"),
            Value = Whole(f, "value", 0),
            Low = Whole(f, "low", long.MinValue),
            High = Whole(f, "high", long.MaxValue),
            Members = CoopMember.Read(f.TryGetValue("members", out var members) ? members : null),
        };
    }

    internal static string Text(IDictionary<string, Value> from, string name) => from.TryGetValue(name, out var v) ? v.AsString() ?? "" : "";

    private static uint Number(IDictionary<string, Value> from, string name, uint missing) =>
        from.TryGetValue(name, out var v) && v.AsDouble() is >= 0 and <= uint.MaxValue and var n ? (uint)n : missing;

    // Um inteiro grande não cabe num double sem perder: lê o inteiro como veio.
    private static long Whole(IDictionary<string, Value> from, string name, long missing) =>
        !from.TryGetValue(name, out var v) ? missing : v.KindCase == Value.KindOneofCase.IntValue ? v.IntValue : v.AsDouble() is > -1e15 and < 1e15 and var n ? (long)n : missing;

    private static IReadOnlyList<string> Texts(IDictionary<string, Value> from, string name) =>
        from.TryGetValue(name, out var v) && v.KindCase == Value.KindOneofCase.ListValue ? [.. v.AsStringList().Where(t => t.Length > 0).Take(64)] : [];

    internal static IEnumerable<IDictionary<string, Value>> Maps(Value? list) =>
        list is { KindCase: Value.KindOneofCase.ListValue } ? list.ListValue.Values.Where(v => v.KindCase == Value.KindOneofCase.MapValue).Select(v => v.MapValue.Fields) : [];
}

/// <summary>A resposta de <see cref="CoopGameApi.ApplyProgressAsync"/>. Uma chave em nenhuma das listas ainda não foi feita: peça de novo.</summary>
/// <param name="Applied">Já valem no save (inclusive as que já valiam).</param>
/// <param name="Refused">O jogo não divide estas.</param>
public sealed record CoopProgressResult(IReadOnlyList<string> Applied, IReadOnlyList<string> Refused)
{
    /// <summary>Das que já valem, as que só acontecem quando a pessoa chegar lá.</summary>
    public IReadOnlyList<string> Later { get; init; } = [];

    /// <summary>Lê a resposta do jogo.</summary>
    public static CoopProgressResult Read(CommandReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        IReadOnlyList<string> List(string name) => reply.Data.TryGetValue(name, out var v) ? [.. v.AsStringList()] : [];
        return new CoopProgressResult(List("applied"), List("refused")) { Later = List("later") };
    }
}
