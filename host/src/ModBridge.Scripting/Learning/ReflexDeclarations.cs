using System.Globalization;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>
/// Percepção de um reflexo: lê o jogo a cada tique (<see cref="Create"/>) e declara as características que o aprendizado
/// usa — categóricas (<c>ameaca_tipo=creeper</c>), sim/não (<c>na_agua=sim</c>), números em faixas
/// (<c>ameaca_distancia=2-4</c>) e combinações (<c>ameaca_tipo×ameaca_distancia=creeper×2-4</c>). Valor nulo =
/// característica ausente (não pesa). Também diz quem é quem (para os impactos e o crédito causal), quando o perigo é
/// crítico (sem exploração) e a chave da situação (quando muda, o nível 2 pode ser chamado). Os métodos devolvem a
/// própria percepção para encadear.
/// </summary>
/// <typeparam name="TSense">O que foi percebido num tique.</typeparam>
public sealed class Perception<TSense>
    where TSense : class
{
    private Perception(Func<ScriptContext, CancellationToken, Task<TSense?>>? sense)
    {
        SenseFunc = sense;
    }

    internal Func<ScriptContext, CancellationToken, Task<TSense?>>? SenseFunc { get; }

    internal List<FeatureSpec<TSense>> FeatureList { get; } = [];

    internal List<(string A, string B)> CrossList { get; } = [];

    internal List<Func<TSense, string?>> Describers { get; } = [];

    internal Func<TSense, IEnumerable<string?>>? EntitiesFunc { get; private set; }

    internal Func<TSense, bool>? CriticalFunc { get; private set; }

    internal string[]? KeyFeatures { get; private set; }

    internal Func<TSense, string?>? SubjectFunc { get; private set; }

    internal Func<TSense, string?>? OwnerFunc { get; private set; }

    internal Func<TSense, IEnumerable<string>>? AlliesFunc { get; private set; }

    internal Func<string, string?>? CategorizeFunc { get; private set; }

    /// <summary>Percepção nova: <paramref name="sense"/> lê o jogo a cada tique (nulo = nada a perceber agora).</summary>
    public static Perception<TSense> Create(Func<ScriptContext, CancellationToken, Task<TSense?>> sense)
    {
        ArgumentNullException.ThrowIfNull(sense);
        return new Perception<TSense>(sense);
    }

    /// <summary>Percepção sem leitura (os atalhos do <see cref="ReflexBuilder{TSense}"/>).</summary>
    internal static Perception<TSense> Partial() => new(null);

    /// <summary>Característica categórica (texto; nulo ou vazio = ausente).</summary>
    public Perception<TSense> Category(string name, Func<TSense, string?> value, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        return AddFeature(new FeatureSpec<TSense>(LearningNames.Feature(name), label, LearningFeatureKinds.Category, s =>
        {
            var text = value(s)?.Trim();
            return string.IsNullOrEmpty(text) ? null : LearningNames.Value(text);
        }, null));
    }

    /// <summary>Característica sim/não (<c>sim</c>/<c>nao</c>; nulo = ausente).</summary>
    public Perception<TSense> Flag(string name, Func<TSense, bool?> value, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        return AddFeature(new FeatureSpec<TSense>(LearningNames.Feature(name), label, LearningFeatureKinds.Flag, s => value(s) switch
        {
            true => LearningNames.Yes,
            false => LearningNames.No,
            null => null,
        }, null));
    }

    /// <summary>
    /// Número em faixas: com <c>edges = [0, 2, 4, 8, 16]</c>, 3 vira <c>2-4</c>, 20 vira <c>16+</c> e −1 vira <c>&lt;0</c>.
    /// Nulo ou não finito = ausente.
    /// </summary>
    public Perception<TSense> Buckets(string name, Func<TSense, double?> value, double[] edges, string? label = null, string? unit = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(edges);
        if (edges.Length == 0 || edges.Any(e => !double.IsFinite(e)))
        {
            throw new ArgumentException("As faixas precisam de pelo menos um limite (números finitos).", nameof(edges));
        }

        var sorted = edges.Distinct().OrderBy(e => e).ToArray();
        return AddFeature(new FeatureSpec<TSense>(LearningNames.Feature(name), label, LearningFeatureKinds.Buckets, s =>
        {
            var v = value(s);
            return v is { } number && double.IsFinite(number) ? LearningNames.Bucket(number, sorted) : null;
        }, unit));
    }

    /// <summary>Combinação de duas características (<c>a×b=va×vb</c>; só quando as duas estão presentes).</summary>
    public Perception<TSense> Cross(string a, string b)
    {
        var first = LearningNames.Feature(a);
        var second = LearningNames.Feature(b);
        if (!CrossList.Contains((first, second)))
        {
            CrossList.Add((first, second));
        }

        return this;
    }

    /// <summary>IDs das entidades envolvidas (ameaça, alvo...), guardados na decisão para o crédito causal.</summary>
    public Perception<TSense> Entities(Func<TSense, IEnumerable<string?>> involved)
    {
        EntitiesFunc = involved ?? throw new ArgumentNullException(nameof(involved));
        return this;
    }

    /// <summary>Trecho livre acrescentado à frase canônica da situação (nível 2).</summary>
    public Perception<TSense> Describe(Func<TSense, string?> extra)
    {
        ArgumentNullException.ThrowIfNull(extra);
        Describers.Add(extra);
        return this;
    }

    /// <summary>Perigo crítico agora? Então não explora (nem o nível 2). Padrão: nunca.</summary>
    public Perception<TSense> Critical(Func<TSense, bool> isCritical)
    {
        CriticalFunc = isCritical ?? throw new ArgumentNullException(nameof(isCritical));
        return this;
    }

    /// <summary>Características que formam a chave da situação (padrão: todas, sem as combinações).</summary>
    public Perception<TSense> Key(params string[] features)
    {
        ArgumentNullException.ThrowIfNull(features);
        KeyFeatures = features.Select(LearningNames.Feature).Distinct(StringComparer.Ordinal).ToArray();
        return this;
    }

    /// <summary>Quem age (<see cref="Who.Self"/>): o ID da entidade.</summary>
    public Perception<TSense> Subject(Func<TSense, string?> selfId)
    {
        SubjectFunc = selfId ?? throw new ArgumentNullException(nameof(selfId));
        return this;
    }

    /// <summary>O dono (<see cref="Who.Owner"/>).</summary>
    public Perception<TSense> Owner(Func<TSense, string?> ownerId)
    {
        OwnerFunc = ownerId ?? throw new ArgumentNullException(nameof(ownerId));
        return this;
    }

    /// <summary>Os aliados (<see cref="Who.Ally"/>).</summary>
    public Perception<TSense> Allies(Func<TSense, IEnumerable<string>> allyIds)
    {
        AlliesFunc = allyIds ?? throw new ArgumentNullException(nameof(allyIds));
        return this;
    }

    /// <summary>Categoria de um tipo de entidade (ex.: <c>minecraft:zombie</c> → <c>hostil</c>), para <c>TargetCategory</c>.</summary>
    public Perception<TSense> Categorize(Func<string, string?> category)
    {
        CategorizeFunc = category ?? throw new ArgumentNullException(nameof(category));
        return this;
    }

    /// <summary>Junta <paramref name="other"/> por cima desta (mesmo nome = o de <paramref name="other"/>), sem mudar nenhuma das duas.</summary>
    internal Perception<TSense> MergedWith(Perception<TSense>? other)
    {
        var result = new Perception<TSense>(SenseFunc ?? other?.SenseFunc);
        result.Absorb(this);
        if (other is not null)
        {
            result.Absorb(other);
        }

        return result;
    }

    private void Absorb(Perception<TSense> source)
    {
        foreach (var feature in source.FeatureList)
        {
            AddFeature(feature);
        }

        foreach (var cross in source.CrossList)
        {
            Cross(cross.A, cross.B);
        }

        Describers.AddRange(source.Describers);
        EntitiesFunc = source.EntitiesFunc ?? EntitiesFunc;
        CriticalFunc = source.CriticalFunc ?? CriticalFunc;
        KeyFeatures = source.KeyFeatures ?? KeyFeatures;
        SubjectFunc = source.SubjectFunc ?? SubjectFunc;
        OwnerFunc = source.OwnerFunc ?? OwnerFunc;
        AlliesFunc = source.AlliesFunc ?? AlliesFunc;
        CategorizeFunc = source.CategorizeFunc ?? CategorizeFunc;
    }

    private Perception<TSense> AddFeature(FeatureSpec<TSense> feature)
    {
        FeatureList.RemoveAll(f => string.Equals(f.Name, feature.Name, StringComparison.Ordinal));
        FeatureList.Add(feature);
        return this;
    }
}

