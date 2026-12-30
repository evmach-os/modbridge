//! O co-op neste jogo ([`mb_coop`]): o corpo de cada amigo é um personagem do próprio jogo que não decide nada, com a aparência dele, que
//! segue as poses e os movimentos dele. Os inimigos são os de quem hospeda: o mesmo tem o mesmo número nos dois computadores, e o daqui
//! faz o que o de lá faz. O saque é o de cada jogo.

pub mod area;
mod body;
mod fallen;
mod foes;
mod ground;
mod hurt;
mod moves;
mod story;
mod things;
mod weapon;

use std::collections::HashMap;
use std::sync::OnceLock;
use std::time::Instant;

use mb_coop::{Act, Engine, Gaze, Ground, Make, Mark, Pose, Rules, Someone, View, offered};
use mb_loader::filelog::FileLog;
use mb_re_types::db::Db;
use mb_shim::session::{Fault, capability};
use mb_shim::v1::{
    Capability, Command, CoopPoseFrame, CoopRequest, Event, Value, command_result::Payload,
    value::Kind,
};
use mb_vr_d3d12::notice;
use mb_vr_hands::pad::button;

use crate::link::{Being, GAME, Is, Remake, yaw};
use body::Body;
pub use fallen::watching;
use moves::Tracker;

/// `CoopPoseFlag`: mirando e agachado.
const AIMING: u32 = 32;
const CROUCHED: u32 = 4;
/// O corpo de um amigo não perde vida aqui: quem o fere são os inimigos do jogo dele.
const WHOLE: i32 = 1000;
/// O mais rápido que alguém anda aqui, em m/s: no carrinho da mina, no barco e na moto de água.
const FASTEST: f64 = 25.0;
/// H, a tecla de voltar para o lado de quem hospeda.
const CALL_KEY: u16 = b'H' as u16;

const RULES: Rules = Rules {
    game: GAME,
    saves: "*.bin",
    unlisted: |id| things::is_from_elsewhere(id) || story::is_story(id),
    guided: true,
    mirrored: true,
    around: 0.0,
};

pub fn capabilities() -> Vec<Capability> {
    let number = |n| Value {
        kind: Some(Kind::DoubleValue(n)),
    };
    let is = |on| Value {
        kind: Some(Kind::BoolValue(on)),
    };
    // O saque é o de cada jogo, e as áreas se ligam: a sala vale no mapa inteiro.
    let combat = [
        ("loot_remove", is(false)),
        ("experience", is(false)),
        ("guest_quest_items", is(false)),
        ("respawn", is(true)),
        ("whole_map", is(true)),
    ];
    vec![
        capability("coop.pose", &[("max_speed_mps", number(FASTEST))]),
        capability("coop.puppet", &[("looks", offered(&body::looks()))]),
        capability("coop.combat", &combat),
        // Quem entra recebe o que quem hospeda já abriu.
        capability("coop.progress", &[("host_base", is(true))]),
    ]
}

static LOG: OnceLock<FileLog> = OnceLock::new();

pub fn log(to: &FileLog) {
    _ = LOG.set(to.clone());
}

fn tell(text: &str) {
    if let Some(log) = LOG.get() {
        log.line(format!("co-op: {text}"));
    }
}

/// As funções do jogo que o co-op usa.
pub struct Tools {
    body: body::Calls,
    moves: moves::Calls,
    weapon: weapon::Calls,
    things: things::Calls,
    story: story::Calls,
    fallen: fallen::Calls,
    hurt: hurt::Calls,
    rays: ground::Rays,
}

/// O que a sala mudou neste jogo: os corpos dos amigos, pelo número que o jogo deu a cada um, os inimigos divididos, o mundo e a queda.
#[derive(Default)]
struct Friends {
    all: HashMap<u32, Body>,
    /// Pedido ao jogo, ainda sem corpo.
    making: Option<(u32, [f32; 3], f32, Instant)>,
    foes: foes::Foes,
    /// Que inimigo daqui persegue que amigo.
    prey: HashMap<u32, u32>,
    things: things::Things,
    story: story::Story,
    fallen: fallen::Fallen,
    hurt: mb_coop::Hurt,
}

/// A sala e tudo o que é dela.
pub struct Club {
    room: mb_coop::Club,
    tools: Tools,
    friends: Friends,
    /// Os movimentos de quem joga e dos inimigos, para notar os que recomeçam.
    mine: Tracker,
    gun: mb_coop::Gun,
    theirs: HashMap<u32, Tracker>,
    warm: bool,
}

