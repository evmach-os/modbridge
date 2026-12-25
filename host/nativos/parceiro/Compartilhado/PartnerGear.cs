// PartnerGear — o EQUIPAMENTO do parceiro (protocolo 1.4): o que ele carrega, os apelidos em português dos itens e
// dos blocos de mineração, e os ajudantes de equipar, ler o inventário e entender o fim de uma mineração.
// Os apelidos valem no singular e no plural ("madeira"/"madeiras", "tronco"/"troncos", "carvão"/"carvões": Forms) e a
// quantidade, em dígitos ou por extenso ("!obter seis madeiras", "vinte e cinco", "meia dúzia": SplitCount/WithDigits).
//
// O que o jogo faz sozinho (Minecraft):
// - receber: agachado + clique direito nele COM um item na mão, ou jogar o item (Q) perto dele. Ele equipa sozinho:
//   a melhor arma na mão principal, escudo na mão secundária, armadura no corpo se for melhor; o resto (ferramentas,
//   comida, blocos...) vai para a mochila. O jogo avisa com "companion.item_received" (Eventos/companion.item_received);
// - quebrar UM bloco (protocolo 1.8, "companion.dig"): usa a melhor ferramenta que carrega, gasta durabilidade e
//   recolhe o que cair. Sem a ferramenta certa o bloco não dá nada (a regra do jogador): ele não quebra e avisa o que
//   falta (reason "missing_tool", needed "stone_pickaxe"). QUAL bloco quebrar e por onde andar é do host
//   (ModBridge.Voxels: o "minerar" é o VoxelWorker.GatherAsync — o que está à vista, senão túnel/escada);
// - atacar: segura a melhor arma; ao minerar, a ferramenta — e volta à arma no fim.
// O que fica com o script: chamar, esperar e contar (memória), e falar em português.
//
// Capacidades: "companion.inventory" (Companions.GetInventoryAsync e EquipAsync) e "companion.dig" (BreakBlockAsync). Num
// servidor com o ModBridge, cavar precisa da permissão "companion.dig" (ligada por padrão para o dono).
//
// Partner.Gear guarda o último inventário lido (o cérebro relê a cada 5 s; quem muda o equipamento relê na hora). O
// resumo dele vira o fato "equipamento" da memória do mundo (PartnerMemory.KeepEquipment).

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>Um alvo de mineração: o que vai para o host (palavra do vocabulário, ID ou tag) e o nome falado.</summary>
/// <param name="Target">"ferro", "pedra", "minerio", "minecraft:iron_ore", "#minecraft:logs"...</param>
/// <param name="Label">"minério de ferro", "pedra"...</param>
public sealed record MineTarget(string Target, string Label);

/// <summary>Uma pilha recolhida: ID e quantidade.</summary>
public readonly record struct ItemCount(string Id, int Count);

/// <summary>O fim de uma mineração (um trabalho "gather" do host: <see cref="FromTask"/>).</summary>
/// <param name="Success">Terminou bem?</param>
/// <param name="Mined">Blocos quebrados (também numa falha: o que deu antes de parar).</param>
/// <param name="Items">O que ele recolheu.</param>
/// <param name="Reason">Na falha: no_block_in_radius, missing_tool, inventory_full, timeout, interrupted ou not_allowed.</param>
/// <param name="Needed">Com missing_tool: a ferramenta que falta (ex.: "stone_pickaxe").</param>
public sealed record MineResult(bool Success, long Mined, IReadOnlyList<ItemCount> Items, string? Reason, string? Needed)
{
    /// <summary>
    /// Lê o evento. "items" pode vir como lista de textos ("minecraft:raw_iron x 2") ou de mapas ({id, count}); os
    /// dois funcionam aqui.
    /// </summary>
    public static MineResult From(GameEvent e) =>
        new(
            e.GetBool("success") ?? false,
            Math.Max(0, e.GetLong("mined") ?? 0),
            PartnerGear.ReadItems(e.Get("items")),
            Blank(e.GetString("reason")),
            Blank(e.GetString("needed")));

