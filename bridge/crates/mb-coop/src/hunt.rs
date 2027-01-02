//! A caçada: junta o que cada inimigo percebe ([`Senses`]), o que ele está fazendo ([`Moods`]), quem ele ataca ([`Aims`]) e a vez de atacar
//! ([`Strikes`]) numa ordem só. O conector diz quem está no mundo e faz o que a [`Order`] manda; regra nenhuma mora nele.
//!
//! Os jogos de uma pessoa só cuidam bem dela: o que o jogo diz que um inimigo sabe de quem joga aqui vale. Dos amigos, que ele não conhece, a
//! conta é a daqui. Chame só no jogo de quem hospeda.

use std::collections::{HashMap, HashSet};
use std::time::{Duration, Instant};

use crate::{
    Aims, Feels, FightRules, FoeKind, Hunter, Knows, Mood, Moods, Nature, Noise, Notice, Plan,
    Rival, Seeker, Senses, Striker, Strikes, Target, Walker, Watcher,
};

/// De quanto em quanto tempo se pergunta ao cenário se uma parede tapa a vista. Os olhos de todos mudam pouco nesse tempo.
const LOOKS: Duration = Duration::from_millis(200);
/// A altura dos olhos do inimigo, e a do peito de quem está de pé e agachado.
const EYES: f32 = 1.5;
const CHEST: [f32; 2] = [1.3, 0.7];
/// Um corpo caído, um pouco acima do chão.
const ON_GROUND: f32 = 0.4;
/// Quem anda recebe o rumo de novo a cada tanto: se vir alguém no caminho, não termina o passeio antes.
const AGAIN: Duration = Duration::from_millis(1_500);

/// Uma pessoa de pé.
#[derive(Clone, Copy, Debug)]
pub struct Prey {
    pub id: u32,
    pub at: [f32; 3],
    pub health: i32,
    pub crouched: bool,
    /// Golpeou desde o último passo.
    pub striking: bool,
}

/// Um inimigo deste jogo, e o que o jogo diz dele.
#[derive(Clone, Copy, Debug)]
pub struct Foe {
    pub id: u64,
    pub at: [f32; 3],
    /// Graus do contrato.
    pub yaw: f32,
    /// A vida de agora e a cheia. Com zero é um corpo, e os outros podem achá-lo.
    pub health: [i32; 2],
    pub kind: FoeKind,
    /// O jogo diz que ele achou o alvo dele, e quem é.
    pub found: Option<u32>,
    /// Soube dele porque o jogo quis, e não por ver ou ouvir.
    pub told: bool,
    /// No meio de um golpe.
    pub striking: bool,
    /// Numa cena, ou num movimento que não se interrompe.
    pub busy: bool,
}

impl Foe {
    fn nature(&self, rules: FightRules) -> Nature {
        let own = self.kind.nature();
        rules.nature(match self.found {
            None => own.calm(self.kind.is_boss()),
            Some(_) => own,
        })
    }

    fn alive(&self) -> bool {
        self.health[0] > 0
    }
}

/// O que um inimigo faz agora.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Order {
    /// Quem ele ataca. Vazio = não sabe de ninguém, ou quem decide é o jogo.
    pub target: Option<u32>,
    /// Ainda não é a vez dele: nenhum golpe novo.
    pub waits: bool,
    /// Ir até aqui, agora. Dito uma vez; a seguinte vem quando for hora.
    pub walk: Option<[f32; 3]>,
    pub mood: Mood,
    /// O estado mudou neste passo, para o registro.
    pub changed: bool,
}

/// O que o jogo disse de um inimigo que já achou alguém, até ele perder todos.
#[derive(Default)]
struct Mind {
    /// Achou quem joga aqui: continua a saber, mesmo mandado atrás de um amigo.
    me: bool,
    /// Soube de quem joga aqui sem ver nem ouvir.
    all: bool,
    /// O amigo que o jogo diz que ele achou, e desde quando.
    friend: Option<(u32, Instant)>,
}