/// <summary>Um conjunto de ações pronto para reaproveitar (ex.: o pacote do Minecraft).</summary>
/// <typeparam name="TSense">O que foi percebido num tique.</typeparam>
public sealed class ActionSet<TSense>
    where TSense : class
{
    private ActionSet()
    {
    }

    internal List<ActionSpec<TSense>> Items { get; } = [];

    /// <summary>Conjunto vazio.</summary>
    public static ActionSet<TSense> Create() => new();

    /// <summary>Acrescenta (ou troca) uma ação.</summary>
    public ActionSet<TSense> Add(string name, string description, Action<ReflexActionBuilder<TSense>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var spec = new ActionSpec<TSense>(LearningNames.Action(name), description ?? string.Empty);
        configure(new ReflexActionBuilder<TSense>(spec));
        Items.RemoveAll(a => string.Equals(a.Name, spec.Name, StringComparison.Ordinal));
        Items.Add(spec);
        return this;
    }
}

/// <summary>Configura uma ação: condição (máscara), intervalo, quanto tempo ocupa o corpo, alvo e o executor.</summary>
/// <typeparam name="TSense">O que foi percebido num tique.</typeparam>
public sealed class ReflexActionBuilder<TSense>
    where TSense : class
{
    private readonly ActionSpec<TSense> _spec;

    internal ReflexActionBuilder(ActionSpec<TSense> spec)
    {
        _spec = spec;
    }

    /// <summary>Só pode agora se a condição for verdadeira (ex.: arco só com flechas).</summary>
    public ReflexActionBuilder<TSense> When(Func<TSense, bool> canRun)
    {
        _spec.When = canRun ?? throw new ArgumentNullException(nameof(canRun));
        return this;
    }

    /// <summary>Intervalo mínimo entre duas execuções.</summary>
    public ReflexActionBuilder<TSense> Cooldown(TimeSpan t)
    {
        _spec.Cooldown = t < TimeSpan.Zero ? TimeSpan.Zero : t;
        return this;
    }

    /// <summary>Quanto tempo a ação ocupa o corpo antes de outra decisão (padrão 600 ms).</summary>
    public ReflexActionBuilder<TSense> Duration(TimeSpan t)
    {
        _spec.Duration = t < TimeSpan.Zero ? TimeSpan.Zero : t;
        return this;
    }

    /// <summary>Pode ser trocada no meio pela tática do nível 2 (padrão sim; emergência sempre troca).</summary>
    public ReflexActionBuilder<TSense> Interruptible(bool yes = true)
    {
        _spec.Interruptible = yes;
        return this;
    }

    /// <summary>A entidade alvo da ação (crédito causal: impactos dessa entidade vão para esta decisão).</summary>
    public ReflexActionBuilder<TSense> Target(Func<TSense, string?> entityId)
    {
        _spec.Target = entityId ?? throw new ArgumentNullException(nameof(entityId));
        return this;
    }

    /// <summary>O que fazer no jogo. Dispare o comando e volte (o tique não espera a ação terminar).</summary>
    public ReflexActionBuilder<TSense> Run(Func<ScriptContext, TSense, CancellationToken, Task> execute)
    {
        _spec.Run = execute ?? throw new ArgumentNullException(nameof(execute));
        return this;
    }
}

