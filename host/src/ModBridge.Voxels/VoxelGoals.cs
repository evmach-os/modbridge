using ModBridge.Protocol.V1;

namespace ModBridge.Voxels;

/// <summary>O que um passo de um <see cref="GoalPlan"/> faz.</summary>
public enum GoalStepKind
{
    /// <summary>Junta do mundo (minerar, cortar árvore).</summary>
    Gather,

    /// <summary>Fabrica (na mão ou na mesa de trabalho).</summary>
    Craft,

    /// <summary>Funde na fornalha.</summary>
    Smelt,
}

/// <summary>Um passo do plano: conseguir <see cref="Count"/> de <see cref="Item"/> A MAIS do que tem agora.</summary>
/// <param name="Kind">O que fazer.</param>
/// <param name="Item">A chave do material (<c>log</c>, <c>cobblestone</c>...) ou o nome do item sem o prefixo (<c>stone_pickaxe</c>).</param>
/// <param name="Count">Quantos a mais.</param>
/// <param name="Total">Com quantos ele fica logo depois do passo (o "pelo menos" para o <see cref="VoxelWorker.AchieveAsync"/>).</param>
/// <param name="Hidden">Detalhe (tábuas, gravetos, a mesa de um material): não vale a pena contar para o dono.</param>
public sealed record GoalStep(GoalStepKind Kind, string Item, int Count, int Total = 0, bool Hidden = false);

/// <summary>O plano para um objetivo, na ordem de fazer (vazio = já tem).</summary>
/// <param name="Steps">Os passos.</param>
/// <param name="Problem">Sem como conseguir: o porquê (pt-BR).</param>
public sealed record GoalPlan(IReadOnlyList<GoalStep> Steps, string? Problem = null)
{
    /// <summary>Dá para fazer.</summary>
    public bool Ok => Problem is null;

    /// <summary>Os passos que valem a pena contar.</summary>
    public IEnumerable<GoalStep> Visible => Steps.Where(s => !s.Hidden);
}

/// <summary>De onde sai um item: os ingredientes, quantos saem e onde se faz.</summary>
/// <param name="Output">Quantos saem de uma vez.</param>
/// <param name="Needs">Ingredientes (chave do material ou nome do item) e quantos.</param>
/// <param name="Table">Precisa da mesa de trabalho.</param>
/// <param name="Furnace">Funde na fornalha.</param>
public sealed record GoalRecipe(int Output, IReadOnlyList<(string Item, int Count)> Needs, bool Table = false, bool Furnace = false);

/// <summary>Um material do mundo: a palavra do vocabulário que o junta e a ferramenta que ele pede.</summary>
/// <param name="Word">Palavra do vocabulário (<c>"madeira"</c>, <c>"ferro"</c>).</param>
/// <param name="Tool">Ferramenta (vazio = a mão serve).</param>
/// <param name="Tier">Nível da ferramenta (1 madeira, 2 pedra, 3 ferro, 4 diamante).</param>
public sealed record GoalSource(string Word, string Tool = "", int Tier = 0);

/// <summary>
/// Planeja DE TRÁS PARA FRENTE, como um jogador: "quero ferro → precisa de picareta de pedra, tenho? não → preciso de pedra
/// e gravetos, tenho? não → para a pedra, picareta de madeira, tenho? não → madeira". Conta o que ele já carrega e o que
/// cada passo gasta. Só pensa (não mexe no jogo): quem executa é o <see cref="VoxelWorker.AchieveAsync"/>, que refaz a
/// conta com o inventário de verdade a cada passo.
/// </summary>
public class GoalPlanner
{
    private const int MaxDepth = 24;

    private static readonly string[] Woods =
        ["oak", "spruce", "birch", "jungle", "acacia", "dark_oak", "mangrove", "cherry", "pale_oak", "crimson", "warped", "bamboo"];

    private readonly VoxelGame _game;

