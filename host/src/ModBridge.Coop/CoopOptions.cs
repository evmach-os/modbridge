namespace ModBridge.Coop;

/// <summary>As regras da sala. Só o host muda; os convidados recebem uma cópia para mostrar.</summary>
public sealed record CoopOptions
{
    /// <summary>Jogadores (e companheiras) se ferem entre si.</summary>
    public bool FriendlyFire { get; init; }

    /// <summary>Quanto vale o dano dos convidados nos inimigos (1 = o que a arma deles daria).</summary>
    public double PlayerDamage { get; init; } = 1;

    /// <summary>Quanto vale o dano dos inimigos nos convidados.</summary>
    public double EnemyDamage { get; init; } = 1;

    /// <summary>Divide o dinheiro entre os jogadores, em vez de cada um receber o total.</summary>
    public bool SplitMoney { get; init; }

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

    /// <summary>
    /// Identifica este computador para o host lembrar o que você já pegou. Aleatório, sem nada seu, e só o host o recebe.
    /// </summary>
    public required string Token { get; init; }
}
