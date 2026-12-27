//! O saque: o que aparece, o que se dá e o que sai do corpo. Só contas; quem mexe no jogo é o `game`.

use mb_cyberpunk_rtti::game::record_text;
use mb_cyberpunk_rtti::names::tweak_id;
use mb_shim::v1::{CoopItem, CoopLootEffect, Value, ValueMap, value::Kind};

/// Mais que isto num pedido só não é saque.
const MAX_ITEMS: usize = 200;
const MAX_COUNT: i32 = 1_000_000;

#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct Item {
    /// `TweakDBID`.
    pub record: u64,
    pub name: String,
    pub count: i32,
    pub quest: bool,
}

pub fn money() -> u64 {
    tweak_id("Items.money")
}

/// Isto é saque? O corpo de um NPC guarda também os implantes, os punhos e as roupas dele, que o jogo não mostra.
pub fn is_loot(item_type: &str, hidden: bool) -> bool {
    let part_of_him = ["Cyb_", "Clo_", "Prt_"]
        .iter()
        .any(|p| item_type.starts_with(p))
        || matches!(item_type, "Wea_Fists" | "Cyberware" | "Cyb");
    !hidden && !part_of_him
}

/// Lê os itens de um pedido. O que não é um item deste jogo recusa o pedido inteiro.
pub fn read(items: &[CoopItem]) -> Result<Vec<Item>, String> {
    if items.len() > MAX_ITEMS {
        return Err("itens demais num pedido só".into());
    }
    let one = |i: &CoopItem| {
        let hex = i.id.strip_prefix("0x");
        let record = hex.and_then(|h| u64::from_str_radix(h, 16).ok());
        let record = record.filter(|r| (1..=0xFF_FFFF_FFFF).contains(r));
        match record {
            Some(record) if (1..=MAX_COUNT).contains(&i.count) => Ok(Item {
                record,
                name: i.name.clone(),
                count: i.count,
                quest: i.quest,
            }),
            _ => Err(format!("item inválido: {} x{}", i.id, i.count)),
        }
    };
    items.iter().map(one).collect()
}

/// `data.items` de `loot_read`.
pub fn list(items: &[Item]) -> Value {
    let value = |kind| Value { kind: Some(kind) };
    let one = |i: &Item| {
        let fields = [
            ("id", Kind::StringValue(record_text(i.record))),
            ("name", Kind::StringValue(i.name.clone())),
            ("count", Kind::IntValue(i.count.into())),
            ("quest", Kind::BoolValue(i.quest)),
            ("money", Kind::BoolValue(i.record == money())),
        ];
        let fields = fields.into_iter().map(|(k, v)| (k.into(), value(v)));
        value(Kind::MapValue(ValueMap {
            fields: fields.collect(),
        }))
    };
    value(Kind::ListValue(mb_shim::v1::ValueList {
        values: items.iter().map(one).collect(),
    }))
}

/// Os que existem de verdade em `body`, na quantidade que há.
fn present(body: &[Item], asked: &[Item]) -> Vec<Item> {
    let one = |a: &Item| {
        let here = body.iter().filter(|b| b.record == a.record);
        let count = a.count.min(here.map(|b| b.count).sum());
        (count > 0).then(|| Item { count, ..a.clone() })
    };
    asked.iter().filter_map(one).collect()
}

/// O que sai do corpo.
pub fn removed(body: &[Item], asked: &[Item], effect: CoopLootEffect) -> Vec<Item> {
    match effect {
        CoopLootEffect::Keep => Vec::new(),
        CoopLootEffect::Remove => present(body, asked),
        CoopLootEffect::Empty => {
            let kept = |b: &&Item| !b.quest || asked.iter().any(|a| a.record == b.record);
            body.iter().filter(kept).cloned().collect()
        }
    }
}

/// O que o jogador recebe. Um item de missão só vale se for deste corpo: criar outro avançaria uma missão com algo que não é
/// deste save. O corpo também manda: se ele diz que é de missão, é.
pub fn given(body: &[Item], asked: &[Item]) -> Vec<Item> {
    let quest = |a: &Item| a.quest || body.iter().any(|b| b.record == a.record && b.quest);
    let (quest, common): (Vec<_>, Vec<_>) = asked.iter().cloned().partition(quest);
    let mut all = common;
    all.extend(present(body, &quest));
    all
}

#[cfg(test)]
mod tests {
    use super::*;

    fn item(record: u64, count: i32, quest: bool) -> Item {
        Item {
            record,
            count,
            quest,
            ..Item::default()
        }
    }

    #[test]
    fn o_que_e_saque() {
        assert!(is_loot("Wea_Handgun", false) && is_loot("Gen_Junk", false));
        assert!(!is_loot("Wea_Handgun", true));
        assert!(!is_loot("Wea_Fists", false) && !is_loot("Cyb_Launcher", false));
    }

    #[test]
    fn missao_nunca_e_criada_do_nada() {
        let asked = [item(1, 2, false), item(9, 1, true)];
        assert_eq!(given(&[], &asked), [item(1, 2, false)]);
        let body = [item(9, 1, true)];
        assert_eq!(given(&body, &asked), asked);
        // Quem pediu não avisou que era de missão, e não há mais nenhum no corpo.
        assert_eq!(given(&[item(9, 0, true)], &[item(9, 1, false)]), []);
    }

    #[test]
    fn esvaziar_deixa_o_item_de_missao() {
        let body = [item(1, 5, false), item(9, 1, true)];
        let asked = [item(1, 2, false), item(3, 1, false)];
        assert_eq!(removed(&body, &asked, CoopLootEffect::Empty), body[..1]);
        assert_eq!(removed(&body, &asked, CoopLootEffect::Remove), asked[..1]);
        assert!(removed(&body, &asked, CoopLootEffect::Keep).is_empty());
    }

    #[test]
    fn le_o_pedido() {
        let ask = |id: &str, count| CoopItem {
            id: id.into(),
            count,
            ..CoopItem::default()
        };
        let id = record_text(money());
        assert_eq!(read(&[ask(&id, 50)]).unwrap()[0].record, money());
        for bad in [
            ask("Skyrim.esm|0x0F", 1),
            ask(&id, 0),
            ask(&id, i32::MAX),
            ask("0x0", 1),
        ] {
            assert!(read(&[bad]).is_err());
        }
    }
}