    /// <summary>
    /// O fim de um "gather" do host (PartnerTasks.RunHostAsync): blocos = o que ele juntou, itens = o que entrou no
    /// inventário. Nada achado vira "no_block_in_radius" (só à vista) ou "nothing_found" (cavou procurando e não achou).
    /// </summary>
    public static MineResult FromTask(TaskResult task, bool visibleOnly)
    {
        var reason = task.Reason;
        if (!task.Success && task.Count == 0 && reason is "nothing_found" or "partial")
        {
            reason = visibleOnly ? "no_block_in_radius" : "nothing_found";
        }

        return new MineResult(task.Success, task.Count, [.. task.Obtained, .. task.Extras], reason, null);
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

public static class PartnerGear
{
    /// <summary>
    /// Apelidos (sem acento, minúsculas) → alvo de mineração (a palavra do vocabulário do host, VoxelGame.Vocabulary;
    /// "pedra" = pedra e pedregulho). Aceita também os nomes em inglês. O plural
    /// vale sozinho (<see cref="Forms"/>: "madeiras" → "madeira", "carvões" → "carvao"); os daqui são só os de sempre.
    /// </summary>
    private static readonly (string[] Aliases, MineTarget Target)[] MineTargets =
    [
        (["ferro", "ferros"], new("ferro", "minério de ferro")),
        (["carvao", "carvoes"], new("carvao", "minério de carvão")),
        (["cobre", "cobres"], new("cobre", "minério de cobre")),
        (["ouro", "ouros"], new("ouro", "minério de ouro")),
        (["diamante", "diamantes"], new("diamante", "minério de diamante")),
        (["redstone"], new("redstone", "minério de redstone")),
        (["lapis", "lapis-lazuli", "lapis lazuli"], new("lapis", "minério de lápis-lazúli")),
        (["esmeralda", "esmeraldas"], new("esmeralda", "minério de esmeralda")),
        (["pedra", "pedras", "pedregulho", "stone"], new("pedra", "pedra")),
        (["madeira", "madeiras", "tronco", "troncos", "tronco de madeira", "arvore", "arvores", "lenha", "wood"], new("madeira", "madeira")),
        (["terra", "terras", "dirt"], new("terra", "terra")),
        (["areia", "areias", "sand"], new("areia", "areia")),
        (["cascalho", "cascalhos", "gravel"], new("cascalho", "cascalho")),
        (["minerio", "minerios", "ore"], new("minerio", "minério")),
        (["qualquer", "qualquer coisa", "tudo", "any"], new("qualquer", "qualquer bloco")),
    ];

    // Números por extenso ("pega seis madeiras", "!obter vinte e cinco pedras"). "um"/"uma" ficam com o SplitCount (só no
    // começo: no meio, são artigo); "meia dúzia", "uma dúzia" e "duas dúzias" também valem.
    private static readonly Dictionary<string, int> NumberWords = new(StringComparer.Ordinal)
    {
        ["dois"] = 2, ["duas"] = 2, ["tres"] = 3, ["quatro"] = 4, ["cinco"] = 5, ["seis"] = 6, ["sete"] = 7, ["oito"] = 8,
        ["nove"] = 9, ["dez"] = 10, ["onze"] = 11, ["doze"] = 12, ["treze"] = 13, ["quatorze"] = 14, ["catorze"] = 14,
        ["quinze"] = 15, ["dezesseis"] = 16, ["dezasseis"] = 16, ["dezessete"] = 17, ["dezassete"] = 17, ["dezoito"] = 18,
        ["dezenove"] = 19, ["dezanove"] = 19, ["vinte"] = 20, ["trinta"] = 30, ["quarenta"] = 40, ["cinquenta"] = 50,
        ["sessenta"] = 60, ["setenta"] = 70, ["oitenta"] = 80, ["noventa"] = 90, ["cem"] = 100,
    };

    /// <summary>Itens comuns: ID, nome falado e apelidos (sem acento) para "!me-da", "!pegar" e "!equipar".</summary>
    private static readonly (string Id, string Name, string[] Aliases)[] KnownItems =
    [
        ("minecraft:bread", "pão", ["pao", "paes"]),
        ("minecraft:apple", "maçã", ["maca", "macas"]),
        ("minecraft:golden_apple", "maçã dourada", ["maca dourada"]),
        ("minecraft:cooked_beef", "bife", ["bife", "carne"]),
        ("minecraft:cooked_porkchop", "costeleta assada", ["costeleta", "porco"]),
        ("minecraft:cooked_chicken", "frango assado", ["frango"]),
        ("minecraft:cooked_mutton", "carneiro assado", ["carneiro"]),
        ("minecraft:baked_potato", "batata assada", ["batata assada"]),
        ("minecraft:potato", "batata", ["batata", "batatas"]),
        ("minecraft:carrot", "cenoura", ["cenoura", "cenouras"]),
        ("minecraft:cookie", "biscoito", ["biscoito", "biscoitos"]),
        ("minecraft:cobblestone", "pedregulho", ["pedra", "pedras", "pedregulho"]),
        ("minecraft:stone", "pedra lisa", ["pedra lisa"]),
        ("minecraft:dirt", "terra", ["terra"]),
        ("minecraft:sand", "areia", ["areia"]),
        ("minecraft:gravel", "cascalho", ["cascalho"]),
        ("minecraft:oak_log", "tronco de carvalho", ["tronco", "troncos", "madeira", "madeiras", "lenha"]),
        ("minecraft:oak_planks", "tábuas de carvalho", ["tabua", "tabuas"]),
        ("minecraft:stick", "graveto", ["graveto", "gravetos"]),
        ("minecraft:torch", "tocha", ["tocha", "tochas"]),
        ("minecraft:crafting_table", "mesa de trabalho", ["mesa", "mesa de trabalho", "bancada"]),
        ("minecraft:furnace", "fornalha", ["fornalha", "forno"]),
        ("minecraft:chest", "baú", ["bau", "baus"]),
        ("minecraft:bucket", "balde", ["balde"]),
        ("minecraft:ladder", "escada de mão", ["escada de mao"]),
        ("minecraft:charcoal", "carvão vegetal", ["carvao vegetal"]),
        ("minecraft:cobbled_deepslate", "pedregulho de ardósia", ["ardosia"]),
        ("minecraft:coal", "carvão", ["carvao"]),
        ("minecraft:raw_iron", "ferro bruto", ["ferro", "ferros", "ferro bruto"]),
        ("minecraft:iron_ingot", "barra de ferro", ["barra de ferro", "lingote de ferro"]),
        ("minecraft:raw_copper", "cobre bruto", ["cobre", "cobre bruto"]),
        ("minecraft:copper_ingot", "barra de cobre", ["barra de cobre"]),
        ("minecraft:raw_gold", "ouro bruto", ["ouro", "ouro bruto"]),
        ("minecraft:gold_ingot", "barra de ouro", ["barra de ouro"]),
        ("minecraft:diamond", "diamante", ["diamante", "diamantes"]),
        ("minecraft:emerald", "esmeralda", ["esmeralda", "esmeraldas"]),
        ("minecraft:redstone", "redstone", ["redstone"]),
        ("minecraft:lapis_lazuli", "lápis-lazúli", ["lapis", "lapis-lazuli", "lapis lazuli"]),
        ("minecraft:flint", "pederneira", ["pederneira"]),
        ("minecraft:arrow", "flecha", ["flecha", "flechas"]),
        ("minecraft:bow", "arco", ["arco"]),
        ("minecraft:crossbow", "besta", ["besta"]),
        ("minecraft:shield", "escudo", ["escudo"]),
        ("minecraft:trident", "tridente", ["tridente"]),
    ];

    // Ferramentas, armas e armaduras: "<material>_<peça>" → "<peça> de <material>" ("iron_sword" → "espada de ferro").
    private static readonly Dictionary<string, string> Pieces = new(StringComparer.Ordinal)
    {
        ["sword"] = "espada",
        ["pickaxe"] = "picareta",
        ["axe"] = "machado",
        ["shovel"] = "pá",
        ["hoe"] = "enxada",
        ["helmet"] = "capacete",
        ["chestplate"] = "peitoral",
        ["leggings"] = "calças",
        ["boots"] = "botas",
    };

    private static readonly Dictionary<string, string> Materials = new(StringComparer.Ordinal)
    {
        ["wooden"] = "madeira",
        ["stone"] = "pedra",
        ["iron"] = "ferro",
        ["golden"] = "ouro",
        ["gold"] = "ouro",
        ["diamond"] = "diamante",
        ["netherite"] = "netherite",
        ["leather"] = "couro",
        ["chainmail"] = "malha",
        ["copper"] = "cobre",
        ["coal"] = "carvão",
        ["lapis"] = "lápis-lazúli",
        ["emerald"] = "esmeralda",
        ["redstone"] = "redstone",
        ["quartz"] = "quartzo",
    };

    // "!equipar espada", "!me-da picareta": a peça falada → o fim do ID ("_sword"...).
    private static readonly Dictionary<string, string> PieceWords = new(StringComparer.Ordinal)
    {
        ["espada"] = "sword",
        ["picareta"] = "pickaxe",
        ["machado"] = "axe",
        ["pa"] = "shovel",
        ["enxada"] = "hoe",
        ["capacete"] = "helmet",
        ["peitoral"] = "chestplate",
        ["calca"] = "leggings",
        ["calcas"] = "leggings",
        ["bota"] = "boots",
        ["botas"] = "boots",
    };

    // Pedaços do ID que contam como comida, flor ou equipamento (para o agradecimento e a afinidade).
    private static readonly string[] FoodWords =
    [
        "bread", "apple", "beef", "porkchop", "chicken", "mutton", "rabbit", "cod", "salmon", "potato", "carrot",
        "beetroot", "melon_slice", "berries", "cookie", "pie", "stew", "soup", "cake", "honey_bottle",
    ];

    private static readonly string[] FlowerWords =
    [
        "poppy", "dandelion", "tulip", "orchid", "allium", "azure_bluet", "oxeye_daisy", "cornflower",
        "lily_of_the_valley", "sunflower", "lilac", "peony", "rose", "torchflower",
    ];

    private static readonly string[] GearWords =
    [
        "sword", "pickaxe", "axe", "shovel", "hoe", "mace", "trident", "bow", "shield", "helmet", "chestplate", "leggings", "boots",
        "fishing_rod", "shears",
    ];

    private static readonly HashSet<string> Fillers = new(StringComparer.Ordinal) { "de", "do", "da", "dos", "das", "o", "a", "os", "as" };

    private static readonly Regex TextItem = new(@"^(?<id>\S+?)\s*[x×*]\s*(?<n>\d+)$|^(?<n>\d+)\s*[x×*]?\s+(?<id>\S+)$", RegexOptions.CultureInvariant);

    // ------------------------------------------------------------------ nomes e apelidos

    /// <summary>Texto sem acento, minúsculo e com espaços simples: "  Minério " → "minerio".</summary>
    public static string Plain(string? text)
    {
        var decomposed = (text ?? string.Empty).Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }

        return string.Join(' ', sb.ToString().Normalize(NormalizationForm.FormC).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Nome falado de um item ou bloco: "minecraft:bread" → "pão"; "minecraft:iron_sword" → "espada de ferro".</summary>
    public static string ItemName(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return "um item";
        }

        var full = FullId(id);
        foreach (var known in KnownItems)
        {
            if (known.Id == full)
            {
                return known.Name;
            }
        }

        var path = IdPath(full);
        var cut = path.LastIndexOf('_');
        if (cut > 0 && Pieces.TryGetValue(path[(cut + 1)..], out var piece) && Materials.TryGetValue(path[..cut], out var material))
        {
            return $"{piece} de {material}";
        }

        if (path.EndsWith("_ore", StringComparison.Ordinal))
        {
            var ore = path[..^4].Replace("deepslate_", string.Empty, StringComparison.Ordinal).Replace("nether_", string.Empty, StringComparison.Ordinal);
            return Materials.TryGetValue(ore, out var name) ? $"minério de {name}" : $"minério de {ore.Replace('_', ' ')}";
        }

        return path.Replace('_', ' ');
    }

    /// <summary>"uma picareta de pedra", "um machado de ferro" (para "preciso de ...").</summary>
    public static string WithArticle(string? id)
    {
        var name = ItemName(id);
        var first = name.Split(' ')[0];
        return first is "machado" or "arco" or "escudo" or "capacete" or "peitoral" or "tridente" or "pão" or "baú" or "balde" or "graveto" or "carvão"
            ? $"um {name}"
            : $"uma {name}";
    }

    /// <summary>Onde o item foi parar, falado: "main" → "na mão".</summary>
    public static string SlotName(string? slot) => slot switch
    {
        "main" => "na mão",
        "off" => "na outra mão",
        "head" => "na cabeça",
        "chest" => "no peito",
        "legs" => "nas pernas",
        "feet" => "nos pés",
        _ => "na mochila",
    };

    /// <summary>"comida", "flor", "equipamento" (arma, ferramenta, armadura, escudo) ou "item".</summary>
    public static string GiftKind(string? id)
    {
        var path = IdPath(FullId(id ?? string.Empty));
        if (FoodWords.Any(w => path.Contains(w, StringComparison.Ordinal)))
        {
            return "comida";
        }

        if (FlowerWords.Any(w => path.Contains(w, StringComparison.Ordinal)))
        {
            return "flor";
        }

        return GearWords.Any(w => path == w || path.EndsWith("_" + w, StringComparison.Ordinal)) ? "equipamento" : "item";
    }

    /// <summary>
    /// "!minerar ferro" → ferro (a palavra do vocabulário do host). Aceita os apelidos (ferro, carvão, cobre, ouro, diamante, redstone,
    /// lápis, esmeralda, pedra, madeira, terra, areia, cascalho, minério, qualquer), um ID ("minecraft:iron_ore"), uma
    /// tag ("#minecraft:iron_ores") ou um nome de bloco em inglês ("obsidian"). Nulo = não entendi.
    /// </summary>
    public static MineTarget? MineTargetFor(string? text)
    {
        var plain = Plain(text);
        if (plain.Length == 0)
        {
            return null;
        }

        foreach (var (aliases, target) in MineTargets)
        {
            if (Matches(aliases, plain))
            {
                return target;
            }
        }

        if (plain.StartsWith('#') || plain.Contains(':'))
        {
            return new MineTarget(plain, ItemName(plain.TrimStart('#')));
        }

        return IsIdWord(plain) ? new MineTarget("minecraft:" + plain, ItemName(plain)) : null;
    }

    /// <summary>Os apelidos de mineração, para as mensagens de ajuda.</summary>
    public static string MineAliases => "ferro, carvão, cobre, ouro, diamante, redstone, lápis, esmeralda, pedra, madeira, terra, areia, cascalho, minério ou qualquer";

    /// <summary>
    /// É um dos apelidos de mineração da tabela ("ferro", "carvão", "pedras", "madeiras"...)? IDs, tags e palavras soltas
    /// ("obsidian") não contam — o <see cref="MineTargetFor"/> aceita, mas o reconhecedor de ordens do chat
    /// (Compartilhado/PartnerIntents.cs, na versão com IA) só confia na tabela.
    /// </summary>
    public static bool IsMineAlias(string? text)
    {
        var plain = Plain(text);
        return plain.Length > 0 && MineTargets.Any(t => Matches(t.Aliases, plain));
    }

    /// <summary>
    /// As formas de um apelido para procurar nas tabelas: o texto como veio e o singular — da primeira palavra ("troncos de
    /// madeira" → "tronco de madeira") e de todas. "madeiras" → "madeira", "carvoes" → "carvao", "paes" → "pao", "metais"
    /// → "metal", "flores" → "flor". Recebe o texto já sem acento (<see cref="Plain"/>); a primeira forma é sempre ele.
    /// </summary>
    public static IEnumerable<string> Forms(string plain)
    {
        yield return plain;
        if (plain.Length == 0)
        {
            yield break;
        }

        var words = plain.Split(' ');
        var seen = new HashSet<string>(StringComparer.Ordinal) { plain };
        foreach (var first in Singulars(words[0]))
        {
            var form = words.Length == 1 ? first : first + " " + string.Join(' ', words.Skip(1));
            if (seen.Add(form))
            {
                yield return form;
            }
        }

        if (words.Length > 1)
        {
            var all = string.Join(' ', words.Select(w => Singulars(w).FirstOrDefault() ?? w));
            if (seen.Add(all))
            {
                yield return all;
            }
        }
    }

    /// <summary>
    /// Um texto com números por extenso vira dígitos, palavra a palavra: "seis madeiras" → "6 madeiras", "vinte e cinco"
    /// → "25", "meia dúzia" → "6", "duas dúzias" → "24". O resto fica como veio (com acento). "um"/"uma" ficam: no começo,
    /// o <see cref="SplitCount"/> entende; no meio, são artigo.
    /// </summary>
    public static List<string> WithDigits(IReadOnlyList<string> words)
    {
        var result = new List<string>(words.Count);
        for (var i = 0; i < words.Count; i++)
        {
            if (NumberAt(words, i, out var value, out var used))
            {
                result.Add(value.ToString(CultureInfo.InvariantCulture));
                i += used - 1;
                continue;
            }

            result.Add(words[i]);
        }

        return result;
    }

    /// <summary>
    /// É um item que se pede pelo nome em português: um apelido da tabela ("pão", "ferro", "tocha", "escudo"), "arma"
    /// ou uma peça, com ou sem o material ("espada", "picareta de ferro")? IDs e palavras soltas não contam.
    /// </summary>
    public static bool IsKnownItem(string? text)
    {
        var plain = Plain(text);
        if (plain.Length == 0)
        {
            return false;
        }

        if (plain == "arma" || KnownAlias(plain) is not null)
        {
            return true;
        }

        var words = plain.Split(' ');
        return PieceOf(words[0]) is not null
               && (words.Length == 1 || (words.Length == 3 && words[1] == "de" && Materials.Values.Any(m => Plain(m) == words[2])));
    }

    /// <summary>
    /// "pão" → "minecraft:bread"; "minecraft:bread" e "bread" → "minecraft:bread". Nulo = vazio, ou uma peça que
    /// depende do que ele carrega ("espada", "picareta", "arma" — ver <see cref="FindCarried"/>).
    /// </summary>
    public static string? ItemIdFor(string? text)
    {
        var plain = Plain(text);
        if (plain.Length == 0 || plain == "arma" || PieceOf(plain) is not null)
        {
            return null;
        }

        if (KnownAlias(plain) is { } known)
        {
            return known;
        }

        if (plain.Contains(':'))
        {
            return plain;
        }

        return IsIdWord(plain) ? "minecraft:" + plain : null;
    }

    /// <summary>
    /// Separa a quantidade do resto: "5 de ferro" → ("ferro", 5); "pão 2" → ("pão", 2); "um pão" → ("pão", 1);
    /// "seis madeiras" → ("madeiras", 6); "barra de ferro" → ("barra de ferro", nulo).
    /// </summary>
    public static (string What, int? Count) SplitCount(string? text)
    {
        int? count = null;
        var words = new List<string>();
        foreach (var word in WithDigits((text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)))
        {
            var plain = Plain(word);
            if (count is null && int.TryParse(plain, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0)
            {
                count = n;
                continue;
            }

            if (count is null && words.Count == 0 && (plain is "um" or "uma"))
            {
                count = 1;
                continue;
            }

            if (words.Count == 0 && Fillers.Contains(plain))
            {
                continue; // "5 de ferro", "o pão"
            }

            words.Add(word);
        }

        return (string.Join(' ', words), count);
    }

    // ------------------------------------------------------------------ o que ele carrega

    /// <summary>Mãos, armadura e mochila (sem os vazios).</summary>
    public static IEnumerable<InventoryItem> Carried(InventoryState inventory)
    {
        var all = new[] { inventory.MainHand, inventory.OffHand }
            .Concat(inventory.Armor)
            .Concat(inventory.Backpack)
            .Concat(inventory.Hotbar);
        foreach (var item in all)
        {
            if (item is { IsEmpty: false })
            {
                yield return item;
            }
        }
    }

    /// <summary>Arma de corpo a corpo (espada, machado, maça, tridente)? Pelas categorias e, sem elas, pelo ID.</summary>
    public static bool IsWeapon(InventoryItem item)
    {
        if (item.Is(ItemKinds.Melee) || item.Is(ItemKinds.Sword) || item.Is(ItemKinds.Axe))
        {
            return true;
        }

        var path = IdPath(item.Id);
        return path.EndsWith("_sword", StringComparison.Ordinal) || path.EndsWith("_axe", StringComparison.Ordinal) || path is "mace" or "trident";
    }

    /// <summary>Ele carrega alguma arma (na mão ou na mochila — ao atacar, o jogo põe a melhor na mão)?</summary>
    public static bool HasWeapon(InventoryState inventory) => Carried(inventory).Any(IsWeapon);

    /// <summary>
    /// Quantos itens ele carrega cujo ID (sem o "minecraft:") combina com <paramref name="match"/> — ex.:
    /// <c>CountCarried(gear, p => p.EndsWith("_log"))</c> = os troncos.
    /// </summary>
    public static int CountCarried(InventoryState inventory, Func<string, bool> match) =>
        Carried(inventory).Where(i => match(IdPath(i.Id))).Sum(i => i.Count);

    /// <summary>Ele carrega uma picareta (qualquer material)?</summary>
    public static bool HasPickaxe(InventoryState inventory) =>
        Carried(inventory).Any(i => IdPath(i.Id).EndsWith("_pickaxe", StringComparison.Ordinal));

    /// <summary>"minecraft:cooked_beef" → "cooked_beef" (o ID sem o "minecraft:").</summary>
    public static string PathOf(string id) => IdPath(id);

    /// <summary>"bread" → "minecraft:bread" ("#minecraft:iron_ores" e "mock:item/apple" ficam como estão).</summary>
    public static string FullIdOf(string id) => FullId(id);

    /// <summary>A peça falada → o fim do ID ("picareta" → "pickaxe"), ou nulo.</summary>
    public static string? PieceSuffix(string? word) => PieceOf(Plain(word));

    /// <summary>É só letras sem acento e "_" (parece um ID do Minecraft: "obsidian", "iron_ore")?</summary>
    public static bool LooksLikeId(string text) => IsIdWord(text);

    /// <summary>
    /// O item que ele carrega e que combina com o pedido: a peça ("arma", "espada", "picareta"); um apelido conhecido
    /// ("pão", "ferro"); um ID ("minecraft:iron_sword", "iron_sword"); ou, para um texto desconhecido, o nome falado
    /// ("dourada" → maçã dourada). Nulo = não tem.
    /// </summary>
    public static InventoryItem? FindCarried(InventoryState inventory, string? text)
    {
        var plain = Plain(text);
        if (plain.Length == 0)
        {
            return null;
        }

        var items = Carried(inventory).ToList();
        if (plain == "arma")
        {
            return items.FirstOrDefault(IsWeapon);
        }

        if (PieceOf(plain) is { } suffix)
        {
            return items.FirstOrDefault(i => IdPath(i.Id).EndsWith("_" + suffix, StringComparison.Ordinal));
        }

        if (KnownAlias(plain) is { } known)
        {
            // Apelido conhecido ("ferro" = ferro bruto): só ele. Não troca por outra coisa "de ferro" (a espada!).
            return items.FirstOrDefault(i => FullId(i.Id) == known);
        }

        if ((plain.Contains(':') || IsIdWord(plain)) && items.FirstOrDefault(i => FullId(i.Id) == FullId(plain)) is { } exact)
        {
            return exact;
        }

        return items.FirstOrDefault(i => Plain(ItemName(i.Id)).Contains(plain, StringComparison.Ordinal))
               ?? items.FirstOrDefault(i => IdPath(i.Id).Contains(plain.Replace(' ', '_'), StringComparison.Ordinal));
    }

    /// <summary>
    /// O equipamento falado: "espada de ferro na mão; escudo na outra mão; vestindo peitoral de ferro; mochila:
    /// picareta de pedra, pão x3". <paramref name="full"/> falso: a mochila só pelo número de itens.
    /// </summary>
    public static string Describe(InventoryState inventory, bool full = true)
    {
        var parts = new List<string>
        {
            inventory.MainHand is { IsEmpty: false } main ? $"{ItemName(main.Id)} na mão" : "mão vazia",
        };
        if (inventory.OffHand is { IsEmpty: false } off)
        {
            parts.Add($"{ItemName(off.Id)} na outra mão");
        }

        var armor = inventory.Armor.Where(a => !a.IsEmpty).Select(a => ItemName(a.Id)).ToList();
        if (armor.Count > 0)
        {
            parts.Add("vestindo " + string.Join(", ", armor));
        }

        var pack = MergeStacks(inventory.Backpack.Where(i => !i.IsEmpty).Select(i => new ItemCount(FullId(i.Id), i.Count)));
        if (pack.Count == 0)
        {
            parts.Add("mochila vazia");
        }
        else if (!full)
        {
            parts.Add(pack.Count == 1 ? "1 tipo de item na mochila" : $"{pack.Count} tipos de item na mochila");
        }
        else
        {
            var shown = pack.Take(8).Select(Format).ToList();
            var more = pack.Count > 8 ? $" e mais {pack.Count - 8}" : string.Empty;
            parts.Add($"mochila: {string.Join(", ", shown)}{more}");
        }

        return string.Join("; ", parts);
    }

    /// <summary>"ferro bruto x2, pedregulho" (as pilhas, juntando o mesmo item).</summary>
    public static string ListItems(IEnumerable<ItemCount> items) => string.Join(", ", MergeStacks(items).Select(Format));

    // ------------------------------------------------------------------ conversa com o jogo

    /// <summary>
    /// Relê o inventário do parceiro (companion.inventory), guarda em Partner.Gear e atualiza o fato "equipamento" da
    /// memória. Sem a capacidade, ou se o jogo recusar: o último lido (ou nulo).
    /// </summary>
    public static async Task<InventoryState?> RefreshAsync(ScriptContext ctx, string companionId, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionInventory))
        {
            return null;
        }

        try
        {
            var inventory = await ctx.Session.Companions.GetInventoryAsync(companionId, ct);
            Partner.Gear = inventory;
            PartnerMemory.KeepEquipment(ctx, Describe(inventory, full: false));
            return inventory;
        }
        catch (ModBridgeException ex)
        {
            if (ctx.Time.Every("inventarioRecusado", TimeSpan.FromSeconds(30)))
            {
                ctx.Log.Debug($"não deu para ler o inventário do parceiro: {ex.Message}");
            }

            return Partner.Gear;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Partner.Gear; // o jogo demorou a responder: fica o último lido
        }
    }

    /// <summary>
    /// Equipa um item que ele carrega ("espada", "escudo", "minecraft:iron_pickaxe"; vazio = o melhor de tudo, slot
    /// "auto"). Devolve se deu certo e a frase para ele falar. Item que ele não tem: o jogo responde NOT_FOUND.
    /// </summary>
    public static async Task<(bool Ok, string Line)> EquipAsync(ScriptContext ctx, string companionId, string? text, string? slot, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionInventory))
        {
            return (false, "Aqui eu não consigo trocar de equipamento (falta companion.inventory).");
        }

