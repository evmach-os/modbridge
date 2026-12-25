// Partner — estado compartilhado do "player 2", nomes das ações e a espera pelo fim das ações do companheiro.
//
// Quem escreve aqui:
// - Acoes/Assincronas/SummonPartner.cs: reencontra ou chama o parceiro (Assign) e acerta o nome dele (AdoptName);
// - Acoes/Sincronas/CycleMode.cs: o modo escolhido pelo dono (ChosenMode);
// - Principal/PartnerBrain.cs: o que o parceiro está fazendo agora (Current) e o nome guardado (SetName, ao iniciar);
// - Compartilhado/PartnerNames.cs: o nome próprio ("!nome": SetName) e o rótulo em cima dele (Label);
// - os handlers de evento: fim das ações (Complete), hostil avistado (HintThreat), parceiro caiu (Lost).
// Cada componente roda na sua fila (e as ações em segundo plano), por isso tudo usa lock.
//
// O guarda contra "parceiros acumulados": com o dono MORTO (a tela de morte do Minecraft), o "chamar-parceiro" não
// chama ninguém (IsDead + OwnerDied: avisa uma vez e espera ele renascer); e um parceiro que some LOGO depois de chegar
// (Lost, menos de 3 s) faz o próximo chamado esperar cada vez mais (5 s, 10 s, 20 s... até 1 min).
//
// Campos estáticos zeram a cada hot reload. O que precisa durar fica no ctx.State: o ID do parceiro (na ação
// "chamar-parceiro"), o modo escolhido e o nome próprio (no Principal). A versão nova reencontra o MESMO parceiro.
//
// Esperar o fim de uma ação do companheiro: os comandos (pegar, entregar, atacar...) são aceitos na hora, mas
// terminam depois — o jogo avisa com "companion.action_finished". Quem espera registra ANTES de mandar:
//
//     using var pickUp = Partner.Expect(id, "pick_up");    // 1. começa a esperar
//     await companions.PickUpAsync(id, ct: ct);           // 2. manda o comando
//     var ok = await pickUp.WaitAsync(timeout, ct);        // 3. espera o evento (ou o tempo acabar)

/// <summary>Estados do parceiro. Seguir, coletar e ocioso são escolhidos pelo dono; defender e recuar são automáticos.</summary>
public enum PartnerState
{
    Follow,
    Collect,
    Idle,
    Defend,
    Retreat,
}

public static class Partner
{
    /// <summary>
    /// Como ele é chamado antes de ganhar um nome próprio — e o nome fixo da versão antiga do exemplo (um companheiro
    /// "Parceiro" reencontrado ganha um nome da lista).
    /// </summary>
    public const string DefaultName = "Parceiro";

    public const string SummonAction = "chamar-parceiro";
    public const string CollectAction = "coletar-entregar";
    public const string DefendAction = "defender";
    public const string CycleAction = "trocar-modo";

    /// <summary>Raio (m) ao redor do DONO em que um hostil vira ameaça.</summary>
    public const double DefendRadius = 10;

    /// <summary>Abaixo desta fração de vida, o parceiro recua.</summary>
    public const double RetreatHealth = 0.35;

    /// <summary>Só volta ao normal depois de recuperar esta fração de vida.</summary>
    public const double RecoverHealth = 0.7;

    /// <summary>Raio (m) ao redor do parceiro em que ele procura itens.</summary>
    public const double CollectRadius = 12;

    /// <summary>Ao PARAR o projeto, o parceiro vai embora (numa recarga ele sempre fica). False = fica no mundo.</summary>
    public static readonly bool DismissOnStop = true;

    /// <summary>Um parceiro que some antes disto depois de chegar "sumiu logo": o próximo chamado espera (ver <see cref="Lost"/>).</summary>
    public static readonly TimeSpan QuickLoss = TimeSpan.FromSeconds(3);

    private static readonly object Sync = new();
    private static readonly List<PendingAction> Pending = [];
    private static readonly HashSet<string> Warned = new(StringComparer.Ordinal);
    private static string? _companionId;
    private static string? _ownerId;
    private static string? _ownerName;
    private static string? _name;
    private static string? _label;
    private static PartnerState _chosen = PartnerState.Follow;
    private static PartnerState? _current;
    private static bool _followRequested;
    private static string? _threatHint;
    private static DateTimeOffset _threatHintAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _retryAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _arrivedAt = DateTimeOffset.MinValue;
    private static int _quickLosses;
    private static bool _ownerDead;

