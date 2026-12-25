using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Protocolo 1.7 (docs/CONTRACTS.md §20): piloto automático do protagonista — o próprio jogador age sozinho, como um
/// jogador de verdade. Duas capacidades: <see cref="CapabilityNames.PlayerAutopilot"/> (o que DIRIGE o personagem com
/// teclas e mira: <see cref="WalkAsync"/>, <see cref="MineBlockAsync"/>, <see cref="PlaceAsync"/>,
/// <see cref="EatAsync"/>, <see cref="CollectAsync"/>; no Minecraft, lado cliente) e
/// <see cref="CapabilityNames.PlayerTasks"/> (o que é CALCULADO no mundo: <see cref="PathAsync"/>,
/// <see cref="CraftAsync(string, int, CancellationToken)"/>, <see cref="SmeltAsync"/>; no Minecraft, lado servidor). Protocolo 1.8: o <c>scan</c> e o
/// caminho que cava/constrói foram aposentados — procurar e planejar caminho é do host (<c>World.GetBlocks</c> e a
/// biblioteca <c>ModBridge.Voxels</c>).
/// <see cref="StopTasksAsync"/> vai aos dois lados.
/// <para>
/// As ações longas (<c>walk</c>, <c>mine_block</c>, <c>collect</c>, <c>eat</c>) respondem na hora (<c>accepted</c>) e
/// terminam com o evento <see cref="EventTypes.PlayerTaskFinished"/> (<c>action</c>, <c>success</c>, <c>reason</c>
/// e os dados da ação), com o andamento em <see cref="EventTypes.PlayerTaskProgress"/>. Uma ação longa nova termina a
/// anterior (<c>reason = "interrupted"</c>). As demais respondem com o resultado (<see cref="PlayerTaskReplies"/>
/// lê as respostas: <c>reply.ToPathResult()</c>, <c>reply.ToCraftResult()</c>).
/// </para>
/// <code>
/// var path = (await ctx.Session.Player.PathAsync(alvo, arriveDistance: 2, ct: ct)).ToPathResult();
/// if (path.Reachable)
///     await ctx.Session.Player.WalkAsync(path.Points, sprint: true, ct: ct); // fim em player.task_finished
/// </code>
/// </summary>
public sealed partial class PlayerApi
{
    /// <summary>
    /// Caminho A PÉ do jogador até <paramref name="target"/>, calculado pela navegação do próprio jogo
    /// (<c>player.tasks</c>; no Minecraft, no servidor, com água cara e lava/fogo/dano proibidos). É opcional: o host tem o
    /// seu (<c>VoxelPathfinder</c> de <c>ModBridge.Voxels</c>, que também cava e constrói). Não anda: devolve os pontos
    /// para <see cref="WalkAsync"/>. Leia com <see cref="PlayerTaskReplies.ToPathResult"/>: <c>points</c>,
    /// <c>reachable</c> e <c>length</c>. Sem caminho, <c>reachable = false</c> e <c>reason</c> (a resposta continua OK).
    /// </summary>
    /// <param name="target">Aonde chegar.</param>
    /// <param name="arriveDistance">Chegar a até esta distância do alvo, em metros (0 = o jogo decide: o próprio ponto,
    /// ou ao lado dele se for um bloco).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> nulo.</exception>
    /// <exception cref="ArgumentException"><paramref name="target"/> com valores não finitos.</exception>
    public Task<CommandReply> PathAsync(Vec3 target, double arriveDistance = 0, CancellationToken ct = default)
    {
        RequireFinite(target, nameof(target));
        return TaskAsync(
            NewTask(r => r.Path = new PlayerPath { Target = target, ArriveM = PositiveOrZero(arriveDistance) }),
            ct);
    }

