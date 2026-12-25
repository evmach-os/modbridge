// PlayerIdle — "PARADO À TOA": quando o jogador está de fato ocioso (sem plano andando, sem se mexer, sem perigo) e
// quando está fechado no abrigo no escuro. Os dois viram IMPACTOS do reflexo (Compartilhado/HeroCombat.cs: "parado" e
// "abrigo_noite", editáveis no painel Aprendizado do Studio), sobem a vontade de explorar na utilidade (o TÉDIO,
// Compartilhado/PlayerGoals.cs) e entram no pedido aos níveis 3 e 4 — para que nenhum nível aprenda que ficar parado é
// melhor que jogar.
//
// A CONTA (o que pesa mais que o quê):
//   levar dano       = −1 por coração (−0,5 por ponto de vida): 2 corações = −2;
//   parado à toa     = −0,01/s → 1 min = −0,6; 5 min = −3 (pior que 2 corações: parado não compensa);
//   abrigo no escuro = −0,002/s. O escuro vai do entardecer (11 800 ticks) ao amanhecer (23 000 ticks): 11 200 ticks ÷
//                      20 ticks/s = 560 s ≈ 9,3 min reais → a noite INTEIRA no abrigo = 560 × −0,002 ≈ −1,12: menos
//                      que 2 corações (−2), mais que nada (0). Um entardecer longo de 12 000 ticks ainda dá −1,2.
// Os dois nunca contam juntos: fechado no abrigo no escuro é "abrigo_noite", não "parado".
//
// OCIOSO = nada disto nos últimos 8 s (20 s com um plano ativo: um pouco além dos 15 s do "parado" do runner): um passo
// do plano começou ou informou andamento (PlayerGoals.OnPlanEvent), o piloto automático agiu (Autopilot), ele andou mais
// de 0,75 m, o reflexo agiu — e nenhuma ameaça à vista. Esperar um passo legítimo (fundir, "esperar" até o dia, andar,
// minerar) não conta: esses passos informam andamento ou mexem o personagem.

public static class PlayerIdle
{
    /// <summary>Impacto "parado" (por segundo ocioso).</summary>
    public const double IdlePerSecond = -0.01;

    /// <summary>Impacto "abrigo_noite" (por segundo fechado no abrigo no escuro).</summary>
    public const double ShelterNightPerSecond = -0.002;

    /// <summary>Sem nenhuma atividade por tanto tempo (sem plano ativo) = ocioso.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(8);

    /// <summary>Com um plano ativo: o passo pode demorar um pouco sem informar nada.</summary>
    public static readonly TimeSpan PlanGrace = TimeSpan.FromSeconds(20);

    /// <summary>Andou mais que isto desde a última leitura = está se mexendo.</summary>
    public const double MoveEpsilon = 0.75;

    private static readonly object Sync = new();
    private static DateTimeOffset _lastActivity = DateTimeOffset.UtcNow;
    private static Vec3? _lastPosition;
    private static bool _idle;

    /// <summary>Algo aconteceu (passo começou/andou, piloto agiu, reflexo agiu): zera o relógio do ócio.</summary>
    public static void Touch()
    {
        lock (Sync)
        {
            _lastActivity = DateTimeOffset.UtcNow;
            _idle = false;
        }
    }

    /// <summary>Uma posição nova (andou mais de <see cref="MoveEpsilon"/> m = atividade).</summary>
    public static void See(Vec3? position)
    {
        if (position is null)
        {
            return;
        }

        lock (Sync)
        {
            if (_lastPosition is null || _lastPosition.DistanceTo(position) >= MoveEpsilon)
            {
                _lastPosition = position;
                _lastActivity = DateTimeOffset.UtcNow;
                _idle = false;
            }
        }
    }

    /// <summary>
    /// O que o reflexo sente agora (a cada 250 ms, Compartilhado/HeroSensing.cs): ocioso? fechado no abrigo no escuro?
    /// </summary>
    public static (bool Idle, bool ShelteredInDark) Classify(ScriptContext ctx, Vec3? position, bool threat)
    {
        See(position);
        var shelteredInDark = Hero.Sheltered && Hero.IsDusk; // IsDusk = entardecer OU noite (o escuro todo)
        if (threat || Autopilot.ClientBusy || Hero.ReflexHolds(ctx))
        {
            Touch();
            return (false, shelteredInDark);
        }

        if (shelteredInDark || Hero.Dead || Hero.PlayerId is null)
        {
            Set(false);
            return (false, shelteredInDark);
        }

        var planActive = ctx.Plans.Active(Hero.Agent) is { IsFinished: false };
        bool idle;
        lock (Sync)
        {
            idle = DateTimeOffset.UtcNow - _lastActivity >= (planActive ? PlanGrace : Grace);
            _idle = idle;
        }

        return (idle, false);
    }

    /// <summary>Está ocioso agora (última classificação)?</summary>
    public static bool IsIdle
    {
        get { lock (Sync) { return _idle; } }
    }

    /// <summary>Há quanto tempo nada acontece (para o tédio da utilidade e o texto da IA).</summary>
    public static TimeSpan SinceActivity
    {
        get { lock (Sync) { return DateTimeOffset.UtcNow - _lastActivity; } }
    }

    /// <summary>Em texto, para os níveis 3 e 4 (vazio = ativo).</summary>
    public static string Describe() =>
        IsIdle ? $"parado sem fazer nada há {SinceActivity.TotalSeconds:0} s (ficar parado à toa é punido; só a noite no abrigo pesa pouco)" : string.Empty;

    private static void Set(bool idle)
    {
        lock (Sync)
        {
            _idle = idle;
        }
    }
}