        var companions = ctx.Session.Companions;
        var wanted = (text ?? string.Empty).Trim();
        try
        {
            if (wanted.Length == 0)
            {
                await companions.EquipAsync(companionId, null, "auto", ct);
                var best = await RefreshAsync(ctx, companionId, ct);
                return (true, best is null ? "Pronto, peguei o melhor que tenho." : $"Pronto: {Describe(best, full: false)}.");
            }

            var inventory = await RefreshAsync(ctx, companionId, ct);
            var item = inventory is null ? null : FindCarried(inventory, wanted);
            var id = item?.Id ?? ItemIdFor(wanted);
            if (id is null)
            {
                return (false, $"Não tenho {wanted}.");
            }

            var name = ItemName(id);
            var target = string.IsNullOrWhiteSpace(slot) || slot.Trim() == "auto"
                ? (item is not null && (item.Is(ItemKinds.Armor) || item.Is(ItemKinds.Shield)) ? "auto" : "main")
                : slot.Trim();
            var reply = await companions.EquipAsync(companionId, id, target, ct);
            var placed = reply.Data.TryGetValue("slot", out var value) ? value.AsString() : target;
            await RefreshAsync(ctx, companionId, ct);
            return (true, $"Pronto: {name} {SlotName(placed)}.");
        }
        catch (ModBridgeNotFoundException)
        {
            return (false, $"Não tenho {wanted}.");
        }
        catch (ModBridgeInvalidArgumentException ex)
        {
            return (false, $"Não dá para usar {wanted} assim ({ex.Message}).");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Info($"o jogo não deixou o parceiro equipar \"{wanted}\": {ex.Message}");
            return (false, "Não consegui trocar de equipamento agora.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, "O jogo demorou a responder; tente de novo.");
        }
    }