    /// <summary>
    /// Anda pelos pontos, em ordem, como um jogador (<c>player.autopilot</c>; no Minecraft, o cliente mira e segura as
    /// teclas, pula degraus e nada). Responde na hora; o andamento chega em <c>player.task_progress</c>
    /// (<c>step = "ponto"</c>, <c>detail = "2/5"</c>) e o fim em <c>player.task_finished</c> com <c>position</c>,
    /// <c>reached</c> (pontos alcançados) e <c>distance</c>; falha <c>stuck</c> (não avança), <c>timeout</c>,
    /// <c>stopped</c> ou <c>interrupted</c>.
    /// </summary>
    /// <param name="points">Os pontos (ex.: os de <see cref="PathAsync"/>); ao menos um.</param>
    /// <param name="arriveDistance">Distância para dar o último ponto como alcançado (0 = padrão do jogo, ~0,5 m).</param>
    /// <param name="sprint">Correr.</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentNullException"><paramref name="points"/> nulo.</exception>
    /// <exception cref="ArgumentException">Nenhum ponto, ponto nulo ou com valores não finitos.</exception>
    public Task<CommandReply> WalkAsync(
        IEnumerable<Vec3> points,
        double arriveDistance = 0,
        bool sprint = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(points);
        var list = points.ToList();
        if (list.Count == 0)
        {
            throw new ArgumentException("informe ao menos um ponto", nameof(points));
        }

        foreach (var p in list)
        {
            RequireFinite(p, nameof(points));
        }

        var walk = new PlayerWalk { ArriveM = PositiveOrZero(arriveDistance), Sprint = sprint };
        walk.Points.AddRange(list);
        return TaskAsync(NewTask(r => r.Walk = walk), ct);
    }

    /// <summary>
    /// Quebra um bloco como um jogador (<c>player.autopilot</c>): mira, escolhe a ferramenta certa da barra e segura o
    /// ataque até quebrar. Não anda até o bloco (use <see cref="PathAsync"/> + <see cref="WalkAsync"/> antes): longe do
    /// alcance termina com <c>too_far</c>. Responde na hora; o fim chega em <c>player.task_finished</c> com
    /// <c>block</c>, <c>position</c>, <c>drop</c> (<c>"id xN"</c>), <c>collected</c> e <c>tool</c>; falha
    /// <c>missing_tool</c> (com <c>needed</c>, ex.: <c>"stone_pickaxe"</c>), <c>protected</c> (bloco de construção ou
    /// zona protegida), <c>no_block</c>, <c>too_far</c>...
    /// </summary>
    /// <param name="position">O bloco.</param>
    /// <param name="collect">Pegar o que cair (padrão: sim).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentNullException"><paramref name="position"/> nulo.</exception>
    public Task<CommandReply> MineBlockAsync(Vec3 position, bool collect = true, CancellationToken ct = default)
    {
        RequireFinite(position, nameof(position));
        return TaskAsync(NewTask(r => r.MineBlock = new PlayerMineBlock { Position = position, Collect = collect }), ct);
    }

    /// <summary>
    /// Coloca um bloco do inventário (<c>player.autopilot</c>): seleciona o bloco e usa na face (torre, ponte, tocha).
    /// Responde quando terminou: <c>block</c>, <c>position</c>, <c>face</c>. Sem o bloco no inventário =
    /// <see cref="ModBridgeNotFoundException"/>; lugar ocupado, sem apoio ou fora do alcance =
    /// <see cref="ModBridgeInvalidArgumentException"/>.
    /// </summary>
    /// <param name="position">Onde pôr o bloco.</param>
    /// <param name="block">ID do bloco/item (ex.: <c>"minecraft:cobblestone"</c>, <c>"torch"</c>).</param>
    /// <param name="face">Face de apoio (<see cref="PlaceFaces"/>; nulo/vazio = a melhor).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentException">Bloco vazio ou face desconhecida.</exception>
    public Task<CommandReply> PlaceAsync(Vec3 position, string block, string? face = null, CancellationToken ct = default)
    {
        RequireFinite(position, nameof(position));
        ArgumentException.ThrowIfNullOrWhiteSpace(block);
        var normalized = (face ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Length > 0 && !PlaceFaces.All.Contains(normalized))
        {
            throw new ArgumentException(
                $"face desconhecida: \"{face}\" (use {string.Join(", ", PlaceFaces.All)} ou vazio = a melhor)",
                nameof(face));
        }

        return TaskAsync(
            NewTask(r => r.Place = new PlayerPlace { Position = position, Block = block.Trim(), Face = normalized }),
            ct);
    }