/// <summary>Uma trava de código (<c>Forbid</c>: nunca; <c>Force</c>: emergência) e a condição dela.</summary>
/// <typeparam name="TSense">O que foi percebido num tique.</typeparam>
public sealed class ReflexRuleBuilder<TSense>
    where TSense : class
{
    private readonly RuleSpec<TSense> _rule;

    internal ReflexRuleBuilder(RuleSpec<TSense> rule)
    {
        _rule = rule;
    }

    /// <summary>Quando vale (sem condição = sempre).</summary>
    public ReflexRuleBuilder<TSense> When(Func<TSense, bool> condition)
    {
        _rule.When = condition ?? throw new ArgumentNullException(nameof(condition));
        return this;
    }

    /// <summary>Explicação curta (aparece no Studio).</summary>
    public ReflexRuleBuilder<TSense> Because(string description)
    {
        _rule.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        return this;
    }
}

/// <summary>Uma tabela de impactos pronta para reaproveitar (ex.: o pacote do Minecraft).</summary>
public sealed class ImpactSet
{
    private ImpactSet()
    {
    }

    internal List<ImpactSpec> Items { get; } = [];

    /// <summary>Tabela vazia.</summary>
    public static ImpactSet Create() => new();

    /// <summary>Acrescenta (ou troca) um impacto.</summary>
    public ImpactSet Add(string id, string label, Action<ImpactBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var spec = new ImpactSpec(LearningNames.Impact(id), string.IsNullOrWhiteSpace(label) ? id : label.Trim());
        configure(new ImpactBuilder(spec));
        Items.RemoveAll(i => string.Equals(i.Id, spec.Id, StringComparison.Ordinal));
        Items.Add(spec);
        return this;
    }
}

/// <summary>
/// Um impacto (o que é bom ou ruim): por evento (<see cref="On"/> + filtros + valor) ou contínuo
/// (<see cref="While{TSense}"/> + <see cref="PerSecond"/>). Recompensa positiva = bom.
/// </summary>
public sealed class ImpactBuilder
{
    private readonly ImpactSpec _spec;

    internal ImpactBuilder(ImpactSpec spec)
    {
        _spec = spec;
    }

    /// <summary>Por evento (<c>GameEvent.Type</c>; aceita curinga <c>entity.*</c>).</summary>
    public ImpactBuilder On(string eventType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        _spec.EventType = eventType.Trim();
        return this;
    }

    /// <summary>Quem sofreu (<c>GameEvent.Source</c>).</summary>
    public ImpactBuilder Victim(Who who)
    {
        _spec.Victim = who;
        return this;
    }

    /// <summary>Quem causou (<c>GameEvent.Target</c>).</summary>
    public ImpactBuilder Attacker(Who who)
    {
        _spec.Attacker = who;
        return this;
    }