    // ------------------------------------------------------------------ dados do jogo

    /// <summary>A lista "items" de um evento: textos "id x 2" (ou "2x id") ou mapas {id/item, count}.</summary>
    public static IReadOnlyList<ItemCount> ReadItems(Value? value)
    {
        var result = new List<ItemCount>();
        if (value is null)
        {
            return result;
        }

        var entries = value.KindCase == Value.KindOneofCase.ListValue ? value.ListValue.Values.ToList() : new List<Value> { value };
        foreach (var entry in entries)
        {
            if (entry.KindCase == Value.KindOneofCase.MapValue)
            {
                var fields = entry.MapValue.Fields;
                var id = (fields.TryGetValue("id", out var i) ? i.AsString() : null) ?? (fields.TryGetValue("item", out var it) ? it.AsString() : null);
                var count = fields.TryGetValue("count", out var c) ? (int)(c.AsLong() ?? 1) : 1;
                if (!string.IsNullOrWhiteSpace(id))
                {
                    result.Add(new ItemCount(FullId(id), Math.Max(1, count)));
                }

                continue;
            }

            foreach (var piece in (entry.AsString() ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var match = TextItem.Match(piece);
                result.Add(match.Success
                    ? new ItemCount(FullId(match.Groups["id"].Value), int.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture))
                    : new ItemCount(FullId(piece), 1));
            }
        }

        return result;
    }

