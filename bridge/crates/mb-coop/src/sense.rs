//! O que cada inimigo sabe de cada pessoa: não notou, desconfia ou viu. Um amigo pode ser descoberto e o outro continuar escondido.
//!
//! Ver leva tempo, e mais de longe ou com a pessoa agachada. Barulho e aviso de outro inimigo só fazem desconfiar de um lugar: ninguém vira
//! alvo sem ser visto. Ninguém reage na hora ([`Nature::reacts`]), e quem chega agachado pelas costas só é sentido por quem fareja. Quem some da vista é procurado onde estava, e depois esquecido. A escolha do alvo é de [`crate::Aims::choose_noticed`].

use std::collections::{HashMap, HashSet};
use std::time::{Duration, Instant};

use crate::Knows;
use crate::aim::{GAP_S, Notice, ahead, apart};
use crate::fight::REACTS;

/// A partir daqui ele desconfia.
const SUSPECTS: f32 = 0.3;
/// Quanto um barulho ou um aviso faz desconfiar.
const ALARMED: f32 = 0.8;
/// Até onde se ouvem os passos de quem anda agachado, anda e corre, e a partir de que velocidade se corre, em m/s.
const STEPS_M: [f32; 3] = [1.0, 4.0, 10.0];
const RUNS: f32 = 3.5;
/// Devagar demais para fazer barulho; e depressa demais para ser andando: foi levado, ou está num veículo.
const STILL: f32 = 0.3;
const CARRIED: f32 = 12.0;
/// De quanto em quanto tempo os passos são ouvidos.
const STEPS_EVERY: Duration = Duration::from_millis(250);
/// Até onde se ouve um tiro.
const SHOT_M: f32 = 30.0;
/// Distraído, ele não enxerga tão longe quanto quem já está na luta.
const CALM_M: f32 = 15.0;
/// Agachada, a pessoa é vista até esta parte da distância, e na mesma proporção mais devagar.
const CROUCHED: f32 = 0.5;
/// No limite da vista ele leva isto a mais, em vezes, para notar.
const FAR_SLOWER: f32 = 3.0;

/// Como um inimigo percebe as coisas. Cada jogo pode dar os seus.
#[derive(Clone, Copy, Debug)]
pub struct Nature {
    pub sees_m: f32,
    /// Graus para cada lado da frente dele.
    pub wide: f32,
    /// Mais perto que isto ele nota até pelas costas quem está de pé.
    pub feels_m: f32,
    /// E mais perto que isto, pelo cheiro ou pelo tato, também quem está agachado.
    pub smells_m: f32,
    /// Quanto ele ouve: 1 = o comum, 0 = surdo.
    pub hears: f32,
    /// Quanto leva para reagir ao que viu ou ouviu.
    pub reacts: Duration,
    /// Em quanto tempo nota quem está de pé e perto.
    pub quick_s: f32,
    /// Em quanto tempo esquece quem sumiu da vista.
    pub forgets: Duration,
    /// Até onde avisa os outros de quem viu. Zero = não avisa.
    pub tells_m: f32,
    /// Por quanto tempo procura quem perdeu de vista ([`crate::Moods`]).
    pub seeks: Duration,
    /// Não desiste: a busca vai aos poucos para o lado da pessoa.
    pub chases: bool,
    /// Foge com menos que esta parte da vida. Zero = nunca.
    pub flees_below: f32,
    /// Fica enfurecido, uma vez, quando a vida está no fim.
    pub rages: bool,
}

impl Nature {
    pub const COMMON: Self = Self {
        sees_m: 25.0,
        wide: 60.0,
        feels_m: 1.5,
        smells_m: 0.0,
        hears: 1.0,
        reacts: REACTS,
        quick_s: 0.5,
        forgets: Duration::from_secs(12),
        tells_m: 5.0,
        seeks: Duration::from_secs(30),
        chases: false,
        flees_below: 0.0,
        rages: false,
    };
    /// A de quem ainda não achou ninguém. Um chefe enxerga sempre igual.
    #[must_use]
    pub fn calm(self, boss: bool) -> Self {
        let far = if boss { f32::MAX } else { CALM_M };
        Self {
            sees_m: self.sees_m.min(far),
            ..self
        }
    }

