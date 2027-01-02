//! Quem chega parado: a pessoa entra com a arma na mão, agachada, e não se mexe. O corpo dela no outro jogo tem de nascer certo. A sala do meio
//! faz o que a de verdade faz: guarda a arma e a roupa, e joga fora o que se pede a um corpo que ainda não nasceu.

use std::collections::{HashMap, VecDeque};

use mb_shim::v1::coop_request::Action;
use mb_shim::v1::value::Kind;
use mb_shim::v1::{
    Command, CoopPoseFrame, CoopPuppetAction, CoopPuppetEquip, CoopPuppetRemove, CoopPuppetSpawn,
    CoopRequest, CoopShare, CoopStream, Vec3,
};

use crate::{Coop, Engine, Make, Mark, Pose, Rules, Someone};

const KEY: u32 = 2 << 24;
const STEP_MS: i64 = 15;
const LATE_MS: i64 = 75;
const CROUCHED: u32 = 4;
const AT: [f32; 3] = [40.0, 0.0, 12.0];

/// O que um corpo de amigo recebeu.
#[derive(Clone, Debug, Default, PartialEq)]
struct Given {
    asks: String,
    scene: String,
    /// Quantas vezes a cena foi pedida a este corpo.
    scenes: u32,
    hand: String,
    clothes: String,
    at: [f32; 3],
    crouched: bool,
}

#[derive(Default)]
pub(crate) struct Game {
    pub me: Someone,
    clothes: String,
    bodies: HashMap<u32, Given>,
    making: Option<(String, i64)>,
    pub now: i64,
    count: u32,
    /// O corpo novo fica com o número do que sumiu.
    same_id: bool,
    /// Quanto o jogo demora para levantar quem a sala soltou, e quando ele o levanta.
    pub slow_ms: i64,
    rises: Option<i64>,
    /// Onde a sala pôs cada corpo, e onde ele estava posto quando começou o último movimento.
    put: HashMap<u32, ([f32; 3], f32)>,
    began: Option<([f32; 3], f32)>,
    /// A última vez que o corpo de um amigo foi mandado cair.
    pub fell_ms: Option<i64>,
}

impl Game {
    pub fn step(&mut self, now: i64) {
        self.now = now;
        if self.rises.take_if(|at| now >= *at).is_some() {
            self.me.health = [100, 100];
        }
    }

    pub fn all(&self) -> Vec<Someone> {
        let bodies = self.bodies.iter().map(|(id, b)| Someone {
            id: *id,
            at: b.at,
            health: [100, 100],
            ..Someone::default()
        });
        std::iter::once(self.me.clone()).chain(bodies).collect()
    }
}

impl Engine for Game {
    fn make(&mut self, make: &Make) -> Result<(), String> {
        self.making = Some((make.body.clone(), self.now + 1_300));
        Ok(())
    }
    fn made(&mut self) -> Option<u32> {
        let (clothes, _) = self.making.take_if(|(_, at)| self.now >= *at)?;
        // Há jogo que dá a todo corpo novo o número do que sumiu.
        self.count += u32::from(!self.same_id);
        let id = 100 + self.count;
        let given = Given {
            clothes,
            ..Given::default()
        };
        self.bodies.insert(id, given);
        Some(id)
    }
    fn remove(&mut self, id: u32) {
        self.bodies.remove(&id);
    }
    fn ask(&mut self, id: u32, what: &str) {
        self.bodies.get_mut(&id).expect("vivo").asks = what.into();
    }
    fn perform(&mut self, id: u32, what: &str) {
        let body = self.bodies.get_mut(&id).expect("vivo");
        (body.scene, body.scenes) = (what.into(), body.scenes + 1);
        self.began = self.put.get(&id).copied();
    }
    fn equip(&mut self, id: u32, hand: &str) {
        self.bodies.get_mut(&id).expect("vivo").hand = hand.into();
    }
    fn guide(&mut self, id: u32, pose: &Pose) {
        if let Some(body) = self.bodies.get_mut(&id) {
            (body.at, body.crouched) = (pose.at, pose.flags & CROUCHED != 0);
        }
    }
    fn dress(&mut self, id: u32, body: &str) -> bool {
        let his = self.bodies.get_mut(&id);
        his.map(|b| b.clothes = body.into()).is_some()
    }
    fn body(&mut self) -> Option<String> {
        Some(self.clothes.clone())
    }
    fn release(&mut self, _: &str) {
        self.rises = Some(self.now + self.slow_ms);
    }
    fn home(&self) -> Option<String> {
        Some("ponto".into())
    }
    fn fell(&mut self, _: u32) {
        self.fell_ms = Some(self.now);
    }
    fn befriend(&mut self, _: u32) {}
    fn place(&mut self, id: u32, at: [f32; 3], yaw: f32) {
        self.put.insert(id, (at, yaw));
    }
    fn strike(&mut self, _: u32) {}
    fn set_health(&mut self, _: u32, _: i32) {}
    fn add_health(&mut self, _: u32, _: i32) {}
    fn marks(&mut self) -> Option<Vec<Mark>> {
        None
    }
    fn raise(&mut self, _: &[u32]) -> Result<Vec<(u32, bool)>, String> {
        Ok(Vec::new())
    }
    fn saves(&self) -> Option<String> {
        None
    }
    fn say(&mut self, _: &str) {}
}