    // O ID de um apelido da tabela ("pao" → "minecraft:bread", "paes" também), ou nulo.
    private static string? KnownAlias(string plain)
    {
        foreach (var known in KnownItems)
        {
            if (Matches(known.Aliases, plain))
            {
                return known.Id;
            }
        }

        return null;
    }

    // A peça falada ("picareta", "picaretas") → o fim do ID ("pickaxe"), ou nulo.
    private static string? PieceOf(string plain)
    {
        foreach (var form in Forms(plain))
        {
            if (PieceWords.TryGetValue(form, out var suffix))
            {
                return suffix;
            }
        }

        return null;
    }

    /// <summary>O apelido (sem acento) está na lista, no singular ou no plural ("madeiras" acha "madeira")?</summary>
    public static bool Matches(IReadOnlyCollection<string> aliases, string plain) =>
        plain.Length > 0 && Forms(plain).Any(form => aliases.Contains(form, StringComparer.Ordinal));

    // Os singulares possíveis de uma palavra no plural (nenhum se não termina em "s"): "madeiras" → "madeira";
    // "carvoes"/"paes" → "carvao"/"pao"; "metais" → "metal"; "papeis" → "papel"; "flores" → "flor"; "bons" → "bom".
    private static IEnumerable<string> Singulars(string word)
    {
        if (word.Length < 3 || !word.EndsWith('s'))
        {
            yield break;
        }

        yield return word[..^1]; // madeiras, pedras, ferros, troncos, cobres
        if (word.EndsWith("oes", StringComparison.Ordinal) || word.EndsWith("aes", StringComparison.Ordinal))
        {
            yield return word[..^3] + "ao";
        }
        else if (word.EndsWith("ais", StringComparison.Ordinal))
        {
            yield return word[..^3] + "al";
        }
        else if (word.EndsWith("eis", StringComparison.Ordinal))
        {
            yield return word[..^3] + "el";
        }
        else if (word.EndsWith("ns", StringComparison.Ordinal))
        {
            yield return word[..^2] + "m";
        }
        else if (word.Length > 4 && (word.EndsWith("res", StringComparison.Ordinal) || word.EndsWith("zes", StringComparison.Ordinal) || word.EndsWith("ses", StringComparison.Ordinal)))
        {
            yield return word[..^2];
        }
    }

