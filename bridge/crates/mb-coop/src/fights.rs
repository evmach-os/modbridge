//! Quem está lutando, no jogo que não diz: quem perdeu vida há pouco, e a pessoa, se for ela ou alguém perto dela.

use std::collections::{HashMap, HashSet};
use std::time::{Duration, Instant};

/// Quanto dura uma luta depois do último golpe, e até onde ela é também a da pessoa.
const FIGHT: Duration = Duration::from_secs(8);
const FIGHT_M: f32 = 25.0;

#[derive(Clone, Copy, Debug)]
pub struct Fighter {
    pub id: u32,
    pub at: [f32; 3],
    pub health: i32,
    /// A luta dele também é a da pessoa: é ela, ou um inimigo.
    pub counts: bool,
}

#[derive(Debug, Default)]
pub struct Fights(HashMap<u32, (i32, Option<Instant>)>);

impl Fights {
    /// `all[0]` é a pessoa. Devolve, na mesma ordem, quem está lutando.
    pub fn see(&mut self, all: &[Fighter], now: Instant) -> Vec<bool> {
        let me = all.first().map(|f| f.at).unwrap_or_default();
        let far = |a: [f32; 3]| (0..3).map(|i| (a[i] - me[i]).powi(2)).sum::<f32>().sqrt();
        let mut close = false;
        let mut fighting: Vec<bool> = all
            .iter()
            .map(|f| {
                let (health, hurt) = self.0.entry(f.id).or_insert((f.health, None));
                if f.health < *health {
                    *hurt = Some(now);
                }
                *health = f.health;
                let fights = hurt.is_some_and(|at| now - at < FIGHT);
                close |= fights && f.counts && far(f.at) < FIGHT_M;
                fights
            })
            .collect();
        if let Some(me) = fighting.first_mut() {
            *me = close;
        }
        let here: HashSet<u32> = all.iter().map(|f| f.id).collect();
        self.0.retain(|id, _| here.contains(id));
        fighting
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn losing_health_is_a_fight_for_a_while() {
        let start = Instant::now();
        let one = |id, x, health, counts| Fighter {
            id,
            at: [x, 0.0, 0.0],
            health,
            counts,
        };
        let see = |f: &mut Fights, x, health, counts, now| {
            f.see(&[one(1, 0.0, 100, true), one(2, x, health, counts)], now)
        };
        let mut f = Fights::default();
        assert_eq!(see(&mut f, 3.0, 50, true, start), [false, false]);
        assert_eq!(see(&mut f, 3.0, 45, true, start), [true, true]);
        assert_eq!(see(&mut f, 30.0, 45, true, start), [false, true], "longe");
        assert_eq!(see(&mut f, 3.0, 45, false, start), [false, true], "amigo");
        assert_eq!(see(&mut f, 3.0, 45, true, start + FIGHT), [false, false]);
        // Quem saiu e voltou com menos vida não levou um golpe aqui.
        assert_eq!(f.see(&[one(1, 0.0, 100, true)], start), [false]);
        assert_eq!(see(&mut f, 3.0, 5, true, start), [false, false]);
    }
}
