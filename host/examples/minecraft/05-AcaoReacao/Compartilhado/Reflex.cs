// Reflex — estado compartilhado dos reflexos, nomes das ações/comandos, os números do combate e as chamadas
// "seguras" ao jogo.
//
// Quem escreve aqui:
// - Principal/Reflexes.cs: vida, ameaça mais próxima, inventário (a cada 1 s), dia/noite, companheiro;
// - as ações que mexem na mão (equipar, atirar, comer): o inventário de novo logo depois de cada troca de slot;
// - Acoes/Sincronas/ToggleBuilder.cs: modo construtor;
// - Eventos/entity.damaged/OnHurt.cs: quem bateu por último e quando o jogador levou dano;
// - Acoes/Sincronas/CallBackup.cs: o alvo atual do companheiro.
// Cada componente roda na sua fila (e as ações assíncronas em segundo plano), por isso tudo usa lock.
//
// AS MÃOS são um recurso só: golpear, erguer o escudo, atirar, comer e trocar de item disputam o mesmo slot da barra
// e o mesmo botão de "usar". Quem vai usá-las pega o "uso das mãos" com um prazo (HandsLease); enquanto ele vale,
// os outros esperam ou desistem. Ação SÍNCRONA não pode esperar: se as mãos estão ocupadas, desiste na hora
// (TryTakeHands) e o prazo vence sozinho. Ação ASSÍNCRONA pode esperar um pouco (TakeHandsAsync) e devolve as mãos
// ao terminar (using) — também quando é cancelada.
//
// O que está na mão vem do jogo (player.inventory, protocolo 1.3): Inventory guarda a última leitura, e quem troca
// de slot lê de novo na hora (SwitchToSlotAsync). Sem player.inventory/player.equip (jogo antigo ou outro jogo), o
// combate volta ao de antes: golpes com o que estiver na mão e comida na mão secundária.
//
// As chamadas "seguras" (…Async no fim do arquivo) servem para ctx.Fire nas ações síncronas e no Principal: um "não"
// do jogo vira log, não erro de script.
//
// Números do Minecraft: golpe alcança ~3 m (o servidor aceita um pouco mais); espada "carregada" em ~0,625 s — e a
// recarga recomeça quando o item da mão muda; arco carregado em 1 s (20 ticks); comer leva 1,6 s (32 ticks); o
// escudo protege ~0,25 s depois de erguido e só pela frente; fome de 0 a 20; um dia = 24 000 ticks = 20 min,
// 0 = amanhecer (6h), noite de ~13 000 a ~23 000 ticks.

public static class Reflex
{
    // ------------------------------------------------------------------ ações do projeto
    public const string StrikeAction = "atacar";
    public const string BackupAction = "chamar-reforco";
    public const string BuilderAction = "modo-construtor";
    public const string EquipAction = "equipar";
    public const string ShootAction = "atirar";
    public const string ShieldAction = "erguer-escudo";
    public const string DodgeAction = "esquivar";
    public const string EatAction = "comer";
    public const string AnnounceAction = "anunciar";

    // ------------------------------------------------------------------ armas (argumento "arma" de "equipar")
    public const string Sword = "espada";
    public const string Bow = "arco";

    // ------------------------------------------------------------------ comandos no chat
    public const string BuilderCommand = "!construir";
    public const string DawnCommand = "!amanhecer";
    public const string StatusCommand = "!status";

    // ------------------------------------------------------------------ distâncias (m)

    /// <summary>Até 4 m: espada na mão principal + escudo na secundária; golpe quando a recarga deixa.</summary>
    public const double MeleeRange = 4.0;

    /// <summary>De 8 m para lá, com arco e flechas: arco. Entre 4 e 8 m: espada na mão e aproxima.</summary>
    public const double BowRange = 8.0;

    /// <summary>Até onde os reflexos enfrentam hostis de dia...</summary>
    public const double GuardRadius = 16;

    /// <summary>... e à noite (mais atentos).</summary>
    public const double NightGuardRadius = 20;

    /// <summary>Comer por fome só sem nenhum hostil a 16 m.</summary>
    public const double SafeToEatRadius = 16;

    /// <summary>Comer com a vida baixa: basta ninguém a menos de 8 m (fora da faixa da briga).</summary>
    public const double LowHealthEatRadius = 8;

