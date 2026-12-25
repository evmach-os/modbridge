// PartnerTasks — as TAREFAS LONGAS: obter, procurar, minerar, cavar escada (decididas pelo HOST) e fabricar e colocar
// (feitas pelo jogo).
//
// Protocolo 1.8: o mod do jogo é uma API fina (ler blocos, quebrar UM bloco, pôr um bloco, andar por pontos — capacidades
// "world.blocks" e "companion.dig"); TODA a decisão de onde cavar, por onde andar e o que juntar é do host, na biblioteca
// ModBridge.Voxels (VoxelWorker), rodando como um TRABALHO em segundo plano por corpo (VoxelJobs):
// - obter ("obtain", VoxelWorker.ObtainAsync) é a ação COMPLETA: garante a ferramenta (madeira → tábuas → mesa →
//   gravetos → picareta de madeira → pedregulho → picareta de pedra), procura à vista em raios crescentes, vai a uma
//   caverna/ravina/paredão com o alvo à vista, senão cava procurando — túnel 3x3 para a frente, ou escada para baixo se
//   na frente é terra / o minério é de subsolo — e volta para o dono com tudo. "pedra" = pedra e pedregulho (o
//   vocabulário é do host: VoxelGame.Vocabulary), nunca diorito/andesito/granito;
// - minerar ("gather", VoxelWorker.GatherAsync) junta N blocos: primeiro o que está à vista, senão cava procurando;
// - procurar ("explore", VoxelWorker.ExploreAsync) só acha o lugar (caverna, ravina, paredão ou o recurso à vista) e vai;
// - cavar escada ("staircase", VoxelWorker.StaircaseAsync) desce em degraus; "vem aqui" ("come", ComeToAsync) vai até o
//   dono cavando e fazendo ponte se precisar;
// - fabricar ("craft") e colocar ("place") continuam no jogo: a receita do jogo com o que ele carrega.
// O fim de um trabalho do host é o Task<WorkResult> do VoxelJobs.Start (RunHostAsync espera por ele) e também chega aos
// scripts como o evento "host.work_finished"; o andamento, como "host.work_progress" (Eventos/host.work_progress). As
// tarefas do jogo (craft, place) ainda avisam o fim em "companion.action_finished" (RunAsync).
//
// Aqui ficam: os apelidos em português ("ferro" → a palavra do vocabulário do host, "caverna" → forma de terreno,
// "picareta de pedra" → minecraft:stone_pickaxe), o resultado (TaskResult — do jogo ou de um WorkResult do host), as
// falas, a narração do andamento (sem spam: só as etapas que importam, no máximo uma fala a cada 15 s), o RunAsync (tarefa
// do jogo) e o RunHostAsync (trabalho do host) — os dois esperam o reflexo de combate soltar o corpo, começam, esperam o
// fim e, se a ação do projeto for cancelada (ordem nova, "!parar"), param o corpo também. Se o reflexo (ou uma briga)
// pegar o corpo no meio, o Principal para o trabalho do host ("interrupted"): ele fica "a retomar" e é re-emitido depois
// de 3 s de calma.

/// <summary>Um lugar achado pelo "procurar" (um mapa de "found": {kind, x, y, z, relevance, visible}).</summary>
/// <param name="Kind">"ravine", "cave", "mountain" (ou outro que o jogo mandar).</param>
/// <param name="X">Posição X.</param>
/// <param name="Y">Posição Y.</param>
/// <param name="Z">Posição Z.</param>
/// <param name="Relevance">Relevância (0 a 1).</param>
/// <param name="Visible">O alvo está à vista lá?</param>
public sealed record FoundPlace(string Kind, double X, double Y, double Z, double Relevance, bool Visible)
{
    /// <summary>O ponto para o SDK.</summary>
    public Vec3 ToVec3() => new(X, Y, Z);

    /// <summary>A lista "found" do evento (vazia se não veio).</summary>
    public static IReadOnlyList<FoundPlace> ReadAll(Value? value)
    {
        var result = new List<FoundPlace>();
        if (value is null || value.KindCase != Value.KindOneofCase.ListValue)
        {
            return result;
        }

        foreach (var entry in value.ListValue.Values)
        {
            if (entry.KindCase != Value.KindOneofCase.MapValue)
            {
                continue;
            }

            var fields = entry.MapValue.Fields;
            double Number(string key) => fields.TryGetValue(key, out var v) ? v.AsDouble() ?? 0 : 0;
            var kind = fields.TryGetValue("kind", out var k) ? k.AsString() ?? string.Empty : string.Empty;
            var visible = fields.TryGetValue("visible", out var vis) && vis.AsBool() == true;
            result.Add(new FoundPlace(kind, Number("x"), Number("y"), Number("z"), Number("relevance"), visible));
        }

        return result;
    }
}

/// <summary>
/// Um lugar por onde o "obter"/"procurar" passou (um mapa de "visited": {kind, position, found}) — se o alvo estava lá
/// ou não. Serve para a memória esquecer o lugar lembrado que mudou (PartnerMemory.CheckVisited).
/// </summary>
/// <param name="Kind">"cave", "ravine", "mountain"... (ou outro que o jogo mandar; vazio = não veio).</param>
/// <param name="Position">Onde.</param>
/// <param name="Found">Achou o alvo lá?</param>
public sealed record VisitedPlace(string Kind, Vec3 Position, bool Found)
{
    /// <summary>
    /// A lista "visited" do evento, lida com tolerância: vazia se não veio (mod antigo) ou não é lista; uma entrada sem
    /// posição que se entenda é pulada. A posição pode vir em "position" (vec3, mapa {x, y, z}, lista [x, y, z] ou texto
    /// "x, y, z") ou em x/y/z soltos na entrada; "found" ausente = não achou.
    /// </summary>
    public static IReadOnlyList<VisitedPlace> ReadAll(Value? value)
    {
        var result = new List<VisitedPlace>();
        if (value is null || value.KindCase != Value.KindOneofCase.ListValue)
        {
            return result;
        }

        foreach (var entry in value.ListValue.Values)
        {
            if (entry.KindCase != Value.KindOneofCase.MapValue)
            {
                continue;
            }

            var fields = entry.MapValue.Fields;
            var position = (fields.TryGetValue("position", out var p) ? PositionOf(p) : null)
                           ?? (fields.TryGetValue("pos", out var q) ? PositionOf(q) : null)
                           ?? entry.AsVec3(); // x/y/z soltos no próprio mapa
            if (position is null)
            {
                continue;
            }

            var kind = fields.TryGetValue("kind", out var k) ? k.AsString() ?? string.Empty : string.Empty;
            var found = fields.TryGetValue("found", out var f) && f.AsBool() == true;
            result.Add(new VisitedPlace(kind, position, found));
        }

        return result;
    }