    /// <summary>
    /// Come (<c>player.autopilot</c>): seleciona a comida e segura "usar". Responde na hora (<c>item</c> escolhido); o
    /// fim chega em <c>player.task_finished</c> com <c>item</c>, <c>food</c> (fome depois) e <c>nutrition</c>; falha
    /// <c>not_hungry</c> ou <c>no_food</c>. Sem comida no inventário = <see cref="ModBridgeNotFoundException"/>.
    /// </summary>
    /// <param name="item">A comida (nulo/vazio = a que mais sacia).</param>
    /// <param name="ct">Cancelamento.</param>
    public Task<CommandReply> EatAsync(string? item = null, CancellationToken ct = default) =>
        TaskAsync(NewTask(r => r.Eat = new PlayerEat { Item = item?.Trim() ?? string.Empty }), ct);

    /// <summary>
    /// Pega os itens do chão em volta (<c>player.autopilot</c>): anda por cima de cada um, do mais perto ao mais longe.
    /// Responde na hora (<c>found</c>); o fim chega em <c>player.task_finished</c> com <c>items</c> (lista
    /// <c>"id xN"</c>) e <c>collected</c>; falha <c>nothing_found</c>, <c>unreachable</c> ou <c>inventory_full</c>.
    /// </summary>
    /// <param name="radius">Raio em metros (0 = padrão do jogo).</param>
    /// <param name="ct">Cancelamento.</param>
    public Task<CommandReply> CollectAsync(double radius = 0, CancellationToken ct = default) =>
        TaskAsync(NewTask(r => r.Collect = new PlayerCollect { RadiusM = PositiveOrZero(radius) }), ct);

    /// <summary>
    /// Ativa um objeto como o jogador (<c>player.autopilot</c>, protocolo 1.9): porta, alavanca, baú, corpo (Skyrim:
    /// como apertar E); no Minecraft, mira e clique direito no bloco/entidade. Informe <paramref name="entityId"/> OU
    /// <paramref name="position"/>; os dois nulos = o que está na mira. Não anda: chegue perto antes (<see cref="WalkAsync"/>).
    /// Responde na hora (<c>data.accepted</c>); o fim chega em <c>player.task_finished</c> com <c>action = "activate"</c>:
    /// <c>target</c>, <c>kind</c> (<c>door</c>, <c>container</c>, <c>lever</c>, <c>npc</c>...), <c>state</c>
    /// (<c>open</c>/<c>closed</c>/<c>on</c>/<c>off</c>); falha <c>not_found</c>, <c>too_far</c>, <c>locked</c>,
    /// <c>interrupted</c>, <c>timeout</c>.
    /// </summary>
    /// <param name="entityId">A referência do objeto/entidade (nulo = usar <paramref name="position"/>).</param>
    /// <param name="position">O bloco/objeto no ponto.</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentException">Posição não finita.</exception>
    public Task<CommandReply> ActivateAsync(string? entityId = null, Vec3? position = null, CancellationToken ct = default)
    {
        if (position is not null)
        {
            RequireFinite(position, nameof(position));
        }

        return TaskAsync(
            NewTask(r =>
            {
                r.Activate = new PlayerActivate { EntityId = entityId?.Trim() ?? string.Empty };
                if (position is not null)
                {
                    r.Activate.Position = position;
                }
            }),
            ct);
    }

    /// <summary>
    /// Fabrica no inventário do jogador (<c>player.tasks</c>; no Minecraft, no servidor): receita 3x3 exige mesa de
    /// trabalho a até 4 blocos. Não busca material. A resposta é sempre OK; leia com
    /// <see cref="PlayerTaskReplies.ToCraftResult"/>: <c>success</c>, <c>crafted</c> (<c>"id xN"</c>), <c>missing</c>
    /// (lista <c>"id xN"</c>, inclusive a mesa) e <c>reason</c> (<c>missing_materials</c>, <c>unknown_recipe</c>,
    /// <c>inventory_full</c>).
    /// </summary>
    /// <param name="item">ID do item (ex.: <c>"minecraft:stick"</c>, <c>"stone_pickaxe"</c>).</param>
    /// <param name="count">Quantos itens (menos de 1 = 1).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentException"><paramref name="item"/> vazio.</exception>
    public Task<CommandReply> CraftAsync(string item, int count = 1, CancellationToken ct = default) =>
        CraftAsync(item, count, station: null, ct);

