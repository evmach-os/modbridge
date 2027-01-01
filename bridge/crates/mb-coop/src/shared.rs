//! Prova de ponta a ponta, sem jogo: três computadores, cada um com o jogo dele, o mesmo código da DLL e uma rede ruim entre eles. Os jogos
//! são de mentira: um inimigo anda até quem persegue e golpeia, e um aliado anda atrás de quem hospeda.

use std::collections::{BTreeMap, HashMap};
use std::time::{Duration, Instant};

use mb_shim::v1::coop_request::Action;
use mb_shim::v1::{
    Command, CoopGuard, CoopLife, CoopPoseFrame, CoopPuppetAction, CoopPuppetBind,
    CoopPuppetRemove, CoopPuppetSpawn, CoopRequest, CoopShare, CoopStream, CoopTerms, CoopUnshare,
    Event, value::Kind,
};

use crate::*;

const FRAME_MS: i64 = 16;
const FOE: u32 = 50;
const PAL: u32 = 60;
const FOE_KEY: u32 = 1 << 24 | 0x100;
const PAL_KEY: u32 = 1 << 24 | 0x10;

fn apart(a: [f32; 3], b: [f32; 3]) -> f32 {
    (a[0] - b[0]).hypot(a[2] - b[2])
}

#[derive(Clone, Debug, Default)]
struct Body {
    at: [f32; 3],
    health: i32,
    /// A vida cheia; zero = mil.
    most: i32,
    friend: bool,
    /// O movimento, e em que quadro está.
    blow: u32,
    frame: f32,
}

struct Game {
    now: Instant,
    host: bool,
    /// Uma versão antiga do conector não conhece o empréstimo.
    old: bool,
    /// O jogo anda por ordens ([`Rules::guided`] falso): o rumo do inimigo, até quando vale, e o golpe pedido.
    walks: bool,
    course: Option<([f32; 2], Instant)>,
    all: BTreeMap<u32, Body>,
    twins: HashMap<u32, Twin>,
    wanted: HashMap<u32, (u32, Option<Tempo>)>,
    /// Quem o jogo daqui moveu neste quadro.
    ours: bool,
    made: Option<u32>,
    count: u32,
    pal: Option<Ally>,
    orders: u32,
    laid: u32,
    strikes: bool,
    /// As baixas que este jogo contou, e se a do inimigo de agora já entrou.
    defeats: u32,
    done: bool,
}

impl Engine for Game {
    fn make(&mut self, make: &Make) -> Result<(), String> {
        self.count += 1;
        let body = Body {
            at: make.at,
            health: 1_000,
            friend: true,
            ..Body::default()
        };
        self.all.insert(100 + self.count, body);
        self.made = Some(100 + self.count);
        Ok(())
    }
    fn made(&mut self) -> Option<u32> {
        self.made.take()
    }
    fn befriend(&mut self, _: u32) {}
    fn remove(&mut self, id: u32) {
        self.all.remove(&id);
    }
    fn place(&mut self, id: u32, at: [f32; 3], _: f32) {
        if self.walks && id != 1 {
            self.all.get_mut(&id).unwrap().at = at;
        }
    }
    fn steer(&mut self, id: u32, way: Way) {
        if id == FOE {
            self.course = Some((way.ahead, self.now + Duration::from_millis(300)));
        }
    }
    fn strike(&mut self, _: u32) {}
    fn guide(&mut self, id: u32, pose: &Pose) {
        if self.all.get(&id).is_some_and(|b| b.friend) {
            self.all.get_mut(&id).unwrap().at = pose.at;
        } else {
            self.twins.entry(id).or_default().guide(*pose, self.now);
        }
    }
    fn blow(&mut self, id: u32, which: &str) {
        if self.walks {
            let foe = self.all.get_mut(&id).unwrap();
            (foe.blow, foe.frame) = (which.parse().unwrap(), 0.0);
            return;
        }
        self.wanted.insert(id, (which.parse().unwrap(), None));
    }
    fn tempo(&mut self, id: u32, tempo: Tempo) {
        if let Some(w) = self.wanted.get_mut(&id) {
            w.1 = Some(tempo);
        }
    }
    fn lead(&mut self, id: u32, led: Led) {
        if !self.old {
            self.twins.entry(id).or_default().lead(led);
        }
    }
    fn fights(&self, id: u32) -> Option<bool> {
        let twin = self.twins.get(&id).filter(|_| !self.old)?;
        Some(twin.fights(self.now))
    }
    fn allies(&mut self) -> Vec<Ally> {
        self.pal.into_iter().collect()
    }
    fn order(&mut self, _: u32, order: AllyOrder) {
        self.orders += 1;
        self.pal.as_mut().unwrap().order = Some(order);
    }
    fn attend(&mut self, _: u32, state: AllyState) {
        // Cair e levantar não vêm de graça: são pedidos ao jogo.
        let pal = self.pal.as_mut().unwrap();
        if ![state, pal.state].contains(&AllyState::Down) {
            pal.state = state;
        }
    }
    fn board(&mut self, _: u32, vehicle: u32) {
        self.pal.as_mut().unwrap().aboard = Some(vehicle);
    }
    fn lay(&mut self, _: u32, down: bool) {
        self.laid += 1;
        self.pal.as_mut().unwrap().state = if down {
            AllyState::Down
        } else {
            AllyState::Following
        };
    }
    fn set_health(&mut self, id: u32, health: i32) {
        if let Some(t) = self.twins.get_mut(&id) {
            t.told(health);
        }
        let Some(b) = self.all.get_mut(&id) else {
            return;
        };
        let falls = b.health > 0 && health <= 0;
        b.health = health;
        if falls {
            self.count_it();
        }
    }
    fn add_health(&mut self, id: u32, by: i32) {
        let now = self.all.get(&id).map_or(0, |b| b.health);
        if now > 0 {
            self.set_health(id, (now + by).max(0));
        }
    }
    fn uncounted(&mut self, id: u32) {
        assert!(self.all[&id].health > 0, "ele já caiu");
        self.done = true;
    }
    fn toughen(&mut self, id: u32, [now, most]: [i32; 2], _: i32) -> bool {
        self.set_health(id, now);
        self.all.get_mut(&id).unwrap().most = most;
        true
    }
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

impl Body {
    fn whole(&self) -> i32 {
        if self.most > 0 { self.most } else { 1_000 }
    }
}

impl Game {
    fn read(&self) -> Vec<Someone> {
        let one = |(id, b): (&u32, &Body)| {
            let moves = matches!(*id, FOE | PAL) && (!self.walks || in_a_blow(self));
            Someone {
                id: *id,
                player: *id == 1,
                attacking: *id == 1 && self.strikes || *id == FOE && in_a_blow(self),
                at: b.at,
                health: [b.health, b.whole()],
                foe: *id == FOE,
                striking: moves,
                blow: if moves {
                    b.blow.to_string()
                } else {
                    String::new()
                },
                phase: (moves && !self.walks).then_some(b.frame),
                alert: (*id == FOE).then_some(true),
                ..Someone::default()
            }
        };
        self.all.iter().map(one).collect()
    }

    /// Como o jogo de verdade: uma vez por inimigo, até ele voltar.
    fn count_it(&mut self) {
        self.defeats += u32::from(!std::mem::replace(&mut self.done, true));
    }

