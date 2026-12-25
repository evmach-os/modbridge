//! Protocolo 1.4: equipamento e mochila do companheiro simulado (e a tabela de itens e blocos).
//!
//! O companheiro do mock carrega itens como no Minecraft: mão principal, mão secundária, armadura
//! (cabeça, peito, pernas, pés) e mochila ([`BACKPACK_SLOTS`] pilhas). Categorias (`kinds`), dano
//! de ataque, defesa e durabilidade vêm do ID numa tabela simplificada, pelo nome curto (o último
//! trecho depois de `:` e `/`: `"mock:item/iron_sword"` → `iron_sword`).
//!
//! Regras de guarda (contrato 1.4): arma (espada, machado, maça, tridente) melhor que a da mão →
//! mão principal (a anterior vai para a mochila); armadura melhor que a vestida → o slot dela;
//! escudo → mão secundária, se vazia; o resto → mochila. Coletar uma maçã não tira a espada da
//! mão. O `give` sem item entrega o último item coletado que ele ainda carrega (senão o da mão).
//!
//! Protocolo 1.8: a ação `mine` (minerar no raio) foi aposentada; a quebra de UM bloco é a
//! `break_block` (módulo `blocks`), que usa [`MINE_REACH_M`], [`MINE_BREAK_MS`] e [`block_drop`].
//!
//! Item recebido (`companion.item_received`, source = quem deu, target = o companheiro, data
//! `item`, `count`, `from`, `source`, `slot`, `equipped`): `source = "click"` quando o jogador,
//! agachado e com um item na mão, usa `UseItem` mirando o companheiro (a pilha inteira da mão
//! passa para ele); `source = "thrown"` quando o companheiro pega (`pick_up`) um item do chão
//! criado com `extra["thrown_by"]` = ID de quem jogou (o mock não tem a tecla Q; `extra["count"]`
//! opcional dá o tamanho da pilha).

use mb_proto::data;
use mb_proto::v1::{EntityRef, InventoryState, Value, Vec3};

use crate::world::{Entity, InvItem, MockWorld, PlayerInventory, slot_proto};

/// Pilhas que cabem na mochila do companheiro simulado.
pub const BACKPACK_SLOTS: usize = 27;
/// Tempo para quebrar um bloco depois de alcançá-lo (`break_block` do companheiro e
/// `mine_block` do jogador).
pub const MINE_BREAK_MS: i64 = 600;
/// Distância horizontal até o centro do bloco a partir da qual o companheiro o alcança (perto do
/// alcance real do Minecraft, ~4,5 m dos olhos: o host planeja com esse alcance).
pub const MINE_REACH_M: f64 = 4.5;
/// Ferramenta que falta para pedra e minério na regra simplificada do mock (`needed`).
pub const NEEDED_PICKAXE: &str = "wooden_pickaxe";
/// Slots de armadura, na ordem do `InventoryState.armor`.
pub const ARMOR_SLOTS: [&str; 4] = ["head", "chest", "legs", "feet"];

// ----------------------------------------------------------------------
// Tabela de itens e blocos (simplificada, com os nomes do Minecraft)
// ----------------------------------------------------------------------

/// Nome curto do ID, sem namespace nem caminho: `"mock:item/iron_sword"` → `"iron_sword"`.
pub(crate) fn short_id(id: &str) -> &str {
    id.rsplit([':', '/']).next().unwrap_or(id)
}

/// Material (primeiro trecho do nome curto): `"iron_sword"` → `"iron"`.
fn material(short: &str) -> &str {
    short.split('_').next().unwrap_or(short)
}

/// Nível do material: madeira e ouro 0, pedra 1, ferro e cota de malha 2, diamante 3,
/// netherite 4.
fn tier(short: &str) -> i32 {
    match material(short) {
        "stone" => 1,
        "iron" | "chainmail" => 2,
        "diamond" => 3,
        "netherite" => 4,
        _ => 0,
    }
}

/// Arma corpo a corpo do contrato 1.4: espada, machado, maça ou tridente.
pub(crate) fn is_weapon(id: &str) -> bool {
    let s = short_id(id);
    s.ends_with("sword") || s.ends_with("_axe") || s == "axe" || s == "mace" || s == "trident"
}

/// Picareta (regra simplificada do mock: `pickaxe` no ID).
pub(crate) fn is_pickaxe(id: &str) -> bool {
    id.contains("pickaxe")
}

/// Escudo.
pub(crate) fn is_shield(id: &str) -> bool {
    short_id(id) == "shield"
}

/// Slot de armadura do item (`head`, `chest`, `legs`, `feet`), se for armadura.
pub(crate) fn armor_slot_of(id: &str) -> Option<&'static str> {
    let s = short_id(id);
    if s.ends_with("_helmet") {
        Some("head")
    } else if s.ends_with("_chestplate") {
        Some("chest")
    } else if s.ends_with("_leggings") {
        Some("legs")
    } else if s.ends_with("_boots") {
        Some("feet")
    } else {
        None
    }
}

/// Índice do slot de armadura em [`ARMOR_SLOTS`].
fn armor_index(slot: &str) -> usize {
    ARMOR_SLOTS.iter().position(|s| *s == slot).unwrap_or(0)
}