    /// <summary>ID do parceiro (nulo = ainda não chegou, ou caiu).</summary>
    public static string? CompanionId
    {
        get
        {
            lock (Sync)
            {
                return _companionId;
            }
        }
    }

    /// <summary>ID do dono (o jogador local).</summary>
    public static string? OwnerId
    {
        get
        {
            lock (Sync)
            {
                return _ownerId;
            }
        }
    }

    /// <summary>Nome do dono no jogo (nulo = o parceiro ainda não chegou).</summary>
    public static string? OwnerName
    {
        get
        {
            lock (Sync)
            {
                return _ownerName;
            }
        }
    }

    /// <summary>Nome próprio do parceiro ("Nova"); "Parceiro" enquanto ainda não ganhou um.</summary>
    public static string Name
    {
        get
        {
            lock (Sync)
            {
                return _name ?? DefaultName;
            }
        }
    }

    /// <summary>O nome próprio, ou nulo se ainda não ganhou um (é o que o Principal guarda no ctx.State).</summary>
    public static string? ChosenName
    {
        get
        {
            lock (Sync)
            {
                return _name;
            }
        }
    }

    /// <summary>O rótulo em cima dele agora ("Nova" ou "Nova (Pedro)"; nulo = não se sabe).</summary>
    public static string? Label
    {
        get
        {
            lock (Sync)
            {
                return _label;
            }
        }

        set
        {
            lock (Sync)
            {
                _label = value;
            }
        }
    }

    /// <summary>Modo escolhido pelo dono (seguir, coletar ou ocioso).</summary>
    public static PartnerState ChosenMode
    {
        get
        {
            lock (Sync)
            {
                return _chosen;
            }
        }

        set
        {
            lock (Sync)
            {
                // Defender e recuar são automáticos: não podem ser "escolhidos".
                var automatic = value is PartnerState.Defend or PartnerState.Retreat;
                _chosen = automatic ? PartnerState.Follow : value;
            }
        }
    }

    /// <summary>O que o parceiro está fazendo agora (nulo = acabou de chegar).</summary>
    public static PartnerState? Current
    {
        get
        {
            lock (Sync)
            {
                return _current;
            }
        }

        set
        {
            lock (Sync)
            {
                _current = value;
            }
        }
    }

    /// <summary>Pode tentar chamar o parceiro de novo (depois de uma recusa, espera um pouco)?</summary>
    public static bool CanRetry
    {
        get
        {
            lock (Sync)
            {
                return DateTimeOffset.UtcNow >= _retryAt;
            }
        }
    }

