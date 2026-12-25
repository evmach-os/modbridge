using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Voxels;

/// <summary>
/// O que o host sabe de um jogo de blocos: o vocabulário de recursos ("pedra" = quais blocos), as ferramentas e como
/// fabricá-las, e os blocos baratos para ponte. Fica no HOST (não no mod): dá para trocar e corrigir sem mexer no jogo.
/// <see cref="For(GameSession)"/> escolhe pelo nome do jogo da sessão; um projeto pode criar o seu (herdando) ou só trocar palavras do
/// <see cref="Vocabulary"/>.
/// </summary>
public class VoxelGame
{
    /// <summary>Jogo sem conhecimento próprio: as palavras comuns pelo nome do bloco (qualquer prefixo), sem cadeia de ferramentas.</summary>
    public VoxelGame()
    {
        DefineCommonWords(string.Empty);
    }

    /// <summary>O vocabulário (palavras → recursos).</summary>
    public VoxelVocabulary Vocabulary { get; } = new();

    /// <summary>Blocos que dá para gastar numa ponte, do mais barato ao menos (padrões de <see cref="BlockMatcher"/>).</summary>
    public BlockMatcher CheapBlocks { get; protected set; } = new("dirt|cobblestone|cobbled_deepslate|netherrack|stone|andesite|diorite|granite|tuff");

    /// <summary>
    /// O planejador de trás para frente (de que cada coisa é feita e de onde sai); nulo = jogo sem esse conhecimento.
    /// Dá para acrescentar receitas: <c>VoxelGame.For(ctx.Session).Goals!.Recipes["barrel"] = ...</c>.
    /// </summary>
    public GoalPlanner? Goals { get; protected set; }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameSession, VoxelGame> PerSession = new();

    /// <summary>
    /// O conhecimento do jogo da sessão (<c>minecraft</c>, <c>mock</c>; outro = genérico) — o MESMO objeto para a sessão
    /// inteira: o que um script muda (ex.: <c>VoxelGame.For(ctx.Session).Vocabulary.Define("pedra", ...)</c>) vale também
    /// para as ferramentas da IA e para os <see cref="VoxelJobs"/>.
    /// </summary>
    public static VoxelGame For(GameSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return PerSession.GetValue(session, s => For(s.Game));
    }

