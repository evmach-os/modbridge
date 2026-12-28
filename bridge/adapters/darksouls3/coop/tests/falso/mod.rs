//! Um Dark Souls III de mentira, com o mesmo código de co-op da DLL: um mapa, quem está nele e as marcas do save.

#![allow(dead_code)]

use std::collections::{BTreeMap, HashMap};
use std::sync::atomic::{AtomicBool, Ordering::Relaxed};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use mb_darksouls3_coop::{Coop, Engine, GAME_ID, Make, Mark, Someone, Way, entity_id};
use mb_shim::link::{Identity, Link, STATE_CONNECTED, string_value};
use mb_shim::reading::{self, Tracker};
use mb_shim::v1::{
    Capability, CommandResult, EntityRef, EntityState, Rotation, Side, Value, Vec3, WorldState,
    command::Op, command_result::Payload, value::Kind,
};

pub const ME: u32 = 0x1006_8000;
const FIRST_MADE: u32 = 0x1007_0000;
/// O que se anda por segundo.
const PACE: f32 = 6.0;

#[derive(Clone, Debug, Default)]
pub struct Person {
    pub name: String,
    pub at: [f32; 3],
    pub yaw: f32,
    pub health: [i32; 2],
    pub hostile: bool,
    pub record: String,
    pub made: bool,
    pub friend: bool,
    pub strikes: u32,
    pub striking: bool,
}

#[derive(Default)]
pub struct World {
    pub people: BTreeMap<u32, Person>,
    pub marks: BTreeMap<u32, (bool, String, bool)>,
    /// Marcas de mapas que não carregaram: o jogo as tem, e a lista não.
    pub far: BTreeMap<u32, bool>,
    pub place: String,
    /// Na tela de carregamento, ou no menu.
    pub loading: bool,
    pub said: Vec<String>,
    /// Quantas vezes alguém andou e quantas foi levado.
    pub walked: u32,
    pub jumped: u32,
    ways: HashMap<u32, (Way, Instant)>,
    asked: Option<(Make, Instant)>,
    born: Option<u32>,
    count: u32,
}

impl World {
    pub fn me(&mut self) -> &mut Person {
        self.people.get_mut(&ME).expect("quem joga")
    }

    pub fn friend(&self) -> Option<(u32, Person)> {
        let mut all = self.people.iter().filter(|(_, p)| p.friend);
        all.next().map(|(id, p)| (*id, p.clone()))
    }

    pub fn strike(&mut self, id: u32, lost: i32) {
        if let Some(p) = self.people.get_mut(&id) {
            let least = i32::from(p.friend);
            p.health[0] = (p.health[0] - lost).max(least);
        }
    }

    fn live(&mut self, seconds: f32) {
        let now = Instant::now();
        self.ways
            .retain(|_, (_, at)| now - *at < Duration::from_millis(300));
        for (id, (way, _)) in &self.ways {
            if let Some(p) = self.people.get_mut(id) {
                p.at[0] += way.ahead[0] * PACE * seconds;
                p.at[2] += way.ahead[1] * PACE * seconds;
                p.yaw = way.yaw;
                self.walked += u32::from(way.ahead != [0.0; 2]);
            }
        }
        let ready = |(_, at): &mut (Make, Instant)| now - *at > Duration::from_millis(60);
        if let Some((make, _)) = self.asked.take_if(ready) {
            let id = FIRST_MADE + self.count;
            self.count += 1;
            let made = Person {
                at: make.at,
                yaw: make.yaw,
                health: [326, 326],
                hostile: true,
                record: make.record,
                made: true,
                ..Person::default()
            };
            self.people.insert(id, made);
            self.born = Some(id);
        }
    }
}

#[derive(Clone, Default)]
pub struct Fake(Arc<Mutex<World>>);