#[derive(Default)]
pub struct Hunt {
    rules: FightRules,
    senses: Senses,
    moods: Moods,
    aims: Aims,
    strikes: Strikes,
    noises: Vec<Noise>,
    /// Se nada tapava a vista, e quando se perguntou.
    clear: HashMap<(u64, u32), (bool, Instant)>,
    minds: HashMap<u64, Mind>,
    /// Quem perdeu um amigo de vista, e não quem joga aqui: o jogo não sabe procurá-lo.
    astray: HashSet<u64>,
    /// Quando cada um foi mandado a um lugar.
    sent: HashMap<u64, Instant>,
    enraged: HashSet<u64>,
}

fn up([x, y, z]: [f32; 3], by: f32) -> [f32; 3] {
    [x, y + by, z]
}

impl Hunt {
    /// O que a sala escolheu ([`crate::Coop::fight`]). Chame antes de cada passo.
    pub fn obey(&mut self, rules: FightRules) {
        self.rules = rules;
        self.aims.obey(rules);
    }

    #[must_use]
    pub fn rules(&self) -> FightRules {
        self.rules
    }

    /// Alguém atirou.
    pub fn shot(&mut self, by: u32, at: [f32; 3]) {
        self.noises.push(Noise::shot(by, at));
    }

    /// Por quanto tempo este inimigo não sente outro golpe de um amigo ([`crate::Hurt::may_for`]).
    #[must_use]
    pub fn rest(&self, foe: u64, kind: FoeKind) -> Duration {
        self.rules.rest(kind.rank, self.enraged.contains(&foe))
    }

    /// Vale a mecânica do ModBridge? Nas outras, ele luta, procura e desiste como no jogo.
    fn ours(&self) -> bool {
        self.rules.together && self.rules.target == Target::Balanced
    }

    /// Chame a cada passo, com todos os inimigos que este jogo move. `me` = quem joga aqui; `wall` diz se há uma parede entre os dois pontos.
    pub fn step(
        &mut self,
        foes: &[Foe],
        people: &[Prey],
        me: u32,
        wall: impl Fn([f32; 3], [f32; 3]) -> bool,
        now: Instant,
    ) -> HashMap<u64, Order> {
        let noises = std::mem::take(&mut self.noises);
        if self.rules.target == Target::Game {
            // Nem lembrança fica: quem manda é o jogo.
            let rules = self.rules;
            *self = Self::default();
            self.obey(rules);
            return HashMap::new();
        }
        self.feel(foes, people, me, &noises, wall, now);
        let (hunters, rivals) = sides(foes, people);
        let (senses, minds, rules) = (&self.senses, &self.minds, self.rules);
        let noticed = |foe: u64, person: u32| {
            let foe = foes.iter().find(|f| f.id == foe)?;
            notice(senses, minds.get(&foe.id), rules, foe, person, me, now)
        };
        let aims = (self.aims).choose_noticed(&hunters, &rivals, noticed, |_| 0.0, now);
        let mut orders = targets(foes, &aims);
        if self.ours() {
            self.seek(foes, people, me, &mut orders, now);
        }
        self.turns(foes, &mut orders, now);
        orders
    }

    /// O mesmo, num jogo que conhece todos os jogadores por igual: ele mesmo nota, procura e esquece cada um, e aqui ficam a
    /// escolha entre os que o inimigo conhece (`knows`) e a vez de cada golpe. [`Foe::found`] = o alvo de quem já luta.
    pub fn lead(
        &mut self,
        foes: &[Foe],
        people: &[Prey],
        knows: impl Fn(u64, u32) -> bool,
        now: Instant,
    ) -> HashMap<u64, Order> {
        let (hunters, rivals) = sides(foes, people);
        let noticed = |foe, person| knows(foe, person).then(Notice::default);
        let aims = (self.aims).choose_noticed(&hunters, &rivals, noticed, |_| 0.0, now);
        let mut orders = targets(foes, &aims);
        if self.ours() {
            let places: Vec<_> = people.iter().map(|p| p.at).collect();
            let knows = |f: &Foe| {
                let at = people.iter().find(|p| Some(p.id) == f.found);
                at.map_or(Knows::Nothing, |p| Knows::Someone(p.at))
            };
            self.feelings(foes, &places, knows, now);
        } else {
            self.enraged.clear();
        }
        self.turns(foes, &mut orders, now);
        orders
    }

