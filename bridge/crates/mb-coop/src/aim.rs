//! De quem cada inimigo vai atrás, com várias pessoas na luta. Só o jogo de quem hospeda decide; os outros recebem o resultado.
//!
//! Cada pessoa ganha uma nota: perto vale mais; quem o feriu há pouco, também; e quem está na frente dele. Quem já é o alvo leva um pouco de
//! vantagem, para ele não ficar indo e voltando. Quem está se curando vale menos. E a atenção cansa: quanto mais tempo ele passa atrás da
//! mesma pessoa, menos ela vale, e quem está na luta e espera vale cada vez mais: a vez de todos chega. Os pesos são de cada jogo ([`Weights`]).

use std::collections::HashMap;
use std::time::{Duration, Instant};

/// Um golpe vale para quem golpeava até este tempo antes de o inimigo perder vida.
const STRUCK: Duration = Duration::from_millis(1_000);
/// Quem ganhou vida há menos do que isto está se curando.
const HEALING: Duration = Duration::from_millis(1_500);
/// Em quanto tempo um golpe levado passa a pesar a metade.
const FORGETS_S: f32 = 6.0;
/// Até onde a espera conta: quanto o cansaço fica abaixo de zero, e a que parte da velocidade dele.
const WAITS: f32 = -0.3;
const WAITS_SLOWLY: f32 = 0.25;
/// Uma leitura mais espaçada que isto não conta como tempo de luta: o jogo carregava.
const GAP_S: f32 = 1.0;

/// Quanto vale cada coisa. A referência é 1: a nota de quem está encostado nele, contra zero de quem está em `reach_m`.
#[derive(Clone, Copy, Debug)]
pub struct Weights {
    /// Além disto, a pessoa não é alvo.
    pub reach_m: f32,
    pub near: f32,
    /// Todo o dano recente veio dela.
    pub hurt: f32,
    /// Está bem na frente dele.
    pub front: f32,
    /// Já é o alvo.
    pub keep: f32,
    /// Está se curando: tira isto.
    pub healing: f32,
    /// Ele está cansado dela: tira isto.
    pub tired: f32,
    /// Em quanto tempo ele se cansa por inteiro, e descansa.
    pub tires_s: f32,
    /// Não troca de alvo antes disto, a não ser que o alvo caia ou se afaste demais.
    pub holds: Duration,
}

impl Weights {
    /// Um inimigo comum.
    pub const COMMON: Self = Self {
        reach_m: 30.0,
        near: 1.0,
        hurt: 0.6,
        front: 0.15,
        keep: 0.35,
        healing: 0.3,
        tired: 1.0,
        tires_s: 15.0,
        holds: Duration::from_secs(2),
    };
    /// Um chefe: a arena é grande, quem bate nele pesa mais, e ele fica mais tempo com cada um.
    pub const BOSS: Self = Self {
        reach_m: 60.0,
        hurt: 0.8,
        keep: 0.5,
        tired: 1.3,
        tires_s: 20.0,
        holds: Duration::from_secs(4),
        ..Self::COMMON
    };
}

/// Quem pode ser o alvo. Só entram os que estão de pé.
#[derive(Clone, Copy, Debug)]
pub struct Rival {
    pub id: u32,
    pub at: [f32; 3],
    pub health: i32,
    pub striking: bool,
}

#[derive(Clone, Copy, Debug)]
pub struct Hunter {
    pub id: u64,
    pub at: [f32; 3],
    /// Graus do contrato.
    pub yaw: f32,
    pub health: i32,
    pub weights: Weights,
}

#[derive(Default)]
struct Person {
    health: i32,
    struck: Option<Instant>,
    healed: Option<Instant>,
}

struct Mind {
    health: i32,
    target: Option<u32>,
    since: Instant,
    /// O dano recente de cada um, e quanto ele está cansado de cada um (até 1); abaixo de zero, há quanto tempo esse espera.
    hurt: HashMap<u32, f32>,
    tired: HashMap<u32, f32>,
}