impl Fake {
    pub fn world(&self) -> MutexGuard<'_, World> {
        self.0.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

impl Engine for Fake {
    fn make(&mut self, make: &Make) -> Result<(), String> {
        let mut w = self.world();
        if w.asked.is_some() {
            return Err("ocupado".into());
        }
        (w.asked, w.born) = (Some((make.clone(), Instant::now())), None);
        Ok(())
    }
    fn made(&mut self) -> Option<u32> {
        self.world().born.take()
    }
    fn befriend(&mut self, id: u32) {
        if let Some(p) = self.world().people.get_mut(&id) {
            (p.friend, p.hostile) = (true, false);
        }
    }
    fn remove(&mut self, id: u32) {
        assert_ne!(id, ME);
        let gone = self.world().people.remove(&id);
        assert!(gone.is_none_or(|p| p.made), "só o que criamos some");
    }
    fn steer(&mut self, id: u32, way: Way) {
        self.world().ways.insert(id, (way, Instant::now()));
    }
    fn place(&mut self, id: u32, at: [f32; 3], yaw: f32) {
        let mut w = self.world();
        w.jumped += 1;
        if let Some(p) = w.people.get_mut(&id) {
            (p.at, p.yaw) = (at, yaw);
        }
    }
    fn strike(&mut self, id: u32) {
        if let Some(p) = self.world().people.get_mut(&id) {
            p.strikes += 1;
        }
    }
    fn set_health(&mut self, id: u32, health: i32) {
        if let Some(p) = self.world().people.get_mut(&id) {
            p.health[0] = health;
        }
    }
    fn add_health(&mut self, id: u32, by: i32) {
        if let Some(p) = self.world().people.get_mut(&id) {
            p.health[0] = (p.health[0] + by).clamp(0, p.health[1]);
        }
    }
    fn marks(&mut self) -> Option<Vec<Mark>> {
        let w = self.world();
        let mark = |(id, (milestone, name, on)): (&u32, &(bool, String, bool))| Mark {
            id: *id,
            milestone: *milestone,
            name: name.clone(),
            on: *on,
        };
        (!w.loading).then(|| w.marks.iter().map(mark).collect())
    }
    fn raise(&mut self, ids: &[u32]) -> Result<Vec<(u32, bool)>, String> {
        let mut w = self.world();
        if w.loading {
            return Err("carregando".into());
        }
        let mut one = |id: u32| {
            let near = w.marks.get_mut(&id).map(|m| &mut m.2);
            match near {
                Some(on) => *on = true,
                None => match w.far.get_mut(&id) {
                    Some(on) => *on = true,
                    None => return (id, false),
                },
            }
            (id, true)
        };
        Ok(ids.iter().map(|id| one(*id)).collect())
    }
    fn saves(&self) -> Option<String> {
        std::env::var("MODBRIDGE_SAVES_FALSOS").ok()
    }
    fn say(&mut self, text: &str) {
        self.world().said.push(text.into());
    }
}

fn state(id: u32, p: &Person, place: &str) -> EntityState {
    let yes = |on| Value {
        kind: Some(Kind::BoolValue(on)),
    };
    let tags = match (id == ME, p.hostile) {
        (true, _) => vec!["player".to_string(), "local".into()],
        (false, true) => vec!["npc".into(), "hostile".into()],
        (false, false) => vec!["npc".into()],
    };
    let [x, y, z] = p.at.map(f64::from);
    EntityState {
        r#ref: Some(EntityRef {
            game: GAME_ID.into(),
            session: String::new(),
            id: entity_id(id),
        }),
        r#type: if id == ME { "player" } else { "c1430" }.into(),
        name: p.name.clone(),
        position: Some(Vec3 { x, y, z }),
        rotation: Some(Rotation {
            yaw: p.yaw,
            ..Rotation::default()
        }),
        health: p.health[0].into(),
        max_health: p.health[1].into(),
        alive: p.health[0] > 0,
        world: place.into(),
        tags,
        extra: HashMap::from([
            ("dynamic".into(), yes(p.made)),
            ("record".into(), string_value(&p.record)),
        ]),
        ..EntityState::default()
    }
}

/// O jogo aberto e ligado a um bridge.
pub struct Game {
    pub fake: Fake,
    stop: Arc<AtomicBool>,
    thread: Option<std::thread::JoinHandle<()>>,
}

impl Drop for Game {
    fn drop(&mut self) {
        self.stop.store(true, Relaxed);
        if let Some(t) = self.thread.take() {
            let _ = t.join();
        }
    }
}

impl Game {
    pub fn open(address: String, capabilities: &[&str], world: World) -> Self {
        let fake = Fake(Arc::new(Mutex::new(world)));
        let stop = Arc::new(AtomicBool::new(false));
        let capabilities: Vec<_> = (capabilities.iter())
            .map(|name| Capability {
                name: (*name).into(),
                version: 1,
                params: HashMap::new(),
            })
            .collect();
        let (game, end) = (fake.clone(), stop.clone());
        let thread = std::thread::spawn(move || play(address, capabilities, game, &end));
        Self {
            fake,
            stop,
            thread: Some(thread),
        }
    }
}