    // ------------------------------------------------------------------ fome e vida

    /// <summary>Come com a fome em 14 ou menos...</summary>
    public const double HungryAt = 14;

    /// <summary>... numa barra de 20 (a do Minecraft; num jogo com outra escala, vale a mesma proporção).</summary>
    public const double FoodScale = 20;

    /// <summary>Vida baixa (fração): come mesmo sem fome forte, se a fome não estiver cheia.</summary>
    public const double LowHealth = 0.4;

    /// <summary>Comer por fome só sem levar dano há 5 s.</summary>
    public static readonly TimeSpan CalmAfterHit = TimeSpan.FromSeconds(5);

    // ------------------------------------------------------------------ tempos do combate

    /// <summary>Recarga da espada (o golpe só tira o dano cheio depois dela).</summary>
    public static readonly TimeSpan AttackCooldown = TimeSpan.FromMilliseconds(650);

    /// <summary>Escudo erguido depois de cada golpe: baixa 150 ms antes da recarga terminar, para o próximo golpe.</summary>
    public static readonly TimeSpan GuardBetweenStrikes = AttackCooldown - TimeSpan.FromMilliseconds(150);

    /// <summary>Giro rápido até o alvo antes do golpe (mira suave curta).</summary>
    public static readonly TimeSpan StrikeAim = TimeSpan.FromMilliseconds(80);

    /// <summary>Quanto tempo puxar o arco (carga total em 1 s; um pouco de folga).</summary>
    public static readonly TimeSpan BowDraw = TimeSpan.FromMilliseconds(1100);

    /// <summary>Quanto antes de soltar a flecha re-mirar (o alvo andou durante a puxada)...</summary>
    public static readonly TimeSpan BowReaimBefore = TimeSpan.FromMilliseconds(300);

    /// <summary>... e em quanto tempo girar nessa re-mira.</summary>
    public static readonly TimeSpan BowReaim = TimeSpan.FromMilliseconds(150);

    /// <summary>Intervalo mínimo entre um tiro e o próximo.</summary>
    public static readonly TimeSpan ShotInterval = TimeSpan.FromMilliseconds(1500);

    /// <summary>Mira no corpo do alvo: 1 m acima dos pés...</summary>
    public const double BowAimHeight = 1.0;

    /// <summary>... mais 5 cm por metro de distância, para compensar a queda da flecha (a 16 m: 0,8 m acima).</summary>
    public const double ArrowLiftPerMeter = 0.05;

    /// <summary>Escudo erguido contra um atirador ou depois de levar um golpe.</summary>
    public static readonly TimeSpan ShieldHold = TimeSpan.FromMilliseconds(1200);

    /// <summary>Giro até a ameaça antes de erguer o escudo (ele só protege pela frente).</summary>
    public static readonly TimeSpan ShieldAim = TimeSpan.FromMilliseconds(120);

    /// <summary>Segurar "usar" para comer (comer leva 1,6 s; um pouco de folga).</summary>
    public static readonly TimeSpan EatHold = TimeSpan.FromMilliseconds(1800);

    /// <summary>Cada passo de aproximação (renovado a cada 250 ms pelo Principal enquanto o alvo está entre 4 e 8 m).</summary>
    public static readonly TimeSpan ApproachStep = TimeSpan.FromMilliseconds(400);

    /// <summary>Giro até o alvo antes de cada passo de aproximação.</summary>
    public static readonly TimeSpan ApproachAim = TimeSpan.FromMilliseconds(120);

    /// <summary>Espera depois de trocar as mãos (no Minecraft quem troca é o servidor; o inventário volta depois).</summary>
    public static readonly TimeSpan SwapSettle = TimeSpan.FromMilliseconds(300);

    /// <summary>Quanto uma ação assíncrona espera as mãos ficarem livres antes de desistir.</summary>
    public static readonly TimeSpan HandsWait = TimeSpan.FromMilliseconds(400);

    // ------------------------------------------------------------------ dia e noite
    public const double NightStarts = 13000.0 / 24000;
    public const double NightEnds = 23000.0 / 24000;
    public const long MinecraftDayMs = 1_200_000;