    /// O estado de cada um, e quem está enfurecido.
    fn feelings(
        &mut self,
        foes: &[Foe],
        places: &[[f32; 3]],
        knows: impl Fn(&Foe) -> Knows,
        now: Instant,
    ) -> HashMap<u64, Plan> {
        let seekers: Vec<_> = (foes.iter().filter(|f| f.alive()))
            .map(|f| Seeker {
                id: f.id,
                at: f.at,
                health: f.health[0] as f32 / f.health[1].max(1) as f32,
                nature: f.nature(self.rules),
                knows: knows(f),
            })
            .collect();
        let plans = self.moods.step(&seekers, places, now);
        self.enraged = (plans.iter().filter(|(_, p)| p.enraged))
            .map(|(id, _)| *id)
            .collect();
        plans
    }

    /// De quem é a vez de atacar.
    fn turns(&mut self, foes: &[Foe], orders: &mut HashMap<u64, Order>, now: Instant) {
        let strikers: Vec<_> = (foes.iter().filter(|f| f.alive()))
            .map(|f| Striker {
                id: f.id,
                rank: f.kind.rank,
                target: orders.get(&f.id).and_then(|o| o.target).or(f.found),
                attacking: f.striking,
                enraged: self.enraged.contains(&f.id),
            })
            .collect();
        for id in self.strikes.step(&strikers, self.rules, now) {
            if let Some(order) = orders.get_mut(&id) {
                order.waits = true;
            }
        }
    }

    fn feel(
        &mut self,
        foes: &[Foe],
        people: &[Prey],
        me: u32,
        noises: &[Noise],
        wall: impl Fn([f32; 3], [f32; 3]) -> bool,
        now: Instant,
    ) {
        self.minds
            .retain(|id, _| foes.iter().any(|f| f.id == *id && f.found.is_some()));
        for foe in foes {
            let Some(found) = foe.found else { continue };
            let mind = self.minds.entry(foe.id).or_default();
            if found == me {
                mind.me = true;
                mind.all |= foe.told;
            } else if mind.friend.is_none_or(|(id, _)| id != found) {
                mind.friend = Some((found, now));
            }
        }
        let rules = self.rules;
        let watcher = |f: &Foe| Watcher {
            id: f.id,
            at: f.at,
            yaw: f.yaw,
            nature: f.nature(rules),
        };
        let living = || foes.iter().filter(|f| f.alive());
        let watchers: Vec<_> = living().map(watcher).collect();
        let walkers: Vec<_> = (people.iter())
            .map(|p| Walker {
                id: p.id,
                at: p.at,
                crouched: p.crouched,
            })
            .collect();
        let old = &mut self.clear;
        old.retain(|_, (_, at)| now.saturating_duration_since(*at) < LOOKS);
        let clear = |foe: u64, person: u32| {
            let ask = || {
                let foe = watchers.iter().find(|w| w.id == foe)?;
                let person = walkers.iter().find(|p| p.id == person)?;
                let chest = CHEST[usize::from(person.crouched)];
                Some(!wall(up(foe.at, EYES), up(person.at, chest)))
            };
            let known = old.entry((foe, person));
            known.or_insert_with(|| (ask().unwrap_or(true), now)).0
        };
        self.senses.step(&watchers, &walkers, noises, clear, now);
        if !self.ours() {
            return;
        }
        // Quem joga aqui não entra: do que é dela o próprio jogo cuida.
        let friends: Vec<_> = walkers.iter().filter(|p| p.id != me).copied().collect();
        // Quem já luta tem mais o que fazer.
        let calm: Vec<_> = living()
            .filter(|f| f.found.is_none())
            .map(watcher)
            .collect();
        let bodies: Vec<_> = (foes.iter().filter(|f| !f.alive()))
            .map(|f| (f.id, f.at))
            .collect();
        let clear = |foe: u64, body: u64| {
            let foe = calm.iter().find(|w| w.id == foe);
            let body = bodies.iter().find(|b| b.0 == body);
            (foe.zip(body)).is_some_and(|(f, b)| !wall(up(f.at, EYES), up(b.1, ON_GROUND)))
        };
        self.senses.bodies(&calm, &bodies, &friends, clear, now);
    }

