//! O que cada inimigo está fazendo: normal, alerta, atacando, procurando ou fugindo. E, quando não vê ninguém, aonde ir.
//!
//! Quem perde a pessoa de vista vai ao último lugar em que soube dela e depois anda em volta, cada vez mais longe. O comum se cansa
//! ([`Nature::seeks`]) e volta ao lugar de onde saiu. Quem persegue ([`Nature::CHASER`]) não desiste: abre mais a busca e, se passa por onde
//! alguém andou há pouco, segue o rastro. Ele nunca sabe o lugar de quem não viu. Com a vida no fim, um forte se enfurece, uma vez. Só o jogo de quem hospeda decide; o adaptador leva o inimigo pelo caminho do próprio jogo.

use std::collections::{HashMap, VecDeque};
use std::time::{Duration, Instant};

use crate::Nature;
use crate::aim::apart;

/// Chegou ao lugar.
const THERE_M: f32 = 2.5;
/// Se não chegar neste tempo, não há caminho: vai a outro.
const GIVES_UP: Duration = Duration::from_secs(8);
/// Se em tanto tempo não voltou ao lugar dele, fica onde está.
const RETURNS: Duration = Duration::from_secs(40);
/// A busca abre até aqui, um pouco a cada lugar visitado.
const FIRST_M: f32 = 5.0;
const WIDER_M: f32 = 2.5;
const WIDEST_M: f32 = 20.0;
const CHASER_WIDEST_M: f32 = 40.0;
/// Em graus: nenhum lugar se repete tão cedo.
const AROUND: f32 = 137.5;
/// O rastro: dura este tanto, um ponto a cada tantos metros, e quem persegue o pega a esta distância e avança por ele este tempo.
const TRAIL: Duration = Duration::from_secs(40);
const TRAIL_M: f32 = 1.5;
const SMELLS_M: f32 = 4.0;
const AHEAD: Duration = Duration::from_secs(3);
/// Enfurece com menos que esta parte da vida, por este tempo.
const RAGES_BELOW: f32 = 0.3;
const RAGE: Duration = Duration::from_secs(20);
/// Até onde foge, e de quem está a esta distância.
const AWAY_M: f32 = 15.0;
const AFRAID_M: f32 = 25.0;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum Mood {
    #[default]
    Normal,
    /// Desconfia de um lugar e vai olhar.
    Alert,
    Attacking,
    /// Perdeu a pessoa de vista.
    Searching,
    Fleeing,
    /// Cansou de procurar, e volta ao lugar de onde saiu.
    Returning,
}

/// O que ele sabe das pessoas, por [`crate::Senses::knows`] ou pelo próprio jogo.
#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Knows {
    Nothing,
    /// Alguma coisa aconteceu aqui.
    Suspects([f32; 3]),
    /// Sabe de alguém, que está aqui.
    Someone([f32; 3]),
}

#[derive(Clone, Copy, Debug)]
pub struct Seeker {
    pub id: u64,
    pub at: [f32; 3],
    /// Que parte da vida lhe resta, de 0 a 1.
    pub health: f32,
    pub nature: Nature,
    pub knows: Knows,
}

#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Plan {
    pub mood: Mood,
    /// Aonde ir. Vazio = o jogo decide.
    pub to: Option<[f32; 3]>,
    /// Decide mais rápido e aguenta mais ([`crate::FightRules::decides`]).
    pub enraged: bool,
}

struct Mind {
    /// De onde saiu quando soube de alguém.
    post: [f32; 3],
    raged: Option<Instant>,
    mood: Mood,
    since: Instant,
    /// Em volta de onde procura, quantos lugares já viu, e o de agora, desde quando.
    center: [f32; 3],
    round: u16,
    to: [f32; 3],
    sent: Instant,
}

#[derive(Default)]
pub struct Moods {
    minds: HashMap<u64, Mind>,
    /// Por onde as pessoas andaram, do mais antigo ao mais novo.
    trail: VecDeque<(Instant, [f32; 3])>,
}