#[derive(Default)]
pub struct Aims {
    people: HashMap<u32, Person>,
    minds: HashMap<u64, Mind>,
    seen: Option<Instant>,
}

fn apart(a: [f32; 3], b: [f32; 3]) -> f32 {
    (0..3).map(|i| (a[i] - b[i]).powi(2)).sum::<f32>().sqrt()
}

/// 1 = bem na frente dele, 0 = nas costas.
fn ahead(foe: &Hunter, at: [f32; 3]) -> f32 {
    let (sin, cos) = foe.yaw.to_radians().sin_cos();
    let to = [at[0] - foe.at[0], at[2] - foe.at[2]];
    let far = to[0].hypot(to[1]).max(0.01);
    ((to[1] * cos - to[0] * sin) / far + 1.0) / 2.0
}

impl Aims {
    /// O alvo de cada inimigo; quem não aparece na resposta não tem ninguém ao alcance.
    pub fn choose(&mut self, foes: &[Hunter], rivals: &[Rival], now: Instant) -> HashMap<u64, u32> {
        let since = |at: Instant| now.saturating_duration_since(at);
        let passed = self
            .seen
            .replace(now)
            .map_or(0.0, |at| since(at).as_secs_f32());
        let passed = if passed > GAP_S { 0.0 } else { passed };
        self.people
            .retain(|id, _| rivals.iter().any(|r| r.id == *id));
        self.minds.retain(|id, _| foes.iter().any(|f| f.id == *id));
        for r in rivals {
            let known = self.people.entry(r.id).or_insert(Person {
                health: r.health,
                ..Person::default()
            });
            if r.striking {
                known.struck = Some(now);
            }
            if r.health > known.health {
                known.healed = Some(now);
            }
            known.health = r.health;
        }
        let people = &self.people;
        let recent = |at: Option<Instant>, for_: Duration| at.is_some_and(|at| since(at) < for_);
        let mut aims = HashMap::new();
        for foe in foes {
            let w = foe.weights;
            let mind = self.minds.entry(foe.id).or_insert_with(|| Mind {
                health: foe.health,
                target: None,
                since: now,
                hurt: HashMap::new(),
                tired: HashMap::new(),
            });
            let fades = 0.5f32.powf(passed / FORGETS_S);
            mind.hurt.retain(|id, much| {
                *much *= fades;
                *much > 0.5 && people.contains_key(id)
            });
            let lost = mind.health - foe.health;
            mind.health = foe.health;
            if lost > 0 {
                // O jogo não diz quem bateu: foi quem golpeava, e o mais perto dele.
                let struck = |r: &&Rival| recent(people[&r.id].struck, STRUCK);
                let near = |r: &&Rival| apart(foe.at, r.at);
                let by = rivals.iter().filter(struck);
                if let Some(by) = by.min_by(|a, b| near(a).total_cmp(&near(b))) {
                    *mind.hurt.entry(by.id).or_default() += lost as f32;
                }
            }
            let step = passed / w.tires_s;
            for r in rivals {
                let tired = mind.tired.entry(r.id).or_default();
                *tired = if mind.target == Some(r.id) {
                    (tired.max(0.0) + step).min(1.0)
                } else if *tired > 0.0 {
                    (*tired - step).max(0.0)
                } else {
                    (*tired - step * WAITS_SLOWLY).max(WAITS)
                };
            }
            mind.tired.retain(|id, _| people.contains_key(id));
            let all: f32 = mind.hurt.values().sum();
            let score = |r: &Rival| {
                let far = apart(foe.at, r.at);
                let part = |of: &HashMap<u32, f32>| of.get(&r.id).copied().unwrap_or_default();
                let close = 1.0 - far / w.reach_m;
                // Quem espera longe da luta não é chamado para ela.
                let tired = part(&mind.tired);
                let tired = if tired < 0.0 {
                    tired * close.max(0.0)
                } else {
                    tired
                };
                let when = |yes: bool, much: f32| if yes { much } else { 0.0 };
                (far <= w.reach_m).then(|| {
                    w.near * close
                        + w.hurt * part(&mind.hurt) / all.max(1.0)
                        + w.front * ahead(foe, r.at)
                        + when(mind.target == Some(r.id), w.keep)
                        - when(recent(people[&r.id].healed, HEALING), w.healing)
                        - w.tired * tired
                })
            };
            let scored = rivals.iter().filter_map(|r| Some((score(r)?, r.id)));
            // Notas iguais: sempre o mesmo, em qualquer ordem de leitura.
            let best = scored.max_by(|a, b| a.0.total_cmp(&b.0).then(b.1.cmp(&a.1)));
            let old = mind.target.filter(|id| {
                let there = rivals.iter().find(|r| r.id == *id);
                there.is_some_and(|r| score(r).is_some()) && since(mind.since) < w.holds
            });
            let target = old.or(best.map(|(_, id)| id));
            if target != mind.target {
                (mind.target, mind.since) = (target, now);
            }
            if let Some(target) = target {
                aims.insert(foe.id, target);
            }
        }
        aims
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const FOE: u64 = 9;
    const STEP_MS: u64 = 50;

    fn rival(id: u32, x: f32, z: f32) -> Rival {
        Rival {
            id,
            at: [x, 0.0, z],
            health: 100,
            striking: false,
        }
    }

    fn foe(weights: Weights, health: i32) -> Hunter {
        Hunter {
            id: FOE,
            at: [0.0; 3],
            yaw: 0.0,
            health,
            weights,
        }
    }

    /// Dois minutos de luta. `at` diz onde cada um está e se golpeia; cada golpe tira vida. Devolve a parte do tempo de cada um e as trocas.
    fn fight(
        weights: Weights,
        people: u32,
        at: impl Fn(u32, f32) -> ([f32; 2], bool),
    ) -> (Vec<f32>, usize) {
        let (mut aims, begin) = (Aims::default(), Instant::now());
        let (mut health, mut last, mut turns) = (1_000_000, None, 0);
        let mut time = vec![0.0; people as usize];
        let steps = 120_000 / STEP_MS;
        for i in 0..steps {
            let s = (i * STEP_MS) as f32 / 1000.0;
            let mut all = Vec::new();
            for id in 0..people {
                let ([x, z], striking) = at(id, s);
                all.push(Rival {
                    striking,
                    ..rival(id, x, z)
                });
                // Cada golpe tira vida uma vez por segundo.
                if striking && i % 20 == u64::from(id) {
                    health -= 100;
                }
            }
            let now = begin + Duration::from_millis(i * STEP_MS);
            let target = aims.choose(&[foe(weights, health)], &all, now)[&FOE];
            time[target as usize] += 1.0 / steps as f32;
            turns += usize::from(last.is_some_and(|l| l != target));
            last = Some(target);
        }
        (time, turns)
    }

    /// Em volta dele, a esta distância, cada um no seu lado e girando devagar.
    fn round(id: u32, of: u32, s: f32, far: f32) -> [f32; 2] {
        let turn = id as f32 / of as f32 * std::f32::consts::TAU + s * 0.3;
        [turn.sin() * far, turn.cos() * far]
    }

    #[test]
    fn everyone_in_the_fight_gets_a_turn_and_the_target_does_not_flicker() {
        for weights in [Weights::COMMON, Weights::BOSS] {
            for people in 2..=4 {
                // Todos batem; e depois, só um deles.
                for only in [false, true] {
                    let (time, turns) = fight(weights, people, |id, s| {
                        let far = 2.0 + (s * 1.7 + id as f32).sin().abs() * 3.0;
                        (round(id, people, s, far), !only || id == 0)
                    });
                    let fair = 1.0 / people as f32;
                    let what = format!("{people} pessoas, só um bate: {only}: {time:?}, {turns}");
                    assert!(time.iter().all(|t| *t > fair * 0.5), "ignorado: {what}");
                    assert!(time.iter().all(|t| *t < 0.8), "perseguido: {what}");
                    let most = 120.0 / weights.holds.as_secs_f32();
                    assert!((turns as f32) < most * 0.75, "oscila: {what}");
                    if only {
                        let more = time[1..].iter().all(|t| time[0] > *t);
                        assert!(more, "quem bate recebe mais atenção: {what}");
                    }
                }
            }
        }
    }

    #[test]
    fn who_is_far_and_does_nothing_is_left_alone_while_another_fights() {
        let (time, _) = fight(Weights::COMMON, 2, |id, _| match id {
            0 => ([0.0, 2.0], true),
            _ => ([25.0, 0.0], false),
        });
        assert!(time[0] > 0.95, "{time:?}");
    }

    #[test]
    fn the_target_changes_at_once_when_it_falls_or_leaves() {
        let (mut aims, now) = (Aims::default(), Instant::now());
        let mut aim = |all: &[Rival], ms| {
            let now = now + Duration::from_millis(ms);
            let all = aims.choose(&[foe(Weights::COMMON, 100)], all, now);
            all.get(&FOE).copied()
        };
        let (near, other) = (rival(1, 0.0, 2.0), rival(2, 0.0, 9.0));
        assert_eq!(aim(&[other, near], 0), Some(1));
        // Encostou mais que o alvo: ainda não troca.
        assert_eq!(aim(&[near, rival(2, 0.0, 1.0)], 500), Some(1));
        assert_eq!(aim(&[other], 600), Some(2), "o primeiro caiu");
        assert_eq!(aim(&[near, rival(2, 0.0, 40.0)], 700), Some(1), "saiu");
        assert_eq!(aim(&[rival(1, 0.0, 90.0)], 800), None);
        assert_eq!(aim(&[], 900), None);
    }

    #[test]
    fn a_blow_belongs_to_who_was_striking_and_healing_is_spared() {
        let begin = Instant::now();
        let at = |ms| begin + Duration::from_millis(ms);
        let (one, two) = (rival(1, 3.0, 0.0), rival(2, -3.1, 0.0));
        let strikes = Rival {
            striking: true,
            ..two
        };
        let mut aims = Aims::default();
        let common = |health| [foe(Weights::COMMON, health)];
        assert_eq!(aims.choose(&common(100), &[one, two], at(0))[&FOE], 1);
        aims.choose(&common(100), &[one, strikes], at(900));
        aims.choose(&common(80), &[one, two], at(1_800));
        assert_eq!(aims.choose(&common(80), &[one, two], at(2_100))[&FOE], 2);

        // Sem golpe nenhum, os dois à mesma distância: quem se cura fica por último.
        let mut aims = Aims::default();
        let hurt = Rival { health: 50, ..one };
        aims.choose(&[], &[hurt, two], at(0));
        assert_eq!(aims.choose(&common(100), &[one, two], at(100))[&FOE], 2);
    }

    #[test]
    fn it_looks_at_who_is_in_front() {
        let now = Instant::now();
        let all = [rival(1, 0.0, -3.0), rival(2, 0.0, 3.0)];
        let turned = |yaw| {
            let foe = Hunter {
                yaw,
                ..foe(Weights::COMMON, 100)
            };
            Aims::default().choose(&[foe], &all, now)[&FOE]
        };
        assert_eq!((turned(0.0), turned(180.0)), (2, 1));
        // 90 graus do contrato olha para -x.
        let sides = [rival(1, 3.0, 0.0), rival(2, -3.0, 0.0)];
        let foe = Hunter {
            yaw: 90.0,
            ..foe(Weights::COMMON, 100)
        };
        assert_eq!(Aims::default().choose(&[foe], &sides, now)[&FOE], 2);
    }
}
