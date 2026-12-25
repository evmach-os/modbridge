using System.Text.Json.Serialization;
using ModBridge.Sdk;

// Protocolo 1.3: ajudantes do inventário do protagonista (Player.GetInventory); 1.4: o mesmo formato serve ao
// inventário do companheiro (Companion.GetCompanionInventory). Extensões parciais das mensagens geradas, como em
// ProtocolExtensions.cs: só ergonomia, nada aqui muda o formato no fio.
namespace ModBridge.Protocol.V1;

/// <summary>Um item do inventário (ou um slot vazio). Ajudantes do SDK.</summary>
public sealed partial class InventoryItem
{
    /// <summary>Slot vazio: sem <c>id</c> ou com quantidade ≤ 0.</summary>
    [JsonIgnore]
    public bool IsEmpty => string.IsNullOrEmpty(Id) || Count <= 0;

    /// <summary>
    /// O item tem a categoria <paramref name="kind"/> (<see cref="ItemKinds"/>, ex.: <c>ItemKinds.Bow</c>)? Slot vazio
    /// nunca tem.
    /// </summary>
    public bool Is(string kind) => !string.IsNullOrEmpty(kind) && !IsEmpty && Kinds.Contains(kind);
}

/// <summary>
/// Inventário do protagonista (<c>player.inventory</c>) ou do companheiro (<c>companion.inventory</c>, protocolo 1.4:
/// barra vazia e sem fome). Ajudantes do SDK: procurar por categoria (<see cref="ItemKinds"/>) ou por id na barra, nas
/// mãos e na mochila, e ler a fome.
/// </summary>
public sealed partial class InventoryState
{
    /// <summary>
    /// Fome de 0 a 1 (<c>food / max_food</c>); 1 quando o jogo não tem fome (<c>max_food</c> 0).
    /// </summary>
    [JsonIgnore]
    public double FoodFraction => MaxFood > 0 ? Math.Clamp(Food / MaxFood, 0, 1) : 1;

    /// <summary>O jogo tem fome (<c>max_food</c> &gt; 0)?</summary>
    [JsonIgnore]
    public bool HasHunger => MaxFood > 0;

    /// <summary>
    /// Primeiro item da barra de atalhos com a categoria <paramref name="kind"/>, preferindo o do slot selecionado se
    /// ele tiver; nulo se nenhum tiver. Para pôr o item na mão: <c>Player.SelectSlotAsync(item.Slot)</c> (no
    /// Minecraft o <c>Slot</c> de um item da barra é o próprio índice da barra, 0 a 8).
    /// </summary>
    public InventoryItem? FindInHotbar(string kind)
    {
        if (string.IsNullOrEmpty(kind))
        {
            return null;
        }

        if (SelectedSlot >= 0 && SelectedSlot < Hotbar.Count && Hotbar[SelectedSlot].Is(kind))
        {
            return Hotbar[SelectedSlot];
        }

        return Hotbar.FirstOrDefault(item => item.Is(kind));
    }

    /// <summary>Há algum item com a categoria <paramref name="kind"/> na barra, nas mãos ou na mochila?</summary>
    public bool Has(string kind) => !string.IsNullOrEmpty(kind) && CarriedItems().Any(item => item.Is(kind));

    /// <summary>
    /// Soma das quantidades dos itens com a categoria <paramref name="kind"/> na barra, nas mãos e na mochila (ex.:
    /// flechas). A mão principal só conta à parte quando não é um slot da barra (no Minecraft ela é o slot selecionado
    /// e já entra pela barra).
    /// </summary>
    public int CountOf(string kind) =>
        string.IsNullOrEmpty(kind) ? 0 : CarriedItems().Where(item => item.Is(kind)).Sum(item => item.Count);

    /// <summary>
    /// Protocolo 1.4: primeiro item carregado (barra, mãos, armadura e mochila) que é <paramref name="item"/>: o mesmo id
    /// (<c>"minecraft:iron_sword"</c>), o mesmo id sem o prefixo do jogo nem caminho (<c>"iron_sword"</c>) ou o nome
    /// exibido (<c>"Iron Sword"</c>), sem diferenciar maiúsculas; nulo se não carrega. Útil com o inventário do companheiro
    /// (<c>CompanionApi.GetInventoryAsync</c>) antes de <c>EquipAsync</c> ou <c>GiveAsync</c>.
    /// </summary>
    public InventoryItem? FindItem(string item)
    {
        if (string.IsNullOrWhiteSpace(item))
        {
            return null;
        }

        var wanted = item.Trim();
        var wantedShort = ShortId(wanted);
        var all = CarriedItems().Concat(Armor).Where(i => !i.IsEmpty).ToList();
        return all.FirstOrDefault(i => string.Equals(i.Id, wanted, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(i => string.Equals(ShortId(i.Id), wantedShort, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(i => string.Equals(i.Name?.Trim(), wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// O id sem o prefixo do jogo nem o caminho (<c>"minecraft:iron_sword"</c> → <c>"iron_sword"</c>;
    /// <c>"mock:item/apple"</c> → <c>"apple"</c>).
    /// </summary>
    private static string ShortId(string id)
    {
        var cut = id.LastIndexOfAny([':', '/']);
        return cut >= 0 ? id[(cut + 1)..] : id;
    }

    /// <summary>Barra, mãos e mochila, sem contar duas vezes a mão principal que já é um slot da barra.</summary>
    private IEnumerable<InventoryItem> CarriedItems()
    {
        foreach (var item in Hotbar)
        {
            yield return item;
        }

        if (MainHand is { } main && !(main.Slot >= 0 && Hotbar.Any(item => item.Slot == main.Slot)))
        {
            yield return main;
        }

        if (OffHand is { } off)
        {
            yield return off;
        }

        foreach (var item in Backpack)
        {
            yield return item;
        }
    }
}