pub(crate) struct Side {
    pub coop: Coop,
    pub game: Game,
}

impl Side {
    pub fn new(key: u32, me: Someone, clothes: &str) -> Self {
        let rules = Rules {
            game: "teste",
            saves: "*",
            unlisted: |_| false,
            guided: true,
            mirrored: true,
            around: 0.0,
            fastest: 0.0,
        };
        let me = Someone {
            id: 1,
            player: true,
            health: [100, 100],
            ..me
        };
        let game = Game {
            me,
            clothes: clothes.into(),
            ..Game::default()
        };
        let mut side = Self {
            coop: Coop::new(rules),
            game,
        };
        side.ask(
            Action::Stream(CoopStream {
                enabled: true,
                ..CoopStream::default()
            }),
            0,
        );
        side.ask(
            Action::Share(CoopShare {
                key,
                every: 1,
                ..CoopShare::default()
            }),
            0,
        );
        side
    }

    pub fn ask(&mut self, action: Action, now: i64) {
        let request = CoopRequest {
            action: Some(action),
            ..CoopRequest::default()
        };
        let all = self.game.all();
        (self.coop).answer(&mut self.game, &Command::default(), &request, &all, now);
    }
}

/// O que vai pela rede: um aviso, que sempre chega, ou um quadro de poses, que às vezes não.
enum Post {
    Said(String, HashMap<String, String>),
    Poses(CoopPoseFrame),
}

/// Ana está parada; Bruno a vê.
struct Pair {
    ana: Side,
    bruno: Option<Side>,
    wire: VecDeque<(i64, Post)>,
    now: i64,
    sent: u32,
    // A sala do meio.
    born: bool,
    asked: bool,
    hand: Option<String>,
    clothes: String,
}

impl Pair {
    fn new() -> Self {
        let ana = Someone {
            at: AT,
            flags: CROUCHED,
            hand: "4001".into(),
            asks: "0:1000.160.0.0.0 a:40200".into(),
            scene: "80100".into(),
            ..Someone::default()
        };
        Self {
            ana: Side::new(KEY, ana, "casaco"),
            bruno: None,
            wire: VecDeque::new(),
            now: 0,
            sent: 0,
            born: false,
            asked: false,
            hand: None,
            clothes: String::new(),
        }
    }

    fn enters(&mut self) {
        let me = Someone {
            at: [44.0, 0.0, 12.0],
            ..Someone::default()
        };
        self.bruno = Some(Side::new(1 << 24, me, ""));
    }

    fn spawn(&mut self) {
        let [x, y, z] = AT.map(f64::from);
        let spawn = CoopPuppetSpawn {
            key: KEY,
            body: self.clothes.clone(),
            position: Some(Vec3 { x, y, z }),
            ..CoopPuppetSpawn::default()
        };
        let now = self.now;
        let bruno = self.bruno.as_mut().expect("já entrou");
        bruno.ask(Action::PuppetSpawn(spawn), now);
        (self.asked, self.born) = (true, false);
    }

