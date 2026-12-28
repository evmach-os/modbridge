//! O estado da sala neste jogo: o que vai para os outros, quem segue as poses de quem, e os golpes. Não toca no jogo.

use std::collections::HashMap;

use mb_coop_pose::{Clock, Pose, Track};
use mb_shim::v1::{CoopPose, CoopPoseFrame, CoopPuppetSpawn, Value, Vec3};

use crate::{Someone, Way};

const RUNNING: u32 = 1;
const SPRINTING: u32 = 2;
const AIRBORNE: u32 = 16;
const TELEPORTED: u32 = 256;
/// Altura no eixo Y.
const UP: usize = 1;

/// Atraso de quem recebe, se a sala não disser.
const DELAY_MS: u32 = 75;
const PERIOD_MS: i64 = 30;
/// Andar, correr e disparar, em m/s.
const RUN: f32 = 2.5;
const SPRINT: f32 = 6.0;
/// Subir ou descer mais rápido que uma escada.
const FALL: f32 = 4.0;
/// Além disto numa leitura só é teleporte: fogueira, elevador quebrado ou carregamento.
const LEAP_M: f32 = 6.0;
/// A velocidade é a média deste tempo: o jogo anda em quadros, e a leitura não cai junto com eles.
const MEAN_MS: i64 = 90;

