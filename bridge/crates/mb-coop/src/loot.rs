//! O saque que a sala divide: ler o que há num corpo ou baú, dar, tirar, e fechar o que é da sala até ela decidir. Só vale no jogo que responde
//! [`Engine::shares_loot`]; nos outros, cada um recebe o próprio saque.

use std::collections::{HashMap, HashSet};

use mb_shim::link::string_value;
use mb_shim::v1::{CoopItem, CoopLootEffect, ResultCode, Value, ValueList, ValueMap, value::Kind};

use crate::{Data, Engine, Fault, Someone, wrong};

/// Mais que isto num pedido só não é saque.
const MAX_ITEMS: usize = 200;
const MAX_COUNT: i32 = 1_000_000;
/// Um corpo leva uns quadros para ter o saque sorteado; e de quanto em quanto tempo se pergunta.
const WAIT_MS: i64 = 1_500;
const ASK_MS: i64 = 100;
/// De quão perto se mexe num corpo ou baú com um botão, e com a mão do VR: o corpo se espalha em volta do ponto dele.
const REACH_M: f32 = 2.2;
const TOUCH_M: f32 = 1.1;
/// Um corpo que a sala não travou neste tempo não é dela.
const CLOSED_MS: i64 = 10_000;

#[derive(Clone, Debug, Default, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub struct Item {
    /// O nome dele no jogo, igual em todo computador.
    pub id: String,
    pub name: String,
    pub count: i32,
    /// De missão: nunca se cria um, porque avançaria a história com algo que não é deste save.
    pub quest: bool,
    pub money: bool,
}

/// O que se pediu de um corpo.
#[derive(Clone, Debug)]
pub(crate) enum Want {
    Read,
    Take(Vec<Item>, CoopLootEffect),
    Remove(Vec<Item>),
}

struct Waiting {
    request: u64,
    body: Option<u32>,
    want: Want,
    next: i64,
    until: i64,
}

/// O que fechar e o que abrir no jogo agora.
#[derive(Debug, Default, PartialEq, Eq)]
pub(crate) struct Doors {
    pub close: Vec<u32>,
    pub open: Vec<u32>,
}

#[derive(Default)]
pub(crate) struct Loot {
    locks: HashSet<u32>,
    /// Corpos fechados antes de a sala pedir, e desde quando.
    closed: HashMap<u32, i64>,
    /// Inimigos divididos cuja morte já se viu.
    fallen: HashSet<u32>,
    /// Onde estão os baús, que não vêm na leitura.
    things: HashMap<u32, [f32; 3]>,
    waiting: Vec<Waiting>,
}

/// Lê os itens de um pedido. Um item impossível recusa o pedido inteiro.
pub(crate) fn read(items: &[CoopItem]) -> Result<Vec<Item>, Fault> {
    if items.len() > MAX_ITEMS {
        return Err(wrong("itens demais num pedido só"));
    }
    let one = |i: &CoopItem| {
        let fine = !i.id.is_empty() && (1..=MAX_COUNT).contains(&i.count);
        let item = Item {
            id: i.id.clone(),
            name: i.name.clone(),
            count: i.count,
            quest: i.quest,
            money: i.money,
        };
        fine.then_some(item).ok_or_else(|| wrong("item inválido"))
    };
    items.iter().map(one).collect()
}

fn list(items: &[Item]) -> Value {
    let value = |kind| Value { kind: Some(kind) };
    let one = |i: &Item| {
        let fields = [
            ("id", string_value(&i.id)),
            ("name", string_value(&i.name)),
            ("count", value(Kind::IntValue(i.count.into()))),
            ("quest", value(Kind::BoolValue(i.quest))),
            ("money", value(Kind::BoolValue(i.money))),
        ];
        let fields = fields.into_iter().map(|(k, v)| (k.into(), v)).collect();
        value(Kind::MapValue(ValueMap { fields }))
    };
    value(Kind::ListValue(ValueList {
        values: items.iter().map(one).collect(),
    }))
}

/// Os que existem de verdade em `body`, na quantidade que há.
fn present(body: &[Item], asked: &[Item]) -> Vec<Item> {
    let one = |a: &Item| {
        let here = body.iter().filter(|b| b.id == a.id);
        let count = a.count.min(here.map(|b| b.count).sum());
        (count > 0).then(|| Item { count, ..a.clone() })
    };
    asked.iter().filter_map(one).collect()
}

/// O que sai do corpo.
fn removed(body: &[Item], asked: &[Item], effect: CoopLootEffect) -> Vec<Item> {
    match effect {
        CoopLootEffect::Keep => Vec::new(),
        CoopLootEffect::Remove => present(body, asked),
        CoopLootEffect::Empty => {
            let kept = |b: &&Item| !b.quest || asked.iter().any(|a| a.id == b.id);
            body.iter().filter(kept).cloned().collect()
        }
    }
}