    /// <summary>Categoria da OUTRA entidade do evento (pela <c>Categorize</c> da percepção), ex.: <c>hostil</c>.</summary>
    public ImpactBuilder TargetCategory(string category)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        _spec.TargetCategory = category.Trim();
        return this;
    }

    /// <summary>Tipo da OUTRA entidade do evento (ex.: <c>minecraft:enderman</c>).</summary>
    public ImpactBuilder TargetType(string type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        _spec.TargetType = type.Trim();
        return this;
    }

    /// <summary>Filtro livre do evento.</summary>
    public ImpactBuilder Where(Func<GameEvent, bool> filter)
    {
        _spec.Where = filter ?? throw new ArgumentNullException(nameof(filter));
        return this;
    }

    /// <summary>Valor fixo por ocorrência.</summary>
    public ImpactBuilder Value(double v)
    {
        _spec.Value = Finite(v);
        _spec.PerAmount = null;
        return this;
    }

    /// <summary>
    /// Valor por unidade de <c>data[dataKey]</c> (ex.: por ponto de dano; no Minecraft 1 coração = 2 pontos, então
    /// "−1 por coração" = <c>PerAmount(−0,5)</c>).
    /// </summary>
    public ImpactBuilder PerAmount(double v, string dataKey = "amount")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataKey);
        _spec.PerAmount = Finite(v);
        _spec.AmountKey = dataKey.Trim();
        return this;
    }

    /// <summary>Teto do valor de uma ocorrência (em módulo).</summary>
    public ImpactBuilder Max(double v)
    {
        _spec.Max = Math.Abs(Finite(v));
        return this;
    }

    /// <summary>Até quanto tempo depois de uma decisão este impacto conta para ela (padrão 10 s).</summary>
    public ImpactBuilder Window(TimeSpan t)
    {
        _spec.Window = t > TimeSpan.Zero ? t : TimeSpan.FromMilliseconds(1);
        return this;
    }

    /// <summary>Meia-vida do crédito: decisões mais antigas recebem menos (padrão 3 s).</summary>
    public ImpactBuilder HalfLife(TimeSpan t)
    {
        _spec.HalfLife = t > TimeSpan.Zero ? t : TimeSpan.FromMilliseconds(1);
        return this;
    }

    /// <summary>Crédito causal: decisões cujo alvo é a entidade do impacto recebem mais (padrão sim).</summary>
    public ImpactBuilder Causal(bool yes = true)
    {
        _spec.Causal = yes;
        return this;
    }

    /// <summary>Impacto contínuo: enquanto a condição valer (avaliada a cada tique), soma <see cref="PerSecond"/>.</summary>
    public ImpactBuilder While<TSense>(Func<TSense, bool> condition)
        where TSense : class
    {
        ArgumentNullException.ThrowIfNull(condition);
        _spec.While = s => s is TSense sense && condition(sense);
        return this;
    }

    /// <summary>Valor por segundo de um impacto contínuo.</summary>
    public ImpactBuilder PerSecond(double v)
    {
        _spec.PerSecond = Finite(v);
        return this;
    }

    private static double Finite(double v) =>
        double.IsFinite(v) ? v : throw new ArgumentOutOfRangeException(nameof(v), v, "O valor precisa ser um número finito.");
}

/// <summary>Nível 2 (o motor escolhe a tática quando a situação muda de verdade).</summary>
public sealed class ChooseBuilder
{
    internal ChooseBuilder()
    {
    }

    internal string? Model { get; private set; }

    internal string? SessionOfBrain { get; private set; }

    internal string[]? OnChangeFeatures { get; private set; }

    internal TimeSpan DeadlineValue { get; private set; } = TimeSpan.FromMilliseconds(150);

    internal double MaxPerSecondValue { get; private set; } = 2;

    internal TimeSpan TacticValue { get; private set; } = TimeSpan.FromSeconds(2);

    internal string? RoleText { get; private set; }

    /// <summary>Usa o motor-llm: <paramref name="model"/> (nulo = o do perfil de IA do projeto) e a sessão do cérebro indicado.</summary>
    public ChooseBuilder Motor(string? model = null, string? sessionOfBrain = null)
    {
        Model = string.IsNullOrWhiteSpace(model) ? null : model.Trim();
        SessionOfBrain = string.IsNullOrWhiteSpace(sessionOfBrain) ? null : sessionOfBrain.Trim();
        return this;
    }

    /// <summary>Características que, quando mudam, chamam o nível 2 (padrão: a chave da percepção).</summary>
    public ChooseBuilder OnChange(params string[] features)
    {
        ArgumentNullException.ThrowIfNull(features);
        OnChangeFeatures = features.Select(LearningNames.Feature).Distinct(StringComparer.Ordinal).ToArray();
        return this;
    }

    /// <summary>Prazo da resposta (padrão 150 ms); atrasou = ignorada.</summary>
    public ChooseBuilder Deadline(TimeSpan t)
    {
        DeadlineValue = t > TimeSpan.Zero ? t : TimeSpan.FromMilliseconds(1);
        return this;
    }

    /// <summary>Chamadas por segundo, no máximo (padrão 2).</summary>
    public ChooseBuilder MaxPerSecond(double n)
    {
        MaxPerSecondValue = double.IsFinite(n) && n > 0 ? n : 2;
        return this;
    }

    /// <summary>Quanto tempo a escolha do motor vale como tática (padrão 2 s).</summary>
    public ChooseBuilder Tactic(TimeSpan t)
    {
        TacticValue = t > TimeSpan.Zero ? t : TimeSpan.FromSeconds(2);
        return this;
    }

    /// <summary>Papel curto para o motor ("Você é o parceiro do jogador...").</summary>
    public ChooseBuilder Role(string text)
    {
        RoleText = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        return this;
    }
}

