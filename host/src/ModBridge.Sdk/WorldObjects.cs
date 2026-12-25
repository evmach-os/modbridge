using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Protocolo 1.9 (complemento): os <c>kind</c> neutros do <see cref="WorldObject"/> (<c>World.GetObjectsAsync</c>,
/// capacidade <see cref="CapabilityNames.WorldObjects"/>). Os mesmos nomes valem em qualquer jogo; o que cada jogo
/// informa vem em <c>params["kinds"]</c> da capacidade (o Minecraft não tem <see cref="Corpse"/> nem
/// <see cref="OreVein"/>: minério lá é bloco, lido com <c>World.GetBlocksAsync</c>).
/// </summary>
public static class ObjectKinds
{
    /// <summary>Porta, alçapão, portão (Minecraft: <c>extra["door_type"]</c>).</summary>
    public const string Door = "door";

    /// <summary>Baú, barril, caixa, saco — algo com conteúdo.</summary>
    public const string Container = "container";

    /// <summary>Corpo (Skyrim): saqueia com <c>InteractAsync</c>; <c>items</c> no fim diz o que foi pego.</summary>
    public const string Corpse = "corpse";

    /// <summary>Veio de minério (Skyrim): minerar = interagir; precisa de picareta (<c>missing_tool</c>).</summary>
    public const string OreVein = "ore_vein";

    /// <summary>Estação de fabricação; o tipo em <c>extra["station"]</c> (<see cref="CraftStations"/>).</summary>
    public const string Station = "station";

    /// <summary>Luz: tocha na parede, lanterna, braseiro, vela (<c>state</c> = <c>lit</c>/<c>unlit</c>).</summary>
    public const string Light = "light";

    /// <summary>Alavanca (<c>state</c> = <c>on</c>/<c>off</c>).</summary>
    public const string Lever = "lever";

    /// <summary>Botão.</summary>
    public const string Button = "button";

    /// <summary>Cama.</summary>
    public const string Bed = "bed";

    /// <summary>Item solto no chão (<c>extra["item"]</c> = <c>"id xN"</c>).</summary>
    public const string Item = "item";

    /// <summary>Outro objeto que se ativa.</summary>
    public const string Other = "other";

    /// <summary>Todos, na ordem do contrato.</summary>
    public static IReadOnlyList<string> All { get; } =
        [Door, Container, Corpse, OreVein, Station, Light, Lever, Button, Bed, Item, Other];

    /// <summary>Raio máximo do <c>GetObjects</c>, em metros.</summary>
    public const double MaxRadiusM = 64;

    /// <summary>Raio padrão (<c>radius_m = 0</c>), em metros.</summary>
    public const double DefaultRadiusM = 16;

    /// <summary>Máximo de objetos por pedido.</summary>
    public const int MaxLimit = 256;

    /// <summary>Objetos por pedido com <c>limit = 0</c>.</summary>
    public const int DefaultLimit = 64;

    /// <summary>
    /// Os itens que uma ação obteve (<c>data["items"]</c> do <c>companion.action_finished</c>/<c>player.task_finished</c>
    /// do <c>interact</c>/<c>activate</c>, lista <c>"id xN"</c>); vazio se nada.
    /// </summary>
    public static IReadOnlyList<string> ItemsOf(IDictionary<string, Value>? data) =>
        data is not null && data.TryGetValue("items", out var v) && v is not null ? v.AsStringList() : [];
}

/// <summary>
/// Protocolo 1.9 (complemento): os tipos de estação de fabricação (<c>WorldObject.extra["station"]</c> e o
/// <c>station</c> do <c>CraftAsync</c>). Skyrim: <see cref="Forge"/>, <see cref="Smelter"/>, <see cref="Workbench"/>,
/// <see cref="Grindstone"/>, <see cref="Alchemy"/>, <see cref="Enchanting"/>, <see cref="Cooking"/>,
/// <see cref="Tanning"/>. Minecraft: <see cref="CraftingTable"/>, <see cref="Furnace"/>, <see cref="Smelter"/>
/// (alto-forno), <see cref="Cooking"/> (defumador, fogueira), <see cref="Anvil"/>, <see cref="SmithingTable"/>,
/// <see cref="Grindstone"/>, <see cref="Stonecutter"/>, <see cref="Loom"/>, <see cref="CartographyTable"/>,
/// <see cref="Alchemy"/> (suporte de poções), <see cref="Enchanting"/>.
/// </summary>
public static class CraftStations
{
    /// <summary>Forja (armas e armaduras).</summary>
    public const string Forge = "forge";

    /// <summary>Fundição (minério → lingote); no Minecraft, o alto-forno.</summary>
    public const string Smelter = "smelter";

    /// <summary>Bancada de melhorar armadura (Skyrim).</summary>
    public const string Workbench = "workbench";

    /// <summary>Mó/afiador.</summary>
    public const string Grindstone = "grindstone";

    /// <summary>Laboratório de alquimia / suporte de poções.</summary>
    public const string Alchemy = "alchemy";

    /// <summary>Mesa de encantamento.</summary>
    public const string Enchanting = "enchanting";

    /// <summary>Panela/espeto; no Minecraft, defumador e fogueira.</summary>
    public const string Cooking = "cooking";

    /// <summary>Curtume (Skyrim).</summary>
    public const string Tanning = "tanning";

    /// <summary>Mesa de trabalho (Minecraft).</summary>
    public const string CraftingTable = "crafting_table";

    /// <summary>Fornalha (Minecraft).</summary>
    public const string Furnace = "furnace";

    /// <summary>Bigorna (Minecraft).</summary>
    public const string Anvil = "anvil";

    /// <summary>Mesa de ferraria (Minecraft).</summary>
    public const string SmithingTable = "smithing_table";

    /// <summary>Cortador de pedras (Minecraft).</summary>
    public const string Stonecutter = "stonecutter";

    /// <summary>Tear (Minecraft).</summary>
    public const string Loom = "loom";

    /// <summary>Mesa de cartografia (Minecraft).</summary>
    public const string CartographyTable = "cartography_table";
}

/// <summary>
/// Protocolo 1.9 (complemento): habilidades comuns do <c>use_ability</c> (<c>Companions.UseAbilityAsync</c>), quando o
/// jogo as declara em <c>params["list"]</c> de <see cref="CapabilityNames.CompanionAbilities"/>. O Minecraft não declara.
/// </summary>
public static class CommonAbilities
{
    /// <summary>
    /// Destrancar: alvo = o objeto trancado (<c>WorldObject.Locked</c>). Skyrim: gazua ou feitiço. Falhas:
    /// <c>no_lockpick</c>, <c>too_hard</c> (nível da fechadura ou precisa de chave), <c>not_locked</c>, <c>no_target</c>.
    /// </summary>
    public const string Unlock = "unlock";

    /// <summary>
    /// Acender a tocha: sem alvo = a tocha na mão; alvo = uma luz do mundo (<see cref="ObjectKinds.Light"/>). Falhas:
    /// <c>no_torch</c> (Skyrim, sem tocha na mochila), <c>no_target</c>. Fim com <c>state = "lit"</c>.
    /// </summary>
    public const string LightTorch = "light_torch";
}
