// Assistant — a máquina de estados do assistente.
//
//   Desligado ←(toggle MB_Assistente)→ Ativo ⇄ Ocioso (30 s sem atividade)
//                                       ↕
//                              Ausente (AFK) · Sentado (Seated)
//
// Prioridade ao decidir o modo: desligado > ausente (AFK) > sentado > ocioso (sem atividade há 30 s) > ativo.
// As entradas vêm de dois lugares: o evento entity.parameters_changed (AFK, Seated, o toggle e qualquer outro
// parâmetro mexido = atividade) e a sondagem do jogador no script principal (velocidade = atividade). Cada entrada
// devolve a mudança de modo (ou nulo); quem chamou passa para Reactions.Apply, que fala e faz emotes.
//
// Os componentes rodam em filas diferentes, por isso tudo aqui usa lock.

public enum AssistantMode
{
    Off,
    Active,
    Idle,
    Away,
    Seated,
}

/// <summary>Mudança de modo (de → para) e o que a causou.</summary>
public sealed record ModeChange(AssistantMode From, AssistantMode To, string Reason);

public static class Assistant
{
    /// <summary>Parâmetro bool do avatar que liga (true) e desliga (false) o assistente.</summary>
    public const string ToggleParameter = "MB_Assistente";

    public const string AfkParameter = "AFK";
    public const string SeatedParameter = "Seated";
    public const string EmoteParameter = "VRCEmote";

    /// <summary>Sem atividade por este tempo → ocioso.</summary>
    public static readonly TimeSpan IdleAfter = TimeSpan.FromSeconds(30);

    private static readonly object Sync = new();
    private static AssistantMode _mode = AssistantMode.Active;
    private static bool _enabled = true;
    private static bool _afk;
    private static bool _seated;
    private static DateTimeOffset _lastActivity = DateTimeOffset.UtcNow;
    private static DateTimeOffset _modeSince = DateTimeOffset.UtcNow;

    public static AssistantMode Mode
    {
        get
        {
            lock (Sync)
            {
                return _mode;
            }
        }
    }

    /// <summary>Há quanto tempo está no modo atual.</summary>
    public static TimeSpan TimeInMode
    {
        get
        {
            lock (Sync)
            {
                return DateTimeOffset.UtcNow - _modeSince;
            }
        }
    }

    public static ModeChange? ReportActivity(string reason)
    {
        lock (Sync)
        {
            _lastActivity = DateTimeOffset.UtcNow;
            return Evaluate(reason);
        }
    }

    public static ModeChange? SetAfk(bool afk)
    {
        lock (Sync)
        {
            if (_afk == afk)
            {
                return null;
            }

            _afk = afk;
            if (!afk)
            {
                _lastActivity = DateTimeOffset.UtcNow;
            }

            return Evaluate(afk ? "ficou AFK" : "voltou do AFK");
        }
    }

    public static ModeChange? SetSeated(bool seated)
    {
        lock (Sync)
        {
            if (_seated == seated)
            {
                return null;
            }

            _seated = seated;
            _lastActivity = DateTimeOffset.UtcNow;
            return Evaluate(seated ? "sentou" : "levantou");
        }
    }

    public static ModeChange? SetEnabled(bool enabled)
    {
        lock (Sync)
        {
            if (_enabled == enabled)
            {
                return null;
            }

            _enabled = enabled;
            _lastActivity = DateTimeOffset.UtcNow;
            return Evaluate(enabled ? $"{ToggleParameter} ligado" : $"{ToggleParameter} desligado");
        }
    }

    /// <summary>Reavalia pelo relógio (ativo → ocioso). Chame periodicamente.</summary>
    public static ModeChange? Tick()
    {
        lock (Sync)
        {
            return Evaluate("sem atividade");
        }
    }

    public static string Describe(AssistantMode mode) => mode switch
    {
        AssistantMode.Off => "desligado",
        AssistantMode.Active => "ativo",
        AssistantMode.Idle => "ocioso",
        AssistantMode.Away => "ausente",
        AssistantMode.Seated => "sentado",
        _ => mode.ToString(),
    };

    // Chamado com o lock.
    private static ModeChange? Evaluate(string reason)
    {
        var now = DateTimeOffset.UtcNow;
        var next = !_enabled ? AssistantMode.Off
            : _afk ? AssistantMode.Away
            : _seated ? AssistantMode.Seated
            : now - _lastActivity >= IdleAfter ? AssistantMode.Idle
            : AssistantMode.Active;
        if (next == _mode)
        {
            return null;
        }

        var change = new ModeChange(_mode, next, reason);
        _mode = next;
        _modeSince = now;
        return change;
    }
}