/// <summary>
/// Declaração de um reflexo (no <c>Configure</c>): percepção, ações, impactos, bom senso, travas, nível 2 e modo treino.
/// Os atalhos de percepção (<see cref="Category"/>, <see cref="Flag"/>...) somam à percepção dada em
/// <see cref="Perception"/> sem mudá-la. "nada" existe sempre.
/// </summary>
/// <typeparam name="TSense">O que foi percebido num tique.</typeparam>
public sealed class ReflexBuilder<TSense>
    where TSense : class
{
    private readonly global::ModBridge.Scripting.Perception<TSense> _extra = global::ModBridge.Scripting.Perception<TSense>.Partial();
    private readonly List<ActionSpec<TSense>> _actions = [];
    private readonly List<ImpactSpec> _impacts = [];
    private readonly List<PriorDefinition> _priors = [];
    private readonly Dictionary<string, double> _biases = new(StringComparer.Ordinal);
    private readonly List<RuleSpec<TSense>> _forbids = [];
    private readonly List<RuleSpec<TSense>> _forces = [];
    private global::ModBridge.Scripting.Perception<TSense>? _perception;
    private ChooseBuilder? _choose;
    private bool _enabled = true;
    private bool? _training;
    private string? _character;

    internal ReflexBuilder()
    {
    }

    /// <summary>Liga/desliga o reflexo (desligado = não roda; o aprendizado fica).</summary>
    public ReflexBuilder<TSense> Enabled(bool on)
    {
        _enabled = on;
        return this;
    }

    /// <summary>A percepção (pacote pronto ou sua).</summary>
    public ReflexBuilder<TSense> Perception(global::ModBridge.Scripting.Perception<TSense> p)
    {
        _perception = p ?? throw new ArgumentNullException(nameof(p));
        return this;
    }

    /// <summary>Atalho de <c>Perception.Category</c>.</summary>
    public ReflexBuilder<TSense> Category(string name, Func<TSense, string?> value, string? label = null) => With(p => p.Category(name, value, label));

    /// <summary>Atalho de <c>Perception.Flag</c>.</summary>
    public ReflexBuilder<TSense> Flag(string name, Func<TSense, bool?> value, string? label = null) => With(p => p.Flag(name, value, label));

    /// <summary>Atalho de <c>Perception.Buckets</c>.</summary>
    public ReflexBuilder<TSense> Buckets(string name, Func<TSense, double?> value, double[] edges, string? label = null, string? unit = null) =>
        With(p => p.Buckets(name, value, edges, label, unit));

    /// <summary>Atalho de <c>Perception.Cross</c>.</summary>
    public ReflexBuilder<TSense> Cross(string a, string b) => With(p => p.Cross(a, b));

    /// <summary>Atalho de <c>Perception.Entities</c>.</summary>
    public ReflexBuilder<TSense> Entities(Func<TSense, IEnumerable<string?>> involved) => With(p => p.Entities(involved));

    /// <summary>Atalho de <c>Perception.Describe</c>.</summary>
    public ReflexBuilder<TSense> Describe(Func<TSense, string?> extra) => With(p => p.Describe(extra));

    /// <summary>Atalho de <c>Perception.Critical</c>.</summary>
    public ReflexBuilder<TSense> Critical(Func<TSense, bool> isCritical) => With(p => p.Critical(isCritical));

    /// <summary>Atalho de <c>Perception.Key</c>.</summary>
    public ReflexBuilder<TSense> Key(params string[] features) => With(p => p.Key(features));

    /// <summary>Atalho de <c>Perception.Subject</c>.</summary>
    public ReflexBuilder<TSense> Subject(Func<TSense, string?> selfId) => With(p => p.Subject(selfId));

    /// <summary>Atalho de <c>Perception.Owner</c>.</summary>
    public ReflexBuilder<TSense> Owner(Func<TSense, string?> ownerId) => With(p => p.Owner(ownerId));

    /// <summary>Atalho de <c>Perception.Allies</c>.</summary>
    public ReflexBuilder<TSense> Allies(Func<TSense, IEnumerable<string>> allyIds) => With(p => p.Allies(allyIds));

    /// <summary>Atalho de <c>Perception.Categorize</c>.</summary>
    public ReflexBuilder<TSense> Categorize(Func<string, string?> category) => With(p => p.Categorize(category));

    /// <summary>Acrescenta um conjunto de ações (as de mesmo nome são trocadas).</summary>
    public ReflexBuilder<TSense> Actions(ActionSet<TSense> set)
    {
        ArgumentNullException.ThrowIfNull(set);
        foreach (var action in set.Items)
        {
            PutAction(action);
        }

        return this;
    }

    /// <summary>Acrescenta (ou troca) uma ação e devolve o configurador dela.</summary>
    public ReflexActionBuilder<TSense> Action(string name, string description)
    {
        var spec = new ActionSpec<TSense>(LearningNames.Action(name), description ?? string.Empty);
        PutAction(spec);
        return new ReflexActionBuilder<TSense>(spec);
    }

    /// <summary>Acrescenta uma tabela de impactos (os de mesmo id são trocados).</summary>
    public ReflexBuilder<TSense> Impacts(ImpactSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        foreach (var impact in set.Items)
        {
            PutImpact(impact);
        }

        return this;
    }

    /// <summary>Acrescenta (ou troca) um impacto e devolve o configurador dele.</summary>
    public ImpactBuilder Impact(string id, string? label = null)
    {
        var clean = LearningNames.Impact(id);
        var spec = new ImpactSpec(clean, string.IsNullOrWhiteSpace(label) ? clean : label.Trim());
        PutImpact(spec);
        return new ImpactBuilder(spec);
    }

    /// <summary>Bom senso: peso inicial de <paramref name="action"/> quando <c>caracteristica=valor</c> (ex.: <c>"ameaca_tipo=creeper"</c>).</summary>
    public ReflexBuilder<TSense> Prior(string featureEqualsValue, string action, double weight)
    {
        var (feature, value) = LearningNames.SplitFeature(featureEqualsValue);
        if (!double.IsFinite(weight))
        {
            throw new ArgumentOutOfRangeException(nameof(weight), weight, "Use Forbid para proibir; o peso precisa ser finito.");
        }

        var clean = LearningNames.Action(action);
        _priors.RemoveAll(p => p.Feature == feature && p.Value == value && p.Action == clean);
        _priors.Add(new PriorDefinition(feature, value, clean, weight));
        return this;
    }

    /// <summary>Viés inicial da ação (vale em qualquer situação).</summary>
    public ReflexBuilder<TSense> Bias(string action, double weight)
    {
        if (!double.IsFinite(weight))
        {
            throw new ArgumentOutOfRangeException(nameof(weight), weight, "O viés precisa ser finito.");
        }

        _biases[LearningNames.Action(action)] = weight;
        return this;
    }

    /// <summary>Nunca fazer a ação (quando a condição valer): sai da lista antes de qualquer nível decidir.</summary>
    public ReflexRuleBuilder<TSense> Forbid(string action)
    {
        var rule = new RuleSpec<TSense>(LearningNames.Action(action));
        _forbids.Add(rule);
        return new ReflexRuleBuilder<TSense>(rule);
    }

    /// <summary>Emergência: executa na hora (quando a condição valer), por cima dos níveis 2 e 3.</summary>
    public ReflexRuleBuilder<TSense> Force(string action)
    {
        var rule = new RuleSpec<TSense>(LearningNames.Action(action));
        _forces.Add(rule);
        return new ReflexRuleBuilder<TSense>(rule);
    }

    /// <summary>Liga o nível 2 (o motor escolhe a tática quando a situação muda).</summary>
    public ReflexBuilder<TSense> Choose(Action<ChooseBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new ChooseBuilder();
        configure(builder);
        _choose = builder;
        return this;
    }

    /// <summary>Modo treino (padrão do código; o Studio sobrescreve no manifesto).</summary>
    public ReflexBuilder<TSense> Training(bool on)
    {
        _training = on;
        return this;
    }

    /// <summary>
    /// Personagem cuja memória global recebe as frases do que foi aprendido (tipo <c>aprendizado</c>; padrão: o nome do
    /// reflexo). Use o mesmo nome que o cérebro principal usa em <c>ctx.Memory(nome)</c>.
    /// </summary>
    public ReflexBuilder<TSense> Character(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _character = name.Trim();
        return this;
    }

    // ------------------------------------------------------------------ interno

    /// <summary>A declaração apagada de tipos (delegados sobre <see cref="object"/>).</summary>
    /// <exception cref="InvalidOperationException">Sem percepção.</exception>
    internal ReflexDefinition Build()
    {
        var perception = (_perception ?? _extra).MergedWith(_perception is null ? null : _extra);
        var sense = perception.SenseFunc
                    ?? throw new InvalidOperationException(
                        "O reflexo precisa de uma percepção que leia o jogo: r.Perception(Perception<T>.Create((ctx, ct) => ...)).");

        static T Cast<T>(object o) => (T)o;
        var features = perception.FeatureList
            .Select(f => new FeatureDefinition(f.Name, f.Label ?? f.Name, f.Kind, s => f.Value(Cast<TSense>(s)), f.Unit))
            .ToList();
        var actions = _actions
            .Select(a => new ActionDefinition
            {
                Name = a.Name,
                Description = a.Description,
                When = a.When is { } when ? s => when(Cast<TSense>(s)) : null,
                Cooldown = a.Cooldown,
                Duration = a.Duration,
                Interruptible = a.Interruptible,
                Target = a.Target is { } target ? s => target(Cast<TSense>(s)) : null,
                Run = a.Run is { } run ? (ctx, s, ct) => run(ctx, Cast<TSense>(s), ct) : null,
            })
            .ToList();
        if (!actions.Any(a => a.Name == ReflexDefinition.Idle))
        {
            actions.Add(new ActionDefinition
            {
                Name = ReflexDefinition.Idle,
                Description = "não faz nada (deixa o principal seguir)",
                Duration = TimeSpan.Zero,
            });
        }

        RuleDefinition Rule(RuleSpec<TSense> r, string kind) => new(
            kind,
            r.Action,
            r.When is { } when ? s => when(Cast<TSense>(s)) : null,
            r.Description ?? (kind == RuleKinds.Forbid
                ? $"nunca \"{r.Action}\"" + (r.When is null ? string.Empty : " quando a condição do código valer")
                : $"emergência: \"{r.Action}\"" + (r.When is null ? " sempre" : " quando a condição do código valer")));

        return new ReflexDefinition
        {
            Sense = async (ctx, ct) => await sense(ctx, ct).ConfigureAwait(false),
            Features = features,
            Crosses = [.. perception.CrossList],
            Entities = perception.EntitiesFunc is { } entities ? s => entities(Cast<TSense>(s)) : null,
            Describers = perception.Describers.Select(d => (Func<object, string?>)(s => d(Cast<TSense>(s)))).ToList(),
            Critical = perception.CriticalFunc is { } critical ? s => critical(Cast<TSense>(s)) : null,
            Key = perception.KeyFeatures,
            Subject = perception.SubjectFunc is { } subject ? s => subject(Cast<TSense>(s)) : null,
            Owner = perception.OwnerFunc is { } owner ? s => owner(Cast<TSense>(s)) : null,
            Allies = perception.AlliesFunc is { } allies ? s => allies(Cast<TSense>(s)) : null,
            Categorize = perception.CategorizeFunc,
            Actions = actions,
            Impacts = _impacts.Select(i => i.ToDefinition()).ToList(),
            Priors = [.. _priors],
            Biases = new Dictionary<string, double>(_biases, StringComparer.Ordinal),
            Forbids = _forbids.Select(r => Rule(r, RuleKinds.Forbid)).ToList(),
            Forces = _forces.Select(r => Rule(r, RuleKinds.Force)).ToList(),
            Choose = _choose is { } c
                ? new ChooseDefinition(c.Model, c.SessionOfBrain, c.OnChangeFeatures, c.DeadlineValue, c.MaxPerSecondValue, c.TacticValue, c.RoleText)
                : null,
            Enabled = _enabled,
            Training = _training,
            Character = _character,
        };
    }

    private ReflexBuilder<TSense> With(Action<global::ModBridge.Scripting.Perception<TSense>> change)
    {
        change(_extra);
        return this;
    }

    private void PutAction(ActionSpec<TSense> spec)
    {
        _actions.RemoveAll(a => string.Equals(a.Name, spec.Name, StringComparison.Ordinal));
        _actions.Add(spec);
    }

    private void PutImpact(ImpactSpec spec)
    {
        _impacts.RemoveAll(i => string.Equals(i.Id, spec.Id, StringComparison.Ordinal));
        _impacts.Add(spec);
    }
}