/// Dano de ataque do item na mão principal (como no Minecraft; o que não é arma dá 1, o soco).
pub(crate) fn attack_damage(id: &str) -> f64 {
    let s = short_id(id);
    let t = tier(s);
    if s.ends_with("sword") {
        f64::from(4 + t)
    } else if s.ends_with("_axe") || s == "axe" {
        match t {
            0 => 7.0,
            1..=3 => 9.0,
            _ => 10.0,
        }
    } else if s == "trident" {
        9.0
    } else if s == "mace" {
        6.0
    } else {
        1.0
    }
}

/// Defesa da peça de armadura no slot dela (como no Minecraft; 0 se não for armadura).
pub(crate) fn armor_defense(id: &str) -> f64 {
    let Some(slot) = armor_slot_of(id) else {
        return 0.0;
    };
    let s = short_id(id);
    let table: [i32; 4] = match material(s) {
        "leather" => [1, 3, 2, 1],
        "golden" => [2, 5, 3, 1],
        "chainmail" => [2, 5, 4, 1],
        "iron" => [2, 6, 5, 2],
        "diamond" | "netherite" => [3, 8, 6, 3],
        "turtle" => [2, 0, 0, 0],
        _ => [1, 1, 1, 1],
    };
    f64::from(table[armor_index(slot)])
}

/// Durabilidade máxima (0 = o item não gasta).
fn max_durability(id: &str) -> i32 {
    let s = short_id(id);
    let tool = s.ends_with("sword")
        || s.ends_with("_axe")
        || s.ends_with("pickaxe")
        || s.ends_with("shovel")
        || s.ends_with("_hoe");
    if tool {
        match material(s) {
            "stone" => 131,
            "iron" => 250,
            "golden" => 32,
            "diamond" => 1561,
            "netherite" => 2031,
            _ => 59,
        }
    } else if armor_slot_of(id).is_some() {
        match material(s) {
            "golden" => 112,
            "chainmail" | "iron" => 240,
            "diamond" => 528,
            "netherite" => 592,
            _ => 80,
        }
    } else {
        match s {
            "shield" => 336,
            "bow" => 384,
            "crossbow" => 465,
            "trident" => 250,
            "mace" => 500,
            _ => 0,
        }
    }
}

/// Comida conhecida pelo mock.
fn is_food(short: &str) -> bool {
    matches!(
        short,
        "apple"
            | "golden_apple"
            | "bread"
            | "carrot"
            | "potato"
            | "baked_potato"
            | "beef"
            | "cooked_beef"
            | "porkchop"
            | "cooked_porkchop"
            | "chicken"
            | "cooked_chicken"
            | "mutton"
            | "cooked_mutton"
            | "cod"
            | "cooked_cod"
            | "salmon"
            | "cooked_salmon"
            | "cookie"
            | "melon_slice"
            | "sweet_berries"
    )
}

/// Categoria genérica do bloco (`ore`, `stone`, `wood`, `dirt`, `sand`, `gravel`) pelo nome curto.
pub(crate) fn block_category(short: &str) -> Option<&'static str> {
    if short.ends_with("_ore") {
        Some("ore")
    } else if matches!(
        short,
        "stone"
            | "cobblestone"
            | "mossy_cobblestone"
            | "smooth_stone"
            | "deepslate"
            | "cobbled_deepslate"
            | "andesite"
            | "diorite"
            | "granite"
            | "tuff"
            | "calcite"
    ) {
        Some("stone")
    } else if short.ends_with("_log")
        || short.ends_with("_wood")
        || short.ends_with("_stem")
        || short.ends_with("_planks")
        || matches!(short, "log" | "wood" | "planks")
    {
        Some("wood")
    } else if matches!(
        short,
        "dirt" | "grass_block" | "coarse_dirt" | "rooted_dirt" | "podzol" | "mud" | "mycelium"
    ) {
        Some("dirt")
    } else if matches!(short, "sand" | "red_sand") {
        Some("sand")
    } else if short == "gravel" {
        Some("gravel")
    } else {
        None
    }
}

/// Categorias do item (os mesmos nomes do `InventoryItem.kinds`).
pub(crate) fn item_kinds(id: &str) -> Vec<String> {
    let s = short_id(id);
    if let Some(slot) = armor_slot_of(id) {
        return vec!["armor".to_string(), slot.to_string()];
    }
    let kinds: &[&str] = if s.ends_with("pickaxe") {
        &["pickaxe", "tool"][..]
    } else if s.ends_with("sword") {
        &["sword", "melee", "weapon"][..]
    } else if s.ends_with("_axe") || s == "axe" {
        &["axe", "tool", "melee", "weapon"][..]
    } else if s.ends_with("shovel") {
        &["shovel", "tool"][..]
    } else if s.ends_with("_hoe") {
        &["hoe", "tool"][..]
    } else if s == "mace" {
        &["mace", "melee", "weapon"][..]
    } else if s == "trident" {
        &["trident", "melee", "ranged", "weapon"][..]
    } else if s == "crossbow" {
        &["crossbow", "ranged", "weapon"][..]
    } else if s == "bow" {
        &["bow", "ranged", "weapon"][..]
    } else if s.ends_with("arrow") {
        &["ammo", "arrow"][..]
    } else if s == "shield" {
        &["shield"][..]
    } else if is_food(s) {
        &["food"][..]
    } else if block_category(s).is_some() {
        &["block"][..]
    } else {
        return Vec::new();
    };
    kinds.iter().map(|k| (*k).to_string()).collect()
}

