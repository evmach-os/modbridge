//! O que um personagem do jogo cumpre a pedido: ir a um lugar, seguir, atacar, encarar. Aqui se decide, a cada passo, para onde ele vai e quando
//! golpeia, e se desiste quem travou. Mover o corpo e golpear é de cada jogo.

use std::time::{Duration, Instant};

/// Sem chegar mais perto por este tempo, algo está no caminho.
const BLOCKED: Duration = Duration::from_secs(4);
/// Quanto conta como ter chegado mais perto, em metros.
const PROGRESS_M: f32 = 0.3;

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Goal {
    Point {
        to: [f32; 3],
        stop: f32,
    },
    Follow {
        whom: u32,
        near: f32,
        far: f32,
    },
    Attack {
        whom: u32,
    },
    /// Parado, virado para um lugar ou, acompanhando, para alguém.
    Stare {
        whom: Option<u32>,
        to: [f32; 3],
        until: Instant,
    },
}

/// O corpo a corpo deste jogo: de que distância um golpe pega, e de quanto em quanto tempo ele golpeia.
#[derive(Clone, Copy, Debug)]
pub struct Blows {
    pub reach_m: f32,
    pub every: Duration,
}

/// O que fazer agora.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Step {
    /// Para onde virar e, com `go`, andar.
    pub to: [f32; 3],
    pub go: bool,
    pub strike: bool,
}

#[derive(Debug)]
pub struct Errand {
    goal: Goal,
    /// O mais perto que já chegou, e quando.
    best: (f32, Instant),
    struck: Option<Instant>,
}

fn far(a: [f32; 3], b: [f32; 3]) -> f32 {
    (0..3).map(|i| (a[i] - b[i]).powi(2)).sum::<f32>().sqrt()
}

/// `None` = acabou: chegou, venceu, ou o alvo morreu ou saiu de perto.
fn aim(
    goal: Goal,
    at: [f32; 3],
    find: impl Fn(u32) -> Option<[f32; 3]>,
    reach_m: f32,
    now: Instant,
) -> Option<Step> {
    let flat = |to: [f32; 3]| (to[0] - at[0]).hypot(to[2] - at[2]);
    let step = |to, go, strike| Step { to, go, strike };
    match goal {
        Goal::Point { to, stop } => (flat(to) > stop).then_some(step(to, true, false)),
        Goal::Follow { whom, near, far } => {
            let to = find(whom)?;
            Some(step(to, flat(to) > far.min(near + 1.0), false))
        }
        Goal::Stare { whom, to, until } => {
            let to = whom.and_then(&find).unwrap_or(to);
            (now < until).then_some(step(to, false, false))
        }
        Goal::Attack { whom } => {
            let to = find(whom)?;
            let near = flat(to) <= reach_m;
            Some(step(to, !near, near))
        }
    }
}

impl Errand {
    pub fn new(goal: Goal, now: Instant) -> Self {
        Self {
            goal,
            best: (f32::MAX, now),
            struck: None,
        }
    }

    pub fn goal(&self) -> Goal {
        self.goal
    }

    /// Um passo, com ele em `at`. `find` = onde está cada um, se estiver vivo e por perto. `None` = acabou, ou desistiu: esqueça-o.
    pub fn step(
        &mut self,
        at: [f32; 3],
        find: impl Fn(u32) -> Option<[f32; 3]>,
        blows: Blows,
        now: Instant,
    ) -> Option<Step> {
        let mut step = aim(self.goal, at, find, blows.reach_m, now)?;
        let left = far(at, step.to);
        // O alvo é que se afastou: não é ele que travou.
        let fled = left > self.best.0 + PROGRESS_M && !matches!(self.goal, Goal::Point { .. });
        if !step.go || left < self.best.0 - PROGRESS_M || fled {
            self.best = (left, now);
        }
        if step.go && now - self.best.1 > BLOCKED {
            return None;
        }
        step.strike &= self.struck.is_none_or(|last| now - last > blows.every);
        if step.strike {
            self.struck = Some(now);
        }
        Some(step)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const HERE: [f32; 3] = [0.0; 3];
    const BLOWS: Blows = Blows {
        reach_m: 2.2,
        every: Duration::from_millis(2600),
    };

    #[test]
    fn a_goal_says_when_to_walk_and_when_to_strike() {
        let now = Instant::now();
        let find = |h| (h == 7).then_some([0.0, 0.0, 3.0]);
        let aim = |goal| aim(goal, HERE, find, BLOWS.reach_m, now);
        let to = |z, stop| Goal::Point {
            to: [0.0, 0.0, z],
            stop,
        };
        assert_eq!(aim(to(0.5, 1.0)), None);
        assert!(aim(to(5.0, 1.0)).unwrap().go);
        let follow = |near| Goal::Follow {
            whom: 7,
            near,
            far: near,
        };
        assert!(aim(follow(2.0)).unwrap().go);
        assert!(!aim(follow(3.5)).unwrap().go);
        let attack = aim(Goal::Attack { whom: 7 }).unwrap();
        assert!(attack.go && !attack.strike);
        let stare = |whom, until| Goal::Stare {
            whom,
            to: [1.0; 3],
            until,
        };
        assert_eq!(aim(stare(None, now)), None);
        let later = now + Duration::from_secs(3);
        assert_eq!(aim(stare(None, later)).unwrap().to, [1.0; 3]);
        assert_eq!(aim(stare(Some(7), later)).unwrap().to, [0.0, 0.0, 3.0]);
        assert_eq!(
            aim(Goal::Attack { whom: 8 }),
            None,
            "morreu ou saiu de perto"
        );
    }

    #[test]
    fn it_strikes_again_only_after_a_while() {
        let start = Instant::now();
        let mut e = Errand::new(Goal::Attack { whom: 7 }, start);
        let mut strikes = |ms| {
            let now = start + Duration::from_millis(ms);
            let step = e.step(HERE, |_| Some([0.0, 0.0, 2.0]), BLOWS, now);
            step.unwrap().strike
        };
        assert!(strikes(0));
        assert!(!strikes(2_600));
        assert!(strikes(2_601));
    }

    #[test]
    fn who_is_stuck_gives_up_but_not_who_chases() {
        let start = Instant::now();
        let after = |s| start + Duration::from_secs(s);
        let mut e = Errand::new(
            Goal::Point {
                to: [0.0, 0.0, 9.0],
                stop: 1.0,
            },
            start,
        );
        assert!(e.step(HERE, |_| None, BLOWS, after(0)).is_some());
        assert!(e.step(HERE, |_| None, BLOWS, after(4)).is_some());
        assert!(e.step(HERE, |_| None, BLOWS, after(5)).is_none());

        let mut e = Errand::new(Goal::Attack { whom: 7 }, start);
        for s in 0..20 {
            let there = [0.0, 0.0, 5.0 + s as f32];
            assert!(e.step(HERE, |_| Some(there), BLOWS, after(s)).is_some());
        }
    }
}