    /// Quem perdeu de vista vai procurar. De quem joga aqui o próprio jogo cuida, menos de quem persegue: esse o jogo também faria desistir.
    fn seek(
        &mut self,
        foes: &[Foe],
        people: &[Prey],
        me: u32,
        orders: &mut HashMap<u64, Order>,
        now: Instant,
    ) {
        let friends = || people.iter().map(|p| p.id).filter(|id| *id != me);
        // Onde um amigo fez barulho ou foi visto, se ele só desconfia dele.
        let hint = |foe: u64| {
            let suspects = friends().any(|f| self.senses.feels(foe, f) == Feels::Suspects);
            self.senses.searches(foe).filter(|_| suspects)
        };
        let knows = |f: &Foe| {
            let target = orders.get(&f.id).and_then(|o| o.target).or(f.found);
            let at = target.and_then(|t| people.iter().find(|p| p.id == t));
            match (at, hint(f.id)) {
                (Some(p), _) => Knows::Someone(p.at),
                (None, Some(place)) => Knows::Suspects(place),
                _ => Knows::Nothing,
            }
        };
        let known: HashMap<_, _> = foes.iter().map(|f| (f.id, knows(f))).collect();
        let places: Vec<_> = people.iter().map(|p| p.at).collect();
        let living = foes.iter().filter(|f| f.alive());
        let before: HashMap<_, _> = living.map(|f| (f.id, self.moods.mood(f.id))).collect();
        let plans = self.feelings(foes, &places, |f| known[&f.id], now);
        self.astray.retain(|id| before.contains_key(id));
        self.sent.retain(|id, _| before.contains_key(id));
        for f in foes {
            let Some((order, plan)) = orders.get_mut(&f.id).zip(plans.get(&f.id)) else {
                continue;
            };
            match order.target {
                Some(target) if target != me => _ = self.astray.insert(f.id),
                Some(_) => _ = self.astray.remove(&f.id),
                None => {}
            }
            order.mood = plan.mood;
            order.changed = before.get(&f.id) != Some(&plan.mood);
            let ours = match plan.mood {
                Mood::Searching => f.kind.nature().chases || self.astray.contains(&f.id),
                Mood::Alert => true,
                // Só quem foi mandado para longe do lugar dele.
                Mood::Returning => self.sent.contains_key(&f.id),
                Mood::Fleeing => f.kind.nature().flees_below > 0.0,
                Mood::Normal | Mood::Attacking => false,
            };
            if plan.mood == Mood::Normal {
                self.sent.remove(&f.id);
            }
            let rested =
                (self.sent.get(&f.id)).is_none_or(|at| now.saturating_duration_since(*at) >= AGAIN);
            // No meio de um golpe ou de uma cena, quem o move é o jogo.
            if ours && rested && !f.striking && !f.busy && plan.to.is_some() {
                order.walk = plan.to;
                self.sent.insert(f.id, now);
            }
        }
    }
}

fn sides(foes: &[Foe], people: &[Prey]) -> (Vec<Hunter>, Vec<Rival>) {
    let hunter = |f: &Foe| Hunter {
        id: f.id,
        at: f.at,
        yaw: f.yaw,
        health: f.health[0],
        striking: f.striking,
        weights: f.kind.weights(),
    };
    let rival = |p: &Prey| Rival {
        id: p.id,
        at: p.at,
        health: p.health,
        striking: p.striking,
    };
    (
        foes.iter().map(hunter).collect(),
        people.iter().map(rival).collect(),
    )
}

fn targets(foes: &[Foe], aims: &HashMap<u64, u32>) -> HashMap<u64, Order> {
    let order = |f: &Foe| Order {
        target: aims.get(&f.id).copied(),
        ..Order::default()
    };
    foes.iter().map(|f| (f.id, order(f))).collect()
}