    /// O golpe desta pessoa, no jogo dela: só o que mata aqui o jogo conta sozinho.
    fn hit_foe(&mut self, by: i32) {
        let foe = self.all.get_mut(&FOE).unwrap();
        let alive = foe.health > 0;
        foe.health = (foe.health - by).max(0);
        if alive && foe.health == 0 {
            self.count_it();
        }
    }

    /// Um quadro do jogo que anda por ordens: com um rumo, o inimigo só anda; sem nenhum, a inteligência daqui persegue e golpeia.
    fn walk(&mut self) {
        let step = FRAME_MS as f32 / 1000.0;
        let mut foe = self.all[&FOE].clone();
        if foe.health <= 0 {
            return;
        }
        let course = self.course.filter(|(_, until)| self.now < *until);
        self.ours = course.is_none();
        let near = |b: &Body| (apart(foe.at, b.at), b.at);
        let people = self.all.iter().filter(|(id, _)| **id != FOE);
        let near = people.map(|(_, b)| near(b));
        let (far, to) = near.min_by(|a, b| a.0.total_cmp(&b.0)).unwrap();
        foe.frame += 60.0 * step;
        if foe.frame >= 75.0 {
            let ahead = match course {
                Some((ahead, _)) => ahead,
                None if far > 1.5 => [0, 2].map(|i| (to[i] - foe.at[i]) / far),
                None => [0.0; 2],
            };
            foe.at[0] += ahead[0] * 3.0 * step;
            foe.at[2] += ahead[1] * 3.0 * step;
            if course.is_none() && far <= 2.0 && foe.frame >= 100.0 {
                (foe.blow, foe.frame) = (3_000 + (foe.blow + 1) % 4, 0.0);
            }
        }
        self.all.insert(FOE, foe);
    }

    /// O jogo anda um quadro: 60 quadros de animação por segundo.
    fn live(&mut self) {
        if self.walks {
            return self.walk();
        }
        let step = FRAME_MS as f32 / 1000.0;
        let me = self.all[&1].at;
        let friends: Vec<(u32, [f32; 3])> = (self.all.iter())
            .filter(|(_, b)| b.friend)
            .map(|(id, b)| (*id, b.at))
            .collect();
        let places: Vec<[f32; 3]> = friends.iter().map(|(_, at)| *at).collect();
        self.ours = false;
        let (blow, now) = (in_a_blow(self), self.now);
        if let Some(foe) = self.twins.get_mut(&FOE) {
            foe.strikes(blow, now);
        }
        for id in [FOE, PAL] {
            let Some(mut b) = self.all.get(&id).cloned().filter(|b| b.health > 0) else {
                continue;
            };
            let lead = self.twins.get_mut(&id).map(|t| {
                if id == PAL && !t.is_shared(self.now) {
                    Lead::Here {
                        now_free: false,
                        now_fights: false,
                    }
                } else {
                    let me = (id == FOE).then_some(me);
                    t.step(b.at, b.health, me, &places, self.now)
                }
            });
            let copies = |b: &mut Body| {
                if let Some((which, tempo)) = self.wanted.get(&id) {
                    if b.blow != *which {
                        (b.blow, b.frame) = (*which, 0.0);
                    }
                    if let Some(tempo) = tempo {
                        let fix = tempo.fix(b.frame, 120.0);
                        b.frame = fix.jump.unwrap_or(b.frame) + (fix.pace - 60.0) * step;
                    }
                }
            };
            match lead {
                Some(Lead::Host(p)) => {
                    b.at = p.at;
                    copies(&mut b);
                }
                Some(Lead::React { pose, .. }) => b.at = pose.at,
                _ => {
                    self.ours |= id == FOE;
                    let to = match prey(b.at, Some(me), &friends, None, false) {
                        Some(f) if self.host && id == FOE => self.all[&f].at,
                        _ => me,
                    };
                    let far = apart(b.at, to);
                    let pace = 2.0 * step;
                    if far > 0.8 {
                        b.at[0] += (to[0] - b.at[0]) / far * pace;
                        b.at[2] += (to[2] - b.at[2]) / far * pace;
                    }
                    if b.frame >= 119.0 {
                        (b.blow, b.frame) = (b.blow + 1, -1.0);
                    }
                }
            }
            b.frame = (b.frame + 60.0 * step).min(119.9);
            self.all.insert(id, b);
        }
    }
}

struct Computer {
    coop: Coop,
    game: Game,
    /// Quando a rede dele caiu.
    cut: bool,
}

enum Mail {
    Poses(CoopPoseFrame),
    Ask(Action),
    /// Do convidado a quem hospeda, pelo host C#.
    Event(u32, Box<Event>),
}

struct Net {
    now: i64,
    base: Instant,
    pcs: Vec<Computer>,
    mail: Vec<(i64, usize, Mail)>,
    seed: u32,
    /// Quantos golpes a caminho de quem hospeda ainda se perdem.
    lose_hits: u32,
    /// Quanto se perde, e de quanto é o atraso das poses.
    loss: f32,
    delay_ms: i64,
    hits: Vec<f64>,
    told: i32,
    /// Alguém falou de uma luta emprestada.
    asked: bool,
    /// Por quadro: quem move o inimigo, e onde ele está em cada jogo.
    log: Vec<(i64, Vec<bool>, Vec<[f32; 3]>)>,
}

impl Net {
    fn new(old: &[usize]) -> Self {
        Self::with(old, |_| None)
    }

    fn with(old: &[usize], tape: impl Fn(usize) -> Option<tape::Tape>) -> Self {
        Self::of(old, tape, true)
    }

    fn of(old: &[usize], tape: impl Fn(usize) -> Option<tape::Tape>, guided: bool) -> Self {
        let base = Instant::now();
        let rules = Rules {
            game: "teste",
            saves: "",
            unlisted: |_| false,
            guided,
            mirrored: true,
            around: if guided { 0.0 } else { 35.0 },
            fastest: 0.0,
        };
        let pcs = (0..3).map(|i| {
            let body = |x: f32| Body {
                at: [x, 0.0, 0.0],
                health: 1_000,
                ..Body::default()
            };
            let all = BTreeMap::from([(1, body(i as f32 * 10.0)), (FOE, body(5.0))]);
            Computer {
                coop: Coop::new(rules),
                cut: false,
                game: Game {
                    now: base,
                    host: i == 0,
                    old: old.contains(&i),
                    walks: !guided,
                    course: None,
                    all,
                    twins: HashMap::new(),
                    wanted: HashMap::new(),
                    ours: false,
                    made: None,
                    count: 0,
                    pal: None,
                    orders: 0,
                    laid: 0,
                    strikes: false,
                    defeats: 0,
                    done: false,
                },
            }
        });
        let mut net = Self {
            now: 1_000,
            base,
            pcs: pcs.collect(),
            mail: Vec::new(),
            seed: 7,
            lose_hits: 0,
            loss: 0.08,
            delay_ms: 30,
            hits: Vec::new(),
            told: 1_000,
            asked: false,
            log: Vec::new(),
        };
        for (i, pc) in net.pcs.iter_mut().enumerate() {
            if let Some(tape) = tape(i) {
                pc.coop.record(tape);
            }
        }
        for i in 0..3u32 {
            let at = i as usize;
            net.ask(
                at,
                Action::Stream(CoopStream {
                    enabled: true,
                    period_ms: 20,
                    ..CoopStream::default()
                }),
            );
            net.share(at, (i + 1) << 24 | 1, None);
            for j in (0..3u32).filter(|j| *j != i) {
                net.ask(
                    at,
                    Action::PuppetSpawn(CoopPuppetSpawn {
                        key: (j + 1) << 24 | 1,
                        ..CoopPuppetSpawn::default()
                    }),
                );
            }
        }
        net.share(0, FOE_KEY, Some(FOE));
        for i in 1..3 {
            net.bind(i, FOE_KEY, FOE);
        }
        net
    }

