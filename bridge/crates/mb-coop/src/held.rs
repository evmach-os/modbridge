//! O que cada inimigo tem nas mãos, e se está aceso: a dinamite com o pavio queimando, a garrafa, a tocha. Quem conta é o jogo que o move;
//! nos outros a inteligência dele está parada, e sozinho ele nunca a acenderia, soltaria nem pegaria outra.
//!
//! É um estado, e não um aviso: vai na hora quando muda e, de tempos em tempos, todos de novo, para quem chegou ou carregou depois. Vai como
//! mais uma ação da pessoa (`coop.action`, [`HELD`]): uma versão que não a conhece a ignora.

use std::collections::HashMap;

use serde::{Deserialize, Serialize};

/// O nome da ação.
pub(crate) const HELD: &str = "held";
/// De quanto em quanto tempo se olha, e se repete tudo.
const LOOK_MS: i64 = 100;
const AGAIN_MS: i64 = 3_000;
/// Num texto cabem estes; mais inimigos vão em mais textos.
const IN_ONE: usize = 24;

/// As mãos de um inimigo: a principal e a outra.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub struct Held {
    pub foe: u32,
    /// No número que o mesmo jogo entende. `None` = vazia.
    pub arms: [Option<u32>; 2],
    pub lit: [bool; 2],
}

impl Held {
    fn write(&self) -> String {
        let arm = |n: usize| {
            let arm = self.arms[n].map_or("-".into(), |id| id.to_string());
            format!("{arm}{}", if self.lit[n] { "*" } else { "" })
        };
        format!("{} {} {}", self.foe, arm(0), arm(1))
    }

    fn read(text: &str) -> Option<Self> {
        let words: Vec<_> = text.split(' ').collect();
        let [foe, arms @ ..] = words.as_slice() else {
            return None;
        };
        let arms: &[&str; 2] = arms.try_into().ok()?;
        let lit = arms.map(|arm| arm.ends_with('*'));
        let id = |arm: &str| match arm.trim_end_matches('*') {
            "-" => Some(None),
            id => id.parse().ok().map(Some),
        };
        Some(Self {
            foe: foe.parse().ok().filter(|id| *id != 0)?,
            arms: [id(arms[0])?, id(arms[1])?],
            lit,
        })
    }
}

/// O que um amigo contou. O que não se entende fica de fora: vem de outro computador.
pub(crate) fn read(text: &str) -> Vec<Held> {
    let all = text.split(';').take(IN_ONE);
    all.filter_map(Held::read).collect()
}

#[derive(Default)]
pub(crate) struct Hands {
    told: HashMap<u32, Held>,
    looked_ms: Option<i64>,
    told_ms: Option<i64>,
}

impl Hands {
    /// É hora de perguntar ao jogo?
    pub fn due(&mut self, now: i64) -> bool {
        let due = self.looked_ms.is_none_or(|at| now - at >= LOOK_MS);
        if due {
            self.looked_ms = Some(now);
        }
        due
    }

    /// O que contar aos amigos. `first` = o número do inimigo que vale nos dois jogos.
    pub fn tell(&mut self, all: &[Held], now: i64, first: impl Fn(u32) -> u32) -> Vec<String> {
        let again = self.told_ms.is_none_or(|at| now - at >= AGAIN_MS);
        if again {
            self.told_ms = Some(now);
        }
        let new = |h: &&Held| again || self.told.get(&h.foe) != Some(*h);
        let news = all.iter().filter(new).map(|h| {
            let foe = first(h.foe);
            Held { foe, ..*h }.write()
        });
        let news: Vec<_> = news.collect();
        self.told = all.iter().map(|h| (h.foe, *h)).collect();
        news.chunks(IN_ONE).map(|part| part.join(";")).collect()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_lit_hand_is_told_at_once_and_again_for_who_comes_later() {
        let mut hands = Hands::default();
        let calm = Held {
            foe: 7,
            arms: [Some(5806), None],
            lit: [false; 2],
        };
        let lit = Held {
            lit: [true, false],
            ..calm
        };
        let first = |id| id + 1;
        let there = |h: Held| Held { foe: 8, ..h };
        let told = hands.tell(&[calm], 0, first);
        assert_eq!(read(&told.concat()), [there(calm)]);
        assert!(hands.tell(&[calm], 100, first).is_empty(), "nada mudou");
        let told = hands.tell(&[lit], 200, first);
        assert_eq!(read(&told.concat()), [there(lit)]);
        let told = hands.tell(&[lit], AGAIN_MS, first);
        assert_eq!(read(&told.concat()), [there(lit)], "para quem chegou");
        let many: Vec<_> = (1..=60).map(|foe| Held { foe, ..lit }).collect();
        let told = hands.tell(&many, AGAIN_MS + 1, first);
        assert_eq!(
            told.iter().flat_map(|t| read(t)).count(),
            59,
            "o 7 já foi dito"
        );
        for bad in ["", "0 1 1", "7 1", "x - -", "7 1 2 3"] {
            assert!(read(bad).is_empty(), "{bad}");
        }
    }
}
