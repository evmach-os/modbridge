using System.Diagnostics;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using ModBridge.Llm;
using ModBridge.Sdk;
using InventoryItem = ModBridge.Protocol.V1.InventoryItem;
using InventoryState = ModBridge.Protocol.V1.InventoryState;
using Vec3 = ModBridge.Protocol.V1.Vec3;

namespace ModBridge.Ai;

/// <summary>Uma ferramenta de jogo que a IA usou (ou simulou, em <see cref="GameToolset.DryRun"/>).</summary>
/// <param name="Name">Nome da ferramenta (ex.: <c>andar_ate</c>).</param>
/// <param name="ArgumentsJson">Argumentos que a IA mandou (JSON).</param>
/// <param name="Result">O que voltou para a IA (<c>ok: ...</c>, <c>erro: ...</c> ou <c>simulado: ...</c>).</param>
/// <param name="Executed">Foi executada no jogo (falso em <see cref="GameToolset.DryRun"/>).</param>
/// <param name="Elapsed">Duração.</param>
/// <param name="Error">O erro, quando o resultado foi <c>erro: ...</c>.</param>
public sealed record AiToolCallRecord(string Name, string ArgumentsJson, string Result, bool Executed, TimeSpan Elapsed, string? Error);

/// <summary>
/// Ferramentas de jogo para a IA (companheiro, NPC ou jogador): só entram as que a sessão consegue fazer
/// (capacidades). Erro do SDK vira o resultado <c>"erro: &lt;mensagem&gt;"</c> para a IA — nunca exceção. Monte um
/// conjunto por pedido (guarda os delegates de <see cref="Add{TArgs}"/>). <see cref="WithMemory"/> soma as
/// ferramentas da memória do personagem (<c>lembrar</c>, <c>anotar</c>, <c>guardar_fato</c>, <c>opiniao</c>).
/// </summary>
/// <example>
/// <code>
/// var tools = GameToolset.ForCompanion(ctx.Session, liaId).Except("atacar");
/// var r = await ctx.Ai().Prompt("Ajude o jogador.").WithContext().WithGameTools(tools).SendAsync(ct);
/// </code>
/// </example>
public sealed partial class GameToolset
{
    private const string EmptySchema = "{\"type\":\"object\",\"properties\":{},\"additionalProperties\":false}";

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly GameSession _session;
    private readonly List<ToolDefinition> _tools = [];
    private readonly HashSet<string> _except = new(StringComparer.Ordinal);
    private HashSet<string>? _only;

    private GameToolset(GameSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
    }

    /// <summary>Não executa nada no jogo: responde <c>"simulado: ..."</c> e registra (<c>ver_arredores</c> continua valendo).</summary>
    public bool DryRun { get; set; }

    /// <summary>
    /// Verdadeiro depois de uma rodada = a resposta da IA acaba ali (<see cref="LlmToolbox.StopWhen"/>): para ferramentas
    /// que só encomendam a ação, com a fala do resultado por conta do script. Nulo = a IA sempre responde depois delas.
    /// </summary>
    public Func<bool>? StopWhen { get; set; }

    /// <summary>Nomes das ferramentas disponíveis nesta sessão (capacidades, <see cref="Only"/> e <see cref="Except"/>).</summary>
    public IReadOnlyList<string> Names => Available().Select(t => t.Name).ToList();

    /// <summary>
    /// Ferramentas de um companheiro (<c>companion.control</c>): <c>andar_ate</c>, <c>seguir</c>, <c>parar</c>,
    /// <c>falar</c>, <c>olhar_para</c>, <c>atacar</c>, <c>pegar_item</c>, <c>entregar_item</c>, <c>animacao</c> e
    /// <c>ver_arredores</c>; protocolo 1.4: <c>inventario_parceiro</c> (<c>companion.inventory</c>, só leitura) e
    /// <c>equipar</c> (<c>companion.inventory</c>); protocolo 1.5: <c>mudar_nome</c> (<c>companion.control</c>);
    /// protocolo 1.6: <c>fabricar</c> e <c>colocar</c> (<c>companion.craft</c>), <c>expressao</c> e <c>mudar_cor</c>
    /// (<c>companion.control</c>); protocolo 1.8, feitas pelo host: <c>minerar</c>, <c>obter</c>, <c>cavar_escada</c>,
    /// <c>cavar_tunel</c> e <c>quebrar_bloco</c> (<c>companion.dig</c>), <c>procurar</c> e <c>vir_ate</c>
    /// (<c>world.blocks</c>); protocolo 1.9: <c>esperar</c> (<c>companion.control</c>), <c>interagir</c>
    /// (<c>companion.interact</c>), <c>usar_habilidade</c> (<c>companion.abilities</c>; a lista sai de
    /// <c>params["list"]</c>) e <c>mudar_aparencia</c> (<c>companion.appearance</c>; a lista sai de
    /// <c>params["avatars"]</c>).
    /// </summary>
    public static GameToolset ForCompanion(GameSession session, string companionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(companionId);
        var set = new GameToolset(session);
        set.AddCompanionTools(companionId);
        return set;
    }