/// Nome exibido a partir do nome curto: `"raw_iron"` → `"Raw Iron"`.
fn display_name(short: &str) -> String {
    short
        .split('_')
        .filter(|w| !w.is_empty())
        .map(|w| {
            let mut chars = w.chars();
            match chars.next() {
                Some(first) => first.to_uppercase().collect::<String>() + chars.as_str(),
                None => String::new(),
            }
        })
        .collect::<Vec<_>>()
        .join(" ")
}

/// O pedido `wanted` se refere ao item `id`? ID exato, fim do ID (`"apple"` casa com
/// `"mock:item/apple"`) ou mesmo nome curto (`"minecraft:iron_sword"` casa com
/// `"mock:item/iron_sword"`).
pub(crate) fn item_matches(id: &str, wanted: &str) -> bool {
    let wanted = wanted.trim();
    !wanted.is_empty() && (id == wanted || id.ends_with(wanted) || short_id(id) == short_id(wanted))
}

/// O que o bloco deixa cair (mesmo namespace): pedra → pedregulho, minério de ferro → ferro
/// bruto, de carvão → carvão... o resto cai como ele mesmo.
pub(crate) fn block_drop(block: &str) -> String {
    let s = short_id(block);
    let prefix = &block[..block.len() - s.len()];
    let drop = match s {
        "stone" => "cobblestone".to_string(),
        "deepslate" => "cobbled_deepslate".to_string(),
        "grass_block" => "dirt".to_string(),
        _ => match s
            .strip_suffix("_ore")
            .map(|o| o.strip_prefix("deepslate_").unwrap_or(o))
        {
            Some(metal @ ("iron" | "copper" | "gold")) => format!("raw_{metal}"),
            Some("lapis") => "lapis_lazuli".to_string(),
            Some("nether_quartz") => "quartz".to_string(),
            Some(other) => other.to_string(),
            None => s.to_string(),
        },
    };
    format!("{prefix}{drop}")
}

/// Centro de um bloco da grade.
pub(crate) fn block_center((x, y, z): (i64, i64, i64)) -> Vec3 {
    Vec3::new(x as f64 + 0.5, y as f64 + 0.5, z as f64 + 0.5)
}

impl InvItem {
    /// Item a partir do ID (categorias, tamanho da pilha e durabilidade pela tabela do mock).
    /// `name` vazio = nome derivado do ID.
    pub(crate) fn from_id(id: &str, name: &str, count: i32) -> Self {
        let kinds = item_kinds(id);
        let single = kinds
            .iter()
            .any(|k| matches!(k.as_str(), "weapon" | "tool" | "armor" | "shield"));
        let durability = max_durability(id);
        InvItem {
            id: id.to_string(),
            name: if name.trim().is_empty() {
                display_name(short_id(id))
            } else {
                name.to_string()
            },
            count: count.max(1),
            max_count: if single { 1 } else { 64 },
            kinds,
            durability,
            max_durability: durability,
            food: None,
        }
    }
}

impl PlayerInventory {
    /// Tira a pilha inteira da mão (`off` = secundária; senão o slot selecionado).
    pub(crate) fn take_hand(&mut self, off: bool) -> Option<InvItem> {
        if off {
            self.off_hand.take()
        } else {
            let selected = self.selected;
            self.slots.get_mut(selected).and_then(Option::take)
        }
    }
}

/// Item do chão como pilha (`extra["count"]` opcional, padrão 1) e quem o jogou
/// (`extra["thrown_by"]`, se houver).
pub(crate) fn ground_item(e: &Entity) -> (InvItem, Option<String>) {
    let count = e
        .extra
        .get("count")
        .and_then(Value::as_i64)
        .and_then(|n| i32::try_from(n).ok())
        .filter(|n| *n > 0)
        .unwrap_or(1);
    let thrown_by = e
        .extra
        .get("thrown_by")
        .and_then(Value::as_str)
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(str::to_string);
    (InvItem::from_id(&e.type_name, &e.name, count), thrown_by)
}

// ----------------------------------------------------------------------
// Equipamento e mochila
// ----------------------------------------------------------------------

/// Lugar de um item no equipamento do companheiro.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Place {
    Main,
    Off,
    /// Índice em [`ARMOR_SLOTS`].
    Armor(usize),
    /// Índice da pilha na mochila.
    Backpack(usize),
}

impl Place {
    /// Nome do slot no contrato (`main`, `off`, `head`... ou `backpack`).
    pub fn name(self) -> &'static str {
        match self {
            Place::Main => "main",
            Place::Off => "off",
            Place::Armor(i) => ARMOR_SLOTS.get(i).copied().unwrap_or("head"),
            Place::Backpack(_) => "backpack",
        }
    }
}

