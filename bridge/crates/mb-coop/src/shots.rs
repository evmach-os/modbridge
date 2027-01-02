//! O tiro contado entre os jogos: quando a arma de quem joga disparou, e de quanto em quanto tempo um inimigo sente o golpe de um amigo.

use std::collections::HashMap;
use std::time::{Duration, Instant};

use crate::fight::REST;

/// A arma de quem joga: cada bala que sai é um tiro, mesmo com o gatilho preso.
#[derive(Default)]
pub struct Gun {
    hand: String,
    rounds: Option<i32>,
    /// Quadros atirando sem gastar bala: a munição é infinita.
    dry: u32,
}

/// Com o jogo atirando, a bala some da conta dentro deste tanto de quadros.
const COUNTED: u32 = 6;

impl Gun {
    /// Saiu um tiro neste quadro? Sem saber das balas, vale o que o jogo diz de quem atira.
    pub fn fired(&mut self, hand: &str, rounds: Option<i32>, shooting: bool) -> bool {
        let same = self.hand == hand;
        if !same {
            hand.clone_into(&mut self.hand);
        }
        let before = std::mem::replace(&mut self.rounds, rounds);
        match (before, rounds) {
            (Some(before), Some(now)) => {
                let spent = same && now < before;
                self.dry = if !shooting {
                    0
                } else if spent {
                    COUNTED + 1
                } else {
                    self.dry + 1
                };
                spent || self.dry == COUNTED
            }
            (_, None) => shooting,
            _ => false,
        }
    }
}

/// Quando cada um se assustou pela última vez.
#[derive(Default)]
pub struct Hurt(HashMap<u32, (Instant, Duration)>);

impl Hurt {
    /// `helps` = ele segura alguém, e o golpe é para soltar: esse vale sempre.
    pub fn may(&mut self, id: u32, helps: bool, now: Instant) -> bool {
        self.may_for(id, helps, REST, now)
    }

    /// O mesmo, com o descanso que a sala dá a este inimigo ([`crate::FightRules::rest`]).
    pub fn may_for(&mut self, id: u32, helps: bool, rest: Duration, now: Instant) -> bool {
        self.0.retain(|_, (at, rest)| now - *at < *rest);
        if !helps && self.0.contains_key(&id) {
            return false;
        }
        self.0.insert(id, (now, rest));
        true
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn every_bullet_is_a_shot() {
        let mut gun = Gun::default();
        assert!(!gun.fired("wp4000", Some(10), true), "acabou de sacar");
        assert!(gun.fired("wp4000", Some(9), true));
        assert!(!gun.fired("wp4000", Some(9), true), "a mesma bala");
        assert!(gun.fired("wp4000", Some(8), true), "gatilho preso");
        assert!(!gun.fired("wp4000", Some(18), false), "recarregou");
        assert!(!gun.fired("wp4100", Some(6), false), "trocou de arma");
        assert!(gun.fired("wp5400", None, true));
        let mut endless = Gun::default();
        let shots = (0..30).filter(|_| endless.fired("wp4000", Some(10), true));
        assert_eq!(shots.count(), 1, "munição infinita");
    }

    #[test]
    fn a_burst_does_not_hold_a_foe() {
        let (mut all, start) = (Hurt::default(), Instant::now());
        assert!(all.may(1, false, start));
        assert!(!all.may(1, false, start + REST / 2));
        assert!(all.may(1, true, start + REST / 2), "ele agarrou alguém");
        assert!(all.may(2, false, start + REST / 2), "o outro também sente");
        assert!(all.may(1, false, start + REST * 2));
        assert!(all.may_for(3, false, REST * 3, start));
        assert!(
            !all.may_for(3, false, REST * 3, start + REST * 2),
            "um chefe aguenta mais"
        );
    }
}
