using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Protagonista (serviço <c>Player</c>). <c>playerId</c> nulo/vazio = jogador local/principal da sessão. O piloto
/// automático (protocolo 1.7: <c>PathAsync</c>, <c>WalkAsync</c>, <c>MineBlockAsync</c>...) fica em
/// <c>PlayerApi.Tasks.cs</c>.
/// </summary>
public sealed partial class PlayerApi : SessionApi
{
    // Mira suave (protocolo 1.3): teto do tempo pedido e folga do giro automático (sem duration), os mesmos que o
    // bridge soma ao prazo do comando look (CONTRACTS §16.3).
    private const long MaxLookDurationMs = 5000;
    private const long AutoLookMaxMs = 250;

    internal PlayerApi(GameSession session)
        : base(session)
    {
    }

    /// <summary>Lista os jogadores (<c>player.query</c>).</summary>
    public async Task<IReadOnlyList<EntityState>> GetPlayersAsync(CancellationToken ct = default)
    {
        var request = new GetPlayersRequest { Session = SessionId };
        var response = await CallAsync(o => Raw.Player.GetPlayersAsync(request, o), CapabilityNames.PlayerQuery, ct)
            .ConfigureAwait(false);
        return response.Players.ToList();
    }

    /// <summary>
    /// Jogador local/principal (marcador <c>local</c>, ou o primeiro da lista) (<c>player.query</c>).
    /// </summary>
    /// <exception cref="ModBridgeNotFoundException">A sessão não tem jogadores.</exception>
    public async Task<EntityState> GetLocalAsync(CancellationToken ct = default)
    {
        var players = await GetPlayersAsync(ct).ConfigureAwait(false);
        return players.FirstOrDefault(p => p.IsLocal)
               ?? players.FirstOrDefault()
               ?? throw new ModBridgeNotFoundException($"A sessão '{SessionId}' não tem jogadores.");
    }

    /// <summary>Jogador pelo ID (nulo/vazio = local) (<c>player.query</c>).</summary>
    /// <exception cref="ModBridgeNotFoundException">Jogador inexistente.</exception>
    public async Task<EntityState> GetAsync(string? playerId = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(playerId))
        {
            return await GetLocalAsync(ct).ConfigureAwait(false);
        }