    /// <summary>
    /// Protocolo 1.9 (complemento): <see cref="CraftAsync(string, int, CancellationToken)"/> numa estação de fabricação
    /// (<see cref="CraftStations"/> ou o id de um objeto do <c>World.GetObjectsAsync</c>; nulo/vazio = a mais perto
    /// que serve). Estação que não serve: <c>success = false</c>, <c>reason = "no_station"</c>.
    /// </summary>
    /// <param name="item">ID do item.</param>
    /// <param name="count">Quantos itens (menos de 1 = 1).</param>
    /// <param name="station">A estação (nulo = a mais perto que serve).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentException"><paramref name="item"/> vazio.</exception>
    public Task<CommandReply> CraftAsync(string item, int count, string? station, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(item);
        return TaskAsync(
            NewTask(r => r.Craft = new CompanionCraft
            {
                Item = item.Trim(),
                Count = Math.Max(1, count),
                Station = station?.Trim() ?? string.Empty,
            }),
            ct);
    }

    /// <summary>
    /// Funde numa fornalha perto (<c>player.tasks</c>; no Minecraft, no servidor): põe, espera e tira, com combustível
    /// do inventário. A resposta só chega quando terminar (o prazo cresce com <paramref name="count"/>, ~10 s por item);
    /// é sempre OK; leia com <see cref="PlayerTaskReplies.ToCraftResult"/>: <c>success</c>, <c>crafted</c>
    /// (ex.: <c>"minecraft:iron_ingot x3"</c>), <c>missing</c> e <c>reason</c> (<c>missing_materials</c>,
    /// <c>no_furnace</c>, <c>no_fuel</c>, <c>unknown_recipe</c>, <c>inventory_full</c>).
    /// </summary>
    /// <param name="item">O que fundir (ex.: <c>"raw_iron"</c>).</param>
    /// <param name="count">Quantos (menos de 1 = 1).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentException"><paramref name="item"/> vazio.</exception>
    public Task<CommandReply> SmeltAsync(string item, int count = 1, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(item);
        var items = Math.Max(1, count);
        var request = NewTask(r => r.Smelt = new PlayerSmelt { Item = item.Trim(), Count = items });
        var extra = SmeltExtra(items);
        return CommandAsync(
            o => Raw.Player.TaskAsync(request, o.Deadline is { } deadline ? o.WithDeadline(deadline + extra) : o),
            CapabilityFor(request),
            ct);
    }

    /// <summary>
    /// Para o piloto automático (<c>player.autopilot</c> ou <c>player.tasks</c>; vai aos dois lados): a ação longa em
    /// andamento termina com <c>reason = "stopped"</c> e as teclas são soltas. A resposta junta os dois lados:
    /// <c>autopilot_action</c> (a ação do cliente parada; vazio se nenhuma) e <c>keys_released</c>; <c>stopped</c> vem do
    /// lado que responder primeiro (o nome da ação no cliente, <c>true</c> no servidor) — não dependa do tipo dele.
    /// Para só o movimento manual, <see cref="StopAsync"/>.
    /// </summary>
    /// <param name="ct">Cancelamento.</param>
    public Task<CommandReply> StopTasksAsync(CancellationToken ct = default) =>
        TaskAsync(NewTask(r => r.Stop = new PlayerStop()), ct);

    /// <summary>
    /// Envia uma ação crua do piloto automático. <c>session</c> vazio é preenchido; a capacidade depende da ação
    /// (<see cref="CapabilityFor"/>).
    /// </summary>
    /// <param name="request">A ação.</param>
    /// <param name="ct">Cancelamento.</param>
    public Task<CommandReply> TaskAsync(PlayerTaskRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrEmpty(request.Session))
        {
            request.Session = SessionId;
        }