    // Vec3, mapa {x, y, z} ou lista [x, y, z] (o AsVec3 do SDK) — ou o texto "x, y, z" / "(x, y, z)".
    private static Vec3? PositionOf(Value value)
    {
        if (value.AsVec3() is { } vec)
        {
            return vec;
        }

        if (value.KindCase != Value.KindOneofCase.StringValue)
        {
            return null;
        }

        var parts = value.StringValue.Trim().Trim('(', ')', '[', ']').Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var numbers = new double[3];
        if (parts.Length != 3)
        {
            return null;
        }

        for (var i = 0; i < 3; i++)
        {
            if (!double.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out numbers[i]))
            {
                return null;
            }
        }

        return new Vec3(numbers[0], numbers[1], numbers[2]);
    }
}

/// <summary>
/// O fim de uma tarefa longa: os dados de "companion.action_finished" (fabricar, colocar) ou um WorkResult do host
/// (<see cref="FromWork"/>: obter, minerar, procurar, cavar escada); o que não veio fica vazio/zero.
/// </summary>
public sealed record TaskResult(
    bool Success,
    string? Reason,
    IReadOnlyList<ItemCount> Obtained,
    IReadOnlyList<ItemCount> Extras,
    IReadOnlyList<string> Steps,
    IReadOnlyList<ItemCount> Crafted,
    IReadOnlyList<ItemCount> Missing,
    IReadOnlyList<FoundPlace> Found,
    string? BestKind,
    long VisibleTargets,
    long Dug,
    long Depth)
{
    /// <summary>
    /// Os lugares por onde o obtain/explore passou e se o alvo estava lá ("visited"; vazio se o jogo não mandou — mod
    /// antigo).
    /// </summary>
    public IReadOnlyList<VisitedPlace> Visited { get; init; } = [];

    /// <summary>A frase do host (pt-BR) de um trabalho do host ("peguei 20 de pedra", "não achei ferro ..."); nula = do jogo.</summary>
    public string? Message { get; init; }

    /// <summary>Quantos o trabalho do host conseguiu (itens juntados, blocos quebrados).</summary>
    public long Count { get; init; }

    /// <summary>
    /// O fim de um trabalho do host (VoxelJobs) no formato das tarefas: os motivos viram os de sempre ("not_found" →
    /// "nothing_found", "no_path" → "unreachable", "danger" → "lava", "not_enough" → "partial"); <paramref name="gained"/>
    /// (o que entrou no inventário) é repartido em obtido (o recurso <paramref name="counted"/>), fabricado (ferramentas,
    /// mesa, gravetos, tábuas) e extras (o resto que caiu no caminho).
    /// </summary>
    public static TaskResult FromWork(WorkResult work, ResourceSpec? counted, IReadOnlyList<ItemCount> gained)
    {
        var obtained = new List<ItemCount>();
        var crafted = new List<ItemCount>();
        var extras = new List<ItemCount>();
        foreach (var item in gained)
        {
            if (counted is not null && counted.Items.MatchesId(item.Id))
            {
                obtained.Add(item);
            }
            else if (IsToolOrBasic(item.Id))
            {
                crafted.Add(item);
            }
            else
            {
                extras.Add(item);
            }
        }

        var reason = work.Success ? null : work.Reason switch
        {
            "not_found" => "nothing_found",
            "no_path" => "unreachable",
            "danger" => "lava",
            "not_enough" => "partial",
            var other => Blank(other),
        };
        return new TaskResult(work.Success, reason, obtained, extras, [], crafted, [], [], null, 0, 0, 0)
        {
            Message = Blank(work.Message),
            Count = Math.Max(0, work.Count),
        };
    }

    // O que a cadeia de ferramentas do host fabrica no caminho (não é "extra" nem o recurso pedido).
    private static bool IsToolOrBasic(string id)
    {
        var path = PartnerGear.PathOf(id);
        return path is "crafting_table" or "stick" or "torch"
               || path.EndsWith("_planks", StringComparison.Ordinal)
               || path.EndsWith("_pickaxe", StringComparison.Ordinal)
               || path.EndsWith("_axe", StringComparison.Ordinal)
               || path.EndsWith("_shovel", StringComparison.Ordinal);
    }

    /// <summary>Lê o evento (obtain: obtained/extras/steps/visited; craft: crafted/missing; explore: found/best_kind/visible_targets/visited; staircase: dug/depth).</summary>
    public static TaskResult From(GameEvent e) =>
        new(
            e.GetBool("success") ?? false,
            Blank(e.GetString("reason")),
            PartnerGear.ReadItems(e.Get("obtained")),
            PartnerGear.ReadItems(e.Get("extras")),
            e.GetStringList("steps"),
            PartnerGear.ReadItems(e.Get("crafted")),
            PartnerGear.ReadItems(e.Get("missing")),
            FoundPlace.ReadAll(e.Get("found")),
            Blank(e.GetString("best_kind")),
            Math.Max(0, e.GetLong("visible_targets") ?? 0),
            Math.Max(0, e.GetLong("dug") ?? 0),
            Math.Max(0, e.GetLong("depth") ?? 0))
        {
            Visited = VisitedPlace.ReadAll(e.Get("visited")),
        };

    /// <summary>O tipo de lugar em que achou o alvo, pelas etapas ("caverna", "ravina", "montanha", "escada"; nulo = não se sabe).</summary>
    public string? PlaceStep => Steps.LastOrDefault(s => s is "caverna" or "ravina" or "montanha" or "escada");

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

/// <summary>Como terminou uma chamada de <see cref="PartnerTasks.RunAsync"/>.</summary>
/// <param name="Result">O fim avisado pelo jogo (nulo = recusou, tempo esgotado ou o parceiro sumiu).</param>
/// <param name="Refused">O jogo recusou na hora (a mensagem), ou nulo.</param>
/// <param name="Degraded">A recusa foi "o jogo não deixa agora" (sem capacidade/permissão, desligado...)?</param>
public sealed record TaskRun(TaskResult? Result, string? Refused, bool Degraded);

public static class PartnerTasks
{
    /// <summary>Falas de andamento: no máximo uma a cada tanto (as importantes passam sempre).</summary>
    public static readonly TimeSpan NarrateEvery = TimeSpan.FromSeconds(15);

    // Apelidos (sem acento, minúsculas) → a palavra do vocabulário do host (VoxelGame.Vocabulary: "pedra" = pedra e
    // pedregulho) e o nome falado. "obter"/"procurar" aceitam também IDs e tags (o vocabulário entende ids crus).
    // O plural vale sozinho (PartnerGear.Forms: "madeiras" → "madeira", "carvões" → "carvao").
    private static readonly (string[] Aliases, string Target, string Label)[] Materials =
    [
        (["ferro", "ferros"], "ferro", "ferro"),
        (["carvao", "carvoes"], "carvao", "carvão"),
        (["cobre", "cobres"], "cobre", "cobre"),
        (["ouro", "ouros"], "ouro", "ouro"),
        (["diamante", "diamantes"], "diamante", "diamante"),
        (["redstone"], "redstone", "redstone"),
        (["lapis", "lapis-lazuli", "lapis lazuli"], "lapis", "lápis-lazúli"),
        (["esmeralda", "esmeraldas"], "esmeralda", "esmeralda"),
        (["madeira", "madeiras", "tronco", "troncos", "tronco de madeira", "arvore", "arvores", "lenha"], "madeira", "madeira"),
        (["pedra", "pedras", "pedregulho"], "pedra", "pedra"),
        (["minerio", "minerios"], "minerio", "minério"),
    ];

    private static readonly (string[] Aliases, string Target, string Label)[] Shapes =
    [
        // As formas de terreno que o VoxelWorker.ExploreAsync entende (VoxelWorker.ShapeOf).
        (["caverna", "cavernas", "gruta", "grutas"], "caverna", "caverna"),
        (["ravina", "ravinas", "desfiladeiro", "fenda", "canion", "canyon"], "ravina", "ravina"),
        (["montanha", "montanhas", "paredao", "encosta", "morro", "serra"], "montanha", "paredão de montanha"),
    ];

    // Itens que se fabricam pelo nome (além das ferramentas "<peça> de <material>").
    private static readonly (string[] Aliases, string Id)[] CraftAliases =
    [
        (["mesa", "mesa de trabalho", "bancada"], "minecraft:crafting_table"),
        (["fornalha", "forno"], "minecraft:furnace"),
        (["bau", "baus"], "minecraft:chest"),
        (["tocha", "tochas"], "minecraft:torch"),
        (["graveto", "gravetos", "vareta", "varetas"], "minecraft:stick"),
        (["tabua", "tabuas", "tabuas de madeira"], "minecraft:oak_planks"),
        (["balde"], "minecraft:bucket"),
        (["escudo"], "minecraft:shield"),
        (["escada de mao", "escadas de mao"], "minecraft:ladder"),
        (["porta"], "minecraft:oak_door"),
    ];

    private static readonly Dictionary<string, string> ToolMaterials = new(StringComparer.Ordinal)
    {
        ["madeira"] = "wooden",
        ["pedra"] = "stone",
        ["ferro"] = "iron",
        ["ouro"] = "golden",
        ["diamante"] = "diamond",
        ["couro"] = "leather",
    };

    private static readonly HashSet<string> Articles = new(StringComparer.Ordinal) { "um", "uma", "o", "a", "os", "as", "uns", "umas", "de", "do", "da", "dos", "das", "mais", "algum", "alguma" };

    private static readonly string[] BlockPrefixes = ["minerio de ", "minerios de ", "bloco de ", "blocos de ", "pedaco de ", "pedacos de ", "um pouco de "];

    // Etapa de companion.task_progress → fala padrão (quando o jogo não manda "detail"), nome falado e se é importante
    // (fala mesmo dentro dos 15 s). Etapas fora da lista não são narradas.
    private static readonly Dictionary<string, (string Line, string Name, bool Important)> StepLines = new(StringComparer.Ordinal)
    {
        ["madeira"] = ("Primeiro, um pouco de madeira.", "juntando madeira", false),
        ["mesa"] = ("Vou montar uma mesa de trabalho.", "mesa de trabalho", false),
        ["picareta_madeira"] = ("Fazendo uma picareta de madeira.", "picareta de madeira", false),
        ["pedra"] = ("Agora pedra, pra uma picareta melhor.", "juntando pedra", false),
        ["picareta_pedra"] = ("Picareta de pedra pronta.", "picareta de pedra", false),
        ["tochas"] = ("Achei carvão: vou fazer tochas.", "tochas", false),
        ["explorando"] = ("Procurando um bom lugar por aqui...", "procurando", false),
        ["a_caminho"] = ("Achei, tô indo lá.", "a caminho", false),
        ["caverna"] = ("Achei uma caverna, vou entrar.", "caverna", true),
        ["ravina"] = ("Achei uma ravina, dá pra ver minério nas paredes.", "ravina", true),
        ["montanha"] = ("Vou olhar esse paredão de montanha.", "paredão", true),
        ["escada"] = ("Nada por perto: vou cavar uma escada pra baixo.", "cavando escada", true),
        ["minerando"] = ("Achei, vou minerar.", "minerando", false),
        ["voltando"] = ("Tô voltando pra você.", "voltando", false),
        ["pausa_distancia"] = ("Você foi longe demais: vou até você e depois continuo.", "esperando você", true),
    };

    private static readonly object Sync = new();
    private static readonly Dictionary<string, int> Claimed = new(StringComparer.Ordinal);
    private static string? _lastStep;
    private static DateTimeOffset _lastSpokenAt = DateTimeOffset.MinValue;
    private static bool _quiet;
    private static string? _placeStep;
    private static Vec3? _spot;

    // ------------------------------------------------------------------ apelidos

    /// <summary>
    /// "ferro" → (ferro, "ferro"); "minério de carvão" → (carvao, "carvão"); "madeira" → (madeira, "madeira"): a palavra
    /// do vocabulário do host. Também um ID ("minecraft:iron_ore") ou uma tag. Nulo = não entendi.
    /// </summary>
    public static MineTarget? ObtainTargetFor(string? text)
    {
        var plain = Simplify(text);
        if (plain.Length == 0)
        {
            return null;
        }

        foreach (var (aliases, target, label) in Materials)
        {
            if (PartnerGear.Matches(aliases, plain))
            {
                return new MineTarget(target, label);
            }
        }

        if (plain.StartsWith('#') || plain.Contains(':'))
        {
            return new MineTarget(plain, PartnerGear.ItemName(plain.TrimStart('#')));
        }

        return PartnerGear.LooksLikeId(plain) ? new MineTarget(plain, PartnerGear.ItemName(plain)) : null;
    }

    /// <summary>"caverna" → (caverna, "caverna"), "ravina", "montanha"/"paredão" — ou um material, como em <see cref="ObtainTargetFor"/>.</summary>
    public static MineTarget? ExploreTargetFor(string? text)
    {
        var plain = Simplify(text);
        foreach (var (aliases, target, label) in Shapes)
        {
            if (PartnerGear.Matches(aliases, plain))
            {
                return new MineTarget(target, label);
            }
        }

        return ObtainTargetFor(text);
    }

    /// <summary>
    /// É um apelido da tabela de "obter" (ferro, carvão, madeira, pedra... no singular ou no plural)? IDs e palavras
    /// soltas não contam: são os recursos COMUNS, que o "obter" sabe buscar do começo ao fim.
    /// </summary>
    public static bool IsObtainAlias(string? text)
    {
        var plain = Simplify(text);
        return plain.Length > 0 && Materials.Any(m => PartnerGear.Matches(m.Aliases, plain));
    }

    /// <summary>É uma forma de terreno da tabela (caverna, ravina, montanha...)?</summary>
    public static bool IsShapeAlias(string? text)
    {
        var plain = Simplify(text);
        return plain.Length > 0 && Shapes.Any(s => PartnerGear.Matches(s.Aliases, plain));
    }

    /// <summary>
    /// É um item da tabela de fabricar ("tocha", "mesa", "fornalha") ou uma peça, com ou sem material ("picareta",
    /// "picareta de pedra")? IDs e palavras soltas não contam (o reconhecedor de ordens só confia nisso).
    /// </summary>
    public static bool IsCraftAlias(string? text)
    {
        var plain = Simplify(text);
        if (plain.Length == 0)
        {
            return false;
        }

        if (CraftAliases.Any(c => PartnerGear.Matches(c.Aliases, plain)))
        {
            return true;
        }

        var words = plain.Split(' ');
        return PartnerGear.PieceSuffix(words[0]) is not null
               && (words.Length == 1 || (words.Length == 3 && words[1] == "de" && ToolMaterials.ContainsKey(words[2])));
    }

    /// <summary>Os apelidos de "obter", para as mensagens de ajuda.</summary>
    public static string ObtainAliases => "ferro, carvão, cobre, ouro, diamante, redstone, lápis, esmeralda, madeira, pedra ou minério";

    /// <summary>
    /// O item a fabricar: "tocha" → minecraft:torch, "mesa" → minecraft:crafting_table, "picareta de pedra" →
    /// minecraft:stone_pickaxe; uma peça sem material ("picareta", "espada") usa o melhor que dá com o que ele carrega
    /// (<paramref name="gear"/>: ferro, senão pedra, senão madeira). Também um ID. Nulo = não entendi.
    /// </summary>
    public static (string Id, string Label)? CraftItemFor(string? text, InventoryState? gear)
    {
        var plain = Simplify(text);
        if (plain.Length == 0)
        {
            return null;
        }

        foreach (var (aliases, id) in CraftAliases)
        {
            if (PartnerGear.Matches(aliases, plain))
            {
                return (id, PartnerGear.ItemName(id));
            }
        }

        var words = plain.Split(' ');
        if (PartnerGear.PieceSuffix(words[0]) is { } suffix)
        {
            string? material = null;
            if (words.Length == 3 && words[1] == "de" && ToolMaterials.TryGetValue(words[2], out var named))
            {
                material = named;
            }
            else if (words.Length == 1)
            {
                material = BestMaterial(suffix, gear);
            }

            if (material is not null)
            {
                var id = $"minecraft:{material}_{suffix}";
                return (id, PartnerGear.ItemName(id));
            }

            return null;
        }

        if (plain.Contains(':'))
        {
            return (plain, PartnerGear.ItemName(plain));
        }

        return PartnerGear.LooksLikeId(plain) ? ("minecraft:" + plain, PartnerGear.ItemName(plain)) : null;
    }

    /// <summary>O bloco a colocar: "tocha", "mesa", "fornalha", "baú", "pedra", "terra"... ou um ID. Nulo = não entendi.</summary>
    public static (string Id, string Label)? PlaceBlockFor(string? text)
    {
        var plain = Simplify(text);
        foreach (var (aliases, id) in CraftAliases)
        {
            if (PartnerGear.Matches(aliases, plain))
            {
                return (id, PartnerGear.ItemName(id));
            }
        }

        return PartnerGear.ItemIdFor(plain) is { } item ? (item, PartnerGear.ItemName(item)) : null;
    }

    /// <summary>
    /// Os itens de base que ele sabe fabricar sozinho quando faltam numa receita: gravetos, tábuas (do tipo dos troncos
    /// que carrega) e a mesa de trabalho. Devolve o ID a fabricar, ou nulo (falta outra coisa: madeira, carvão...).
    /// </summary>
    public static string? BasicIngredient(string missingId, InventoryState? gear)
    {
        var path = PartnerGear.PathOf(missingId);
        if (path is "stick" or "crafting_table")
        {
            return "minecraft:" + path;
        }

        if (!path.Contains("planks", StringComparison.Ordinal))
        {
            return null;
        }

        // Tábuas do tipo dos troncos que ele carrega (birch_log → birch_planks); sem troncos, não dá.
        var log = gear is null ? null : PartnerGear.Carried(gear).Select(i => PartnerGear.PathOf(i.Id)).FirstOrDefault(p => p.EndsWith("_log", StringComparison.Ordinal));
        return log is null ? null : $"minecraft:{log[..^4]}_planks";
    }

    // ------------------------------------------------------------------ mandar e esperar

    /// <summary>
    /// Manda a tarefa (<paramref name="start"/>) e espera o jogo avisar o fim ("companion.action_finished" com
    /// <paramref name="gameAction"/>, registrado ANTES de mandar). Se a ação do projeto for cancelada (<paramref name="ct"/>:
    /// uma ordem nova, "!parar"), manda o jogo parar também e repassa o cancelamento.
    /// </summary>
    public static async Task<TaskRun> RunAsync(
        ScriptContext ctx, string id, string gameAction, Func<Task> start, TimeSpan timeout, CancellationToken ct)
    {
        // O reflexo de combate tem a vez: com ele agindo (ou há menos de 3 s), espera antes de mandar a tarefa ao jogo.
        await Partner.WaitReflexCalmAsync(ctx, ct);
        using var pending = Partner.Expect(id, gameAction);
        try
        {
            await start();
        }
        catch (ModBridgeException ex)
        {
            return new TaskRun(null, ex.Message, Partner.IsDegraded(ex));
        }

        try
        {
            await PartnerClock.WaitAsync(ctx, pending, timeout, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && !ctx.IsStopping)
        {
            ctx.Fire(() => StopQuietlyAsync(ctx, id), "parar a tarefa no jogo");
            throw;
        }

        return new TaskRun(pending.Finished is { } finished ? TaskResult.From(finished) : null, null, false);
    }

    /// <summary>Manda o parceiro parar o que está fazendo; um "não" do jogo vira log.</summary>
    public static async Task StopQuietlyAsync(ScriptContext ctx, string id)
    {
        try
        {
            await ctx.Session.Companions.StopAsync(id, ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para parar a tarefa no jogo: {ex.Message}");
        }
    }

    /// <summary>
    /// O recurso do host para um alvo ("pedra", "ferro", "minecraft:iron_ore", "#minecraft:logs"): o vocabulário do jogo
    /// da sessão (VoxelGame.For). "qualquer"/"any" = qualquer bloco sólido. Nulo = o host não sabe o que é.
    /// </summary>
    public static ResourceSpec? SpecFor(ScriptContext ctx, string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return null;
        }

        if (target.Trim() is "any" or "qualquer")
        {
            const string anything = "*|!*water|!*lava|!*bedrock|!*fire|!*air";
            return new ResourceSpec("qualquer", "qualquer bloco", new BlockMatcher(anything), new BlockMatcher("*"));
        }

        return VoxelGame.For(ctx.Session).Vocabulary.Resolve(target);
    }

    /// <summary>Limites postos em todo trabalho do host antes de começar (os lugares protegidos do parceiro com IA); nulo = nenhum.</summary>
    public static Action<ScriptContext, VoxelWorker>? Prepare { get; set; }

    /// <summary>
    /// Um TRABALHO DO HOST (protocolo 1.8; VoxelJobs, um por corpo — começar outro cancela este): espera o reflexo de
    /// combate soltar o corpo, começa <paramref name="work"/> e espera o fim (o Task&lt;WorkResult&gt; do
    /// VoxelJobs.Start). Cancelada a ação do projeto (<paramref name="ct"/>: ordem nova, "!parar"), o trabalho para
    /// (o VoxelJobs manda o corpo parar) e o cancelamento sobe. O que entrou no inventário vira o "obtido"/"extras" do
    /// resultado (<paramref name="counted"/> = o recurso pedido). O fim também chega aos scripts como
    /// "host.work_finished" — este trabalho fica "reservado" (<see cref="TakeClaim"/>) para o aviso não ser falado duas vezes.
    /// </summary>
    public static async Task<TaskRun> RunHostAsync(
        ScriptContext ctx,
        string id,
        string action,
        Func<VoxelWorker, CancellationToken, Task<WorkResult>> work,
        ResourceSpec? counted,
        CancellationToken ct)
    {
        await Partner.WaitReflexCalmAsync(ctx, ct);
        var before = await InventoryAsync(ctx, id, ct);
        lock (Sync)
        {
            Claimed[action] = Math.Min(Claimed.GetValueOrDefault(action) + 1, 4); // limite: um fim que não chegou não acumula
        }

        var prepare = Prepare;
        var result = await VoxelJobs.Start(
            ctx.Session,
            id,
            action,
            (worker, token) =>
            {
                prepare?.Invoke(ctx, worker);
                return work(worker, token);
            },
            ct);
        ct.ThrowIfCancellationRequested(); // cancelada pelo projeto: o trabalho já parou o corpo
        if (!result.Success && result.Reason == "error" && result.Count == 0)
        {
            return new TaskRun(null, result.Message, false); // o jogo recusou logo de cara
        }

        var after = await InventoryAsync(ctx, id, ct);
        return new TaskRun(TaskResult.FromWork(result, counted, Gained(before, after)), null, false);
    }

    /// <summary>
    /// Este fim de trabalho do host ("host.work_finished") é de uma tarefa do projeto que já espera por ele (e fala o
    /// resultado)? Verdadeiro uma vez por trabalho começado pelo <see cref="RunHostAsync"/>.
    /// </summary>
    public static bool TakeClaim(string? action)
    {
        lock (Sync)
        {
            if (action is null || !Claimed.TryGetValue(action, out var pending) || pending <= 0)
            {
                return false;
            }

            Claimed[action] = pending - 1;
            return true;
        }
    }

    /// <summary>Onde o parceiro está agora (nulo = não deu para ver).</summary>
    public static async Task<Vec3?> PositionAsync(ScriptContext ctx, string id, CancellationToken ct)
    {
        try
        {
            return (await ctx.Session.Companions.TryGetAsync(id, ct))?.Position;
        }
        catch (ModBridgeException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// O resultado de um "procurar" do host com o lugar onde ele chegou (o "found" da memória): o tipo (caverna, ravina,
    /// paredão; nulo = perto do recurso) e quantos do alvo estão à vista.
    /// </summary>
    public static async Task<TaskResult> WithArrivalAsync(ScriptContext ctx, string id, TaskResult result, string? kind, CancellationToken ct)
    {
        if (!result.Success || await PositionAsync(ctx, id, ct) is not { } here)
        {
            return result with { BestKind = kind };
        }

        var place = new FoundPlace(kind ?? "por perto", here.X, here.Y, here.Z, 1, result.Count > 0);
        return result with { BestKind = kind, Found = [place], VisibleTargets = kind is null ? result.Count : 0 };
    }

    /// <summary>
    /// O resultado de uma escada do host com quanto desceu (a altura de <paramref name="start"/> menos a de agora) e os
    /// blocos quebrados (o que o trabalho contou).
    /// </summary>
    public static async Task<TaskResult> WithDescentAsync(ScriptContext ctx, string id, TaskResult result, Vec3? start, CancellationToken ct)
    {
        var end = await PositionAsync(ctx, id, ct);
        var depth = start is not null && end is not null ? Math.Max(0, (long)Math.Round(start.Y - end.Y)) : 0;
        return result with { Dug = result.Count, Depth = depth };
    }

    // O inventário agora (nulo = sem companion.inventory ou o jogo recusou).
    private static async Task<InventoryState?> InventoryAsync(ScriptContext ctx, string id, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionInventory))
        {
            return null;
        }

        try
        {
            return await ctx.Session.Companions.GetInventoryAsync(id, ct);
        }
        catch (ModBridgeException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    // O que entrou no inventário entre as duas leituras (por ID).
    private static IReadOnlyList<ItemCount> Gained(InventoryState? before, InventoryState? after)
    {
        if (after is null)
        {
            return [];
        }

        static Dictionary<string, int> Count(InventoryState? inv) => inv is null
            ? new Dictionary<string, int>(StringComparer.Ordinal)
            : PartnerGear.Carried(inv).GroupBy(i => i.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Sum(i => i.Count), StringComparer.Ordinal);

        var old = Count(before);
        return Count(after)
            .Select(kv => new ItemCount(kv.Key, kv.Value - old.GetValueOrDefault(kv.Key)))
            .Where(i => i.Count > 0)
            .OrderByDescending(i => i.Count)
            .ToList();
    }

    // ------------------------------------------------------------------ narração do andamento

    /// <summary>Uma tarefa longa começou: zera a narração. <paramref name="quiet"/> = só as etapas importantes (tarefa útil escolhida sozinho).</summary>
    public static void BeginNarration(bool quiet)
    {
        lock (Sync)
        {
            _lastStep = null;
            _quiet = quiet;
            _placeStep = null;
            _spot = null;
        }
    }

    /// <summary>
    /// Uma etapa chegou (companion.task_progress): devolve a fala (o "detail" do jogo, ou a frase padrão) ou nulo —
    /// etapa repetida, sem importância, ou cedo demais desde a última fala. Guarda a etapa falada em Partner (nota
    /// "Agora") e o tipo de lugar (caverna, ravina...) para a memória.
    /// </summary>
    public static string? Narrate(string? step, string? detail)
    {
        if (string.IsNullOrWhiteSpace(step) || !StepLines.TryGetValue(step.Trim(), out var known))
        {
            return null;
        }

        var name = step.Trim();
        Partner.SetTaskStep(known.Name);
        lock (Sync)
        {
            if (name is "caverna" or "ravina" or "montanha" or "escada")
            {
                _placeStep = name;
            }

            if (name == _lastStep)
            {
                return null;
            }

            _lastStep = name;
            var now = DateTimeOffset.UtcNow;
            var allowed = known.Important || (!_quiet && now - _lastSpokenAt >= NarrateEvery);
            if (!allowed)
            {
                return null;
            }

            _lastSpokenAt = now;
        }

        var line = string.IsNullOrWhiteSpace(detail) ? known.Line : detail.Trim();
        return line[^1] is '.' or '!' or '?' ? line : line + ".";
    }

    /// <summary>
    /// O andamento de um trabalho do host ("host.work_progress": a frase do VoxelWorker — "procurando pedra até 16
    /// blocos", "indo a uma caverna (20 blocos)", "pedra: 3/20", "fabricando picareta de pedra"): vai para a nota "Agora";
    /// devolve a fala ou nulo. Contadores ("pedra: 3/20") não são falados; achar/ir a uma caverna, ravina ou paredão passa
    /// sempre (uma vez); o resto, no máximo uma fala a cada 15 s (nada na tarefa útil escolhida sozinho).
    /// </summary>
    private static string? _lastThought;
    private static DateTimeOffset _lastThoughtAt;

    /// <summary>
    /// Um pensamento em voz alta do host (<c>kind = "thought"</c>): a frase com maiúscula e ponto, sem repetir a mesma em
    /// 10 s. Nulo = não fala.
    /// </summary>
    public static string? Thought(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return null;
        }

        var text = detail.Trim();
        Partner.SetTaskStep(text);
        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (text == _lastThought && now - _lastThoughtAt < TimeSpan.FromSeconds(10))
            {
                return null;
            }

            _lastThought = text;
            _lastThoughtAt = now;
            _lastSpokenAt = now; // o andamento comum espera depois de um pensamento
        }

        var line = char.ToUpperInvariant(text[0]) + text[1..];
        return line.EndsWith('.') || line.EndsWith('!') ? line : line + ".";
    }

    public static string? NarrateHost(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return null;
        }

        var text = detail.Trim();
        Partner.SetTaskStep(text);
        var plain = PartnerGear.Plain(text);
        var place = plain.Contains("caverna", StringComparison.Ordinal) ? "caverna"
            : plain.Contains("ravina", StringComparison.Ordinal) ? "ravina"
            : plain.Contains("paredao", StringComparison.Ordinal) ? "montanha"
            : plain.Contains("escada", StringComparison.Ordinal) ? "escada"
            : null;
        var counter = text.Contains(':', StringComparison.Ordinal) && text.Contains('/', StringComparison.Ordinal);
        lock (Sync)
        {
            if (place is not null)
            {
                _placeStep = place;
            }

            if (counter || text == _lastStep)
            {
                return null;
            }

            var key = place ?? text;
            var important = place is not null && key != _lastStep;
            var now = DateTimeOffset.UtcNow;
            if (!important && (_quiet || now - _lastSpokenAt < NarrateEvery))
            {
                return null;
            }

            _lastStep = important ? key : text;
            _lastSpokenAt = now;
        }

        var line = char.ToUpperInvariant(text[0]) + text[1..];
        return line[^1] is '.' or '!' or '?' ? line : line + "...";
    }

    /// <summary>Um contador do host ("pedra: 3/20") — o trabalho começou a juntar ali.</summary>
    public static bool IsCounter(string? detail) =>
        detail is not null && detail.Contains(':', StringComparison.Ordinal) && detail.Contains('/', StringComparison.Ordinal);

    /// <summary>A etapa "minerando" chegou e ainda não sabe onde: verdadeiro uma vez por tarefa (para guardar o lugar).</summary>
    public static bool WantsSpot(string? step)
    {
        lock (Sync)
        {
            return step == "minerando" && _spot is null;
        }
    }

    /// <summary>Onde ele estava ao começar a minerar (para "lembrar onde achou").</summary>
    public static void SetSpot(Vec3? position)
    {
        lock (Sync)
        {
            _spot ??= position;
        }
    }

    /// <summary>O lugar desta tarefa: o tipo (caverna, ravina, montanha, escada) e onde minerou (nulos = não se sabe).</summary>
    public static (string? Kind, Vec3? Spot) Where()
    {
        lock (Sync)
        {
            return (_placeStep, _spot);
        }
    }

    // ------------------------------------------------------------------ falas

    /// <summary>"numa caverna", "numa ravina", "num paredão de montanha", "cavando uma escada".</summary>
    public static string PlaceWords(string? kind) => kind switch
    {
        "caverna" or "cave" => "numa caverna",
        "ravina" or "ravine" => "numa ravina",
        "montanha" or "mountain" or "cliff" => "num paredão de montanha",
        "escada" => "cavando uma escada",
        null or "" => "por perto",
        var other => $"em \"{other}\"",
    };

    /// <summary>O que ele diz no fim do "obter".</summary>
    public static string ObtainLine(TaskResult result, string label)
    {
        var got = result.Obtained.Count == 0 ? null : PartnerGear.ListItems(result.Obtained);
        var extras = result.Extras.Count == 0 ? string.Empty : $" No caminho peguei também {PartnerGear.ListItems(result.Extras)}.";
        if (result.Success && result.Message is { } host && host.Contains("soltei no seu pé", StringComparison.Ordinal))
        {
            // O host entregou: soltou no pé de quem pediu (o inventário dele não tem mais o que juntou).
            return result.Count > 0 ? $"Pronto, deixei {result.Count} de {label} no seu pé.{extras}" : $"Pronto, deixei {label} no seu pé.{extras}";
        }

        if (!result.Success && result.Reason == "gave_up")
        {
            // Os "não consegui ..., mas vou pensar mais" já foram falados no caminho; no fim, só a desistência.
            return $"Desisti de conseguir {label}.";
        }

        if (result.Success)
        {
            var where = result.PlaceStep is { } place ? $" (achei {PlaceWords(place)})" : string.Empty;
            return got is null
                ? (result.Message is { } said ? $"Pronto: {said}.{extras}" : $"Pronto.{extras}")
                : $"Pronto, consegui {got}{where}.{extras}";
        }

        var partial = got is null ? string.Empty : $" Antes, consegui {got}.";
        return ReasonLine(result.Reason, $"conseguir {label}", result.Message) + partial + extras;
    }

    /// <summary>O que ele diz no fim do "procurar".</summary>
    public static string ExploreLine(TaskResult result, string label)
    {
        if (!result.Success)
        {
            return result.Reason == "nothing_found"
                ? $"Procurei, mas não achei {label} a até 64 blocos de você."
                : ReasonLine(result.Reason, $"procurar {label}", result.Message);
        }

        var best = result.BestKind ?? result.Found.FirstOrDefault()?.Kind;
        var visible = result.VisibleTargets > 0 ? $" Dá pra ver {label} daqui ({result.VisibleTargets})." : string.Empty;
        return $"Achei, tô {PlaceWords(best)}.{visible}";
    }

    /// <summary>O que ele diz no fim do "fabricar".</summary>
    public static string CraftLine(TaskResult result, string label)
    {
        if (result.Success)
        {
            return result.Crafted.Count == 0 ? $"Pronto: {label}." : $"Pronto: fiz {PartnerGear.ListItems(result.Crafted)}.";
        }

        if (result.Reason == "missing_materials")
        {
            return result.Missing.Count == 0
                ? $"Não tenho material pra {label}."
                : $"Pra {label} me falta: {PartnerGear.ListItems(result.Missing)}.";
        }

        return ReasonLine(result.Reason, $"fazer {label}");
    }

    /// <summary>O que ele diz no fim do "cavar escada".</summary>
    public static string StairsLine(TaskResult result)
    {
        var dug = result.Dug > 0 ? $" (quebrei {PartnerTalk.Blocks(result.Dug)})" : string.Empty;
        if (result.Success || result.Depth > 0)
        {
            return result.Success
                ? $"Pronto: desci {PartnerTalk.Blocks(result.Depth)}{dug}. Dá pra voltar pelos degraus."
                : $"Parei depois de descer {PartnerTalk.Blocks(result.Depth)}{dug}. {ReasonLine(result.Reason, "cavar", result.Message)}";
        }

        return ReasonLine(result.Reason, "cavar a escada", result.Message);
    }

    /// <summary>
    /// O motivo de uma falha, em palavras ("nothing_found", "inventory_full"...). <paramref name="what"/> = "conseguir
    /// ferro"; <paramref name="hostMessage"/> = a frase do host (trabalho do host), usada quando o motivo não tem fala própria.
    /// </summary>
    public static string ReasonLine(string? reason, string what, string? hostMessage = null) => reason switch
    {
        "nothing_found" => $"Não deu pra {what}: não achei nada a até 64 blocos de você.",
        "missing_materials" => hostMessage is null ? $"Não deu pra {what}: falta material." : $"Não deu pra {what}: {hostMessage}.",
        "missing_tool" => hostMessage is null ? $"Não deu pra {what}: me falta a ferramenta certa." : $"Não deu pra {what}: {hostMessage}.",
        "inventory_full" => "Minha mochila encheu. Me pede com !me-da pra eu esvaziar.",
        "low_health" or "health" => "Voltei antes, eu tava ferido demais. Um minério me cura.",
        "owner_too_far" or "too_far" or "owner_far" or "distance" => "Você se afastou demais; voltei pra perto de você.",
        "lava" => $"Não deu pra {what}: tinha lava no caminho e eu não arrisco.",
        "fall" or "drop" => $"Não deu pra {what}: só achei caminho com queda grande.",
        "blocked" or "unreachable" => $"Não deu pra {what}: não achei um caminho seguro até lá.",
        "partial" => $"Consegui só uma parte (ia {what}).",
        "occupied" => $"Não deu pra {what}: o lugar já está ocupado.",
        "protected" => $"Não deu pra {what}: o que sobrou por perto é construção, e nessa eu não mexo.",
        "timeout" => $"Demorei demais pra {what} e desisti.",
        "interrupted" => $"Parei no meio (ia {what}).",
        "shutdown" => "Desliguei no meio da tarefa.",
        "not_allowed" => "O servidor não me deixa mexer no terreno (falta a permissão companion.dig).",
        _ when hostMessage is not null => $"Não deu pra {what}: {hostMessage}.",
        null or "" => $"Não deu pra {what}.",
        var other => $"Não deu pra {what} ({other}).",
    };

    // ------------------------------------------------------------------ ajudantes

    // Sem acento, minúsculas, sem artigos no começo e sem "minério de"/"blocos de": "Um pouco de MINÉRIO de ferro" → "ferro".
    private static string Simplify(string? text)
    {
        var plain = PartnerGear.Plain(text);
        foreach (var prefix in BlockPrefixes)
        {
            if (plain.StartsWith(prefix, StringComparison.Ordinal))
            {
                plain = plain[prefix.Length..];
            }
        }

        var words = plain.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && Articles.Contains(words[0]))
        {
            words.RemoveAt(0);
        }

        plain = string.Join(' ', words);
        foreach (var prefix in BlockPrefixes)
        {
            if (plain.StartsWith(prefix, StringComparison.Ordinal))
            {
                plain = plain[prefix.Length..];
            }
        }

        return plain.Trim();
    }

    // Uma peça sem material: o melhor que dá com o que ele carrega.
    private static string BestMaterial(string suffix, InventoryState? gear)
    {
        var armor = suffix is "helmet" or "chestplate" or "leggings" or "boots";
        var iron = gear is null ? 0 : PartnerGear.CountCarried(gear, p => p == "iron_ingot");
        if (armor)
        {
            return iron >= 8 ? "iron" : "leather";
        }

        if (iron >= 3)
        {
            return "iron";
        }

        var stone = gear is null ? 0 : PartnerGear.CountCarried(gear, p => p is "cobblestone" or "cobbled_deepslate" or "blackstone");
        return stone >= 3 ? "stone" : "wooden";
    }
}
