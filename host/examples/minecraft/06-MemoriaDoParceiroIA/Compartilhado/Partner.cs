// Partner — estado compartilhado do "player 2" (o que vale só enquanto o projeto roda), nomes das ações e a espera
// pelo fim das ações do companheiro. O que precisa durar entre sessões e mundos fica na MEMÓRIA (PartnerMemory.cs).
//
// Quem escreve aqui:
// - Acoes/Assincronas/SummonPartner.cs: reencontra ou chama o parceiro (Assign) e guarda o dono (UpdateOwner);
// - Compartilhado/PartnerNames.cs: o nome próprio (SetName, vindo da memória global ou do "!nome") e o rótulo em cima
//   dele (Label);
// - Acoes/Sincronas/CycleMode.cs e Acoes/Assincronas/GoToPlace.cs: o modo escolhido (ChosenMode, Destination);
// - Principal/PartnerBrain.cs: o que o parceiro está fazendo agora (Current), o dono, o dia do jogo e os nomes;
// - Compartilhado/PartnerGear.cs: o último inventário lido (Gear — arma, ferramentas, mochila);
// - os handlers de evento: fim das ações (Complete), hostil avistado (HintThreat), parceiro caiu (Lost).
// Cada componente roda na sua fila (e as ações em segundo plano), por isso tudo usa lock.
//
// O guarda contra "parceiros acumulados": com o dono MORTO (a tela de morte do Minecraft), o "chamar-parceiro" não
// chama ninguém (IsDead + OwnerDied: avisa uma vez e espera ele renascer); e um parceiro que some LOGO depois de chegar
// (Lost, menos de 3 s) faz o próximo chamado esperar cada vez mais (5 s, 10 s, 20 s... até 1 min). E, desde o
// protocolo 1.6, o parceiro com a vida em 0 DESLIGA em vez de morrer: continua sendo o mesmo (PoweredOff) — ninguém
// chama outro e o cérebro não manda nada até ele religar.
//
// Campos estáticos zeram a cada hot reload. O que precisa durar até o fim da execução fica no ctx.State (ID do
// parceiro, modo escolhido, quando cada jogador foi visto); o que precisa durar para sempre fica na memória.
//
// Esperar o fim de uma ação do companheiro: os comandos (pegar, entregar, andar até...) são aceitos na hora, mas
// terminam depois — o jogo avisa com "companion.action_finished". Quem espera registra ANTES de mandar:
//
//     using var pickUp = Partner.Expect(id, "pick_up");    // 1. começa a esperar
//     await companions.PickUpAsync(id, ct: ct);           // 2. manda o comando
//     var ok = await pickUp.WaitAsync(timeout, ct);        // 3. espera o evento (ou o tempo acabar)
//     var dados = pickUp.Finished;                         // 4. o evento, com os dados (ex.: o que a mineração rendeu)
//
// "Tarefas" (Errands): minerar, pegar um item e entregar um item são pedidos do dono que rodam POR CIMA do modo
// escolhido. Enquanto uma delas roda, o cérebro não manda o parceiro seguir nem coletar (o comando novo do jogo
// substituiria a tarefa); no fim, o handler de companion.action_finished pede para seguir de novo.

/// <summary>
/// Estados do parceiro. Seguir, coletar, ocioso e ir até um lugar são escolhidos; defender, recuar e "ficar perto sem
/// arma" (Cover: hostil perto do dono, mas ele não carrega arma) são automáticos.
/// </summary>
public enum PartnerState
{
    Follow,
    Collect,
    Idle,
    GoTo,
    Defend,
    Retreat,
    Cover,
}

public static class Partner
{
    /// <summary>
    /// A CHAVE da memória dele (ctx.Memory("Parceiro")): não muda quando ele troca de nome próprio — assim ele não
    /// esquece nada. Também é como ele é chamado antes de ganhar um nome, e o nome fixo da versão antiga do exemplo.
    /// </summary>
    public const string MemoryName = "Parceiro";

    public const string SummonAction = "chamar-parceiro";
    public const string CollectAction = "coletar-entregar";
    public const string DefendAction = "defender";
    public const string GoToAction = "ir-ate-lugar";
    public const string CycleAction = "trocar-modo";
    public const string MarkAction = "marcar-lugar";
    public const string RecallAction = "lembrar";
    public const string MineAction = "minerar";
    public const string PickUpAction = "pegar-item";
    public const string HandOverAction = "entregar-item";

    /// <summary>As tarefas pedidas pelo dono que rodam por cima do modo (o cérebro não as atropela).</summary>
    public static readonly string[] Errands = [MineAction, PickUpAction, HandOverAction];