        var extra = request.ActionCase switch
        {
            PlayerTaskRequest.ActionOneofCase.Path => SearchExtra,
            PlayerTaskRequest.ActionOneofCase.Smelt => SmeltExtra(Math.Max(1, request.Smelt.Count)),
            _ => TimeSpan.Zero,
        };
        return CommandAsync(
            o => Raw.Player.TaskAsync(
                request,
                extra > TimeSpan.Zero && o.Deadline is { } deadline ? o.WithDeadline(deadline + extra) : o),
            CapabilityFor(request),
            ct);
    }

    /// <summary>
    /// A capacidade que uma ação do piloto automático exige: <c>walk</c>, <c>mine_block</c>, <c>place</c>,
    /// <c>eat</c>, <c>collect</c> e <c>activate</c> (protocolo 1.9) → <c>player.autopilot</c>; <c>path</c>, <c>craft</c> e <c>smelt</c> →
    /// <c>player.tasks</c>; <c>scan</c> (aposentado no 1.8) → <see cref="CapabilityNames.Retired"/>; <c>stop</c> (e sem
    /// ação) aceita qualquer uma das duas e devolve <c>player.autopilot</c> (confira com <see cref="CanStopTasks"/>).
    /// </summary>
    /// <param name="request">A ação.</param>
    public static string CapabilityFor(PlayerTaskRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.ActionCase switch
        {
            PlayerTaskRequest.ActionOneofCase.Path
                or PlayerTaskRequest.ActionOneofCase.Craft
                or PlayerTaskRequest.ActionOneofCase.Smelt => CapabilityNames.PlayerTasks,
            PlayerTaskRequest.ActionOneofCase.Scan => CapabilityNames.Retired,
            _ => CapabilityNames.PlayerAutopilot,
        };
    }

    /// <summary>
    /// O jogo aceita esta ação do piloto automático (<c>walk</c>, <c>activate</c>, <c>craft</c>...)? Exige a capacidade
    /// da ação (<see cref="CapabilityFor"/>) e, se o jogo declarou só parte delas em <c>params["actions"]</c> (CONTRACTS
    /// §22.10; ex.: Skyrim), que o nome esteja na lista. Sem a lista, valem todas.
    /// </summary>
    /// <param name="action">O nome da ação, como no contrato (<c>mine_block</c>, <c>activate</c>...).</param>
    public bool SupportsAction(string action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        var name = action.Trim().ToLowerInvariant();
        var capability = name is "path" or "craft" or "smelt" ? CapabilityNames.PlayerTasks : CapabilityNames.PlayerAutopilot;
        if (name == "stop")
        {
            return CanStopTasks;
        }

        if (!Session.Capabilities.Has(capability))
        {
            return false;
        }

        var listed = Session.Capabilities.GetParam(capability, "actions")?.AsStringList();
        return listed is null || listed.Count == 0 || listed.Any(a => string.Equals(a.Trim(), name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A sessão aceita <see cref="StopTasksAsync"/> (declara <c>player.autopilot</c> ou <c>player.tasks</c>)?</summary>
    public bool CanStopTasks =>
        Session.Capabilities.Has(CapabilityNames.PlayerAutopilot) || Session.Capabilities.Has(CapabilityNames.PlayerTasks);

    // Folgas de prazo iguais às do bridge (CONTRACTS §20): path + 8 s; smelt + 8 s + 10,5 s por item (até 64).
    private static readonly TimeSpan SearchExtra = TimeSpan.FromSeconds(8);

    private static TimeSpan SmeltExtra(int items) =>
        SearchExtra + TimeSpan.FromMilliseconds(10_500L * Math.Clamp(items, 1, 64));

    private static double PositiveOrZero(double value) => double.IsFinite(value) && value > 0 ? value : 0;

    private static void RequireFinite(Vec3 value, string paramName)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);
        if (!double.IsFinite(value.X) || !double.IsFinite(value.Y) || !double.IsFinite(value.Z))
        {
            throw new ArgumentException("posição com valores não finitos", paramName);
        }
    }

    private PlayerTaskRequest NewTask(Action<PlayerTaskRequest> configure)
    {
        var request = new PlayerTaskRequest { Session = SessionId };
        configure(request);
        return request;
    }
}

