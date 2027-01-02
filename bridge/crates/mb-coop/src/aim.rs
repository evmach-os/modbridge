//! De quem cada inimigo vai atrás, com várias pessoas na luta. Só o jogo de quem hospeda decide; os outros recebem o resultado.
//!
//! Cada pessoa ganha uma nota: perto vale mais; quem o feriu há pouco, também; e quem está na frente dele. Quem já é o alvo leva um pouco de
//! vantagem, para ele não ficar indo e voltando. Quem está se curando vale menos. E a atenção cansa: quanto mais tempo ele passa atrás da
//! mesma pessoa, menos ela vale, e quem está na luta e espera vale cada vez mais: a vez de todos chega. Os pesos são de cada jogo ([`Weights`]), com perfis prontos.
//!
//! Com [`Aims::choose_noticed`], só é alvo quem ele viu ([`crate::Senses`]) ou quem o feriu há pouco.

use std::collections::HashMap;
use std::time::{Duration, Instant};

use crate::{FightRules, Target};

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
pub(crate) const GAP_S: f32 = 1.0;
/// Na mecânica simples: quem está esta distância mais perto, por este tempo, vira o alvo, se ele já está há tanto com o atual.
const NEARER_M: f32 = 2.0;
const NEARER_FOR: Duration = Duration::from_secs(1);
const STAYS: Duration = Duration::from_secs(3);
/// Sem ninguém a esta distância, a pessoa está sozinha.
const ALONE_M: f32 = 10.0;

/// Quanto vale cada coisa. A referência é 1: a nota de quem está encostado nele, contra zero de quem está em `reach_m`.
#[derive(Clone, Copy, Debug)]
pub struct Weights {
    /// Além disto, a pessoa não é alvo, a não ser de quem persegue.
    pub reach_m: f32,
    /// Persegue a qualquer distância quem ele sabe onde está.
    pub chases: bool,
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
    /// Foi a primeira que ele viu.
    pub first: f32,
    /// Ele a está vendo agora.
    pub sight: f32,
    /// A armadura dela, de 0 a 1.
    pub armour: f32,
    /// Perdeu toda a vida que já teve.
    pub weak: f32,
    /// Está longe dos amigos.
    pub alone: f32,
    /// Está em cima do lugar onde ele começou.
    pub post: f32,
}