    /// <summary>O parceiro chegou (ou foi reencontrado). <paramref name="label"/> = o nome que está em cima dele.</summary>
    public static void Assign(string companionId, string ownerId, string ownerName, string? label)
    {
        lock (Sync)
        {
            _companionId = companionId;
            _ownerId = ownerId;
            _ownerName = ownerName;
            _label = label;
            _current = null;
            _followRequested = true;
            _arrivedAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Troca o nome próprio ("!nome", ou o nome guardado no ctx.State, ao iniciar).</summary>
    public static void SetName(string name)
    {
        lock (Sync)
        {
            _name = name;
        }
    }

    /// <summary>Fica com este nome só se ainda não tem um (o guardado no ctx.State vale mais).</summary>
    public static void AdoptName(string name)
    {
        lock (Sync)
        {
            _name ??= name;
        }
    }

    /// <summary>
    /// O parceiro sumiu (caiu, foi removido ou a sessão caiu): o Principal chama outro (com o mesmo nome). Se ele sumiu
    /// LOGO depois de chegar (menos de <see cref="QuickLoss"/>: o jogo o tirou do mundo — ex.: chamado com o dono na tela
    /// de morte), o próximo chamado espera 5 s, 10 s, 20 s, 40 s... até 1 min, dobrando a cada sumiço rápido seguido:
    /// nada de um parceiro novo a cada 5 s. Devolve essa espera (zero = chamar de novo no ritmo normal);
    /// <see cref="WarnQuickLoss"/> avisa no log.
    /// </summary>
    public static TimeSpan Lost()
    {
        List<PendingAction> waiting;
        var wait = TimeSpan.Zero;
        lock (Sync)
        {
            if (_companionId is not null)
            {
                var quick = DateTimeOffset.UtcNow - _arrivedAt < QuickLoss;
                _quickLosses = quick ? _quickLosses + 1 : 0;
                if (quick)
                {
                    wait = TimeSpan.FromSeconds(Math.Min(60, 5 << Math.Min(_quickLosses - 1, 4)));
                    _retryAt = DateTimeOffset.UtcNow + wait;
                }
            }

            _companionId = null;
            _label = null;
            _current = null;
            waiting = [.. Pending];
            Pending.Clear();
        }

        foreach (var p in waiting)
        {
            p.SetResult(false);
        }

        return wait;
    }

    /// <summary>
    /// Avisa no log que o parceiro sumiu logo depois de chegar e quanto o próximo chamado espera — uma vez por sequência
    /// de sumiços rápidos (os seguintes só em Debug). <paramref name="wait"/> zero (o que <see cref="Lost"/> devolve
    /// quando ele não sumiu logo) = nada a avisar.
    /// </summary>
    public static void WarnQuickLoss(ScriptContext ctx, TimeSpan wait)
    {
        if (wait <= TimeSpan.Zero)
        {
            return;
        }

        int streak;
        lock (Sync)
        {
            streak = _quickLosses;
        }

        if (streak <= 1)
        {
            ctx.Log.Warn($"{Name} sumiu logo depois de chegar: não chamo outro na hora. Espero {wait.TotalSeconds:0} s (e o "
                         + "dobro a cada sumiço rápido seguido, até 1 min) — nada de acumular parceiros.");
        }
        else
        {
            ctx.Log.Debug($"{Name} sumiu logo de novo ({streak}ª vez seguida); o próximo chamado espera {wait.TotalSeconds:0} s.");
        }
    }

    /// <summary>Não tenta chamar de novo antes de <paramref name="delay"/>.</summary>
    public static void RetryLater(TimeSpan delay)
    {
        lock (Sync)
        {
            _retryAt = DateTimeOffset.UtcNow + delay;
        }
    }

    /// <summary>
    /// O jogador está morto (no Minecraft, a tela de morte: vida 0, "alive" falso, pose "dying")? Um jogo que não manda
    /// a vida (max_health 0) conta como vivo: na dúvida, o parceiro é chamado.
    /// </summary>
    public static bool IsDead(EntityState player) =>
        player.Pose == "dying" || (player.MaxHealth > 0 && (!player.Alive || player.Health <= 0));

    /// <summary>O dono morreu: verdadeiro só na primeira vez (para avisar uma vez, não a cada tentativa).</summary>
    public static bool OwnerDied()
    {
        lock (Sync)
        {
            var news = !_ownerDead;
            _ownerDead = true;
            return news;
        }
    }

    /// <summary>O dono está vivo: verdadeiro se ele estava morto (acabou de renascer).</summary>
    public static bool OwnerAlive()
    {
        lock (Sync)
        {
            var was = _ownerDead;
            _ownerDead = false;
            return was;
        }
    }

    /// <summary>Próximo modo na roda: seguir → coletar → ocioso → seguir.</summary>
    public static PartnerState NextChosenMode(PartnerState mode) => mode switch
    {
        PartnerState.Follow => PartnerState.Collect,
        PartnerState.Collect => PartnerState.Idle,
        _ => PartnerState.Follow,
    };

    /// <summary>Pede para o Principal mandar o parceiro seguir o dono de novo (outra ação tomou o lugar do "follow").</summary>
    public static void RequestFollow()
    {
        lock (Sync)
        {
            _followRequested = true;
        }
    }

    /// <summary>Havia um pedido de "seguir de novo"? (E limpa o pedido.)</summary>
    public static bool TakeFollowRequest()
    {
        lock (Sync)
        {
            var requested = _followRequested;
            _followRequested = false;
            return requested;
        }
    }

    /// <summary>O parceiro avistou um hostil (handler de perception.changed): o Principal dá prioridade a ele.</summary>
    public static void HintThreat(string entityId)
    {
        lock (Sync)
        {
            _threatHint = entityId;
            _threatHintAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Hostil avistado nos últimos 5 s (e limpa a dica), ou nulo.</summary>
    public static string? TakeThreatHint()
    {
        lock (Sync)
        {
            var hint = DateTimeOffset.UtcNow - _threatHintAt <= TimeSpan.FromSeconds(5) ? _threatHint : null;
            _threatHint = null;
            return hint;
        }
    }

    /// <summary>
    /// O companheiro é deste dono? No Minecraft e no mock, o dono vem em extra["owner"]. Num servidor, a lista de
    /// companheiros também traz os dos outros jogadores: esses nunca são tocados.
    /// </summary>
    public static bool BelongsTo(EntityState companion, string ownerId)
    {
        var owner = companion.Extra.TryGetValue("owner", out var value) ? value.AsString() : null;
        return string.IsNullOrEmpty(owner) || owner == ownerId;
    }

    /// <summary>O companheiro é invulnerável (extra["invulnerable"] no Minecraft)? Aí não precisa recuar.</summary>
    public static bool IsInvulnerable(EntityState companion) =>
        companion.Extra.TryGetValue("invulnerable", out var value) && value.AsBool() == true;

    /// <summary>Nome de exibição de um jogador (o ID, se o jogo não mandou nome).</summary>
    public static string PlayerName(EntityState player) =>
        string.IsNullOrWhiteSpace(player.Name) ? player.Id : player.Name.Trim();

    /// <summary>Nome do estado para o log.</summary>
    public static string Describe(PartnerState? state) => state switch
    {
        PartnerState.Follow => "seguir",
        PartnerState.Collect => "coletar e entregar",
        PartnerState.Idle => "ocioso",
        PartnerState.Defend => "defender o dono",
        PartnerState.Retreat => "recuar",
        _ => "chegando",
    };

    /// <summary>
    /// "O jogo não deixa agora", não "bug do script": capacidade ausente ou sem permissão no servidor
    /// (UNIMPLEMENTED, ex.: "sem permissão: companion") e lado desconectado ou limite atingido (UNAVAILABLE, ex.:
    /// "maxCompanionsPerPlayer").
    /// </summary>
    public static bool IsDegraded(ModBridgeException ex) =>
        ex is CapabilityMissingException or ModBridgeUnavailableException;

    /// <summary>Escreve o aviso só na primeira vez (por versão carregada).</summary>
    public static void WarnOnce(ScriptContext ctx, string key, string message)
    {
        lock (Sync)
        {
            if (!Warned.Add(key))
            {
                return;
            }
        }

        ctx.Log.Warn(message);
    }

    /// <summary>Começa a esperar o fim de uma ação do companheiro (chame ANTES de mandar o comando).</summary>
    public static PendingAction Expect(string companionId, string action)
    {
        var pending = new PendingAction(companionId, action);
        lock (Sync)
        {
            Pending.Add(pending);
        }

        return pending;
    }

    /// <summary>Chamado pelo handler de companion.action_finished: acorda quem está esperando.</summary>
    public static void Complete(string companionId, string action, bool success)
    {
        List<PendingAction> done;
        lock (Sync)
        {
            done = Pending.Where(p => p.CompanionId == companionId && p.ActionName == action).ToList();
            foreach (var p in done)
            {
                Pending.Remove(p);
            }
        }

        foreach (var p in done)
        {
            p.SetResult(success);
        }
    }

    internal static void Forget(PendingAction pending)
    {
        lock (Sync)
        {
            Pending.Remove(pending);
        }
    }
}

/// <summary>Espera pelo fim de uma ação do companheiro (ver <see cref="Partner.Expect"/>).</summary>
public sealed class PendingAction : IDisposable
{
    private readonly TaskCompletionSource<bool> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal PendingAction(string companionId, string actionName)
    {
        CompanionId = companionId;
        ActionName = actionName;
    }

    public string CompanionId { get; }

    public string ActionName { get; }

    /// <summary>O jogo já avisou o fim?</summary>
    public bool IsDone => _done.Task.IsCompleted;

    /// <summary>Terminou e deu certo?</summary>
    public bool Succeeded => _done.Task.IsCompletedSuccessfully && _done.Task.Result;

    /// <summary>Espera o jogo avisar o fim. Verdadeiro se deu certo; falso se falhou ou o tempo acabou.</summary>
    public async Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            return await _done.Task.WaitAsync(timeout, ct);
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    public void Dispose() => Partner.Forget(this);

    internal void SetResult(bool success) => _done.TrySetResult(success);
}
