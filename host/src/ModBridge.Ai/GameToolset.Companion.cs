using System.Globalization;
using System.Text.Json.Serialization;
using ModBridge.Sdk;
using InventoryItem = ModBridge.Protocol.V1.InventoryItem;
using InventoryState = ModBridge.Protocol.V1.InventoryState;

namespace ModBridge.Ai;

/// <summary>
/// Protocolo 1.4: as ferramentas de equipamento e mineração do companheiro (<see cref="ForCompanion"/>):
/// <c>inventario_parceiro</c> (<c>companion.inventory</c>, só leitura: vale em <see cref="DryRun"/>),
/// <c>equipar</c> (<c>companion.inventory</c>). Protocolo 1.5:
/// <c>mudar_nome</c> (<c>companion.control</c>). As do protocolo 1.6 (parceiro autônomo) ficam em
/// <c>GameToolset.CompanionTasks.cs</c>.
/// </summary>
public sealed partial class GameToolset
{
    /// <summary>Nome mais comprido que <c>mudar_nome</c> aceita, em caracteres (o limite do <c>rename</c> no Minecraft).</summary>
    internal const int MaxCompanionNameLength = 32;

    /// <summary>Palavras que o modelo usa para "escolha sozinho" em <c>equipar</c> (vão como item vazio).</summary>
    private static readonly HashSet<string> AutoEquipWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "auto", "automático", "automatico", "melhor", "o melhor", "arma", "armas", "a melhor arma", "armadura",
        "qualquer", "any", "best", "weapon", "armor",
    };

    /// <summary>
    /// Nomes em português que o modelo usa no item de <c>equipar</c> → termo procurado nas categorias
    /// (<see cref="ItemKinds"/>) e no id do item.
    /// </summary>
    private static readonly Dictionary<string, string> ItemAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["espada"] = "sword",
        ["machado"] = "axe",
        ["arco"] = "bow",
        ["besta"] = "crossbow",
        ["escudo"] = "shield",
        ["tridente"] = "trident",
        ["maça"] = "mace",
        ["picareta"] = "pickaxe",
        ["pá"] = "shovel",
        ["enxada"] = "hoe",
        ["capacete"] = "helmet",
        ["peitoral"] = "chestplate",
        ["calça"] = "leggings",
        ["calças"] = "leggings",
        ["bota"] = "boots",
        ["botas"] = "boots",
        ["flecha"] = "arrow",
        ["flechas"] = "arrow",
        ["comida"] = "food",
    };

    /// <summary>Slots de <c>equipar</c> (como o modelo escreve → o nome do protocolo).</summary>
    private static readonly Dictionary<string, string> SlotAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["auto"] = EquipSlots.Auto,
        ["automático"] = EquipSlots.Auto,
        ["automatico"] = EquipSlots.Auto,
        ["main"] = EquipSlots.Main,
        ["main_hand"] = EquipSlots.Main,
        ["mainhand"] = EquipSlots.Main,
        ["hand"] = EquipSlots.Main,
        ["mão"] = EquipSlots.Main,
        ["mao"] = EquipSlots.Main,
        ["mão principal"] = EquipSlots.Main,
        ["mao principal"] = EquipSlots.Main,
        ["principal"] = EquipSlots.Main,
        ["off"] = EquipSlots.Off,
        ["off_hand"] = EquipSlots.Off,
        ["offhand"] = EquipSlots.Off,
        ["mão secundária"] = EquipSlots.Off,
        ["mao secundaria"] = EquipSlots.Off,
        ["secundária"] = EquipSlots.Off,
        ["secundaria"] = EquipSlots.Off,
        ["head"] = EquipSlots.Head,
        ["cabeça"] = EquipSlots.Head,
        ["cabeca"] = EquipSlots.Head,
        ["chest"] = EquipSlots.Chest,
        ["peito"] = EquipSlots.Chest,
        ["corpo"] = EquipSlots.Chest,
        ["legs"] = EquipSlots.Legs,
        ["pernas"] = EquipSlots.Legs,
        ["feet"] = EquipSlots.Feet,
        ["pés"] = EquipSlots.Feet,
        ["pes"] = EquipSlots.Feet,
    };

    private void AddCompanionItemTools(string id)
    {
        var s = _session;
        Define<NoArgs>(
            "inventario_parceiro",
            CapabilityNames.CompanionInventory,
            "Mostra o que você carrega: mão principal, mão secundária, armadura e mochila, com o id de cada item (use o id em equipar e entregar_item).",
            async (_, ct) =>
            {
                var inventory = await s.Companions.GetInventoryAsync(id, ct).ConfigureAwait(false);
                return DescribeCompanionInventory(inventory);
            },
            readOnly: true);
        Define<EquipArgs>(
            "equipar",
            CapabilityNames.CompanionInventory,
            "Equipa um item que você carrega (veja em inventario_parceiro). item: o id (ex.: \"" + Example(s, "iron_sword") + "\") ou o nome; "
            + "vazio = escolhe sozinho a melhor arma, a melhor armadura e o escudo. slot (opcional): \"main\" (mão principal), "
            + "\"off\" (mão secundária), \"head\", \"chest\", \"legs\" ou \"feet\"; vazio = o lugar certo para o item.",
            async (a, ct) =>
            {
                var slot = NormalizeEquipSlot(a.Slot);
                if (slot is null)
                {
                    return $"erro: slot \"{a.Slot?.Trim()}\" não existe; use main, off, head, chest, legs, feet ou deixe vazio";
                }

                var wanted = Blank(a.Item);
                string? item = null;
                if (wanted is not null && !AutoEquipWords.Contains(wanted))
                {
                    InventoryState? inventory = null;
                    try
                    {
                        inventory = await s.Companions.GetInventoryAsync(id, ct).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        // sem ler o inventário, o jogo decide pelo texto como veio
                    }

                    if (inventory is null)
                    {
                        item = wanted;
                    }
                    else if (FindCarried(inventory, wanted) is { } found)
                    {
                        item = found.Id;
                    }
                    else
                    {
                        return $"erro: você não carrega \"{wanted}\" ({CarriedSummary(inventory)})";
                    }
                }

                var reply = await s.Companions.EquipAsync(id, item, slot, ct).ConfigureAwait(false);
                var equipped = (reply.Data.TryGetValue("item", out var itemValue) ? Blank(itemValue.AsString()) : null) ?? item;
                var where = reply.Data.TryGetValue("slot", out var slotValue) ? Blank(slotValue.AsString()) : null;
                if (equipped is null)
                {
                    return "ok: equipou o melhor que tinha";
                }

                return where is null || where == EquipSlots.Auto
                    ? $"ok: {equipped} equipado"
                    : $"ok: {equipped} equipado ({SlotName(where)})";
            });
    }

    /// <summary>Protocolo 1.5: <c>mudar_nome</c> — o dono pediu para chamar o parceiro de outro jeito.</summary>
    private void AddCompanionNameTool(string id)
    {
        var s = _session;
        Define<RenameArgs>(
            "mudar_nome",
            CapabilityNames.CompanionControl,
            "Troca o nome do parceiro (o dono pediu para chamá-lo de outro jeito). nome: o nome novo, curto "
            + "(até 32 caracteres), sem o nome do dono.",
            async (a, ct) =>
            {
                var name = Blank(a.Name);
                if (name is null)
                {
                    return "erro: informe nome";
                }

                if (name.EnumerateRunes().Count() > MaxCompanionNameLength)
                {
                    return $"erro: o nome passa de {MaxCompanionNameLength} caracteres; escolha um mais curto";
                }

                var reply = await s.Companions.RenameAsync(id, name, ct).ConfigureAwait(false);
                var applied = (reply.Data.TryGetValue("name", out var value) ? Blank(value.AsString()) : null) ?? name;
                return $"ok: agora o nome é {applied}";
            });
    }

    /// <summary>O slot de <c>equipar</c> no nome do protocolo (vazio = <c>auto</c>); nulo = desconhecido.</summary>
    internal static string? NormalizeEquipSlot(string? slot)
    {
        var text = Blank(slot);
        if (text is null)
        {
            return EquipSlots.Auto;
        }

        return SlotAliases.TryGetValue(text, out var normalized) ? normalized : null;
    }

    /// <summary>
    /// O item carregado que o modelo quis dizer: o id, o id sem prefixo ou o nome
    /// (<c>InventoryState.FindItem</c>); senão uma categoria (<c>sword</c>, ou <c>espada</c> pelo apelido);
    /// senão o primeiro cujo id contém o termo (<c>pickaxe</c>, <c>iron</c>).
    /// </summary>
    internal static InventoryItem? FindCarried(InventoryState inventory, string wanted)
    {
        if (inventory.FindItem(wanted) is { } exact)
        {
            return exact;
        }

        var term = ItemAliases.TryGetValue(wanted, out var alias)
            ? alias
            : ItemAliases.TryGetValue(wanted.Split(' ', 2)[0], out var firstWordAlias) ? firstWordAlias : wanted;
        var all = AllCarried(inventory).ToList();
        return all.FirstOrDefault(i => i.Is(term.ToLowerInvariant()))
               ?? all.FirstOrDefault(i => i.Id.Contains(term, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(i => !string.IsNullOrEmpty(i.Name) && i.Name.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Texto do inventário do companheiro para a IA (<c>inventario_parceiro</c>).</summary>
    internal static string DescribeCompanionInventory(InventoryState inventory)
    {
        var lines = new List<string>
        {
            $"mão principal: {DescribeCarriedHand(inventory.MainHand)}; mão secundária: {DescribeCarriedHand(inventory.OffHand)}",
        };
        var hotbar = inventory.Hotbar.Where(i => !i.IsEmpty).ToList();
        if (hotbar.Count > 0)
        {
            lines.Add("barra: " + string.Join("; ", hotbar.Select(DescribeCarried)));
        }

        var armor = inventory.Armor.Where(i => !i.IsEmpty).ToList();
        lines.Add("armadura: " + (armor.Count == 0 ? "nenhuma" : string.Join("; ", armor.Select(DescribeCarried))));
        var backpack = inventory.Backpack.Where(i => !i.IsEmpty).ToList();
        lines.Add("mochila: " + (backpack.Count == 0 ? "vazia" : string.Join("; ", backpack.Select(DescribeCarried))));
        return string.Join(Environment.NewLine, lines);
    }

    private static string DescribeCarriedHand(InventoryItem? item) => item is null || item.IsEmpty ? "vazia" : DescribeCarried(item);

    /// <summary>Como <see cref="DescribeItem"/>, com a durabilidade das ferramentas, armas e armaduras.</summary>
    private static string DescribeCarried(InventoryItem item) =>
        item.MaxDurability > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{DescribeItem(item)} (durabilidade {item.Durability}/{item.MaxDurability})")
            : DescribeItem(item);

    /// <summary>Resumo curto do que carrega (para o erro de <c>equipar</c>).</summary>
    private static string CarriedSummary(InventoryState inventory)
    {
        var ids = AllCarried(inventory).Select(i => i.Id).Distinct(StringComparer.Ordinal).ToList();
        return ids.Count == 0 ? "não carrega nada" : "carrega: " + string.Join(", ", ids);
    }

    /// <summary>Mãos, barra, armadura e mochila (só os ocupados).</summary>
    private static IEnumerable<InventoryItem> AllCarried(InventoryState inventory)
    {
        var hands = new[] { inventory.MainHand, inventory.OffHand }.Where(i => i is not null).Select(i => i!);
        return hands.Concat(inventory.Hotbar).Concat(inventory.Armor).Concat(inventory.Backpack).Where(i => !i.IsEmpty);
    }

    private static string SlotName(string slot) => slot switch
    {
        EquipSlots.Main => "mão principal",
        EquipSlots.Off => "mão secundária",
        EquipSlots.Head => "cabeça",
        EquipSlots.Chest => "peito",
        EquipSlots.Legs => "pernas",
        EquipSlots.Feet => "pés",
        EquipSlots.Backpack => "mochila",
        _ => slot,
    };

    /// <summary>Argumentos de <c>mudar_nome</c>.</summary>
    /// <param name="Name">O nome novo (JSON <c>nome</c>).</param>
    public sealed record RenameArgs([property: JsonPropertyName("nome")] string Name);

    /// <summary>Argumentos de <c>equipar</c>.</summary>
    /// <param name="Item">Id ou nome do item (nulo = escolhe sozinho).</param>
    /// <param name="Slot"><c>main</c>, <c>off</c>, <c>head</c>, <c>chest</c>, <c>legs</c> ou <c>feet</c> (nulo = o certo para o item).</param>
    public sealed record EquipArgs(string? Item, string? Slot);
}
