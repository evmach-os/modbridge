//! Quem caiu e voltou fica de pé nos dois jogos: o corpo no jogo do outro não cai de novo, e o nome dele no HUD não fica como caído. A sala do
//! meio decide como a de verdade: todos caídos, voltam todos; um amigo descansou, voltam os caídos.

use std::collections::{BTreeSet, VecDeque};

use mb_shim::v1::coop_request::Action;
use mb_shim::v1::{CoopLife, CoopPuppetSpawn, CoopRespawn};

use crate::Someone;
use crate::arrive::Side;

const STEP_MS: i64 = 15;
const LATE_MS: i64 = 75;
/// A vida de cada um, repetida.
const LIFE_MS: i64 = 1_000;
const KEYS: [u32; 2] = [1 << 24, 2 << 24];

struct Pair {
    sides: [Side; 2],
    /// Para quem vai, quando chega e o quê.
    wire: VecDeque<(i64, usize, Action)>,
    dead: BTreeSet<usize>,
    now: i64,
}

impl Pair {
    /// Os dois já se veem. `slow` = quanto cada jogo demora para levantar o seu.
    fn new(slow: [i64; 2]) -> Self {
        let sides = std::array::from_fn(|i| {
            let me = Someone {
                at: [i as f32 * 3.0, 0.0, 0.0],
                ..Someone::default()
            };
            let mut side = Side::new(KEYS[i], me, "");
            side.game.slow_ms = slow[i];
            let friend = CoopPuppetSpawn {
                key: KEYS[1 - i],
                name: "amigo".into(),
                ..CoopPuppetSpawn::default()
            };
            side.ask(Action::PuppetSpawn(friend), 0);
            side
        });
        let mut pair = Self {
            sides,
            wire: VecDeque::new(),
            dead: BTreeSet::new(),
            now: 0,
        };
        pair.tell(None);
        pair.run(3_000);
        pair
    }

    /// Quem está morto agora, para os dois. `back` = quem pode voltar.
    fn tell(&mut self, back: Option<&BTreeSet<usize>>) {
        for to in 0..2 {
            let fallen = self.dead.iter().filter(|who| **who != to);
            let respawn = CoopRespawn {
                hold: true,
                release: back.is_some_and(|back| back.contains(&to)),
                place: "ponto".into(),
                fallen: fallen.map(|who| KEYS[*who]).collect(),
            };
            let at = self.now + LATE_MS;
            self.wire.push_back((at, to, Action::Respawn(respawn)));
        }
    }

    fn lets_back(&mut self) {
        let back = std::mem::take(&mut self.dead);
        self.tell(Some(&back));
    }

    fn die(&mut self, who: usize) {
        self.sides[who].game.me.health[0] = 0;
    }

    fn run(&mut self, ms: i64) {
        let end = self.now + ms;
        while self.now < end {
            self.now += STEP_MS;
            let now = self.now;
            while self.wire.front().is_some_and(|(at, ..)| *at <= now) {
                let (_, to, action) = self.wire.pop_front().expect("visto acima");
                self.sides[to].ask(action, now);
            }
            for (who, key) in KEYS.into_iter().enumerate() {
                let side = &mut self.sides[who];
                side.game.step(now);
                let all = side.game.all();
                let out = side.coop.tick(&mut side.game, &all, "aqui", now);
                let life = f64::from(side.game.me.health[0]);
                for e in out.events {
                    let changed = match e.r#type.as_str() {
                        "coop.fell" => self.dead.insert(who),
                        "coop.returned" => self.dead.remove(&who),
                        _ => false,
                    };
                    if changed {
                        self.tell(None);
                    }
                }
                if let Some(mut poses) = out.poses {
                    poses.peer = who as u32 + 1;
                    self.sides[1 - who].coop.incoming(&poses, now);
                }
                if now % LIFE_MS < STEP_MS {
                    let life = CoopLife {
                        key,
                        health: life,
                        max_health: 100.0,
                        ..CoopLife::default()
                    };
                    let told = (now + LATE_MS, 1 - who, Action::Life(life));
                    self.wire.push_back(told);
                }
            }
            if self.dead.len() == 2 {
                self.lets_back();
            }
        }
    }

    /// Os dois estão de pé, e cada um vê o outro de pé.
    #[track_caller]
    fn all_up(&mut self, when: &str) {
        for side in &mut self.sides {
            side.game.fell_ms = None;
        }
        self.run(3_000);
        for (i, side) in self.sides.iter().enumerate() {
            assert_eq!(side.game.me.health, [100, 100], "{when}: {i} de pé");
            assert_eq!(side.game.fell_ms, None, "{when}: no jogo de {i}");
            let seen: Vec<_> = side.coop.mates().iter().map(|m| m.life).collect();
            assert_eq!(seen, [1.0], "{when}: o HUD de {i}");
        }
    }
}

#[test]
fn the_host_falls_and_comes_back_with_the_friend_standing() {
    let mut p = Pair::new([400, 400]);
    for time in 0..3 {
        p.die(0);
        p.run(4_000);
        assert!(p.sides[1].game.fell_ms.is_some(), "o corpo dele cai lá");
        assert_eq!(p.sides[1].coop.mates()[0].life, 0.0);
        // A amiga descansou.
        p.lets_back();
        p.run(2_000);
        p.all_up(&format!("vez {time}"));
    }
}

#[test]
fn both_fall_and_come_back_whoever_rises_first() {
    for slow in [[200, 3_000], [3_000, 200], [500, 500]] {
        for apart in [0, 60, 5_000] {
            let mut p = Pair::new(slow);
            p.die(0);
            p.run(apart);
            p.die(1);
            p.run(6_000);
            p.all_up(&format!("{slow:?}, {apart} ms entre um e outro"));
        }
    }
}