    fn ask(&mut self, at: usize, action: Action) {
        let request = CoopRequest {
            action: Some(action),
            ..CoopRequest::default()
        };
        let pc = &mut self.pcs[at];
        let all = pc.game.read();
        (pc.coop).answer(&mut pc.game, &Command::default(), &request, &all, self.now);
    }

    fn share(&mut self, at: usize, key: u32, who: Option<u32>) {
        self.ask(
            at,
            Action::Share(CoopShare {
                key,
                entity_id: who.map(entity_id).unwrap_or_default(),
                every: 1,
                ..CoopShare::default()
            }),
        );
    }

    fn bind(&mut self, at: usize, key: u32, id: u32) {
        let entity_id = entity_id(id);
        self.ask(
            at,
            Action::PuppetBind(CoopPuppetBind {
                key,
                entity_id: entity_id.clone(),
            }),
        );
        self.ask(
            at,
            Action::Guard(CoopGuard {
                entity_id,
                enabled: true,
            }),
        );
        // O host C# conta a vida dele logo depois de ligar.
        let there = &self.pcs[0].game.all[&id];
        let life = CoopLife {
            key,
            health: there.health.into(),
            max_health: there.whole().into(),
            dead: there.health <= 0,
            ..CoopLife::default()
        };
        self.ask(at, Action::Life(life));
    }

    fn chance(&mut self) -> f32 {
        self.seed = self.seed.wrapping_mul(1_103_515_245).wrapping_add(12_345);
        (self.seed >> 16 & 0x7FFF) as f32 / 32_768.0
    }

    /// As poses: 8% se perdem, 4% chegam duas vezes, e o atraso oscila.
    fn send(&mut self, to: usize, frame: &CoopPoseFrame) {
        if self.chance() < self.loss {
            return;
        }
        let copies = if self.chance() < 0.04 { 2 } else { 1 };
        for _ in 0..copies {
            let when = self.now + self.delay_ms + (self.chance() * 25.0) as i64;
            self.mail.push((when, to, Mail::Poses(frame.clone())));
        }
    }

    /// Um quadro nos três. `walk` move cada pessoa e bate.
    fn frame(&mut self, play: &mut impl FnMut(i64, usize, &mut Game)) {
        self.now += FRAME_MS;
        let (ready, later) = std::mem::take(&mut self.mail)
            .into_iter()
            .partition::<Vec<_>, _>(|(when, ..)| *when <= self.now);
        self.mail = later;
        for (_, to, mail) in ready {
            match mail {
                Mail::Poses(f) => self.pcs[to].coop.incoming(&f, self.now),
                Mail::Ask(action) => self.ask(to, action),
                Mail::Event(from, e) => self.host(from, &e),
            }
        }
        let instant = self.base + Duration::from_millis(self.now as u64);
        for i in 0..self.pcs.len() {
            let pc = &mut self.pcs[i];
            pc.game.now = instant;
            play(self.now, i, &mut pc.game);
            let all = pc.game.read();
            let out = pc.coop.tick(&mut pc.game, &all, "vila", self.now);
            pc.game.live();
            if pc.cut {
                continue;
            }
            for e in out.events {
                self.mail
                    .push((self.now + 60, 0, Mail::Event(i as u32 + 1, Box::new(e))));
            }
            if let Some(mut f) = out.poses {
                f.peer = i as u32 + 1;
                if pc.game.old {
                    for p in &mut f.poses {
                        assert_eq!(p.fight, 0);
                        (p.led_by, p.phase, p.pace) = (0, 0.0, 0.0);
                    }
                }
                self.asked |= f.poses.iter().any(|p| p.fight != 0);
                // Um convidado só manda o que é dele, como na sala de verdade.
                assert!(i == 0 || f.poses.iter().all(|p| p.key >> 24 == f.peer));
                for to in (0..3).filter(|to| *to != i) {
                    if !self.pcs[to].cut {
                        self.send(to, &f);
                    }
                }
            }
        }
        // O host C# lê a vida a cada 100 ms e conta a todos o que mudou.
        let foe = &self.pcs[0].game.all[&FOE];
        let (life, whole) = (foe.health, foe.whole());
        if self.now / 100 != (self.now - FRAME_MS) / 100 && life != self.told {
            self.told = life;
            for to in 1..self.pcs.len() {
                let life = CoopLife {
                    key: FOE_KEY,
                    health: life.into(),
                    max_health: whole.into(),
                    dead: life <= 0,
                    ..CoopLife::default()
                };
                self.mail
                    .push((self.now + 50, to, Mail::Ask(Action::Life(life))));
            }
        }
        let ours = self.pcs.iter().map(|p| p.game.ours).collect();
        let at = self.pcs.iter().map(|p| p.game.all[&FOE].at).collect();
        self.log.push((self.now, ours, at));
    }

    /// O que o host C# faz com um aviso de um jogo.
    fn host(&mut self, from: u32, e: &Event) {
        let text = |name: &str| match e.data.get(name).and_then(|v| v.kind.clone()) {
            Some(Kind::StringValue(s)) => s,
            _ => String::new(),
        };
        let said = |key: u32| CoopPuppetAction {
            key,
            action: text("action"),
            hand: text("hand"),
        };
        match (e.r#type.as_str(), text("action").as_str()) {
            ("coop.hit", _) if from > 1 => {
                if self.lose_hits > 0 {
                    self.lose_hits -= 1;
                    return;
                }
                let Some(Kind::DoubleValue(damage)) = e.data["amount"].kind.clone() else {
                    panic!("sem dano")
                };
                self.hits.push(damage);
                self.ask(
                    0,
                    Action::Life(CoopLife {
                        entity_id: entity_id(FOE),
                        damage,
                        ..CoopLife::default()
                    }),
                );
            }
            ("coop.action", "ally") if from == 1 => {
                for to in 1..self.pcs.len() {
                    self.mail.push((
                        self.now + 60,
                        to,
                        Mail::Ask(Action::PuppetAction(said(PAL_KEY))),
                    ));
                }
            }
            ("coop.action", "order") => self.ask(0, Action::PuppetAction(said(PAL_KEY))),
            _ => {}
        }
    }

    fn run(&mut self, ms: i64, mut play: impl FnMut(i64, usize, &mut Game)) {
        let end = self.now + ms;
        while self.now < end {
            self.frame(&mut play);
        }
    }

