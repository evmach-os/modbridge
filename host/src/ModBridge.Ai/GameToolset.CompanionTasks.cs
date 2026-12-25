using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using ModBridge.Sdk;
using InventoryItem = ModBridge.Protocol.V1.InventoryItem;
using InventoryState = ModBridge.Protocol.V1.InventoryState;
using Vec3 = ModBridge.Protocol.V1.Vec3;

namespace ModBridge.Ai;

/// <summary>
/// Protocolo 1.6: as ferramentas do parceiro autônomo (<see cref="ForCompanion"/>), cada uma com a sua capacidade —
/// <c>fabricar</c> e <c>colocar</c> (<c>companion.craft</c>), <c>expressao</c> e <c>mudar_cor</c> (<c>companion.control</c>). Os nomes em português que
/// o modelo usa ("ferro", "mesa de trabalho", "picareta de pedra", "feliz", "preto"...) viram os do protocolo; argumento ruim volta
/// <c>"erro: ..."</c> sem chamar o jogo. Todas são efeitos: em <see cref="DryRun"/> respondem <c>"simulado: ..."</c>.
/// </summary>
public sealed partial class GameToolset
{
    /// <summary>Mais itens que <c>obter</c> e <c>fabricar</c> pedem de uma vez.</summary>
    internal const int MaxTaskCount = 64;

    /// <summary>Por quanto tempo <c>expressao</c> força a expressão (depois o jogo volta ao automático).</summary>
    internal static readonly TimeSpan ExpressionToolDuration = TimeSpan.FromSeconds(10);

    /// <summary>Artigos que o modelo põe na frente do nome ("uma picareta de pedra", "o ferro").</summary>
    private static readonly string[] LeadingArticles = ["um ", "uma ", "uns ", "umas ", "o ", "a ", "os ", "as "];

    /// <summary>Itens e blocos de <c>fabricar</c>/<c>colocar</c> (chave sem acento, minúscula) → id do Minecraft.</summary>
    private static readonly Dictionary<string, string> CraftItemAliases = new(StringComparer.Ordinal)
    {
        ["mesa de trabalho"] = "minecraft:crafting_table",
        ["mesa"] = "minecraft:crafting_table",
        ["mesa de craft"] = "minecraft:crafting_table",
        ["bancada"] = "minecraft:crafting_table",
        ["bancada de trabalho"] = "minecraft:crafting_table",
        ["crafting table"] = "minecraft:crafting_table",
        ["graveto"] = "minecraft:stick",
        ["gravetos"] = "minecraft:stick",
        ["vareta"] = "minecraft:stick",
        ["varetas"] = "minecraft:stick",
        ["stick"] = "minecraft:stick",
        ["sticks"] = "minecraft:stick",
        ["tocha"] = "minecraft:torch",
        ["tochas"] = "minecraft:torch",
        ["torch"] = "minecraft:torch",
        ["torches"] = "minecraft:torch",
        ["fornalha"] = "minecraft:furnace",
        ["forno"] = "minecraft:furnace",
        ["furnace"] = "minecraft:furnace",
        ["bau"] = "minecraft:chest",
        ["baus"] = "minecraft:chest",
        ["chest"] = "minecraft:chest",
        ["escudo"] = "minecraft:shield",
        ["balde"] = "minecraft:bucket",
        ["escada de mao"] = "minecraft:ladder",
        ["fogueira"] = "minecraft:campfire",
        ["arco"] = "minecraft:bow",
        ["flecha"] = "minecraft:arrow",
        ["flechas"] = "minecraft:arrow",
        ["pedregulho"] = "minecraft:cobblestone",
        ["pedregulhos"] = "minecraft:cobblestone",
        ["pedra"] = "minecraft:cobblestone",
        ["terra"] = "minecraft:dirt",
        ["areia"] = "minecraft:sand",
        ["cascalho"] = "minecraft:gravel",
    };

    /// <summary>Nomes de tábuas: o tipo de madeira sai do tronco que ele carrega (<see cref="PlanksFor"/>).</summary>
    private static readonly HashSet<string> PlanksAliases = new(StringComparer.Ordinal)
    {
        "tabua", "tabuas", "tabua de madeira", "tabuas de madeira", "prancha", "pranchas", "planks", "plank",
    };

    /// <summary>Tábuas quando não dá para saber o tronco que ele carrega.</summary>
    private const string DefaultPlanks = "minecraft:oak_planks";