/// Slot natural do item quando o pedido é `auto`: armadura no slot dela, escudo na mão
/// secundária e o resto na mão principal.
fn natural_place(id: &str) -> Place {
    match armor_slot_of(id) {
        Some(slot) => Place::Armor(armor_index(slot)),
        None if is_shield(id) => Place::Off,
        None => Place::Main,
    }
}

/// Falha do `equip`.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum EquipError {
    /// Slot desconhecido ou que não aceita o item (`INVALID_ARGUMENT`).
    Invalid(String),
    /// Ele não carrega o item (`NOT_FOUND`).
    NotFound(String),
    /// Não há lugar na mochila para o que estava no slot (`ERROR`).
    Full(String),
}

/// Protocolo 1.4: equipamento e mochila do companheiro simulado.
#[derive(Debug, Clone, Default, PartialEq)]
pub(crate) struct CompanionGear {
    pub main_hand: Option<InvItem>,
    pub off_hand: Option<InvItem>,
    /// Armadura, na ordem de [`ARMOR_SLOTS`].
    pub armor: [Option<InvItem>; 4],
    /// Até [`BACKPACK_SLOTS`] pilhas.
    pub backpack: Vec<InvItem>,
    /// ID do último item coletado ou recebido (o `give` sem `item` entrega este).
    pub last_collected: Option<String>,
}

impl CompanionGear {
    fn slot(&self, place: Place) -> Option<&InvItem> {
        match place {
            Place::Main => self.main_hand.as_ref(),
            Place::Off => self.off_hand.as_ref(),
            Place::Armor(i) => self.armor.get(i).and_then(Option::as_ref),
            Place::Backpack(i) => self.backpack.get(i),
        }
    }

    fn slot_mut(&mut self, place: Place) -> Option<&mut InvItem> {
        match place {
            Place::Main => self.main_hand.as_mut(),
            Place::Off => self.off_hand.as_mut(),
            Place::Armor(i) => self.armor.get_mut(i).and_then(Option::as_mut),
            Place::Backpack(i) => self.backpack.get_mut(i),
        }
    }

    /// Tira a pilha inteira do lugar.
    fn remove(&mut self, place: Place) -> Option<InvItem> {
        match place {
            Place::Main => self.main_hand.take(),
            Place::Off => self.off_hand.take(),
            Place::Armor(i) => self.armor.get_mut(i).and_then(Option::take),
            Place::Backpack(i) => (i < self.backpack.len()).then(|| self.backpack.remove(i)),
        }
    }

    /// Põe a pilha no lugar (na mochila, junta com as iguais).
    fn put(&mut self, place: Place, item: InvItem) {
        match place {
            Place::Main => self.main_hand = Some(item),
            Place::Off => self.off_hand = Some(item),
            Place::Armor(i) => {
                if let Some(slot) = self.armor.get_mut(i) {
                    *slot = Some(item);
                }
            }
            Place::Backpack(_) => {
                self.add_to_backpack(item);
            }
        }
    }

    /// Todos os itens com o lugar: mãos, armadura e mochila (nesta ordem).
    fn places(&self) -> Vec<(Place, &InvItem)> {
        let mut out = Vec::new();
        if let Some(i) = &self.main_hand {
            out.push((Place::Main, i));
        }
        if let Some(i) = &self.off_hand {
            out.push((Place::Off, i));
        }
        for (n, slot) in self.armor.iter().enumerate() {
            if let Some(i) = slot {
                out.push((Place::Armor(n), i));
            }
        }
        for (n, i) in self.backpack.iter().enumerate() {
            out.push((Place::Backpack(n), i));
        }
        out
    }

    /// Não carrega nada?
    pub fn is_empty(&self) -> bool {
        self.places().is_empty()
    }

    /// Lista `"id xN"` de tudo o que carrega (mãos, armadura e mochila), para `extra.inventory`.
    pub fn summary(&self) -> Vec<String> {
        self.places()
            .iter()
            .map(|(_, i)| format!("{} x{}", i.id, i.count))
            .collect()
    }

    /// Quantidade total de itens.
    pub fn total_count(&self) -> i32 {
        self.places().iter().map(|(_, i)| i.count).sum()
    }

    /// Quantidade do item `id` (ID exato) em todos os lugares.
    pub fn count_of(&self, id: &str) -> i32 {
        self.places()
            .iter()
            .filter(|(_, i)| i.id == id)
            .map(|(_, i)| i.count)
            .sum()
    }

    /// Lugar do item pedido (ver [`item_matches`]); procura na mochila primeiro.
    fn find_place(&self, wanted: &str) -> Option<Place> {
        let places = self.places();
        places
            .iter()
            .find(|(p, i)| matches!(p, Place::Backpack(_)) && item_matches(&i.id, wanted))
            .or_else(|| places.iter().find(|(_, i)| item_matches(&i.id, wanted)))
            .map(|(p, _)| *p)
    }

    /// O item pedido (ver [`item_matches`]), se ele carrega.
    pub fn find(&self, wanted: &str) -> Option<&InvItem> {
        self.find_place(wanted).and_then(|p| self.slot(p))
    }