/// O amigo chegou; e a que distância ele corre em vez de andar.
const THERE_M: f32 = 0.25;
const RUSH_M: f32 = 2.0;
/// Longe demais para ir andando.
const JUMP_M: f32 = 5.0;
const JUMP_UP_M: f32 = 2.5;
/// O jogo leva uns quadros para mostrar quem foi levado.
const AGAIN_MS: i64 = 300;
/// Levado estas vezes seguidas, e continua longe.
const TRIES: u32 = 2;
/// Depois de repetir o golpe de um amigo, por este tempo e a esta distância dele, o que um inimigo perde é por conta da imitação: já
/// valeu no jogo do amigo. A não ser que a pessoa também esteja golpeando.
const ECHO_MS: i64 = 1_800;
const ECHO_M: f32 = 5.0;
/// O inimigo daqui se separou do de quem hospeda.
const APART_M: f32 = 6.0;
const LOST_M: f32 = 15.0;
/// Lutando com a pessoa daqui: a inteligência do jogo decide.
const FIGHT_M: f32 = 6.0;
/// Além disto o jogo não mantém o corpo.
const FAR_M: f32 = 90.0;
/// Um corpo que não é lido por este tempo foi apagado pelo jogo.
const GONE_MS: i64 = 2_000;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Kind {
    Friend,
    /// Um inimigo de quem hospeda que não existia aqui.
    Copy,
    /// Um inimigo daqui, ligado ao mesmo de lá.
    Bound,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Step {
    Go(Way),
    Jump([f32; 3], f32),
    /// O jogo o devolve sempre que é levado: some e nasce de novo, no lugar certo.
    Again,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Hit {
    pub id: u32,
    /// Vida a devolver aqui.
    pub back: i32,
    /// O golpe, na escala de quem hospeda; zero = não conta.
    pub amount: f64,
}

struct Share {
    who: Option<u32>,
    every: u32,
}

struct Following {
    id: u32,
    kind: Kind,
    /// O nome que a sala conhece; recriado, o corpo tem outro.
    first: u32,
    spawn: Option<CoopPuppetSpawn>,
    peer: u32,
    track: Track,
    seen_ms: i64,
    jumped_ms: i64,
    jumps: u32,
    /// O último golpe repetido.
    struck_ms: i64,
}

struct Guard {
    /// A vida certa aqui.
    right: i32,
    /// Quanto vale cada ponto daqui para quem hospeda.
    scale: f64,
    /// A vida mudou por nossa conta depois da última leitura, que já não vale; e o que faltava contar dela.
    changed: Option<i32>,
}

#[derive(Default)]
struct Path {
    /// Instante e lugar, dos últimos `MEAN_MS`.
    past: Vec<(i64, [f32; 3])>,
    pose: Pose3,
}

#[derive(Clone, Copy, Default)]
struct Pose3 {
    at: [f32; 3],
    yaw: f32,
    velocity: [f32; 3],
    flags: u32,
    /// O salto ainda não foi mandado.
    leapt: bool,
}

#[derive(Default)]
pub struct Room {
    place: String,
    streaming: Option<i64>,
    delay_ms: u32,
    sent_ms: i64,
    seq: u32,
    shares: HashMap<u32, Share>,
    paths: HashMap<u32, Path>,
    player: u32,
    striking: bool,
    clocks: HashMap<u32, Clock>,
    following: HashMap<u32, Following>,
    guards: HashMap<u32, Guard>,
    /// A vida de cada um na última leitura, e quando a pessoa golpeou.
    lives: HashMap<u32, i32>,
    blow_ms: Option<i64>,
    /// Progresso a contar no próximo passo.
    pub news: Vec<HashMap<String, Value>>,
    /// Pedidos de corpo retirados antes de ele nascer.
    pub late: Vec<u64>,
}

fn flat(a: [f32; 3], b: [f32; 3]) -> f32 {
    (a[0] - b[0]).hypot(a[2] - b[2])
}

fn length(v: [f32; 3]) -> f32 {
    v.iter().map(|v| v * v).sum::<f32>().sqrt()
}

impl Path {
    fn see(&mut self, s: &Someone, now: i64) {
        let leap = self.past.last().is_some_and(|(_, at)| {
            let apart: [f32; 3] = std::array::from_fn(|i| s.at[i] - at[i]);
            length(apart) > LEAP_M
        });
        if leap {
            self.past.clear();
        }
        // O último de antes da janela fica: é dele que se mede.
        while self.past.get(1).is_some_and(|(t, _)| now - t >= MEAN_MS) {
            self.past.remove(0);
        }
        if self.past.last().is_none_or(|(t, _)| *t < now) {
            self.past.push((now, s.at));
        }
        let (then, from) = self.past[0];
        let seconds = (now - then) as f32 / 1000.0;
        let velocity = if seconds > 0.0 {
            std::array::from_fn(|i| (s.at[i] - from[i]) / seconds)
        } else {
            [0.0; 3]
        };
        let speed = velocity[0].hypot(velocity[2]);
        let mut flags = match speed {
            v if v >= SPRINT => RUNNING | SPRINTING,
            v if v >= RUN => RUNNING,
            _ => 0,
        };
        if velocity[UP].abs() > FALL {
            flags |= AIRBORNE;
        }
        self.pose = Pose3 {
            at: s.at,
            yaw: s.yaw,
            velocity,
            flags,
            leapt: self.pose.leapt || leap,
        };
    }
}

fn received(p: &CoopPose) -> Option<Pose> {
    let all = [p.x, p.y, p.z, p.yaw, p.vx, p.vy, p.vz];
    all.iter().all(|v| v.is_finite()).then(|| Pose {
        at: [p.x, p.y, p.z],
        yaw: p.yaw,
        pitch: 0.0,
        velocity: [p.vx, p.vy, p.vz],
        flags: p.flags,
        body: None,
    })
}

impl Room {
    pub fn is_open(&self) -> bool {
        self.streaming.is_some()
    }

    pub fn stream(&mut self, on: bool, period_ms: u32, delay_ms: u32) {
        let period = match period_ms {
            0 => PERIOD_MS,
            p => i64::from(p).clamp(20, 1_000),
        };
        self.streaming = on.then_some(period);
        self.delay_ms = match delay_ms {
            0 => DELAY_MS,
            d => d.min(1_000),
        };
    }

    /// `None` = a pessoa.
    pub fn share(&mut self, key: u32, who: Option<u32>, every: u32) {
        let every = every.max(1);
        self.shares.insert(key, Share { who, every });
    }

    pub fn unshare(&mut self, key: u32) {
        self.shares.remove(&key);
    }

    /// Fora da partida: ninguém está em lugar nenhum.
    pub fn leave(&mut self) {
        self.paths.clear();
        self.place.clear();
        self.news.clear();
        self.striking = false;
        // Os inimigos voltam inteiros quando a área recarrega.
        let friends: Vec<u32> = (self.following.values())
            .filter(|f| f.kind == Kind::Friend)
            .map(|f| f.id)
            .collect();
        self.guards.retain(|id, _| friends.contains(id));
    }

    pub fn see(&mut self, all: &[Someone], place: &str, now: i64) {
        if self.place != place {
            self.place = place.into();
            self.clocks.clear();
            for f in self.following.values_mut() {
                f.track = Track::new(UP);
            }
        }
        for s in all {
            if s.player {
                self.player = s.id;
            }
            let shared = |h: &Share| h.who.unwrap_or(self.player) == s.id;
            if self.streaming.is_some() && self.shares.values().any(shared) {
                self.paths.entry(s.id).or_default().see(s, now);
            }
        }
        self.paths
            .retain(|id, _| all.iter().any(|s| s.id == *id && s.alive()));
        for f in self.following.values_mut() {
            let dropped = f.seen_ms < 0;
            if f.seen_ms == 0 || !dropped && all.iter().any(|s| s.id == f.id) {
                f.seen_ms = now;
            }
        }
    }

    /// A pessoa acaba de começar um golpe, com a sala aberta.
    pub fn struck(&mut self, player: &Someone) -> bool {
        let was = std::mem::replace(&mut self.striking, player.striking);
        player.striking && !was && self.is_open()
    }

    /// O quadro a mandar agora, se for a hora.
    pub fn outgoing(&mut self, now: i64) -> Option<CoopPoseFrame> {
        let period = self.streaming?;
        // O passo do laço não cai na hora exata: um pouco antes já vale.
        if now - self.sent_ms < period - 6 || self.place.is_empty() {
            return None;
        }
        let mut poses = Vec::new();
        for (key, share) in &self.shares {
            let id = share.who.unwrap_or(self.player);
            let Some(p) = self.paths.get(&id).map(|p| p.pose) else {
                continue;
            };
            if !self.seq.is_multiple_of(share.every) && !p.leapt {
                continue;
            }
            poses.push(CoopPose {
                key: *key,
                x: p.at[0],
                y: p.at[1],
                z: p.at[2],
                yaw: p.yaw,
                pitch: 0.0,
                vx: p.velocity[0],
                vy: p.velocity[1],
                vz: p.velocity[2],
                flags: p.flags | if p.leapt { TELEPORTED } else { 0 },
                body: None,
            });
        }
        for path in self.paths.values_mut() {
            path.pose.leapt = false;
        }
        self.sent_ms = now;
        self.seq = self.seq.wrapping_add(1);
        (!poses.is_empty()).then(|| CoopPoseFrame {
            peer: 0,
            seq: self.seq,
            time_ms: now as u32,
            world: self.place.clone(),
            poses,
        })
    }

    pub fn incoming(&mut self, frame: &CoopPoseFrame, now: i64) {
        if frame.world != self.place || self.place.is_empty() {
            return;
        }
        let clock = self.clocks.entry(frame.peer).or_default();
        let Some(when) = clock.frame(frame.seq, frame.time_ms, now) else {
            return;
        };
        for p in &frame.poses {
            if let Some((f, pose)) = self.following.get_mut(&p.key).zip(received(p)) {
                f.peer = frame.peer;
                f.track.push(when, pose, p.flags & TELEPORTED != 0);
            }
        }
    }

    pub fn follow(&mut self, key: u32, id: u32, kind: Kind, spawn: Option<CoopPuppetSpawn>) {
        let new = Following {
            id,
            kind,
            first: id,
            spawn,
            peer: 0,
            track: Track::new(UP),
            seen_ms: 0,
            jumped_ms: 0,
            jumps: 0,
            struck_ms: i64::MIN / 2,
        };
        self.following.insert(key, new);
    }

    pub fn unfollow(&mut self, key: u32) -> Option<(u32, Kind)> {
        let f = self.following.remove(&key)?;
        self.guards.remove(&f.id);
        Some((f.id, f.kind))
    }

    /// O corpo recriado toma o lugar do que sumiu. Falso = ninguém mais o quer.
    pub fn replace(&mut self, key: u32, id: u32) -> bool {
        let Some(f) = self.following.get_mut(&key) else {
            return false;
        };
        let old = std::mem::replace(&mut f.id, id);
        (f.seen_ms, f.jumped_ms, f.jumps) = (0, 0, 0);
        if let Some(g) = self.guards.remove(&old) {
            self.guards.insert(id, g);
        }
        true
    }

    /// Não deu para recriar agora: tenta de novo daqui a pouco.
    pub fn wait(&mut self, key: u32, now: i64) {
        if let Some(f) = self.following.get_mut(&key) {
            f.seen_ms = now;
        }
    }

    /// Fim da sala. Devolve os corpos que criamos.
    pub fn clear(&mut self) -> Vec<u32> {
        let place = std::mem::take(&mut self.place);
        let late = std::mem::take(&mut self.late);
        let old = std::mem::take(self);
        (self.place, self.late, self.player) = (place, late, old.player);
        let made = old
            .following
            .into_values()
            .filter(|f| f.kind != Kind::Bound);
        made.map(|f| f.id).collect()
    }

    pub fn puppet(&self, key: u32) -> Option<u32> {
        self.following.get(&key).map(|f| f.id)
    }

    pub fn is_puppet(&self, id: u32) -> bool {
        self.following.values().any(|f| f.id == id)
    }

    pub fn is_friend(&self, id: u32) -> bool {
        (self.following.values()).any(|f| f.id == id && f.kind == Kind::Friend)
    }

    /// Do nome que a sala conhece para o de agora, e de volta.
    pub fn current(&self, first: u32) -> u32 {
        let found = self.following.values().find(|f| f.first == first);
        found.map_or(first, |f| f.id)
    }

    pub fn first(&self, id: u32) -> u32 {
        let found = self.following.values().find(|f| f.id == id);
        found.map_or(id, |f| f.first)
    }

    // ---- vida

    /// O corpo de um amigo repete o golpe dele.
    pub fn echo(&mut self, id: u32, now: i64) {
        if let Some(f) = self.following.values_mut().find(|f| f.id == id) {
            f.struck_ms = now;
        }
    }

    /// O que a imitação de um golpe tirou dos inimigos, para devolver. Antes de [`Room::hits`].
    pub fn echoes(&mut self, all: &[Someone], now: i64) -> Vec<Hit> {
        if all.iter().any(|s| s.player && s.striking) {
            self.blow_ms = Some(now);
        }
        let mine = self.blow_ms.is_some_and(|at| now - at < ECHO_MS);
        let friends: Vec<(u32, [f32; 3], bool)> = (self.following.values())
            .filter(|f| f.kind == Kind::Friend)
            .filter_map(|f| {
                let at = all.iter().find(|s| s.id == f.id)?.at;
                Some((f.id, at, now - f.struck_ms < ECHO_MS))
            })
            .collect();
        let mut back = Vec::new();
        for s in all {
            let old = self.lives.insert(s.id, s.health[0]);
            let lost = old.map_or(0, |old| old - s.health[0]);
            let near = |f: &(u32, [f32; 3], bool)| f.2 && flat(f.1, s.at) < ECHO_M;
            let fits = lost > 0 && s.alive() && !s.player && !mine;
            if !fits || friends.iter().any(|f| f.0 == s.id) || !friends.iter().any(near) {
                continue;
            }
            // A vida imposta por quem hospeda também baixa: essa vale.
            if self
                .guards
                .get(&s.id)
                .is_some_and(|g| g.changed.is_some() || g.right <= s.health[0])
            {
                continue;
            }
            self.lives.insert(s.id, s.health[0] + lost);
            if let Some(g) = self.guards.get_mut(&s.id) {
                g.changed = Some(0);
            }
            back.push(Hit {
                id: s.id,
                back: lost,
                amount: 0.0,
            });
        }
        self.lives.retain(|id, _| all.iter().any(|s| s.id == *id));
        back
    }

    /// A vida mudou por nossa conta: não é golpe de ninguém.
    pub fn owed(&mut self, id: u32, health: i32) {
        self.lives.insert(id, health);
    }

    pub fn guard(&mut self, id: u32, on: bool, who: Option<&Someone>) {
        if !on {
            self.guards.remove(&id);
        } else if let Some(who) = who {
            let fresh = || Guard {
                right: who.health[0],
                scale: 1.0,
                changed: None,
            };
            self.guards.entry(id).or_insert_with(fresh);
        }
    }

    /// Quem hospeda disse quanta vida há. Devolve a daqui, na proporção; `None` = nada a mudar.
    pub fn impose(&mut self, who: &Someone, health: f64, max: f64, dead: bool) -> Option<i32> {
        let local = f64::from(who.health[1]);
        if !who.alive() || max <= 0.0 || local <= 0.0 {
            return None;
        }
        // Só quem hospeda diz que morreu: até lá sobra um restinho.
        let right = if dead {
            0
        } else {
            ((health / max * local).round() as i32).clamp(1, who.health[1])
        };
        if let Some(g) = self.guards.get_mut(&who.id) {
            // Um golpe daqui, ainda não contado, continua valendo.
            let uncounted = (g.changed).unwrap_or((g.right - who.health[0]).max(0));
            (g.right, g.scale, g.changed) = (right, max / local, Some(uncounted));
            let now = if dead { 0 } else { (right - uncounted).max(1) };
            return Some(now);
        }
        (right != who.health[0]).then_some(right)
    }

    /// Os golpes desde a última leitura.
    pub fn hits(&mut self, all: &[Someone]) -> Vec<Hit> {
        let mut hits = Vec::new();
        let friends: Vec<u32> = (self.following.values())
            .filter(|f| f.kind == Kind::Friend)
            .map(|f| f.id)
            .collect();
        for s in all {
            let Some(g) = self.guards.get_mut(&s.id) else {
                continue;
            };
            if g.changed.take().is_some() {
                continue;
            }
            let lost = g.right - s.health[0];
            if lost <= 0 {
                // Cura, ou a área recarregou.
                g.right = s.health[0];
                continue;
            }
            // O que acerta o amigo aqui não conta: quem o fere é a cópia, no jogo dele.
            let friend = friends.contains(&s.id);
            let back = if s.alive() { lost } else { 0 };
            if back == 0 {
                g.right = s.health[0];
            }
            let amount = if friend {
                0.0
            } else {
                f64::from(lost) * g.scale
            };
            hits.push(Hit {
                id: s.id,
                back,
                amount,
            });
        }
        hits
    }

    // ---- andar

    pub fn steps(&mut self, all: &[Someone], now: i64) -> Vec<(u32, Step)> {
        let mut steps = Vec::new();
        let Some(me) = all.iter().find(|s| s.player) else {
            return steps;
        };
        for f in self.following.values_mut() {
            let who = all.iter().find(|s| s.id == f.id && s.alive());
            let Some((who, clock)) = who.zip(self.clocks.get(&f.peer)) else {
                continue;
            };
            let at = clock.at(now, self.delay_ms);
            let Some(goal) = f.track.sample(at, |p| p.flags & AIRBORNE != 0) else {
                continue;
            };
            if flat(goal.at, me.at) > FAR_M {
                continue;
            }
            let apart = flat(goal.at, who.at);
            let above = (goal.at[UP] - who.at[UP]).abs();
            let limit = if f.kind == Kind::Bound {
                LOST_M
            } else {
                JUMP_M
            };
            if apart > limit || above > JUMP_UP_M && f.kind != Kind::Bound {
                if now - f.jumped_ms >= AGAIN_MS {
                    f.jumped_ms = now;
                    f.jumps += 1;
                    let step = if f.jumps > TRIES && f.kind == Kind::Friend {
                        Step::Again
                    } else {
                        Step::Jump(goal.at, goal.yaw)
                    };
                    steps.push((f.id, step));
                }
                continue;
            }
            if now - f.jumped_ms >= AGAIN_MS {
                f.jumps = 0;
            }
            if f.kind == Kind::Bound && (apart <= APART_M || flat(who.at, me.at) <= FIGHT_M) {
                continue;
            }
            let pace = if apart <= THERE_M {
                0.0
            } else {
                (apart / RUSH_M).clamp(0.4, 1.0)
            };
            let ahead = [0, 2].map(|i| (goal.at[i] - who.at[i]) / apart.max(1e-3) * pace);
            // O corpo só anda para onde olha; parado, olha para onde o amigo olha.
            let yaw = if pace > 0.0 {
                (-ahead[0]).atan2(ahead[1]).to_degrees()
            } else {
                goal.yaw
            };
            let way = Way { ahead, yaw };
            steps.push((f.id, Step::Go(way)));
        }
        steps
    }

    /// Este corpo não serve mais: volta já.
    pub fn drop_body(&mut self, id: u32) {
        if let Some(f) = self.following.values_mut().find(|f| f.id == id) {
            f.seen_ms = i64::MIN / 2;
        }
    }

    /// Os corpos de amigos que o jogo apagou e já podem voltar, onde o amigo está agora.
    pub fn lost(&mut self, all: &[Someone], now: i64) -> Vec<(u32, CoopPuppetSpawn)> {
        let Some(me) = all.iter().find(|s| s.player) else {
            return Vec::new();
        };
        let mut back = Vec::new();
        for f in self.following.values_mut() {
            let gone = f.kind == Kind::Friend && now - f.seen_ms >= GONE_MS;
            let Some((spawn, clock)) = f.spawn.as_ref().zip(self.clocks.get(&f.peer)) else {
                continue;
            };
            let goal = f.track.sample(clock.at(now, self.delay_ms), |_| false);
            let near = goal.filter(|g| gone && flat(g.at, me.at) < FAR_M);
            if let Some(goal) = near {
                let [x, y, z] = goal.at.map(f64::from);
                let spawn = CoopPuppetSpawn {
                    position: Some(Vec3 { x, y, z }),
                    ..spawn.clone()
                };
                back.push((f.id, spawn));
            }
        }
        back
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn someone(id: u32, x: f32, health: i32) -> Someone {
        Someone {
            id,
            player: id == 1,
            at: [x, 0.0, 0.0],
            health: [health, 100],
            ..Someone::default()
        }
    }

    fn open() -> Room {
        let mut r = Room::default();
        r.stream(true, 0, 0);
        r
    }

    #[test]
    fn a_walk_goes_out_smooth_and_a_leap_is_marked() {
        let mut r = open();
        r.share(7, None, 1);
        let mut last = None;
        for i in 0..20 {
            let now = 1000 + i * 16;
            r.see(&[someone(1, i as f32 * 0.08, 100)], "m40_00", now);
            last = r.outgoing(now).or(last);
        }
        let p = &last.as_ref().unwrap().poses[0];
        assert!((p.vx - 5.0).abs() < 0.2, "{p:?}");
        assert_eq!((p.key, p.flags), (7, RUNNING));
        assert_eq!(last.unwrap().world, "m40_00");
        r.see(&[someone(1, 50.0, 100)], "m40_00", 2000);
        let p = &r.outgoing(2000).unwrap().poses[0];
        assert_eq!((p.flags, p.vx), (TELEPORTED, 0.0));
        r.see(&[someone(1, 50.0, 100)], "m40_00", 2030);
        assert_eq!(r.outgoing(2030).unwrap().poses[0].flags, 0);
        r.leave();
        assert!(r.outgoing(3000).is_none());
    }

    fn pose(r: &mut Room, seq: u32, x: f32) {
        let frame = CoopPoseFrame {
            peer: 2,
            seq,
            time_ms: seq * 30,
            world: "m40_00".into(),
            poses: vec![CoopPose {
                key: 9,
                x,
                ..CoopPose::default()
            }],
        };
        r.incoming(&frame, i64::from(seq) * 30);
    }

    #[test]
    fn a_friend_walks_and_only_jumps_when_far() {
        let mut r = open();
        r.follow(9, 5, Kind::Friend, Some(CoopPuppetSpawn::default()));
        let mut all = [someone(1, 0.0, 100), someone(5, 0.0, 100)];
        r.see(&all, "m40_00", 30);
        pose(&mut r, 1, 3.0);
        let Some((5, Step::Go(way))) = r.steps(&all, 200).pop() else {
            panic!("não andou")
        };
        assert_eq!((way.ahead, way.yaw), ([1.0, 0.0], -90.0));
        all[1].at[0] = 2.9;
        assert!(matches!(r.steps(&all, 200)[..], [(5, Step::Go(w))] if w.ahead == [0.0; 2]));
        all[1].at[0] = -9.0;
        assert!(matches!(r.steps(&all, 400)[..], [(5, Step::Jump(..))]));
        assert!(r.steps(&all, 500).is_empty(), "espera o jogo mostrar");
        assert!(matches!(r.steps(&all, 700)[..], [(5, Step::Jump(..))]));
        assert_eq!(r.steps(&all, 1000), [(5, Step::Again)]);
        r.drop_body(5);
        assert_eq!(r.lost(&all, 1000).len(), 1);
        assert!(r.replace(9, 5));
        r.see(&all, "m40_00", 1010);
        // Outro mapa não vale, nem corpo sumido há pouco.
        assert!(r.lost(&all, 400).is_empty());
        assert_eq!(r.lost(&all[..1], 9000)[0].1.position.unwrap().x, 3.0);
        assert!(r.replace(9, 6));
        assert_eq!((r.current(5), r.first(6)), (6, 5));
    }

    #[test]
    fn a_shared_enemy_keeps_its_mind() {
        let mut r = open();
        r.follow(9, 5, Kind::Bound, None);
        r.see(&[someone(1, 0.0, 100)], "m40_00", 30);
        pose(&mut r, 1, 30.0);
        let steps = |r: &mut Room, x| r.steps(&[someone(1, 0.0, 100), someone(5, x, 100)], 900);
        assert!(steps(&mut r, 25.0).is_empty(), "perto do de lá");
        assert!(matches!(steps(&mut r, 20.0)[..], [(5, Step::Go(_))]));
        assert!(matches!(steps(&mut r, 9.0)[..], [(5, Step::Jump(..))]));
    }

    #[test]
    fn a_blow_here_is_undone_and_told_in_the_hosts_scale() {
        let mut r = open();
        let mut who = someone(5, 0.0, 100);
        r.guard(5, true, Some(&who));
        assert_eq!(r.impose(&who, 200.0, 400.0, false), Some(50));
        // A leitura é de antes da vida nova: não é cura, nem golpe na próxima.
        assert!(r.hits(&[who.clone()]).is_empty());
        who.health[0] = 50;
        assert!(r.hits(&[who.clone()]).is_empty());
        who.health[0] = 40;
        let hit = Hit {
            id: 5,
            back: 10,
            amount: 40.0,
        };
        assert_eq!(r.hits(&[who.clone()]), [hit]);
        // A vida nova chega junto com outro golpe, que ainda não foi contado.
        assert_eq!(r.impose(&who, 180.0, 400.0, false), Some(35));
        assert_eq!(r.impose(&who, 160.0, 400.0, false), Some(30));
        assert!(r.hits(&[who.clone()]).is_empty());
        who.health[0] = 30;
        assert_eq!(r.hits(&[who.clone()])[0].amount, 40.0);
        // Um golpe que mata: a cópia daqui já caiu.
        who.health[0] = 0;
        let hits = r.hits(&[who.clone()]);
        assert_eq!((hits[0].back, hits[0].amount), (0, 160.0));
        assert!(r.hits(&[who.clone()]).is_empty());
        assert_eq!(r.impose(&who, 160.0, 400.0, false), None);
        who.health[0] = 9;
        r.guard(5, false, None);
        assert_eq!(r.impose(&who, 0.0, 400.0, true), Some(0));
    }

    #[test]
    fn a_copied_blow_costs_nothing_here() {
        let mut r = open();
        r.follow(9, 5, Kind::Friend, None);
        let scene = |health, striking| {
            let mut me = someone(1, 0.0, 100);
            me.striking = striking;
            [me, someone(5, 3.0, 100), someone(6, 4.0, health)]
        };
        assert!(r.echoes(&scene(100, false), 5_000).is_empty());
        assert!(
            r.echoes(&scene(90, false), 5_010).is_empty(),
            "o jogo tirou"
        );
        r.echo(5, 5_020);
        let back = r.echoes(&scene(70, false), 5_030);
        assert_eq!((back[0].id, back[0].back, back[0].amount), (6, 20, 0.0));
        assert!(r.echoes(&scene(90, false), 5_040).is_empty());
        // A pessoa também golpeou: na dúvida, vale.
        assert!(r.echoes(&scene(80, true), 5_050).is_empty());
        assert!(r.echoes(&scene(60, false), 9_000).is_empty());
    }

    #[test]
    fn who_hits_a_friend_here_does_not_count() {
        let mut r = open();
        r.follow(9, 5, Kind::Friend, None);
        r.guard(5, true, Some(&someone(5, 0.0, 100)));
        let hits = r.hits(&[someone(5, 0.0, 70)]);
        assert_eq!((hits[0].back, hits[0].amount), (30, 0.0));
    }
}