    /// <summary>Fins de id de tronco (o que vem antes é a madeira: <c>birch_log</c> → <c>birch</c>).</summary>
    private static readonly string[] LogSuffixes = ["_log", "_wood", "_stem", "_hyphae"];

    /// <summary>Começos de "tábuas de X" (sem acento).</summary>
    private static readonly string[] PlanksOfPrefixes = ["tabuas de ", "tabua de "];

    /// <summary>"tábuas de X" (sem acento): a madeira.</summary>
    private static readonly Dictionary<string, string> WoodTypes = new(StringComparer.Ordinal)
    {
        ["carvalho"] = "oak",
        ["carvalho escuro"] = "dark_oak",
        ["betula"] = "birch",
        ["pinheiro"] = "spruce",
        ["abeto"] = "spruce",
        ["selva"] = "jungle",
        ["acacia"] = "acacia",
        ["mangue"] = "mangrove",
        ["cerejeira"] = "cherry",
        ["bambu"] = "bamboo",
    };

    /// <summary>Ferramentas/armas "X de Y" (sem acento): o tipo.</summary>
    private static readonly Dictionary<string, string> ToolKinds = new(StringComparer.Ordinal)
    {
        ["picareta"] = "pickaxe",
        ["machado"] = "axe",
        ["espada"] = "sword",
        ["pa"] = "shovel",
        ["enxada"] = "hoe",
    };

    /// <summary>Ferramentas/armas "X de Y" (sem acento): o material.</summary>
    private static readonly Dictionary<string, string> ToolMaterials = new(StringComparer.Ordinal)
    {
        ["madeira"] = "wooden",
        ["pedra"] = "stone",
        ["ferro"] = "iron",
        ["ouro"] = "golden",
        ["diamante"] = "diamond",
    };

    /// <summary>Expressões de <c>expressao</c> (sem acento, minúscula) → as do protocolo (<see cref="CompanionFaces"/>).</summary>
    private static readonly Dictionary<string, string> FaceAliases = BuildFaceAliases();

    /// <summary>As cores de <c>mudar_cor</c> (<see cref="CompanionSkins"/>), para a mensagem de erro.</summary>
    private const string SkinChoices = "azul, vermelho, verde, amarelo, roxo, laranja, rosa, grafite (preto/cinza) ou padrão";