    /// Pode perder a pessoa de vista, mas nunca deixa de procurar. Com [`crate::Weights::CHASER`].
    pub const CHASER: Self = Self {
        sees_m: 40.0,
        hears: 1.5,
        smells_m: 3.0,
        seeks: Duration::MAX,
        chases: true,
        ..Self::COMMON
    };
    /// Um chefe vê a arena toda, só para a frente, e não abandona a luta.
    pub const BOSS: Self = Self {
        sees_m: 60.0,
        smells_m: 3.0,
        quick_s: 0.1,
        forgets: Duration::from_secs(120),
        ..Self::COMMON
    };
}

#[derive(Clone, Copy, Debug)]
pub struct Watcher {
    pub id: u64,
    pub at: [f32; 3],
    /// Graus do contrato.
    pub yaw: f32,
    pub nature: Nature,
}

/// Quem pode ser notado. Só entram os que estão de pé.
#[derive(Clone, Copy, Debug)]
pub struct Walker {
    pub id: u32,
    pub at: [f32; 3],
    pub crouched: bool,
}

/// Um tiro, uma coisa que quebrou: ouvido por quem está a até `reach_m`.
#[derive(Clone, Copy, Debug)]
pub struct Noise {
    pub by: u32,
    pub at: [f32; 3],
    pub reach_m: f32,
}

impl Noise {
    #[must_use]
    pub fn shot(by: u32, at: [f32; 3]) -> Self {
        let reach_m = SHOT_M;
        Self { by, at, reach_m }
    }