/// <summary>Nomes das ações do piloto automático (data <c>action</c> dos eventos <c>player.task_*</c>).</summary>
public static class PlayerTaskActions
{
    public const string Path = "path";
    public const string Walk = "walk";
    public const string MineBlock = "mine_block";
    public const string Place = "place";
    public const string Eat = "eat";
    public const string Collect = "collect";
    public const string Craft = "craft";
    public const string Smelt = "smelt";
    public const string Scan = "scan";
    public const string Stop = "stop";

    /// <summary>As ações longas (respondem na hora e terminam com <c>player.task_finished</c>).</summary>
    public static IReadOnlyList<string> Long { get; } = [Walk, MineBlock, Collect, Eat];
}

/// <summary>Motivos (<c>reason</c>) comuns das falhas do piloto automático.</summary>
public static class PlayerTaskReasons
{
    /// <summary>walk: não avançou (parede, buraco...).</summary>
    public const string Stuck = "stuck";

    /// <summary>mine_block: o bloco está fora do alcance das mãos.</summary>
    public const string TooFar = "too_far";

    /// <summary>mine_block: falta a ferramenta (data <c>needed</c>, ex.: <c>"stone_pickaxe"</c>).</summary>
    public const string MissingTool = "missing_tool";

    /// <summary>mine_block/path: bloco de construção, colado em construção ou em zona protegida.</summary>
    public const string Protected = "protected";

    /// <summary>mine_block: o bloco sumiu antes de quebrar.</summary>
    public const string NoBlock = "no_block";

    /// <summary>eat: a fome está cheia.</summary>
    public const string NotHungry = "not_hungry";

    /// <summary>eat: a comida acabou.</summary>
    public const string NoFood = "no_food";

    /// <summary>collect: nenhum item no raio.</summary>
    public const string NothingFound = "nothing_found";

    /// <summary>collect: havia itens, mas não deu para chegar neles.</summary>
    public const string Unreachable = "unreachable";

    /// <summary>collect/mine_block/craft/smelt: o inventário está cheio.</summary>
    public const string InventoryFull = "inventory_full";

    /// <summary>Ação longa: passou do prazo.</summary>
    public const string Timeout = "timeout";

    /// <summary>Ação longa: parada por <c>StopTasksAsync</c>.</summary>
    public const string Stopped = "stopped";

    /// <summary>Ação longa: outra ação longa começou.</summary>
    public const string Interrupted = "interrupted";

    /// <summary>craft/smelt: falta material (data <c>missing</c>).</summary>
    public const string MissingMaterials = "missing_materials";

    /// <summary>craft/smelt: o jogo não conhece a receita.</summary>
    public const string UnknownRecipe = "unknown_recipe";

    /// <summary>smelt: sem fornalha perto.</summary>
    public const string NoFurnace = "no_furnace";

    /// <summary>smelt: sem combustível.</summary>
    public const string NoFuel = "no_fuel";

    /// <summary>path: sem caminho.</summary>
    public const string NoPath = "no_path";

    /// <summary>path: precisa construir e <c>allowBuild</c> é falso.</summary>
    public const string NeedsBuild = "needs_build";

    /// <summary>path: precisa cavar e <c>allowDig</c> é falso.</summary>
    public const string NeedsDig = "needs_dig";
}

/// <summary>Faces aceitas por <see cref="PlayerApi.PlaceAsync"/> (vazio = a melhor).</summary>
public static class PlaceFaces
{
    public const string Up = "up";
    public const string Down = "down";
    public const string North = "north";
    public const string South = "south";
    public const string East = "east";
    public const string West = "west";

    /// <summary>Todas, na ordem.</summary>
    public static IReadOnlyList<string> All { get; } = [Up, Down, North, South, East, West];
}

