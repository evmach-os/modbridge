// Mind — a "mente" do protagonista: estados, estímulos e a regra de decisão.
//
// Estados (MindState):
//   calmo    → nada por perto; solta as teclas.
//   alerta   → um hostil a até 16 m, um som perigoso ou um golpe recente: olha para a ameaça (ou para o som).
//   fugindo  → vida baixa e um hostil perto: corre para o lado oposto (pula se travar).
//   lutando  → um hostil no alcance do golpe e vida boa — ou ENCURRALADO (fugindo sem conseguir se afastar):
//              encara e ataca com o tempo de recarga do golpe.
//
// Os estímulos chegam de três lugares e ficam aqui (cada componente roda na sua fila, por isso o lock):
// - Principal/ThinkLoop.cs: mobs hostis por perto (npc.query) e quem o jogador vê (perception.vision);
// - Eventos/entity.damaged/FeelPain.cs: golpes recebidos pelo jogador (e quem bateu);
// - Eventos/sound.played/HearSomething.cs: sons perto do jogador.
// Decide(...) é uma função pura: o mesmo quadro sempre dá a mesma decisão — fácil de ajustar e de entender.

/// <summary>O que o protagonista está "pensando".</summary>
public enum MindState
{
    Calm,
    Alert,
    Fleeing,
    Fighting,
}

/// <summary>Um hostil percebido: distância, posição e se está à vista (linha de visada).</summary>
public sealed record Threat(string Id, string Name, double Distance, Vec3? Position, bool Seen);

/// <summary>O quadro que a mente avalia a cada "pensamento".</summary>
public sealed record Perceived(double Health, Threat? Nearest, int ThreatCount, bool RecentlyHurt, bool HeardDanger, bool Cornered);

/// <summary>Uma decisão e o motivo (vai para o log como "pensamento").</summary>
public sealed record Decision(MindState State, string Reason);

public static class Mind
{
    /// <summary>Raio (m) em que mobs hostis são considerados.</summary>
    public const double ScanRadius = 16;

    /// <summary>Alcance do golpe do jogador no Minecraft (~3 m).</summary>
    public const double Reach = 3.0;

    /// <summary>Abaixo desta fração de vida, foge.</summary>
    public const double FleeHealth = 0.4;

    /// <summary>A fuga só vale contra hostis a até esta distância (m).</summary>
    public const double FleeDistance = 12;

    /// <summary>Por quanto tempo um golpe recebido mantém o alerta.</summary>
    public static readonly TimeSpan DamageMemory = TimeSpan.FromSeconds(6);

    /// <summary>Por quanto tempo um som perigoso mantém o alerta.</summary>
    public static readonly TimeSpan SoundMemory = TimeSpan.FromSeconds(4);

    private static readonly object Sync = new();
    private static string? _playerId;
    private static MindState _state = MindState.Calm;
    private static DateTimeOffset _hurtAt = DateTimeOffset.MinValue;
    private static string? _attackerId;
    private static DateTimeOffset _soundAt = DateTimeOffset.MinValue;
    private static Vec3? _soundPosition;
    private static bool _soundDangerous;

    /// <summary>ID do jogador (nulo até o Principal encontrá-lo).</summary>
    public static string? PlayerId
    {
        get
        {
            lock (Sync)
            {
                return _playerId;
            }
        }

        set
        {
            lock (Sync)
            {
                _playerId = value;
            }
        }
    }

    /// <summary>Estado atual da mente.</summary>
    public static MindState State
    {
        get
        {
            lock (Sync)
            {
                return _state;
            }
        }

        set
        {
            lock (Sync)
            {
                _state = value;
            }
        }
    }

    /// <summary>O jogador levou um golpe (chamado pelo handler de entity.damaged).</summary>
    public static void RegisterDamage(string? attackerId)
    {
        lock (Sync)
        {
            _hurtAt = DateTimeOffset.UtcNow;
            _attackerId = attackerId;
        }
    }

    /// <summary>Um som perto do jogador (chamado pelo handler de sound.played).</summary>
    public static void RegisterSound(Vec3 position, bool dangerous)
    {
        lock (Sync)
        {
            _soundAt = DateTimeOffset.UtcNow;
            _soundPosition = position;
            _soundDangerous = dangerous;
        }
    }

    /// <summary>Levou golpe há pouco? E de quem (nulo = desconhecido: queda, fogo...)?</summary>
    public static (bool Recently, string? AttackerId) RecentDamage()
    {
        lock (Sync)
        {
            return (DateTimeOffset.UtcNow - _hurtAt <= DamageMemory, _attackerId);
        }
    }