fn spot(center: [f32; 3], id: u64, round: u16, widest: f32) -> [f32; 3] {
    if round == 0 {
        return center;
    }
    let far = (FIRST_M + WIDER_M * f32::from(round - 1)).min(widest);
    // Dois que procuram a mesma pessoa não andam juntos.
    let turn = (AROUND * (f32::from(round) + (id % 7) as f32)).to_radians();
    [
        center[0] + turn.sin() * far,
        center[1],
        center[2] + turn.cos() * far,
    ]
}

/// De `from` na direção de `to`, `step` metros; negativo = para longe.
fn toward(from: [f32; 3], to: [f32; 3], step: f32) -> [f32; 3] {
    let far = apart(from, to);
    if far < 0.01 {
        return from;
    }
    let part = (step / far).min(1.0);
    std::array::from_fn(|i| from[i] + (to[i] - from[i]) * part)
}

impl Moods {
    /// Chame a cada passo, com todos os inimigos deste jogo. `people` = onde está cada pessoa de pé.
    pub fn step(
        &mut self,
        foes: &[Seeker],
        people: &[[f32; 3]],
        now: Instant,
    ) -> HashMap<u64, Plan> {
        self.minds.retain(|id, _| foes.iter().any(|f| f.id == *id));
        while (self.trail.front()).is_some_and(|(at, _)| now.saturating_duration_since(*at) > TRAIL)
        {
            self.trail.pop_front();
        }
        for p in people {
            let mut last = self.trail.iter().rev().take(64);
            if !last.any(|(_, at)| apart(*at, *p) < TRAIL_M) {
                self.trail.push_back((now, *p));
            }
        }
        foes.iter().map(|f| (f.id, self.plan(f, now))).collect()
    }

    /// Já lutou com alguém e ainda não voltou ao normal?
    #[must_use]
    pub fn mood(&self, foe: u64) -> Mood {
        self.minds.get(&foe).map_or(Mood::Normal, |m| m.mood)
    }

    /// Onde o rastro que passa perto de `from` leva, um pouco adiante. Vazio = não há rastro aqui.
    fn track(&self, from: [f32; 3]) -> Option<[f32; 3]> {
        let here = |(_, at): &&(Instant, [f32; 3])| apart(from, *at) <= SMELLS_M;
        let begin = self.trail.iter().rev().find(here)?.0;
        let next = (self.trail.iter())
            .skip_while(|(at, _)| *at <= begin)
            .take_while(|(at, _)| *at <= begin + AHEAD);
        next.last().map(|(_, at)| *at)
    }

    fn plan(&mut self, foe: &Seeker, now: Instant) -> Plan {
        let plan = self.next(foe, now);
        let Some(mind) = self.minds.get_mut(&foe.id) else {
            return plan;
        };
        if mind.raged.is_none()
            && foe.nature.rages
            && plan.mood == Mood::Attacking
            && foe.health < RAGES_BELOW
        {
            mind.raged = Some(now);
        }
        let enraged = |at| now.saturating_duration_since(at) < RAGE;
        Plan {
            enraged: mind.raged.is_some_and(enraged),
            ..plan
        }
    }