type Said = Result<Option<Payload>, Fault>;

impl Club {
    pub fn find(types: &Db) -> Result<Self, String> {
        Ok(Self {
            room: mb_coop::Club::new(RULES),
            tools: Tools {
                body: body::Calls::find(types)?,
                moves: moves::Calls::find(types)?,
                weapon: weapon::Calls::find(types)?,
                things: things::Calls::find(types)?,
                story: story::Calls::find(types)?,
                fallen: fallen::Calls::find(types)?,
                hurt: hurt::Calls::find(types)?,
                rays: ground::Rays::find(types)?,
            },
            friends: Friends::default(),
            mine: Tracker::default(),
            gun: mb_coop::Gun::default(),
            theirs: HashMap::new(),
            warm: false,
        })
    }

    pub fn is_open(&self) -> bool {
        self.room.is_open()
    }

    pub fn answer(
        &mut self,
        game: &mut Remake,
        command: &Command,
        request: &CoopRequest,
    ) -> Option<Said> {
        let all = self.people(game);
        let mut hands = Hands::new(game, &self.tools, &mut self.friends);
        self.room.answer(&mut hands, command, request, &all)
    }

    pub fn step(&mut self, game: &mut Remake) -> Vec<(u64, Said)> {
        if !self.warm && game.is_playing() {
            self.warm = true;
            let begun = Instant::now();
            game.warm(body::sheet(""));
            tell(&format!("corpo preparado em {:?}", begun.elapsed()));
        }
        // Uma cena é do jogo: a lista dos amigos sai da frente, e os avisos novos esperam ela acabar.
        notice::hold(game.in_scene());
        let free = self.is_open() && game.is_playing() && !game.in_scene();
        notice::mates(if free { self.seen() } else { Vec::new() });
        let waiting = self.friends.making.is_some();
        if !self.is_open() && self.friends.all.is_empty() && !waiting {
            return Vec::new();
        }
        let all = self.people(game);
        // As áreas se ligam, e quem está noutra continua sendo visto.
        let place = game.region();
        game.friends = self.friends.areas(&self.room);
        let mut hands = Hands::new(game, &self.tools, &mut self.friends);
        let late = self.room.step(&mut hands, &all, &place);
        self.friends.step(game, &self.tools);
        late
    }

    /// Os amigos, como aparecem na tela.
    fn seen(&self) -> Vec<notice::Mate> {
        let all = self.room.mates().into_iter();
        all.map(|m| notice::Mate {
            name: m.name,
            life: m.life,
        })
        .collect()
    }

    /// O jogo já carregou este lugar?
    pub fn has(&self, game: &Remake, place: [f32; 3]) -> bool {
        let ground = ground::Here {
            rays: &self.tools.rays,
            context: game.context(),
        };
        mb_coop::loaded(&ground, place)
    }

    pub fn news(&mut self) -> Vec<Event> {
        self.room.news()
    }

    pub fn poses(&mut self, arrived: &[CoopPoseFrame]) -> Option<CoopPoseFrame> {
        self.room.poses(arrived)
    }

    pub fn close(&mut self, game: &mut Remake) {
        notice::close();
        let mut hands = Hands::new(game, &self.tools, &mut self.friends);
        self.room.close(&mut hands);
        self.friends.end(game, &self.tools);
    }

    fn people(&mut self, game: &Remake) -> Vec<Someone> {
        if !game.is_playing() {
            return Vec::new();
        }
        let all = game.everyone();
        self.theirs
            .retain(|code, _| all.iter().any(|b| b.code == *code));
        let mut people = Vec::new();
        for b in &all {
            people.extend(self.someone(game, b));
        }
        people
    }