// ---------------------------------------------------------------------- declaração (interno)

/// <summary>Tipos de característica.</summary>
internal static class LearningFeatureKinds
{
    public const string Category = "categoria";
    public const string Flag = "sim/não";
    public const string Buckets = "faixas";
    public const string Cross = "combinação";
}

/// <summary>Tipos de regra de código.</summary>
internal static class RuleKinds
{
    public const string Forbid = "proibir";
    public const string Force = "emergencia";
}

/// <summary>Nomes e valores das características, ações e impactos (validação e formato).</summary>
internal static class LearningNames
{
    /// <summary>Valor "sim" de uma característica sim/não.</summary>
    public const string Yes = "sim";

    /// <summary>Valor "não" de uma característica sim/não.</summary>
    public const string No = "nao";

    /// <summary>Separador das combinações (<c>a×b</c>).</summary>
    public const char CrossSeparator = '×';

    public static string Feature(string name) => Clean(name, "característica");

    public static string Action(string name) => Clean(name, "ação");

    public static string Impact(string id) => Clean(id, "impacto");

    /// <summary>Valor de característica sem os separadores reservados.</summary>
    public static string Value(string value) =>
        value.Replace('=', '_').Replace('|', '_').Replace(CrossSeparator, 'x');

    /// <summary><c>"caracteristica=valor"</c> → (característica, valor).</summary>
    public static (string Feature, string Value) SplitFeature(string featureEqualsValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(featureEqualsValue);
        var index = featureEqualsValue.IndexOf('=', StringComparison.Ordinal);
        if (index <= 0 || index == featureEqualsValue.Length - 1)
        {
            throw new ArgumentException(
                $"Use \"caracteristica=valor\" (ex.: \"ameaca_tipo=creeper\"); veio \"{featureEqualsValue}\".", nameof(featureEqualsValue));
        }

        return (featureEqualsValue[..index].Trim(), featureEqualsValue[(index + 1)..].Trim());
    }