    // Um número por extenso a partir de words[at]: "seis", "vinte e cinco", "meia dúzia", "uma dúzia", "2 dúzias".
    // used = quantas palavras ele ocupa. Dígitos sozinhos não contam (ficam como estão).
    private static bool NumberAt(IReadOnlyList<string> words, int at, out int value, out int used)
    {
        value = 0;
        used = 0;
        string Word(int offset) => at + offset < words.Count ? Plain(words[at + offset]) : string.Empty;
        static bool Dozen(string w) => w is "duzia" or "duzias";

        var first = Word(0);
        if (Dozen(first) || ((first is "meia" or "um" or "uma") && Dozen(Word(1))))
        {
            value = first == "meia" ? 6 : 12;
            used = Dozen(first) ? 1 : 2;
            return true;
        }

        int n;
        if (NumberWords.TryGetValue(first, out var named))
        {
            n = named;
        }
        else if (int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out var digits) && digits > 0 && Dozen(Word(1)))
        {
            n = digits; // "2 dúzias"
        }
        else
        {
            return false;
        }

        var k = 1;
        if (n is >= 20 and < 100 && n % 10 == 0 && Word(k) == "e")
        {
            var unit = Word(k + 1);
            var add = (unit is "um" or "uma") ? 1 : (NumberWords.TryGetValue(unit, out var u) && u < 10 ? u : 0);
            if (add > 0)
            {
                n += add; // "vinte e cinco"
                k += 2;
            }
        }