    fn someone(&mut self, game: &Remake, b: &Being) -> Option<Someone> {
        let (c, (at, turn)) = (game.context(), game.place(b));
        let mut one = Someone {
            id: b.code,
            at,
            yaw: yaw(turn),
            health: [WHOLE; 2],
            ..Someone::default()
        };
        if self.friends.all.contains_key(&b.code) {
            return Some(one);
        }
        one.health = game.life(b)?;
        match b.is {
            Is::Player => {
                let doing = self.tools.body.doing(c, b.who);
                one.player = true;
                one.attacking = doing.attacking;
                let flag = |on, bit| if on { bit } else { 0 };
                one.flags = flag(doing.aiming, AIMING) | flag(doing.crouched, CROUCHED);
                one.hand = game.weapon(b);
                let rounds = game.rounds(b);
                one.striking = self.gun.fired(&one.hand, rounds, doing.shooting);
                one.busy = game.in_scene();
                if self.friends.fallen.down {
                    one.health[0] = 0;
                }
                if self.room.is_open() {
                    let seen = self.tools.moves.seen(c, b.who, u32::MAX);
                    one.asks = moves::write(&self.mine.follow(seen));
                    if let Some(doors) = self.friends.things.doors_text() {
                        one.asks = format!("{} {doors}", one.asks);
                    }
                    one.asks = format!("{} {}", one.asks, area::write(game.area(b)));
                }
            }
            Is::Foe => {
                one.alert = game.aware(b);
                if self.room.is_open() {
                    let seen = self.tools.moves.seen(c, b.who, 1);
                    let now = self.theirs.entry(b.code).or_default().follow(seen);
                    // Todo movimento dele conta: o do outro jogo o repete.
                    let which = now.first().and_then(moves::number);
                    one.striking = which.is_some();
                    one.blow = which.unwrap_or_default().to_string();
                }
            }
            Is::Partner | Is::Person => {}
        }
        Some(one)
    }
}

impl Friends {
    /// Onde está cada amigo no jogo dele, e a área, se ele já a disse. O corpo daqui pode ter ficado para trás.
    fn areas(&self, room: &mb_coop::Club) -> Vec<([f32; 3], Option<i32>)> {
        let at = |id: &u32, b: &Body| room.whereabouts(*id).unwrap_or(b.pose.at);
        self.all.iter().map(|(id, b)| (at(id, b), b.area)).collect()
    }

    /// Um quadro.
    fn step(&mut self, game: &Remake, tools: &Tools) {
        if !game.is_playing() {
            return;
        }
        let (all, c) = (game.everyone(), game.context());
        let Some(me) = all.iter().find(|b| b.is == Is::Player) else {
            return;
        };
        for (code, body) in &mut self.all {
            if let Some(b) = all.iter().find(|b| b.code == *code) {
                body.follow(c, tools, me.who, b.who);
            }
        }
        let up = self.all.values().filter(|b| !b.is_down());
        let friends: Vec<_> = up.map(|b| b.pose.at).collect();
        let standing = (!self.fallen.down).then_some(me);
        (self.foes).step(game, &all, standing, &friends, &tools.moves, |b, pose| {
            _ = tools.body.put_who(c, b.who, pose);
        });
        let opened: Vec<u32> = (self.all.values().filter(|b| !b.is_down()))
            .flat_map(|b| b.doors.iter().copied())
            .collect();
        self.things.push(c, &tools.things, &friends, &opened);
        let free = !self.fallen.down && !game.in_scene();
        if let Some(what) = self.story.step(c, &tools.story, free) {
            tell(&what);
            notice::say(&what);
        }
        self.fallen.step(game, &tools.fallen, &tools.moves, me);
        self.share_out(game, &all, me);
    }

    /// Os inimigos que são deste jogo vão atrás de quem está mais perto. O jogo só os manda atrás de quem joga aqui.
    fn share_out(&mut self, game: &Remake, all: &[Being], me: &Being) {
        let up = self.all.iter().filter(|(_, b)| !b.is_down());
        let friends: Vec<_> = up.map(|(code, b)| (*code, b.pose.at)).collect();
        let place = (!self.fallen.down).then(|| game.place(me).0);
        let old = std::mem::take(&mut self.prey);
        for foe in all.iter().filter(|b| b.is == Is::Foe) {
            let before = old.get(&foe.code).copied();
            let mine = !self.foes.knows(foe.code);
            let to = mine.then(|| mb_coop::prey(game.place(foe).0, place, &friends, before));
            let friend = to.flatten();
            if let Some(b) = friend.and_then(|f| all.iter().find(|b| b.code == f)) {
                // Quem está distraído também nota um amigo ao lado dele.
                if !game.redirect(foe, b)
                    && game.life(foe).is_some_and(|l| l[0] > 0)
                    && mb_coop::notices(game.place(foe).0, game.place(b).0)
                {
                    game.point_out(foe, b);
                }
                self.prey.insert(foe.code, b.code);
            } else if self.fallen.down {
                // Quem caiu não é mais alvo: a luta segue com os outros.
                game.forget(foe, me);
            } else if before.is_some() {
                game.redirect(foe, me);
            }
        }
    }

