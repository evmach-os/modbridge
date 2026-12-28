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
    /// <summary>Jogadores (e companheiras) se ferem entre si.</summary>
    public bool FriendlyFire { get; init; }

    /// <summary>Quanto vale o dano dos convidados nos inimigos (1 = o que a arma deles daria).</summary>
    public double PlayerDamage { get; init; } = 1;

    /// <summary>Quanto vale o dano dos inimigos nos convidados.</summary>
    public double EnemyDamage { get; init; } = 1;

    /// <summary>De quem é o loot. Vale para o próximo corpo ou baú, não para os que já foram abertos.</summary>
    public LootShare Loot { get; init; }

    /// <summary>De quem é o dinheiro do loot. Também só para os próximos.</summary>
    public MoneyShare Money { get; init; }

    /// <summary>Quem ganha experiência. Vale para o próximo inimigo derrotado.</summary>
    public XpShare Xp { get; init; }

    /// <summary>
    /// O nome antigo de <see cref="Money"/>, só para ler um <c>coop.json</c> antigo. Nunca é escrito.
    /// </summary>
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal bool? SplitMoney
    {
        get => null;
        init => Money = value == true ? MoneyShare.Split : Money;
    }

    /// <summary>Quanto tempo um caído espera ajuda, em segundos.</summary>
    public int DownedSeconds { get; init; } = 60;

    /// <summary>O host confirma cada "ir até o host".</summary>
    public bool AskBeforeVisit { get; init; }

    /// <summary>Copia com os valores dentro do que faz sentido (vêm da tela ou da rede).</summary>
    public CoopOptions Clean() => this with
    {
        PlayerDamage = Range(PlayerDamage, 0.1, 5),
        EnemyDamage = Range(EnemyDamage, 0, 5),
        DownedSeconds = Math.Clamp(DownedSeconds, 10, 600),
        Loot = Enum.IsDefined(Loot) ? Loot : LootShare.Each,
        Money = Enum.IsDefined(Money) ? Money : MoneyShare.Each,
        Xp = Enum.IsDefined(Xp) ? Xp : XpShare.Fighters,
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

    /// <summary>Dividir portas, atalhos e alavancas: contar as suas e receber as dos amigos (§26.8).</summary>
    public bool ShareWorld { get; init; } = true;

    /// <summary>Dividir chefes derrotados e lugares de descanso.</summary>
    public bool ShareMilestones { get; init; } = true;

    /// <summary>
    /// Identifica este computador para o host lembrar o que você já pegou. Aleatório, sem nada seu, e só o host o recebe.
    /// </summary>
    public required string Token { get; init; }
}