/// O que a pessoa recebe. Um item de missão só vale se for deste corpo, e é o corpo quem diz que ele é de missão.
fn given(body: &[Item], asked: &[Item]) -> Vec<Item> {
    let quest = |a: &Item| a.quest || body.iter().any(|b| b.id == a.id && b.quest);
    let (quest, common): (Vec<_>, Vec<_>) = asked.iter().cloned().partition(quest);
    let mut all = common;
    all.extend(present(body, &quest));
    all
}

fn failed(why: String) -> Fault {
    (ResultCode::Unavailable, why)
}

/// `None` = o jogo ainda não sorteou o que há ali.
fn work(game: &mut impl Engine, body: Option<u32>, want: &Want) -> Option<Result<Data, Fault>> {
    let there = match body.map(|id| game.loot(id)) {
        None => Vec::new(),
        Some(Ok(there)) => there?,
        Some(Err(why)) => return Some(Err(failed(why))),
    };
    let (give, remove) = match want {
        Want::Read => return Some(Ok(Data::from([("items".into(), list(&there))]))),
        Want::Take(asked, effect) => (given(&there, asked), removed(&there, asked, *effect)),
        Want::Remove(asked) => (Vec::new(), present(&there, asked)),
    };
    if let Err(why) = game.trade(body, &give, &remove) {
        return Some(Err(failed(why)));
    }
    // O item de missão deste save que a sala não dá.
    let emptied = matches!(want, Want::Take(_, CoopLootEffect::Empty));
    let kept = |i: &Item| i.quest && remove.iter().all(|r| r.id != i.id);
    if emptied && there.iter().any(kept) {
        game.say("O item de missão fica aqui: na sala, a história é a de quem hospeda.");
    }
    Some(Ok(Data::new()))
}

impl Loot {
    /// `None` = a resposta sai de [`Loot::late`].
    pub fn ask(
        &mut self,
        game: &mut impl Engine,
        request: u64,
        body: Option<u32>,
        want: Want,
        now: i64,
    ) -> Option<Result<Data, Fault>> {
        let done = work(game, body, &want);
        if done.is_none() {
            self.waiting.push(Waiting {
                request,
                body,
                want,
                next: now + ASK_MS,
                until: now + WAIT_MS,
            });
        }
        done
    }

    /// Os pedidos que esperavam o sorteio e agora têm resposta.
    pub fn late(&mut self, game: &mut impl Engine, now: i64) -> Vec<(u64, Result<Data, Fault>)> {
        let mut done = Vec::new();
        self.waiting.retain_mut(|w| {
            if now < w.next {
                return true;
            }
            w.next = now + ASK_MS;
            let mut end = work(game, w.body, &w.want);
            if end.is_none() && now >= w.until {
                end = Some(Err(failed("o jogo ainda não sorteou o saque".into())));
            }
            let waits = end.is_none();
            done.extend(end.map(|end| (w.request, end)));
            waits
        });
        done
    }

    pub fn lock(&mut self, id: u32, on: bool) {
        self.closed.remove(&id);
        if on {
            self.locks.insert(id);
        } else {
            self.locks.remove(&id);
        }
    }

    pub fn thing(&mut self, id: u32, at: [f32; 3]) {
        self.things.insert(id, at);
    }

    /// Os corpos a fechar agora, antes de a sala pedir: entre a morte e o pedido dela, o jogo entregaria o saque por fora. E os que ela não
    /// quis, a abrir de novo. `shared` = os inimigos que a sala divide.
    pub fn doors(&mut self, shared: &HashSet<u32>, all: &[Someone], now: i64) -> Doors {
        self.fallen.retain(|id| shared.contains(id));
        let mut close = Vec::new();
        for s in all.iter().filter(|s| !s.alive() && shared.contains(&s.id)) {
            if self.fallen.insert(s.id) {
                close.push(s.id);
                if !self.locks.contains(&s.id) {
                    self.closed.insert(s.id, now);
                }
            }
        }
        let late = |_: &u32, since: &mut i64| now - *since > CLOSED_MS;
        let open = self.closed.extract_if(late).map(|(id, _)| id).collect();
        Doors { close, open }
    }