    /// O que o `give` sem `item` entrega: o último item coletado que ele ainda carrega; senão o
    /// da mão principal; senão a primeira pilha da mochila; senão o da mão secundária.
    pub fn default_give(&self) -> Option<&InvItem> {
        let last = self.last_collected.as_deref().and_then(|id| {
            self.places()
                .into_iter()
                .map(|(_, i)| i)
                .find(|i| i.id == id)
        });
        last.or(self.main_hand.as_ref())
            .or(self.backpack.first())
            .or(self.off_hand.as_ref())
    }

    /// Quantas unidades de `item` cabem na mochila (juntando com pilhas iguais e em vagas livres).
    fn backpack_room_for(&self, item: &InvItem) -> i32 {
        let per_stack = item.max_count.max(1);
        let merge: i32 = if per_stack > 1 {
            self.backpack
                .iter()
                .filter(|s| s.id == item.id)
                .map(|s| (s.max_count - s.count).max(0))
                .sum()
        } else {
            0
        };
        let free = i32::try_from(BACKPACK_SLOTS.saturating_sub(self.backpack.len())).unwrap_or(0);
        merge.saturating_add(per_stack.saturating_mul(free))
    }

    /// Guarda na mochila (junta com as pilhas iguais, depois vagas livres); devolve quantos não
    /// couberam.
    fn add_to_backpack(&mut self, item: InvItem) -> i32 {
        let mut left = item.count;
        let per_stack = item.max_count.max(1);
        if per_stack > 1 {
            for stack in self.backpack.iter_mut().filter(|s| s.id == item.id) {
                let moved = (stack.max_count - stack.count).max(0).min(left);
                stack.count += moved;
                left -= moved;
                if left == 0 {
                    return 0;
                }
            }
        }
        while left > 0 && self.backpack.len() < BACKPACK_SLOTS {
            let n = left.min(per_stack);
            let mut stack = item.clone();
            stack.count = n;
            self.backpack.push(stack);
            left -= n;
        }
        left
    }

    /// Onde o item seria equipado sozinho: arma melhor que a da mão → mão principal; armadura
    /// melhor que a vestida → o slot dela; escudo → mão secundária vazia. `None` = mochila.
    fn auto_place(&self, item: &InvItem) -> Option<Place> {
        if is_weapon(&item.id) {
            let better = self
                .main_hand
                .as_ref()
                .is_none_or(|m| attack_damage(&item.id) > attack_damage(&m.id));
            return better.then_some(Place::Main);
        }
        if let Some(slot) = armor_slot_of(&item.id) {
            let i = armor_index(slot);
            let better = self.armor[i]
                .as_ref()
                .is_none_or(|a| armor_defense(&item.id) > armor_defense(&a.id));
            return better.then_some(Place::Armor(i));
        }
        if is_shield(&item.id) && self.off_hand.is_none() {
            return Some(Place::Off);
        }
        None
    }

    /// Guarda um item coletado ou recebido com as regras do contrato 1.4 (ver o módulo) e
    /// devolve onde ele foi parar (`"main"`, `"off"`, `"head"`... ou `"backpack"`) e se foi
    /// equipado. `None` = não coube (nada muda). Marca o item como o último coletado.
    pub fn store(&mut self, item: InvItem) -> Option<(&'static str, bool)> {
        if item.count <= 0 {
            return None;
        }
        let id = item.id.clone();
        // O que estava no slot vai para a mochila: só equipa se couber lá.
        let equip_at = self.auto_place(&item).filter(|p| {
            self.slot(*p)
                .is_none_or(|prev| self.backpack_room_for(prev) >= prev.count)
        });
        let stored = match equip_at {
            Some(place) => {
                let prev = self.remove(place);
                self.put(place, item);
                if let Some(prev) = prev {
                    self.add_to_backpack(prev);
                }
                Some((place.name(), true))
            }
            None if self.backpack_room_for(&item) >= item.count => {
                self.add_to_backpack(item);
                Some(("backpack", false))
            }
            None => None,
        };
        if stored.is_some() {
            self.last_collected = Some(id);
        }
        stored
    }

    /// O item cabe inteiro (equipado ou na mochila)?
    pub fn fits(&self, item: &InvItem) -> bool {
        self.clone().store(item.clone()).is_some()
    }

    /// Tira até `count` unidades do item `id` (ID exato; `count` 0 = uma pilha inteira), da
    /// mochila primeiro e da mão principal por último. Devolve o que saiu (uma pilha só).
    pub fn take(&mut self, id: &str, count: i32) -> Option<InvItem> {
        let mut order: Vec<Place> = self
            .places()
            .into_iter()
            .filter(|(_, i)| i.id == id)
            .map(|(p, _)| p)
            .collect();
        order.sort_by_key(|p| match p {
            Place::Backpack(_) => 0,
            Place::Off => 1,
            Place::Armor(_) => 2,
            Place::Main => 3,
        });
        let template = order.first().and_then(|p| self.slot(*p)).cloned()?;
        let wanted = if count > 0 { count } else { template.count };
        let mut moved = 0;
        for place in order {
            if moved >= wanted {
                break;
            }
            if let Some(item) = self.slot_mut(place) {
                let n = (wanted - moved).min(item.count);
                item.count -= n;
                moved += n;
            }
        }
        self.drop_empty();
        if moved <= 0 {
            return None;
        }
        let mut out = template;
        out.count = moved;
        Some(out)
    }