    /// <summary>Usa <paramref name="game"/> como o conhecimento da sessão (um jogo próprio, herdando de <see cref="VoxelGame"/>).</summary>
    public static void Use(GameSession session, VoxelGame game)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(game);
        PerSession.AddOrUpdate(session, game);
    }

    /// <summary>Um conhecimento NOVO de um jogo pelo nome (não é o da sessão: mudanças nele não valem para os outros).</summary>
    public static VoxelGame For(string game) => (game ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "minecraft" => new MinecraftVoxelGame(),
        "mock" => new MockVoxelGame(),
        _ => new VoxelGame(),
    };

    /// <summary>
    /// O nível de um item como ferramenta do tipo <paramref name="tool"/> (0 = não é essa ferramenta). Padrão pelo nome:
    /// <c>wooden_</c>/<c>golden_</c> 1, <c>stone_</c> 2, <c>iron_</c> 3, <c>diamond_</c> 4, <c>netherite_</c> 5.
    /// </summary>
    public virtual int ToolTier(string itemId, string tool)
    {
        if (string.IsNullOrEmpty(itemId) || string.IsNullOrEmpty(tool))
        {
            return 0;
        }

        var path = BlockProps.PathOf(itemId).ToLowerInvariant();
        if (!path.EndsWith("_" + tool, StringComparison.Ordinal) && path != tool)
        {
            return 0;
        }

        return path switch
        {
            _ when path.StartsWith("netherite_", StringComparison.Ordinal) => 5,
            _ when path.StartsWith("diamond_", StringComparison.Ordinal) => 4,
            _ when path.StartsWith("iron_", StringComparison.Ordinal) => 3,
            _ when path.StartsWith("stone_", StringComparison.Ordinal) => 2,
            _ => 1,
        };
    }

    /// <summary>O melhor nível de <paramref name="tool"/> que o inventário tem.</summary>
    public int BestTier(InventoryState inventory, string tool) =>
        Carried(inventory).Select(i => ToolTier(i.Id, tool)).DefaultIfEmpty(0).Max();

    /// <summary>
    /// Garante uma ferramenta <paramref name="tool"/> de pelo menos <paramref name="tier"/> (junta material e fabrica).
    /// Padrão: não sabe fabricar.
    /// </summary>
    public virtual Task<WorkResult> EnsureToolAsync(VoxelWorker worker, string tool, int tier, CancellationToken ct) =>
        Task.FromResult(WorkResult.Fail($"não sei fabricar {ToolLabel(tool, tier)} neste jogo", "missing_tool"));

    /// <summary>
    /// Aproveita a oportunidade de melhorar as ferramentas com o que carrega (ex.: Minecraft — picareta de pedra assim que
    /// tiver 3 pedregulhos). Chamado entre os planos do "obter"; falhar aqui não atrapalha nada. Padrão: nada.
    /// </summary>
    public virtual Task UpgradeToolsAsync(VoxelWorker worker, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Nome para falar de uma ferramenta.</summary>
    public virtual string ToolLabel(string tool, int tier)
    {
        var what = tool switch
        {
            "pickaxe" => "picareta",
            "axe" => "machado",
            "shovel" => "pá",
            "hoe" => "enxada",
            _ => tool,
        };
        var of = tier switch
        {
            <= 1 => "de madeira",
            2 => "de pedra",
            3 => "de ferro",
            4 => "de diamante",
            _ => "de netherite",
        };
        return $"{what} {of}";
    }

    /// <summary>Tudo o que carrega (mãos, barra e mochila; não a armadura).</summary>
    public static IEnumerable<InventoryItem> Carried(InventoryState inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        if (inventory.MainHand is { } main && !main.IsEmpty)
        {
            yield return main;
        }

        if (inventory.OffHand is { } off && !off.IsEmpty)
        {
            yield return off;
        }

        foreach (var i in inventory.Hotbar.Concat(inventory.Backpack))
        {
            if (!i.IsEmpty)
            {
                yield return i;
            }
        }
    }

    /// <summary>Quantos itens casam <paramref name="items"/>.</summary>
    public static int Count(InventoryState inventory, BlockMatcher items) =>
        Carried(inventory).Where(i => items.MatchesId(i.Id)).Sum(i => i.Count);

    /// <summary>Define as palavras comuns aos jogos "parecidos com Minecraft" num prefixo (<c>minecraft</c>, <c>mock</c>; vazio = qualquer).</summary>
    protected void DefineCommonWords(string ns)
    {
        var p = string.IsNullOrEmpty(ns) ? string.Empty : ns + ":";
        var v = Vocabulary;
        v.Define("pedra", "pedra", $"{p}stone|{p}cobblestone", $"{p}cobblestone|{p}stone", aliases: ["pedregulho", "stone", "cobblestone", "rocha"]);
        v.Define("madeira", "madeira", $"#{p}logs|{p}*_log|{p}*_stem", $"{p}*_log|{p}*_stem|{p}*_wood", aliases: ["tronco", "wood", "log", "logs", "arvore", "lenha"], surface: true);
        v.Define("terra", "terra", $"{p}dirt|{p}grass_block|{p}coarse_dirt|{p}rooted_dirt", $"{p}dirt", aliases: ["dirt", "grama"]);
        v.Define("areia", "areia", $"{p}sand", $"{p}sand", aliases: ["sand"]);
        v.Define("cascalho", "cascalho", $"{p}gravel", $"{p}gravel|{p}flint", aliases: ["gravel"]);
        v.Define("carvao", "carvão", $"#{p}coal_ores|{p}*coal_ore", $"{p}coal", bestY: 48, aliases: ["coal", "carvao mineral"]);
        v.Define("ferro", "ferro", $"#{p}iron_ores|{p}*iron_ore", $"{p}raw_iron|{p}iron_ingot", underground: true, bestY: 16, aliases: ["iron", "minerio de ferro"]);
        v.Define("cobre", "cobre", $"#{p}copper_ores|{p}*copper_ore", $"{p}raw_copper|{p}copper_ingot", underground: true, bestY: 48, aliases: ["copper"]);
        v.Define("ouro", "ouro", $"#{p}gold_ores|{p}*gold_ore", $"{p}raw_gold|{p}gold_ingot", underground: true, bestY: -16, aliases: ["gold"]);
        v.Define("diamante", "diamante", $"#{p}diamond_ores|{p}*diamond_ore", $"{p}diamond", underground: true, bestY: -58, aliases: ["diamond", "diamantes"]);
        v.Define("redstone", "redstone", $"#{p}redstone_ores|{p}*redstone_ore", $"{p}redstone", underground: true, bestY: -58, aliases: ["pedra vermelha"]);
        v.Define("lapis", "lápis-lazúli", $"#{p}lapis_ores|{p}*lapis_ore", $"{p}lapis_lazuli", underground: true, bestY: 0, aliases: ["lapis lazuli"]);
        v.Define("esmeralda", "esmeralda", $"#{p}emerald_ores|{p}*emerald_ore", $"{p}emerald", underground: true, bestY: 100, aliases: ["emerald"]);
        v.Define("minerio", "minério", $"{p}*_ore", $"{p}coal|{p}raw_*|{p}diamond|{p}redstone|{p}lapis_lazuli|{p}emerald", underground: true, bestY: 16, aliases: ["ore", "minerios"]);
        v.Define("ardosia", "ardósia", $"{p}deepslate|{p}cobbled_deepslate", $"{p}cobbled_deepslate", underground: true, bestY: -8, aliases: ["deepslate"]);
        v.Define("granito", "granito", $"{p}granite", $"{p}granite", aliases: ["granite"]);
        v.Define("diorito", "diorito", $"{p}diorite", $"{p}diorite", aliases: ["diorite"]);
        v.Define("andesito", "andesito", $"{p}andesite", $"{p}andesite", aliases: ["andesite"]);
        v.Define("argila", "argila", $"{p}clay", $"{p}clay_ball", aliases: ["clay"]);
    }
}