    /// A coisa travada ao alcance de quem joga, a mais perto. `palm` = a mão que se fechou.
    pub fn at_hand(&self, palm: Option<[f32; 3]>, me: [f32; 3], all: &[Someone]) -> Option<u32> {
        let (from, reach) = palm.map_or((me, REACH_M), |palm| (palm, TOUCH_M));
        let far = |id: &u32| {
            let at = all.iter().find(|s| s.id == *id).map(|s| s.at);
            let at = at.or_else(|| self.things.get(id).copied());
            at.map_or(f32::MAX, |at| {
                let apart = [0, 1, 2].map(|i| (at[i] - from[i]).powi(2));
                apart.iter().sum::<f32>().sqrt()
            })
        };
        let best = self.locks.iter().min_by(|a, b| far(a).total_cmp(&far(b)))?;
        (far(best) <= reach).then_some(*best)
    }

    /// Fim da sala: o que estava fechado, a abrir, e os pedidos que ninguém mais espera.
    pub fn clear(&mut self) -> (Vec<u32>, Vec<u64>) {
        let old = std::mem::take(self);
        let shut = old.locks.into_iter().chain(old.closed.into_keys());
        (
            shut.collect(),
            old.waiting.into_iter().map(|w| w.request).collect(),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn item(id: &str, count: i32, quest: bool) -> Item {
        Item {
            id: id.into(),
            count,
            quest,
            ..Item::default()
        }
    }

    #[test]
    fn a_quest_item_is_never_made_from_nothing() {
        let asked = [item("gun", 2, false), item("chip", 1, true)];
        assert_eq!(given(&[], &asked), [item("gun", 2, false)]);
        assert_eq!(given(&[item("chip", 1, true)], &asked), asked);
        // Quem pediu não avisou que era de missão, e não há mais nenhum no corpo.
        let gone = [item("chip", 0, true)];
        assert_eq!(given(&gone, &[item("chip", 1, false)]), []);
    }

    #[test]
    fn emptying_leaves_the_quest_item() {
        let body = [item("gun", 5, false), item("chip", 1, true)];
        let asked = [item("gun", 2, false), item("hat", 1, false)];
        assert_eq!(removed(&body, &asked, CoopLootEffect::Empty), body[..1]);
        assert_eq!(removed(&body, &asked, CoopLootEffect::Remove), asked[..1]);
        assert!(removed(&body, &asked, CoopLootEffect::Keep).is_empty());
    }

    #[test]
    fn an_impossible_item_refuses_the_whole_request() {
        let ask = |id: &str, count| CoopItem {
            id: id.into(),
            count,
            ..CoopItem::default()
        };
        assert_eq!(read(&[ask("gun", 50)]).unwrap()[0].count, 50);
        for bad in [ask("", 1), ask("gun", 0), ask("gun", i32::MAX)] {
            assert!(read(&[ask("gun", 1), bad]).is_err());
        }
    }

    fn body(id: u32, x: f32, health: i32) -> Someone {
        Someone {
            id,
            at: [x, 0.0, 0.0],
            health: [health, 100],
            ..Someone::default()
        }
    }

    #[test]
    fn only_what_is_locked_and_near_is_taken() {
        let mut loot = Loot::default();
        let (all, me) = ([body(7, 2.0, 0), body(8, 1.0, 0)], [0.0; 3]);
        assert_eq!(loot.at_hand(None, me, &all), None);
        loot.lock(7, true);
        assert_eq!(loot.at_hand(None, me, &all), Some(7));
        assert_eq!(loot.at_hand(Some([0.5, 0.0, 0.0]), me, &all), None);
        assert_eq!(loot.at_hand(Some([2.5, 0.5, 0.0]), me, &all), Some(7));
        // O baú não vem na leitura.
        loot.lock(9, true);
        assert_eq!(loot.at_hand(None, me, &all), Some(7));
        loot.thing(9, [0.0, 0.0, 1.0]);
        assert_eq!(loot.at_hand(None, me, &all), Some(9));
        loot.lock(9, false);
        assert_eq!(loot.at_hand(None, me, &all), Some(7));
    }

    #[test]
    fn a_body_closes_before_the_room_asks() {
        let mut loot = Loot::default();
        let shared = HashSet::from([7, 8]);
        let none = Doors::default();
        assert_eq!(loot.doors(&shared, &[body(7, 0.0, 5)], 0), none);
        let dead = [body(7, 0.0, 0), body(9, 0.0, 0)];
        assert_eq!(loot.doors(&shared, &dead, 10).close, [7]);
        assert_eq!(loot.doors(&shared, &dead, 20), none, "uma vez só");
        // A sala não o quis: abre de novo. O que ela travou fica.
        assert_eq!(loot.doors(&shared, &dead, 10_011).open, [7]);
        let dead = [body(8, 0.0, 0)];
        assert_eq!(loot.doors(&shared, &dead, 10_020).close, [8]);
        loot.lock(8, true);
        assert_eq!(loot.doors(&shared, &dead, 30_000), none);
        assert_eq!(loot.clear().0, [8]);
    }
}