fn play(address: String, capabilities: Vec<Capability>, mut game: Fake, stop: &AtomicBool) {
    let id = Identity {
        game: GAME_ID.into(),
        game_version: "1.15.2".into(),
        shim_version: "teste".into(),
        instance_id: "jogo-de-mentira".into(),
        side: Side::Both,
        process_id: std::process::id(),
    };
    let link = Link::start(id, address, true, capabilities, HashMap::new());
    let (mut coop, mut tracker, mut before) = (Coop::default(), Tracker::default(), Vec::new());
    let (began, mut last, mut connected) = (Instant::now(), Instant::now(), false);
    while !stop.load(Relaxed) {
        let (people, now, place, about) = {
            let mut w = game.world();
            w.live(last.elapsed().as_secs_f32());
            last = Instant::now();
            let shown = !w.loading;
            // A pessoa vem primeiro.
            let mut all: Vec<_> = w.people.iter().filter(|_| shown).collect();
            all.sort_by_key(|(id, _)| **id != ME);
            let someone = |(id, p): &(&u32, &Person)| Someone {
                id: **id,
                player: **id == ME,
                at: p.at,
                yaw: p.yaw,
                health: p.health,
                striking: p.striking,
            };
            let people: Vec<_> = all.iter().map(someone).collect();
            let now: Vec<_> = (all.iter())
                .map(|(id, p)| state(**id, p, &w.place))
                .collect();
            let about = WorldState {
                world: w.place.clone(),
                save_id: "Teste#3".into(),
                ..WorldState::default()
            };
            (people, now, w.place.clone(), about)
        };
        let ms = began.elapsed().as_millis() as i64 + 1;
        let was = std::mem::replace(&mut connected, link.state() == STATE_CONNECTED);
        if was && !connected {
            coop.reset(&mut game);
        }
        while let Some(frame) = link.poll_coop_poses() {
            coop.incoming(&frame, ms);
        }
        while let Some(command) = link.poll_command() {
            let result = match &command.op {
                Some(Op::Coop(r)) => coop.answer(&mut game, &command, r, &people, ms),
                Some(Op::GetWorld(_)) => Some(CommandResult {
                    request_id: command.request_id,
                    payload: Some(Payload::World(about.clone())),
                    ..CommandResult::default()
                }),
                Some(Op::Chat(c)) => {
                    game.say(&c.message);
                    Some(mb_shim::link::plain_result(
                        command.request_id,
                        mb_shim::v1::ResultCode::Ok,
                        "",
                    ))
                }
                _ => Some(reading::answer(&command, &now)),
            };
            result.into_iter().for_each(|r| link.send_result(r));
        }
        let out = coop.tick(&mut game, &people, &place, ms);
        out.results.into_iter().for_each(|r| link.send_result(r));
        out.events.into_iter().for_each(|e| link.emit_event(e));
        if let Some(frame) = out.poses {
            link.send_coop_poses(frame);
        }
        if connected {
            if !before.is_empty() && !now.is_empty() {
                for event in reading::events(&before, &now) {
                    link.emit_event(event);
                }
            }
            before.clone_from(&now);
            if let Some(snapshot) = tracker.diff(now, link.take_resync()) {
                link.send_snapshot(snapshot);
            }
        }
        std::thread::sleep(Duration::from_millis(12));
    }
    coop.reset(&mut game);
}

pub const HOLLOW: u32 = 0x1004_0044;
pub const KNIGHT: u32 = 0x1004_0048;
pub const BOSS: u32 = 14_000_800;
pub const FIRE: u32 = 14_000_001;
pub const DOOR: u32 = 64_000_250;
/// Uma porta de um mapa que só um dos dois carregou.
pub const FAR_DOOR: u32 = 63_100_251;

/// O começo do jogo: dois inimigos, um chefe por vencer, uma fogueira e uma porta.
pub fn start(name: &str, x: f32) -> World {
    let person = |name: &str, x: f32, health: i32| Person {
        name: name.into(),
        at: [x, 0.0, 0.0],
        health: [health, health],
        ..Person::default()
    };
    let enemy = |x: f32| Person {
        hostile: true,
        record: "c1430:143040".into(),
        ..person("Vazio", x, 400)
    };
    let mark = |id, milestone, name: &str| (id, (milestone, name.to_string(), false));
    World {
        people: [
            (ME, person(name, x, 454)),
            (HOLLOW, enemy(8.0)),
            (KNIGHT, enemy(30.0)),
        ]
        .into(),
        marks: [
            mark(BOSS, true, "Iudex Gundyr"),
            mark(FIRE, true, "Cemitério das Cinzas"),
            mark(DOOR, false, "Porta (Cemitério das Cinzas)"),
        ]
        .into(),
        far: [(FAR_DOOR, false)].into(),
        place: "m40_00".into(),
        ..World::default()
    }
}
