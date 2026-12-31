//! O aliado que o próprio jogo dá a quem joga: a pessoa que se protege, ou quem luta ao lado. Na sala há um só, o de quem hospeda: o lugar, o
//! movimento, a vida e o que lhe acontece vêm de lá, e o de cada um só o imita. Todos dão ordens, e vale a última que chega a quem hospeda.
//! Caído, ele fica no chão em todos, e quem o socorrer em qualquer jogo o levanta em todos.
//! Ser levado e ser solto só acontece no jogo de quem hospeda: derrubar quem o leva, de qualquer jogo, o solta, porque a vida é uma só.

use std::collections::HashMap;

use crate::Engine;
use crate::room::Room;

/// Como ele está.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub enum AllyState {
    #[default]
    Following,
    /// Parado onde o deixaram, ou mais longe de quem joga.
    Waiting,
    /// Num esconderijo.
    Hidden,
    /// Um inimigo o leva.
    Carried,
    /// No chão, à espera de ajuda.
    Down,
    Dead,
}

const STATES: [(AllyState, &str); 6] = [
    (AllyState::Following, "following"),
    (AllyState::Waiting, "waiting"),
    (AllyState::Hidden, "hidden"),
    (AllyState::Carried, "carried"),
    (AllyState::Down, "down"),
    (AllyState::Dead, "dead"),
];

impl AllyState {
    pub fn name(self) -> &'static str {
        let found = STATES.iter().find(|(s, _)| *s == self);
        found.map_or("", |(_, name)| name)
    }

    fn read(text: &str) -> Option<Self> {
        let found = STATES.iter().find(|(_, name)| *name == text);
        found.map(|(s, _)| *s)
    }
}

/// O que se pede a ele.
#[derive(Clone, Copy, Debug, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub enum AllyOrder {
    Near,
    Away,
}

impl AllyOrder {
    pub fn name(self) -> &'static str {
        match self {
            Self::Near => "near",
            Self::Away => "away",
        }
    }

    fn read(text: &str) -> Option<Self> {
        [Self::Near, Self::Away]
            .into_iter()
            .find(|o| o.name() == text)
    }
}

/// Um aliado, na leitura de agora.
#[derive(Clone, Copy, Debug, PartialEq, serde::Serialize, serde::Deserialize)]
pub struct Ally {
    pub id: u32,
    pub state: AllyState,
    /// A ordem que ele cumpre; `None` = o jogo não diz, ou é o lugar que manda agora: o que muda aí não é ordem de ninguém.
    pub order: Option<AllyOrder>,
    /// O inimigo que o leva.
    pub captor: Option<u32>,
    /// O veículo em que ele está sentado, pronto para partir.
    #[serde(default)]
    pub aboard: Option<u32>,
}

/// O nome, na sala, de como ele está e de uma ordem.
pub(crate) const IS: &str = "ally";
pub(crate) const ORDER: &str = "order";
/// No lugar de uma ordem: a pessoa de um convidado o socorreu.
const UP: &str = "up";

/// O jogo leva um instante para cumprir uma ordem: de quanto em quanto pedir de novo, e quando desistir.
const AGAIN_MS: i64 = 1_500;
const WISH_MS: i64 = 15_000;
/// A ordem dada aqui vale na hora; sem quem hospeda a confirmar neste tempo, volta a de lá.
const ASKED_MS: i64 = 2_000;

#[derive(Default)]
struct Ward {
    /// De quem hospeda: como ele está lá, e a ordem que vale.
    told: Option<(AllyState, Option<AllyOrder>)>,
    /// O veículo em que ele está sentado lá.
    aboard: Option<u32>,
    /// A última ordem lida aqui, e a que nós mesmos pedimos ao jogo.
    local: Option<AllyOrder>,
    ours: Option<AllyOrder>,
    /// A ordem a cumprir aqui, desde quando, e o último pedido ao jogo.
    wish: Option<(AllyOrder, i64)>,
    tried_ms: Option<i64>,
    /// A ordem que a pessoa daqui deu e ainda não foi confirmada.
    asked: Option<(AllyOrder, i64)>,
    /// Ele já esteve no chão aqui desde que caiu lá: se está de pé, foi socorrido aqui.
    lain: bool,
    /// Quando foi socorrido aqui; em quem hospeda, desde quando um amigo o socorreu.
    helped: Option<i64>,
    /// O último pedido ao jogo para o derrubar ou levantar.
    fell_ms: Option<i64>,
    sent: String,
}