    /// Fim da sala: o jogo volta a ser só de quem joga aqui.
    fn end(&mut self, game: &Remake, tools: &Tools) {
        let all = game.everyone();
        self.foes.end(game, &all, &tools.moves);
        self.things.forget();
        self.story.forget();
        if let Some(me) = all.iter().find(|b| b.is == Is::Player) {
            self.fallen.end(game, &tools.fallen, &tools.moves, me);
            for (foe, _) in self.prey.drain() {
                if let Some(foe) = all.iter().find(|b| b.code == foe) {
                    game.redirect(foe, me);
                }
            }
        }
    }
}

struct Hands<'a> {
    game: &'a mut Remake,
    tools: &'a Tools,
    friends: &'a mut Friends,
    ground: ground::Here<'a>,
}

impl<'a> Hands<'a> {
    fn new(game: &'a mut Remake, tools: &'a Tools, friends: &'a mut Friends) -> Self {
        let ground = ground::Here {
            rays: &tools.rays,
            context: game.context(),
        };
        Self {
            game,
            tools,
            friends,
            ground,
        }
    }

    fn being(&self, id: u32) -> Option<Being> {
        self.game.everyone().into_iter().find(|b| b.code == id)
    }
}

impl Engine for Hands<'_> {
    fn make(&mut self, make: &Make) -> Result<(), String> {
        let sheet = if make.record.is_empty() {
            body::sheet(&make.look).to_string()
        } else {
            body::sheet_of(&make.record).ok_or("não sei criar esse personagem")?
        };
        let made = self.game.create(&sheet, make.at, make.yaw);
        let made = made.map_err(|(_, why)| why)?;
        tell(&format!("pedido do corpo: {:?}", self.game.took()));
        self.friends.making = Some((made, make.at, make.yaw, Instant::now()));
        if make.record.is_empty() {
            let pose = Pose {
                at: make.at,
                yaw: make.yaw,
                ..Pose::default()
            };
            self.friends.all.insert(made, Body::new(pose));
        }
        Ok(())
    }

    fn made(&mut self) -> Option<u32> {
        let (id, at, yaw, since) = self.friends.making?;
        // O jogo o faz nascer no centro do mapa.
        self.game.warp(&self.being(id)?, at, Some(yaw));
        self.friends.making = None;
        tell(&format!(
            "criou {id:#010x} em {} ms",
            since.elapsed().as_millis()
        ));
        Some(id)
    }

    fn befriend(&mut self, _: u32) {}

    fn remove(&mut self, id: u32) {
        let ours = self.friends.all.remove(&id).is_some();
        if let Some(b) = self.being(id).filter(|b| b.is != Is::Player) {
            let c = self.game.context();
            if let Some(body) = self.tools.body.body_of(c, b.who).filter(|_| ours) {
                self.tools.weapon.drop(c, body);
            }
            self.game.dismiss(&b);
        }
    }

    fn guide(&mut self, id: u32, pose: &Pose) {
        if let Some(f) = self.friends.all.get_mut(&id) {
            f.guide(*pose);
        } else {
            self.friends.foes.guide(id, pose);
        }
    }

    fn fetch(&mut self, place: Option<[f32; 3]>) {
        self.game.wanted = place;
    }

    fn place(&mut self, id: u32, at: [f32; 3], yaw: f32) {
        if let Some(b) = self.being(id) {
            self.game.warp(&b, at, Some(yaw));
        }
    }

    /// O tiro do amigo já vem com os movimentos dele; faltam o clarão e o som.
    fn strike(&mut self, id: u32) {
        if let Some(f) = self.friends.all.get_mut(&id) {
            f.shoot();
        }
    }

    fn blow(&mut self, id: u32, which: &str) {
        if self.friends.all.contains_key(&id) {
            self.strike(id);
        } else if let Ok(which) = which.parse() {
            self.friends.foes.play(id, which);
        }
    }

    fn ask(&mut self, id: u32, what: &str) {
        if let Some(f) = self.friends.all.get_mut(&id) {
            f.ask(what);
        }
    }

    fn equip(&mut self, id: u32, hand: &str) {
        if let Some(f) = self.friends.all.get_mut(&id) {
            f.equip(hand);
        }
    }

    fn provoke(&mut self, id: u32, by: u32) {
        let down = self.friends.all.get(&by).is_some_and(Body::is_down);
        if let Some((foe, friend)) = self.being(id).zip(self.being(by))
            && !down
        {
            self.game.point_out(&foe, &friend);
        }
    }

    fn fell(&mut self, id: u32) {
        if let Some(f) = self.friends.all.get_mut(&id) {
            f.fall();
        }
    }

    fn hold(&mut self, on: bool) {
        self.friends.fallen.hold(on);
    }

    fn release(&mut self, place: &str) {
        self.friends.fallen.release(place);
    }

    fn home(&self) -> Option<String> {
        self.friends.fallen.home()
    }

    fn resting(&self) -> Option<String> {
        self.friends.fallen.resting()
    }

    fn watch(&mut self, view: Option<View>) {
        fallen::watch(view);
    }

    fn gaze(&mut self) -> Gaze {
        fallen::gaze()
    }

    fn calling(&mut self) -> bool {
        const BOTH: u16 = button::L3 | button::R3;
        crate::pad::now().buttons & BOTH == BOTH || crate::pad::key(CALL_KEY)
    }

    fn call_button(&self) -> &'static str {
        "segure os dois analógicos, ou a tecla H"
    }

    fn act(&mut self, id: u32) -> Option<(Act, String)> {
        match story::is_story(id) {
            true => story::act(id),
            false => self.friends.things.act(id),
        }
    }

    fn ground(&self) -> Option<&dyn Ground> {
        Some(&self.ground)
    }

    fn set_health(&mut self, id: u32, health: i32) {
        if let Some(b) = self.being(id) {
            self.friends.foes.told(id, health);
            if health <= 0 && b.is == Is::Foe {
                // Para cair, ele precisa das próprias ações de volta.
                (self.tools.moves).think(self.game.context(), b.who, true);
            }
            _ = self.game.change(&b, "health", health.into());
        }
    }

    fn add_health(&mut self, id: u32, by: i32) {
        let now = self.being(id).and_then(|b| self.game.life(&b));
        let Some([now, _]) = now.filter(|n| n[0] > 0) else {
            return;
        };
        self.set_health(id, now + by);
        // Só o golpe de um amigo tira vida por aqui, e só no jogo de quem manda no inimigo.
        let hurt = by < 0 && now + by > 0 && !self.friends.foes.knows(id);
        if hurt && self.friends.hurt.may(id, Instant::now()) {
            let foe = self.being(id).filter(|b| b.is == Is::Foe);
            foe.map(|b| self.tools.hurt.wince(self.game.context(), b.who));
        }
    }

    fn marks(&mut self) -> Option<Vec<Mark>> {
        let (c, game) = (self.game.context(), &mut *self.game);
        let (friends, tools) = (&mut *self.friends, self.tools);
        game.is_playing().then(|| {
            let mut all = (friends.things).marks(c, &tools.things, |item| game.name_of(item));
            all.extend(friends.story.marks(c, &tools.story));
            all
        })
    }

    fn waits(&self, id: u32) -> bool {
        match story::is_story(id) {
            true => self.friends.story.waits(id),
            false => self.friends.things.waits(id),
        }
    }

    fn raise(&mut self, ids: &[u32]) -> Result<Vec<(u32, bool)>, String> {
        let (c, all) = (self.game.context(), self.game.everyone());
        let me = all.iter().find(|b| b.is == Is::Player);
        let me = me.ok_or("não há partida aberta")?.who;
        let (things, calls) = (&mut self.friends.things, &self.tools.things);
        let done = ids
            .iter()
            .map(|id| {
                let ok = match story::is_story(*id) {
                    true => self.friends.story.raise(c, &self.tools.story, *id),
                    false => things.raise(c, calls, me, *id),
                };
                (*id, ok)
            })
            .collect();
        things.settle(c, calls);
        Ok(done)
    }

    fn saves(&self) -> Option<String> {
        crate::saves::in_use().map(|dir| dir.display().to_string())
    }

    fn say(&mut self, text: &str) {
        tell(text);
        notice::say(text);
    }

    fn note(&mut self, text: &str) {
        tell(text);
    }
}