    /// <summary>Chave do modelo: <c>caracteristica=valor</c>.</summary>
    public static string Key(string feature, string value) => feature + "=" + value;

    /// <summary>Faixa de um número: <c>&lt;0</c>, <c>2-4</c>, <c>16+</c>.</summary>
    public static string Bucket(double value, double[] sortedEdges)
    {
        if (value < sortedEdges[0])
        {
            return "<" + Number(sortedEdges[0]);
        }

        for (var i = 0; i < sortedEdges.Length - 1; i++)
        {
            if (value < sortedEdges[i + 1])
            {
                return Number(sortedEdges[i]) + "-" + Number(sortedEdges[i + 1]);
            }
        }

        return Number(sortedEdges[^1]) + "+";
    }

    public static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Clean(string name, string what)
    {
        var clean = name?.Trim() ?? string.Empty;
        if (clean.Length == 0)
        {
            throw new ArgumentException($"O nome da {what} está vazio.", nameof(name));
        }

        if (clean.IndexOfAny(['=', '|', CrossSeparator]) >= 0)
        {
            throw new ArgumentException($"O nome da {what} \"{clean}\" não pode ter '=', '|' nem '×'.", nameof(name));
        }

        return clean;
    }
}

internal sealed record FeatureSpec<TSense>(string Name, string? Label, string Kind, Func<TSense, string?> Value, string? Unit)
    where TSense : class;

internal sealed class ActionSpec<TSense>(string name, string description)
    where TSense : class
{
    public string Name { get; } = name;

    public string Description { get; } = description;

    public Func<TSense, bool>? When { get; set; }

    public TimeSpan Cooldown { get; set; }

    public TimeSpan Duration { get; set; } = TimeSpan.FromMilliseconds(600);

    public bool Interruptible { get; set; } = true;

    public Func<TSense, string?>? Target { get; set; }

    public Func<ScriptContext, TSense, CancellationToken, Task>? Run { get; set; }
}

internal sealed class RuleSpec<TSense>(string action)
    where TSense : class
{
    public string Action { get; } = action;

    public Func<TSense, bool>? When { get; set; }

    public string? Description { get; set; }
}

internal sealed class ImpactSpec(string id, string label)
{
    public string Id { get; } = id;

    public string Label { get; } = label;

    public string? EventType { get; set; }

    public Who? Victim { get; set; }

    public Who? Attacker { get; set; }

    public string? TargetCategory { get; set; }