    /// <summary>
    /// Ferramentas de um NPC: <c>andar_ate</c>, <c>seguir</c>, <c>parar_de_seguir</c>, <c>atacar</c>,
    /// <c>limpar_alvo</c>, <c>olhar_para</c>, <c>animacao</c>, <c>falar</c> e <c>ver_arredores</c> (cada uma com a
    /// capacidade <c>npc.*</c> dela).
    /// </summary>
    public static GameToolset ForNpc(GameSession session, string npcId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(npcId);
        var set = new GameToolset(session);
        set.AddNpcTools(npcId);
        return set;
    }

    /// <summary>
    /// Ferramentas do jogador (<paramref name="playerId"/> nulo = o local): <c>andar</c>, <c>parar</c>, <c>pular</c>,
    /// <c>olhar_para</c>, <c>virar</c>, <c>atacar</c>, <c>usar_item</c>, <c>falar_no_chat</c>, <c>inventario</c>
    /// (<c>player.inventory</c>, só leitura), <c>selecionar_slot</c> (<c>player.equip</c>), <c>ver_arredores</c> e, no
    /// protocolo 1.9, <c>ativar</c> (<c>player.autopilot</c>: porta, alavanca, baú, corpo).
    /// </summary>
    public static GameToolset ForPlayer(GameSession session, string? playerId = null)
    {
        var set = new GameToolset(session);
        set.AddPlayerTools(string.IsNullOrWhiteSpace(playerId) ? null : playerId);
        return set;
    }

    /// <summary>Um conjunto vazio (para só ferramentas próprias, com <see cref="Add{TArgs}"/>).</summary>
    public static GameToolset Empty(GameSession session) => new(session);

    /// <summary>Fica só com estas ferramentas.</summary>
    public GameToolset Only(params string[] names)
    {
        _only = new HashSet<string>(names ?? [], StringComparer.Ordinal);
        return this;
    }

    /// <summary>Tira estas ferramentas.</summary>
    public GameToolset Except(params string[] names)
    {
        foreach (var name in names ?? [])
        {
            _except.Add(name);
        }

        return this;
    }