    /// Esvazia os lugares com 0 itens.
    fn drop_empty(&mut self) {
        if self.main_hand.as_ref().is_some_and(|i| i.count <= 0) {
            self.main_hand = None;
        }
        if self.off_hand.as_ref().is_some_and(|i| i.count <= 0) {
            self.off_hand = None;
        }
        for slot in &mut self.armor {
            if slot.as_ref().is_some_and(|i| i.count <= 0) {
                *slot = None;
            }
        }
        self.backpack.retain(|i| i.count > 0);
    }

    /// Move a pilha `n` da mochila para `place` (o que estava lá vai para a mochila).
    fn swap_into(&mut self, place: Place, n: usize) -> bool {
        if n >= self.backpack.len() {
            return false;
        }
        let item = self.backpack.remove(n);
        let prev = self.remove(place);
        self.put(place, item);
        if let Some(prev) = prev {
            self.add_to_backpack(prev);
        }
        true
    }

    /// Põe na mão principal a melhor arma da mochila, se for melhor que a da mão (ou se a mão não
    /// tiver arma). Ao atacar e no fim da mineração.
    pub fn equip_best_weapon(&mut self) -> bool {
        let current = self
            .main_hand
            .as_ref()
            .filter(|m| is_weapon(&m.id))
            .map(|m| attack_damage(&m.id));
        let best = self
            .backpack
            .iter()
            .enumerate()
            .filter(|(_, i)| is_weapon(&i.id))
            .max_by(|a, b| attack_damage(&a.1.id).total_cmp(&attack_damage(&b.1.id)))
            .map(|(n, i)| (n, attack_damage(&i.id)));
        match best {
            Some((n, damage)) if current.is_none_or(|c| damage > c) => {
                self.swap_into(Place::Main, n)
            }
            _ => false,
        }
    }

    /// Gasta 1 de durabilidade do item da mão principal; devolve o ID se ele quebrou (some).
    pub fn wear_main_hand(&mut self) -> Option<String> {
        let item = self.main_hand.as_mut()?;
        if item.max_durability <= 0 {
            return None;
        }
        item.durability -= 1;
        if item.durability > 0 {
            return None;
        }
        self.main_hand.take().map(|i| i.id)
    }

    /// Equipa sozinho: a melhor arma na mão principal, a melhor armadura de cada slot e o escudo
    /// na mão secundária vazia (`only` = só esse lugar).
    pub fn auto_equip(&mut self, only: Option<Place>) {
        let wants = |p: Place| only.is_none_or(|o| o == p);
        if wants(Place::Main) {
            self.equip_best_weapon();
        }
        for (i, slot) in ARMOR_SLOTS.iter().enumerate() {
            if !wants(Place::Armor(i)) {
                continue;
            }
            let current = self.armor[i].as_ref().map(|a| armor_defense(&a.id));
            let best = self
                .backpack
                .iter()
                .enumerate()
                .filter(|(_, it)| armor_slot_of(&it.id) == Some(*slot))
                .max_by(|a, b| armor_defense(&a.1.id).total_cmp(&armor_defense(&b.1.id)))
                .map(|(n, it)| (n, armor_defense(&it.id)));
            if let Some((n, defense)) = best {
                if current.is_none_or(|c| defense > c) {
                    self.swap_into(Place::Armor(i), n);
                }
            }
        }
        if wants(Place::Off) && self.off_hand.is_none() {
            if let Some(n) = self.backpack.iter().position(|it| is_shield(&it.id)) {
                self.swap_into(Place::Off, n);
            }
        }
    }