impl Ward {
    /// Pede ao jogo, sem insistir a cada quadro.
    fn obey(&mut self, game: &mut impl Engine, id: u32, order: AllyOrder, now: i64) {
        if self.tried_ms.is_none_or(|at| now - at >= AGAIN_MS) {
            (self.tried_ms, self.ours) = (Some(now), Some(order));
            game.order(id, order);
        }
    }

    /// Põe no chão ou de pé, sem insistir a cada quadro.
    fn lay(&mut self, game: &mut impl Engine, id: u32, down: bool, now: i64) {
        if self.fell_ms.is_none_or(|at| now - at >= AGAIN_MS) {
            self.fell_ms = Some(now);
            game.lay(id, down);
        }
    }

    /// No de um convidado: no chão enquanto está no chão em quem hospeda. Verdadeiro = a pessoa daqui acaba de o socorrer.
    fn falls(&mut self, game: &mut impl Engine, a: &Ally, now: i64) -> bool {
        let there = matches!(self.told, Some((AllyState::Down, _)));
        let here = a.state == AllyState::Down;
        if there == here {
            (self.lain, self.fell_ms) = (here, None);
            if !there {
                self.helped = None;
            }
            return false;
        }
        if !there {
            // Ninguém cai só aqui.
            self.lay(game, a.id, false, now);
            return false;
        }
        if std::mem::take(&mut self.lain) {
            self.helped = Some(now);
            return true;
        }
        // Socorrido aqui e ainda não lá: a notícia está a caminho.
        if self.helped.is_none_or(|at| now - at >= ASKED_MS) {
            self.lay(game, a.id, true, now);
        }
        false
    }

    /// No jogo de quem hospeda: a ordem de um amigo, e o que contar a todos.
    fn host(&mut self, game: &mut impl Engine, a: &Ally, now: i64) -> Option<String> {
        if let Some((order, since)) = self.wish {
            if a.order == Some(order) || a.order.is_none() || now - since > WISH_MS {
                (self.wish, self.tried_ms) = (None, None);
            } else {
                self.obey(game, a.id, order, now);
            }
        }
        if let Some(since) = self.helped {
            if a.state != AllyState::Down || now - since > WISH_MS {
                (self.helped, self.fell_ms) = (None, None);
            } else {
                self.lay(game, a.id, false, now);
            }
        }
        let order = a.order.map_or("-", AllyOrder::name);
        let mut text = format!("{} {order}", a.state.name());
        if let Some(vehicle) = a.aboard {
            text += &format!(" {vehicle}");
        }
        (self.sent != text).then(|| {
            self.sent.clone_from(&text);
            text
        })
    }

    /// No de um convidado: a ordem que a pessoa acaba de dar, para quem hospeda.
    fn guest(&mut self, game: &mut impl Engine, a: &Ally, now: i64) -> Option<AllyOrder> {
        let before = std::mem::replace(&mut self.local, a.order);
        let changed = a.order.filter(|_| before.is_some() && before != a.order);
        // Levado, caído ou escondido, quem muda isso é o jogo, e não uma ordem.
        let hears = |s| matches!(s, AllyState::Following | AllyState::Waiting);
        let hears = hears(a.state) && self.told.is_none_or(|(s, _)| hears(s));
        let given = changed.filter(|order| hears && self.ours != Some(*order));
        if changed.is_some() {
            self.ours = None;
        }
        if let Some(order) = given {
            self.asked = Some((order, now));
        }
        let told = self.told.and_then(|(_, order)| order);
        self.asked = (self.asked).filter(|(o, at)| told != Some(*o) && now - at < ASKED_MS);
        let right = self.asked.map(|(o, _)| o).or(told);
        match right.filter(|r| a.order.is_some_and(|o| o != *r)) {
            Some(order) => self.obey(game, a.id, order, now),
            None => self.tried_ms = None,
        }
        given
    }
}

#[derive(Default)]
pub(crate) struct Allies(HashMap<u32, Ward>);