/// <summary>Resultado de <see cref="PlayerApi.PathAsync"/>.</summary>
/// <param name="Points">Os pontos do caminho (sem a posição atual), para <see cref="PlayerApi.WalkAsync"/>.</param>
/// <param name="Reachable">Dá para chegar (com o que foi permitido).</param>
/// <param name="Length">Comprimento em metros.</param>
/// <param name="NeedsBuild">Precisa construir (torre/ponte).</param>
/// <param name="NeedsDig">Precisa cavar.</param>
/// <param name="Build">Blocos a colocar (posições).</param>
/// <param name="Dig">Blocos a quebrar (posições).</param>
/// <param name="Reason">Sem caminho: o motivo (<c>no_path</c>, <c>too_far</c>, <c>needs_build</c>, <c>needs_dig</c>,
/// <c>protected</c>); vazio se deu.</param>
public sealed record PlayerPathResult(
    IReadOnlyList<Vec3> Points,
    bool Reachable,
    double Length,
    bool NeedsBuild,
    bool NeedsDig,
    IReadOnlyList<Vec3> Build,
    IReadOnlyList<Vec3> Dig,
    string Reason);

/// <summary>Resultado de <see cref="PlayerApi.CraftAsync(string, int, CancellationToken)"/> e <see cref="PlayerApi.SmeltAsync"/>.</summary>
/// <param name="Success">Fabricou/fundiu.</param>
/// <param name="Crafted">O que saiu (<c>"id xN"</c>); vazio na falha.</param>
/// <param name="Count">Quantos itens saíram.</param>
/// <param name="Missing">O que falta (<c>"id xN"</c>; inclui a mesa/fornalha).</param>
/// <param name="Reason">Na falha, o motivo (<see cref="PlayerTaskReasons"/>); vazio se deu.</param>
public sealed record PlayerCraftResult(bool Success, string Crafted, int Count, IReadOnlyList<string> Missing, string Reason);

/// <summary>Leitura das respostas do piloto automático (protocolo 1.7).</summary>
public static class PlayerTaskReplies
{
    /// <summary>Lê a resposta de <see cref="PlayerApi.PathAsync"/>.</summary>
    public static PlayerPathResult ToPathResult(this CommandReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var d = reply.Data;
        return new PlayerPathResult(
            Vectors(Get(d, "points")),
            Get(d, "reachable")?.AsBool() ?? false,
            Get(d, "length")?.AsDouble() ?? 0,
            Get(d, "needs_build")?.AsBool() ?? false,
            Get(d, "needs_dig")?.AsBool() ?? false,
            Vectors(Get(d, "build")),
            Vectors(Get(d, "dig")),
            Get(d, "reason")?.AsString() ?? string.Empty);
    }

    /// <summary>Lê a resposta de <see cref="PlayerApi.CraftAsync(string, int, CancellationToken)"/> ou <see cref="PlayerApi.SmeltAsync"/>.</summary>
    public static PlayerCraftResult ToCraftResult(this CommandReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var d = reply.Data;
        var crafted = Get(d, "crafted")?.AsString() ?? string.Empty;
        return new PlayerCraftResult(
            Get(d, "success")?.AsBool() ?? crafted.Length > 0,
            crafted,
            (int)(Get(d, "count")?.AsLong() ?? 0),
            Get(d, "missing")?.AsStringList() ?? Array.Empty<string>(),
            Get(d, "reason")?.AsString() ?? string.Empty);
    }

    private static Value? Get(IDictionary<string, Value> data, string key) =>
        data.TryGetValue(key, out var v) ? v : null;

    /// <summary>Lista de vetores (cada item da lista; nunca a lista inteira como um vetor de 3 números).</summary>
    private static IReadOnlyList<Vec3> Vectors(Value? value)
    {
        if (value is null || value.KindCase != Value.KindOneofCase.ListValue)
        {
            return Array.Empty<Vec3>();
        }

        var list = new List<Vec3>(value.ListValue.Values.Count);
        foreach (var item in value.ListValue.Values)
        {
            if (item.AsVec3() is { } p)
            {
                list.Add(p);
            }
        }

        return list;
    }

    private static IEnumerable<IDictionary<string, Value>> Maps(Value? value)
    {
        if (value is null || value.KindCase != Value.KindOneofCase.ListValue)
        {
            yield break;
        }

        foreach (var item in value.ListValue.Values)
        {
            if (item.KindCase == Value.KindOneofCase.MapValue)
            {
                yield return item.MapValue.Fields;
            }
        }
    }
}
