using System.Text.Json.Serialization;

namespace ModBridge.Coop;

/// <summary>De quem é o que sai de um corpo ou baú. Item de missão do host fica sempre com ele.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LootShare>))]
public enum LootShare
{
    /// <summary>Uma cópia para cada um.</summary>
    Each,

    /// <summary>Quem pegar primeiro leva.</summary>
    First,

    /// <summary>Sorteio entre quem participou.</summary>
    Raffle,
}

/// <summary>De quem é o dinheiro que sai de um corpo ou baú.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MoneyShare>))]
public enum MoneyShare
{
    /// <summary>O valor inteiro para cada um.</summary>
    Each,

    /// <summary>Dividido entre os jogadores.</summary>
    Split,

    /// <summary>Quem pegar primeiro leva.</summary>
    First,
}

/// <summary>Quem ganha a experiência de um inimigo.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<XpShare>))]
public enum XpShare
{
    /// <summary>Todos que participaram do combate.</summary>
    Fighters,

    /// <summary>Só quem derrotou.</summary>
    Killer,
}

/// <summary>De quem é o avanço na história feito com a sala aberta (§26.8).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CoopAdvance>))]
public enum CoopAdvance
{
    /// <summary>Vale no save de todos.</summary>
    Together,

    /// <summary>Só no save do host. O que se entrega a cada um, os convidados ainda levam.</summary>
    HelpHost,
}

/// <summary>As regras que os inimigos seguem com mais gente na sala (§26.13).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FoeMechanics>))]
public enum FoeMechanics
{
    /// <summary>As do ModBridge: cada tipo de inimigo se comporta e cresce de um jeito.</summary>
    ModBridge,

    /// <summary>Atacam quem está mais perto, e todos crescem igual.</summary>
    Simple,

    /// <summary>As do próprio jogo, onde ele sabe lutar contra várias pessoas.</summary>
    Native,
}

/// <summary>Quão forte um inimigo é, na ordem do contrato (§26.13).</summary>
public enum FoeRank
{
    Weak,
    Common,
    Elite,
    Miniboss,
    Boss,
}

/// <summary>Multiplica a <see cref="FoeMechanics"/> escolhida (§26.13).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FightLevel>))]
public enum FightLevel
{
    Normal,

    /// <summary>Mais vida; na do ModBridge, também inimigos que percebem antes, procuram por mais tempo e dividem a atenção.</summary>
    Hard,
}

/// <summary>Quantos cabem numa sala, contando o host. Quem escolhe é ele, ao abrir.</summary>
public static class CoopRoomSizes
{
    /// <summary>Quando o host não escolhe.</summary>
    public const uint Default = 4;

    /// <summary>Os tamanhos que a tela oferece; cada um foi medido.</summary>
    public static IReadOnlyList<uint> Steps { get; } = [2, 4, 8];

    /// <summary>O menor tamanho oferecido em que cabem <paramref name="players"/> pessoas (0 = o padrão).</summary>
    public static uint Clean(uint players) => players == 0 ? Default : Steps.FirstOrDefault(s => s >= players, Steps[^1]);
}

/// <summary>As regras da sala. Só o host muda; os convidados recebem uma cópia para mostrar.</summary>
public sealed record CoopOptions
{
    /// <summary>Quanto o difícil multiplica.</summary>
    private const double HardTimes = 1.1;

    /// <summary>A conta para de crescer aqui: com mais gente, valem os números deste tanto.</summary>
    private const int MostPeople = 6;

    /// <summary>Jogadores (e companheiras) se ferem entre si.</summary>
    public bool FriendlyFire { get; init; }

    /// <summary>Quanto vale o dano dos convidados nos inimigos (1 = o que a arma deles daria).</summary>
    public double PlayerDamage { get; init; } = 1;

    /// <summary>Quanto vale o dano dos inimigos nos convidados.</summary>
    public double EnemyDamage { get; init; } = 1;

    /// <summary>As regras que os inimigos seguem.</summary>
    public FoeMechanics Mechanics { get; init; }

    /// <summary>Luta normal ou difícil.</summary>
    public FightLevel Level { get; init; }

    /// <summary>
    /// Quanto da própria vida todo inimigo tem com mais alguém na sala, chefe ou não, se o host quis um número. Vazio = a conta de
    /// <see cref="Life"/>. Na mecânica do jogo, multiplica a vida que ele dá.
    /// </summary>
    public double? FoeLife { get; init; }

    /// <summary>
    /// Quanto da própria vida um inimigo tem com <paramref name="players"/> pessoas. O comum cresce pouco, para continuar caindo depressa; o
    /// chefe, mais, porque todos batem nele ao mesmo tempo.
    /// </summary>
    public double Life(int players, FoeRank rank)
    {
        if (players < 2)
        {
            return 1;
        }

        var (first, each) = (Mechanics, rank) switch
        {
            // A conta por pessoa é a do jogo.
            (FoeMechanics.Native, _) => (0, 0),
            (FoeMechanics.Simple, _) => (0.1, 0.1),
            (_, FoeRank.Weak) => (0.1, 0.05),
            (_, FoeRank.Elite) => (0.3, 0.15),
            (_, FoeRank.Miniboss) => (0.4, 0.2),
            (_, FoeRank.Boss) => (0.5, 0.25),
            _ => (0.2, 0.1),
        };
        return FoeLife ?? Scaled(players, first, each);
    }