        if (Dozen(Word(k)))
        {
            n *= 12; // "duas dúzias"
            k++;
        }

        value = n;
        used = k;
        return true;
    }

    // "bread" → "minecraft:bread"; "#minecraft:iron_ores" e "mock:item/apple" ficam como estão.
    private static string FullId(string id)
    {
        var clean = id.Trim().ToLowerInvariant();
        return clean.Contains(':') || clean.StartsWith('#') ? clean : "minecraft:" + clean;
    }

    // "minecraft:cooked_beef" → "cooked_beef"; "mock:item/apple" → "apple".
    private static string IdPath(string id)
    {
        var clean = id.Trim().ToLowerInvariant();
        return clean[(clean.LastIndexOfAny([':', '/']) + 1)..];
    }

    // Só letras sem acento e "_": parece um ID do Minecraft ("obsidian", "deepslate_iron_ore").
    private static bool IsIdWord(string text) => text.Length > 0 && text.All(c => c is (>= 'a' and <= 'z') or '_');

    private static List<ItemCount> MergeStacks(IEnumerable<ItemCount> items) =>
        items.GroupBy(i => i.Id).Select(g => new ItemCount(g.Key, g.Sum(i => i.Count))).ToList();

    private static string Format(ItemCount item) => item.Count > 1 ? $"{ItemName(item.Id)} x{item.Count}" : ItemName(item.Id);
}