    /// <summary>Ouviu um som perigoso há pouco? Onde?</summary>
    public static (bool Dangerous, Vec3? Position) RecentSound()
    {
        lock (Sync)
        {
            var recent = DateTimeOffset.UtcNow - _soundAt <= SoundMemory;
            return (recent && _soundDangerous, recent ? _soundPosition : null);
        }
    }

    /// <summary>Nome do estado para o log.</summary>
    public static string Describe(MindState state) => state switch
    {
        MindState.Calm => "calmo",
        MindState.Alert => "alerta",
        MindState.Fleeing => "fugindo",
        MindState.Fighting => "lutando",
        _ => state.ToString(),
    };

    /// <summary>
    /// A regra de decisão. A ordem importa: primeiro o perigo imediato (no alcance), depois a vida baixa, depois a
    /// insistência no estado atual (para não trocar a cada tick), depois o alerta.
    /// </summary>
    public static Decision Decide(MindState current, Perceived p)
    {
        var t = p.Nearest;
        var health = $"{p.Health:P0}";

        // 1. Ameaça no alcance do golpe.
        if (t is not null && t.Distance <= Reach + 0.5)
        {
            if (p.Cornered)
            {
                return new(MindState.Fighting, $"encurralado por {t.Name} — não dá para fugir, vou lutar");
            }

            if (p.Health >= FleeHealth)
            {
                return new(MindState.Fighting, $"{t.Name} a {t.Distance:0.0} m e vida em {health}: vou encarar");
            }

            return new(MindState.Fleeing, $"{t.Name} colado em mim e vida em {health}: preciso sair daqui");
        }

        // 2. Vida baixa e ameaça por perto: fugir (e continuar fugindo enquanto ela não estiver longe).
        if (t is not null && p.Health < FleeHealth && t.Distance <= FleeDistance)
        {
            return new(MindState.Fleeing, $"vida em {health} e {t.Name} a {t.Distance:0.0} m: melhor fugir");
        }

        if (current == MindState.Fleeing && t is not null && t.Distance <= ScanRadius && p.Health < FleeHealth + 0.1)
        {
            return new(MindState.Fleeing, $"ainda fugindo de {t.Name} ({t.Distance:0.0} m)");
        }

        // 3. Lutando e o inimigo recuou um pouco: continua na briga (sem trocar de estado a cada passo).
        if (current == MindState.Fighting && t is not null && t.Distance <= Reach + 2)
        {
            return new(MindState.Fighting, $"{t.Name} ainda perto ({t.Distance:0.0} m)");
        }

        // 4. Alerta: hostil à vista, golpe recente ou som perigoso.
        if (t is not null)
        {
            var seen = t.Seen ? "à vista" : "fora de vista";
            var more = p.ThreatCount > 1 ? $" (+{p.ThreatCount - 1})" : string.Empty;
            return new(MindState.Alert, $"{t.Name} {seen} a {t.Distance:0.0} m{more}");
        }

        if (p.RecentlyHurt)
        {
            return new(MindState.Alert, "levei um golpe e não vejo de onde veio");
        }

        if (p.HeardDanger)
        {
            return new(MindState.Alert, "ouvi algo perigoso por perto");
        }

        return new(MindState.Calm, "nada por perto");
    }

    /// <summary>Eixo vertical do jogo ("y" no Minecraft); sem world.query, assume "y".</summary>
    public static string UpAxis(ScriptContext ctx) =>
        ctx.Session.Capabilities.GetParam(CapabilityNames.WorldQuery, "up_axis")?.AsString() ?? "y";

    /// <summary>Ponto de fuga: <paramref name="distance"/> m a partir do jogador, no sentido oposto à ameaça, no plano do chão.</summary>
    public static Vec3 AwayFrom(Vec3 me, Vec3 threat, double distance, string up)
    {
        var away = me - threat;
        away = up == "z" ? away.With(z: 0) : away.With(y: 0);
        if (away.LengthSquared < 1e-6)
        {
            away = new Vec3(1, 0, 0); // em cima da ameaça: qualquer direção serve
        }

        return me + (away.Normalized() * distance);
    }

    /// <summary>O mesmo ponto na altura dos olhos do jogador (olhar reto, sem inclinar para o chão).</summary>
    public static Vec3 AtEyeLevel(Vec3 point, Vec3 me, string up) =>
        up == "z" ? point.With(z: me.Z + 1.62) : point.With(y: me.Y + 1.62);
}