impl Weights {
    /// Um inimigo comum.
    pub const COMMON: Self = Self {
        reach_m: 30.0,
        chases: false,
        near: 1.0,
        hurt: 0.6,
        front: 0.15,
        keep: 0.35,
        healing: 0.3,
        tired: 1.0,
        tires_s: 15.0,
        holds: Duration::from_secs(2),
        first: 0.2,
        sight: 0.3,
        armour: 0.15,
        weak: 0.0,
        alone: 0.0,
        post: 0.0,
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
    /// Não desiste por causa da distância, e fica mais tempo com cada um. Com [`crate::Nature::CHASER`].
    pub const CHASER: Self = Self {
        chases: true,
        hurt: 0.8,
        keep: 0.5,
        holds: Duration::from_secs(4),
        ..Self::COMMON
    };
    /// Vai atrás de quem bate mais nele.
    pub const BRUTE: Self = Self {
        near: 0.6,
        hurt: 1.5,
        armour: 0.3,
        ..Self::COMMON
    };
    /// Vai atrás de quem está ferido ou sozinho.
    pub const STALKER: Self = Self {
        near: 0.5,
        hurt: 0.3,
        armour: -0.2,
        healing: 0.0,
        weak: 0.8,
        alone: 0.5,
        ..Self::COMMON
    };
    /// Atira em quem está longe e à vista.
    pub const SHOOTER: Self = Self {
        reach_m: 50.0,
        near: -0.5,
        sight: 1.0,
        ..Self::COMMON
    };
    /// Cuida de um lugar: vai atrás de quem entrou nele.
    pub const GUARD: Self = Self {
        near: 0.4,
        post: 1.2,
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
    /// Está no meio de um golpe: não troca de alvo.
    pub striking: bool,
    pub weights: Weights,
}

/// Como ele percebe uma pessoa que viu ([`crate::Senses::notice`]).
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Notice {
    pub in_sight: bool,
    /// Foi a primeira que ele viu, das que ainda lembra.
    pub first: bool,
}

#[derive(Default)]
struct Person {
    health: i32,
    /// A maior vida que já teve aqui.
    most: i32,
    struck: Option<Instant>,
    healed: Option<Instant>,
}

struct Mind {
    /// Onde ele estava quando apareceu.
    post: [f32; 3],
    health: i32,
    target: Option<u32>,
    since: Instant,
    /// Quem está mais perto que o alvo, e desde quando.
    nearer: Option<(u32, Instant)>,
    /// O dano recente de cada um, e quanto ele está cansado de cada um (até 1); abaixo de zero, há quanto tempo esse espera.
    hurt: HashMap<u32, f32>,
    tired: HashMap<u32, f32>,
}

#[derive(Default)]
pub struct Aims {
    people: HashMap<u32, Person>,
    minds: HashMap<u64, Mind>,
    seen: Option<Instant>,
    rules: FightRules,
}

/// A escolha da mecânica simples: o mais perto, sem ficar trocando. `far` = a distância de quem ele pode atacar; `crowd` = quantos inimigos
/// já estão com a pessoa, para o grupo se dividir quando dois estão quase à mesma distância.
fn nearest(
    mind: &mut Mind,
    striking: bool,
    far: &[(u32, f32)],
    crowd: impl Fn(u32) -> usize,
    now: Instant,
) -> Option<u32> {
    let least = |all: &[(u32, f32)]| all.iter().map(|(_, m)| *m).min_by(f32::total_cmp);
    let pick = |all: &[(u32, f32)]| {
        let close = least(all)? + NEARER_M;
        let even = all.iter().filter(|(_, m)| *m < close);
        even.min_by(|a, b| {
            let by = crowd(a.0).cmp(&crowd(b.0));
            by.then(a.1.total_cmp(&b.1)).then(a.0.cmp(&b.0))
        })
        .map(|(id, _)| *id)
    };
    let passed = |at: Instant| now.saturating_duration_since(at);
    let Some(&(target, mine)) = far.iter().find(|(id, _)| Some(*id) == mind.target) else {
        mind.nearer = None;
        return pick(far);
    };
    let better: Vec<_> = (far.iter().copied())
        .filter(|(_, m)| m + NEARER_M <= mine)
        .collect();
    let known = mind
        .nearer
        .filter(|(id, _)| better.iter().any(|b| b.0 == *id));
    mind.nearer = known.or_else(|| Some((pick(&better)?, now)));
    let waited = mind.nearer.filter(|(_, at)| passed(*at) >= NEARER_FOR);
    match waited {
        Some((id, _)) if !striking && passed(mind.since) >= STAYS => {
            mind.nearer = None;
            Some(id)
        }
        _ => Some(target),
    }
}

pub(crate) fn apart(a: [f32; 3], b: [f32; 3]) -> f32 {
    (0..3).map(|i| (a[i] - b[i]).powi(2)).sum::<f32>().sqrt()
}

/// 1 = bem na frente dele, 0 = nas costas.
pub(crate) fn ahead(from: [f32; 3], yaw: f32, at: [f32; 3]) -> f32 {
    let (sin, cos) = yaw.to_radians().sin_cos();
    let to = [at[0] - from[0], at[2] - from[2]];
    let far = to[0].hypot(to[1]).max(0.01);
    ((to[1] * cos - to[0] * sin) / far + 1.0) / 2.0
}

impl Aims {
    /// O que a sala escolheu ([`crate::Coop::fight`]). Chame antes de cada escolha.
    pub fn obey(&mut self, rules: FightRules) {
        self.rules = rules;
    }

    /// Todos sabem de todos.
    #[cfg(test)]
    pub fn choose(&mut self, foes: &[Hunter], rivals: &[Rival], now: Instant) -> HashMap<u64, u32> {
        self.choose_noticed(foes, rivals, |_, _| Some(Notice::default()), |_| 0.0, now)
    }

    /// O alvo de cada inimigo; quem não aparece na resposta não tem ninguém ao alcance. `noticed` diz o que o inimigo sabe da pessoa, e vazio é quem ele não viu; `armour`, a armadura dela, de 0 a
    /// 1. Quem o feriu há pouco é alvo mesmo sem ser visto.
    pub fn choose_noticed(
        &mut self,
        foes: &[Hunter],
        rivals: &[Rival],
        noticed: impl Fn(u64, u32) -> Option<Notice>,
        armour: impl Fn(u32) -> f32,
        now: Instant,
    ) -> HashMap<u64, u32> {
        if self.rules.target == Target::Game {
            (self.people, self.minds) = Default::default();
            return HashMap::new();
        }
        let rules = self.rules;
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
            known.most = known.most.max(r.health);
        }
        let people = &self.people;
        let recent = |at: Option<Instant>, for_: Duration| at.is_some_and(|at| since(at) < for_);
        let mut aims = HashMap::new();
        let mut crowds: HashMap<u32, usize> = HashMap::new();
        for target in self.minds.values().filter_map(|m| m.target) {
            *crowds.entry(target).or_default() += 1;
        }
        for foe in foes {
            let w = rules.weights(foe.weights);
            let mind = self.minds.entry(foe.id).or_insert_with(|| Mind {
                post: foe.at,
                health: foe.health,
                target: None,
                since: now,
                nearer: None,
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
            if rules.target == Target::Nearest {
                let far: Vec<_> = (rivals.iter())
                    .map(|r| (r.id, apart(foe.at, r.at)))
                    .filter(|(id, m)| {
                        let knows = || noticed(foe.id, *id).is_some();
                        (*m <= w.reach_m || w.chases) && (mind.hurt.contains_key(id) || knows())
                    })
                    .collect();
                let crowd = |id| crowds.get(&id).copied().unwrap_or_default();
                let target = nearest(mind, foe.striking, &far, crowd, now);
                if target != mind.target {
                    if let Some(old) = mind.target.and_then(|id| crowds.get_mut(&id)) {
                        *old = old.saturating_sub(1);
                    }
                    if let Some(new) = target {
                        *crowds.entry(new).or_default() += 1;
                    }
                    (mind.target, mind.since) = (target, now);
                }
                aims.extend(target.map(|t| (foe.id, t)));
                continue;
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
                let close = (1.0 - far / w.reach_m).max(-1.0);
                // Quem espera longe da luta não é chamado para ela.
                let tired = part(&mind.tired);
                let tired = if tired < 0.0 {
                    tired * close.max(0.0)
                } else {
                    tired
                };
                let when = |yes: bool, much: f32| if yes { much } else { 0.0 };
                let notice = noticed(foe.id, r.id);
                let notice = notice.or((part(&mind.hurt) > 0.0).then(Notice::default))?;
                let known = &people[&r.id];
                let lost = 1.0 - r.health as f32 / known.most.max(1) as f32;
                let mut others = rivals.iter().filter(|o| o.id != r.id);
                let alone = rivals.len() > 1 && others.all(|o| apart(o.at, r.at) > ALONE_M);
                let inside = (1.0 - apart(mind.post, r.at) / w.reach_m).max(0.0);
                (far <= w.reach_m || w.chases).then(|| {
                    w.near * close
                        + w.hurt * part(&mind.hurt) / all.max(1.0)
                        + w.front * ahead(foe.at, foe.yaw, r.at)
                        + when(notice.first, w.first)
                        + when(notice.in_sight, w.sight)
                        + w.armour * armour(r.id).clamp(0.0, 1.0)
                        + w.weak * lost.clamp(0.0, 1.0)
                        + when(alone, w.alone)
                        + w.post * inside
                        + when(mind.target == Some(r.id), w.keep)
                        - when(recent(known.healed, HEALING), w.healing)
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
            striking: false,
            weights,
        }
    }

    /// Cada passo leva 100 ms. Devolve o alvo depois de `ms`.
    fn simple(aims: &mut Aims, clock: &mut Instant, ms: u64, foe: Hunter, all: &[Rival]) -> u32 {
        aims.obey(FightRules {
            target: Target::Nearest,
            together: true,
            hard: false,
            players: 2,
        });
        let mut last = 0;
        for _ in 0..ms / 100 {
            *clock += Duration::from_millis(100);
            last = aims.choose(&[foe], all, *clock)[&foe.id];
        }
        last
    }

    #[test]
    fn simple_goes_to_the_nearest_without_flickering() {
        let (mut aims, mut clock) = (Aims::default(), Instant::now());
        let foe = foe(Weights::BOSS, 100);
        let strikes = Hunter {
            striking: true,
            ..foe
        };
        let two = |a, b| [rival(1, 0.0, a), rival(2, 0.0, b)];
        let mut go = |ms, foe, all: &[Rival]| simple(&mut aims, &mut clock, ms, foe, all);
        assert_eq!(go(5_000, foe, &two(5.0, 9.0)), 1);
        assert_eq!(go(9_000, foe, &two(5.0, 3.5)), 1, "menos de 2 m de folga");
        assert_eq!(go(800, foe, &two(5.0, 1.0)), 1, "ainda não faz 1 s");
        assert_eq!(go(500, foe, &two(5.0, 9.0)), 1, "afastou: recomeça");
        assert_eq!(go(4_000, strikes, &two(5.0, 1.0)), 1, "no meio do golpe");
        assert_eq!(go(100, foe, &two(5.0, 1.0)), 2);
        assert_eq!(go(2_500, foe, &two(1.0, 5.0)), 2, "está há menos de 3 s");
        assert_eq!(go(1_000, foe, &two(1.0, 5.0)), 1);
        assert_eq!(go(100, strikes, &[rival(2, 0.0, 5.0)]), 2, "o alvo caiu");
    }

    #[test]
    fn simple_splits_the_group_between_two_side_by_side_and_only_sees_who_it_noticed() {
        let mut aims = Aims::default();
        aims.obey(FightRules {
            target: Target::Nearest,
            together: true,
            hard: false,
            players: 2,
        });
        let foes: Vec<_> = (0..6)
            .map(|id| Hunter {
                id,
                ..foe(Weights::COMMON, 100)
            })
            .collect();
        let all = [rival(1, 0.0, 5.0), rival(2, 0.0, 6.0)];
        let now = Instant::now();
        let chosen = aims.choose(&foes, &all, now);
        assert_eq!(chosen.values().filter(|t| **t == 1).count(), 3);
        let mut aims = Aims {
            rules: aims.rules,
            ..Aims::default()
        };
        let saw = |_, person| (person == 2).then(Notice::default);
        let chosen = aims.choose_noticed(&foes, &all, saw, |_| 0.0, now);
        assert!(chosen.values().all(|t| *t == 2));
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
    fn who_was_not_seen_is_no_target_until_it_strikes() {
        let (mut aims, begin) = (Aims::default(), Instant::now());
        let (hidden, seen) = (rival(1, 0.0, 2.0), rival(2, 0.0, 8.0));
        let mut aim = |hidden, health, people: u32, ms| {
            let foes = [foe(Weights::COMMON, health)];
            let sees = |_, id| (id == 2 && people == 2).then(Notice::default);
            let now = begin + Duration::from_millis(ms);
            let all = aims.choose_noticed(&foes, &[hidden, seen], sees, |_| 0.0, now);
            all.get(&FOE).copied()
        };
        assert_eq!(aim(hidden, 100, 0, 0), None, "não viu ninguém");
        assert_eq!(
            aim(hidden, 100, 2, 100),
            Some(2),
            "o escondido está mais perto"
        );
        let strikes = Rival {
            striking: true,
            ..hidden
        };
        assert_eq!(aim(strikes, 60, 2, 2_500), Some(1), "apareceu ao golpear");
    }

    /// Duas pessoas, uma escolha só, sem nada antes.
    fn first_pick(w: Weights, all: [Rival; 2], most: i32, armour: [f32; 2]) -> u32 {
        let (mut aims, now) = (Aims::default(), Instant::now());
        aims.choose(&[], &all.map(|r| Rival { health: most, ..r }), now);
        let sees = |_, _| {
            Some(Notice {
                in_sight: true,
                first: false,
            })
        };
        let armour = |id: u32| armour[id as usize - 1];
        aims.choose_noticed(&[foe(w, 100)], &all, sees, armour, now)[&FOE]
    }

    #[test]
    fn each_kind_of_foe_prefers_someone_else() {
        let (near, far) = (rival(1, 0.0, 4.0), rival(2, 0.0, 15.0));
        let bare = [0.0; 2];
        assert_eq!(first_pick(Weights::COMMON, [near, far], 100, bare), 1);
        assert_eq!(first_pick(Weights::SHOOTER, [near, far], 100, bare), 2);
        let wounded = Rival { health: 20, ..far };
        assert_eq!(first_pick(Weights::COMMON, [near, wounded], 100, bare), 1);
        assert_eq!(first_pick(Weights::STALKER, [near, wounded], 100, bare), 2);
        // Lado a lado, a armadura decide: chama o comum e afasta o caçador.
        let pair = [rival(1, 3.0, 0.0), rival(2, -3.0, 0.0)];
        assert_eq!(first_pick(Weights::COMMON, pair, 100, [0.0, 1.0]), 2);
        assert_eq!(first_pick(Weights::STALKER, pair, 100, [0.0, 1.0]), 1);
    }

    #[test]
    fn a_chaser_follows_from_afar_and_a_common_foe_does_not() {
        let (now, far) = (Instant::now(), [rival(1, 0.0, 90.0), rival(2, 0.0, 200.0)]);
        let pick = |w| {
            let all = Aims::default().choose(&[foe(w, 100)], &far, now);
            all.get(&FOE).copied()
        };
        assert_eq!(pick(Weights::COMMON), None);
        assert!(pick(Weights::CHASER).is_some());
    }

    #[test]
    fn the_room_chooses_the_rule() {
        let begin = Instant::now();
        let with = |target| {
            let mut aims = Aims::default();
            aims.obey(FightRules {
                target,
                ..FightRules::default()
            });
            // O de trás bate sem parar; o da frente só está mais perto.
            let all = [
                rival(1, 0.0, 4.0),
                Rival {
                    striking: true,
                    ..rival(2, 0.0, 7.0)
                },
            ];
            let mut last = None;
            let mut turns = 0;
            for i in 0..1_200 {
                let now = begin + Duration::from_millis(i * STEP_MS);
                let foes = [foe(Weights::COMMON, 100_000 - i as i32 * 10)];
                let new = aims.choose(&foes, &all, now).get(&FOE).copied();
                turns += usize::from(new != last && last.is_some());
                last = new;
            }
            (last, turns)
        };
        assert_eq!(with(Target::Nearest), (Some(1), 0));
        assert!(with(Target::Balanced).1 > 1, "os dois têm a sua vez");
        assert_eq!(with(Target::Game), (None, 0), "quem escolhe é o jogo");
    }

    #[test]
    fn a_guard_cares_for_his_place() {
        let pick = |w: Weights| {
            let (mut aims, now) = (Aims::default(), Instant::now());
            aims.choose(&[foe(w, 100)], &[], now);
            // Ele se afastou 12 m: um está no lugar dele, e o outro, um pouco mais perto de onde ele foi parar.
            let away = Hunter {
                at: [12.0, 0.0, 0.0],
                ..foe(w, 100)
            };
            let all = [rival(1, 0.0, 0.0), rival(2, 22.0, 0.0)];
            aims.choose(&[away], &all, now)[&FOE]
        };
        assert_eq!((pick(Weights::COMMON), pick(Weights::GUARD)), (2, 1));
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
