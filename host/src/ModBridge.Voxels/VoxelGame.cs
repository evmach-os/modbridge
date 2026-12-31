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
        DefineWords(GameKnowledge.Model.Blocks!, string.Empty);
    }

    /// <summary>O vocabulário (palavras → recursos).</summary>
    public VoxelVocabulary Vocabulary { get; } = new();

    /// <summary>Blocos que dá para gastar numa ponte, do mais barato ao menos (padrões de <see cref="BlockMatcher"/>).</summary>
    public BlockMatcher CheapBlocks { get; protected set; } = new(GameKnowledge.Model.Blocks!.Cheap);

    /// <summary>
    /// O planejador de trás para frente (de que cada coisa é feita e de onde sai); nulo = jogo sem esse conhecimento.
    /// Dá para acrescentar receitas: <c>VoxelGame.For(ctx.Session).Goals!.Recipes["barrel"] = ...</c>.
    /// </summary>
    public GoalPlanner? Goals { get; protected set; }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameSession, VoxelGame> PerSession = new();

    /// <summary>
    /// O conhecimento do jogo da sessão (<see cref="GameKnowledge"/>; sem arquivo = genérico) — o MESMO objeto para a sessão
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
    public static VoxelGame For(string game) => GameKnowledge.For(game) is { Blocks: not null } known ? new BlockWorldGame(known) : new VoxelGame();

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
    /// Aproveita a oportunidade de melhorar as ferramentas com o que carrega (ex.: picareta de pedra assim que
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

    /// <summary>Define as palavras de um mundo de blocos, com o prefixo dos ids na frente (vazio = qualquer prefixo).</summary>
    protected void DefineWords(BlockKnowledge blocks, string prefix)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        foreach (var (key, w) in blocks.Words)
        {
            Vocabulary.Define(key, w.Label, WithPrefix(w.Blocks, prefix), WithPrefix(w.Items, prefix), w.Underground, w.BestY, w.Aliases, w.Surface);
        }
    }

    /// <summary><c>"#logs|*_log"</c> → <c>"#jogo:logs|jogo:*_log"</c>.</summary>
    internal static string WithPrefix(string names, string prefix) => prefix.Length == 0 ? names
        : string.Join('|', names.Split('|').Select(n => n.Length > 0 && n[0] is '#' or '!' ? $"{n[0]}{prefix}:{n[1..]}" : $"{prefix}:{n}"));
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
/// Um jogo de blocos com arquivo de conhecimento: o vocabulário (<c>"pedra"</c> = pedra e pedregulho; mude com
/// <see cref="VoxelVocabulary.Define"/>) e a cadeia de ferramentas: madeira → tábuas → mesa → gravetos → picareta de
/// madeira → pedregulho → picareta de pedra → ferro e fornalha → picareta de ferro → diamante (<see cref="VoxelGame.Goals"/>).
/// </summary>
public class BlockWorldGame : VoxelGame
{
    /// <summary>Cria com o que se sabe do jogo.</summary>
    /// <param name="known">O conhecimento, com a parte dos blocos.</param>
    public BlockWorldGame(GameKnowledge known)
    {
        ArgumentNullException.ThrowIfNull(known);
        var blocks = known.Blocks ?? throw new ArgumentException($"O conhecimento de \"{known.Game}\" não tem a parte dos blocos.", nameof(known));
        Ns = known.Prefix;
        DefineWords(blocks, Ns);
        Goals = new GoalPlanner(this, blocks, Ns);
        CheapBlocks = new BlockMatcher(WithPrefix(blocks.Cheap, Ns));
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
        var stones = Goals!.Count(inv, "cobblestone");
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

    // "falta jogo:stick x2" ou o motivo.
    private static string MissingText(BodyResult r) =>
        r.Text("missing") is { Length: > 0 } m ? $"falta {m}" : r.Message ?? r.Reason ?? "o jogo não deixou";
}