    /// <summary>Quanto vale o dano que um inimigo dá, com <paramref name="players"/> pessoas. Só na mecânica do ModBridge, e do elite para cima.</summary>
    public double Damage(int players, FoeRank rank)
    {
        if (players < 2 || Mechanics != FoeMechanics.ModBridge)
        {
            return 1;
        }

        return rank switch
        {
            FoeRank.Elite => Scaled(players, 0.05, 0.02),
            FoeRank.Miniboss => Scaled(players, 0.07, 0.03),
            FoeRank.Boss => Scaled(players, 0.1, 0.05),
            _ => 1,
        };
    }

    /// <summary><paramref name="first"/> com a segunda pessoa, e mais <paramref name="each"/> com cada outra.</summary>
    private double Scaled(int players, double first, double each) =>
        Math.Round((1 + first + (each * (Math.Min(players, MostPeople) - 2))) * (Level == FightLevel.Hard ? HardTimes : 1), 3);

    /// <summary>De quem é o loot. Vale para o próximo corpo ou baú, não para os que já foram abertos.</summary>
    public LootShare Loot { get; init; }

    /// <summary>De quem é o dinheiro do loot. Também só para os próximos.</summary>
    public MoneyShare Money { get; init; }

    /// <summary>Quem ganha experiência. Vale para o próximo inimigo derrotado.</summary>
    public XpShare Xp { get; init; }

    /// <summary>Quanto tempo um caído espera ajuda, em segundos.</summary>
    public int FallenSeconds { get; init; } = 45;

    /// <summary>O avanço vale para todos, ou só para o host.</summary>
    public CoopAdvance Advance { get; init; }

    /// <summary>O karma que um ganha ou perde muda o de todos. Só em <see cref="CoopAdvance.Together"/>.</summary>
    public bool ShareKarma { get; init; }

    /// <summary>O mesmo, com facções e a relação com personagens.</summary>
    public bool ShareReputation { get; init; }

    /// <summary>O host confirma cada "ir até o host".</summary>
    public bool AskBeforeVisit { get; init; }

    /// <summary>Copia com os valores dentro do que faz sentido (vêm da tela ou da rede).</summary>
    public CoopOptions Clean() => this with
    {
        PlayerDamage = Range(PlayerDamage, 0.1, 5),
        EnemyDamage = Range(EnemyDamage, 0, 5),
        Mechanics = Enum.IsDefined(Mechanics) ? Mechanics : FoeMechanics.ModBridge,
        Level = Enum.IsDefined(Level) ? Level : FightLevel.Normal,
        FoeLife = FoeLife is { } life && double.IsFinite(life) ? Math.Clamp(life, 0.5, 5) : null,
        FallenSeconds = Math.Clamp(FallenSeconds, 10, 600),
        Loot = Enum.IsDefined(Loot) ? Loot : LootShare.Each,
        Money = Enum.IsDefined(Money) ? Money : MoneyShare.Each,
        Xp = Enum.IsDefined(Xp) ? Xp : XpShare.Fighters,
        Advance = Enum.IsDefined(Advance) ? Advance : CoopAdvance.Together,
    };

    private static double Range(double v, double min, double max) => double.IsFinite(v) ? Math.Clamp(v, min, max) : 1;
}

/// <summary>O que é de cada um neste computador.</summary>
public sealed record CoopSelf
{
    /// <summary>Como você aparece.</summary>
    public string Name { get; init; } = "";

    /// <summary>Avatar do ModBridge que os amigos veem no seu boneco (vazio = o corpo padrão).</summary>
    public string Avatar { get; init; } = "";

    /// <summary>Pegar a sua cópia do loot inteira ao abrir. Desligado: escolha na tela Jogar com amigos.</summary>
    public bool TakeAll { get; init; } = true;

    /// <summary>Mostrar no jogo também os avisos informativos (item pego, porta aberta). Os importantes aparecem sempre.</summary>
    public bool AllNotices { get; init; } = true;

    /// <summary>Dividir portas, atalhos e alavancas: contar as suas e receber as dos amigos (§26.8).</summary>
    public bool ShareWorld { get; init; } = true;

    /// <summary>Dividir chefes derrotados e lugares de descanso.</summary>
    public bool ShareMilestones { get; init; } = true;

    /// <summary>Os outros assuntos que você não divide (<see cref="ModBridge.Sdk.CoopProgressTopics"/>).</summary>
    public IReadOnlyList<string> TopicsOff { get; init; } = [];

    /// <summary>
    /// Identifica este computador para o host lembrar o que você já pegou. Aleatório, sem nada seu, e só o host o recebe.
    /// </summary>
    public required string Token { get; init; }
}