    /// <summary>
    /// Protocolo 1.6: <c>fabricar</c>, <c>colocar</c>, <c>expressao</c> e <c>mudar_cor</c> (as de mundo — obter,
    /// minerar, procurar, cavar — ficam em <c>GameToolset.Voxels.cs</c>, feitas pelo host).
    /// </summary>
    private void AddCompanionTaskTools(string id)
    {
        var s = _session;
        Define<CraftArgs>(
            "fabricar",
            CapabilityNames.CompanionCraft,
            "PASSO: fabrica um item com o que você carrega (se a receita pedir mesa de trabalho, você coloca uma que carregue, "
            + "usa e recolhe). item: mesa de trabalho, tábuas, gravetos, picareta de madeira, picareta de pedra, machado, "
            + "espada ou pá de madeira/pedra/ferro, tocha, fornalha, baú ou um id (ex.: \"minecraft:stone_pickaxe\"). "
            + "quantidade: quantos (opcional, padrão 1). Não busca material: se faltar, o fim diz o que falta (aí use obter). "
            + "ok = começou; o fim chega como evento.",
            async (a, ct) =>
            {
                var wanted = Blank(a.Item);
                if (wanted is null)
                {
                    return "erro: informe item (ex.: \"mesa de trabalho\", \"picareta de pedra\")";
                }

                if (BareToolName(wanted) is { } tool)
                {
                    return $"erro: diga de que material (ex.: \"{tool} de madeira\", \"{tool} de pedra\")";
                }

                var item = NormalizeCraftItem(wanted)!;
                if (IsPlanksAlias(wanted)
                    && await ReadCompanionInventoryAsync(s, id, ct).ConfigureAwait(false) is { } inventory)
                {
                    item = PlanksFor(inventory) ?? item;
                }

                var count = Math.Clamp(a.Count ?? 1, 1, MaxTaskCount);
                await s.Companions.CraftAsync(id, item, count, ct).ConfigureAwait(false);
                return string.Create(CultureInfo.InvariantCulture, $"ok: fabricando {count} de {item}; o fim chega como evento");
            });
        Define<PlaceArgs>(
            "colocar",
            CapabilityNames.CompanionCraft,
            "PASSO: coloca um bloco que você carrega. bloco: mesa de trabalho, tocha, fornalha, baú, pedregulho, terra, "
            + "tábuas ou um id (ex.: \"minecraft:torch\"). x, y, z: onde (opcional; sem = no chão à sua frente). face: em "
            + "que lado do bloco vizinho apoiar (opcional: up = em cima do bloco de baixo, down, north, south, east, west).",
            async (a, ct) =>
            {
                var wanted = Blank(a.Block);
                if (wanted is null)
                {
                    return "erro: informe bloco (ex.: \"mesa de trabalho\", \"tocha\")";
                }

                var block = NormalizeCraftItem(wanted)!;
                if (await ReadCompanionInventoryAsync(s, id, ct).ConfigureAwait(false) is { } inventory)
                {
                    var carried = inventory.FindItem(block)
                                  ?? (IsPlanksAlias(wanted) ? AllCarried(inventory).FirstOrDefault(IsPlanks) : null)
                                  ?? FindCarried(inventory, wanted);
                    if (carried is null)
                    {
                        return $"erro: você não carrega \"{wanted}\" ({CarriedSummary(inventory)})";
                    }

                    block = carried.Id;
                }

                var face = Blank(a.Face)?.ToLowerInvariant();
                if (face is not null && !PlaceFaces.All.Contains(face))
                {
                    return "erro: face deve ser up, down, north, south, east ou west";
                }

                if (a.X is { } x && a.Y is { } y && a.Z is { } z)
                {
                    await s.Companions.PlaceAsync(id, block, new Vec3(x, y, z), false, ct, face).ConfigureAwait(false);
                    return string.Create(CultureInfo.InvariantCulture, $"ok: colocando {block} em ({x}, {y}, {z})");
                }

                await s.Companions.PlaceAsync(id, block, null, false, ct).ConfigureAwait(false);
                return $"ok: colocando {block} à sua frente";
            });
        Define<ExpressionArgs>(
            "expressao",
            CapabilityNames.CompanionControl,
            "Muda a expressão da sua viseira por alguns segundos (para mostrar o que sente). face: feliz, bravo, pensando, "
            + "focado, surpreso, triste, amor, descansando, machucado, falando, neutro ou auto (volta ao automático).",
            async (a, ct) =>
            {
                var face = NormalizeFace(a.Face);
                if (face is null)
                {
                    return Blank(a.Face) is null
                        ? "erro: informe face (ex.: \"feliz\")"
                        : $"erro: a face \"{a.Face!.Trim()}\" não existe; use feliz, bravo, pensando, focado, surpreso, triste, amor, descansando, machucado, falando, neutro ou auto";
                }

                if (face == CompanionFaces.Auto)
                {
                    await s.Companions.ExpressAsync(id, face, ct: ct).ConfigureAwait(false);
                    return "ok: expressão automática";
                }

                await s.Companions.ExpressAsync(id, face, ExpressionToolDuration, ct: ct).ConfigureAwait(false);
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"ok: expressão {face} por {ExpressionToolDuration.TotalSeconds:0} s");
            });
        Define<SkinArgs>(
            "mudar_cor",
            CapabilityNames.CompanionControl,
            "Muda a cor do seu corpo (a viseira e a antena não mudam; a cor fica salva). Use quando o dono pedir outra cor. "
            + "cor: azul, vermelho, verde, amarelo, roxo, laranja, rosa, grafite (preto/cinza) ou padrão (volta ao azul).",
            async (a, ct) =>
            {
                var skin = CompanionSkins.FromText(a.Color);
                if (skin is null)
                {
                    return Blank(a.Color) is null
                        ? "erro: informe cor (ex.: \"vermelho\")"
                        : $"erro: a cor \"{a.Color!.Trim()}\" não existe; use {SkinChoices}";
                }

                await s.Companions.SetSkinAsync(id, skin, ct).ConfigureAwait(false);
                return skin == CompanionSkins.Default ? "ok: voltei à cor padrão" : $"ok: agora estou {skin}";
            });
    }

    /// <summary>
    /// O item de <c>fabricar</c> (e o bloco de <c>colocar</c>) como id do Minecraft: apelidos em português
    /// (<c>"mesa de trabalho"</c>, <c>"gravetos"</c>, <c>"tocha"</c>...), ferramentas "X de Y" (<c>"picareta de
    /// pedra"</c> → <c>minecraft:stone_pickaxe</c>), tábuas (<c>minecraft:oak_planks</c>; a ferramenta troca pela
    /// madeira do tronco que ele carrega), nome em inglês com espaços (<c>"Stone Pickaxe"</c> →
    /// <c>stone_pickaxe</c>); id e tag vão como vieram. Nulo = vazio.
    /// </summary>
    internal static string? NormalizeCraftItem(string? item)
    {
        var text = Blank(item);
        if (text is null)
        {
            return null;
        }

        if (text.Contains(':', StringComparison.Ordinal) || text.StartsWith('#'))
        {
            return text;
        }

        var key = AliasKey(text);
        if (CraftItemAliases.TryGetValue(key, out var alias))
        {
            return alias;
        }

        if (PlanksAliases.Contains(key))
        {
            return DefaultPlanks;
        }

        // "tábuas de bétula" → minecraft:birch_planks.
        foreach (var prefix in PlanksOfPrefixes)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal) && WoodTypes.TryGetValue(key[prefix.Length..], out var wood))
            {
                return $"minecraft:{wood}_planks";
            }
        }

        if (ToolId(key) is { } tool)
        {
            return tool;
        }

        // Nome em inglês ("Stone Pickaxe") ou id sem o prefixo do jogo: o formato de id.
        return key.Length > 0 && key.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or ' ')
            ? key.Replace(' ', '_')
            : text;
    }

    /// <summary>A face de <c>expressao</c> no nome do protocolo (<see cref="CompanionFaces"/>); nulo = vazia ou desconhecida.</summary>
    internal static string? NormalizeFace(string? face)
    {
        var text = Blank(face);
        return text is not null && FaceAliases.TryGetValue(AliasKey(text), out var normalized) ? normalized : null;
    }

    /// <summary>
    /// As tábuas da madeira do primeiro tronco que ele carrega (<c>minecraft:birch_log</c> →
    /// <c>minecraft:birch_planks</c>; também <c>_wood</c>, <c>_stem</c>, <c>_hyphae</c>, os descascados e o bloco de
    /// bambu); nulo = não carrega tronco.
    /// </summary>
    internal static string? PlanksFor(InventoryState inventory)
    {
        foreach (var item in AllCarried(inventory))
        {
            var colon = item.Id.IndexOf(':', StringComparison.Ordinal);
            var ns = colon >= 0 ? item.Id[..(colon + 1)] : string.Empty;
            var name = colon >= 0 ? item.Id[(colon + 1)..] : item.Id;
            if (name.StartsWith("stripped_", StringComparison.Ordinal))
            {
                name = name["stripped_".Length..];
            }

            if (name == "bamboo_block")
            {
                return ns + "bamboo_planks";
            }

            foreach (var suffix in LogSuffixes)
            {
                if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal))
                {
                    return ns + name[..^suffix.Length] + "_planks";
                }
            }
        }

        return null;
    }

    /// <summary>O inventário do companheiro, se a sessão sabe ler (<c>companion.inventory</c>); nulo se não der.</summary>
    private static async Task<InventoryState?> ReadCompanionInventoryAsync(GameSession s, string id, CancellationToken ct)
    {
        if (!s.Capabilities.Has(CapabilityNames.CompanionInventory))
        {
            return null;
        }

        try
        {
            return await s.Companions.GetInventoryAsync(id, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // sem ler o inventário, o jogo decide pelo texto como veio
            return null;
        }
    }

    private static bool IsPlanks(InventoryItem item) => item.Id.EndsWith("_planks", StringComparison.Ordinal);

    private static bool IsPlanksAlias(string text) => PlanksAliases.Contains(AliasKey(text));

    /// <summary>"picareta" sem material (o jogo não sabe qual): o nome para a mensagem de erro; nulo se não for.</summary>
    internal static string? BareToolName(string text)
    {
        var key = AliasKey(text);
        var singular = key.EndsWith('s') ? key[..^1] : key;
        return ToolKinds.ContainsKey(singular) ? (singular == "pa" ? "pá" : singular) : null;
    }

    /// <summary>"picareta de pedra" / "picaretas de pedra" / "picareta pedra" → <c>minecraft:stone_pickaxe</c>; nulo se não for.</summary>
    private static string? ToolId(string key)
    {
        var parts = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is not (2 or 3) || (parts.Length == 3 && parts[1] is not ("de" or "do" or "da")))
        {
            return null;
        }

        var tool = parts[0].EndsWith('s') ? parts[0][..^1] : parts[0];
        return ToolKinds.TryGetValue(tool, out var kind) && ToolMaterials.TryGetValue(parts[^1], out var material)
            ? $"minecraft:{material}_{kind}"
            : null;
    }

    /// <summary>
    /// A chave dos apelidos: minúscula, sem acento, sem pontuação nas pontas, espaços (e hífens) simples e sem o artigo
    /// da frente (<c>"Uma Picareta-de-Pedra!"</c> → <c>"picareta de pedra"</c>).
    /// </summary>
    internal static string AliasKey(string text)
    {
        var decomposed = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var pendingSpace = false;
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(c) || c == '-')
            {
                pendingSpace = sb.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }

            sb.Append(c);
        }

        var key = sb.ToString().Normalize(NormalizationForm.FormC).Trim('.', '!', '?', ',', ';', '"', '\'', ' ');
        foreach (var article in LeadingArticles)
        {
            if (key.Length > article.Length && key.StartsWith(article, StringComparison.Ordinal))
            {
                return key[article.Length..];
            }
        }

        return key;
    }

    private static Dictionary<string, string> BuildFaceAliases()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string value, params string[] keys)
        {
            map[value] = value;
            foreach (var key in keys)
            {
                map[key] = value;
            }
        }

        Add(CompanionFaces.Auto, "automatico", "automatica", "padrao");
        Add(CompanionFaces.Neutral, "neutro", "neutra", "normal");
        Add(CompanionFaces.Happy, "feliz", "alegre", "contente", "sorrindo", "sorriso");
        Add(CompanionFaces.Angry, "bravo", "brava", "zangado", "zangada", "raiva", "irritado", "irritada");
        Add(CompanionFaces.Resting, "descansando", "descanso", "dormindo", "sono", "sonolento", "sonolenta");
        Add(CompanionFaces.Thinking, "pensando", "pensativo", "pensativa");
        Add(CompanionFaces.Focused, "focado", "focada", "concentrado", "concentrada");
        Add(CompanionFaces.Surprised, "surpreso", "surpresa", "espantado", "espantada");
        Add(CompanionFaces.Hurt, "machucado", "machucada", "ferido", "ferida", "dor");
        Add(CompanionFaces.Sad, "triste", "chateado", "chateada");
        Add(CompanionFaces.Love, "amor", "apaixonado", "apaixonada", "coracao", "carinho");
        Add(CompanionFaces.Talking, "falando");
        return map;
    }

    /// <summary>Argumentos de <c>fabricar</c>.</summary>
    /// <param name="Item">O item (JSON <c>item</c>): id ou nome em português (mesa de trabalho, picareta de pedra...).</param>
    /// <param name="Count">Quantos (JSON <c>quantidade</c>; nulo = 1; limitado a 1..64).</param>
    public sealed record CraftArgs(
        [property: JsonPropertyName("item")] string Item,
        [property: JsonPropertyName("quantidade")] int? Count);

    /// <summary>Argumentos de <c>colocar</c>.</summary>
    /// <param name="Block">O bloco que ele carrega (JSON <c>bloco</c>): id ou nome em português.</param>
    /// <param name="X">Onde (opcional, com y e z).</param>
    /// <param name="Y">Onde.</param>
    /// <param name="Z">Onde.</param>
    /// <param name="Face">O lado do vizinho em que apoia (<c>up</c>, <c>down</c>, <c>north</c>...).</param>
    public sealed record PlaceArgs(
        [property: JsonPropertyName("bloco")] string Block,
        double? X = null,
        double? Y = null,
        double? Z = null,
        string? Face = null);

    /// <summary>Argumentos de <c>expressao</c>.</summary>
    /// <param name="Face">A expressão (JSON <c>face</c>): em português ou o nome do protocolo; <c>auto</c> = automático.</param>
    public sealed record ExpressionArgs([property: JsonPropertyName("face")] string Face);

    /// <summary>Argumentos de <c>mudar_cor</c>.</summary>
    /// <param name="Color">
    /// A cor do corpo (JSON <c>cor</c>): nome da paleta (<see cref="CompanionSkins"/>), apelido em português/inglês
    /// (<c>preto</c>, <c>lilás</c>, <c>red</c>...) ou <c>padrão</c>.
    /// </param>
    public sealed record SkinArgs([property: JsonPropertyName("cor")] string Color);
}