/// <summary>Resultado de um comportamento do <see cref="VoxelWorker"/>: sucesso, a frase (pt-BR) e quantos conseguiu.</summary>
/// <param name="Success">Deu certo.</param>
/// <param name="Message">O que aconteceu, para falar/registrar.</param>
/// <param name="Count">Quantos itens/blocos conseguiu.</param>
/// <param name="Reason">Na falha, o motivo curto (<c>missing_tool</c>, <c>no_path</c>, <c>not_found</c>, <c>danger</c>...).</param>
public sealed record WorkResult(bool Success, string Message, int Count = 0, string? Reason = null)
{
    /// <summary>Deu certo.</summary>
    public static WorkResult Ok(string message, int count = 0) => new(true, message, count);

    /// <summary>Falhou.</summary>
    public static WorkResult Fail(string message, string reason, int count = 0) => new(false, message, count, reason);

    /// <summary>Num "desisti" (<c>gave_up</c>): os planos que tentou, em ordem.</summary>
    public IReadOnlyList<string> Tried { get; init; } = [];

    /// <summary>Num "desisti": o motivo do último plano (<c>missing_tool</c>, <c>not_found</c>...).</summary>
    public string? LastReason { get; init; }

    /// <inheritdoc />
    public override string ToString() => Message;
}