    /// `ControlCompanion.equip` (protocolo 1.4). `slot`: `auto` (ou vazio), `main`, `off`, `head`,
    /// `chest`, `legs` ou `feet`; as mãos aceitam qualquer item, os slots de armadura só a peça
    /// certa. `wanted` vazio = escolhe sozinho ([`Self::auto_equip`], só no `slot` pedido quando ele
    /// não é `auto`). O que estava no slot vai para a mochila. Devolve `(slot, ID do item lá)`.
    pub fn equip(
        &mut self,
        wanted: &str,
        slot: &str,
    ) -> Result<(&'static str, String), EquipError> {
        let slot = slot.trim().to_ascii_lowercase();
        let target = match slot.as_str() {
            "" | "auto" => None,
            "main" => Some(Place::Main),
            "off" => Some(Place::Off),
            s => match ARMOR_SLOTS.iter().position(|a| *a == s) {
                Some(i) => Some(Place::Armor(i)),
                None => {
                    return Err(EquipError::Invalid(format!(
                        "slot desconhecido: {s} (use auto, main, off, head, chest, legs ou feet)"
                    )));
                }
            },
        };
        let wanted = wanted.trim();
        if wanted.is_empty() {
            self.auto_equip(target);
            let place = target.unwrap_or(Place::Main);
            let id = self.slot(place).map(|i| i.id.clone()).unwrap_or_default();
            return Ok((place.name(), id));
        }
        let from = self
            .find_place(wanted)
            .ok_or_else(|| EquipError::NotFound(format!("o companheiro não carrega {wanted}")))?;
        let id = self.slot(from).map(|i| i.id.clone()).unwrap_or_default();
        let place = target.unwrap_or_else(|| natural_place(&id));
        if let Place::Armor(i) = place {
            if armor_slot_of(&id) != ARMOR_SLOTS.get(i).copied() {
                return Err(EquipError::Invalid(format!(
                    "{id} não vai no slot {}",
                    place.name()
                )));
            }
        }
        if from == place {
            return Ok((place.name(), id));
        }
        // O que estava no slot vai para a mochila. Se o item sai da mochila, a vaga dele fica livre.
        if let Some(prev) = self.slot(place) {
            if !matches!(from, Place::Backpack(_)) && self.backpack_room_for(prev) < prev.count {
                return Err(EquipError::Full(format!(
                    "a mochila está cheia: não há lugar para {}",
                    prev.id
                )));
            }
        }
        let Some(item) = self.remove(from) else {
            return Err(EquipError::NotFound(format!(
                "o companheiro não carrega {wanted}"
            )));
        };
        let prev = self.remove(place);
        self.put(place, item);
        if let Some(prev) = prev {
            self.add_to_backpack(prev);
        }
        Ok((place.name(), id))
    }

    /// Estado para `Companion.GetCompanionInventory`: o formato do inventário do jogador, com
    /// `hotbar` vazio e sem fome (`max_food` 0). Mãos e armadura vêm com `slot` -1 e
    /// `extra["slot"]` (`main`, `off`, `head`...); a mochila com o índice da pilha (0 a 26).
    pub fn state(&self, companion: EntityRef) -> InventoryState {
        let equipped = |item: Option<&InvItem>, slot: &str| {
            let mut proto = slot_proto(item, -1);
            if item.is_some() {
                proto.extra.insert("slot".into(), Value::from(slot));
            }
            proto
        };
        InventoryState {
            player: Some(companion),
            hotbar: Vec::new(),
            selected_slot: 0,
            main_hand: Some(equipped(self.main_hand.as_ref(), "main")),
            off_hand: Some(equipped(self.off_hand.as_ref(), "off")),
            armor: ARMOR_SLOTS
                .iter()
                .zip(&self.armor)
                .filter_map(|(&slot, a)| a.as_ref().map(|i| equipped(Some(i), slot)))
                .collect(),
            backpack: self
                .backpack
                .iter()
                .enumerate()
                .map(|(n, i)| i.to_proto(i32::try_from(n).unwrap_or(i32::MAX)))
                .collect(),
            food: 0.0,
            max_food: 0.0,
            saturation: 0.0,
            extra: data([
                ("backpack_slots", Value::from(BACKPACK_SLOTS)),
                (
                    "last_collected",
                    Value::from(self.last_collected.clone().unwrap_or_default()),
                ),
            ]),
        }
    }
}