    /// A maior distância entre o inimigo de quem hospeda e o do convidado `i`, desde `from`.
    fn worst(&self, i: usize, from: i64) -> f32 {
        let late = self.log.iter().filter(|(now, ..)| *now >= from);
        late.map(|(_, _, at)| apart(at[0], at[i]))
            .fold(0.0, f32::max)
    }

    /// Por quanto tempo seguido mais de um jogo moveu o inimigo.
    fn both(&self, from: i64) -> i64 {
        let (mut now, mut most) = (0, 0);
        for (when, ours, _) in &self.log {
            let two = *when >= from && ours.iter().filter(|o| **o).count() > 1;
            now = if two { now + FRAME_MS } else { 0 };
            most = most.max(now);
        }
        most
    }
}

/// O golpe do inimigo de mentira: a primeira parte de cada movimento.
fn in_a_blow(g: &Game) -> bool {
    g.all[&FOE].frame < 75.0
}

/// Quem hospeda e um convidado em volta do mesmo inimigo, ora um mais perto, ora o outro, os dois batendo. Devolve quantas vezes ele trocou de
/// dono, e quantas no meio de um golpe.
/// `every` = de quanto em quanto tempo cada um bate.
fn contested(seconds: i64, seed: u32, every: [i64; 2]) -> (usize, usize) {
    let mut net = Net::new(&[]);
    (net.seed, net.loss, net.delay_ms) = (seed, 0.005, 75);
    for pc in &mut net.pcs {
        let foe = pc.game.all.get_mut(&FOE).unwrap();
        (foe.health, foe.most, foe.at) = (1_000_000, 1_000_000, [0.0; 3]);
    }
    net.told = 1_000_000;
    let (mut owner, mut swaps, mut torn) = (0, 0, 0);
    let end = net.now + seconds * 1_000;
    let mut hit = [0i64; 3];
    while net.now < end {
        net.frame(&mut |now, i, g| {
            let foe = g.all[&FOE].at;
            // De 1 a 5 m, cada um no seu passo.
            let turn = now as f32 / 1_000.0;
            let wave = |every: f32, from: f32| (turn / every * std::f32::consts::TAU + from).sin();
            let far = match i {
                0 => 3.0 + 1.6 * wave(3.1, 0.0) + 0.4 * wave(0.9, 1.0),
                1 => 3.0 + 1.6 * wave(2.3, 2.0) + 0.4 * wave(0.7, 0.0),
                _ => 60.0,
            };
            let side = if i == 0 { -1.0 } else { 1.0 };
            // Em volta dele, para onde quer que ele ande.
            g.all.get_mut(&1).unwrap().at =
                [foe[0] + side * far, 0.0, foe[2] + 0.3 * wave(4.0, side)];
            let every = every.get(i).copied().unwrap_or(i64::MAX);
            let me = g.all[&1].at;
            if now - hit[i] >= every && apart(me, foe) < 2.5 {
                hit[i] = now;
                g.all.get_mut(&FOE).unwrap().health -= 10;
            }
        });
        let (_, ours, _) = net.log.last().unwrap();
        // Dois donos por um instante é a troca a caminho: conta quando o antigo larga.
        if !ours[owner]
            && let Some(new) = ours.iter().position(|o| *o)
        {
            (owner, swaps) = (new, swaps + 1);
            torn += usize::from(in_a_blow(&net.pcs[new].game));
        }
    }
    (swaps, torn)
}

#[test]
fn a_foe_between_two_who_hit_it_does_not_go_back_and_forth() {
    const NEVER: i64 = i64::MAX;
    let mut worst = (0, 0);
    for every in [[900, 1_100], [900, 5_500], [900, NEVER], [NEVER, NEVER]] {
        for seed in [7, 11, 23] {
            let (swaps, torn) = contested(60, seed, every);
            println!("{every:?} {seed}: {swaps} trocas em 60 s, {torn} no meio de um golpe");
            worst = (worst.0.max(swaps), worst.1.max(torn));
        }
    }
    // No máximo uma a cada 2 s, e nenhuma no meio de um golpe.
    assert!(worst.0 <= 30 && worst.1 == 0, "{worst:?}");
}

/// O convidado foge andando em volta, com o inimigo atrás.
fn circle(now: i64) -> [f32; 3] {
    let t = now as f32 / 1000.0 * 0.4;
    [10.0 + 4.0 * t.cos(), 0.0, 4.0 * t.sin()]
}

#[test]
fn a_fight_with_a_guest_is_in_the_same_place_in_every_game() {
    let mut net = Net::new(&[]);
    // Quem hospeda e o terceiro estão longe; o convidado luta por dez segundos.
    let play = |now: i64, i: usize, g: &mut Game| {
        g.all.get_mut(&1).unwrap().at = match i {
            1 => circle(now),
            _ => [40.0 * i as f32 - 20.0, 0.0, 30.0],
        };
    };
    net.run(10_000, play);
    let from = net.now - 6_000;
    let led = net
        .log
        .iter()
        .filter(|(now, ours, _)| *now >= from && ours[1]);
    assert!(led.count() > 340, "a luta é do jogo do convidado");
    assert!(net.worst(1, from) < 0.7, "{}", net.worst(1, from));
    assert!(net.worst(2, from) < 0.9, "{}", net.worst(2, from));
    assert!(
        net.both(1_000) <= 160,
        "{} ms com dois donos",
        net.both(1_000)
    );
    // O golpe acerta na mesma hora: o quadro do movimento é quase o mesmo.
    let [host, guest] = [0, 1].map(|i: usize| net.pcs[i].game.all[&FOE].clone());
    let late = (guest.blow as f32 - host.blow as f32) * 120.0 + guest.frame - host.frame;
    assert!((0.0..15.0).contains(&late), "{late} quadros");
}

#[test]
fn when_the_guest_leaves_the_fight_the_host_has_the_foe_back_moving() {
    let mut net = Net::new(&[]);
    net.run(4_000, |now, i, g| {
        let at = if i == 1 {
            circle(now)
        } else {
            [-20.0, 0.0, 30.0]
        };
        g.all.get_mut(&1).unwrap().at = at;
    });
    assert!(net.pcs[1].game.ours && !net.pcs[0].game.ours);
    // A conexão dele cai no meio da luta.
    net.pcs[1].cut = true;
    let left = net.now;
    net.run(3_000, |_, _, _| {});
    let back = net.log.iter().find(|(now, ours, _)| *now > left && ours[0]);
    assert!(
        back.is_some_and(|(now, ..)| now - left < 900),
        "voltou logo"
    );
    // A sala tira o corpo de quem saiu.
    net.ask(
        0,
        Action::PuppetRemove(CoopPuppetRemove { key: 2 << 24 | 1 }),
    );
    let at = |net: &Net| net.pcs[0].game.all[&FOE].at;
    let before = at(&net);
    net.run(1_000, |_, _, g| {
        g.all.get_mut(&1).unwrap().at = [60.0, 0.0, 0.0]
    });
    assert!(apart(before, at(&net)) > 1.0, "não ficou preso");
    // E no jogo de quem caiu ele também não fica parado.
    assert!(net.pcs[1].game.ours);
}

#[test]
fn two_guests_want_the_same_foe_and_only_one_has_it() {
    let mut net = Net::new(&[]);
    net.run(8_000, |now, i, g| {
        let at = match i {
            0 => [-20.0, 0.0, 30.0],
            1 => circle(now),
            _ => circle(now - 700),
        };
        g.all.get_mut(&1).unwrap().at = at;
    });
    let from = net.now - 5_000;
    assert!(
        net.both(from) <= 200,
        "{} ms com dois donos",
        net.both(from)
    );
    for i in 1..3 {
        assert!(net.worst(i, from) < 1.0, "{i}: {}", net.worst(i, from));
    }
}

#[test]
fn no_blow_is_lost_or_counted_twice() {
    let mut net = Net::new(&[]);
    let mut given = 0;
    // O convidado e quem hospeda batem juntos, a cada um no seu ritmo.
    net.run(6_000, |now, i, g| {
        g.all.get_mut(&1).unwrap().at = [[8.0, 0.0, 9.0], [6.0, 0.0, 0.0], [90.0; 3]][i];
        let foe = g.all.get_mut(&FOE).unwrap();
        let strikes = match i {
            0 => now % 700 < FRAME_MS,
            1 => now % 230 < FRAME_MS,
            _ => false,
        };
        g.strikes = i < 2;
        if strikes && now < 6_000 {
            foe.health -= 17;
            given += 17;
        }
    });
    net.run(2_500, |_, _, _| {});
    let left = net.pcs.iter().map(|p| p.game.all[&FOE].health);
    assert_eq!(left.collect::<Vec<_>>(), vec![1_000 - given; 3]);
}

#[test]
fn who_dies_in_one_game_dies_in_the_others_even_if_the_blow_is_lost() {
    for (who, lost) in [(0, 0), (1, 0), (1, 1), (1, 2)] {
        let mut net = Net::new(&[]);
        net.run(2_000, |_, _, _| {});
        net.lose_hits = lost;
        net.pcs[who].game.all.get_mut(&FOE).unwrap().health = 0;
        net.run(6_000, |_, _, _| {});
        for pc in &net.pcs {
            assert_eq!(pc.game.all[&FOE].health, 0, "{who} {lost}");
        }
    }
}

#[test]
fn a_foe_the_host_healed_is_not_killed_by_an_old_blow() {
    let mut net = Net::new(&[]);
    net.run(2_000, |_, _, _| {});
    net.pcs[0].game.all.get_mut(&FOE).unwrap().health = 400;
    net.run(500, |_, _, _| {});
    net.lose_hits = 1;
    net.pcs[1].game.all.get_mut(&FOE).unwrap().health = 0;
    net.run(300, |_, _, _| {});
    net.pcs[0].game.all.get_mut(&FOE).unwrap().health = 1_000;
    net.run(6_000, |_, _, _| {});
    assert_eq!(net.pcs[0].game.all[&FOE].health, 1_000);
}

#[test]
fn an_old_connector_plays_as_before() {
    // O convidado é antigo: luta sozinho, e quem hospeda nunca lhe empresta nada.
    let mut net = Net::new(&[1]);
    net.run(5_000, |now, i, g| {
        let at = if i == 1 {
            circle(now)
        } else {
            [-20.0, 0.0, 30.0]
        };
        g.all.get_mut(&1).unwrap().at = at;
    });
    assert!(net.pcs[0].game.ours);

    // Quem hospeda é antigo: ninguém lhe pede nada, e o convidado luta com a cópia dele, como antes.
    let mut net = Net::new(&[0]);
    net.run(5_000, |_, i, g| {
        g.all.get_mut(&1).unwrap().at = if i == 1 {
            [5.0, 0.0, 1.0]
        } else {
            [-3.0, 0.0, 30.0]
        };
    });
    assert!(!net.asked && net.pcs[1].game.ours);
}

fn with_a_pal() -> Net {
    let mut net = Net::new(&[]);
    for pc in &mut net.pcs {
        let body = Body {
            at: [20.0, 0.0, 20.0],
            health: 600,
            ..Body::default()
        };
        pc.game.all.insert(PAL, body);
        pc.game.pal = Some(Ally {
            id: PAL,
            state: AllyState::Following,
            order: Some(AllyOrder::Near),
            captor: None,
            aboard: None,
        });
    }
    net.share(0, PAL_KEY, Some(PAL));
    for i in 1..3 {
        net.bind(i, PAL_KEY, PAL);
    }
    net
}

/// O vagonete só parte com ele sentado: quem o senta em cada jogo é o que se passa no de quem hospeda.
#[test]
fn an_ally_takes_the_same_seat_in_every_game() {
    let mut net = with_a_pal();
    net.run(1_000, |_, _, _| {});
    let seat = |net: &Net, i: usize| net.pcs[i].game.pal.unwrap().aboard;
    assert_eq!([1, 2].map(|i| seat(&net, i)), [None; 2]);
    net.pcs[0].game.pal.as_mut().unwrap().aboard = Some(77);
    net.run(1_000, |_, _, _| {});
    assert_eq!([1, 2].map(|i| seat(&net, i)), [Some(77); 2]);
    // Desceu: ninguém o senta de novo.
    net.pcs[0].game.pal.as_mut().unwrap().aboard = None;
    net.run(1_000, |_, _, _| {});
    net.pcs[1].game.pal.as_mut().unwrap().aboard = None;
    net.run(1_000, |_, _, _| {});
    assert_eq!(seat(&net, 1), None);
}

#[test]
fn there_is_one_ally_and_it_is_the_hosts() {
    let mut net = with_a_pal();
    // Um amigo longe, noutra ponta do mapa: o dele também está onde o de quem hospeda está.
    net.run(6_000, |now, i, g| {
        let far = now as f32 / 1000.0;
        g.all.get_mut(&1).unwrap().at = [[far, 0.0, 0.0], [3.0; 3], [300.0; 3]][i];
    });
    let at = |i: usize| net.pcs[i].game.all[&PAL].at;
    assert!(apart(at(0), at(1)) < 0.6 && apart(at(0), at(2)) < 0.6);

    // Levado, no jogo de quem hospeda: todos veem, e ninguém pede a luta com quem o leva.
    let pal = net.pcs[0].game.pal.as_mut().unwrap();
    (pal.state, pal.captor) = (AllyState::Carried, Some(FOE));
    net.run(1_000, |_, _, _| {});
    let state = |net: &Net, i: usize| net.pcs[i].game.pal.unwrap().state;
    assert_eq!([1, 2].map(|i| state(&net, i)), [AllyState::Carried; 2]);
    net.run(2_000, |_, i, g| {
        if i == 1 {
            g.all.get_mut(&1).unwrap().at = g.all[&FOE].at;
        }
    });
    assert!(!net.pcs[1].game.ours, "quem o leva não se empresta");

    // A sala acaba: volta a ser do jogo de cada um.
    let pc = &mut net.pcs[1];
    pc.coop.reset(&mut pc.game);
    assert!(!pc.game.twins[&PAL].is_shared(pc.game.now));
}

#[test]
fn everyone_gives_orders_and_the_last_one_is_of_all() {
    let mut net = with_a_pal();
    net.run(1_000, |_, _, _| {});
    let orders = |net: &Net| [0, 1, 2].map(|i| net.pcs[i].game.pal.unwrap().order.unwrap());
    // Um convidado pede: vale nos três, e ninguém repete a ordem para sempre.
    net.pcs[1].game.pal.as_mut().unwrap().order = Some(AllyOrder::Away);
    net.run(1_500, |_, _, _| {});
    assert_eq!(orders(&net), [AllyOrder::Away; 3]);
    let given: Vec<u32> = net.pcs.iter().map(|p| p.game.orders).collect();
    assert_eq!(given, [1, 0, 1]);
    // Quem hospeda, logo depois do outro convidado: a dele chega antes, e a última vale.
    net.pcs[0].game.pal.as_mut().unwrap().order = Some(AllyOrder::Near);
    net.run(2_000, |_, _, _| {});
    assert_eq!(orders(&net), [AllyOrder::Near; 3]);
    // Sem conexão com quem hospeda, a ordem não confirmada volta atrás.
    net.pcs[2].cut = true;
    net.pcs[2].game.pal.as_mut().unwrap().order = Some(AllyOrder::Away);
    net.run(4_000, |_, _, _| {});
    assert_eq!(orders(&net), [AllyOrder::Near; 3]);
}

#[test]
fn what_a_place_forces_on_an_ally_is_nobodys_order() {
    let mut net = with_a_pal();
    let set = |net: &mut Net, i: usize, order| net.pcs[i].game.pal.as_mut().unwrap().order = order;
    set(&mut net, 0, Some(AllyOrder::Away));
    net.run(2_000, |_, _, _| {});
    let given = |net: &Net| net.pcs[0].game.orders;
    let before = given(&net);
    // Só no jogo de um convidado, ele passa por um lugar que o obriga a ficar perto, e sai de lá.
    set(&mut net, 1, None);
    net.run(3_000, |_, _, _| {});
    set(&mut net, 1, Some(AllyOrder::Near));
    net.run(2_000, |_, _, _| {});
    assert_eq!(given(&net), before, "ninguém pediu nada a quem hospeda");
    let orders = [0, 1, 2].map(|i| net.pcs[i].game.pal.unwrap().order);
    assert_eq!(orders, [Some(AllyOrder::Away); 3], "e volta a de todos");
}

#[test]
fn an_ally_falls_for_all_and_whoever_helps_raises_it_for_all() {
    let states = |net: &Net| [0, 1, 2].map(|i| net.pcs[i].game.pal.unwrap().state);
    let laid = |net: &Net| [0, 1, 2].map(|i| net.pcs[i].game.laid);
    for helper in 0..3 {
        let mut net = with_a_pal();
        net.run(1_000, |_, _, _| {});
        net.pcs[0].game.pal.as_mut().unwrap().state = AllyState::Down;
        net.run(1_500, |_, _, _| {});
        assert_eq!(states(&net), [AllyState::Down; 3]);
        assert_eq!(laid(&net), [0, 1, 1], "um pedido basta");
        net.pcs[helper].game.pal.as_mut().unwrap().state = AllyState::Following;
        net.run(1_500, |_, _, _| {});
        assert_eq!(states(&net), [AllyState::Following; 3], "{helper}");
        assert!(
            laid(&net).iter().all(|n| *n <= 2),
            "{helper}: {:?}",
            laid(&net)
        );
    }
    // Só no jogo de um convidado ninguém cai.
    let mut net = with_a_pal();
    net.run(1_000, |_, _, _| {});
    net.pcs[1].game.pal.as_mut().unwrap().state = AllyState::Down;
    net.run(1_000, |_, _, _| {});
    assert_eq!(states(&net), [AllyState::Following; 3]);
}

#[test]
fn an_ally_is_hurt_once_and_never_lost_by_a_guest() {
    let mut net = with_a_pal();
    net.run(1_500, |_, _, _| {});
    // Um tiro perdido, ou o eco de um golpe que já contou lá: não vale.
    net.pcs[1].game.all.get_mut(&PAL).unwrap().health -= 100;
    net.run(500, |_, _, _| {});
    assert_eq!(net.pcs[1].game.all[&PAL].health, 600);
    assert!(net.hits.is_empty());
    // Ele cai lá: aqui fica no chão, e a partida daqui não acaba.
    net.ask(
        1,
        Action::Life(CoopLife {
            key: PAL_KEY,
            max_health: 1_000.0,
            dead: true,
            ..CoopLife::default()
        }),
    );
    assert_eq!(net.pcs[1].game.all[&PAL].health, 1);
}

/// Quantos golpes de 100 cada um dos que batem precisa dar, revezando, para derrubar o inimigo em todos os jogos. O do convidado nasceu
/// com outra vida, como quando o jogo a sorteia.
fn blows_to_kill(foe_health: f64, growing: usize, hitters: &[usize]) -> usize {
    let mut net = Net::new(&[]);
    for i in 1..3 {
        let foe = net.pcs[i].game.all.get_mut(&FOE).unwrap();
        (foe.health, foe.most) = (800, 800);
        // A sala o conhece já com esta vida.
        for enabled in [false, true] {
            let entity_id = entity_id(FOE);
            net.ask(i, Action::Guard(CoopGuard { entity_id, enabled }));
        }
        // Ao ligá-lo ao de lá, o host C# conta quanta vida ele tem.
        net.ask(
            i,
            Action::Life(CoopLife {
                key: FOE_KEY,
                health: 1_000.0,
                max_health: 1_000.0,
                ..CoopLife::default()
            }),
        );
    }
    for at in 0..growing {
        net.ask(
            at,
            Action::Terms(CoopTerms {
                foe_health,
                players: 3,
                ..CoopTerms::default()
            }),
        );
    }
    let apart = |_: i64, i: usize, g: &mut Game| {
        g.all.get_mut(&1).unwrap().at = [30.0 * i as f32, 0.0, 30.0];
        g.strikes = true;
    };
    net.run(3_000, apart);
    assert!(net.hits.is_empty(), "mudar a vida não é um golpe");
    for blow in 1..100 {
        let who = hitters[blow % hitters.len()];
        let game = &mut net.pcs[who].game;
        // A arma tira o mesmo de qualquer vida cheia, medida na do jogo dele.
        let hit = if who == 0 { 100 } else { 80 };
        game.add_health(FOE, -hit);
        net.run(1_500, apart);
        if net.pcs.iter().all(|p| p.game.all[&FOE].health <= 0) {
            return blow;
        }
    }
    panic!("não caiu");
}

#[test]
fn a_tougher_enemy_takes_the_same_blows_whoever_strikes() {
    for who in [&[0][..], &[1], &[0, 1], &[0, 1, 2]] {
        assert_eq!(blows_to_kill(1.0, 3, who), 10, "{who:?}");
        assert_eq!(blows_to_kill(1.15, 3, who), 12, "{who:?}");
        assert_eq!(blows_to_kill(2.0, 3, who), 20, "{who:?}");
    }
    // Se só o jogo de quem hospeda aumentasse, o convidado não veria diferença: o golpe dele é uma parte da vida cheia.
    assert_eq!(blows_to_kill(2.0, 1, &[1]), 10);
}

#[test]
fn a_blow_while_the_life_changes_counts_once() {
    let mut net = Net::new(&[]);
    net.run(2_000, |_, _, g| g.strikes = true);
    net.pcs[1].game.add_health(FOE, -100);
    for at in 0..3 {
        net.ask(
            at,
            Action::Terms(CoopTerms {
                foe_health: 1.5,
                players: 3,
                ..CoopTerms::default()
            }),
        );
    }
    net.run(4_000, |_, _, g| g.strikes = true);
    // Ele saiu na escala antiga e chegou na nova: tira os mesmos 100, em todos os jogos.
    for p in &net.pcs {
        assert_eq!(p.game.all[&FOE].health, 1_400);
    }
    let pc = &mut net.pcs[0];
    pc.coop.reset(&mut pc.game);
    let all = pc.game.read();
    pc.coop.settle(&mut pc.game, &all);
    let foe = &pc.game.all[&FOE];
    assert_eq!((foe.health, foe.whole()), (933, 1_000));
    assert!(!pc.coop.owes());
}

/// A conexão do convidado cai no meio da luta (`lost` = 1) ou só perde essa parte dos pacotes, e volta por um caminho mais lento. `fights` =
/// quem luta: 0 = quem hospeda. Devolve o que se vê
/// de 2 a 6 s depois da volta: a maior distância entre os dois inimigos, em quantos quadros o golpe era outro, e o tempo com dois donos.
fn after_a_fall(fights: usize, lost: f32, ms: i64, slower: i64) -> (f32, usize, i64) {
    let mut net = Net::new(&[]);
    (net.loss, net.delay_ms) = (0.005, 38);
    let play = |now: i64, i: usize, g: &mut Game| {
        g.all.get_mut(&1).unwrap().at = match i {
            _ if i == fights => circle(now),
            _ => [40.0 * i as f32 - 20.0, 0.0, 30.0],
        };
    };
    net.run(5_000, play);
    net.pcs[1].cut = lost >= 1.0;
    (net.loss, net.delay_ms) = (lost, 38 + slower * 3);
    net.run(ms, play);
    net.pcs[1].cut = false;
    (net.loss, net.delay_ms) = (0.005, 38 + slower);
    net.run(2_000, play);
    let (from, mut wrong) = (net.now, 0);
    while net.now < from + 4_000 {
        net.frame(&mut { play });
        let [host, guest] = [0, 1].map(|i: usize| &net.pcs[i].game.all[&FOE]);
        let late = (guest.blow as f32 - host.blow as f32) * 120.0 + guest.frame - host.frame;
        wrong += usize::from(late.abs() > 25.0);
    }
    (net.worst(1, from), wrong, net.both(from))
}

#[test]
fn after_a_fall_the_foe_strikes_the_same_blow_in_both_games() {
    let mut bad = Vec::new();
    let falls = [1_000, 3_000, 10_000, 30_000].map(|ms| (1.0, ms));
    for fights in [0, 1] {
        for (lost, ms) in falls.into_iter().chain([(0.4, 15_000), (0.9, 15_000)]) {
            for slower in [0, 80] {
                let (far, wrong, both) = after_a_fall(fights, lost, ms, slower);
                let told = format!(
                    "luta {fights}, perda {lost} por {ms} ms, +{slower} ms: {far:.2} m, {wrong} quadros com outro golpe, {both} ms com dois donos"
                );
                println!("{told}");
                if far > 1.2 || wrong > 12 || both > 200 {
                    bad.push(told);
                }
            }
        }
    }
    assert!(bad.is_empty(), "{bad:#?}");
}

/// O mesmo, no jogo em que o corpo anda por ordens e só quem hospeda move os inimigos. Devolve, de 2 a 8 s depois da volta, a maior distância,
/// quantos golpes o de lá deu e quantos deles o daqui repetiu logo.
fn after_a_fall_on_foot(near: usize, lost: f32, ms: i64, slower: i64) -> (f32, usize, usize) {
    let mut net = Net::of(&[], |_| None, false);
    (net.loss, net.delay_ms) = (0.005, 38);
    let play = |now: i64, i: usize, g: &mut Game| {
        g.all.get_mut(&1).unwrap().at = match i {
            _ if i == near => circle(now),
            _ => [40.0 * i as f32 - 20.0, 0.0, 30.0],
        };
    };
    // O corpo de cada amigo, onde ele está: neste teste ele não precisa andar.
    let mut there = [[0.0; 3]; 3];
    let mut step = |net: &mut Net| {
        for (i, at) in there.iter_mut().enumerate() {
            *at = net.pcs[i].game.all[&1].at;
        }
        for (i, pc) in net.pcs.iter_mut().enumerate() {
            let friends = pc.game.all.iter_mut().filter(|(_, b)| b.friend);
            let others = (0..3).filter(|j| *j != i);
            for ((_, b), j) in friends.zip(others) {
                b.at = there[j];
            }
        }
        net.frame(&mut { play });
    };
    let mut run = |net: &mut Net, ms: i64| {
        let end = net.now + ms;
        while net.now < end {
            step(net);
        }
    };
    run(&mut net, 5_000);
    net.pcs[1].cut = lost >= 1.0;
    (net.loss, net.delay_ms) = (lost, 38 + slower * 3);
    run(&mut net, ms);
    net.pcs[1].cut = false;
    (net.loss, net.delay_ms) = (0.005, 38 + slower);
    run(&mut net, 2_000);
    let from = net.now;
    let mut blows: [Vec<(i64, u32)>; 2] = Default::default();
    let mut last = [0, 1].map(|i: usize| net.pcs[i].game.all[&FOE].frame);
    while net.now < from + 6_000 {
        run(&mut net, FRAME_MS);
        for i in 0..2 {
            let foe = &net.pcs[i].game.all[&FOE];
            if foe.frame < last[i] {
                blows[i].push((net.now, foe.blow));
            }
            last[i] = foe.frame;
        }
    }
    // Os últimos ainda podem estar a caminho.
    let given = blows[0].iter().filter(|(at, _)| *at < net.now - 700);
    let given: Vec<_> = given.collect();
    let same = |(at, which): &&&(i64, u32)| {
        let soon = |(when, other): &(i64, u32)| other == which && (0..700).contains(&(when - at));
        blows[1].iter().any(soon)
    };
    (
        net.worst(1, from),
        given.len(),
        given.iter().filter(same).count(),
    )
}

#[test]
fn after_a_fall_a_foe_on_foot_strikes_the_same_blow_in_both_games() {
    let mut bad = Vec::new();
    let falls = [500, 1_000, 2_500, 3_000, 10_000, 30_000].map(|ms| (1.0, ms));
    for near in [0, 1] {
        for (lost, ms) in falls.into_iter().chain([(0.4, 15_000), (0.9, 15_000)]) {
            for slower in [0, 80, 200, 400] {
                let (far, given, same) = after_a_fall_on_foot(near, lost, ms, slower);
                let told = format!(
                    "perto de {near}, perda {lost} por {ms} ms, +{slower} ms: {far:.2} m, {same} de {given} golpes"
                );
                println!("{told}");
                if given < 2 || same < given || far > 2.5 {
                    bad.push(told);
                }
            }
        }
    }
    assert!(bad.is_empty(), "{bad:#?}");
}

/// Ele saiu e voltou no jogo de quem hospeda enquanto o convidado não ouvia: a ligação velha não pode sobrar ao lado da nova.
#[test]
fn a_foe_bound_again_with_another_key_has_one_leader() {
    const AGAIN: u32 = FOE_KEY + 1;
    for guided in [true, false] {
        let mut net = Net::of(&[], |_| None, guided);
        net.run(1_000, |_, _, _| {});
        net.ask(0, Action::Unshare(CoopUnshare { key: FOE_KEY }));
        net.share(0, AGAIN, Some(FOE));
        net.bind(1, AGAIN, FOE);
        let room = &net.pcs[1].coop.room;
        assert_eq!(room.bound_to(FOE), [AGAIN]);
        // Um aviso atrasado da chave velha não solta a nova.
        net.ask(1, Action::PuppetRemove(CoopPuppetRemove { key: FOE_KEY }));
        assert_eq!(net.pcs[1].coop.room.bound_to(FOE), [AGAIN]);
    }
}

/// Quantas baixas cada jogo contou.
fn defeats(net: &Net) -> Vec<u32> {
    net.pcs.iter().map(|p| p.game.defeats).collect()
}

#[test]
fn a_defeat_counts_once_in_every_game_whoever_kills() {
    // Quem mata; quantos avisos do golpe se perdem; quanto se perde das poses.
    for (who, lost, loss) in [(0, 0, 0.0), (1, 0, 0.0), (1, 2, 0.08), (2, 1, 0.3)] {
        let mut net = Net::new(&[]);
        net.loss = loss;
        net.run(2_000, |_, _, _| {});
        net.lose_hits = lost;
        net.pcs[who].game.hit_foe(5_000);
        net.run(6_000, |_, _, _| {});
        assert_eq!(defeats(&net), [1; 3], "{who} matou, {lost} perdidos");
        // A sala repete que ele morreu.
        for to in 1..3 {
            net.ask(to, dead());
        }
        net.run(500, |_, _, _| {});
        assert_eq!(defeats(&net), [1; 3], "a mensagem repetida");
    }
}

fn dead() -> Action {
    Action::Life(CoopLife {
        key: FOE_KEY,
        max_health: 1_000.0,
        dead: true,
        ..CoopLife::default()
    })
}

#[test]
fn a_foe_who_changes_owner_mid_fight_is_one_defeat() {
    // Os três se revezam ao lado dele e batem, até ele cair.
    for seed in [7, 11, 23] {
        let mut net = Net::new(&[]);
        net.seed = seed;
        net.run(14_000, |now, i, g| {
            let near = now / 1_500 % 3 == i as i64;
            let foe = g.all[&FOE].at;
            g.all.get_mut(&1).unwrap().at = [foe[0] + if near { 1.0 } else { 30.0 }, 0.0, foe[2]];
            g.strikes = near;
            if near && now % 300 < FRAME_MS {
                g.hit_foe(60);
            }
        });
        let left: Vec<i32> = net.pcs.iter().map(|p| p.game.all[&FOE].health).collect();
        assert_eq!(left, [0; 3], "{seed}");
        assert_eq!(defeats(&net), [1; 3], "{seed}");
    }
}

#[test]
fn a_defeat_while_the_line_is_down_counts_when_it_is_back() {
    let mut net = Net::new(&[]);
    net.run(2_000, |_, _, _| {});
    // O convidado sai no meio da luta, e quem hospeda mata.
    net.pcs[1].cut = true;
    net.ask(1, Action::PuppetRemove(CoopPuppetRemove { key: FOE_KEY }));
    net.mail.retain(|(_, to, _)| *to != 1);
    net.pcs[0].game.hit_foe(5_000);
    net.told = 0;
    net.run(3_000, |_, _, _| {});
    assert_eq!(net.pcs[1].game.defeats, 0);
    net.pcs[1].cut = false;
    net.bind(1, FOE_KEY, FOE);
    net.ask(1, dead());
    net.run(500, |_, _, _| {});
    assert_eq!(net.pcs[1].game.defeats, 1);
    // A área recarrega no jogo dele: o mesmo inimigo volta vivo até a sala falar.
    let game = &mut net.pcs[1].game;
    game.all.get_mut(&FOE).unwrap().health = 1_000;
    game.done = false;
    net.bind(1, FOE_KEY, FOE);
    net.ask(1, dead());
    net.run(500, |_, _, _| {});
    assert_eq!(net.pcs[1].game.all[&FOE].health, 0);
    assert_eq!(net.pcs[1].game.defeats, 1, "o mesmo morto");
}

#[test]
fn who_joins_after_the_death_does_not_count_it() {
    let mut net = Net::new(&[]);
    // Ele morreu antes de o convidado saber dele.
    net.ask(1, Action::PuppetRemove(CoopPuppetRemove { key: FOE_KEY }));
    net.pcs[0].game.hit_foe(5_000);
    net.told = 0;
    net.bind(1, FOE_KEY, FOE);
    net.run(500, |_, _, _| {});
    assert_eq!(net.pcs[1].game.all[&FOE].health, 0);
    assert_eq!(net.pcs[1].game.defeats, 0);
}

#[test]
fn the_tape_of_a_fight_plays_back_the_same_and_shows_what_changes() {
    use std::sync::{Arc, Mutex};
    let tapes: [Arc<Mutex<String>>; 3] = Default::default();
    let mut net = Net::with(&[], |i| {
        let to = tapes[i].clone();
        Some(tape::Tape::new(move |line| {
            to.lock().unwrap().push_str(&line);
        }))
    });
    for step in 0..600 {
        net.frame(&mut |_, i, game: &mut Game| {
            let me = game.all.get_mut(&1).unwrap();
            me.at[0] += [0.02, -0.01, 0.0][i];
            // O convidado bate no inimigo, até ele cair.
            if i == 1 && step % 40 == 0 {
                game.add_health(FOE, -200);
            }
        });
    }
    assert!(net.pcs[0].game.all[&FOE].health <= 0, "ele caiu");
    let pc = &mut net.pcs[1];
    pc.coop.reset(&mut pc.game);
    for (i, text) in tapes.iter().enumerate() {
        let text = text.lock().unwrap();
        let played = tape::play(&text).unwrap();
        assert!(played.steps > 600, "{i}: {}", played.steps);
        assert_eq!(
            (played.lost, played.changes.len()),
            (0, 0),
            "{i}: {:?}",
            played.changes.first()
        );
        assert!(played.unknown.is_empty(), "{i}: {:?}", played.unknown);
    }
    // Uma regra que mudou: aqui, tira-se da fita o que a sala fez com a vida dele.
    let text = tapes[1].lock().unwrap().clone();
    let other = text.replace("set_health(", "outra(");
    assert_ne!(text, other);
    let played = tape::play(&other).unwrap();
    assert!(
        played
            .changes
            .iter()
            .any(|c| c.new.iter().any(|w| w.starts_with("set_health(")))
    );
    // O disco não deu conta de uma linha, e o jogo caiu no meio da última.
    let mut lines: Vec<_> = text.lines().collect();
    lines.remove(300);
    let cut = lines.join("\n");
    assert_eq!(tape::play(&cut[..cut.len() - 5]).unwrap().lost, 2);
    assert!(tape::play("").is_err());
}