        var players = await GetPlayersAsync(ct).ConfigureAwait(false);
        return players.FirstOrDefault(p => p.Id == playerId)
               ?? throw new ModBridgeNotFoundException($"Jogador '{playerId}' não encontrado.");
    }

    /// <summary>
    /// Movimento contínuo (<c>player.movement</c>). <paramref name="forward"/> e <paramref name="strafe"/> em
    /// [-1, 1]; <paramref name="duration"/> zero mantém até o próximo comando.
    /// </summary>
    public Task<CommandReply> SetMovementAsync(
        float forward,
        float strafe = 0,
        bool sprint = false,
        bool sneak = false,
        TimeSpan duration = default,
        string? playerId = null,
        CancellationToken ct = default)
    {
        var request = new SetMovementRequest
        {
            Session = SessionId,
            PlayerId = playerId ?? string.Empty,
            Forward = Math.Clamp(forward, -1f, 1f),
            Strafe = Math.Clamp(strafe, -1f, 1f),
            Sprint = sprint,
            Sneak = sneak,
            DurationMs = ToMs(duration),
        };
        return CommandAsync(o => Raw.Player.SetMovementAsync(request, o), CapabilityNames.PlayerMovement, ct);
    }

    /// <summary>Solta o movimento (<c>player.movement</c>).</summary>
    public Task<CommandReply> StopAsync(string? playerId = null, CancellationToken ct = default) =>
        SetMovementAsync(0, 0, false, false, TimeSpan.Zero, playerId, ct);

    /// <summary>
    /// Maior tempo de giro aceito pela mira suave (5 s); <c>duration</c> acima disso é limitado a ele
    /// (protocolo 1.3, CONTRACTS §16).
    /// </summary>
    public static TimeSpan MaxLookDuration { get; } = TimeSpan.FromMilliseconds(MaxLookDurationMs);

    /// <summary>
    /// Olha para uma rotação absoluta, em graus na convenção do jogo (<c>player.look</c>). Num jogo com mira suave
    /// (Minecraft), o <c>await</c> só termina quando a mira chega.
    /// </summary>
    /// <param name="yaw">Yaw absoluto (graus, convenção do jogo).</param>
    /// <param name="pitch">Pitch absoluto (graus, convenção do jogo).</param>
    /// <param name="playerId">Jogador (nulo = o local).</param>
    /// <param name="duration">
    /// Tempo do giro (protocolo 1.3). Nulo = automático pelo ângulo (Minecraft: 100 a 250 ms, acelera e freia);
    /// <see cref="TimeSpan.Zero"/> = instantâneo; acima de zero = esse tempo (até <see cref="MaxLookDuration"/>).
    /// Jogo sem mira suave ignora e gira na hora.
    /// </param>
    /// <param name="ct">Cancelamento.</param>
    public Task<CommandReply> LookAsync(
        float yaw,
        float pitch,
        string? playerId = null,
        TimeSpan? duration = null,
        CancellationToken ct = default)
    {
        var request = new LookRequest
        {
            Session = SessionId,
            PlayerId = playerId ?? string.Empty,
            Rotation = new Rotation(yaw, pitch),
        };
        return LookCoreAsync(request, duration, ct);
    }

    /// <summary>
    /// Gira a câmera relativamente (graus) (<c>player.look</c>). Num jogo com mira suave (Minecraft), o <c>await</c>
    /// só termina quando o giro acaba.
    /// </summary>
    /// <param name="yawDelta">Giro horizontal (graus).</param>
    /// <param name="pitchDelta">Giro vertical (graus).</param>
    /// <param name="playerId">Jogador (nulo = o local).</param>
    /// <param name="duration">
    /// Tempo do giro (protocolo 1.3). Nulo = automático pelo ângulo (Minecraft: 100 a 250 ms);
    /// <see cref="TimeSpan.Zero"/> = instantâneo; acima de zero = esse tempo (até <see cref="MaxLookDuration"/>).
    /// </param>
    /// <param name="ct">Cancelamento.</param>
    public Task<CommandReply> TurnAsync(
        float yawDelta,
        float pitchDelta = 0,
        string? playerId = null,
        TimeSpan? duration = null,
        CancellationToken ct = default)
    {
        var request = new LookRequest
        {
            Session = SessionId,
            PlayerId = playerId ?? string.Empty,
            Delta = new Rotation(yawDelta, pitchDelta),
        };
        return LookCoreAsync(request, duration, ct);
    }

    /// <summary>
    /// Olha para um ponto do mundo (<c>player.look</c>). Num jogo com mira suave (Minecraft), o <c>await</c> só
    /// termina quando a mira chega.
    /// </summary>
    /// <param name="position">Ponto do mundo.</param>
    /// <param name="playerId">Jogador (nulo = o local).</param>
    /// <param name="duration">
    /// Tempo do giro (protocolo 1.3). Nulo = automático pelo ângulo (Minecraft: 100 a 250 ms);
    /// <see cref="TimeSpan.Zero"/> = instantâneo; acima de zero = esse tempo (até <see cref="MaxLookDuration"/>).
    /// </param>
    /// <param name="ct">Cancelamento.</param>
    public Task<CommandReply> LookAtAsync(
        Vec3 position,
        string? playerId = null,
        TimeSpan? duration = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(position);
        var request = new LookRequest
        {
            Session = SessionId,
            PlayerId = playerId ?? string.Empty,
            Position = position,
        };
        return LookCoreAsync(request, duration, ct);
    }

    /// <summary>
    /// Olha para uma entidade (<c>player.look</c>). Num jogo com mira suave (Minecraft), a mira acompanha o alvo
    /// durante o giro e o <c>await</c> só termina quando ela chega.
    /// </summary>
    /// <param name="entityId">A entidade.</param>
    /// <param name="playerId">Jogador (nulo = o local).</param>
    /// <param name="duration">
    /// Tempo do giro (protocolo 1.3). Nulo = automático pelo ângulo (Minecraft: 100 a 250 ms);
    /// <see cref="TimeSpan.Zero"/> = instantâneo; acima de zero = esse tempo (até <see cref="MaxLookDuration"/>).
    /// </param>
    /// <param name="ct">Cancelamento.</param>
    public Task<CommandReply> LookAtEntityAsync(
        string entityId,
        string? playerId = null,
        TimeSpan? duration = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(entityId);
        var request = new LookRequest
        {
            Session = SessionId,
            PlayerId = playerId ?? string.Empty,
            EntityId = entityId,
        };
        return LookCoreAsync(request, duration, ct);
    }

    /// <summary>Pula (<c>player.jump</c>).</summary>
    public Task<CommandReply> JumpAsync(string? playerId = null, CancellationToken ct = default)
    {
        var request = new JumpRequest { Session = SessionId, PlayerId = playerId ?? string.Empty };
        return CommandAsync(o => Raw.Player.JumpAsync(request, o), CapabilityNames.PlayerJump, ct);
    }

    /// <summary>
    /// Teleporta uma entidade (nulo = jogador principal) (<c>player.teleport</c>). Sem
    /// <paramref name="rotation"/>, mantém a rotação atual.
    /// </summary>
    public Task<CommandReply> TeleportAsync(
        Vec3 position,
        Rotation? rotation = null,
        string? entityId = null,
        string? world = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(position);
        var request = new TeleportRequest
        {
            Session = SessionId,
            EntityId = entityId ?? string.Empty,
            Position = position,
            KeepRotation = rotation is null,
            World = world ?? string.Empty,
        };
        if (rotation is not null)
        {
            request.Rotation = rotation;
        }

        return CommandAsync(o => Raw.Player.TeleportAsync(request, o), CapabilityNames.PlayerTeleport, ct);
    }

    /// <summary>Usa o item da mão (<c>"main"</c> ou <c>"off"</c>) (<c>player.use_item</c>).</summary>
    public Task<CommandReply> UseItemAsync(
        string hand = "main",
        TimeSpan hold = default,
        string? playerId = null,
        CancellationToken ct = default)
    {
        var request = new UseItemRequest
        {
            Session = SessionId,
            PlayerId = playerId ?? string.Empty,
            Hand = hand,
            HoldMs = ToMs(hold),
        };
        return CommandAsync(o => Raw.Player.UseItemAsync(request, o), CapabilityNames.PlayerUseItem, ct);
    }

    /// <summary>Ataca (<paramref name="targetId"/> nulo = o que estiver na mira) (<c>player.attack</c>).</summary>
    public Task<CommandReply> AttackAsync(string? targetId = null, string? playerId = null, CancellationToken ct = default)
    {
        var request = new AttackRequest
        {
            Session = SessionId,
            PlayerId = playerId ?? string.Empty,
            TargetId = targetId ?? string.Empty,
        };
        return CommandAsync(o => Raw.Player.AttackAsync(request, o), CapabilityNames.PlayerAttack, ct);
    }

    /// <summary>Envia chat; mensagem começando com "/" vira comando do jogo (<c>player.chat</c>).</summary>
    public Task<CommandReply> ChatAsync(string message, string? playerId = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var request = new ChatRequest
        {
            Session = SessionId,
            PlayerId = playerId ?? string.Empty,
            Message = message,
        };
        return CommandAsync(o => Raw.Player.ChatAsync(request, o), CapabilityNames.PlayerChat, ct);
    }

    /// <summary>
    /// Inventário do protagonista (<c>player.inventory</c>, protocolo 1.3): a barra de atalhos inteira e na ordem (slot
    /// vazio = <c>id ""</c>), o slot selecionado, as duas mãos, a armadura, a mochila (só os slots ocupados) e a fome
    /// (<c>max_food</c> 0 = o jogo não tem fome). Ajudantes: <see cref="InventoryState.FindInHotbar"/>,
    /// <see cref="InventoryState.Has"/>, <see cref="InventoryState.CountOf"/>, <see cref="InventoryState.FoodFraction"/>
    /// e as categorias de <see cref="ItemKinds"/>.
    /// <code>
    /// var inv = await ctx.Session.Player.GetInventoryAsync(ct: ct);
    /// if (inv.FindInHotbar(ItemKinds.Bow) is { } bow &amp;&amp; inv.Has(ItemKinds.Arrow))
    ///     await ctx.Session.Player.SelectSlotAsync(bow.Slot, ct: ct);
    /// </code>
    /// </summary>
    /// <param name="playerId">Jogador (nulo = o local).</param>
    /// <param name="ct">Cancelamento.</param>
    public Task<InventoryState> GetInventoryAsync(string? playerId = null, CancellationToken ct = default)
    {
        var request = new GetInventoryRequest { Session = SessionId, PlayerId = playerId ?? string.Empty };
        return CallAsync(o => Raw.Player.GetInventoryAsync(request, o), CapabilityNames.PlayerInventory, ct);
    }

    /// <summary>
    /// Seleciona um slot da barra de atalhos (<c>player.equip</c>, protocolo 1.3): 0-based, no Minecraft 0 a 8 = teclas
    /// 1 a 9. O item do slot vai para a mão principal; a resposta traz os dados <c>slot</c> e <c>item</c> (id do novo
    /// item na mão).
    /// </summary>
    /// <param name="slot">Slot da barra (0-based).</param>
    /// <param name="playerId">Jogador (nulo = o local).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> negativo.</exception>
    /// <exception cref="ModBridgeInvalidArgumentException">Slot além da barra do jogo (no Minecraft, 9 ou mais).</exception>
    public Task<CommandReply> SelectSlotAsync(int slot, string? playerId = null, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        var request = new SelectSlotRequest
        {
            Session = SessionId,
            PlayerId = playerId ?? string.Empty,
            Slot = slot,
        };
        return CommandAsync(o => Raw.Player.SelectSlotAsync(request, o), CapabilityNames.PlayerEquip, ct);
    }

    /// <summary>
    /// Troca os itens das duas mãos (<c>player.equip</c>, protocolo 1.3) — no Minecraft, a tecla F. A resposta traz os
    /// dados <c>main_hand</c> e <c>off_hand</c> (ids previstos depois da troca). Ex.: selecionar o slot do escudo e
    /// trocar deixa o escudo na mão secundária.
    /// </summary>
    /// <param name="playerId">Jogador (nulo = o local).</param>
    /// <param name="ct">Cancelamento.</param>
    public Task<CommandReply> SwapHandsAsync(string? playerId = null, CancellationToken ct = default)
    {
        var request = new SwapHandsRequest { Session = SessionId, PlayerId = playerId ?? string.Empty };
        return CommandAsync(o => Raw.Player.SwapHandsAsync(request, o), CapabilityNames.PlayerEquip, ct);
    }

    /// <summary>
    /// Preenche <c>duration_ms</c> (nulo = campo ausente = automático) e manda o <c>look</c>. A resposta só chega
    /// quando a mira chega, então o prazo da chamada cresce com o tempo do giro, como o do bridge
    /// (<c>command_timeout + duration_ms</c>; sem duration, + 250 ms).
    /// </summary>
    private Task<CommandReply> LookCoreAsync(LookRequest request, TimeSpan? duration, CancellationToken ct)
    {
        if (duration is { } value)
        {
            request.DurationMs = Math.Min(ToMs(value), MaxLookDurationMs);
        }

        var extra = TimeSpan.FromMilliseconds(request.HasDurationMs ? request.DurationMs : AutoLookMaxMs);
        return CommandAsync(
            o => Raw.Player.LookAsync(request, o.Deadline is { } deadline ? o.WithDeadline(deadline + extra) : o),
            CapabilityNames.PlayerLook,
            ct);
    }
}