    fn next(&mut self, foe: &Seeker, now: Instant) -> Plan {
        let track = foe.nature.chases.then(|| self.track(foe.at)).flatten();
        let near = |to: &[f32; 3]| apart(foe.at, *to);
        let mind = self.minds.entry(foe.id).or_insert(Mind {
            post: foe.at,
            raged: None,
            mood: Mood::Normal,
            since: now,
            center: foe.at,
            round: 0,
            to: foe.at,
            sent: now,
        });
        let afraid = foe.health < foe.nature.flees_below;
        // De quem ele sabe; e, já fugindo, de onde soube por último.
        let from = match foe.knows {
            Knows::Someone(at) | Knows::Suspects(at) => Some(at),
            Knows::Nothing => (mind.mood == Mood::Fleeing).then_some(mind.center),
        };
        if let Some(from) = from.filter(|p| afraid && near(p) <= AFRAID_M) {
            mind.center = from;
            if mind.mood != Mood::Fleeing {
                (mind.mood, mind.since) = (Mood::Fleeing, now);
            }
            return Plan {
                mood: Mood::Fleeing,
                to: Some(toward(foe.at, from, -AWAY_M)),
                ..Plan::default()
            };
        }
        let passed = |at: Instant| now.saturating_duration_since(at);
        if mind.mood == Mood::Normal {
            mind.post = foe.at;
        }
        let fresh = |mind: &mut Mind, mood, place| {
            *mind = Mind {
                post: mind.post,
                raged: mind.raged,
                mood,
                since: now,
                center: place,
                round: 0,
                to: place,
                sent: now,
            };
        };
        match foe.knows {
            Knows::Someone(place) => {
                fresh(mind, Mood::Attacking, place);
                return Plan {
                    mood: Mood::Attacking,
                    ..Plan::default()
                };
            }
            // Um barulho em outro lugar muda a busca.
            Knows::Suspects(place) => match mind.mood {
                Mood::Searching if apart(mind.center, place) <= WIDEST_M => {}
                Mood::Attacking | Mood::Searching => fresh(mind, Mood::Searching, place),
                Mood::Alert if apart(mind.center, place) <= THERE_M => mind.since = now,
                _ => fresh(mind, Mood::Alert, place),
            },
            Knows::Nothing => match mind.mood {
                Mood::Attacking => {
                    let place = mind.center;
                    fresh(mind, Mood::Searching, place);
                }
                Mood::Fleeing => mind.mood = Mood::Normal,
                _ => {}
            },
        }
        let over = match mind.mood {
            Mood::Searching => passed(mind.since) >= foe.nature.seeks,
            // Olhou, e não havia nada.
            Mood::Alert => foe.knows == Knows::Nothing && mind.round > 0,
            _ => true,
        };
        let back = |mind: &Mind| near(&mind.post) <= THERE_M;
        if over && matches!(mind.mood, Mood::Searching | Mood::Alert) && !back(mind) {
            (mind.mood, mind.since) = (Mood::Returning, now);
        }
        if mind.mood == Mood::Returning && !back(mind) && passed(mind.since) < RETURNS {
            return Plan {
                mood: Mood::Returning,
                to: Some(mind.post),
                ..Plan::default()
            };
        }
        if over {
            (mind.mood, mind.since) = (Mood::Normal, now);
            return Plan::default();
        }
        if near(&mind.to) <= THERE_M || passed(mind.sent) >= GIVES_UP {
            mind.round = mind.round.saturating_add(1);
            let chases = mind.mood == Mood::Searching && foe.nature.chases;
            let widest = if chases { CHASER_WIDEST_M } else { WIDEST_M };
            let mut to = spot(mind.center, foe.id, mind.round, widest);
            if let Some(track) = track.filter(|_| chases) {
                // Daqui em diante procura em volta do rastro.
                (mind.center, mind.round, to) = (track, 0, track);
            }
            (mind.to, mind.sent) = (to, now);
        }
        Plan {
            mood: mind.mood,
            to: Some(mind.to),
            ..Plan::default()
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const SAW: [f32; 3] = [0.0, 0.0, 10.0];

    struct Scene {
        moods: Moods,
        now: Instant,
        at: [f32; 3],
        nature: Nature,
        health: f32,
    }

    impl Scene {
        fn new(nature: Nature) -> Self {
            Self {
                moods: Moods::default(),
                now: Instant::now(),
                at: [0.0; 3],
                nature,
                health: 1.0,
            }
        }

        /// Um segundo; ele anda 3 m para onde mandam.
        fn second(&mut self, knows: Knows, people: &[[f32; 3]]) -> Plan {
            self.now += Duration::from_secs(1);
            let foe = Seeker {
                id: 9,
                at: self.at,
                health: self.health,
                nature: self.nature,
                knows,
            };
            let plan = self.moods.step(&[foe], people, self.now)[&9];
            if let Some(to) = plan.to {
                self.at = toward(self.at, to, 3.0);
            }
            plan
        }
    }

    #[test]
    fn who_loses_sight_goes_to_the_last_place_looks_around_and_gives_up() {
        let mut s = Scene::new(Nature::COMMON);
        let gone = [[200.0, 0.0, 0.0]];
        let plan = s.second(Knows::Someone(SAW), &gone);
        assert_eq!((plan.mood, plan.to), (Mood::Attacking, None));
        let plan = s.second(Knows::Nothing, &gone);
        assert_eq!((plan.mood, plan.to), (Mood::Searching, Some(SAW)));
        let mut places = Vec::new();
        for _ in 0..25 {
            let to = s.second(Knows::Nothing, &gone).to.unwrap();
            assert!(apart(to, SAW) <= WIDEST_M + 0.1, "procura por ali");
            if places.last() != Some(&to) {
                places.push(to);
            }
        }
        assert!(places.len() > 3, "anda em volta: {places:?}");
        for _ in 0..60 {
            s.second(Knows::Nothing, &gone);
        }
        assert_eq!(s.second(Knows::Nothing, &gone), Plan::default());
    }

    #[test]
    fn a_chaser_never_gives_up_follows_a_trail_and_knows_nothing_without_one() {
        let mut s = Scene::new(Nature::CHASER);
        let hidden = [[120.0, 0.0, 10.0]];
        s.second(Knows::Someone(SAW), &hidden);
        for _ in 0..600 {
            assert_eq!(s.second(Knows::Nothing, &hidden).mood, Mood::Searching);
            assert!(
                apart(s.at, SAW) < CHASER_WIDEST_M + 3.0,
                "adivinhou o lugar"
            );
        }
        // Quem sai andando dali deixa rastro.
        let mut s = Scene::new(Nature::CHASER);
        s.second(Knows::Someone(SAW), &[SAW]);
        let mut person = SAW;
        for _ in 0..60 {
            person[0] += 2.0;
            s.second(Knows::Nothing, &[person]);
        }
        assert!(apart(s.at, person) < 30.0, "{:?} {person:?}", s.at);
    }

    #[test]
    fn who_gives_up_goes_back_to_where_it_was() {
        let mut s = Scene::new(Nature::COMMON);
        s.second(Knows::Someone(SAW), &[]);
        let mut moods = Vec::new();
        for _ in 0..80 {
            let mood = s.second(Knows::Nothing, &[]).mood;
            if moods.last() != Some(&mood) {
                moods.push(mood);
            }
        }
        assert_eq!(moods, [Mood::Searching, Mood::Returning, Mood::Normal]);
        assert!(apart(s.at, [0.0; 3]) <= THERE_M);
    }

    #[test]
    fn the_strong_rage_once_near_the_end() {
        let mut s = Scene::new(Nature {
            rages: true,
            ..Nature::COMMON
        });
        let knows = Knows::Someone(SAW);
        assert!(!s.second(knows, &[]).enraged);
        s.health = 0.2;
        let long = (0..60).filter(|_| s.second(knows, &[]).enraged).count();
        assert!((19..=20).contains(&long), "{long}");
    }

    #[test]
    fn a_noise_is_looked_into_and_then_forgotten() {
        let mut s = Scene::new(Nature::COMMON);
        let plan = s.second(Knows::Suspects(SAW), &[]);
        assert_eq!((plan.mood, plan.to), (Mood::Alert, Some(SAW)));
        let mut far: f32 = 0.0;
        for _ in 0..30 {
            s.second(Knows::Nothing, &[]);
            far = far.max(s.at[2]);
        }
        assert_eq!(s.moods.mood(9), Mood::Normal);
        assert!(far > 6.0, "foi olhar");
    }

    #[test]
    fn who_cannot_get_there_tries_elsewhere() {
        let mut s = Scene::new(Nature::CHASER);
        s.second(Knows::Someone(SAW), &[]);
        let first = s.second(Knows::Nothing, &[]).to;
        for _ in 0..9 {
            s.at = [0.0; 3];
            s.second(Knows::Nothing, &[]);
        }
        assert_ne!(s.second(Knows::Nothing, &[]).to, first);
    }

    #[test]
    fn only_who_may_be_afraid_runs_away() {
        let person = [[0.0, 0.0, 5.0]];
        let mut brave = Scene::new(Nature::COMMON);
        brave.health = 0.05;
        let knows = Knows::Someone(person[0]);
        assert_eq!(brave.second(knows, &person).mood, Mood::Attacking);
        let mut s = Scene::new(Nature {
            flees_below: 0.3,
            ..Nature::COMMON
        });
        assert_eq!(s.second(knows, &person).mood, Mood::Attacking);
        s.health = 0.2;
        let plan = s.second(knows, &person);
        assert_eq!(plan.mood, Mood::Fleeing);
        assert!(plan.to.unwrap()[2] < 0.0, "para longe dela");
    }
}