    /// <summary>Raio (m) ao redor do DONO em que um hostil vira ameaça.</summary>
    public const double DefendRadius = 10;

    /// <summary>Abaixo desta fração de vida, o parceiro recua.</summary>
    public const double RetreatHealth = 0.35;

    /// <summary>Só volta ao normal depois de recuperar esta fração de vida.</summary>
    public const double RecoverHealth = 0.7;

    /// <summary>Raio (m) ao redor do parceiro em que ele procura itens.</summary>
    public const double CollectRadius = 12;

    /// <summary>Raio (m) ao redor do parceiro em que ele "encontra" outro jogador (o dono conta sempre).</summary>
    public const double MeetRadius = 12;

    /// <summary>Sem arma e com um hostil perto do dono: avisa no máximo uma vez a cada tanto.</summary>
    public static readonly TimeSpan UnarmedWarnEvery = TimeSpan.FromSeconds(60);

    /// <summary>Um jogador que ficou longe por mais que isto é cumprimentado de novo ao voltar.</summary>
    public static readonly TimeSpan ReencounterAfter = TimeSpan.FromMinutes(2);

    /// <summary>Ao PARAR o projeto, o parceiro vai embora (numa recarga ele sempre fica). False = fica no mundo.</summary>
    public static readonly bool DismissOnStop = true;

    /// <summary>Um parceiro que some antes disto depois de chegar "sumiu logo": o próximo chamado espera (ver <see cref="Lost"/>).</summary>
    public static readonly TimeSpan QuickLoss = TimeSpan.FromSeconds(3);

    private static readonly object Sync = new();
    private static readonly List<PendingAction> Pending = [];
    private static readonly HashSet<string> Warned = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Sighted = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> Reports = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Abandoned = new(StringComparer.Ordinal);
    private static string? _companionId;
    private static string? _ownerId;
    private static string? _ownerName;
    private static string? _name;
    private static string? _label;
    private static Vec3? _ownerPosition;
    private static long? _gameDay;
    private static PartnerState _chosen = PartnerState.Follow;
    private static PartnerState? _current;
    private static string? _destination;
    private static InventoryState? _gear;
    private static bool _followRequested;
    private static string? _threatHint;
    private static DateTimeOffset _threatHintAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _retryAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _arrivedAt = DateTimeOffset.MinValue;
    private static int _quickLosses;
    private static bool _ownerDead;
    private static int _playerCount;
    private static bool _poweredOff;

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

    /// <summary>Nome do dono no jogo (nulo = ainda não leu).</summary>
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