impl MockWorld {
    /// Publica `companion.item_received` (source = quem deu, target = o companheiro).
    /// `stored` = `(slot onde foi parar, equipado?)`, como devolve [`CompanionGear::store`].
    pub(crate) fn emit_item_received(
        &mut self,
        companion_id: &str,
        from: &str,
        item: &InvItem,
        source: &str,
        stored: (&str, bool),
    ) {
        let d = data([
            ("item", Value::from(item.id.as_str())),
            ("count", Value::from(item.count)),
            ("from", Value::from(from)),
            ("source", Value::from(source)),
            ("slot", Value::from(stored.0)),
            ("equipped", Value::from(stored.1)),
        ]);
        self.push_event(
            "companion.item_received",
            Some(from),
            Some(companion_id),
            d,
            None,
        );
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn item_table() {
        assert_eq!(short_id("mock:item/iron_sword"), "iron_sword");
        assert_eq!(short_id("apple"), "apple");
        assert!(is_weapon("minecraft:diamond_sword") && is_weapon("minecraft:iron_axe"));
        assert!(!is_weapon("minecraft:iron_pickaxe") && !is_weapon("minecraft:bow"));
        assert!(attack_damage("minecraft:diamond_sword") > attack_damage("mock:item/iron_sword"));
        assert_eq!(attack_damage("mock:item/apple"), 1.0);
        assert_eq!(armor_slot_of("minecraft:iron_chestplate"), Some("chest"));
        assert!(
            armor_defense("minecraft:diamond_helmet") > armor_defense("minecraft:leather_helmet")
        );
        assert_eq!(item_kinds("mock:item/apple"), vec!["food"]);
        assert_eq!(
            item_kinds("mock:item/iron_pickaxe"),
            vec!["pickaxe", "tool"]
        );
        assert_eq!(item_kinds("minecraft:iron_boots"), vec!["armor", "feet"]);
        let pick = InvItem::from_id("mock:item/iron_pickaxe", "", 1);
        assert_eq!(
            (pick.name.as_str(), pick.max_count, pick.durability),
            ("Iron Pickaxe", 1, 250)
        );
    }

    #[test]
    fn block_targets_and_drops() {
        assert_eq!(block_category("iron_ore"), Some("ore"));
        assert_eq!(block_category("stone"), Some("stone"));
        assert_eq!(block_category("oak_log"), Some("wood"));
        assert_eq!(block_drop("mock:stone"), "mock:cobblestone");
        assert_eq!(block_drop("minecraft:iron_ore"), "minecraft:raw_iron");
        assert_eq!(block_drop("minecraft:deepslate_coal_ore"), "minecraft:coal");
        assert_eq!(block_drop("minecraft:oak_log"), "minecraft:oak_log");
    }

    #[test]
    fn store_equips_better_gear_and_keeps_the_rest_in_the_backpack() {
        let mut g = CompanionGear::default();
        let item = |id: &str| InvItem::from_id(id, "", 1);
        assert_eq!(g.store(item("mock:item/iron_sword")), Some(("main", true)));
        // Maçã não tira a espada da mão.
        assert_eq!(g.store(item("mock:item/apple")), Some(("backpack", false)));
        assert_eq!(
            g.main_hand.as_ref().map(|i| i.id.as_str()),
            Some("mock:item/iron_sword")
        );
        // Espada melhor: a de ferro vai para a mochila.
        assert_eq!(
            g.store(item("minecraft:diamond_sword")),
            Some(("main", true))
        );
        assert!(g.backpack.iter().any(|i| i.id == "mock:item/iron_sword"));
        // Espada pior: mochila.
        assert_eq!(
            g.store(item("minecraft:wooden_sword")),
            Some(("backpack", false))
        );
        assert_eq!(g.store(item("minecraft:iron_helmet")), Some(("head", true)));
        assert_eq!(
            g.store(item("minecraft:leather_helmet")),
            Some(("backpack", false))
        );
        assert_eq!(g.store(item("minecraft:shield")), Some(("off", true)));
        assert_eq!(g.store(item("minecraft:shield")), Some(("backpack", false)));
        assert_eq!(g.last_collected.as_deref(), Some("minecraft:shield"));
        // Pilhas iguais se juntam.
        g.store(InvItem::from_id("mock:item/apple", "", 3));
        assert_eq!(g.count_of("mock:item/apple"), 4);
        assert_eq!(
            g.backpack
                .iter()
                .filter(|i| i.id == "mock:item/apple")
                .count(),
            1
        );
    }

    #[test]
    fn backpack_fills_up() {
        let mut g = CompanionGear::default();
        for n in 0..BACKPACK_SLOTS {
            let id = format!("mock:item/thing_{n}");
            assert!(g.store(InvItem::from_id(&id, "", 1)).is_some());
        }
        assert!(!g.fits(&InvItem::from_id("mock:item/other", "", 1)));
        assert_eq!(g.store(InvItem::from_id("mock:item/other", "", 1)), None);
        // Igual a uma pilha que ainda tem espaço: cabe.
        assert!(g.fits(&InvItem::from_id("mock:item/thing_0", "", 5)));
    }

    #[test]
    fn take_prefers_backpack_and_default_give_is_last_collected() {
        let mut g = CompanionGear::default();
        g.store(InvItem::from_id("minecraft:iron_sword", "", 1));
        g.store(InvItem::from_id("mock:item/apple", "", 2));
        assert_eq!(
            g.default_give().map(|i| i.id.as_str()),
            Some("mock:item/apple")
        );
        let taken = g.take("mock:item/apple", 0).expect("maçãs");
        assert_eq!(taken.count, 2);
        // A maçã acabou: o fallback é o item da mão.
        assert_eq!(
            g.default_give().map(|i| i.id.as_str()),
            Some("minecraft:iron_sword")
        );
        assert!(g.take("mock:item/apple", 1).is_none());
    }

    #[test]
    fn equip_moves_items_and_validates_slots() {
        let mut g = CompanionGear::default();
        g.store(InvItem::from_id("minecraft:iron_sword", "", 1));
        g.store(InvItem::from_id("mock:item/iron_pickaxe", "", 1));
        assert_eq!(
            g.equip("iron_pickaxe", "main"),
            Ok(("main", "mock:item/iron_pickaxe".to_string()))
        );
        assert!(g.backpack.iter().any(|i| i.id == "minecraft:iron_sword"));
        assert_eq!(
            g.equip("", "auto"),
            Ok(("main", "minecraft:iron_sword".to_string()))
        );
        assert!(matches!(
            g.equip("iron_sword", "head"),
            Err(EquipError::Invalid(_))
        ));
        assert!(matches!(
            g.equip("iron_sword", "pé"),
            Err(EquipError::Invalid(_))
        ));
        assert!(matches!(
            g.equip("diamond_hoe", "auto"),
            Err(EquipError::NotFound(_))
        ));
        // Mão secundária aceita qualquer item.
        assert_eq!(
            g.equip("iron_pickaxe", "off"),
            Ok(("off", "mock:item/iron_pickaxe".to_string()))
        );
    }
}