    fn run(&mut self, ms: i64) {
        let end = self.now + ms;
        while self.now < end {
            self.now += STEP_MS;
            let now = self.now;
            self.ana.game.step(now);
            let all = self.ana.game.all();
            let out = self.ana.coop.tick(&mut self.ana.game, &all, "aqui", now);
            for e in out.events {
                let text = |kind| match kind {
                    Some(Kind::StringValue(text)) => text,
                    _ => String::new(),
                };
                let data = (e.data.into_iter()).map(|(k, v)| (k, text(v.kind)));
                let said = Post::Said(e.r#type, data.collect());
                self.wire.push_back((now + LATE_MS, said));
            }
            if let Some(poses) = out.poses {
                self.sent += 1;
                // 0,5% de perda.
                if !self.sent.is_multiple_of(200) {
                    self.wire.push_back((now + LATE_MS, Post::Poses(poses)));
                }
            }
            while self.wire.front().is_some_and(|(at, _)| *at <= now) {
                let (_, post) = self.wire.pop_front().expect("visto acima");
                self.arrives(post);
            }
            let Some(bruno) = &mut self.bruno else {
                continue;
            };
            bruno.game.step(now);
            let all = bruno.game.all();
            let out = bruno.coop.tick(&mut bruno.game, &all, "aqui", now);
            if self.asked && !out.results.is_empty() {
                (self.asked, self.born) = (false, true);
                self.equip();
            }
        }
    }

    fn equip(&mut self) {
        let equip = CoopPuppetEquip {
            key: KEY,
            main_hand: self.hand.clone().unwrap_or_default(),
            ..CoopPuppetEquip::default()
        };
        if let Some(bruno) = self.bruno.as_mut().filter(|_| self.hand.is_some()) {
            bruno.ask(Action::PuppetEquip(equip), self.now);
        }
    }

    fn arrives(&mut self, post: Post) {
        let now = self.now;
        match post {
            Post::Poses(mut poses) => {
                poses.peer = 2;
                if let Some(bruno) = &mut self.bruno {
                    bruno.coop.incoming(&poses, now);
                }
            }
            Post::Said(kind, mut data) => {
                let mut take = |name: &str| data.remove(name).unwrap_or_default();
                match kind.as_str() {
                    "coop.equipment" => {
                        self.hand = Some(take("main_hand"));
                        if self.born {
                            self.equip();
                        }
                    }
                    "coop.body" => {
                        self.clothes = take("body");
                        let bruno = self.bruno.as_mut().filter(|_| self.born);
                        if let Some(bruno) = bruno {
                            let equip = CoopPuppetEquip {
                                key: KEY,
                                body: self.clothes.clone(),
                                ..CoopPuppetEquip::default()
                            };
                            bruno.ask(Action::PuppetEquip(equip), now);
                        }
                    }
                    "coop.action" if self.born => {
                        let action = CoopPuppetAction {
                            key: KEY,
                            action: take("action"),
                            hand: take("hand"),
                        };
                        let bruno = self.bruno.as_mut().expect("o corpo é dele");
                        bruno.ask(Action::PuppetAction(action), now);
                    }
                    _ => {}
                }
            }
        }
    }

    #[track_caller]
    fn is_right(&self, when: &str) {
        let bruno = self.bruno.as_ref().expect("já entrou");
        let body = Given {
            asks: self.ana.game.me.asks.clone(),
            scene: self.ana.game.me.scene.clone(),
            scenes: 1,
            hand: self.ana.game.me.hand.clone(),
            clothes: "casaco".into(),
            at: self.ana.game.me.at,
            crouched: true,
        };
        let all: Vec<_> = bruno.game.bodies.values().collect();
        assert_eq!(all, [&body], "{when}");
    }
}

#[test]
fn who_arrives_standing_still_has_the_right_body() {
    let mut p = Pair::new();
    p.enters();
    p.run(200);
    p.spawn();
    p.run(4_000);
    p.is_right("entrou agora");
}

#[test]
fn who_enters_late_sees_whoever_has_been_standing_still() {
    let mut p = Pair::new();
    p.run(60_000);
    p.enters();
    p.spawn();
    p.run(4_000);
    p.is_right("entrou depois");
}

#[test]
fn a_body_that_comes_back_is_right_before_its_owner_moves() {
    let mut p = Pair::new();
    p.enters();
    p.run(200);
    p.spawn();
    p.run(4_000);
    // O mapa recarregou: o corpo sumiu, e a sala do meio nem soube.
    p.bruno.as_mut().unwrap().game.bodies.clear();
    p.run(5_000);
    p.is_right("renasceu");
    // Ana saiu da sala e voltou.
    let gone = Action::PuppetRemove(CoopPuppetRemove { key: KEY });
    let now = p.now;
    p.bruno.as_mut().unwrap().ask(gone, now);
    p.born = false;
    p.run(1_000);
    assert!(p.bruno.as_ref().unwrap().game.bodies.is_empty());
    p.spawn();
    p.run(4_000);
    p.is_right("voltou à sala");
    // E o que muda depois chega como sempre.
    p.ana.game.me.asks = "0:1010.0.0.0.0 a:40903".into();
    p.ana.game.me.hand = "4002".into();
    p.ana.game.me.at[0] += 1.0;
    p.run(600);
    p.is_right("andou");
}

/// Viajar refaz o corpo do amigo, às vezes com o mesmo número; e a pessoa pode trocar de arma nessa hora.
#[test]
fn a_body_that_comes_back_with_the_same_number_is_right_too() {
    let mut p = Pair::new();
    p.enters();
    p.run(200);
    p.bruno.as_mut().unwrap().game.same_id = true;
    p.spawn();
    p.run(4_000);
    let travel = |p: &mut Pair| p.bruno.as_mut().unwrap().game.bodies.clear();
    travel(&mut p);
    p.run(5_000);
    p.is_right("renasceu com o mesmo número");
    travel(&mut p);
    // Com o corpo novo já pedido ao jogo, e ainda não pronto.
    while p.bruno.as_ref().unwrap().game.making.is_none() {
        p.run(50);
    }
    p.ana.game.clothes = "armadura".into();
    p.run(6_000);
    let his = &p.bruno.as_ref().unwrap().game.bodies;
    let worn: Vec<_> = his.values().map(|b| b.clothes.as_str()).collect();
    assert_eq!(worn, ["armadura"], "trocou enquanto renascia");
}

/// Ana chega andando à escada, e o jogo dela a põe de frente para os degraus. Sem o ponto, o corpo no jogo de Bruno subiria virado para onde
/// ela vinha.
#[test]
fn a_ladder_is_climbed_from_the_same_spot_and_facing_the_same_way() {
    let mut p = Pair::new();
    p.ana.game.me.scene.clear();
    p.enters();
    p.run(200);
    p.spawn();
    p.run(4_000);
    for i in 0..10u8 {
        // De outro lado a cada vez.
        let foot = [50.0, 0.0, 20.0];
        let from = f32::from(i) * 36.0;
        let (sin, cos) = from.to_radians().sin_cos();
        let me = &mut p.ana.game.me;
        me.scene.clear();
        me.fixed = false;
        (me.at, me.yaw) = ([foot[0] + sin, 0.0, foot[2] + cos], from);
        p.run(1_500);
        // Começa já perto, e o jogo acaba de virá-la uns quadros depois.
        let me = &mut p.ana.game.me;
        (me.scene, me.fixed) = (format!("acts {i} Up"), true);
        (me.at, me.yaw) = ([foot[0] + sin * 0.3, 0.0, foot[2] + cos * 0.3], from);
        p.run(90);
        (p.ana.game.me.at, p.ana.game.me.yaw) = (foot, 270.0);
        p.run(500);
        let bruno = &p.bruno.as_ref().unwrap().game;
        let id = *bruno.bodies.keys().next().unwrap();
        assert!(bruno.began.is_some(), "posto antes de subir");
        assert_eq!(bruno.put.get(&id), Some(&(foot, 270.0)), "vindo de {from}");
        assert_eq!(bruno.bodies[&id].scene, format!("acts {i} Up"));
        let steps = u32::from(i) * 2 + 1;
        assert_eq!(
            bruno.bodies[&id].scenes, steps,
            "o ponto não recomeça a subida"
        );
    }
}
