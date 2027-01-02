//! A vez de atacar. Cada inimigo leva um tempo para decidir o próximo golpe ([`FightRules::decides`]), e só alguns de cada categoria atacam a
//! mesma pessoa ao mesmo tempo ([`FightRules::crowd`]). O golpe, e a hora de começar depois que pode, são do jogo: aqui só se diz quem espera.

use std::collections::{HashMap, HashSet};
use std::time::Instant;

use crate::breed::Rank;
use crate::fight::FightRules;

/// Um inimigo que luta. Só os deste jogo: a cópia de um inimigo de outro faz o que ele faz lá.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Striker {
    pub id: u64,
    pub rank: Rank,
    /// De quem ele vai atrás.
    pub target: Option<u32>,
    /// Está no meio de um golpe.
    pub attacking: bool,
    pub enraged: bool,
}

/// O último golpe de cada um: ainda dura, e quando acabou.
#[derive(Default)]
pub struct Strikes(HashMap<u64, (bool, Instant)>);

impl Strikes {
    /// Quem ainda não pode começar um golpe. Quem já começou termina.
    pub fn step(&mut self, foes: &[Striker], rules: FightRules, now: Instant) -> HashSet<u64> {
        self.0.retain(|id, _| foes.iter().any(|f| f.id == *id));
        for foe in foes {
            let old = self.0.get(&foe.id).copied();
            if foe.attacking {
                self.0.insert(foe.id, (true, now));
            } else if let Some((true, _)) = old {
                self.0.insert(foe.id, (false, now));
            }
        }
        let thinks = |foe: &Striker| {
            let last = self.0.get(&foe.id).map(|(_, at)| *at);
            let time = rules.decides(foe.enraged);
            (last.zip(time)).is_some_and(|(at, time)| now.saturating_duration_since(at) < time)
        };
        let full = |foe: &Striker| {
            let Some(most) = rules.crowd(foe.rank).filter(|_| foe.target.is_some()) else {
                return false;
            };
            let same = |o: &&Striker| o.attacking && o.rank == foe.rank && o.target == foe.target;
            foes.iter().filter(same).count() >= most
        };
        let waits = foes.iter().filter(|f| !f.attacking);
        waits
            .filter(|f| thinks(f) || full(f))
            .map(|f| f.id)
            .collect()
    }
}

#[cfg(test)]
mod tests {
    use std::time::Duration;

    use super::*;
    use crate::fight::Target;

    fn rules(target: Target, hard: bool) -> FightRules {
        FightRules {
            target,
            hard,
            together: true,
            players: 2,
        }
    }

    fn foe(id: u64, rank: Rank, attacking: bool) -> Striker {
        Striker {
            id,
            rank,
            target: Some(1),
            attacking,
            enraged: false,
        }
    }

    #[test]
    fn a_blow_is_followed_by_a_moment_to_think() {
        let ours = rules(Target::Balanced, false);
        let (mut turns, now) = (Strikes::default(), Instant::now());
        let mut at = |ms, attacking| {
            let foes = [foe(9, Rank::Boss, attacking)];
            !(turns.step(&foes, ours, now + Duration::from_millis(ms))).is_empty()
        };
        assert!(!at(0, false), "o primeiro golpe não espera");
        assert!(!at(100, true) && !at(900, true));
        assert!(at(1_000, false) && at(1_700, false));
        assert!(!at(1_750, false));
    }

    #[test]
    fn only_some_of_each_rank_attack_the_same_person() {
        let waits = |rank, hard, attacking| {
            let mut all: Vec<_> = (0..attacking).map(|n| foe(n, rank, true)).collect();
            all.push(foe(99, rank, false));
            let rules = rules(Target::Balanced, hard);
            (Strikes::default().step(&all, rules, Instant::now())).contains(&99)
        };
        assert!(!waits(Rank::Weak, false, 3) && waits(Rank::Weak, false, 4));
        assert!(!waits(Rank::Common, false, 1) && waits(Rank::Common, false, 2));
        assert!(!waits(Rank::Common, true, 2) && waits(Rank::Common, true, 3));
        assert!(waits(Rank::Elite, false, 1));
        assert!(!waits(Rank::Boss, false, 5));
        let mut other = foe(99, Rank::Elite, false);
        other.target = Some(2);
        let all = [foe(1, Rank::Elite, true), other];
        let now = Instant::now();
        assert!((Strikes::default().step(&all, rules(Target::Balanced, false), now)).is_empty());
        // Nas outras mecânicas a vez é do jogo.
        let all = [foe(1, Rank::Elite, true), foe(2, Rank::Elite, false)];
        for target in [Target::Nearest, Target::Game] {
            assert!((Strikes::default().step(&all, rules(target, true), now)).is_empty());
        }
    }
}
