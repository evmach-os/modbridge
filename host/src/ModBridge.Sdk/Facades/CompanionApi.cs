using System.ComponentModel;
using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>Companheiro "player 2" (serviço <c>Companion</c>).</summary>
public sealed class CompanionApi : SessionApi
{
    internal CompanionApi(GameSession session)
        : base(session)
    {
    }

    /// <summary>
    /// Cria um companheiro (<c>companion.spawn</c>). <paramref name="position"/> nulo = ao lado do dono;
    /// <paramref name="ownerId"/> nulo = jogador principal.
    /// </summary>
    public Task<EntityState> SpawnAsync(
        string? name = null,
        Vec3? position = null,
        string? ownerId = null,
        string? variant = null,
        IReadOnlyDictionary<string, object?>? extra = null,
        CancellationToken ct = default)
    {
        var request = new SpawnCompanionRequest
        {
            Session = SessionId,
            Name = name ?? string.Empty,
            OwnerId = ownerId ?? string.Empty,
            Variant = variant ?? string.Empty,
        };
        if (position is not null)
        {
            request.Position = position;
        }

        CopyExtra(request.Extra, extra);
        return CallAsync(o => Raw.Companion.SpawnCompanionAsync(request, o), CapabilityNames.CompanionSpawn, ct);
    }

    /// <summary>Lista os companheiros (<c>companion.spawn</c>).</summary>
    public async Task<IReadOnlyList<EntityState>> ListAsync(CancellationToken ct = default)
    {
        var request = new ListCompanionsRequest { Session = SessionId };
        var response = await CallAsync(
                o => Raw.Companion.ListCompanionsAsync(request, o),
                CapabilityNames.CompanionSpawn,
                ct)
            .ConfigureAwait(false);
        return response.Companions.ToList();
    }

    /// <summary>Estado de um companheiro, ou nulo (<c>companion.spawn</c>).</summary>
    public async Task<EntityState?> TryGetAsync(string companionId, CancellationToken ct = default)
    {
        var list = await ListAsync(ct).ConfigureAwait(false);
        return list.FirstOrDefault(c => c.Id == companionId);
    }

    /// <summary>Remove um companheiro (<c>companion.spawn</c>).</summary>
    public Task<CommandReply> DespawnAsync(string companionId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(companionId);
        var request = new DespawnCompanionRequest { Session = SessionId, CompanionId = companionId };
        return CommandAsync(o => Raw.Companion.DespawnCompanionAsync(request, o), CapabilityNames.CompanionSpawn, ct);
    }

    /// <summary>
    /// Envia uma ação crua. <c>session</c> vazio é preenchido. A capacidade depende da ação
    /// (<see cref="CapabilityFor"/>): <c>equip</c> exige <c>companion.inventory</c>, <c>break_block</c> exige
    /// <c>companion.dig</c> (protocolo 1.8), <c>craft</c> e <c>place</c> exigem <c>companion.craft</c> e as demais
    /// (inclusive <c>walk</c>, <c>rename</c> e <c>expression</c>) <c>companion.control</c>. As ações aposentadas no
    /// protocolo 1.8 (<c>mine</c>, <c>explore</c>, <c>obtain</c>, <c>staircase</c>) falham com
    /// <see cref="CapabilityMissingException"/>: essas decisões agora são do host (<c>ModBridge.Voxels</c>).
    /// Um parceiro desligado (protocolo 1.6, evento <c>companion.shutdown</c>) recusa qualquer ação com
    /// <see cref="ModBridgeUnavailableException"/> ("desligado").
    /// </summary>
    public Task<CommandReply> ControlAsync(ControlCompanionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrEmpty(request.Session))
        {
            request.Session = SessionId;
        }