    /// <summary>
    /// Uma ferramenta própria (argumentos num <c>record</c>; o esquema sai do tipo, nomes em camelCase). Exceção do
    /// delegate vira <c>"erro: ..."</c> para a IA. Mesmo nome = substitui.
    /// </summary>
    public GameToolset Add<TArgs>(string name, string description, Func<TArgs, CancellationToken, Task<string>> run)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(run);
        Define(name.Trim(), null, description ?? "", run);
        _memoryTools.Remove(name.Trim());
        return this;
    }

    /// <summary>
    /// Como <see cref="Add{TArgs}"/>, com um JSON Schema pronto: <paramref name="run"/> recebe os argumentos como vieram
    /// (scripts em Lua e TypeScript).
    /// </summary>
    public GameToolset AddJson(string name, string description, string jsonSchema, Func<JsonElement, CancellationToken, Task<string>> run)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(jsonSchema);
        ArgumentNullException.ThrowIfNull(run);
        Define(name.Trim(), null, description ?? "", run, schemaOverride: jsonSchema);
        _memoryTools.Remove(name.Trim());
        return this;
    }

    /// <summary>
    /// A caixa de ferramentas para o motor (montada a cada pedido). <paramref name="onCall"/> recebe cada uso (rastro).
    /// </summary>
    public LlmToolbox ToToolbox(Action<AiToolCallRecord>? onCall = null)
    {
        var toolbox = new LlmToolbox { StopWhen = StopWhen };
        foreach (var tool in Available())
        {
            var name = tool.Name;
            toolbox.Add(name, tool.Description, tool.SchemaProvider?.Invoke() ?? tool.Schema, (json, ct) => InvokeAsync(name, json, onCall, ct));
        }

        return toolbox;
    }

    /// <summary>O esquema JSON que vai para o motor (como em <see cref="ToToolbox"/>), ou nulo se a ferramenta não está disponível.</summary>
    internal string? SchemaOf(string name) =>
        Available().FirstOrDefault(t => t.Name == name) is { } tool ? tool.SchemaProvider?.Invoke() ?? tool.Schema : null;

    /// <summary>Executa uma ferramenta pelo nome (como se a IA tivesse pedido). Nunca lança, exceto cancelamento.</summary>
    internal async Task<string> InvokeAsync(string name, string? argumentsJson, Action<AiToolCallRecord>? onCall, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var json = NormalizeIds(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var tool = Available().FirstOrDefault(t => t.Name == name);
        string result;
        var executed = false;
        if (tool is null)
        {
            result = $"erro: a ferramenta \"{name}\" não está disponível";
        }
        else if (DryRun && !tool.ReadOnly)
        {
            result = $"simulado: {name} {Compact(json)}";
        }
        else
        {
            result = await tool.Run(json, ct).ConfigureAwait(false);
            executed = true;
        }

        if (onCall is not null)
        {
            var error = result.StartsWith("erro", StringComparison.Ordinal) ? result : null;
            try
            {
                onCall(new AiToolCallRecord(name, json, result, executed, Stopwatch.GetElapsedTime(started), error));
            }
            catch (Exception)
            {
                // o registro não pode atrapalhar a resposta da IA
            }
        }

        return result;
    }

    // ─── conjuntos ────────────────────────────────────────────────────────────────────────────

    private void AddCompanionTools(string id)
    {
        var s = _session;
        const string cap = CapabilityNames.CompanionControl;
        Define<MoveToArgs>("andar_ate", cap, "Anda até o ponto (x, y, z), em metros. speed opcional (1 = normal).", async (a, ct) =>
        {
            await s.Companions.MoveToAsync(id, new Vec3(a.X, a.Y, a.Z), a.Speed is > 0 ? a.Speed.Value : 1.0, ct).ConfigureAwait(false);
            return $"ok: andando até {Point(a.X, a.Y, a.Z)}";
        });
        Define<FollowArgs>("seguir", cap, "Segue uma entidade (targetId; vazio = o dono), a distance metros (opcional).", async (a, ct) =>
        {
            var min = a.Distance is > 0 ? a.Distance.Value : 2;
            var target = string.IsNullOrWhiteSpace(a.TargetId) ? null : a.TargetId.Trim();
            if (target is not null && await IsSelfAsync(s, id, target, ct).ConfigureAwait(false))
            {
                // o modelo às vezes manda o companheiro "seguir" a si mesmo (o próprio nome): vale como seguir o dono
                target = null;
            }

            await s.Companions.FollowAsync(id, target, min, Math.Max(64, min * 2), 1.0, ct).ConfigureAwait(false);
            return $"ok: seguindo {target ?? "o dono"}";
        });
        Define<NoArgs>("parar", cap, "Para a ação atual (e o trabalho do host: minerar, obter, cavar...).", async (_, ct) =>
        {
            ModBridge.Voxels.VoxelJobs.Stop(s, id);
            await s.Companions.StopAsync(id, ct).ConfigureAwait(false);
            return "ok: parado";
        });
        Define<SayArgs>("falar", cap, "Fala um texto curto em voz alta (text).", async (a, ct) =>
        {
            if (string.IsNullOrWhiteSpace(a.Text))
            {
                return "erro: informe text";
            }

            await s.Companions.SayAsync(id, a.Text.Trim(), 0, ct).ConfigureAwait(false);
            return $"ok: disse \"{a.Text.Trim()}\"";
        });
        Define<LookAtArgs>("olhar_para", cap, "Olha para uma entidade (targetId) ou para um ponto (x, y, z).", async (a, ct) =>
        {
            if (!string.IsNullOrWhiteSpace(a.TargetId))
            {
                await s.Companions.LookAtEntityAsync(id, a.TargetId.Trim(), ct).ConfigureAwait(false);
                return $"ok: olhando para {a.TargetId.Trim()}";
            }

            if (a.X is { } x && a.Y is { } y && a.Z is { } z)
            {
                await s.Companions.LookAtAsync(id, new Vec3(x, y, z), ct).ConfigureAwait(false);
                return $"ok: olhando para {Point(x, y, z)}";
            }

            return "erro: informe targetId ou x, y e z";
        });
        Define<TargetArgs>("atacar", cap, "Ataca a entidade targetId.", async (a, ct) =>
        {
            if (string.IsNullOrWhiteSpace(a.TargetId))
            {
                return "erro: informe targetId";
            }

            await s.Companions.AttackAsync(id, a.TargetId.Trim(), ct).ConfigureAwait(false);
            return $"ok: atacando {a.TargetId.Trim()}";
        });
        Define<PickUpArgs>("pegar_item", cap, "Pega um item do chão: item (tipo) ou entityId; os dois vazios = o mais próximo.", async (a, ct) =>
        {
            var item = Blank(a.Item);
            var entity = Blank(a.EntityId);
            await s.Companions.PickUpAsync(id, item, entity, 8, ct).ConfigureAwait(false);
            return $"ok: pegando {item ?? entity ?? "o item mais próximo"}";
        });
        Define<GiveArgs>("entregar_item", cap, "Entrega um item (item; vazio = o último que você pegou) a targetId (vazio = o dono); count 0 = a pilha toda.", async (a, ct) =>
        {
            var target = Blank(a.TargetId);
            var item = Blank(a.Item);
            await s.Companions.GiveAsync(id, target, item, Math.Max(0, a.Count ?? 0), ct).ConfigureAwait(false);
            return $"ok: entregando {item ?? "o último item que pegou"} para {target ?? "o dono"}";
        });
        AddCompanionItemTools(id);
        AddCompanionNameTool(id);
        AddCompanionTaskTools(id);
        AddCompanionWorldTools(id);
        AddCompanionRpgTools(id);
        AddObjectTools();
        Define<AnimationArgs>("animacao", cap, "Toca uma animação pelo nome (name).", async (a, ct) =>
        {
            if (string.IsNullOrWhiteSpace(a.Name))
            {
                return "erro: informe name";
            }

            await s.Companions.PlayAnimationAsync(id, a.Name.Trim(), false, default, ct).ConfigureAwait(false);
            return $"ok: animação {a.Name.Trim()}";
        });
        AddLookAround(id);
    }

    private void AddNpcTools(string id)
    {
        var s = _session;
        Define<MoveToArgs>("andar_ate", CapabilityNames.NpcMoveTo, "Anda até o ponto (x, y, z), em metros. speed opcional (1 = normal).", async (a, ct) =>
        {
            await s.Npcs.MoveToAsync(id, new Vec3(a.X, a.Y, a.Z), a.Speed is > 0 ? a.Speed.Value : 1.0, 0, ct).ConfigureAwait(false);
            return $"ok: andando até {Point(a.X, a.Y, a.Z)}";
        });
        Define<FollowArgs>("seguir", CapabilityNames.NpcFollow, "Segue uma entidade (targetId; vazio = o jogador), a distance metros (opcional).", async (a, ct) =>
        {
            var target = Blank(a.TargetId);
            if (target is null)
            {
                if (!s.Capabilities.Has(CapabilityNames.PlayerQuery))
                {
                    return "erro: informe targetId";
                }

                target = (await s.Player.GetLocalAsync(ct).ConfigureAwait(false)).Id;
            }

            var min = a.Distance is > 0 ? a.Distance.Value : 2;
            await s.Npcs.FollowAsync(id, target, min, Math.Max(16, min * 2), 1.0, ct).ConfigureAwait(false);
            return $"ok: seguindo {target}";
        });
        Define<NoArgs>("parar_de_seguir", CapabilityNames.NpcFollow, "Para de seguir.", async (_, ct) =>
        {
            await s.Npcs.StopFollowingAsync(id, ct).ConfigureAwait(false);
            return "ok: parou de seguir";
        });
        Define<TargetArgs>("atacar", CapabilityNames.NpcAttack, "Ataca a entidade targetId.", async (a, ct) =>
        {
            if (string.IsNullOrWhiteSpace(a.TargetId))
            {
                return "erro: informe targetId";
            }

            await s.Npcs.AttackAsync(id, a.TargetId.Trim(), ct).ConfigureAwait(false);
            return $"ok: atacando {a.TargetId.Trim()}";
        });
        Define<NoArgs>("limpar_alvo", CapabilityNames.NpcAttack, "Esquece o alvo de ataque.", async (_, ct) =>
        {
            await s.Npcs.ClearTargetAsync(id, ct).ConfigureAwait(false);
            return "ok: sem alvo";
        });
        Define<LookAtArgs>("olhar_para", CapabilityNames.NpcLookAt, "Olha para uma entidade (targetId) ou para um ponto (x, y, z).", async (a, ct) =>
        {
            if (!string.IsNullOrWhiteSpace(a.TargetId))
            {
                await s.Npcs.LookAtEntityAsync(id, a.TargetId.Trim(), ct).ConfigureAwait(false);
                return $"ok: olhando para {a.TargetId.Trim()}";
            }

            if (a.X is { } x && a.Y is { } y && a.Z is { } z)
            {
                await s.Npcs.LookAtAsync(id, new Vec3(x, y, z), ct).ConfigureAwait(false);
                return $"ok: olhando para {Point(x, y, z)}";
            }

            return "erro: informe targetId ou x, y e z";
        });
        Define<AnimationArgs>("animacao", CapabilityNames.NpcAnimation, "Toca uma animação pelo nome (name).", async (a, ct) =>
        {
            if (string.IsNullOrWhiteSpace(a.Name))
            {
                return "erro: informe name";
            }

            await s.Npcs.PlayAnimationAsync(id, a.Name.Trim(), false, default, ct).ConfigureAwait(false);
            return $"ok: animação {a.Name.Trim()}";
        });
        Define<SayArgs>("falar", CapabilityNames.NpcSay, "Fala um texto curto em voz alta (text).", async (a, ct) =>
        {
            if (string.IsNullOrWhiteSpace(a.Text))
            {
                return "erro: informe text";
            }

            await s.Npcs.SayAsync(id, a.Text.Trim(), 0, ct).ConfigureAwait(false);
            return $"ok: disse \"{a.Text.Trim()}\"";
        });
        AddLookAround(id);
    }

    private void AddPlayerTools(string? playerId)
    {
        var s = _session;
        Define<WalkArgs>(
            "andar",
            CapabilityNames.PlayerMovement,
            "Anda por durationMs ms (100 a 5000): forward e strafe de -1 a 1 (frente/trás, direita/esquerda); sprint opcional.",
            async (a, ct) =>
            {
                var forward = (float)Math.Clamp(double.IsFinite(a.Forward) ? a.Forward : 0, -1, 1);
                var strafe = (float)Math.Clamp(double.IsFinite(a.Strafe) ? a.Strafe : 0, -1, 1);
                var ms = Math.Clamp(a.DurationMs, 100, 5000);
                await s.Player.SetMovementAsync(forward, strafe, a.Sprint ?? false, false, TimeSpan.Zero, playerId, ct).ConfigureAwait(false);
                try
                {
                    await Task.Delay(ms, ct).ConfigureAwait(false);
                }
                finally
                {
                    await StopQuietlyAsync(s, playerId).ConfigureAwait(false);
                }

                return string.Create(CultureInfo.InvariantCulture, $"ok: andou {ms} ms (frente {forward:0.##}, lado {strafe:0.##})");
            });
        Define<NoArgs>("parar", CapabilityNames.PlayerMovement, "Solta o movimento.", async (_, ct) =>
        {
            await s.Player.StopAsync(playerId, ct).ConfigureAwait(false);
            return "ok: parado";
        });
        Define<NoArgs>("pular", CapabilityNames.PlayerJump, "Pula.", async (_, ct) =>
        {
            await s.Player.JumpAsync(playerId, ct).ConfigureAwait(false);
            return "ok: pulou";
        });
        Define<LookAtArgs>("olhar_para", CapabilityNames.PlayerLook, "Olha para uma entidade (targetId) ou para um ponto (x, y, z).", async (a, ct) =>
        {
            if (!string.IsNullOrWhiteSpace(a.TargetId))
            {
                await s.Player.LookAtEntityAsync(a.TargetId.Trim(), playerId, ct: ct).ConfigureAwait(false);
                return $"ok: olhando para {a.TargetId.Trim()}";
            }

            if (a.X is { } x && a.Y is { } y && a.Z is { } z)
            {
                await s.Player.LookAtAsync(new Vec3(x, y, z), playerId, ct: ct).ConfigureAwait(false);
                return $"ok: olhando para {Point(x, y, z)}";
            }

            return "erro: informe targetId ou x, y e z";
        });
        Define<TurnArgs>("virar", CapabilityNames.PlayerLook, "Gira a câmera: yawDelta e pitchDelta em graus.", async (a, ct) =>
        {
            var yaw = (float)(double.IsFinite(a.YawDelta) ? a.YawDelta : 0);
            var pitch = (float)(double.IsFinite(a.PitchDelta) ? a.PitchDelta : 0);
            await s.Player.TurnAsync(yaw, pitch, playerId, ct: ct).ConfigureAwait(false);
            return string.Create(CultureInfo.InvariantCulture, $"ok: virou {yaw:0.#}° na horizontal e {pitch:0.#}° na vertical");
        });
        Define<OptionalTargetArgs>("atacar", CapabilityNames.PlayerAttack, "Ataca targetId (vazio = o que estiver na mira).", async (a, ct) =>
        {
            var target = Blank(a.TargetId);
            await s.Player.AttackAsync(target, playerId, ct).ConfigureAwait(false);
            return $"ok: atacou {target ?? "o que estava na mira"}";
        });
        Define<UseItemArgs>("usar_item", CapabilityNames.PlayerUseItem, "Usa o item da mão (hand: main ou off; vazio = main).", async (a, ct) =>
        {
            var hand = string.Equals(Blank(a.Hand), "off", StringComparison.OrdinalIgnoreCase) ? "off" : "main";
            await s.Player.UseItemAsync(hand, default, playerId, ct).ConfigureAwait(false);
            return $"ok: usou o item ({hand})";
        });
        Define<SayArgs>("falar_no_chat", CapabilityNames.PlayerChat, "Escreve uma mensagem no chat (text). Comandos com / não são permitidos.", async (a, ct) =>
        {
            var text = a.Text?.Trim() ?? "";
            if (text.Length == 0)
            {
                return "erro: informe text";
            }

            if (text.StartsWith('/'))
            {
                return "erro: comandos (mensagens com /) não são permitidos";
            }

            await s.Player.ChatAsync(text, playerId, ct).ConfigureAwait(false);
            return $"ok: escreveu no chat \"{text}\"";
        });
        Define<NoArgs>(
            "inventario",
            CapabilityNames.PlayerInventory,
            "Mostra a barra de atalhos (slots a partir de 0 e o selecionado), as mãos, a armadura, a mochila e a fome.",
            async (_, ct) =>
            {
                var inventory = await s.Player.GetInventoryAsync(playerId, ct).ConfigureAwait(false);
                return DescribeInventory(inventory);
            },
            readOnly: true);
        Define<SelectSlotArgs>(
            "selecionar_slot",
            CapabilityNames.PlayerEquip,
            "Põe na mão o item de um slot da barra de atalhos (slot: 0 = o primeiro; veja os slots com inventario).",
            async (a, ct) =>
            {
                if (a.Slot < 0)
                {
                    return "erro: slot deve ser 0 ou mais";
                }

                var reply = await s.Player.SelectSlotAsync(a.Slot, playerId, ct).ConfigureAwait(false);
                var item = reply.Data.TryGetValue("item", out var value) ? Blank(value.AsString()) : null;
                return item is null
                    ? $"ok: slot {a.Slot} selecionado"
                    : $"ok: slot {a.Slot} selecionado ({item} na mão)";
            });
        AddPlayerRpgTools();
        AddObjectTools();
        AddLookAround(playerId);
    }

    /// <summary><c>ver_arredores</c>: jogador, mundo e o que está por perto do observador (só leitura; vale em DryRun).</summary>
    private void AddLookAround(string? observerId)
    {
        var s = _session;
        Define<NoArgs>(
            "ver_arredores",
            null,
            "Descreve o jogador, o mundo e o que está por perto (com os ids das entidades).",
            async (_, ct) =>
            {
                var text = await GameContextBuilder.BuildAsync(
                        s,
                        new EventMemory(),
                        GameContext.Player | GameContext.Nearby | GameContext.World,
                        new GameContextOptions { ObserverId = observerId },
                        ct)
                    .ConfigureAwait(false);
                return text.Length == 0 ? "nada a descrever" : text;
            },
            readOnly: true);
    }

    // ─── ajudantes ────────────────────────────────────────────────────────────────────────────

    private IEnumerable<ToolDefinition> Available()
    {
        var caps = _session.Capabilities;
        return _tools.Where(t =>
            (t.Capability is null || caps.Has(t.Capability))
            && (_only is null || _only.Contains(t.Name))
            && !_except.Contains(t.Name));
    }

    private void Define<TArgs>(
        string name,
        string? capability,
        string description,
        Func<TArgs, CancellationToken, Task<string>> run,
        bool readOnly = false,
        string? schemaOverride = null,
        Func<string>? schemaProvider = null)
    {
        var noArgs = typeof(TArgs) == typeof(NoArgs);
        var schema = schemaOverride ?? (noArgs ? EmptySchema : AiJson.SchemaFor(typeof(TArgs)));
        _tools.RemoveAll(t => t.Name == name);
        _tools.Add(new ToolDefinition(name, description, schema, capability, readOnly, schemaProvider, async (json, ct) =>
        {
            TArgs args;
            try
            {
                args = noArgs ? (TArgs)(object)NoArgs.Instance : AiJson.Deserialize<TArgs>(json);
            }
            catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
            {
                return $"erro: argumentos inválidos para {name} ({e.Message})";
            }

            try
            {
                var result = await run(args, ct).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(result) ? "ok" : result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                return "erro: " + e.Message;
            }
        }));
    }

    private static async Task StopQuietlyAsync(GameSession session, string? playerId)
    {
        try
        {
            await session.Player.StopAsync(playerId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // soltar o movimento é o melhor esforço: o erro da ação (se houver) é o que importa
        }
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>O alvo é o próprio companheiro (pelo id ou pelo nome)?</summary>
    private static async Task<bool> IsSelfAsync(GameSession s, string companionId, string target, CancellationToken ct)
    {
        if (string.Equals(target, companionId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            var self = await s.Companions.TryGetAsync(companionId, ct).ConfigureAwait(false);
            return self is not null && string.Equals(self.Name?.Trim(), target, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// O contexto do jogo escreve as entidades como <c>Nome #id</c> (<see cref="GameContextOptions.IncludeIds"/>) e o
    /// modelo costuma copiar o trecho inteiro para o argumento. Em todo campo de texto terminado em <c>Id</c>
    /// (<c>targetId</c>, <c>entityId</c>…), fica só o que vem depois do último <c>#</c>.
    /// </summary>
    internal static string NormalizeIds(string json)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonObject obj)
            {
                return json;
            }

            var changed = false;
            foreach (var (key, value) in obj.ToList())
            {
                if (key.EndsWith("Id", StringComparison.Ordinal) && value is System.Text.Json.Nodes.JsonValue v
                    && v.TryGetValue<string>(out var text) && text.LastIndexOf('#') is var hash and >= 0)
                {
                    obj[key] = text[(hash + 1)..].Trim();
                    changed = true;
                }
            }

            return changed ? obj.ToJsonString() : json;
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private static string Point(double x, double y, double z) => new Vec3(x, y, z).Format(1);

    /// <summary>Texto do inventário para a IA (<c>inventario</c>): barra, mãos, armadura, mochila e fome.</summary>
    private static string DescribeInventory(InventoryState inventory)
    {
        var used = inventory.Hotbar
            .Where(i => !i.IsEmpty)
            .Select(i => string.Create(CultureInfo.InvariantCulture, $"{i.Slot}: {DescribeItem(i)}"))
            .ToList();
        var empty = inventory.Hotbar
            .Where(i => i.IsEmpty)
            .Select(i => i.Slot.ToString(CultureInfo.InvariantCulture))
            .ToList();
        var hotbar = used.Count == 0 ? "vazia" : string.Join("; ", used);
        if (used.Count > 0 && empty.Count > 0)
        {
            hotbar += $" (vazios: {string.Join(", ", empty)})";
        }

        var lines = new List<string>
        {
            string.Create(CultureInfo.InvariantCulture, $"barra (slot selecionado {inventory.SelectedSlot}): {hotbar}"),
            $"mão principal: {DescribeHand(inventory.MainHand)}; mão secundária: {DescribeHand(inventory.OffHand)}",
        };
        var armor = inventory.Armor.Where(i => !i.IsEmpty).ToList();
        if (armor.Count > 0)
        {
            lines.Add("armadura: " + string.Join("; ", armor.Select(DescribeItem)));
        }

        var backpack = inventory.Backpack.Where(i => !i.IsEmpty).ToList();
        lines.Add("mochila: " + (backpack.Count == 0 ? "vazia" : string.Join("; ", backpack.Select(DescribeItem))));
        if (inventory.HasHunger)
        {
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"fome: {inventory.Food:0.#} de {inventory.MaxFood:0.#}"));
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string DescribeHand(InventoryItem? item) => item is null || item.IsEmpty ? "vazia" : DescribeItem(item);

    /// <summary>Ex.: <c>Arco (minecraft:bow) [bow, ranged, weapon]</c>, <c>Flecha (minecraft:arrow) ×32 [ammo, arrow]</c>.</summary>
    private static string DescribeItem(InventoryItem item)
    {
        var name = string.IsNullOrWhiteSpace(item.Name) || item.Name == item.Id ? item.Id : $"{item.Name} ({item.Id})";
        var count = item.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $" ×{item.Count}") : "";
        var kinds = item.Kinds.Count > 0 ? $" [{string.Join(", ", item.Kinds)}]" : "";
        return name + count + kinds;
    }

    private static string Compact(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc.RootElement, Relaxed);
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private sealed record ToolDefinition(
        string Name,
        string Description,
        string Schema,
        string? Capability,
        bool ReadOnly,
        Func<string>? SchemaProvider,
        Func<string, CancellationToken, Task<string>> Run);

    /// <summary>Ferramenta sem argumentos.</summary>
    internal sealed record NoArgs
    {
        internal static NoArgs Instance { get; } = new();
    }

    /// <summary>Argumentos de <c>andar_ate</c>.</summary>
    /// <param name="X">X do destino (m).</param>
    /// <param name="Y">Y do destino (m).</param>
    /// <param name="Z">Z do destino (m).</param>
    /// <param name="Speed">Velocidade (1 = normal; nulo = normal).</param>
    public sealed record MoveToArgs(double X, double Y, double Z, double? Speed);

    /// <summary>Argumentos de <c>seguir</c>.</summary>
    /// <param name="TargetId">Quem seguir (nulo = o dono/o jogador).</param>
    /// <param name="Distance">Distância mínima em metros (nulo = 2).</param>
    public sealed record FollowArgs(string? TargetId, double? Distance);

    /// <summary>Argumentos de <c>falar</c> e <c>falar_no_chat</c>.</summary>
    /// <param name="Text">O texto.</param>
    public sealed record SayArgs(string Text);

    /// <summary>Argumentos de <c>olhar_para</c>: uma entidade ou um ponto.</summary>
    /// <param name="TargetId">Entidade (prioridade sobre o ponto).</param>
    /// <param name="X">X do ponto.</param>
    /// <param name="Y">Y do ponto.</param>
    /// <param name="Z">Z do ponto.</param>
    public sealed record LookAtArgs(string? TargetId, double? X, double? Y, double? Z);

    /// <summary>Argumentos de <c>atacar</c> (companheiro e NPC).</summary>
    /// <param name="TargetId">A entidade alvo.</param>
    public sealed record TargetArgs(string TargetId);

    /// <summary>Argumentos de <c>atacar</c> do jogador.</summary>
    /// <param name="TargetId">A entidade alvo (nulo = o que estiver na mira).</param>
    public sealed record OptionalTargetArgs(string? TargetId);

    /// <summary>Argumentos de <c>pegar_item</c>.</summary>
    /// <param name="Item">Tipo do item (nulo = qualquer).</param>
    /// <param name="EntityId">Um item específico no chão.</param>
    public sealed record PickUpArgs(string? Item, string? EntityId);

    /// <summary>Argumentos de <c>entregar_item</c>.</summary>
    /// <param name="TargetId">Quem recebe (nulo = o dono).</param>
    /// <param name="Item">Tipo do item (nulo = o da mão).</param>
    /// <param name="Count">Quantidade (nulo/0 = a pilha toda).</param>
    public sealed record GiveArgs(string? TargetId, string? Item, int? Count);

    /// <summary>Argumentos de <c>animacao</c>.</summary>
    /// <param name="Name">Nome da animação (livre do jogo).</param>
    public sealed record AnimationArgs(string Name);

    /// <summary>Argumentos de <c>andar</c> do jogador.</summary>
    /// <param name="Forward">Frente (1) ou trás (-1).</param>
    /// <param name="Strafe">Direita (1) ou esquerda (-1).</param>
    /// <param name="DurationMs">Duração em ms (100 a 5000).</param>
    /// <param name="Sprint">Correr.</param>
    public sealed record WalkArgs(double Forward, double Strafe, int DurationMs, bool? Sprint);

    /// <summary>Argumentos de <c>virar</c>.</summary>
    /// <param name="YawDelta">Giro horizontal em graus.</param>
    /// <param name="PitchDelta">Giro vertical em graus.</param>
    public sealed record TurnArgs(double YawDelta, double PitchDelta);

    /// <summary>Argumentos de <c>usar_item</c>.</summary>
    /// <param name="Hand"><c>main</c> ou <c>off</c> (nulo = main).</param>
    public sealed record UseItemArgs(string? Hand);

    /// <summary>Argumentos de <c>selecionar_slot</c>.</summary>
    /// <param name="Slot">Slot da barra de atalhos (0 = o primeiro).</param>
    public sealed record SelectSlotArgs(int Slot);
}