    /// <summary>Nome próprio do parceiro ("Nova", fato global "nome" da memória); "Parceiro" enquanto não tem um.</summary>
    public static string Name
    {
        get
        {
            lock (Sync)
            {
                return _name ?? MemoryName;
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

    /// <summary>Última posição conhecida do dono (o cérebro atualiza a cada 0,4 s).</summary>
    public static Vec3? OwnerPosition
    {
        get
        {
            lock (Sync)
            {
                return _ownerPosition;
            }
        }
    }

    /// <summary>Dia do jogo (1 = o primeiro dia do mundo; nulo = sem world.query).</summary>
    public static long? GameDay
    {
        get
        {
            lock (Sync)
            {
                return _gameDay;
            }
        }

        set
        {
            lock (Sync)
            {
                _gameDay = value;
            }
        }
    }

    /// <summary>Modo escolhido (seguir, coletar, ocioso ou ir até um lugar).</summary>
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
                // Defender, recuar e ficar perto (sem arma) são automáticos: não podem ser "escolhidos".
                var automatic = value is PartnerState.Defend or PartnerState.Retreat or PartnerState.Cover;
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

    /// <summary>Lugar marcado para onde o parceiro vai no modo "ir até" (nome do lugar, ex.: "casa").</summary>
    public static string? Destination
    {
        get
        {
            lock (Sync)
            {
                return _destination;
            }
        }

        set
        {
            lock (Sync)
            {
                _destination = value;
            }
        }
    }

    /// <summary>
    /// O último inventário lido do parceiro (companion.inventory; nulo = ainda não leu, ou o jogo não tem). Quem lê e
    /// grava é o PartnerGear.RefreshAsync.
    /// </summary>
    public static InventoryState? Gear
    {
        get
        {
            lock (Sync)
            {
                return _gear;
            }
        }

        set
        {
            lock (Sync)
            {
                _gear = value;
            }
        }
    }

    /// <summary>Ele carrega uma arma? Sem o inventário (jogo sem companion.inventory, ou antes de ler), conta que sim.</summary>
    public static bool Armed => Gear is not { } gear || PartnerGear.HasWeapon(gear);

    /// <summary>
    /// Quantos jogadores há no mundo (o Principal lê a lista a cada 5 s; 0 = ainda não leu). Na versão com IA, sozinho no
    /// mundo, todo chat do dono é com o parceiro; com mais gente, o dono também o chama pelo nome.
    /// </summary>
    public static int PlayerCount
    {
        get
        {
            lock (Sync)
            {
                return _playerCount;
            }
        }

        set
        {
            lock (Sync)
            {
                _playerCount = value;
            }
        }
    }

    /// <summary>Os nomes dos jogadores vistos nesta execução (o reconhecedor de ordens acha o "Ana" de "dá os itens pra Ana" aqui).</summary>
    public static IReadOnlyList<string> PlayerNames
    {
        get
        {
            lock (Sync)
            {
                return [.. Names.Values];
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
    public static void Assign(string companionId, string ownerId, string? label)
    {
        lock (Sync)
        {
            _companionId = companionId;
            _ownerId = ownerId;
            _label = label;
            _current = null;
            _followRequested = true;
            _arrivedAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>O nome próprio (o da memória global, ou um novo do "!nome" / da ferramenta mudar_nome).</summary>
    public static void SetName(string name)
    {
        lock (Sync)
        {
            _name = name;
        }
    }

    /// <summary>Guarda o nome e a posição do dono (e o nome no cache de nomes).</summary>
    public static void UpdateOwner(EntityState owner)
    {
        var name = PlayerName(owner);
        lock (Sync)
        {
            _ownerName = name;
            _ownerPosition = owner.Position;
            if (!string.IsNullOrEmpty(owner.Id))
            {
                Names[owner.Id] = name;
            }
        }
    }

    /// <summary>Guarda o nome de um jogador (o cérebro lê a lista de jogadores a cada 5 s).</summary>
    public static void RememberName(string playerId, string name)
    {
        if (string.IsNullOrEmpty(playerId) || string.IsNullOrEmpty(name))
        {
            return;
        }

        lock (Sync)
        {
            Names[playerId] = name;
        }
    }

    /// <summary>Nome de um jogador conhecido nesta execução (nulo = nunca visto na lista de jogadores).</summary>
    public static string? NameOf(string playerId)
    {
        lock (Sync)
        {
            return Names.TryGetValue(playerId, out var name) ? name : null;
        }
    }

    /// <summary>
    /// Um jogador pelo nome ou ID ("Ana", "ana", o ID; vazio, "eu", "mim" ou "dono" = o dono): o cache de nomes e,
    /// se preciso, a lista de jogadores (player.query). Nulo = não achou.
    /// </summary>
    public static async Task<(string Id, string Name)?> FindPlayerAsync(ScriptContext ctx, string? who, CancellationToken ct)
    {
        var wanted = (who ?? string.Empty).Trim().Trim('"', '\'', '@').Trim();
        var plain = PartnerGear.Plain(wanted);
        var ownerId = OwnerId;
        var ownerName = OwnerName;
        var isOwner = plain.Length == 0
                      || plain is "eu" or "mim" or "me" or "dono"
                      || (ownerId is not null && wanted == ownerId)
                      || (ownerName is not null && PartnerGear.Plain(ownerName) == plain);
        if (isOwner)
        {
            return ownerId is null ? null : (ownerId, ownerName ?? ownerId);
        }

        lock (Sync)
        {
            foreach (var (playerId, name) in Names)
            {
                if (playerId == wanted || PartnerGear.Plain(name) == plain)
                {
                    return (playerId, name);
                }
            }
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            return null;
        }

        foreach (var player in await ctx.Session.Player.GetPlayersAsync(ct))
        {
            var name = PlayerName(player);
            if (player.Id == wanted || PartnerGear.Plain(name) == plain)
            {
                RememberName(player.Id, name);
                return (player.Id, name);
            }
        }

        return null;
    }

    /// <summary>
    /// Uma tarefa deixa o resultado para quem pediu (a ferramenta da IA espera a ação e lê com <see cref="TakeReport"/>).
    /// Devolve se alguém ainda espera: falso com <paramref name="requestId"/> vazio (pedido do chat) ou se quem pediu
    /// desistiu de esperar (<see cref="StopWaiting"/>) — aí a própria tarefa fala o resultado.
    /// <paramref name="onlyIfMissing"/> = não sobrescreve um resultado já deixado.
    /// </summary>
    public static bool Report(string? requestId, string text, bool onlyIfMissing = false)
    {
        if (string.IsNullOrEmpty(requestId))
        {
            return false;
        }

        lock (Sync)
        {
            if (Abandoned.Contains(requestId))
            {
                return false;
            }

            if (onlyIfMissing && Reports.ContainsKey(requestId))
            {
                return true;
            }

            if (Reports.Count > 32)
            {
                Reports.Clear(); // resultados que ninguém leu
            }

            Reports[requestId] = text;
            return true;
        }
    }

    /// <summary>O resultado deixado por uma tarefa (e o apaga), ou nulo.</summary>
    public static string? TakeReport(string requestId)
    {
        lock (Sync)
        {
            return Reports.Remove(requestId, out var text) ? text : null;
        }
    }

    /// <summary>Quem pediu não vai mais esperar o resultado (a tarefa continua e fala o resultado ela mesma).</summary>
    public static void StopWaiting(string requestId)
    {
        lock (Sync)
        {
            Reports.Remove(requestId);
            if (Abandoned.Count > 32)
            {
                Abandoned.Clear();
            }

            Abandoned.Add(requestId);
        }
    }

    /// <summary>Nome de exibição de um jogador (o ID, se o jogo não mandou nome).</summary>
    public static string PlayerName(EntityState player) =>
        string.IsNullOrWhiteSpace(player.Name) ? player.Id : player.Name.Trim();

    /// <summary>Primeira vez que o parceiro vê esta entidade nesta execução? (Para não lembrar o mesmo zumbi duas vezes.)</summary>
    public static bool FirstSighting(string entityId)
    {
        lock (Sync)
        {
            return Sighted.Add(entityId);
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
            _gear = null; // um parceiro novo chega sem nada
            _poweredOff = false;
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
    /// Desligado (protocolo 1.6: com a vida em 0 ele não morre nem some — DESLIGA, sentado e apagado, até religar com um
    /// minério ou sozinho)? Enquanto sim, ninguém chama outro parceiro nem manda ações.
    /// </summary>
    public static bool PoweredOff
    {
        get
        {
            lock (Sync)
            {
                return _poweredOff;
            }
        }
    }

    /// <summary>O estado do jogo diz que ele está desligado (extra["powered"] falso ou pose "shutdown")?</summary>
    public static bool IsShutDown(EntityState companion) =>
        companion.Pose == "shutdown"
        || (companion.Extra.TryGetValue("powered", out var powered) && powered.AsBool() == false);

    /// <summary>
    /// Atualiza "desligado" pelo estado do jogo: 1 = acabou de desligar, -1 = acabou de religar (o Principal entra de
    /// novo no modo escolhido), 0 = nada mudou.
    /// </summary>
    public static int UpdatePower(EntityState companion)
    {
        var off = IsShutDown(companion);
        lock (Sync)
        {
            if (off == _poweredOff)
            {
                return 0;
            }

            _poweredOff = off;
            _current = null;
            _followRequested = !off;
            return off ? 1 : -1;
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

    /// <summary>Próximo modo na roda: seguir → coletar → ocioso → seguir (de "ir até um lugar", volta a seguir).</summary>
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

    /// <summary>Nome do estado para o log.</summary>
    public static string Describe(PartnerState? state) => state switch
    {
        PartnerState.Follow => "seguir",
        PartnerState.Collect => "coletar e entregar",
        PartnerState.Idle => "ocioso",
        PartnerState.GoTo => Destination is { } place ? $"ir até \"{place}\"" : "ir até um lugar",
        PartnerState.Defend => "defender o dono",
        PartnerState.Retreat => "recuar",
        PartnerState.Cover => "ficar perto do dono (sem arma)",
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

    /// <summary>
    /// Chamado pelo handler de companion.action_finished: acorda quem está esperando (com o evento, para quem precisa
    /// dos dados — a mineração lê "mined", "items", "reason" e "needed").
    /// </summary>
    public static void Complete(string companionId, string action, bool success, GameEvent? finished = null)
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
            p.SetResult(success, finished);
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
    private readonly object _gate = new();
    private GameEvent? _finished;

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

    /// <summary>O evento companion.action_finished que encerrou a espera (nulo = ainda não, tempo esgotado ou o parceiro sumiu).</summary>
    public GameEvent? Finished
    {
        get
        {
            lock (_gate)
            {
                return _finished;
            }
        }
    }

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

    internal void SetResult(bool success, GameEvent? finished = null)
    {
        lock (_gate)
        {
            if (_done.Task.IsCompleted)
            {
                return;
            }

            _finished = finished;
        }

        _done.TrySetResult(success);
    }
}