    /// Os passos de alguém a esta velocidade, em m/s. Vazio = não se ouve.
    #[must_use]
    pub fn steps(by: u32, at: [f32; 3], speed: f32, crouched: bool) -> Option<Self> {
        let reach_m = match crouched {
            _ if !(STILL..CARRIED).contains(&speed) => return None,
            true => STEPS_M[0],
            false if speed < RUNS => STEPS_M[1],
            false => STEPS_M[2],
        };
        Some(Self { by, at, reach_m })
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Feels {
    Nothing,
    Suspects,
    Saw,
}

struct Track {
    /// De 0 (nada) a 1 (viu).
    level: f32,
    in_sight: bool,
    /// Quando ele a viu pela última vez; vazio se nunca, ou se já a esqueceu.
    saw: Option<Instant>,
    /// A ordem em que as pessoas foram vistas.
    order: u64,
    /// Onde ele acha que ela está.
    place: [f32; 3],
    /// A última coisa que mudou este lugar.
    told: Instant,
    /// Antes disto ele ainda não reagiu ao que notou.
    due: Instant,
}

impl Track {
    fn sure(&self) -> bool {
        self.saw.is_some() && self.told >= self.due
    }
}

#[derive(Default)]
pub struct Senses {
    tracks: HashMap<(u64, u32), Track>,
    orders: u64,
    seen: Option<Instant>,
    /// Onde cada pessoa estava quando os passos dela foram ouvidos por último.
    walked: HashMap<u32, (Instant, [f32; 3])>,
    /// Os corpos que cada um já achou.
    found: HashSet<(u64, u64)>,
}

impl Senses {
    /// Chame a cada passo, só no jogo de quem hospeda. `clear` diz se nada tapa a vista entre o inimigo e a pessoa; só é perguntado de quem
    /// está ao alcance dos olhos dele.
    pub fn step(
        &mut self,
        foes: &[Watcher],
        people: &[Walker],
        noises: &[Noise],
        mut clear: impl FnMut(u64, u32) -> bool,
        now: Instant,
    ) {
        let passed = self
            .seen
            .replace(now)
            .map_or(0.0, |at| now.saturating_duration_since(at).as_secs_f32());
        let passed = if passed > GAP_S { 0.0 } else { passed };
        self.tracks.retain(|(foe, person), _| {
            foes.iter().any(|f| f.id == *foe) && people.iter().any(|p| p.id == *person)
        });
        for foe in foes {
            let n = foe.nature;
            for p in people {
                let far = apart(foe.at, p.at);
                let hides = if p.crouched { CROUCHED } else { 1.0 };
                let reach = n.sees_m * hides;
                // `ahead` vai de 0 (nas costas) a 1 (na frente).
                let front = ahead(foe.at, foe.yaw, p.at) * 2.0 - 1.0;
                let looks = far <= reach && front >= n.wide.to_radians().cos() - 1e-4;
                let near = far
                    <= if p.crouched {
                        n.smells_m
                    } else {
                        n.feels_m.max(n.smells_m)
                    };
                let in_sight = (looks || near) && clear(foe.id, p.id);
                let known = self.tracks.get(&(foe.id, p.id));
                if !in_sight && known.is_none() {
                    continue;
                }
                let t = self.tracks.entry((foe.id, p.id)).or_insert(Track {
                    level: 0.0,
                    in_sight,
                    saw: None,
                    order: 0,
                    place: p.at,
                    told: now,
                    due: now,
                });
                t.in_sight = in_sight;
                if in_sight {
                    let far = if near { 0.0 } else { far / reach.max(0.1) };
                    let slower = (1.0 + FAR_SLOWER * far) / hides;
                    t.level = (t.level + passed / (n.quick_s * slower).max(0.01)).min(1.0);
                    if t.level >= 1.0 && t.saw.is_none() {
                        self.orders += 1;
                        t.order = self.orders;
                        t.due = now + n.reacts;
                    }
                    if t.level >= 1.0 {
                        t.saw = Some(now);
                    }
                    (t.place, t.told) = (p.at, now);
                } else if let Some(saw) = t.saw {
                    if now.saturating_duration_since(saw) >= n.forgets {
                        (t.saw, t.level) = (None, ALARMED);
                    }
                } else {
                    t.level -= passed / n.forgets.as_secs_f32().max(0.01);
                }
            }
        }
        self.tracks.retain(|_, t| t.level > 0.0 || t.in_sight);
        let steps = self.steps(people, now);
        for noise in noises.iter().chain(&steps) {
            if people.iter().any(|p| p.id == noise.by) {
                for foe in foes {
                    if apart(foe.at, noise.at) <= noise.reach_m * foe.nature.hears {
                        self.alarm(foe, noise.by, noise.at, now);
                    }
                }
            }
        }
        // Quem vê alguém avisa os que estão perto, e estes não avisam mais ninguém enquanto não virem.
        for foe in foes {
            for p in people {
                let sees = self.tracks.get(&(foe.id, p.id));
                let Some(place) = sees.filter(|t| t.in_sight && t.sure()).map(|t| t.place) else {
                    continue;
                };
                for other in foes {
                    if other.id != foe.id && apart(foe.at, other.at) <= foe.nature.tells_m {
                        self.alarm(other, p.id, place, now);
                    }
                }
            }
        }
    }

    fn steps(&mut self, people: &[Walker], now: Instant) -> Vec<Noise> {
        (self.walked).retain(|id, _| people.iter().any(|p| p.id == *id));
        let step = |p: &Walker| {
            let (since, from) = *self.walked.entry(p.id).or_insert((now, p.at));
            let passed = now.saturating_duration_since(since);
            if passed < STEPS_EVERY {
                return None;
            }
            self.walked.insert(p.id, (now, p.at));
            let speed = apart(from, p.at) / passed.as_secs_f32();
            Noise::steps(p.id, p.at, speed, p.crouched)
        };
        people.iter().filter_map(step).collect()
    }

    /// Quem vê um corpo caído pela primeira vez procura em volta dele, sem saber de quem foi. Chame depois de [`Senses::step`]; `bodies` = o
    /// número e o lugar de cada um, e `clear`, se nada tapa a vista entre o inimigo e o corpo.
    pub fn bodies(
        &mut self,
        foes: &[Watcher],
        bodies: &[(u64, [f32; 3])],
        people: &[Walker],
        mut clear: impl FnMut(u64, u64) -> bool,
        now: Instant,
    ) {
        (self.found).retain(|(foe, body)| {
            foes.iter().any(|f| f.id == *foe) && bodies.iter().any(|b| b.0 == *body)
        });
        // O lugar é o do corpo: de quem foi, ele não sabe, e a sala só precisa de um número.
        let Some(someone) = people.iter().map(|p| p.id).min() else {
            return;
        };
        for foe in foes {
            for (body, at) in bodies {
                let front = ahead(foe.at, foe.yaw, *at) * 2.0 - 1.0;
                let looks = apart(foe.at, *at) <= foe.nature.sees_m
                    && front >= foe.nature.wide.to_radians().cos() - 1e-4;
                if looks && !self.found.contains(&(foe.id, *body)) && clear(foe.id, *body) {
                    self.found.insert((foe.id, *body));
                    self.alarm(foe, someone, *at, now);
                }
            }
        }
    }

    fn alarm(&mut self, foe: &Watcher, person: u32, place: [f32; 3], now: Instant) {
        let t = self.tracks.entry((foe.id, person)).or_insert(Track {
            level: 0.0,
            in_sight: false,
            saw: None,
            order: 0,
            place,
            told: now,
            due: now + foe.nature.reacts,
        });
        if !t.in_sight {
            t.level = t.level.max(ALARMED);
            (t.place, t.told) = (place, now);
        }
    }

    #[must_use]
    pub fn feels(&self, foe: u64, person: u32) -> Feels {
        match self.tracks.get(&(foe, person)) {
            Some(t) if t.sure() => Feels::Saw,
            Some(t) if t.level >= SUSPECTS => Feels::Suspects,
            _ => Feels::Nothing,
        }
    }

    /// O que a escolha do alvo precisa saber; vazio se ele não a viu.
    #[must_use]
    pub fn notice(&self, foe: u64, person: u32) -> Option<Notice> {
        let t = self.tracks.get(&(foe, person))?;
        t.sure().then_some(())?;
        let others = self.tracks.iter().filter(|((f, _), _)| *f == foe);
        let first = others
            .filter(|(_, o)| o.saw.is_some())
            .all(|(_, o)| t.order <= o.order);
        Some(Notice {
            in_sight: t.in_sight,
            first,
        })
    }

    /// O mesmo, para [`crate::Moods`]: sabe de alguém, desconfia de um lugar, ou nada.
    #[must_use]
    pub fn knows(&self, foe: u64) -> Knows {
        let all = self.tracks.iter().filter(|((f, _), _)| *f == foe);
        let saw = all.filter(|(_, t)| t.sure());
        let last = saw.max_by_key(|((_, person), t)| (t.told, std::cmp::Reverse(*person)));
        match (last, self.searches(foe)) {
            (Some((_, t)), _) => Knows::Someone(t.place),
            (None, Some(place)) => Knows::Suspects(place),
            _ => Knows::Nothing,
        }
    }

    /// Onde ele deve ir procurar: o último lugar de que soube. Vazio se está vendo alguém, ou se não desconfia de nada.
    #[must_use]
    pub fn searches(&self, foe: u64) -> Option<[f32; 3]> {
        let all = || self.tracks.iter().filter(move |((f, _), _)| *f == foe);
        if all().any(|(_, t)| t.in_sight && t.sure()) {
            return None;
        }
        let known = all().filter(|(_, t)| t.level >= SUSPECTS);
        let last = known.max_by_key(|((_, person), t)| (t.told, std::cmp::Reverse(*person)));
        last.map(|(_, t)| t.place)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const STEP_MS: u64 = 50;

    struct Scene {
        senses: Senses,
        now: Instant,
    }

    impl Scene {
        fn new() -> Self {
            Self {
                senses: Senses::default(),
                now: Instant::now(),
            }
        }

        fn run(
            &mut self,
            s: f32,
            foes: &[Watcher],
            people: &[Walker],
            noises: &[Noise],
            wall: bool,
        ) {
            for i in 0..(s * 1000.0) as u64 / STEP_MS {
                self.now += Duration::from_millis(STEP_MS);
                let noises = if i == 0 { noises } else { &[] };
                self.senses
                    .step(foes, people, noises, |_, _| !wall, self.now);
            }
        }
    }

    fn foe(id: u64, x: f32, yaw: f32) -> Watcher {
        Watcher {
            id,
            at: [x, 0.0, 0.0],
            yaw,
            nature: Nature::COMMON,
        }
    }

    fn walker(id: u32, x: f32, z: f32) -> Walker {
        Walker {
            id,
            at: [x, 0.0, z],
            crouched: false,
        }
    }

    #[test]
    fn one_is_found_and_the_other_stays_hidden() {
        let mut s = Scene::new();
        let all = [walker(1, 0.0, 6.0), walker(2, 0.0, -6.0)];
        s.run(3.0, &[foe(9, 0.0, 0.0)], &all, &[], false);
        assert_eq!(s.senses.feels(9, 1), Feels::Saw);
        assert_eq!(s.senses.feels(9, 2), Feels::Nothing, "está nas costas dele");
        assert!(s.senses.notice(9, 1).is_some_and(|n| n.first && n.in_sight));
        assert!(s.senses.notice(9, 2).is_none());
    }

    #[test]
    fn walls_and_crouching_hide() {
        let mut s = Scene::new();
        s.run(5.0, &[foe(9, 0.0, 0.0)], &[walker(1, 0.0, 3.0)], &[], true);
        assert_eq!(s.senses.feels(9, 1), Feels::Nothing, "atrás da parede");
        let low = Walker {
            crouched: true,
            ..walker(1, 0.0, 18.0)
        };
        s.run(5.0, &[foe(9, 0.0, 0.0)], &[low], &[], false);
        assert_eq!(s.senses.feels(9, 1), Feels::Nothing, "agachada e longe");
        // À mesma distância, agachada demora mais.
        let time = |crouched| {
            let mut s = Scene::new();
            let p = Walker {
                crouched,
                ..walker(1, 0.0, 8.0)
            };
            (1..200)
                .find(|_| {
                    s.run(0.05, &[foe(9, 0.0, 0.0)], &[p], &[], false);
                    s.senses.feels(9, 1) == Feels::Saw
                })
                .unwrap()
        };
        assert!(time(true) > time(false) * 2);
    }

    #[test]
    fn crouched_from_behind_only_who_smells_notices() {
        let feels = |nature, crouched, far| {
            let mut s = Scene::new();
            let him = Watcher {
                nature,
                ..foe(9, 0.0, 180.0)
            };
            let me = Walker {
                crouched,
                ..walker(1, 0.0, far)
            };
            s.run(4.0, &[him], &[me], &[], false);
            s.senses.feels(9, 1)
        };
        assert_eq!(feels(Nature::COMMON, true, 0.8), Feels::Nothing);
        assert_eq!(feels(Nature::COMMON, false, 0.8), Feels::Saw);
        let beast = crate::Breed::Beast.nature();
        assert_eq!(feels(beast, true, 5.0), Feels::Saw);
        assert_eq!(
            feels(Nature::BOSS, true, 8.0),
            Feels::Nothing,
            "nem o chefe"
        );
    }

    #[test]
    fn steps_are_heard_by_who_can_hear_and_a_body_is_looked_into_once() {
        let steps = |speed, crouched| Noise::steps(1, [0.0, 0.0, 6.0], speed, crouched);
        assert!(steps(0.0, false).is_none());
        let heard = |noise: Noise, hears| {
            let mut s = Scene::new();
            let him = Watcher {
                nature: Nature {
                    hears,
                    ..Nature::COMMON
                },
                ..foe(9, 0.0, 180.0)
            };
            s.run(0.2, &[him], &[walker(1, 0.0, 6.0)], &[noise], false);
            s.senses.feels(9, 1) == Feels::Suspects
        };
        let (walks, runs) = (steps(1.5, false).unwrap(), steps(5.0, false).unwrap());
        assert!(!heard(walks, 1.0) && heard(walks, 1.5) && heard(runs, 1.0));
        assert!(!heard(runs, 0.0), "surdo");
        assert!(!heard(steps(1.5, true).unwrap(), 1.5), "agachado");

        let mut s = Scene::new();
        let (him, me) = ([foe(9, 0.0, 0.0)], [walker(1, 0.0, -20.0)]);
        let body = [(5, [0.0, 0.0, 10.0])];
        s.senses.bodies(&him, &body, &me, |_, _| true, s.now);
        assert_eq!(s.senses.searches(9), Some(body[0].1));
        assert_eq!(s.senses.feels(9, 1), Feels::Suspects);
        s.run(20.0, &him, &me, &[], false);
        s.senses.bodies(&him, &body, &me, |_, _| true, s.now);
        assert_eq!(s.senses.searches(9), None, "esse ele já viu");
    }

    #[test]
    fn who_runs_behind_him_is_heard_and_who_sneaks_is_not() {
        let passes = |speed: f32, crouched| {
            let mut s = Scene::new();
            for i in 0..20 {
                let along = speed * 0.1 * i as f32 - speed;
                let p = Walker {
                    crouched,
                    ..walker(1, along, -3.0)
                };
                s.run(0.1, &[foe(9, 0.0, 0.0)], &[p], &[], false);
            }
            s.senses.feels(9, 1)
        };
        assert_eq!(passes(5.0, false), Feels::Suspects);
        assert_eq!(passes(1.5, false), Feels::Suspects);
        assert_eq!(passes(1.5, true), Feels::Nothing);
    }

    #[test]
    fn nobody_reacts_at_once() {
        let time = |reacts| {
            let him = Watcher {
                nature: Nature {
                    reacts: Duration::from_millis(reacts),
                    ..Nature::BOSS
                },
                ..foe(9, 0.0, 0.0)
            };
            let mut s = Scene::new();
            let found = |_: &u64| {
                s.run(0.05, &[him], &[walker(1, 0.0, 5.0)], &[], false);
                s.senses.feels(9, 1) == Feels::Saw
            };
            (1..100).find(found).unwrap() * STEP_MS
        };
        assert_eq!(time(300) - time(0), 300);
    }

    #[test]
    fn a_shot_only_makes_him_suspect_the_place() {
        let mut s = Scene::new();
        let (him, me) = ([foe(9, 0.0, 180.0)], [walker(1, 0.0, 10.0)]);
        let shot = Noise {
            by: 1,
            at: [0.0, 0.0, 10.0],
            reach_m: 30.0,
        };
        s.run(0.5, &him, &me, &[shot], false);
        assert_eq!(s.senses.feels(9, 1), Feels::Suspects);
        assert!(s.senses.notice(9, 1).is_none());
        assert_eq!(s.senses.searches(9), Some(shot.at));
        s.run(15.0, &him, &me, &[], false);
        assert_eq!(s.senses.feels(9, 1), Feels::Nothing);
        assert_eq!(s.senses.searches(9), None);
    }

    #[test]
    fn who_leaves_his_sight_is_searched_where_it_was_and_then_forgotten() {
        let mut s = Scene::new();
        let him = [foe(9, 0.0, 0.0)];
        s.run(2.0, &him, &[walker(1, 0.0, 5.0)], &[], false);
        assert_eq!(s.senses.searches(9), None, "está vendo");
        let gone = [walker(1, 20.0, 5.0)];
        s.run(5.0, &him, &gone, &[], true);
        assert_eq!(s.senses.feels(9, 1), Feels::Saw);
        assert_eq!(s.senses.searches(9), Some([0.0, 0.0, 5.0]));
        s.run(8.0, &him, &gone, &[], true);
        assert_eq!(s.senses.feels(9, 1), Feels::Suspects);
        s.run(8.0, &him, &gone, &[], true);
        assert_eq!(s.senses.feels(9, 1), Feels::Nothing);
    }

    #[test]
    fn he_warns_only_who_is_near_and_the_warning_does_not_spread() {
        let mut s = Scene::new();
        // O 9 vê; o 8 está a 4 m dele, de costas; o 7, a 4 m do 8 e a 8 m do 9.
        let all = [foe(9, 0.0, 0.0), foe(8, 4.0, 180.0), foe(7, 8.0, 180.0)];
        s.run(3.0, &all, &[walker(1, 0.0, 6.0)], &[], false);
        assert_eq!(s.senses.feels(9, 1), Feels::Saw);
        assert_eq!(s.senses.feels(8, 1), Feels::Suspects);
        assert_eq!(s.senses.feels(7, 1), Feels::Nothing);
    }

    #[test]
    fn the_first_seen_is_remembered_until_forgotten() {
        let mut s = Scene::new();
        let him = [foe(9, 0.0, 0.0)];
        s.run(
            2.0,
            &him,
            &[walker(1, 0.0, 6.0), walker(2, 0.0, -6.0)],
            &[],
            false,
        );
        let both = [walker(1, 0.0, 6.0), walker(2, 1.0, 3.0)];
        s.run(2.0, &him, &both, &[], false);
        let first = |s: &Scene, id| s.senses.notice(9, id).unwrap().first;
        assert!(first(&s, 1) && !first(&s, 2));
        // O primeiro caiu: o outro passa a ser.
        s.run(0.1, &him, &both[1..], &[], false);
        assert!(first(&s, 2));
    }
}