    public string? TargetType { get; set; }

    public Func<GameEvent, bool>? Where { get; set; }

    public double? Value { get; set; }

    public double? PerAmount { get; set; }

    public string AmountKey { get; set; } = "amount";

    public double? Max { get; set; }

    public TimeSpan Window { get; set; } = TimeSpan.FromSeconds(10);

    public TimeSpan HalfLife { get; set; } = TimeSpan.FromSeconds(3);

    public bool Causal { get; set; } = true;

    public Func<object, bool>? While { get; set; }

    public double? PerSecond { get; set; }

    public ImpactDefinition ToDefinition() => new()
    {
        Id = Id,
        Label = Label,
        EventType = EventType,
        Victim = Victim,
        Attacker = Attacker,
        TargetCategory = TargetCategory,
        TargetType = TargetType,
        Where = Where,
        Value = Value,
        PerAmount = PerAmount,
        AmountKey = AmountKey,
        Max = Max,
        Window = Window,
        HalfLife = HalfLife,
        Causal = Causal,
        While = While,
        PerSecond = PerSecond,
    };
}

/// <summary>
/// Um reflexo declarado, apagado de tipos (delegados sobre <see cref="object"/>, que guardam código do script): vive
/// só no runner da versão. O host guarda só dados (<see cref="LearningDefinitionInfo"/>).
/// </summary>
internal sealed class ReflexDefinition
{
    /// <summary>A ação "não fazer nada" (sempre existe).</summary>
    public const string Idle = "nada";

    public required Func<ScriptContext, CancellationToken, Task<object?>> Sense { get; init; }

    public required IReadOnlyList<FeatureDefinition> Features { get; init; }

    public IReadOnlyList<(string A, string B)> Crosses { get; init; } = [];

    public Func<object, IEnumerable<string?>>? Entities { get; init; }

    public IReadOnlyList<Func<object, string?>> Describers { get; init; } = [];

    public Func<object, bool>? Critical { get; init; }

    public string[]? Key { get; init; }

    public Func<object, string?>? Subject { get; init; }

    public Func<object, string?>? Owner { get; init; }

    public Func<object, IEnumerable<string>>? Allies { get; init; }

    public Func<string, string?>? Categorize { get; init; }

    public required IReadOnlyList<ActionDefinition> Actions { get; init; }

    public IReadOnlyList<ImpactDefinition> Impacts { get; init; } = [];

    public IReadOnlyList<PriorDefinition> Priors { get; init; } = [];

    public IReadOnlyDictionary<string, double> Biases { get; init; } = new Dictionary<string, double>();

    public IReadOnlyList<RuleDefinition> Forbids { get; init; } = [];

    public IReadOnlyList<RuleDefinition> Forces { get; init; } = [];

    public ChooseDefinition? Choose { get; init; }

    public bool Enabled { get; init; } = true;

    public bool? Training { get; init; }

    public string? Character { get; init; }
}

internal sealed record FeatureDefinition(string Name, string Label, string Kind, Func<object, string?> Evaluate, string? Unit);

internal sealed class ActionDefinition
{
    public required string Name { get; init; }

    public string Description { get; init; } = string.Empty;

    public Func<object, bool>? When { get; init; }

    public TimeSpan Cooldown { get; init; }

    public TimeSpan Duration { get; init; } = TimeSpan.FromMilliseconds(600);

    public bool Interruptible { get; init; } = true;

    public Func<object, string?>? Target { get; init; }

    public Func<ScriptContext, object, CancellationToken, Task>? Run { get; init; }
}

internal sealed class ImpactDefinition
{
    public required string Id { get; init; }

    public required string Label { get; init; }

    public string? EventType { get; init; }

    public Who? Victim { get; init; }

    public Who? Attacker { get; init; }

    public string? TargetCategory { get; init; }

    public string? TargetType { get; init; }

    public Func<GameEvent, bool>? Where { get; init; }

    public double? Value { get; init; }

    public double? PerAmount { get; init; }

    public string AmountKey { get; init; } = "amount";

    public double? Max { get; init; }

    public TimeSpan Window { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan HalfLife { get; init; } = TimeSpan.FromSeconds(3);

    public bool Causal { get; init; } = true;

    public Func<object, bool>? While { get; init; }

    public double? PerSecond { get; init; }

    /// <summary><c>evento</c> | <c>continuo</c> | <c>manual</c>.</summary>
    public string Kind => While is not null ? LearningImpactKinds.Continuous : EventType is not null ? LearningImpactKinds.Event : LearningImpactKinds.Manual;

    /// <summary>O valor de referência (o que o Studio edita): por unidade, fixo ou por segundo.</summary>
    public double BaseValue => While is not null ? PerSecond ?? Value ?? 0 : PerAmount ?? Value ?? 0;
}

internal sealed record PriorDefinition(string Feature, string Value, string Action, double Weight);

internal sealed record RuleDefinition(string Kind, string Action, Func<object, bool>? When, string Description);

internal sealed record ChooseDefinition(
    string? Model,
    string? SessionOfBrain,
    string[]? OnChange,
    TimeSpan Deadline,
    double MaxPerSecond,
    TimeSpan Tactic,
    string? Role);

/// <summary>Tipos de impacto (como no Studio).</summary>
internal static class LearningImpactKinds
{
    public const string Event = "evento";
    public const string Continuous = "continuo";
    public const string Manual = "manual";
}