        return CommandAsync(
            o => Raw.Companion.ControlCompanionAsync(request, o),
            CapabilityFor(request),
            ct);
    }

    /// <summary>
    /// O que o companheiro carrega (<c>companion.inventory</c>, protocolo 1.4), no mesmo formato do inventário do
    /// jogador: <c>MainHand</c>, <c>OffHand</c>, <c>Armor</c> (só os slots ocupados) e <c>Backpack</c>; a barra de
    /// atalhos vem vazia e não há fome (<c>MaxFood</c> 0). Ajudantes: <see cref="InventoryState.Has"/> e
    /// <see cref="InventoryState.CountOf"/> com as categorias de <see cref="ItemKinds"/>.
    /// <code>
    /// var inv = await ctx.Session.Companions.GetInventoryAsync(liaId, ct);
    /// if (!inv.Has(ItemKinds.Weapon))
    ///     await ctx.Session.Companions.SayAsync(liaId, "Estou sem arma!", ct: ct);
    /// </code>
    /// </summary>
    /// <param name="companionId">O companheiro.</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ModBridgeNotFoundException">Companheiro inexistente.</exception>
    public Task<InventoryState> GetInventoryAsync(string companionId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(companionId);
        var request = new GetCompanionInventoryRequest { Session = SessionId, CompanionId = companionId };
        return CallAsync(
            o => Raw.Companion.GetCompanionInventoryAsync(request, o),
            CapabilityNames.CompanionInventory,
            ct);
    }

    /// <summary>
    /// Equipa um item que o companheiro carrega (<c>companion.inventory</c>, protocolo 1.4). <paramref name="item"/>
    /// nulo = ele escolhe sozinho (a melhor arma na mão principal, a melhor armadura no corpo e o escudo na mão
    /// secundária). <paramref name="slot"/>: <see cref="EquipSlots.Auto"/> (padrão: o slot certo para o item),
    /// <see cref="EquipSlots.Main"/>, <see cref="EquipSlots.Off"/>, <see cref="EquipSlots.Head"/>,
    /// <see cref="EquipSlots.Chest"/>, <see cref="EquipSlots.Legs"/> ou <see cref="EquipSlots.Feet"/>; o que estava
    /// no slot vai para a mochila. A resposta traz os dados <c>slot</c> e <c>item</c> (onde ficou e o id).
    /// </summary>
    /// <param name="companionId">O companheiro.</param>
    /// <param name="item">ID do item (ex.: <c>"minecraft:iron_sword"</c>); nulo = escolhe sozinho.</param>
    /// <param name="slot">Onde pôr (vazio = <see cref="EquipSlots.Auto"/>).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ModBridgeNotFoundException">Ele não carrega esse item.</exception>
    /// <exception cref="ModBridgeInvalidArgumentException">Slot desconhecido ou que não aceita o item (ex.: espada na cabeça).</exception>
    public Task<CommandReply> EquipAsync(
        string companionId,
        string? item = null,
        string slot = EquipSlots.Auto,
        CancellationToken ct = default) =>
        ControlAsync(
            NewRequest(companionId, r => r.Equip = new CompanionEquip
            {
                Item = item?.Trim() ?? string.Empty,
                Slot = string.IsNullOrWhiteSpace(slot) ? EquipSlots.Auto : slot.Trim(),
            }),
            ct);

    /// <summary>
    /// Quebra UM bloco na posição, como um jogador (<c>companion.dig</c>, protocolo 1.8): escolhe a ferramenta que
    /// carrega, leva o tempo de quebra do jogo, gasta a ferramenta e, com <paramref name="collect"/>, recolhe o que cair.
    /// Não anda nem escolhe o bloco — onde e em que ordem é decisão do host (a biblioteca <c>ModBridge.Voxels</c> monta
    /// túnel, escada, 3x3 e caminho em cima disso). A resposta só confirma que ele começou (ar na posição →
    /// <see cref="ModBridgeNotFoundException"/>); o fim chega no evento <c>companion.action_finished</c> com
    /// <c>action = "break_block"</c>: <c>block</c>, <c>position</c>, <c>drop</c> (<c>"id xN"</c>), <c>collected</c>,
    /// <c>tool</c> e, na falha, <c>reason</c> (<c>too_far</c>, <c>missing_tool</c> com <c>needed</c>,
    /// <c>protected</c>, <c>unbreakable</c>, <c>unsafe</c>, <c>no_block</c>, <c>inventory_full</c>, <c>timeout</c>,
    /// <c>interrupted</c>).
    /// <code>
    /// await ctx.Session.Companions.BreakBlockAsync(liaId, new Vec3(10, 64, 3), ct: ct);
    /// </code>
    /// </summary>
    /// <param name="companionId">O companheiro.</param>
    /// <param name="position">O bloco (qualquer ponto dentro dele; o jogo arredonda para baixo).</param>
    /// <param name="collect">Pegar o que cair (padrão: sim).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <param name="anyTool">Só abrir passagem: sem a ferramenta certa, quebra assim mesmo (mais devagar e sem drop).</param>
    /// <param name="allowBuilding">
    /// Pode ser um bloco posto por um jogador, de construção ou colado numa (senão <c>protected</c>). Baú, cama, porta e zona
    /// protegida, nunca.
    /// </param>
    public Task<CommandReply> BreakBlockAsync(
        string companionId, Vec3 position, bool collect = true, CancellationToken ct = default, bool anyTool = false, bool allowBuilding = false)
    {
        ArgumentNullException.ThrowIfNull(position);
        if (!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z))
        {
            throw new ArgumentException("posição inválida (NaN/infinito)", nameof(position));
        }

        return ControlAsync(
            NewRequest(companionId, r => r.BreakBlock = new CompanionBreakBlock
            {
                Position = position, Collect = collect, AnyTool = anyTool, AllowBuilding = allowBuilding,
            }),
            ct);
    }

    /// <summary>
    /// Anda pelos pontos, em ordem, SEM procurar caminho (<c>companion.control</c>, protocolo 1.8): só o controle motor
    /// (passo, pulo de 1 bloco, nado). O caminho é do host (ex.: o pathfinder de <c>ModBridge.Voxels</c>). Pontos a no
    /// máximo ~1,5 m um do outro na horizontal; sobe 1 bloco por ponto e desce até 3. A resposta só confirma que ele
    /// começou; o andamento chega em <c>companion.task_progress</c> (<c>step = "ponto"</c>) e o fim em
    /// <c>companion.action_finished</c> com <c>action = "walk"</c>: <c>position</c>, <c>reached</c>, <c>points</c> e,
    /// na falha, <c>reason</c> (<c>stuck</c>, <c>unsafe</c>, <c>timeout</c>, <c>interrupted</c>).
    /// </summary>
    /// <param name="companionId">O companheiro.</param>
    /// <param name="points">Os pontos (pelo menos um).</param>
    /// <param name="arriveDistance">Tolerância no último ponto, em metros (0 = padrão do jogo, ~0,5 m).</param>
    /// <param name="speed">Multiplicador da velocidade (0 ou menos = 1).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentException">Nenhum ponto, ou ponto nulo/não finito.</exception>
    public Task<CommandReply> WalkAsync(
        string companionId,
        IEnumerable<Vec3> points,
        double arriveDistance = 0,
        double speed = 1.0,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(points);
        var list = points.ToList();
        if (list.Count == 0)
        {
            throw new ArgumentException("informe pelo menos um ponto", nameof(points));
        }

        foreach (var p in list)
        {
            if (p is null || !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z))
            {
                throw new ArgumentException("ponto nulo ou não finito", nameof(points));
            }
        }

        return ControlAsync(
            NewRequest(companionId, r =>
            {
                r.Walk = new CompanionWalk
                {
                    ArriveM = PositiveOrZero(arriveDistance),
                    Speed = double.IsFinite(speed) && speed > 0 ? speed : 1.0,
                };
                r.Walk.Points.AddRange(list);
            }),
            ct);
    }

    /// <summary>Anda até um ponto (<c>companion.control</c>).</summary>
    public Task<CommandReply> MoveToAsync(string companionId, Vec3 position, double speed = 1.0, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(position);
        return ControlAsync(
            NewRequest(companionId, r => r.MoveTo = new CompanionMoveTo { Position = position, Speed = speed }),
            ct);
    }

    /// <summary>
    /// Segue uma entidade (<paramref name="targetId"/> nulo = o dono) (<c>companion.control</c>) com a navegação do
    /// próprio jogo. Ele para ao chegar a <paramref name="minDistance"/> e só volta a andar quando o alvo passa de
    /// <paramref name="minDistance"/> + 2,5 m (no Minecraft). Protocolo 1.8: o jogo NÃO cava nem constrói caminho; preso
    /// ou sem caminho a pé, quem decide é o host (ex.: <c>VoxelWorker.ComeToAsync</c> de <c>ModBridge.Voxels</c>). Além
    /// de <paramref name="maxDistance"/> (no Minecraft, no mínimo 64) o jogo pode teleportá-lo para perto.
    /// </summary>
    public Task<CommandReply> FollowAsync(
        string companionId,
        string? targetId = null,
        double minDistance = 4.5,
        double maxDistance = 64,
        double speed = 1.0,
        CancellationToken ct = default) =>
        ControlAsync(
            NewRequest(companionId, r => r.Follow = new CompanionFollow
            {
                TargetId = targetId ?? string.Empty,
                MinDistanceM = minDistance,
                MaxDistanceM = maxDistance,
                Speed = speed,
            }),
            ct);

    /// <summary>Ataca uma entidade (<c>companion.control</c>).</summary>
    public Task<CommandReply> AttackAsync(string companionId, string targetId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(targetId);
        return ControlAsync(
            NewRequest(companionId, r => r.Attack = new CompanionAttack { TargetId = targetId }),
            ct);
    }

    /// <summary>
    /// Pega um item do chão: um específico (<paramref name="entityId"/>) ou o mais próximo do tipo
    /// <paramref name="item"/> dentro de <paramref name="radius"/>; os dois nulos = o mais próximo de qualquer tipo
    /// (<c>companion.control</c>).
    /// </summary>
    public Task<CommandReply> PickUpAsync(
        string companionId,
        string? item = null,
        string? entityId = null,
        double radius = 8,
        CancellationToken ct = default) =>
        ControlAsync(
            NewRequest(companionId, r => r.PickUp = new CompanionPickUp
            {
                Item = item ?? string.Empty,
                EntityId = entityId ?? string.Empty,
                RadiusM = radius,
            }),
            ct);

    /// <summary>
    /// Entrega um item (<paramref name="targetId"/> nulo = o dono; <paramref name="count"/> 0 = a pilha inteira)
    /// (<c>companion.control</c>). <paramref name="item"/> nulo = o último item que ele coletou e ainda carrega (se não
    /// houver, o da mão) — desde o protocolo 1.4, para "pegar e entregar" não entregar a espada que ele segura; num
    /// shim 1.3 ou anterior continua sendo o da mão.
    /// </summary>
    public Task<CommandReply> GiveAsync(
        string companionId,
        string? targetId = null,
        string? item = null,
        int count = 0,
        CancellationToken ct = default) =>
        GiveAsync(companionId, targetId, item, count, drop: false, ct);

    /// <summary>
    /// Como <see cref="GiveAsync(string, string?, string?, int, CancellationToken)"/>; <paramref name="drop"/>
    /// (protocolo 1.8, desde a v0.3.9): solta a pilha no chão, no pé do alvo, em vez de pôr no inventário dele (um shim
    /// da v0.3.8 ou anterior ignora e entrega direto).
    /// </summary>
    public Task<CommandReply> GiveAsync(
        string companionId,
        string? targetId,
        string? item,
        int count,
        bool drop,
        CancellationToken ct = default) =>
        ControlAsync(
            NewRequest(companionId, r => r.Give = new CompanionGive
            {
                TargetId = targetId ?? string.Empty,
                Item = item ?? string.Empty,
                Count = Math.Max(0, count),
                Drop = drop,
            }),
            ct);

    /// <summary>Fala um texto (<c>companion.control</c>).</summary>
    public Task<CommandReply> SayAsync(string companionId, string text, double radius = 0, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ControlAsync(
            NewRequest(companionId, r => r.Say = new CompanionSay { Text = text, RadiusM = Math.Max(0, radius) }),
            ct);
    }

    /// <summary>Para a ação atual (<c>companion.control</c>).</summary>
    public Task<CommandReply> StopAsync(string companionId, CancellationToken ct = default) =>
        ControlAsync(NewRequest(companionId, r => r.Stop = new CompanionStop()), ct);

    /// <summary>Olha para um ponto (<c>companion.control</c>).</summary>
    public Task<CommandReply> LookAtAsync(string companionId, Vec3 position, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(position);
        return ControlAsync(
            NewRequest(companionId, r => r.LookAt = new CompanionLookAt { Position = position }),
            ct);
    }

    /// <summary>Olha para uma entidade (<c>companion.control</c>).</summary>
    public Task<CommandReply> LookAtEntityAsync(string companionId, string entityId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(entityId);
        return ControlAsync(
            NewRequest(companionId, r => r.LookAt = new CompanionLookAt { EntityId = entityId }),
            ct);
    }

    /// <summary>Toca uma animação (<c>companion.control</c>).</summary>
    public Task<CommandReply> PlayAnimationAsync(
        string companionId,
        string animation,
        bool loop = false,
        TimeSpan duration = default,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(animation);
        return ControlAsync(
            NewRequest(companionId, r => r.PlayAnimation = new CompanionPlayAnimation
            {
                Animation = animation,
                Loop = loop,
                DurationMs = ToMs(duration),
            }),
            ct);
    }

    /// <summary>
    /// Troca o nome exibido em cima do companheiro (<c>companion.control</c>, protocolo 1.5). Vale na hora, sem
    /// interromper o que ele está fazendo; o <see cref="EntityState.Name"/> (em <see cref="ListAsync"/> e nos
    /// snapshots) passa a mostrar o novo. <paramref name="name"/> vazio tira o nome visível. A resposta traz o dado
    /// <c>name</c> (o nome aplicado, sem os espaços das pontas).
    /// <code>
    /// await ctx.Session.Companions.RenameAsync(liaId, "Nova", ct);
    /// </code>
    /// </summary>
    /// <param name="companionId">O companheiro.</param>
    /// <param name="name">O nome novo (no Minecraft, até 32 caracteres); vazio = sem nome visível.</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ModBridgeInvalidArgumentException">Nome comprido demais para o jogo (mais de 32 caracteres).</exception>
    /// <exception cref="ModBridgeNotFoundException">Companheiro inexistente.</exception>
    public Task<CommandReply> RenameAsync(string companionId, string name, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ControlAsync(
            NewRequest(companionId, r => r.Rename = new CompanionRename { Name = name.Trim() }),
            ct);
    }

    // ---- Protocolo 1.6: parceiro autônomo e aparência --------------------------------------------------------

    /// <summary>
    /// Fabrica um item pela receita do jogo com o que o companheiro carrega (<c>companion.craft</c>, protocolo 1.6).
    /// Receita 3x3 → usa uma mesa de trabalho a até 4 blocos; sem mesa por perto, coloca uma que carregue e a
    /// RECOLHE no fim. A resposta só confirma que ele começou; o fim chega no evento
    /// <c>companion.action_finished</c> com <c>action = "craft"</c>: <c>success</c>, <c>crafted</c>
    /// (<c>"id xN"</c>) e, na falha, <c>reason</c> — <c>missing_materials</c> com <c>missing</c> (lista
    /// <c>"id xN"</c> do que falta). Não busca material sozinho: para isso, o <c>VoxelWorker.ObtainAsync</c> de <c>ModBridge.Voxels</c>.
    /// <code>
    /// await ctx.Session.Companions.CraftAsync(liaId, "minecraft:crafting_table", ct: ct);
    /// await ctx.Session.Companions.CraftAsync(liaId, "minecraft:stick", count: 4, ct: ct);
    /// </code>
    /// </summary>
    /// <param name="companionId">O companheiro.</param>
    /// <param name="item">ID do item (ex.: <c>"minecraft:stone_pickaxe"</c>).</param>
    /// <param name="count">Quantos itens (menos de 1 = 1).</param>
    /// <param name="ct">Cancelamento.</param>
    public Task<CommandReply> CraftAsync(string companionId, string item, int count = 1, CancellationToken ct = default) =>
        CraftAsync(companionId, item, count, station: null, ct);

    /// <summary>
    /// Protocolo 1.9 (complemento): <see cref="CraftAsync(string, string, int, CancellationToken)"/> numa estação de
    /// fabricação: <paramref name="station"/> = o tipo (<see cref="CraftStations"/>: <c>forge</c>, <c>smelter</c>,
    /// <c>alchemy</c>, <c>crafting_table</c>...) ou o id de um objeto do <c>World.GetObjectsAsync</c>; nulo/vazio = o
    /// jogo escolhe a mais perto que serve. Estação que não serve ou não existe por perto: fim com <c>success = false</c>
    /// e <c>reason = "no_station"</c>. No Minecraft só a mesa de trabalho fabrica (outra estação → <c>no_station</c>);
    /// o fim traz <c>station</c> quando uma foi usada.
    /// <code>
    /// await ctx.Session.Companions.CraftAsync(lydiaId, "Skyrim.esm|0x0001397E", 1, CraftStations.Forge, ct);
    /// </code>
    /// </summary>
    /// <param name="companionId">A companheira.</param>
    /// <param name="item">ID do item.</param>
    /// <param name="count">Quantos itens (menos de 1 = 1).</param>
    /// <param name="station">A estação (nulo = a mais perto que serve).</param>
    /// <param name="ct">Cancelamento.</param>
    public Task<CommandReply> CraftAsync(
        string companionId,
        string item,
        int count,
        string? station,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(item);
        return ControlAsync(
            NewRequest(companionId, r => r.Craft = new CompanionCraft
            {
                Item = item.Trim(),
                Count = Math.Max(1, count),
                Station = station?.Trim() ?? string.Empty,
            }),
            ct);
    }

    /// <summary>
    /// Coloca um bloco que o companheiro carrega (<c>companion.craft</c>, protocolo 1.6). <paramref name="position"/>
    /// nulo = à frente dele, no chão. <paramref name="pickUpAfter"/> = recolhe o bloco depois (ex.: a mesa de trabalho
    /// usada só para uma receita). <paramref name="face"/> (protocolo 1.8): a face do bloco de APOIO onde encostar
    /// (<see cref="PlaceFaces"/>: <c>up</c>, <c>down</c>, <c>north</c>, <c>south</c>, <c>east</c>, <c>west</c>; nulo =
    /// a melhor). O fim chega em <c>companion.action_finished</c> com <c>action = "place"</c>.
    /// <code>
    /// await ctx.Session.Companions.PlaceAsync(liaId, "minecraft:torch", ct: ct);
    /// </code>
    /// </summary>
    /// <param name="companionId">O companheiro.</param>
    /// <param name="block">ID do bloco (ex.: <c>"minecraft:crafting_table"</c>).</param>
    /// <param name="position">Onde pôr (nulo = à frente dele, no chão).</param>
    /// <param name="pickUpAfter">Recolher o bloco depois.</param>
    /// <param name="ct">Cancelamento.</param>
    /// <param name="face">Face do bloco de apoio (nulo = a melhor).</param>
    /// <exception cref="ArgumentException">Face desconhecida.</exception>
    public Task<CommandReply> PlaceAsync(
        string companionId,
        string block,
        Vec3? position = null,
        bool pickUpAfter = false,
        CancellationToken ct = default,
        string? face = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(block);
        var faceText = face?.Trim().ToLowerInvariant() ?? string.Empty;
        if (faceText.Length > 0 && !PlaceFaces.All.Contains(faceText))
        {
            throw new ArgumentException($"face desconhecida: \"{face}\" (use {string.Join(", ", PlaceFaces.All)})", nameof(face));
        }

        return ControlAsync(
            NewRequest(companionId, r =>
            {
                r.Place = new CompanionPlace { Block = block.Trim(), PickUpAfter = pickUpAfter, Face = faceText };
                if (position is not null)
                {
                    r.Place.Position = position;
                }
            }),
            ct);
    }

    /// <summary>
    /// Expressão da viseira, estado da antena e cor do corpo (<c>companion.control</c>, protocolo 1.6). Sincronizado
    /// pelo jogo: os outros jogadores veem igual. A resposta traz em <c>data</c> o que ficou valendo (<c>face</c>,
    /// <c>antenna</c>, <c>skin</c>).
    /// <code>
    /// await ctx.Session.Companions.ExpressAsync(liaId, CompanionFaces.Thinking, TimeSpan.FromSeconds(10), CompanionAntenna.Blink, ct: ct);
    /// await ctx.Session.Companions.ExpressAsync(liaId, CompanionFaces.Auto, antenna: CompanionAntenna.On, ct: ct);
    /// await ctx.Session.Companions.ExpressAsync(liaId, skin: CompanionSkins.Vermelho, ct: ct);
    /// </code>
    /// </summary>
    /// <param name="companionId">O companheiro.</param>
    /// <param name="face">
    /// Uma de <see cref="CompanionFaces"/> (<c>neutral</c>, <c>happy</c>, <c>angry</c>, <c>resting</c>,
    /// <c>thinking</c>, <c>focused</c>, <c>surprised</c>, <c>hurt</c>, <c>sad</c>, <c>love</c>, <c>talking</c>);
    /// <c>auto</c> = volta ao automático; nulo = não muda.
    /// </param>
    /// <param name="duration">Por quanto tempo forçar a expressão (nulo ou zero = até outra expressão ou <c>auto</c>).</param>
    /// <param name="antenna">Uma de <see cref="CompanionAntenna"/> (<c>on</c>, <c>off</c>, <c>blink</c>); nulo = não muda.</param>
    /// <param name="skin">
    /// Cor do corpo: uma de <see cref="CompanionSkins"/> (<c>azul</c>, <c>vermelho</c>, <c>verde</c>, <c>amarelo</c>,
    /// <c>roxo</c>, <c>laranja</c>, <c>rosa</c>, <c>grafite</c>); <c>default</c> = volta ao padrão (azul); nulo = não
    /// muda. Só o corpo/roupa muda (viseira e antena não); fica salva no mundo e aparece em
    /// <see cref="EntityState.Skin"/>. Vai como veio (sem os espaços das pontas): para apelidos ("preto", "red"...) use
    /// <see cref="SetSkinAsync"/> ou <see cref="CompanionSkins.FromText"/>.
    /// </param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentException"><paramref name="face"/>, <paramref name="antenna"/> e <paramref name="skin"/> os três vazios (nada a mudar).</exception>
    /// <exception cref="ModBridgeInvalidArgumentException">Face, antena ou cor que o jogo não conhece.</exception>
    /// <exception cref="ModBridgeNotFoundException">Companheiro inexistente.</exception>
    public Task<CommandReply> ExpressAsync(
        string companionId,
        string? face = null,
        TimeSpan? duration = null,
        string? antenna = null,
        string? skin = null,
        CancellationToken ct = default)
    {
        var faceText = face?.Trim() ?? string.Empty;
        var antennaText = antenna?.Trim() ?? string.Empty;
        var skinText = skin?.Trim() ?? string.Empty;
        if (faceText.Length == 0 && antennaText.Length == 0 && skinText.Length == 0)
        {
            throw new ArgumentException("informe face, antenna ou skin (os três vazios não mudam nada)", nameof(face));
        }

        return ControlAsync(
            NewRequest(companionId, r => r.Expression = new CompanionExpression
            {
                Face = faceText,
                DurationMs = ToMs(duration ?? TimeSpan.Zero),
                Antenna = antennaText,
                Skin = skinText,
            }),
            ct);
    }

    /// <summary>
    /// Compatibilidade de código-fonte com a forma antiga (sem <c>skin</c>, com o <c>ct</c> na 5ª posição:
    /// <c>ExpressAsync(id, face, duração, antena, ct)</c>). Igual à de cima com <c>skin</c> nulo (a cor não muda).
    /// </summary>
    /// <param name="companionId">O companheiro.</param>
    /// <param name="face">Uma de <see cref="CompanionFaces"/>; nulo = não muda.</param>
    /// <param name="duration">Por quanto tempo forçar a expressão (nulo ou zero = até outra expressão ou <c>auto</c>).</param>
    /// <param name="antenna">Uma de <see cref="CompanionAntenna"/>; nulo = não muda.</param>
    /// <param name="ct">Cancelamento.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public Task<CommandReply> ExpressAsync(
        string companionId,
        string? face,
        TimeSpan? duration,
        string? antenna,
        CancellationToken ct) =>
        ExpressAsync(companionId, face, duration, antenna, skin: null, ct: ct);

    /// <summary>
    /// Troca a cor do corpo do companheiro (<c>companion.control</c>; atalho de <c>ExpressAsync</c> só com
    /// <c>skin</c>: a expressão e a antena não mudam). Aceita o nome da paleta (<see cref="CompanionSkins"/>) ou
    /// um apelido em português/inglês, sem ligar para acento e maiúscula (<c>"vermelha"</c>, <c>"preto"</c> →
    /// <c>grafite</c>, <c>"pink"</c>...; ver <see cref="CompanionSkins.FromText"/>); <c>"default"</c>/<c>"padrão"</c>
    /// volta ao azul. Só o corpo/roupa muda (viseira e antena não); fica salva no mundo, todos os jogadores veem a mesma
    /// cor e <see cref="EntityState.Skin"/> passa a mostrar a nova (<c>""</c> = padrão).
    /// <code>
    /// await ctx.Session.Companions.SetSkinAsync(liaId, CompanionSkins.Vermelho, ct);
    /// await ctx.Session.Companions.SetSkinAsync(liaId, "preto", ct);              // grafite
    /// await ctx.Session.Companions.SetSkinAsync(liaId, CompanionSkins.Default, ct); // volta ao azul
    /// </code>
    /// </summary>
    /// <param name="companionId">O companheiro.</param>
    /// <param name="skin">A cor: nome da paleta, apelido ou <c>default</c>.</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentNullException"><paramref name="skin"/> nulo.</exception>
    /// <exception cref="ArgumentException"><paramref name="skin"/> vazio ou cor que não está na paleta.</exception>
    /// <exception cref="ModBridgeNotFoundException">Companheiro inexistente.</exception>
    public Task<CommandReply> SetSkinAsync(string companionId, string skin, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(skin);
        var resolved = CompanionSkins.FromText(skin);
        if (resolved is null)
        {
            var choices = $"{string.Join(", ", CompanionSkins.All)} ou {CompanionSkins.Default}";
            throw new ArgumentException(
                string.IsNullOrWhiteSpace(skin) ? $"informe a cor ({choices})" : $"cor desconhecida: \"{skin.Trim()}\" (use {choices})",
                nameof(skin));
        }

        return ControlAsync(
            NewRequest(companionId, r => r.Expression = new CompanionExpression { Skin = resolved }),
            ct);
    }

    // ---- Protocolo 1.9: companheira humana e RPGs (CONTRACTS §22) ----

    /// <summary>
    /// Espera (<c>companion.control</c>, protocolo 1.9): para onde está (ou anda até <paramref name="position"/> e para
    /// lá); com <paramref name="sandbox"/>, passeia à toa / usa móveis num raio (<paramref name="radiusM"/>; 0 = padrão
    /// do jogo: Minecraft 6 m, Skyrim ~7 m). Resposta imediata (<c>data.mode</c> = <c>"stay"</c> ou
    /// <c>"sandbox"</c>); vale até outra ordem (<c>follow</c>, <c>move_to</c>, <c>stop</c>...).
    /// <code>
    /// await ctx.Session.Companions.WaitAsync(liaId, sandbox: true, ct: ct);
    /// </code>
    /// </summary>
    /// <param name="companionId">A companheira.</param>
    /// <param name="sandbox">Passear à toa no raio em vez de ficar parada.</param>
    /// <param name="radiusM">Raio do passeio, em metros (0 = padrão do jogo).</param>
    /// <param name="position">Onde esperar (nulo = onde está).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentException">Raio negativo/não finito ou posição não finita.</exception>
    /// <exception cref="ModBridgeUnavailableException">O jogo está controlando a companheira (regra de controle).</exception>
    public Task<CommandReply> WaitAsync(
        string companionId,
        bool sandbox = false,
        double radiusM = 0,
        Vec3? position = null,
        CancellationToken ct = default)
    {
        if (!double.IsFinite(radiusM) || radiusM < 0)
        {
            throw new ArgumentException("raio inválido (use 0 ou um número positivo)", nameof(radiusM));
        }

        RequireFinite(position, nameof(position));
        return ControlAsync(
            NewRequest(companionId, r =>
            {
                r.Wait = new CompanionWait { Sandbox = sandbox, RadiusM = radiusM };
                if (position is not null)
                {
                    r.Wait.Position = position;
                }
            }),
            ct);
    }

    /// <summary>
    /// Ativa um objeto como o jogador faria (<c>companion.interact</c>, protocolo 1.9): anda até ele e usa — porta,
    /// alçapão, portão, alavanca, botão, baú (Minecraft); porta, alavanca, baú, corpo (Skyrim). Informe
    /// <paramref name="entityId"/> OU <paramref name="position"/>; os dois nulos = o mais perto à frente dela. A resposta
    /// só confirma que começou (<c>data.accepted</c>); o fim chega em <c>companion.action_finished</c> com
    /// <c>action = "interact"</c>: <c>target</c>, <c>kind</c> (<c>door</c>, <c>trapdoor</c>, <c>gate</c>,
    /// <c>lever</c>, <c>button</c>, <c>container</c>, <c>corpse</c>, <c>npc</c>, <c>other</c>), <c>state</c>
    /// (<c>open</c>/<c>closed</c>/<c>on</c>/<c>off</c>) e, na falha, <c>reason</c> (<c>not_found</c>, <c>too_far</c>,
    /// <c>unreachable</c>, <c>locked</c>, <c>interrupted</c>, <c>timeout</c>).
    /// </summary>
    /// <param name="companionId">A companheira.</param>
    /// <param name="entityId">A referência do objeto/entidade (nulo = usar <paramref name="position"/>).</param>
    /// <param name="position">O bloco/objeto no ponto.</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentException">Posição não finita.</exception>
    public Task<CommandReply> InteractAsync(
        string companionId,
        string? entityId = null,
        Vec3? position = null,
        CancellationToken ct = default)
    {
        RequireFinite(position, nameof(position));
        return ControlAsync(
            NewRequest(companionId, r =>
            {
                r.Interact = new CompanionInteract { EntityId = entityId?.Trim() ?? "" };
                if (position is not null)
                {
                    r.Interact.Position = position;
                }
            }),
            ct);
    }

    /// <summary>
    /// Usa uma habilidade do conjunto dela (<c>companion.abilities</c>, protocolo 1.9): feitiço, grito ou poção no
    /// Skyrim. Os nomes aceitos vêm em <c>params["list"]</c> da capacidade
    /// (<c>Capabilities.GetParam(CapabilityNames.CompanionAbilities, "list")?.AsStringList()</c>). Alvo:
    /// <paramref name="targetId"/> OU <paramref name="position"/>; os dois nulos = ela mesma (cura, buff) ou o alvo de
    /// combate atual. O fim chega em <c>companion.action_finished</c> com <c>action = "use_ability"</c>: <c>ability</c>,
    /// <c>target</c> e, na falha, <c>reason</c> (<c>unknown_ability</c>, <c>no_magicka</c>, <c>cooldown</c>,
    /// <c>no_target</c>, <c>interrupted</c>).
    /// </summary>
    /// <param name="companionId">A companheira.</param>
    /// <param name="ability">O nome da habilidade.</param>
    /// <param name="targetId">O alvo (nulo = ela mesma ou o alvo de combate).</param>
    /// <param name="position">Um ponto (alvo no chão).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentException">Habilidade vazia ou posição não finita.</exception>
    public Task<CommandReply> UseAbilityAsync(
        string companionId,
        string ability,
        string? targetId = null,
        Vec3? position = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ability);
        RequireFinite(position, nameof(position));
        return ControlAsync(
            NewRequest(companionId, r =>
            {
                r.UseAbility = new CompanionUseAbility { Ability = ability.Trim(), TargetId = targetId?.Trim() ?? "" };
                if (position is not null)
                {
                    r.UseAbility.Position = position;
                }
            }),
            ct);
    }

    /// <summary>
    /// Troca a aparência (<c>companion.appearance</c>, protocolo 1.9). Os nomes aceitos vêm em <c>params["avatars"]</c>
    /// da capacidade (Minecraft: os presets de cores do corpo; Skyrim: os avatares do <c>ModBridge.esp</c>); vazio/nulo =
    /// o padrão. Resposta imediata com <c>data.avatar</c>. Nome fora da lista: <see cref="ModBridgeInvalidArgumentException"/>
    /// (mensagem com <c>unknown_avatar</c>).
    /// </summary>
    /// <param name="companionId">A companheira.</param>
    /// <param name="avatar">O nome do avatar (nulo/vazio = o padrão).</param>
    /// <param name="ct">Cancelamento.</param>
    public Task<CommandReply> SetAppearanceAsync(string companionId, string? avatar, CancellationToken ct = default) =>
        ControlAsync(
            NewRequest(companionId, r => r.Appearance = new CompanionAppearance { Avatar = avatar?.Trim() ?? "" }),
            ct);

    /// <summary>
    /// Um pedaço do SOM de uma fala, tocado pelo jogo na posição da companheira (<c>companion.voice</c>, protocolo 1.10).
    /// Quem usa é a voz do Studio (<c>ctx.Voice</c>); o texto continua com <see cref="SayAsync"/>. A resposta traz
    /// <c>data.owner</c> (o dono vai ouvir pelo jogo) e <c>data.listeners</c>.
    /// </summary>
    /// <param name="companionId">A companheira.</param>
    /// <param name="chunk">O pedaço.</param>
    /// <param name="ct">Cancelamento.</param>
    public Task<CommandReply> SendVoiceAsync(string companionId, CompanionVoiceChunk chunk, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return ControlAsync(NewRequest(companionId, r => r.Voice = chunk), ct);
    }

    /// <summary>
    /// A capacidade que uma ação do <c>ControlCompanion</c> exige: <c>equip</c> → <c>companion.inventory</c>,
    /// <c>break_block</c> → <c>companion.dig</c> (protocolo 1.8), <c>craft</c>/<c>place</c> → <c>companion.craft</c> e
    /// protocolo 1.9: <c>interact</c> → <c>companion.interact</c>, <c>use_ability</c> → <c>companion.abilities</c>,
    /// <c>appearance</c> → <c>companion.appearance</c>; protocolo 1.10: <c>voice</c> → <c>companion.voice</c>; as demais (inclusive sem ação, <c>walk</c>, <c>wait</c>,
    /// <c>rename</c> e <c>expression</c>) → <c>companion.control</c>. As
    /// aposentadas no 1.8 (<c>mine</c>, <c>explore</c>, <c>obtain</c>, <c>staircase</c>) devolvem
    /// <see cref="CapabilityNames.Retired"/>, que nenhum jogo declara. Útil para conferir antes
    /// (<c>session.Capabilities.Has(CompanionApi.CapabilityFor(req))</c>).
    /// </summary>
    /// <param name="request">A ação.</param>
    public static string CapabilityFor(ControlCompanionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.ActionCase switch
        {
            ControlCompanionRequest.ActionOneofCase.Equip => CapabilityNames.CompanionInventory,
            ControlCompanionRequest.ActionOneofCase.BreakBlock => CapabilityNames.CompanionDig,
            ControlCompanionRequest.ActionOneofCase.Interact => CapabilityNames.CompanionInteract,
            ControlCompanionRequest.ActionOneofCase.UseAbility => CapabilityNames.CompanionAbilities,
            ControlCompanionRequest.ActionOneofCase.Appearance => CapabilityNames.CompanionAppearance,
            ControlCompanionRequest.ActionOneofCase.Voice => CapabilityNames.CompanionVoice,
            ControlCompanionRequest.ActionOneofCase.Craft or ControlCompanionRequest.ActionOneofCase.Place =>
                CapabilityNames.CompanionCraft,
            ControlCompanionRequest.ActionOneofCase.Mine
                or ControlCompanionRequest.ActionOneofCase.Explore
                or ControlCompanionRequest.ActionOneofCase.Obtain
                or ControlCompanionRequest.ActionOneofCase.Staircase => CapabilityNames.Retired,
            _ => CapabilityNames.CompanionControl,
        };
    }

    /// <summary>Posição opcional: se vier, finita.</summary>
    private static void RequireFinite(Vec3? position, string paramName)
    {
        if (position is not null
            && (!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z)))
        {
            throw new ArgumentException("posição inválida (NaN/infinito)", paramName);
        }
    }

    /// <summary>Distância válida e positiva, senão 0 (= o padrão do jogo).</summary>
    private static double PositiveOrZero(double value) => double.IsFinite(value) && value > 0 ? value : 0;

    private ControlCompanionRequest NewRequest(string companionId, Action<ControlCompanionRequest> configure)
    {
        ArgumentException.ThrowIfNullOrEmpty(companionId);
        var request = new ControlCompanionRequest { Session = SessionId, CompanionId = companionId };
        configure(request);
        return request;
    }
}