/// O que contar à sala: de quem, o quê e o texto.
pub(crate) type Word = (u32, &'static str, String);

impl Allies {
    /// Uma mensagem da sala sobre o aliado desta chave. `own` = ele é o de quem hospeda. Falso = não é uma destas.
    pub fn hear(&mut self, key: u32, own: bool, action: &str, text: &str, now: i64) -> bool {
        match action {
            IS if !own => {
                let mut words = text.split(' ');
                let state = words.next().and_then(AllyState::read);
                if let Some(state) = state {
                    let order = words.next().and_then(AllyOrder::read);
                    let aboard = words.next().and_then(|w| w.parse().ok());
                    let ward = self.0.entry(key).or_default();
                    (ward.told, ward.aboard) = (Some((state, order)), aboard);
                }
                true
            }
            ORDER if own && text == UP => {
                let ward = self.0.entry(key).or_default();
                (ward.helped, ward.fell_ms) = (Some(now), None);
                true
            }
            ORDER if own => {
                if let Some(order) = AllyOrder::read(text) {
                    let ward = self.0.entry(key).or_default();
                    (ward.wish, ward.tried_ms) = (Some((order, now)), None);
                }
                true
            }
            _ => false,
        }
    }

    /// Alguém chegou, ou a sala recomeçou: conta tudo de novo.
    pub fn again(&mut self, key: u32) {
        if let Some(ward) = self.0.get_mut(&key) {
            ward.sent.clear();
        }
    }

    pub fn clear(&mut self) {
        self.0.clear();
    }

    pub fn step(&mut self, game: &mut impl Engine, room: &mut Room, now: i64) -> Vec<Word> {
        let all = game.allies();
        let mut words = Vec::new();
        let mut captors = Vec::new();
        for a in &all {
            let Some((key, own)) = room.ally_key(a.id) else {
                continue;
            };
            let ward = self.0.entry(key).or_default();
            if own {
                captors.extend(a.captor);
                words.extend((ward.host(game, a, now)).map(|text| (a.id, IS, text)));
                continue;
            }
            // Quem o leva só o leva no jogo de quem hospeda: um inimigo emprestado a este jogo que tente é devolvido.
            if let Some(foe) = a.captor {
                room.refuse(foe, now);
            }
            let given = ward.guest(game, a, now);
            words.extend(given.map(|order| (a.id, ORDER, order.name().into())));
            if ward.falls(game, a, now) {
                words.push((a.id, ORDER, UP.into()));
            }
            if let Some((state, _)) = ward.told {
                game.attend(a.id, state);
            }
            if let Some(vehicle) = ward.aboard {
                game.board(a.id, vehicle);
            }
        }
        room.captors(captors);
        let keys: Vec<u32> = (all.iter().filter_map(|a| room.ally_key(a.id)))
            .map(|(key, _)| key)
            .collect();
        // Sem ele no mundo, não se esquece o que quem hospeda disse: ele pode só estar carregando.
        for (key, ward) in &mut self.0 {
            if !keys.contains(key) {
                *ward = Ward {
                    told: ward.told,
                    aboard: ward.aboard,
                    ..Ward::default()
                };
            }
        }
        words
    }
}

/// Quem leva o aliado, num jogo que só diz que ele é levado: o inimigo mais perto dele.
pub fn captor(ally: [f32; 3], foes: &[(u32, [f32; 3])]) -> Option<u32> {
    const REACH_M: f32 = 2.5;
    let far = |at: [f32; 3]| {
        let sum: f32 = (0..3).map(|i| (at[i] - ally[i]).powi(2)).sum();
        sum.sqrt()
    };
    (foes.iter().map(|(id, at)| (far(*at), *id)))
        .filter(|(d, _)| *d <= REACH_M)
        .min_by(|a, b| a.0.total_cmp(&b.0))
        .map(|(_, id)| id)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_comes_from_another_computer_is_read_or_ignored() {
        for (state, name) in STATES {
            assert_eq!((AllyState::read(name), state.name()), (Some(state), name));
        }
        let mut all = Allies::default();
        assert!(all.hear(1, false, IS, "voando near", 0));
        assert!(all.hear(1, false, IS, "", 0) && all.0.is_empty());
        assert!(all.hear(1, false, IS, "carried -", 0));
        assert_eq!(all.0[&1].told, Some((AllyState::Carried, None)));
        assert!(all.hear(1, false, IS, "following near 77", 0) && all.0[&1].aboard == Some(77));
        assert!(all.hear(1, false, IS, "following near", 0) && all.0[&1].aboard.is_none());
        assert!(all.hear(1, true, ORDER, "pula", 0) && all.0[&1].wish.is_none());
        assert!(!all.hear(1, false, ORDER, "near", 0), "só quem hospeda");
        assert!(!all.hear(1, true, "attack", "", 0));
    }

    #[test]
    fn who_carries_is_the_closest_one() {
        let foes = [(7, [2.0, 0.0, 0.0]), (8, [0.5, 1.0, 0.0])];
        assert_eq!(captor([0.0; 3], &foes), Some(8));
        assert_eq!(captor([9.0, 0.0, 0.0], &foes), None);
    }
}