    private static readonly object Sync = new();
    private static readonly HashSet<string> Warned = new(StringComparer.Ordinal);

    // Mobs que atiram de longe (com arco ou besta) no Minecraft.
    private static readonly HashSet<string> ArcherTypes = new(StringComparer.Ordinal)
    {
        "minecraft:skeleton",
        "minecraft:stray",
        "minecraft:bogged",
        "minecraft:pillager",
    };

    private static string? _playerId;
    private static string? _companionId;
    private static string? _backupTarget;
    private static string? _attackerId;
    private static DateTimeOffset _attackedAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _hurtAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _lastStrike = DateTimeOffset.MinValue;
    private static DateTimeOffset _lastSwitch = DateTimeOffset.MinValue;
    private static DateTimeOffset _lastShot = DateTimeOffset.MinValue;
    private static bool _builder;
    private static bool _night;
    private static double _lastHealth = 1.0;
    private static double _nearestThreat = double.PositiveInfinity;
    private static InventoryState? _inventory;
    private static string? _equipping;
    private static bool _shieldSetupDone;
    private static HandsLease? _hands;

    public static string? PlayerId
    {
        get { lock (Sync) { return _playerId; } }
        set { lock (Sync) { _playerId = value; } }
    }

    /// <summary>Companheiro do jogador (de outro projeto, como o 04-SegundoPlayer), ou nulo.</summary>
    public static string? CompanionId
    {
        get { lock (Sync) { return _companionId; } }
        set { lock (Sync) { _companionId = value; _backupTarget = value is null ? null : _backupTarget; } }
    }

    /// <summary>Modo construtor: combate automático, esquiva e reforço pausados.</summary>
    public static bool BuilderMode
    {
        get { lock (Sync) { return _builder; } }
        set { lock (Sync) { _builder = value; } }
    }

    public static bool IsNight
    {
        get { lock (Sync) { return _night; } }
        set { lock (Sync) { _night = value; } }
    }

    /// <summary>Última vida lida do jogador (fração de 0 a 1).</summary>
    public static double LastHealth
    {
        get { lock (Sync) { return _lastHealth; } }
        set { lock (Sync) { _lastHealth = value; } }
    }

    /// <summary>Distância (m) da ameaça mais próxima (infinito = nenhuma).</summary>
    public static double NearestThreat
    {
        get { lock (Sync) { return _nearestThreat; } }
        set { lock (Sync) { _nearestThreat = value; } }
    }

    /// <summary>
    /// Última leitura do inventário: barra 1–9, as duas mãos, fome. Nulo sem player.inventory (ou se a leitura
    /// falhou) — aí o combate é o de antes.
    /// </summary>
    public static InventoryState? Inventory
    {
        get { lock (Sync) { return _inventory; } }
        set { lock (Sync) { _inventory = value; } }
    }

    /// <summary>A arma que a ação "equipar" está pondo na mão agora ("espada"/"arco"), ou nulo.</summary>
    public static string? Equipping
    {
        get { lock (Sync) { return _equipping; } }
        set { lock (Sync) { _equipping = value; } }
    }

    /// <summary>
    /// O escudo já foi da barra para a mão secundária (ou já tentamos) nesta sessão. Uma vez só: se você tirar o
    /// escudo de lá depois, ele fica onde você pôs.
    /// </summary>
    public static bool ShieldSetupDone
    {
        get { lock (Sync) { return _shieldSetupDone; } }
        set { lock (Sync) { _shieldSetupDone = value; } }
    }

    /// <summary>A troca para <paramref name="weapon"/> terminou (só limpa se ninguém pediu outra arma no meio).</summary>
    public static void DoneEquipping(string weapon)
    {
        lock (Sync)
        {
            if (_equipping == weapon)
            {
                _equipping = null;
            }
        }
    }