/// O que a escolha do alvo precisa saber; vazio = ele não sabe desta pessoa. O amigo de quem o jogo o avisou é esquecido, se ele não o vir.
fn notice(
    senses: &Senses,
    mind: Option<&Mind>,
    rules: FightRules,
    foe: &Foe,
    person: u32,
    me: u32,
    now: Instant,
) -> Option<Notice> {
    let recent = |at: Instant| now.saturating_duration_since(at) < foe.nature(rules).forgets;
    let knows = |m: &Mind| {
        let friend = m.friend.is_some_and(|(id, at)| id == person && recent(at));
        m.all || (m.me && person == me) || friend
    };
    let knows = || foe.kind.knows_all(foe.found.is_some()) || mind.is_some_and(knows);
    (senses.notice(foe.id, person)).or_else(|| knows().then(Notice::default))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{Breed, Rank};

    const ME: u32 = 1;
    const FRIEND: u32 = 2;
    const BEHIND: [f32; 3] = [0.0, 0.0, -8.0];
    const AHEAD: [f32; 3] = [0.0, 0.0, 8.0];

    fn foe(found: Option<u32>) -> Foe {
        Foe {
            id: 9,
            at: [0.0; 3],
            yaw: 0.0,
            health: [100, 100],
            kind: FoeKind::default(),
            found,
            told: false,
            striking: false,
            busy: false,
        }
    }

    fn kind(rank: Rank, breed: Breed) -> FoeKind {
        FoeKind {
            rank,
            breed,
            knows: false,
        }
    }

    struct Scene {
        hunt: Hunt,
        now: Instant,
        last: HashMap<u64, Order>,
        walks: Vec<[f32; 3]>,
    }

    impl Scene {
        fn new() -> Self {
            let mut hunt = Hunt::default();
            hunt.obey(FightRules {
                together: true,
                players: 2,
                ..FightRules::default()
            });
            Self {
                hunt,
                now: Instant::now(),
                last: HashMap::new(),
                walks: Vec::new(),
            }
        }

        /// Alguns segundos com o amigo em `at`, e quem joga aqui longe de todos.
        fn runs(&mut self, seconds: u32, foes: &[Foe], at: [f32; 3], wall: bool) {
            let person = |id, at| Prey {
                id,
                at,
                health: 100,
                crouched: false,
                striking: false,
            };
            let people = [person(ME, [0.0, 0.0, -20.0]), person(FRIEND, at)];
            for _ in 0..seconds * 30 {
                self.now += Duration::from_millis(33);
                self.last = (self.hunt).step(foes, &people, ME, |_, _| wall, self.now);
                self.walks.extend(self.last.values().filter_map(|o| o.walk));
            }
        }

        fn target(&self) -> Option<u32> {
            self.last[&9].target
        }
    }

    #[test]
    fn a_friend_is_noticed_only_when_seen() {
        let sees = |at, wall| {
            let mut scene = Scene::new();
            scene.runs(2, &[foe(None)], at, wall);
            scene.target() == Some(FRIEND)
        };
        assert!(sees(AHEAD, false));
        assert!(!sees(AHEAD, true), "atrás da parede");
        assert!(!sees(BEHIND, false), "pelas costas");
        assert!(!sees([0.0, 0.0, 20.0], false), "longe, e ele distraído");
    }

    #[test]
    fn whom_the_game_found_is_known_and_the_hidden_friend_is_not() {
        let mut scene = Scene::new();
        scene.runs(2, &[foe(Some(ME))], BEHIND, true);
        assert_eq!(scene.target(), Some(ME), "o amigo está mais perto");
        scene.runs(1, &[foe(None)], BEHIND, true);
        assert_eq!(scene.target(), None);
    }

    #[test]
    fn a_hunted_friend_out_of_sight_is_forgotten_and_sought() {
        let (mut scene, hunts) = (Scene::new(), [foe(Some(FRIEND))]);
        scene.runs(2, &hunts, BEHIND, true);
        assert_eq!(scene.target(), Some(FRIEND));
        assert!(scene.walks.is_empty(), "quem luta é o jogo que move");
        scene.runs(12, &[foe(None)], BEHIND, true);
        assert_eq!(scene.target(), None);
        assert!(!scene.walks.is_empty(), "foi procurar");
        assert!(scene.walks.len() <= 9, "uma ordem de cada vez");
    }

    #[test]
    fn a_boss_and_a_siege_know_everyone_once_the_fight_begins() {
        let boss = |found| Foe {
            kind: kind(Rank::Boss, Breed::Common),
            ..foe(found)
        };
        let mut scene = Scene::new();
        scene.runs(1, &[boss(None)], BEHIND, true);
        assert_eq!(scene.target(), None, "ainda não notou ninguém");
        scene.runs(1, &[boss(Some(ME))], BEHIND, true);
        assert_eq!(scene.target(), Some(FRIEND), "o mais perto");
        let mut siege = foe(Some(ME));
        siege.told = true;
        let mut scene = Scene::new();
        scene.runs(1, &[siege], BEHIND, true);
        assert_eq!(scene.target(), Some(FRIEND));
    }

    #[test]
    fn a_shot_or_a_body_only_makes_them_look() {
        let mut scene = Scene::new();
        scene.hunt.shot(FRIEND, BEHIND);
        scene.runs(1, &[foe(None)], BEHIND, true);
        assert_eq!(scene.target(), None);
        assert_eq!(scene.walks.first(), Some(&BEHIND));
        let fallen = Foe {
            id: 8,
            at: [0.0, 0.0, 5.0],
            health: [0, 100],
            ..foe(None)
        };
        let mut scene = Scene::new();
        scene.runs(1, &[foe(None), fallen], [0.0, 0.0, -60.0], false);
        assert_eq!(scene.target(), None);
        assert_eq!(scene.walks.first(), Some(&fallen.at));
    }

    #[test]
    fn two_at_once_and_the_third_waits() {
        let all: Vec<_> = (1..=3)
            .map(|id| Foe {
                id,
                striking: id < 3,
                ..foe(Some(ME))
            })
            .collect();
        let mut scene = Scene::new();
        scene.runs(1, &all, [0.0, 0.0, 60.0], false);
        assert!(scene.last[&3].waits && !scene.last[&1].waits);
    }

    #[test]
    fn with_the_games_own_rules_nothing_is_ordered() {
        let mut scene = Scene::new();
        scene.hunt.obey(FightRules {
            target: Target::Game,
            ..scene.hunt.rules()
        });
        scene.runs(1, &[foe(Some(ME))], AHEAD, false);
        assert!(scene.last.is_empty());
    }

    #[test]
    fn the_scenery_is_asked_now_and_then() {
        let asked = std::cell::Cell::new(0);
        let mut scene = Scene::new();
        let friend = Prey {
            id: FRIEND,
            at: [0.0, 0.0, 5.0],
            health: 100,
            crouched: false,
            striking: false,
        };
        for _ in 0..60 {
            scene.now += Duration::from_millis(33);
            let wall = |_, _| {
                asked.set(asked.get() + 1);
                false
            };
            (scene.hunt).step(&[foe(None)], &[friend], ME, wall, scene.now);
        }
        assert!((5..=12).contains(&asked.get()), "{}", asked.get());
    }

    #[test]
    fn a_game_that_knows_everyone_is_only_told_whom_to_attack_and_when() {
        let mut scene = Scene::new();
        let common = kind(Rank::Common, Breed::Common);
        let foes = [9, 10, 11].map(|id| Foe {
            id,
            kind: common,
            striking: id < 11,
            ..foe(Some(ME))
        });
        let people = [ME, FRIEND].map(|id| Prey {
            id,
            at: [0.0, 0.0, if id == ME { -2.0 } else { 20.0 }],
            health: 100,
            crouched: false,
            striking: false,
        });
        let orders = scene
            .hunt
            .lead(&foes, &people, |_, who| who == ME, scene.now);
        assert_eq!(orders[&11].target, Some(ME), "sem ver: o jogo é que vê");
        assert!(orders[&11].waits, "dois comuns já atacam a mesma pessoa");
        assert!(!orders[&9].waits && orders.values().all(|o| o.walk.is_none()));
        scene.hunt.obey(FightRules::default());
        let alone = scene
            .hunt
            .lead(&foes, &people, |_, who| who == ME, scene.now);
        assert!(alone.values().all(|o| !o.waits), "sozinho, o jogo é o dele");
    }
}