    /// <summary>Cria para um jogo.</summary>
    /// <param name="game">O conhecimento do jogo (nível das ferramentas).</param>
    /// <param name="ns">O prefixo dos ids (<c>minecraft</c>).</param>
    public GoalPlanner(VoxelGame game, string ns)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentException.ThrowIfNullOrEmpty(ns);
        _game = game;
        Ns = ns;
        DefineDefaults();
    }

    /// <summary>O prefixo dos ids.</summary>
    public string Ns { get; }

    /// <summary>Materiais com mais de um id (<c>log</c> = qualquer tronco): chave → o que conta.</summary>
    public Dictionary<string, BlockMatcher> Groups { get; } = new(StringComparer.Ordinal);

    /// <summary>O que se junta do mundo: chave ou item → como.</summary>
    public Dictionary<string, GoalSource> Sources { get; } = new(StringComparer.Ordinal);

    /// <summary>O que se fabrica ou funde: chave ou item → a receita. Um projeto pode acrescentar as suas.</summary>
    public Dictionary<string, GoalRecipe> Recipes { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// A chave de um id ou de uma palavra: <c>"minecraft:birch_log"</c> → <c>log</c>, <c>"madeira"</c> → <c>log</c>,
    /// <c>"ferro"</c> → <c>raw_iron</c>, <c>"minecraft:stone_pickaxe"</c> → <c>stone_pickaxe</c>.
    /// </summary>
    public string KeyOf(string item)
    {
        var path = BlockProps.PathOf((item ?? string.Empty).Trim().ToLowerInvariant());
        if (Recipes.ContainsKey(path) || Sources.ContainsKey(path))
        {
            return path;
        }

        foreach (var (key, group) in Groups)
        {
            if (group.MatchesId($"{Ns}:{path}"))
            {
                return key;
            }
        }

        return _game.Vocabulary.Resolve(item ?? string.Empty) is { } spec && Sources.FirstOrDefault(s => s.Value.Word == spec.Key).Key is { } source
            ? source
            : path;
    }

    /// <summary>Sabe de onde sai (do mundo, da bancada ou da fornalha)?</summary>
    public bool Knows(string item)
    {
        var key = KeyOf(item);
        return Sources.ContainsKey(key) || RecipeOf(key) is not null;
    }

    /// <summary>O nome falado de uma chave ("madeira", "picareta de pedra", "barra de ferro").</summary>
    public virtual string Label(string key)
    {
        if (Sources.TryGetValue(key, out var source))
        {
            return _game.Vocabulary.Resolve(source.Word)?.Label ?? source.Word;
        }

        foreach (var tool in new[] { "pickaxe", "axe", "shovel", "hoe" })
        {
            var tier = _game.ToolTier($"{Ns}:{key}", tool);
            if (tier > 0 && key == ToolItem(tool, tier))
            {
                return _game.ToolLabel(tool, tier);
            }
        }

        return key switch
        {
            "planks" => "tábuas",
            "stick" => "gravetos",
            "crafting_table" => "mesa de trabalho",
            "furnace" => "fornalha",
            "chest" => "baú",
            "torch" => "tochas",
            "iron_ingot" => "barras de ferro",
            "copper_ingot" => "barras de cobre",
            "gold_ingot" => "barras de ouro",
            "bucket" => "balde",
            "shield" => "escudo",
            "shears" => "tesoura",
            "glass" => "vidro",
            "ladder" => "escada de mão",
            "barrel" => "barril",
            _ => key.Replace('_', ' '),
        };
    }

    /// <summary>Quantos tem de uma chave.</summary>
    public int Count(InventoryState inventory, string key) => VoxelGame.Count(inventory, MatcherOf(key));

    /// <summary>O que conta como a chave.</summary>
    public BlockMatcher MatcherOf(string key) => Groups.TryGetValue(key, out var group) ? group : new BlockMatcher($"{Ns}:{key}|{Ns}:item/{key}");

    /// <summary>
    /// O plano para ficar com PELO MENOS <paramref name="count"/> de <paramref name="item"/> (id, chave ou palavra do
    /// vocabulário), a partir do que carrega.
    /// </summary>
    public GoalPlan Plan(InventoryState inventory, string item, int count)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        var state = new State();
        foreach (var i in VoxelGame.Carried(inventory))
        {
            var key = KeyOf(i.Id);
            state.Have[key] = state.Have.GetValueOrDefault(key) + i.Count;
        }

        var goal = KeyOf(item);
        var problem = Need(state, goal, Math.Max(1, count), 0, []);
        if (problem is not null)
        {
            return new GoalPlan([], problem);
        }

        return new GoalPlan(Merge(state.Steps, goal));
    }

    /// <summary>
    /// O plano para ter uma ferramenta <paramref name="tool"/> de pelo menos <paramref name="tier"/> (uma melhor que já
    /// carregue serve).
    /// </summary>
    public GoalPlan PlanTool(InventoryState inventory, string tool, int tier) =>
        _game.BestTier(inventory, tool) >= tier ? new GoalPlan([]) : Plan(inventory, ToolItem(tool, tier), 1);

    /// <summary>O item de uma ferramenta: (pickaxe, 2) → <c>stone_pickaxe</c>.</summary>
    public static string ToolItem(string tool, int tier) =>
        (tier switch { <= 1 => "wooden", 2 => "stone", 3 => "iron", _ => "diamond" }) + "_" + tool;

    /// <summary>
    /// O id a pedir ao jogo para uma chave, com a madeira que ele carrega: <c>planks</c> com troncos de bétula →
    /// <c>birch_planks</c>; <c>oak_door</c> com tábuas de pinheiro → <c>spruce_door</c>.
    /// </summary>
    public string CraftId(string key, InventoryState inventory)
    {
        // Tábuas saem de TRONCO; porta e cerca, da árvore de que ele tem mais tábuas (com dois tipos, não mistura errado).
        var woods = VoxelGame.Carried(inventory)
            .Select(i => (Path: BlockProps.PathOf(i.Id), i.Count))
            .Where(i => i.Path.EndsWith("_log", StringComparison.Ordinal) || i.Path.EndsWith("_stem", StringComparison.Ordinal)
                || i.Path.EndsWith("_planks", StringComparison.Ordinal)) // muda, porta e folha não viram tábua
            .Select(i => (Wood: WoodOf(i.Path), i.Count, First: i.Path.EndsWith("_planks", StringComparison.Ordinal) != (key == "planks")))
            .Where(i => i.Wood is not null)
            .GroupBy(i => (i.Wood, i.First))
            .OrderByDescending(g => g.Key.First)
            .ThenByDescending(g => g.Sum(i => i.Count));
        var wood = woods.FirstOrDefault()?.Key.Wood;
        if (key == "planks")
        {
            return $"{Ns}:{wood ?? "oak"}_planks";
        }

        return WoodOf(key) is { } named && wood is not null && RecipeOf(key)?.Needs.Any(n => n.Item == "planks") == true
            ? $"{Ns}:{wood}{key[named.Length..]}"
            : $"{Ns}:{key}";
    }

    /// <summary>
    /// Quanto pedir de uma vez de <paramref name="id"/> (o do <see cref="CraftId"/>): tábuas, só o que os troncos daquela
    /// árvore dão. O resto sai dos troncos das outras, no passo seguinte.
    /// </summary>
    public int CraftCount(string id, int count, InventoryState inventory)
    {
        var path = BlockProps.PathOf(id);
        if (!path.EndsWith("_planks", StringComparison.Ordinal))
        {
            return count;
        }

        var wood = path[..^"_planks".Length];
        var logs = VoxelGame.Carried(inventory).Where(i => BlockProps.PathOf(i.Id) is var p && (p == wood + "_log" || p == wood + "_stem")).Sum(i => i.Count);
        return logs > 0 ? Math.Min(count, logs * Recipes["planks"].Output) : count;
    }

    /// <summary>A receita de uma chave (inclusive as peças de madeira de qualquer árvore), ou nulo.</summary>
    protected virtual GoalRecipe? RecipeOf(string key)
    {
        if (Recipes.TryGetValue(key, out var known))
        {
            return known;
        }

        if (WoodOf(key) is not { } wood)
        {
            return null;
        }

        return key[(wood.Length + 1)..] switch
        {
            "door" => new(3, [("planks", 6)], Table: true),
            "trapdoor" => new(2, [("planks", 6)], Table: true),
            "fence" => new(3, [("planks", 4), ("stick", 2)], Table: true),
            "fence_gate" => new(1, [("planks", 2), ("stick", 4)], Table: true),
            "stairs" => new(4, [("planks", 6)], Table: true),
            "slab" => new(6, [("planks", 3)], Table: true),
            "sign" => new(3, [("planks", 6), ("stick", 1)], Table: true),
            "boat" => new(1, [("planks", 5)], Table: true),
            "pressure_plate" => new(1, [("planks", 2)]),
            "button" => new(1, [("planks", 1)]),
            _ => null,
        };
    }

    private static string? WoodOf(string path) =>
        Woods.Where(w => path.StartsWith(w + "_", StringComparison.Ordinal)).OrderByDescending(w => w.Length).FirstOrDefault();

    // Garante `count` de `key` no inventário imaginado; devolve o problema, ou nulo se deu.
    private string? Need(State s, string key, int count, int depth, HashSet<string> open)
    {
        var missing = count - s.Have.GetValueOrDefault(key);
        if (missing <= 0)
        {
            return null;
        }

        if (depth > MaxDepth || !open.Add(key))
        {
            return $"não sei de onde tirar {key}";
        }

        try
        {
            if (Sources.TryGetValue(key, out var source))
            {
                if (source.Tool.Length > 0 && !HasTool(s, source.Tool, source.Tier))
                {
                    var tool = ToolItem(source.Tool, source.Tier);
                    if (Need(s, tool, 1, depth + 1, open) is { } noTool)
                    {
                        return noTool;
                    }
                }

                s.Add(new GoalStep(GoalStepKind.Gather, key, missing));
                return null;
            }

            if (RecipeOf(key) is not { } recipe)
            {
                return $"não sei fazer nem achar {key}";
            }

            var times = (missing + recipe.Output - 1) / recipe.Output;
            if (recipe.Table && Need(s, "crafting_table", 1, depth + 1, open) is { } noTable)
            {
                return noTable;
            }

            if (recipe.Furnace)
            {
                if (Need(s, "furnace", 1, depth + 1, open) is { } noFurnace)
                {
                    return noFurnace;
                }

                // Combustível: carvão que já tem (8 por peça); sem ele, troncos (1,5).
                if (s.Have.GetValueOrDefault("coal") * 8 >= times)
                {
                    s.Take("coal", (times + 7) / 8);
                }
                else
                {
                    var logs = (int)Math.Ceiling(times / 1.5);
                    if (Need(s, "log", logs, depth + 1, open) is { } noFuel)
                    {
                        return noFuel;
                    }

                    s.Take("log", logs);
                }
            }

            foreach (var (item, per) in recipe.Needs)
            {
                if (Need(s, item, per * times, depth + 1, open) is { } noPart)
                {
                    return noPart;
                }

                // Gasta já: o que o próximo ingrediente precisar do mesmo material tem de ser a mais (tábuas da peça e dos gravetos).
                s.Take(item, per * times);
            }

            s.Add(new GoalStep(recipe.Furnace ? GoalStepKind.Smelt : GoalStepKind.Craft, key, times * recipe.Output));
            return null;
        }
        finally
        {
            open.Remove(key);
        }
    }

    private bool HasTool(State s, string tool, int tier) =>
        s.Have.Any(h => h.Value > 0 && _game.ToolTier($"{Ns}:{h.Key}", tool) >= tier);

    // Junta de uma vez o que seria juntado aos poucos (madeira para a mesa, para os gravetos, para o combustível...): soma na
    // primeira vez. A fabricação de detalhes (tábuas, gravetos, mesa) fica escondida, a não ser que seja o pedido.
    private static List<GoalStep> Merge(List<GoalStep> steps, string goal)
    {
        var merged = new List<GoalStep>();
        foreach (var step in steps)
        {
            var at = step.Kind == GoalStepKind.Gather ? merged.FindIndex(m => m.Kind == step.Kind && m.Item == step.Item) : -1;
            if (at >= 0)
            {
                merged[at] = merged[at] with { Count = merged[at].Count + step.Count, Total = merged[at].Total + step.Count };
                continue;
            }

            merged.Add(step with { Hidden = step.Item is "planks" or "stick" or "crafting_table" && step.Item != goal });
        }

        return merged;
    }

    private void DefineDefaults()
    {
        BlockMatcher Ids(params string[] names) => new(string.Join('|', names.Select(n => $"{Ns}:{n}")));
        Groups["log"] = Ids("*_log", "*_stem");
        Groups["planks"] = Ids("*_planks");
        Groups["stick"] = Ids("stick", "item/stick");
        Groups["cobblestone"] = Ids("cobblestone", "cobbled_deepslate", "blackstone");
        Groups["coal"] = Ids("coal", "charcoal");

        Sources["log"] = new("madeira");
        Sources["cobblestone"] = new("pedra", "pickaxe", 1);
        Sources["coal"] = new("carvao", "pickaxe", 1);
        Sources["raw_iron"] = new("ferro", "pickaxe", 2);
        Sources["raw_copper"] = new("cobre", "pickaxe", 2);
        Sources["lapis_lazuli"] = new("lapis", "pickaxe", 2);
        Sources["raw_gold"] = new("ouro", "pickaxe", 3);
        Sources["redstone"] = new("redstone", "pickaxe", 3);
        Sources["diamond"] = new("diamante", "pickaxe", 3);
        Sources["emerald"] = new("esmeralda", "pickaxe", 3);
        Sources["dirt"] = new("terra");
        Sources["sand"] = new("areia");
        Sources["gravel"] = new("cascalho");
        Sources["clay_ball"] = new("argila");

        Recipes["planks"] = new(4, [("log", 1)]);
        Recipes["stick"] = new(4, [("planks", 2)]);
        Recipes["crafting_table"] = new(1, [("planks", 4)]);
        Recipes["furnace"] = new(1, [("cobblestone", 8)], Table: true);
        Recipes["chest"] = new(1, [("planks", 8)], Table: true);
        Recipes["barrel"] = new(1, [("planks", 6), ("oak_slab", 2)], Table: true);
        Recipes["torch"] = new(4, [("coal", 1), ("stick", 1)]);
        Recipes["ladder"] = new(3, [("stick", 7)], Table: true);
        Recipes["bowl"] = new(4, [("planks", 3)], Table: true);
        Recipes["shield"] = new(1, [("planks", 6), ("iron_ingot", 1)], Table: true);
        Recipes["bucket"] = new(1, [("iron_ingot", 3)], Table: true);
        Recipes["shears"] = new(1, [("iron_ingot", 2)]);
        Recipes["iron_ingot"] = new(1, [("raw_iron", 1)], Furnace: true);
        Recipes["copper_ingot"] = new(1, [("raw_copper", 1)], Furnace: true);
        Recipes["gold_ingot"] = new(1, [("raw_gold", 1)], Furnace: true);
        Recipes["glass"] = new(1, [("sand", 1)], Furnace: true);
        Recipes["stone"] = new(1, [("cobblestone", 1)], Furnace: true);

        foreach (var (name, material) in new[]
                 {
                     ("wooden", "planks"), ("stone", "cobblestone"), ("copper", "copper_ingot"), ("golden", "gold_ingot"),
                     ("iron", "iron_ingot"), ("diamond", "diamond"),
                 })
        {
            // O material antes dos gravetos: juntar madeira/pedra primeiro deixa o plano na ordem natural.
            Recipes[$"{name}_pickaxe"] = new(1, [(material, 3), ("stick", 2)], Table: true);
            Recipes[$"{name}_axe"] = new(1, [(material, 3), ("stick", 2)], Table: true);
            Recipes[$"{name}_shovel"] = new(1, [(material, 1), ("stick", 2)], Table: true);
            Recipes[$"{name}_hoe"] = new(1, [(material, 2), ("stick", 2)], Table: true);
            Recipes[$"{name}_sword"] = new(1, [(material, 2), ("stick", 1)], Table: true);
            if (name is "wooden" or "stone")
            {
                continue;
            }

            Recipes[$"{name}_helmet"] = new(1, [(material, 5)], Table: true);
            Recipes[$"{name}_chestplate"] = new(1, [(material, 8)], Table: true);
            Recipes[$"{name}_leggings"] = new(1, [(material, 7)], Table: true);
            Recipes[$"{name}_boots"] = new(1, [(material, 4)], Table: true);
        }
    }

    private sealed class State
    {
        public Dictionary<string, int> Have { get; } = new(StringComparer.Ordinal);

        public List<GoalStep> Steps { get; } = [];

        public void Add(GoalStep step)
        {
            var total = Have.GetValueOrDefault(step.Item) + step.Count;
            Have[step.Item] = total;
            Steps.Add(step with { Total = total });
        }

        public void Take(string key, int count) => Have[key] = Have.GetValueOrDefault(key) - count;
    }
}