/// <summary>
/// Minecraft: o vocabulário (<c>"pedra"</c> = pedra e pedregulho, nada de diorito/andesito; mude com
/// <see cref="VoxelVocabulary.Define"/>) e a cadeia de ferramentas: madeira → tábuas → mesa → gravetos → picareta de
/// madeira → pedregulho → picareta de pedra → ferro e fornalha → picareta de ferro → diamante (<see cref="VoxelGame.Goals"/>).
/// </summary>
public class MinecraftVoxelGame : VoxelGame
{
    /// <summary>Cria com o prefixo <c>minecraft</c>.</summary>
    public MinecraftVoxelGame()
        : this("minecraft")
    {
    }

    /// <summary>Cria com outro prefixo (jogos/mods com os mesmos nomes).</summary>
    protected MinecraftVoxelGame(string ns)
    {
        Ns = ns;
        DefineCommonWords(ns);
        Goals = new GoalPlanner(this, ns);
        CheapBlocks = new BlockMatcher($"{ns}:dirt|{ns}:cobblestone|{ns}:cobbled_deepslate|{ns}:netherrack|{ns}:andesite|{ns}:diorite|{ns}:granite|{ns}:tuff|{ns}:stone");
    }

    /// <summary>O prefixo dos ids.</summary>
    protected string Ns { get; }

    /// <inheritdoc />
    public override async Task<WorkResult> EnsureToolAsync(VoxelWorker worker, string tool, int tier, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(worker);
        var inv = await worker.Body.InventoryAsync(ct).ConfigureAwait(false);
        if (BestTier(inv, tool) >= tier)
        {
            return WorkResult.Ok($"já tenho {ToolLabel(tool, tier)}");
        }

        // De trás para frente: o que a ferramenta pede, o que falta disso, a ferramenta para conseguir o que falta...
        var made = await worker.AchieveAsync(GoalPlanner.ToolItem(tool, tier), 1, null, ct).ConfigureAwait(false);
        return made.Success
            ? WorkResult.Ok($"fiz {ToolLabel(tool, tier)}", 1)
            : WorkResult.Fail($"não consegui fazer {ToolLabel(tool, tier)}: {made.Message}", made.Reason is "inventory_full" or "danger" ? made.Reason : "missing_tool");
    }

    /// <inheritdoc />
    public override async Task UpgradeToolsAsync(VoxelWorker worker, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(worker);
        var inv = await worker.Body.InventoryAsync(ct).ConfigureAwait(false);
        var stones = Count(inv, new BlockMatcher($"{Ns}:cobblestone|{Ns}:cobbled_deepslate|{Ns}:blackstone"));
        if (BestTier(inv, "pickaxe") is 1 && stones >= 3)
        {
            worker.Think("já que tenho pedregulho, vou fazer uma picareta de pedra (cava mais rápido)");
            var made = await worker.Body.CraftAsync($"{Ns}:stone_pickaxe", 1, ct).ConfigureAwait(false);
            if (made.Is("no_space_for_table") && await worker.MakeRoomAsync(ct).ConfigureAwait(false))
            {
                made = await worker.Body.CraftAsync($"{Ns}:stone_pickaxe", 1, ct).ConfigureAwait(false);
            }

            if (!made.Success)
            {
                worker.Report($"não deu para a picareta de pedra agora ({MissingText(made)})");
            }
        }
    }

    // "falta minecraft:stick x2" ou o motivo.
    private static string MissingText(BodyResult r) =>
        r.Text("missing") is { Length: > 0 } m ? $"falta {m}" : r.Message ?? r.Reason ?? "o jogo não deixou";
}

/// <summary>O adaptador de teste (<c>mock</c>): os mesmos nomes do Minecraft com o prefixo <c>mock</c>.</summary>
public sealed class MockVoxelGame : MinecraftVoxelGame
{
    /// <summary>Cria.</summary>
    public MockVoxelGame()
        : base("mock")
    {
    }
}