    /// <summary>Um NPC bateu no jogador: vira ameaça por alguns segundos, mesmo sem o marcador "hostile".</summary>
    public static void RememberAttacker(string attackerId)
    {
        lock (Sync)
        {
            _attackerId = attackerId;
            _attackedAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Quem bateu nos últimos <paramref name="window"/>, ou nulo.</summary>
    public static string? RecentAttacker(TimeSpan window)
    {
        lock (Sync)
        {
            return DateTimeOffset.UtcNow - _attackedAt <= window ? _attackerId : null;
        }
    }

    /// <summary>O jogador levou dano agora (de qualquer coisa: mob, queda, fogo).</summary>
    public static void MarkHurt()
    {
        lock (Sync)
        {
            _hurtAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Calmo para comer por fome: nenhum hostil a 16 m e sem levar dano há 5 s.</summary>
    public static bool IsCalm
    {
        get
        {
            lock (Sync)
            {
                return _nearestThreat > SafeToEatRadius && DateTimeOffset.UtcNow - _hurtAt >= CalmAfterHit;
            }
        }
    }

    /// <summary>Um golpe acabou de sair.</summary>
    public static void MarkStrike()
    {
        lock (Sync)
        {
            _lastStrike = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>O item da mão principal mudou (no Minecraft, a recarga do golpe recomeça).</summary>
    public static void MarkSwitch()
    {
        lock (Sync)
        {
            _lastSwitch = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>A espada recarregou (desde o último golpe e desde a última troca de item)?</summary>
    public static bool StrikeReady
    {
        get
        {
            lock (Sync)
            {
                var since = _lastStrike > _lastSwitch ? _lastStrike : _lastSwitch;
                return DateTimeOffset.UtcNow - since >= AttackCooldown;
            }
        }
    }

    /// <summary>Um tiro acabou (ou foi tentado).</summary>
    public static void MarkShot()
    {
        lock (Sync)
        {
            _lastShot = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Já passou o intervalo entre tiros?</summary>
    public static bool ShotReady
    {
        get { lock (Sync) { return DateTimeOffset.UtcNow - _lastShot >= ShotInterval; } }
    }

    /// <summary>Marca o alvo do companheiro. Falso se já era esse (não precisa mandar de novo).</summary>
    public static bool TrySetBackupTarget(string targetId)
    {
        lock (Sync)
        {
            if (_backupTarget == targetId)
            {
                return false;
            }

            _backupTarget = targetId;
            return true;
        }
    }

    public static void ClearBackupTarget()
    {
        lock (Sync)
        {
            _backupTarget = null;
        }
    }

    // ------------------------------------------------------------------ as mãos

    /// <summary>Quem está com as mãos agora (o nome da ação), ou nulo se estão livres.</summary>
    public static string? HandsBusyWith
    {
        get
        {
            lock (Sync)
            {
                return _hands is { } current && DateTimeOffset.UtcNow < current.Until ? current.User : null;
            }
        }
    }

    /// <summary>
    /// Pega as mãos se estiverem livres, SEM esperar, por no máximo <paramref name="maxTime"/> (o prazo vence
    /// sozinho). Nulo se alguém está com elas. Para ações síncronas.
    /// </summary>
    public static HandsLease? TryTakeHands(string user, TimeSpan maxTime)
    {
        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (_hands is { } current && now < current.Until)
            {
                return null;
            }

            _hands = new HandsLease(user, now + maxTime);
            return _hands;
        }
    }

    /// <summary>
    /// Espera até <see cref="HandsWait"/> as mãos ficarem livres e pega (para ações assíncronas; devolva com
    /// using). Nulo se continuaram ocupadas.
    /// </summary>
    public static async Task<HandsLease?> TakeHandsAsync(string user, TimeSpan maxTime, CancellationToken ct)
    {
        var giveUpAt = DateTimeOffset.UtcNow + HandsWait;
        while (true)
        {
            var lease = TryTakeHands(user, maxTime);
            if (lease is not null || DateTimeOffset.UtcNow >= giveUpAt)
            {
                return lease;
            }

            await Task.Delay(50, ct);
        }
    }

    /// <summary>Esquece quem estava com as mãos (a sessão caiu).</summary>
    public static void ResetHands()
    {
        lock (Sync)
        {
            _hands = null;
        }
    }

    /// <summary>O uso das mãos por uma ação. Dispose (fim do using) devolve; se ninguém devolver, vence no prazo.</summary>
    public sealed class HandsLease : IDisposable
    {
        internal HandsLease(string user, DateTimeOffset until)
        {
            User = user;
            Until = until;
        }

        /// <summary>Quem está com as mãos (nome da ação).</summary>
        public string User { get; }

        /// <summary>Até quando, no máximo.</summary>
        public DateTimeOffset Until { get; }

        public void Dispose()
        {
            lock (Sync)
            {
                if (ReferenceEquals(_hands, this))
                {
                    _hands = null; // só devolve se ainda for o dono (o prazo pode ter vencido e outro ter pegado)
                }
            }
        }
    }

    // ------------------------------------------------------------------ inventário (protocolo 1.3)

    /// <summary>A sessão sabe ler a barra/mãos (player.inventory) e trocar o item da mão (player.equip)?</summary>
    public static bool HasKit(ScriptContext ctx) =>
        ctx.Session.Capabilities.Has(CapabilityNames.PlayerInventory)
        && ctx.Session.Capabilities.Has(CapabilityNames.PlayerEquip);

    /// <summary>A mão principal tem um item da categoria (ItemKinds)?</summary>
    public static bool IsHolding(InventoryState inv, string kind) => inv.MainHand is { } main && main.Is(kind);

    /// <summary>Dá para erguer o escudo agora: inventário lido, player.use_item e o escudo na mão secundária.</summary>
    public static bool CanBlock(ScriptContext ctx) =>
        HasKit(ctx)
        && ctx.Session.Capabilities.Has(CapabilityNames.PlayerUseItem)
        && Inventory is { } inv
        && inv.OffHand is { } off
        && off.Is(ItemKinds.Shield);

    /// <summary>Dá para atirar: player.use_item, arco na barra e flechas em algum lugar (barra, mãos ou mochila).</summary>
    public static bool CanShoot(ScriptContext ctx, InventoryState inv) =>
        ctx.Session.Capabilities.Has(CapabilityNames.PlayerUseItem)
        && inv.FindInHotbar(ItemKinds.Bow) is not null
        && inv.Has(ItemKinds.Arrow);

    /// <summary>Primeiro combate com o escudo na barra (e não na mão secundária): falta levá-lo para lá.</summary>
    public static bool ShieldSetupPending(InventoryState inv) =>
        !ShieldSetupDone
        && !(inv.OffHand is { } off && off.Is(ItemKinds.Shield))
        && inv.FindInHotbar(ItemKinds.Shield) is not null;

    /// <summary>Fome em 14 de 20 ou menos (na escala do jogo: food/max_food ≤ 14/20)?</summary>
    public static bool IsHungry(InventoryState inv) =>
        inv.HasHunger && inv.Food * FoodScale <= HungryAt * inv.MaxFood;

    /// <summary>Tem o que comer sem abrir o inventário: comida na barra ou na mão secundária.</summary>
    public static bool HasFoodAtHand(InventoryState inv) =>
        inv.FindInHotbar(ItemKinds.Food) is not null || (inv.OffHand is { } off && off.Is(ItemKinds.Food));

    /// <summary>Categoria (ItemKinds) da arma pedida no argumento "arma".</summary>
    public static string KindOf(string weapon) => weapon == Bow ? ItemKinds.Bow : ItemKinds.Sword;

    /// <summary>Nome curto do item para o log ("nada" se vazio).</summary>
    public static string Describe(InventoryItem? item) =>
        item is null || item.IsEmpty ? "nada" : string.IsNullOrEmpty(item.Name) ? item.Id : item.Name;

    /// <summary>Lê o inventário de novo (player.inventory) e guarda em <see cref="Inventory"/>.</summary>
    public static async Task<InventoryState> RefreshInventoryAsync(ScriptContext ctx, CancellationToken ct)
    {
        var inv = await ctx.Session.Player.GetInventoryAsync(ct: ct);
        Inventory = inv;
        return inv;
    }

    /// <summary>
    /// Seleciona um slot da barra (0-based; player.equip), marca a troca (a recarga do golpe recomeça) e relê o
    /// inventário — assim todo mundo sabe o que está na mão agora.
    /// </summary>
    public static async Task<InventoryState> SwitchToSlotAsync(ScriptContext ctx, int slot, CancellationToken ct)
    {
        await ctx.Session.Player.SelectSlotAsync(slot, ct: ct);
        MarkSwitch();
        return await RefreshInventoryAsync(ctx, ct);
    }

    /// <summary>Põe na mão principal o item da barra com a categoria. Falso se não há nenhum na barra.</summary>
    public static async Task<bool> HoldAsync(ScriptContext ctx, InventoryState inv, string kind, CancellationToken ct)
    {
        if (IsHolding(inv, kind))
        {
            return true;
        }

        var item = inv.FindInHotbar(kind);
        if (item is null)
        {
            return false;
        }

        var after = await SwitchToSlotAsync(ctx, item.Slot, ct);
        return IsHolding(after, kind);
    }

    /// <summary>Volta para um slot da barra (token próprio: funciona mesmo com a ação cancelada).</summary>
    public static async Task RestoreSlotAsync(ScriptContext ctx, int slot)
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await SwitchToSlotAsync(ctx, slot, cleanup.Token);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para voltar ao slot {slot + 1}: {ex.Message}");
        }
        catch (OperationCanceledException)
        {
            // O jogo não respondeu a tempo; o slot fica como está.
        }
    }

    /// <summary>
    /// Um atirador (esqueleto, errante, esqueleto do pântano, saqueador — ou qualquer um com arco/besta na mão) está
    /// PUXANDO a arma contra o jogador? No Minecraft: extra["using_item"] (puxando o arco) e, quando o servidor
    /// informa, o alvo dele (target).
    /// </summary>
    public static bool IsAimingAt(EntityState npc, string playerId)
    {
        var held = npc.Extra.TryGetValue("held_item", out var item) ? item.AsString() ?? string.Empty : string.Empty;
        var archer = ArcherTypes.Contains(npc.Type)
                     || held.EndsWith(":bow", StringComparison.Ordinal)
                     || held.EndsWith(":crossbow", StringComparison.Ordinal);
        var drawing = npc.Extra.TryGetValue("using_item", out var use) && use.AsBool() == true;
        var target = npc.Target?.Id;
        return archer && drawing && (string.IsNullOrEmpty(target) || target == playerId);
    }

    /// <summary>Eixo vertical do jogo ("y" no Minecraft); sem world.query, assume "y".</summary>
    public static string UpAxis(ScriptContext ctx) =>
        ctx.Session.Capabilities.GetParam(CapabilityNames.WorldQuery, "up_axis")?.AsString() ?? "y";

    /// <summary>O ponto <paramref name="height"/> m mais alto (no eixo vertical do jogo).</summary>
    public static Vec3 Raised(Vec3 point, double height, string up) =>
        up == "z" ? point.With(z: point.Z + height) : point.With(y: point.Y + height);

    /// <summary>É noite? (fração do dia entre 13 000 e 23 000 ticks do Minecraft; 0 = amanhecer).</summary>
    public static bool IsNightTime(long timeOfDayMs, long dayLengthMs)
    {
        var length = dayLengthMs > 0 ? dayLengthMs : MinecraftDayMs;
        var fraction = (double)(timeOfDayMs % length) / length;
        return fraction >= NightStarts && fraction < NightEnds;
    }

    /// <summary>Resumo para o comando !status.</summary>
    public static string Status()
    {
        lock (Sync)
        {
            var combat = _builder ? "pausado (modo construtor)" : "ativo";
            var period = _night ? "noite" : "dia";
            var partner = _companionId is null ? "ausente" : "presente";
            var kit = string.Empty;
            if (_inventory is { } inv)
            {
                kit = $", na mão {Describe(inv.MainHand)}, na secundária {Describe(inv.OffHand)}";
                if (inv.HasHunger)
                {
                    kit += $", fome {inv.Food:0}/{inv.MaxFood:0}";
                }
            }

            return $"[ModBridge] Reflexos: combate {combat}, vida {_lastHealth:P0}{kit}, {period}, companheiro {partner}.";
        }
    }

    /// <summary>
    /// O companheiro é deste jogador? (extra["owner"] no Minecraft e no mock; num servidor, a lista também traz os
    /// companheiros dos outros — esses nunca recebem ordens daqui.)
    /// </summary>
    public static bool BelongsTo(EntityState companion, string ownerId)
    {
        var owner = companion.Extra.TryGetValue("owner", out var value) ? value.AsString() : null;
        return string.IsNullOrEmpty(owner) || owner == ownerId;
    }

    /// <summary>"O jogo não deixa agora" (sem capacidade/permissão, lado desconectado, limite) — não é bug.</summary>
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

    // ------------------------------------------------------------------ chamadas "seguras" (para ctx.Fire)

    /// <summary>
    /// Olha para o alvo (giro rápido), golpeia (no Minecraft, o golpe por ID acerta o alvo mesmo fora da mira) e,
    /// com <paramref name="guard"/> &gt; 0, ergue o escudo da mão secundária por esse tempo (enquanto a espada recarrega).
    /// </summary>
    public static async Task StrikeAndGuardAsync(ScriptContext ctx, string targetId, TimeSpan guard, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(targetId))
        {
            return;
        }

        var player = ctx.Session.Player;
        try
        {
            if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerLook))
            {
                await player.LookAtEntityAsync(targetId, duration: StrikeAim, ct: ct);
            }

            await player.AttackAsync(targetId, ct: ct);
            if (guard > TimeSpan.Zero)
            {
                await player.UseItemAsync("off", guard, ct: ct); // escudo erguido até perto da próxima recarga
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"golpe em {targetId} falhou: {ex.Message}");
        }
    }

    /// <summary>Fica de olho em quem se aproxima (giro suave automático).</summary>
    public static async Task WatchAsync(ScriptContext ctx, string targetId, CancellationToken ct)
    {
        try
        {
            await ctx.Session.Player.LookAtEntityAsync(targetId, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para olhar para {targetId}: {ex.Message}");
        }
    }

    /// <summary>Um passo curto na direção do alvo: vira para ele e anda para a frente por <see cref="ApproachStep"/>.</summary>
    public static async Task ApproachAsync(ScriptContext ctx, string targetId, CancellationToken ct)
    {
        var player = ctx.Session.Player;
        try
        {
            if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerLook))
            {
                await player.LookAtEntityAsync(targetId, duration: ApproachAim, ct: ct);
            }

            await player.SetMovementAsync(forward: 1f, duration: ApproachStep, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para chegar perto de {targetId}: {ex.Message}");
        }
    }

    /// <summary>Manda o companheiro atacar o alvo.</summary>
    public static async Task CompanionAttackAsync(ScriptContext ctx, string companionId, string targetId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(companionId) || string.IsNullOrEmpty(targetId))
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.AttackAsync(companionId, targetId, ct);
        }
        catch (ModBridgeException ex)
        {
            ClearBackupTarget();
            if (IsDegraded(ex))
            {
                WarnOnce(ctx, "reforcoRecusado", $"o companheiro não aceita ordens daqui ({ex.Message}); sem reforço.");
            }
            else
            {
                ctx.Log.Debug($"reforço contra {targetId} falhou: {ex.Message}");
            }
        }
    }

    /// <summary>Companheiro colado no jogador (noite, modo construtor).</summary>
    public static async Task CompanionStayCloseAsync(ScriptContext ctx, string companionId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(companionId))
        {
            return;
        }

        try
        {
            ClearBackupTarget();
            await ctx.Session.Companions.FollowAsync(companionId, minDistance: 1.5, maxDistance: 4, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"o companheiro não veio para perto: {ex.Message}");
        }
    }

    /// <summary>Pula a noite: hora = 1/24 do dia depois do amanhecer (1 000 ticks no Minecraft).</summary>
    public static async Task SetMorningAsync(ScriptContext ctx, CancellationToken ct)
    {
        try
        {
            var world = await ctx.Session.World.GetAsync(ct: ct);
            var dayLength = world.DayLengthMs > 0 ? world.DayLengthMs : MinecraftDayMs;
            await ctx.Session.World.SetTimeAsync(dayLength / 24, ct: ct);
            ctx.Log.Info("amanheceu (a pedido do jogador).");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"não deu para pular a noite: {ex.Message}");
        }
    }

    /// <summary>Solta as teclas de movimento (token próprio: funciona mesmo com a ação cancelada).</summary>
    public static async Task ReleaseMovementAsync(ScriptContext ctx)
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await ctx.Session.Player.StopAsync(ct: cleanup.Token);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para soltar o movimento: {ex.Message}");
        }
        catch (OperationCanceledException)
        {
            // O jogo não respondeu a tempo; o movimento curto expira sozinho.
        }
    }
}
