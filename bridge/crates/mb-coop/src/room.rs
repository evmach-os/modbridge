//! O estado da sala neste jogo: o que vai para os outros, quem segue as poses de quem, e os golpes. Não toca no jogo.

use std::collections::HashMap;

use mb_coop_pose::{Beat, Clock, PERIOD_MS, Pose, Track};
use mb_shim::v1::{CoopPose, CoopPoseFrame, CoopPuppetSpawn, Value, Vec3};

use crate::call::Call;
use crate::chase::{Chase, Move};
use crate::fallen::Friend;
use crate::quality::{Quality, Report};
use crate::spot::{APART_M as BODY_M, Busy, Ground, Shown, beside, flat, inside, loaded};
use crate::{Rules, Someone, Way};

const RUNNING: u32 = 1;
const SPRINTING: u32 = 2;
const AIRBORNE: u32 = 16;
const TELEPORTED: u32 = 256;
const CALM: u32 = 512;
/// Altura no eixo Y.
const UP: usize = 1;

/// Atraso de quem recebe, se a sala não disser.
const DELAY_MS: u32 = 75;
/// Andar, correr e disparar, em m/s.
const RUN: f32 = 2.5;
const SPRINT: f32 = 6.0;
/// Subir ou descer mais rápido que uma escada.
const FALL: f32 = 4.0;
/// Além disto numa leitura só é teleporte: fogueira, elevador quebrado ou carregamento.
const LEAP_M: f32 = 6.0;
/// Depois de um salto, por quanto tempo uma queda sem chão embaixo é culpa dele, e a partir de quantos metros.
const LANDS_MS: i64 = 10_000;
const FELL_M: f32 = 1.5;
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
/// Um inimigo que acabou de surgir ainda cai no chão e perde vida sozinho. Sem ataque da pessoa há pouco, isso não é golpe dela.
const NEWBORN_MS: i64 = 2_000;
const ATTACK_MS: i64 = 5_000;
/// Um golpe daqui ainda pode não estar na vida que quem hospeda diz: até lá, a barra não sobe. E sem notícia dele por mais tempo, não valeu.
const FLIGHT_MS: i64 = 700;
const DOUBT_MS: i64 = 1_800;
/// O inimigo daqui se separou do de quem hospeda.
const APART_M: f32 = 6.0;
const LOST_M: f32 = 15.0;
/// Lutando com a pessoa daqui: a inteligência do jogo decide.
const FIGHT_M: f32 = 6.0;
/// Além disto o jogo não mantém o corpo.
const FAR_M: f32 = 90.0;
/// Um corpo que não é lido por este tempo foi apagado pelo jogo.
const GONE_MS: i64 = 2_000;

/// O número de quem hospeda na sala.
const HOST: u32 = 1;
/// Por onde quem hospeda andou: um ponto a cada tanto, e quantos.
const TRAIL_M: f32 = 0.4;
const TRAIL: usize = 64;
/// A pose de quem hospeda ainda vale.
const FRESH_MS: i64 = 1_000;
/// O jogo assenta antes de alguém ser levado; e quanto se espera quem hospeda aparecer no mesmo lugar.
const SETTLE_MS: i64 = 500;
const HOPE_MS: i64 = 10_000;
/// Já está junto: ninguém é levado à toa.
const TOGETHER_M: f32 = 6.0;
/// O mesmo, ao entrar na sala.
const JOINED_M: f32 = 2.5;
/// Andou isto entre duas leituras: foi levado ("ir até o host").
const TAKEN_M: f32 = 2.0;
/// Quanto se espera o jogo carregar o lugar de quem hospeda.
pub const LOAD_MS: i64 = 6_000;
/// Preso no cenário, ou em cima de alguém, por este tempo.
const STRAY_MS: i64 = 5_000;
/// Um inimigo a esta distância já ataca quem surge.
const FOE_M: f32 = 1.5;

/// A cópia parada só se vira a partir desta diferença, e então vira até o fim: o jogo gira aos poucos, e corrigir cada grau a faz tremer.
const TURN: f32 = 12.0;
const TURNED: f32 = 3.0;
/// Quem segue passo a passo o de quem hospeda: longe assim, ele é levado; e quanto se olha adiante no caminho dele.
const MIRROR_M: f32 = 5.0;
const AHEAD_S: f32 = 0.15;
/// O golpe carrega o corpo (as investidas e os saltos de um chefe): ele sai de onde saiu lá, e até acabar é trazido aos poucos para o lugar e
/// o giro de lá. Abaixo destas diferenças não se mexe; `PULL` = quanto da diferença some a cada `PULL_MS`.
const EXACT_M: f32 = 0.15;
const EXACT_TURN: f32 = 4.0;
const PULL: f32 = 0.25;
const PULL_MS: f32 = 33.0;
/// Fora de um golpe ele vai andando, mas quem levou um golpe daqui cambaleia e fica para trás: o que passar disto é trazido aos poucos também.
const SLACK_M: f32 = 0.6;
/// Daqui em diante, bem mais depressa: um golpe daqui o joga mais de um metro para trás.
const STRETCH_M: f32 = 1.2;
const HARD_PULL: f32 = 0.6;
/// O jogo às vezes engole o pedido de um golpe, no meio de um giro: se ele não começou, é pedido de novo, até este tempo.
const RETRY_MS: i64 = 60;
const GIVE_UP_MS: i64 = 260;
/// Golpes que ainda não chegaram à hora deles.
const COMBO: usize = 8;
/// Até onde o jogo de quem hospeda move um inimigo, a partir dele; em volta do corpo de um amigo, [`Rules::around`]. Mais longe, quem decide é o
/// jogo daqui.
const ALIVE_M: f32 = 60.0;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Kind {
    Friend,
    /// Um inimigo de quem hospeda que não existia aqui.
    Copy,
    /// Um inimigo daqui, ligado ao mesmo de lá.
    Bound,
}

#[derive(Clone, Debug, PartialEq)]
pub enum Step {
    Go(Way),
    Jump([f32; 3], f32),
    /// Quanto somar ao lugar dele, onde ele estava na leitura, e o giro.
    Nudge([f32; 3], [f32; 3], f32),
    /// O jogo o devolve sempre que é levado: some e nasce de novo, no lugar certo.
    Again,
    /// Onde e como o amigo está neste instante, já deslizando entre as poses.
    Be(Pose),
    /// O inimigo repete este golpe.
    Blow(u32),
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
    chase: Chase,
    quality: Quality,
    shown: Shown,
    /// De quem hospeda: por onde andou neste lugar, e a última pose.
    trail: Vec<[f32; 3]>,
    heard_ms: i64,
    /// De um amigo: o inimigo que o viu no jogo dele, e quando o daqui foi avisado.
    seen_by: u32,
    told_ms: i64,
    /// Está se virando.
    turning: bool,
    /// De um inimigo: o golpe do de lá, a conta dele, e a do último repetido aqui.
    /// O último golpe ouvido, e os que esperam a hora em que foram dados: a posição também chega com esse atraso.
    blow: (u32, u32),
    blows: Vec<(i64, u32)>,
    /// O golpe pedido ao jogo daqui que ainda não começou: qual, desde quando, e o último pedido.
    asked: Option<(u32, i64, i64)>,
    /// A última correção durante um golpe.
    pulled_ms: i64,
    copied: Option<u32>,
}

/// Quem entrou na sala de outro surge ao lado dele: ao entrar, depois de um carregamento (a troca de capítulo) ou da morte, e se ficar
/// preso no cenário. Longe, ele só é avisado, e volta se quiser ([`Call`]).
#[derive(Default)]
struct Gather {
    /// Desde quando é para ir.
    due_ms: Option<i64>,
    /// Quem hospeda já foi visto nesta sala.
    met: bool,
    joining: bool,
    last: Option<[f32; 3]>,
    /// Estava fora do jogo: no menu, carregando ou morto.
    away: bool,
    stray_ms: Option<i64>,
    /// Desde quando ela espera o lugar dele carregar aqui, qual é, e se a espera acabou sem ele.
    load_ms: Option<i64>,
    want: Option<[f32; 3]>,
    lost: bool,
    /// O último lugar em que ela estava com os pés no chão.
    firm: Option<([f32; 3], f32)>,
    /// Onde ela estava na última olhada, e de onde saiu no último salto: até quando se volta para lá, e a altura em que chegou.
    stood: Option<[f32; 3]>,
    left: Option<(i64, f32, ([f32; 3], f32))>,
    call: Call,
    /// É hora de dizer à pessoa que ela está longe.
    tell: bool,
}

struct Guard {
    /// A vida certa aqui.
    right: i32,
    /// Quanto vale cada ponto daqui para quem hospeda.
    scale: f64,
    /// A que quem hospeda disse por último. O golpe daqui aparece na hora, e só volta se ele não o contar em [`DOUBT_MS`].
    truth: i32,
    /// O último golpe daqui.
    hit_ms: i64,
    /// Desde a primeira leitura dele guardado.
    since_ms: Option<i64>,
    /// A vida mudou por nossa conta depois da última leitura, que já não vale; e o que faltava contar dela.
    changed: Option<i32>,
}

#[derive(Default)]
struct Path {
    /// Instante e lugar, dos últimos `MEAN_MS`.
    past: Vec<(i64, [f32; 3])>,
    pose: Pose3,
    /// O golpe em curso, o último, e quantos já deu.
    striking: Option<u32>,
    blow: u32,
    blows: u32,
}

#[derive(Clone, Copy, Default)]
struct Pose3 {
    at: [f32; 3],
    yaw: f32,
    pitch: f32,
    velocity: [f32; 3],
    flags: u32,
    /// O salto ainda não foi mandado.
    leapt: bool,
}

#[derive(Default)]
pub struct Room {
    place: String,
    /// O amigo que a pessoa caída assiste.
    pub watched: Option<u32>,
    streaming: Option<i64>,
    delay_ms: u32,
    beat: Beat,
    seq: u32,
    shares: HashMap<u32, Share>,
    paths: HashMap<u32, Path>,
    player: u32,
    striking: bool,
    /// O último pedido ao corpo que a sala recebeu.
    asked: String,
    /// O movimento que já foi contado ([`Someone::scene`]).
    scene: String,
    clocks: HashMap<u32, Clock>,
    following: HashMap<u32, Following>,
    guards: HashMap<u32, Guard>,
    /// O último ataque da pessoa.
    attack_ms: Option<i64>,
    /// O inimigo que viu a pessoa daqui, tranquilo no mundo de quem hospeda.
    spotted: u32,
    gather: Gather,
    /// Progresso a contar no próximo passo.
    pub news: Vec<HashMap<String, Value>>,
    /// Pedidos de corpo retirados antes de ele nascer.
    pub late: Vec<u64>,
}

impl Following {
    fn friend(&mut self, who: &Someone, goal: &Pose, now: i64, steps: &mut Vec<(u32, Step)>) {
        let off = ((goal.yaw - who.yaw + 180.0).rem_euclid(360.0) - 180.0).abs();
        self.turning = off > if self.turning { TURNED } else { TURN };
        let yaw = if self.turning { goal.yaw } else { who.yaw };
        let apart = flat(goal.at, who.at);
        self.quality.saw(apart);
        match self.chase.step(who, goal, yaw, now) {
            Move::Jump(why) if now - self.jumped_ms >= AGAIN_MS => {
                self.jumped_ms = now;
                self.jumps += 1;
                self.chase.jumped();
                self.quality.jumped(why, apart);
                let step = if self.jumps > TRIES {
                    Step::Again
                } else {
                    Step::Jump(goal.at, goal.yaw)
                };
                steps.push((self.id, step));
            }
            Move::Jump(_) => {}
            Move::Go(way, by) => {
                if now - self.jumped_ms >= AGAIN_MS {
                    self.jumps = 0;
                }
                steps.push((self.id, Step::Go(way)));
                if by != [0.0; 3] {
                    steps.push((self.id, Step::Nudge(by, who.at, who.yaw)));
                }
            }
        }
    }
}

fn length(v: [f32; 3]) -> f32 {
    v.iter().map(|v| v * v).sum::<f32>().sqrt()
}

impl Path {
    fn see(&mut self, s: &Someone, now: i64) {
        let blow = (s.striking && !s.player).then(|| s.blow.parse().unwrap_or(0));
        if let Some(new) = blow.filter(|_| self.striking != blow) {
            self.blow = new;
            self.blows = self.blows.wrapping_add(1);
        }
        self.striking = blow;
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
        flags |= s.flags;
        if s.alert == Some(false) {
            flags |= CALM;
        }
        if velocity[UP].abs() > FALL {
            flags |= AIRBORNE;
        }
        self.pose = Pose3 {
            at: s.at,
            yaw: s.yaw,
            pitch: s.pitch,
            velocity,
            flags,
            leapt: self.pose.leapt || leap,
        };
    }
}

fn received(p: &CoopPose) -> Option<Pose> {
    let all = [p.x, p.y, p.z, p.yaw, p.pitch, p.vx, p.vy, p.vz];
    all.iter().all(|v| v.is_finite()).then(|| Pose {
        at: [p.x, p.y, p.z],
        yaw: p.yaw,
        pitch: p.pitch.clamp(-90.0, 90.0),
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
        if self.streaming.is_none() {
            self.gather = Gather::default();
        }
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
        self.gather.away = true;
        self.paths.clear();
        self.place.clear();
        self.news.clear();
        self.striking = false;
        self.asked.clear();
        self.scene.clear();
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
                f.shown = Shown::default();
                f.trail.clear();
                f.heard_ms = i64::MIN / 2;
            }
            self.gather.due_ms = Some(now);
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

    /// O que a pessoa acaba de fazer, com a sala aberta: um golpe, e o que ela pede ao corpo, quando muda.
    pub fn did<'a>(&mut self, player: &'a Someone) -> Vec<(&'static str, &'a str)> {
        let was = std::mem::replace(&mut self.striking, player.striking);
        if !self.is_open() {
            return Vec::new();
        }
        let blow = (player.striking && !was).then_some(("attack", player.blow.as_str()));
        let ask = (self.asked != player.asks).then(|| {
            self.asked.clone_from(&player.asks);
            (crate::ASK, player.asks.as_str())
        });
        let scene = (self.scene != player.scene).then(|| {
            self.scene.clone_from(&player.scene);
            (crate::SCENE, player.scene.as_str())
        });
        blow.into_iter().chain(ask).chain(scene).collect()
    }

    /// Quanto falta para a hora de mandar.
    pub fn left(&self, now: i64) -> i64 {
        self.beat.left(now)
    }

    /// O quadro a mandar agora, se for a hora.
    pub fn outgoing(&mut self, now: i64) -> Option<CoopPoseFrame> {
        let period = self.streaming?;
        if self.place.is_empty() || !self.beat.due(now, period) {
            return None;
        }
        let mut poses = Vec::new();
        for (key, share) in &self.shares {
            let id = share.who.unwrap_or(self.player);
            let Some(path) = self.paths.get(&id) else {
                continue;
            };
            let p = path.pose;
            if !self.seq.is_multiple_of(share.every) && !p.leapt {
                continue;
            }
            poses.push(CoopPose {
                key: *key,
                x: p.at[0],
                y: p.at[1],
                z: p.at[2],
                yaw: p.yaw,
                pitch: p.pitch,
                vx: p.velocity[0],
                vy: p.velocity[1],
                vz: p.velocity[2],
                flags: p.flags | if p.leapt { TELEPORTED } else { 0 },
                body: None,
                seen_by: if id == self.player { self.spotted } else { 0 },
                blow: path.blow,
                blows: path.blows,
            });
        }
        for path in self.paths.values_mut() {
            path.pose.leapt = false;
        }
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
                f.seen_by = p.seen_by;
                f.blow = (p.blow, p.blows);
                // O primeiro que se ouve pode ser antigo.
                let new = f.copied.replace(p.blows).is_some_and(|old| old != p.blows);
                if new && p.blows != 0 {
                    f.blows.push((when.ms(), p.blow));
                    let old = f.blows.len().saturating_sub(COMBO);
                    f.blows.drain(..old);
                }
                f.track.push(when, pose, p.flags & TELEPORTED != 0);
                f.heard_ms = now;
                if (f.trail.last()).is_some_and(|last| flat(*last, pose.at) > LEAP_M) {
                    f.trail.clear();
                }
                let new = (f.trail.last()).is_none_or(|last| flat(*last, pose.at) >= TRAIL_M);
                if new && p.flags & AIRBORNE == 0 {
                    f.trail.push(pose.at);
                    let old = f.trail.len().saturating_sub(TRAIL);
                    f.trail.drain(..old);
                }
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
            chase: Chase::default(),
            quality: Quality::default(),
            shown: Shown::default(),
            trail: Vec::new(),
            heard_ms: i64::MIN / 2,
            seen_by: 0,
            told_ms: i64::MIN / 2,
            turning: false,
            blow: Default::default(),
            blows: Vec::new(),
            asked: None,
            pulled_ms: 0,
            copied: None,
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
        f.shown = Shown::default();
        f.chase = Chase::default();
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

    /// O amigo está com outro corpo. Falso = é o mesmo de antes.
    pub fn dressed(&mut self, key: u32, body: &str) -> bool {
        let spawn = self
            .following
            .get_mut(&key)
            .and_then(|f| f.spawn.as_mut())
            .filter(|s| s.body != body);
        let Some(spawn) = spawn else { return false };
        spawn.body = body.into();
        true
    }

    /// Os inimigos daqui que viram um amigo no jogo dele e aqui ainda não: quem, e o corpo do amigo.
    pub fn noticed(&mut self, all: &[Someone], now: i64) -> Vec<(u32, u32)> {
        let mut seen = Vec::new();
        for f in self.following.values_mut() {
            let fresh = now - f.heard_ms < AGAIN_MS && now - f.told_ms >= AGAIN_MS;
            if f.kind != Kind::Friend || f.seen_by == 0 || !fresh {
                continue;
            }
            let enemy = self.shares.get(&f.seen_by).and_then(|s| s.who);
            let find = |id: u32| all.iter().find(|s| s.id == id && s.alive());
            let Some((enemy, friend)) = enemy.and_then(find).zip(find(f.id)) else {
                continue;
            };
            if enemy.alert == Some(false) && flat(enemy.at, friend.at) <= FAR_M {
                f.told_ms = now;
                seen.push((enemy.id, friend.id));
            }
        }
        seen
    }

    /// O corpo de amigo mais perto deste personagem.
    pub fn closest_friend(&self, who: &Someone, all: &[Someone]) -> Option<u32> {
        let near = |s: &&Someone| self.is_friend(s.id) && s.alive();
        let friends = all.iter().filter(near);
        let far = |s: &&Someone| flat(s.at, who.at);
        friends
            .min_by(|a, b| far(a).total_cmp(&far(b)))
            .map(|s| s.id)
    }

    /// A chave do amigo que tem este corpo.
    pub fn friend_key(&self, id: u32) -> Option<u32> {
        let mut all = self.following.iter();
        let mine = |(_, f): &(&u32, &Following)| f.id == id && f.kind == Kind::Friend;
        all.find(mine).map(|(key, _)| *key)
    }

    /// Onde cada amigo está agora: o corpo dele aqui ou, longe dele, o que as poses dizem.
    pub fn friends(&self, all: &[Someone], now: i64) -> Vec<Friend> {
        let mine = self
            .following
            .iter()
            .filter(|(_, f)| f.kind == Kind::Friend);
        let one = |(key, f): (&u32, &Following)| {
            let clock = self.clocks.get(&f.peer)?;
            let goal = f
                .track
                .sample(clock.at(now, self.delay_ms), |_| false)
                .filter(|_| now - f.heard_ms < GONE_MS)?;
            let body = all.iter().find(|s| s.id == f.id && s.alive());
            let body = body.filter(|s| flat(s.at, goal.at) <= JUMP_M);
            Some(Friend {
                key: *key,
                name: f.spawn.as_ref().map_or("", |s| &s.name).into(),
                at: body.map_or(goal.at, |s| s.at),
                yaw: goal.yaw,
            })
        };
        mine.filter_map(one).collect()
    }

    /// A pessoa está onde a sala a pôs: ninguém a leva para perto de quem hospeda.
    pub fn settle(&mut self) {
        (self.gather.away, self.gather.due_ms) = (false, None);
    }

    pub fn is_puppet(&self, id: u32) -> bool {
        self.following.values().any(|f| f.id == id)
    }

    pub fn is_friend(&self, id: u32) -> bool {
        (self.following.values()).any(|f| f.id == id && f.kind == Kind::Friend)
    }

    /// Um inimigo que a sala divide, dos dois lados.
    pub fn is_shared(&self, id: u32) -> bool {
        self.shares.values().any(|s| s.who == Some(id)) || self.is_puppet(id) && !self.is_friend(id)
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

    pub fn guard(&mut self, id: u32, on: bool, who: Option<&Someone>) {
        if !on {
            self.guards.remove(&id);
        } else if let Some(who) = who {
            let fresh = || Guard {
                right: who.health[0],
                truth: who.health[0],
                hit_ms: i64::MIN / 2,
                since_ms: None,
                scale: 1.0,
                changed: None,
            };
            self.guards.entry(id).or_insert_with(fresh);
        }
    }

    /// Os inimigos que seguem os de quem hospeda, e o que se guarda da vida de cada um.
    pub fn copies(&self) -> Vec<(u32, Option<String>)> {
        let all = self.following.values().filter(|f| f.kind != Kind::Friend);
        let one = |id| {
            let g = self.guards.get(&id)?;
            Some(format!("certo {}, no host {}", g.right, g.truth))
        };
        all.map(|f| (f.id, one(f.id))).collect()
    }

    /// Quem hospeda disse quanta vida há. Devolve a daqui, na proporção; `None` = nada a mudar.
    pub fn impose(
        &mut self,
        who: &Someone,
        health: f64,
        max: f64,
        dead: bool,
        now: i64,
    ) -> Option<i32> {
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
            (g.truth, g.scale) = (right, max / local);
            if !dead && now - g.hit_ms < FLIGHT_MS && right > g.right {
                return None;
            }
            // Um golpe daqui, ainda não contado, continua valendo.
            let uncounted = (g.changed).unwrap_or((g.right - who.health[0]).max(0));
            (g.right, g.changed) = (right, Some(uncounted));
            return Some(if dead { 0 } else { (right - uncounted).max(1) });
        }
        (right != who.health[0]).then_some(right)
    }

    /// Os golpes desde a última leitura.
    pub fn hits(&mut self, all: &[Someone], now: i64) -> Vec<Hit> {
        let mut hits = Vec::new();
        if all.iter().any(|s| s.player && (s.striking || s.attacking)) {
            self.attack_ms = Some(now);
        }
        let attacked = self.attack_ms.is_some_and(|at| now - at < ATTACK_MS);
        let friends: Vec<u32> = (self.following.values())
            .filter(|f| f.kind == Kind::Friend)
            .map(|f| f.id)
            .collect();
        for s in all {
            let Some(g) = self.guards.get_mut(&s.id) else {
                continue;
            };
            let new = now - *g.since_ms.get_or_insert(now) < NEWBORN_MS;
            if g.changed.take().is_some() {
                continue;
            }
            let lost = g.right - s.health[0];
            if lost <= 0 {
                // Cura, ou a área recarregou.
                g.right = s.health[0];
                if g.hit_ms > 0 && now - g.hit_ms >= DOUBT_MS {
                    g.hit_ms = i64::MIN / 2;
                    let back = g.truth - g.right;
                    if back > 0 && s.alive() {
                        g.right = g.truth;
                        hits.push(Hit {
                            id: s.id,
                            back,
                            amount: 0.0,
                        });
                    }
                }
                continue;
            }
            // O que acerta o amigo aqui não conta: quem o fere é a cópia, no jogo dele.
            // E o que um recém-surgido perde sozinho também não.
            let free = friends.contains(&s.id) || new && !attacked;
            let back = if free && s.alive() { lost } else { 0 };
            if back == 0 {
                (g.right, g.hit_ms) = (s.health[0], now);
            }
            // Caiu com um golpe daqui: a vida daqui é arredondada, e na conta exata sobraria lá um restinho de quem já morreu aqui.
            let round = f64::from(u8::from(!s.alive()));
            let amount = if free {
                0.0
            } else {
                (f64::from(lost) + round) * g.scale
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

    /// O meio do mundo daqui: a pessoa ou, caída, o amigo que ela assiste. O corpo dela pode ter ficado longe.
    fn center(&self, me: [f32; 3], now: i64) -> [f32; 3] {
        let watched = self.watched.and_then(|key| self.following.get(&key));
        let at = watched.and_then(|f| {
            let clock = self.clocks.get(&f.peer)?;
            f.track.sample(clock.at(now, self.delay_ms), |_| false)
        });
        at.map_or(me, |goal| goal.at)
    }

    pub fn steps(
        &mut self,
        all: &[Someone],
        now: i64,
        rules: Rules,
        ground: Option<&dyn Ground>,
    ) -> Vec<(u32, Step)> {
        let mut steps = Vec::new();
        self.spotted = 0;
        // Perto de quem o jogo de quem hospeda move o mundo?
        let host = (self.following.values())
            .find(|f| f.kind == Kind::Friend && f.peer == HOST && now - f.heard_ms < FRESH_MS)
            .and_then(|f| f.trail.last().copied());
        let Some(me) = all.iter().find(|s| s.player) else {
            return steps;
        };
        let center = self.center(me.at, now);
        for (key, f) in &mut self.following {
            let who = all.iter().find(|s| s.id == f.id && s.alive());
            let Some((who, clock)) = who.zip(self.clocks.get(&f.peer)) else {
                continue;
            };
            let at = clock.at(now, self.delay_ms);
            let Some(mut goal) = f.track.sample(at, |p| p.flags & AIRBORNE != 0) else {
                continue;
            };
            if flat(goal.at, center) > FAR_M {
                continue;
            }
            if rules.guided && f.kind == Kind::Friend {
                if let Some(ground) = ground {
                    let at = f.shown.at(ground, goal.at, now);
                    if at != goal.at {
                        (goal.at, goal.velocity) = (at, [0.0; 3]);
                    }
                }
                steps.push((f.id, Step::Be(goal)));
                continue;
            }
            // O mundo é de quem hospeda, enquanto o jogo dele move este inimigo.
            let mirrored = rules.mirrored && f.kind != Kind::Friend;
            if mirrored {
                // Também em volta do corpo da pessoa daqui, enquanto o jogo dele mantém esse corpo.
                let ours = |at| flat(at, me.at) <= FAR_M && flat(goal.at, me.at) <= rules.around;
                if host.is_some_and(|at| flat(at, goal.at) > ALIVE_M && !ours(at)) {
                    f.blows.clear();
                    continue;
                }
                let due = f
                    .blows
                    .iter()
                    .filter(|(when, _)| *when as f64 <= at)
                    .count();
                let blow = f.blows.drain(..due).next_back();
                if rules.guided {
                    // O lugar vai pronto, quadro a quadro: não há o que corrigir.
                    if let Some((_, which)) = blow {
                        steps.push((f.id, Step::Blow(which)));
                    }
                    if goal.flags & CALM != 0 && f.kind == Kind::Bound && who.alert == Some(true) {
                        self.spotted = *key;
                    }
                    steps.push((f.id, Step::Be(goal)));
                    continue;
                }
                let off = (goal.yaw - who.yaw + 180.0).rem_euclid(360.0) - 180.0;
                let apart = flat(goal.at, who.at);
                let wrong = apart > EXACT_M || off.abs() > EXACT_TURN;
                // Sem ordem nenhuma, a inteligência do jogo daqui volta a decidir, e daria golpes que o de lá não deu.
                let still = Way {
                    ahead: [0.0; 2],
                    yaw: who.yaw,
                    sprint: false,
                };
                if let Some((_, which)) = blow {
                    steps.push((f.id, Step::Go(still)));
                    if wrong {
                        let height = near_height(who.at[UP], goal.at[UP]);
                        let from = [goal.at[0], height, goal.at[2]];
                        steps.push((f.id, Step::Jump(from, goal.yaw)));
                    }
                    steps.push((f.id, Step::Blow(which)));
                    (f.pulled_ms, f.turning) = (now, false);
                    f.asked = Some((which, now, now));
                    continue;
                }
                if let Some((which, since, last)) = f.asked {
                    let began = who.striking && who.blow.parse() == Ok(which);
                    if began || now - since > GIVE_UP_MS {
                        f.asked = None;
                    } else {
                        // Até ele começar, nada de andar nem virar: é isso que faz o jogo engolir o pedido.
                        steps.push((f.id, Step::Go(still)));
                        if now - last >= RETRY_MS {
                            f.asked = Some((which, since, now));
                            steps.push((f.id, Step::Blow(which)));
                        }
                        continue;
                    }
                }
                if who.striking && apart <= MIRROR_M {
                    steps.push((f.id, Step::Go(still)));
                    let k = pull(PULL, &mut f.pulled_ms, now);
                    if wrong {
                        let height = near_height(who.at[UP], goal.at[UP]);
                        let to = [goal.at[0], height, goal.at[2]];
                        let at = std::array::from_fn(|i| who.at[i] + (to[i] - who.at[i]) * k);
                        steps.push((f.id, Step::Jump(at, who.yaw + off * k)));
                    }
                    continue;
                }
                if apart > SLACK_M && apart <= MIRROR_M {
                    let part = if apart > STRETCH_M { HARD_PULL } else { PULL };
                    let k = pull(part, &mut f.pulled_ms, now) * (apart - SLACK_M) / apart;
                    let height = near_height(who.at[UP], goal.at[UP]);
                    let to = [goal.at[0], height, goal.at[2]];
                    let at = std::array::from_fn(|i| who.at[i] + (to[i] - who.at[i]) * k);
                    steps.push((f.id, Step::Jump(at, who.yaw)));
                }
                goal.at[0] += goal.velocity[0] * AHEAD_S;
                goal.at[2] += goal.velocity[2] * AHEAD_S;
            }
            if f.kind == Kind::Friend {
                f.friend(who, &goal, now, &mut steps);
                continue;
            }
            let apart = flat(goal.at, who.at);
            let above = (goal.at[UP] - who.at[UP]).abs();
            let limit = if mirrored {
                MIRROR_M
            } else if f.kind == Kind::Bound {
                LOST_M
            } else {
                JUMP_M
            };
            if apart > limit || above > JUMP_UP_M && f.kind != Kind::Bound {
                if now - f.jumped_ms >= AGAIN_MS {
                    f.jumped_ms = now;
                    steps.push((f.id, Step::Jump(goal.at, goal.yaw)));
                }
                continue;
            }
            // O mundo é de quem hospeda: quem ainda não viu ninguém lá também não ataca aqui, e faz o que faz lá.
            let calm = goal.flags & CALM != 0;
            if calm && f.kind == Kind::Bound && who.alert == Some(true) {
                self.spotted = *key;
            }
            if f.kind == Kind::Bound
                && !mirrored
                && !calm
                && (apart <= APART_M || flat(who.at, me.at) <= FIGHT_M)
            {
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
                f.turning = false;
                (-ahead[0]).atan2(ahead[1]).to_degrees()
            } else {
                let off = ((goal.yaw - who.yaw + 180.0).rem_euclid(360.0) - 180.0).abs();
                f.turning = off > if f.turning { TURNED } else { TURN };
                if f.turning { goal.yaw } else { who.yaw }
            };
            let way = Way {
                ahead,
                yaw,
                sprint: false,
            };
            steps.push((f.id, Step::Go(way)));
        }
        steps
    }

    /// Para onde a pessoa daqui vai agora, se entrou na sala de outro e não está junto dele: o lugar e o giro.
    pub fn gather(
        &mut self,
        all: &[Someone],
        now: i64,
        ground: &dyn Ground,
    ) -> Option<([f32; 3], f32)> {
        let me = all.iter().find(|s| s.player)?;
        let g = &mut self.gather;
        if !me.alive() {
            g.away = true;
            return None;
        }
        // Uma cena é do jogo, e quem a viu segue de onde ela o deixou.
        if me.busy {
            return None;
        }
        let stood = g.stood.replace(me.at);
        if stood.is_some_and(|before| flat(before, me.at) > LEAP_M) {
            g.left = g.firm.map(|firm| (now + LANDS_MS, me.at[1], firm));
        }
        g.left = g.left.filter(|(until, ..)| now < *until);
        if let Some((_, height, firm)) = g.left
            && me.at[1] < height - FELL_M
            && !loaded(ground, me.at)
        {
            // Levada para onde não há nada: volta de onde saiu, antes de o jogo contar como queda.
            (g.left, g.due_ms, g.load_ms, g.want) = (None, None, None, None);
            g.lost = true;
            return Some(firm);
        }
        if std::mem::take(&mut g.away) {
            g.due_ms = Some(now);
        }
        let host = (self.following.iter())
            .filter(|(_, f)| f.kind == Kind::Friend && f.peer == HOST)
            .min_by_key(|(key, _)| **key)
            .map(|(_, f)| f)
            .filter(|f| now - f.heard_ms < FRESH_MS);
        let expired = g.due_ms.is_some_and(|since| now - since > HOPE_MS);
        let Some((host, clock)) = host.and_then(|f| Some((f, self.clocks.get(&f.peer)?))) else {
            (g.stray_ms, g.load_ms, g.want) = (None, None, None);
            g.call.see(None, now);
            if expired {
                g.due_ms = None;
            }
            return None;
        };
        let goal = host.track.sample(clock.at(now, self.delay_ms), |_| false)?;
        if !std::mem::replace(&mut g.met, true) {
            (g.due_ms, g.joining) = (Some(now), true);
        }
        let far = flat(goal.at, me.at);
        g.tell |= g.call.see(Some(far), now);
        let last = g.last.replace(me.at);
        let on_top = |s: &Someone| {
            !s.player && s.alive() && s.id != host.id && flat(s.at, me.at) < BODY_M / 2.0
        };
        let over = far < BODY_M / 2.0 || all.iter().any(on_top);
        let stuck = inside(ground, me.at);
        let wrong = over || stuck;
        if !stuck {
            g.firm = Some((me.at, me.yaw));
        }
        if !wrong {
            g.stray_ms = None;
        }
        if over && last.is_some_and(|last| flat(last, me.at) > TAKEN_M) {
            // Sem esperar: ficaria um dentro do outro.
            g.due_ms = Some(now - SETTLE_MS);
        }
        let stray = wrong && now - *g.stray_ms.get_or_insert(now) >= STRAY_MS;
        let due = g.due_ms.is_some_and(|since| now - since >= SETTLE_MS);
        if !due && !stray {
            return None;
        }
        g.due_ms = None;
        g.stray_ms = None;
        let joining = std::mem::take(&mut g.joining);
        if !loaded(ground, goal.at) {
            // Ninguém vai antes: no vazio, a pessoa cairia. O jogo carrega o lugar com ela parada aqui.
            if now - *g.load_ms.get_or_insert(now) < LOAD_MS {
                (g.due_ms, g.joining) = (Some(now - SETTLE_MS), joining);
                g.want = Some(goal.at);
                return None;
            }
            (g.load_ms, g.want, g.lost) = (None, None, true);
            return g.firm.filter(|_| stuck);
        }
        g.want = None;
        let waited = g.load_ms.take().is_some();
        if !wrong && !waited && far <= if joining { JOINED_M } else { TOGETHER_M } {
            return None;
        }
        let friend = |id| (self.following.values()).any(|f| f.id == id && f.kind == Kind::Friend);
        let others = all
            .iter()
            .filter(|s| !s.player && s.alive() && s.id != host.id);
        let busy: Vec<Busy> = others
            .map(|s| (s.at, if friend(s.id) { BODY_M } else { FOE_M }))
            .collect();
        let at = beside(ground, goal.at, goal.yaw, &host.trail, &busy);
        // Sem lugar livre em volta dele: esperar é melhor do que ficar dentro do corpo dele. Tenta de novo logo.
        if flat(at, goal.at) < BODY_M / 2.0 && !stuck {
            (g.due_ms, g.joining) = (Some(now), joining);
            return None;
        }
        Some((at, goal.yaw))
    }

    /// Onde este amigo está no jogo dele. O corpo daqui pode ter ficado para trás, esperando o lugar carregar.
    pub fn whereabouts(&self, id: u32) -> Option<[f32; 3]> {
        let of = |f: &&Following| f.id == id && f.kind == Kind::Friend;
        let friend = self.following.values().find(of)?;
        friend.trail.last().copied()
    }

    /// O lugar que o jogo tem de carregar antes de a pessoa ir.
    pub fn wants(&self) -> Option<[f32; 3]> {
        self.gather.want
    }

    /// Verdadeiro uma vez: o lugar não carregou, e a pessoa ficou onde estava.
    pub fn not_there(&mut self) -> bool {
        std::mem::take(&mut self.gather.lost)
    }

    /// Verdadeiro uma vez: a pessoa está longe de quem hospeda, e dá para dizer a ela como voltar.
    pub fn strayed(&mut self) -> bool {
        std::mem::take(&mut self.gather.tell)
    }

    /// Ela pode pedir para voltar agora?
    pub fn may_call(&self) -> bool {
        self.gather.call.is_offered()
    }

    /// `held` = ela segura o botão. Verdadeiro uma vez por aperto.
    pub fn called(&mut self, held: bool, now: i64) -> bool {
        self.gather.call.pressed(held, now)
    }

    /// A chave de quem hospeda, se ele tem corpo aqui.
    pub fn host_key(&self) -> Option<u32> {
        let all = self.following.iter();
        all.filter(|(_, f)| f.kind == Kind::Friend && f.peer == HOST)
            .map(|(key, _)| *key)
            .min()
    }

    /// Como cada amigo está sendo seguido, de tempos em tempos.
    pub fn quality(&mut self, now: i64) -> Vec<Report> {
        let clocks = &self.clocks;
        (self.following.iter_mut())
            .filter(|(_, f)| f.kind == Kind::Friend)
            .filter_map(|(key, f)| {
                let jitter = clocks.get(&f.peer).map_or(0.0, Clock::jitter);
                f.quality.report(*key, jitter, now)
            })
            .collect()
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
        let center = self.center(me.at, now);
        let mut back = Vec::new();
        for f in self.following.values_mut() {
            let gone = f.kind == Kind::Friend && now - f.seen_ms >= GONE_MS;
            let Some((spawn, clock)) = f.spawn.as_ref().zip(self.clocks.get(&f.peer)) else {
                continue;
            };
            let goal = f.track.sample(clock.at(now, self.delay_ms), |_| false);
            let near = goal.filter(|g| gone && flat(g.at, center) < FAR_M);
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

/// Quanto da diferença some agora, desde a última correção, se `part` dela some a cada `PULL_MS`.
fn pull(part: f32, last_ms: &mut i64, now: i64) -> f32 {
    let past = (now - std::mem::replace(last_ms, now)).clamp(0, 100);
    1.0 - (1.0 - part).powf(past as f32 / PULL_MS)
}

/// O chão é o do jogo daqui; só um salto, ou outro andar, muda a altura.
fn near_height(here: f32, there: f32) -> f32 {
    if (there - here).abs() > 1.0 {
        there
    } else {
        here
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::spot::tests::field;

    fn someone(id: u32, x: f32, health: i32) -> Someone {
        Someone {
            id,
            player: id == 1,
            at: [x, 0.0, 0.0],
            health: [health, 100],
            ..Someone::default()
        }
    }

    fn rules(guided: bool) -> Rules {
        Rules {
            game: "",
            saves: "",
            unlisted: |_| false,
            guided,
            mirrored: false,
            around: 0.0,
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
        pose_as(r, seq, x, 0);
    }

    fn pose_as(r: &mut Room, seq: u32, x: f32, flags: u32) {
        let frame = CoopPoseFrame {
            peer: 2,
            seq,
            time_ms: seq * 30,
            world: "m40_00".into(),
            poses: vec![CoopPose {
                key: 9,
                x,
                flags,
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
        let steps = r.steps(&all, 200, rules(false), None);
        let [(5, Step::Go(way)), ..] = steps[..] else {
            panic!("não andou")
        };
        assert_eq!((way.ahead, way.yaw), ([1.0, 0.0], -90.0));
        all[1].at[0] = 2.9;
        assert!(
            matches!(r.steps(&all, 200, rules(false), None)[..], [(5, Step::Go(w))] if w.ahead == [0.0; 2])
        );
        all[1].at[0] = -10.0;
        assert!(matches!(
            r.steps(&all, 400, rules(false), None)[..],
            [(5, Step::Jump(..))]
        ));
        assert!(
            r.steps(&all, 500, rules(false), None).is_empty(),
            "espera o jogo mostrar"
        );
        assert!(matches!(
            r.steps(&all, 700, rules(false), None)[..],
            [(5, Step::Jump(..))]
        ));
        assert_eq!(r.steps(&all, 1000, rules(false), None), [(5, Step::Again)]);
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
    fn who_is_watched_goes_on_however_far_from_the_fallen() {
        let mut r = open();
        r.follow(9, 5, Kind::Friend, Some(CoopPuppetSpawn::default()));
        let all = [someone(1, 0.0, 0), someone(5, 118.0, 100)];
        r.see(&all, "m40_00", 30);
        pose(&mut r, 1, 120.0);
        assert!(r.steps(&all, 200, rules(false), None).is_empty());
        assert!(r.lost(&all[..1], 9000).is_empty());
        r.watched = Some(9);
        assert_eq!(r.steps(&all, 200, rules(false), None).len(), 1);
        assert_eq!(r.lost(&all[..1], 9000).len(), 1);
    }

    #[test]
    fn a_guided_friend_is_exactly_where_the_pose_says() {
        let mut r = open();
        r.follow(9, 5, Kind::Friend, None);
        let all = [someone(1, 0.0, 100), someone(5, -40.0, 100)];
        r.see(&all, "m40_00", 30);
        pose(&mut r, 1, 3.0);
        // Um muro no caminho: ele espera deste lado.
        let mut wall = field();
        assert_eq!(r.steps(&all, 60, rules(true), Some(&wall)).len(), 1);
        pose(&mut r, 3, 6.0);
        wall.0.push([[4.0, 0.0, -9.0], [4.2, 3.0, 9.0]]);
        let Some((5, Step::Be(held))) = r.steps(&all, 400, rules(true), Some(&wall)).pop() else {
            panic!("não foi levado")
        };
        assert_eq!((held.at, held.velocity), ([3.0, 0.0, 0.0], [0.0; 3]));
        let mut r = open();
        r.follow(9, 5, Kind::Friend, None);
        r.see(&all, "m40_00", 30);
        pose(&mut r, 1, 3.0);
        let Some((5, Step::Be(pose))) = r.steps(&all, 200, rules(true), None).pop() else {
            panic!("não foi levado")
        };
        assert_eq!(pose.at, [3.0, 0.0, 0.0]);
    }

    fn host(r: &mut Room, seq: u32, x: f32) {
        let frame = CoopPoseFrame {
            peer: HOST,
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
    fn who_joins_appears_beside_the_host_and_stays_free_after() {
        let mut r = open();
        r.follow(9, 5, Kind::Friend, None);
        let ground = field();
        let mut all = vec![someone(1, 30.0, 100), someone(5, 3.0, 100)];
        let mut now = 0;
        let mut seq = 0;
        let mut run = |r: &mut Room, all: &mut Vec<Someone>, for_ms: i64| {
            let mut went = None;
            let end = now + for_ms;
            while now < end {
                now += 30;
                seq += 1;
                r.see(all, "m40_00", now);
                host(r, seq, 3.0);
                if let Some((at, _)) = r.gather(all, now, &ground) {
                    all[0].at = at;
                    went = Some(at);
                }
            }
            went
        };
        let at = run(&mut r, &mut all, 1_000).expect("surge ao lado");
        assert!((1.0..=2.0).contains(&flat(at, [3.0, 0.0, 0.0])), "{at:?}");
        // Depois, cada um anda por onde quer.
        all[0].at[0] = 40.0;
        assert!(run(&mut r, &mut all, 8_000).is_none());
        assert!(!r.strayed() && !r.may_call());
        // Longe: ninguém o puxa, só fica sabendo como voltar.
        all[0].at = [-49.0, 0.0, 49.0];
        assert!(run(&mut r, &mut all, 60_000).is_none());
        assert!(r.strayed() && !r.strayed() && r.may_call());
        // Fora do mapa: volta, mas não na hora.
        all[0].at = [200.0, 0.0, 0.0];
        assert!(run(&mut r, &mut all, 3_000).is_none());
        assert!(run(&mut r, &mut all, 3_000).is_some());
        // Foi levado para cima do outro: sai do lado na hora.
        all[0].at[0] = 40.0;
        assert!(run(&mut r, &mut all, 100).is_none());
        all[0].at = [3.0, 0.0, 0.1];
        assert!(run(&mut r, &mut all, 1_000).is_some());
        // Uma cena acabou, e a pessoa ficou longe: ela segue de onde está.
        all[0].at[0] = 40.0;
        all[0].busy = true;
        assert!(run(&mut r, &mut all, 2_000).is_none());
        all[0].busy = false;
        assert!(run(&mut r, &mut all, 8_000).is_none());
        // Morreu e voltou longe; morreu e voltou perto.
        for (x, goes) in [(40.0, true), (6.0, false)] {
            all[0].health[0] = 0;
            assert!(run(&mut r, &mut all, 500).is_none());
            (all[0].health[0], all[0].at) = (100, [x, 0.0, 0.0]);
            assert_eq!(run(&mut r, &mut all, 1_000).is_some(), goes);
        }
        // Voltou de um carregamento.
        r.leave();
        all[0].at[0] = 40.0;
        assert!(run(&mut r, &mut all, 1_000).is_some());
    }

    #[test]
    fn who_joins_waits_for_a_free_place_and_never_lands_inside_the_host() {
        let mut r = open();
        r.follow(9, 5, Kind::Friend, None);
        let ground = field();
        let mut all = vec![someone(1, 30.0, 100), someone(5, 3.0, 100)];
        // Inimigos em volta de quem hospeda, sem deixar lugar.
        for i in 0..36 {
            let (sin, cos) = (i as f32 * 10.0).to_radians().sin_cos();
            for by in [0.8, 1.6, 2.4] {
                let mut foe = someone(100 + all.len() as u32, 0.0, 100);
                foe.at = [3.0 + sin * by, 0.0, cos * by];
                all.push(foe);
            }
        }
        let mut seq = 0;
        let mut run = |r: &mut Room, all: &[Someone]| {
            let steps = 0..70;
            steps.into_iter().find_map(|_| {
                seq += 1;
                let now = i64::from(seq) * 30;
                r.see(all, "m40_00", now);
                host(r, seq, 3.0);
                r.gather(all, now, &ground)
            })
        };
        assert_eq!(run(&mut r, &all), None);
        all.truncate(2);
        let (at, _) = run(&mut r, &all).expect("abriu lugar");
        assert!(flat(at, [3.0, 0.0, 0.0]) >= 1.0, "{at:?}");
    }

    /// Um jogo que só carrega o chão um tempo depois de a pessoa chegar; `never` = aquele lugar não carrega.
    struct Slow {
        whole: crate::spot::tests::Map,
        far: std::cell::Cell<bool>,
    }

    impl Ground for Slow {
        fn hit(&self, from: [f32; 3], to: [f32; 3]) -> Option<[f32; 3]> {
            let there = from[0] < 20.0 && !self.far.get();
            if there {
                None
            } else {
                self.whole.hit(from, to)
            }
        }
    }

    #[test]
    fn nobody_goes_before_the_place_is_there() {
        for loads in [true, false] {
            let mut r = open();
            r.follow(9, 5, Kind::Friend, None);
            let ground = Slow {
                whole: field(),
                far: false.into(),
            };
            // O corpo do amigo ficou para trás: o lugar dele ainda não existe aqui.
            let mut all = vec![someone(1, 40.0, 100), someone(5, 45.0, 100)];
            let (mut went, mut asked, mut lost) = (Vec::new(), None, 0);
            for seq in 1..600 {
                let now = i64::from(seq) * 30;
                r.see(&all, "m40_00", now);
                host(&mut r, seq, if seq < 10 { 44.0 } else { 3.0 });
                if seq == 10 {
                    r.gather.due_ms = Some(now);
                }
                if let Some((at, _)) = r.gather(&all, now, &ground) {
                    assert!(ground.far.get(), "foi antes de o lugar existir");
                    all[0].at = at;
                    went.push(at);
                }
                if r.wants().is_some() {
                    asked.get_or_insert(now);
                }
                lost += u32::from(r.not_there());
                ground
                    .far
                    .set(loads && asked.is_some_and(|at| now - at > 2_000));
            }
            assert!(
                asked.is_some() && r.wants().is_none(),
                "pediu, e parou de pedir"
            );
            if loads {
                let far = flat(*went.last().expect("foi"), [3.0, 0.0, 0.0]);
                assert!((1.0..=2.0).contains(&far) && lost == 0, "ao lado: {far}");
            } else {
                assert!(
                    went.is_empty() && lost == 1,
                    "fica onde está, e sabe por quê"
                );
            }
        }
    }

    #[test]
    fn a_jump_into_the_void_brings_the_person_back() {
        let mut r = open();
        r.follow(9, 5, Kind::Friend, None);
        let ground = Slow {
            whole: field(),
            far: false.into(),
        };
        let mut all = vec![someone(1, 40.0, 100), someone(5, 45.0, 100)];
        let (mut back, mut lost, mut lowest) = (Vec::new(), 0, 0.0_f32);
        let mut left = [0.0; 3];
        for seq in 1..400 {
            let now = i64::from(seq) * 30;
            r.see(&all, "m40_00", now);
            host(&mut r, seq, if seq < 100 { 44.0 } else { 3.0 });
            // O corpo dele daqui não anda, mas se sabe onde ele está.
            let there = r.whereabouts(5).expect("já ouvido");
            assert!((there[0] - if seq < 100 { 44.0 } else { 3.0 }).abs() < 0.1);
            if seq == 120 {
                left = all[0].at;
                back.clear();
                all[0].at = [4.0, 0.0, 0.0];
            } else if all[0].at[0] < 20.0 {
                all[0].at[1] -= 0.3;
            }
            lowest = lowest.min(all[0].at[1]);
            if let Some((at, _)) = r.gather(&all, now, &ground) {
                all[0].at = at;
                back.push(at);
            }
            lost += u32::from(r.not_there());
        }
        assert_eq!(back, [left], "uma vez, de volta ao lugar");
        assert_eq!(lost, 1);
        assert!(lowest > -3.0, "caiu {lowest}");
    }

    #[test]
    fn a_fall_without_a_jump_is_the_games() {
        let mut r = open();
        r.follow(9, 5, Kind::Friend, None);
        let ground = Slow {
            whole: field(),
            far: false.into(),
        };
        let mut all = vec![someone(1, 21.0, 100), someone(5, 45.0, 100)];
        for seq in 1..80 {
            let now = i64::from(seq) * 30;
            r.see(&all, "m40_00", now);
            // Andou para fora da beirada, e cai.
            all[0].at[0] = (21.0 - seq as f32 * 0.1).max(19.0);
            if all[0].at[0] < 20.0 {
                all[0].at[1] -= 0.3;
            }
            assert_eq!(r.gather(&all, now, &ground), None);
        }
    }

    #[test]
    fn who_hosts_is_never_taken_anywhere() {
        let mut r = open();
        r.follow(9, 5, Kind::Friend, None);
        let all = [someone(1, 30.0, 100), someone(5, 3.0, 100)];
        for seq in 1..100 {
            let now = i64::from(seq) * 30;
            r.see(&all, "m40_00", now);
            pose(&mut r, seq, 3.0);
            assert!(r.gather(&all, now, &field()).is_none());
        }
    }

    #[test]
    fn a_shared_enemy_keeps_its_mind() {
        let mut r = open();
        r.follow(9, 5, Kind::Bound, None);
        r.see(&[someone(1, 0.0, 100)], "m40_00", 30);
        pose(&mut r, 1, 30.0);
        let steps = |r: &mut Room, x| {
            r.steps(
                &[someone(1, 0.0, 100), someone(5, x, 100)],
                900,
                rules(false),
                None,
            )
        };
        assert!(steps(&mut r, 25.0).is_empty(), "perto do de lá");
        assert!(matches!(steps(&mut r, 20.0)[..], [(5, Step::Go(_))]));
        assert!(matches!(steps(&mut r, 9.0)[..], [(5, Step::Jump(..))]));
    }

    #[test]
    fn an_enemy_calm_in_the_hosts_world_is_calm_here() {
        let mut r = open();
        r.follow(9, 5, Kind::Bound, None);
        let all = [someone(1, 0.0, 100), someone(5, 1.0, 100)];
        r.see(&all, "m40_00", 30);
        // Colado na pessoa daqui, e mesmo assim segue o de lá.
        pose_as(&mut r, 1, 1.0, CALM);
        let steps = r.steps(&all, 900, rules(false), None);
        assert!(matches!(steps[..], [(5, Step::Go(w))] if w.ahead == [0.0; 2]));
        pose_as(&mut r, 2, 1.0, 0);
        assert!(
            r.steps(&all, 1_800, rules(false), None).is_empty(),
            "viu alguém lá"
        );
    }

    #[test]
    fn who_sees_a_friend_there_sees_them_here() {
        // No jogo de quem entrou: o inimigo viu a pessoa, e no de quem hospeda está tranquilo.
        let mut guest = open();
        guest.share(7, None, 1);
        guest.follow(9, 5, Kind::Bound, None);
        let mut all = [someone(1, 0.0, 100), someone(5, 1.0, 100)];
        all[1].alert = Some(true);
        guest.see(&all, "m40_00", 30);
        pose_as(&mut guest, 1, 1.0, CALM);
        guest.steps(&all, 900, rules(false), None);
        let told = guest.outgoing(930).unwrap();
        assert_eq!((told.poses[0].key, told.poses[0].seen_by), (7, 9));

        // No de quem hospeda: o mesmo inimigo passa a ver o corpo do amigo.
        let mut host = open();
        host.share(9, Some(50), 1);
        host.follow(7, 60, Kind::Friend, None);
        let mut all = [
            someone(1, 40.0, 100),
            someone(50, 1.0, 100),
            someone(60, 0.0, 100),
        ];
        all[1].alert = Some(false);
        host.see(&all, "m40_00", 30);
        let told = CoopPoseFrame { peer: 2, ..told };
        host.incoming(&told, 60);
        assert_eq!(host.noticed(&all, 70), [(50, 60)]);
        assert!(host.noticed(&all, 80).is_empty(), "um aviso por vez");
        host.incoming(
            &CoopPoseFrame {
                seq: told.seq + 1,
                time_ms: told.time_ms + 5000,
                ..told
            },
            5_060,
        );
        all[1].alert = Some(true);
        assert!(host.noticed(&all, 5_070).is_empty(), "já viu");
    }

    #[test]
    fn a_blow_here_shows_at_once_and_is_told_in_the_hosts_scale() {
        let mut r = open();
        r.attack_ms = Some(i64::MAX / 2);
        let mut who = someone(5, 0.0, 100);
        r.guard(5, true, Some(&who));
        assert_eq!(r.impose(&who, 200.0, 400.0, false, 0), Some(50));
        // A leitura é de antes da vida nova: não é cura, nem golpe na próxima.
        assert!(r.hits(&[who.clone()], 10).is_empty());
        who.health[0] = 50;
        assert!(r.hits(&[who.clone()], 20).is_empty());
        who.health[0] = 40;
        let hit = Hit {
            id: 5,
            back: 0,
            amount: 40.0,
        };
        assert_eq!(r.hits(&[who.clone()], 1_000), [hit]);
        assert!(r.hits(&[who.clone()], 1_010).is_empty(), "uma vez só");
        // A vida de quem hospeda ainda sem este golpe não o desfaz; com ele, bate.
        assert_eq!(r.impose(&who, 200.0, 400.0, false, 1_100), None);
        assert_eq!(r.impose(&who, 160.0, 400.0, false, 1_200), Some(40));
        assert!(r.hits(&[who.clone()], 1_210).is_empty());
        assert!(r.hits(&[who.clone()], 4_000).is_empty());
        // Quem hospeda também bateu, junto com outro golpe daqui ainda não contado.
        who.health[0] = 35;
        assert_eq!(r.impose(&who, 120.0, 400.0, false, 5_000), Some(25));
        who.health[0] = 25;
        assert!(r.hits(&[who.clone()], 5_010).is_empty());
        assert_eq!(r.hits(&[who.clone()], 5_020)[0].amount, 20.0);
        // Um golpe que mata: a cópia daqui já caiu.
        who.health[0] = 0;
        let hits = r.hits(&[who.clone()], 5_100);
        assert_eq!((hits[0].back, hits[0].amount), (0, 104.0));
        assert!(r.hits(&[who.clone()], 5_110).is_empty());
        assert_eq!(r.impose(&who, 160.0, 400.0, false, 5_200), None);
        who.health[0] = 9;
        r.guard(5, false, None);
        assert_eq!(r.impose(&who, 0.0, 400.0, true, 5_300), Some(0));
    }

    #[test]
    fn a_boss_that_falls_here_falls_there_whatever_the_rounding() {
        // Medido no Resident Evil 4: 17904 de vida lá são 224 aqui, e o golpe final deixava 38.
        for health in [17_904.0, 18_024.0, 13.0, 26_000.0] {
            let mut r = open();
            r.attack_ms = Some(i64::MAX / 2);
            let mut who = someone(5, 0.0, 326);
            r.guard(5, true, Some(&who));
            who.health[0] = r.impose(&who, health, 26_000.0, false, 0).unwrap_or(326);
            assert!(r.hits(&[who.clone()], 10).is_empty());
            assert!(r.hits(&[who.clone()], 20).is_empty());
            who.health[0] = 0;
            let blow = r.hits(&[who.clone()], 1_000)[0].amount;
            assert!(blow >= health, "{blow} de {health}");
        }
    }

    #[test]
    fn what_a_new_enemy_loses_alone_is_nobodys_blow() {
        for attacks in [false, true] {
            let mut r = open();
            let (mut me, mut who) = (someone(1, 0.0, 100), someone(5, 3.0, 88));
            r.guard(5, true, Some(&who));
            assert!(r.hits(&[me.clone(), who.clone()], 1_000).is_empty());
            who.health[0] = 84;
            me.attacking = attacks;
            let hits = r.hits(&[me.clone(), who.clone()], 1_200);
            let expected = if attacks { (0, 4.0) } else { (4, 0.0) };
            assert_eq!((hits[0].back, hits[0].amount), expected);
            // Já assentado, vale tudo: veneno também mata.
            (who.health[0], me.attacking) = (50, false);
            let hits = r.hits(&[me, who], 1_200 + ATTACK_MS);
            assert_eq!(hits[0].back, 0);
        }
    }

    #[test]
    fn a_blow_the_host_never_counted_comes_back_once() {
        let mut r = open();
        r.attack_ms = Some(i64::MAX / 2);
        let mut who = someone(5, 0.0, 100);
        r.guard(5, true, Some(&who));
        who.health[0] = 70;
        assert_eq!(r.hits(&[who.clone()], 1_000)[0].back, 0);
        assert!(r.hits(&[who.clone()], 1_000 + DOUBT_MS - 1).is_empty());
        let back = r.hits(&[who.clone()], 1_000 + DOUBT_MS);
        assert_eq!((back[0].back, back[0].amount), (30, 0.0));
        who.health[0] = 100;
        assert!(r.hits(&[who.clone()], 9_000).is_empty());
    }

    #[test]
    fn a_blow_is_told_once_and_an_ask_when_it_changes() {
        let mut r = open();
        let mut now = |striking, asks: &str| {
            let me = Someone {
                striking,
                blow: "7".into(),
                asks: asks.into(),
                ..someone(1, 0.0, 100)
            };
            let all = r.did(&me);
            all.into_iter()
                .map(|(a, w)| format!("{a} {w}"))
                .collect::<Vec<_>>()
        };
        assert!(now(false, "").is_empty());
        assert_eq!(now(false, "4"), ["ask 4"]);
        assert!(now(false, "4").is_empty());
        assert_eq!(now(true, "5"), ["attack 7", "ask 5"]);
        assert_eq!(now(true, ""), ["ask "]);
    }

    #[test]
    fn a_gesture_is_told_when_it_starts_and_when_it_ends() {
        let mut r = open();
        let mut now = |scene: &str| {
            let me = Someone {
                scene: scene.into(),
                ..someone(1, 0.0, 100)
            };
            let all = r.did(&me);
            all.into_iter()
                .map(|(a, w)| format!("{a} {w}"))
                .collect::<Vec<_>>()
        };
        assert!(now("").is_empty());
        assert_eq!(now("80100"), ["scene 80100"]);
        assert!(now("80100").is_empty());
        assert_eq!(now(""), ["scene "]);
    }

    /// A 80 m de quem hospeda, em volta da pessoa daqui, o golpe do inimigo de lá também vale; a 100 m, o corpo dela lá já não anda.
    #[test]
    fn enemies_around_a_far_guest_still_follow_the_hosts() {
        let blows = |host_at: f32, around: f32| {
            let mirror = Rules {
                mirrored: true,
                around,
                ..rules(false)
            };
            let mut guest = open();
            guest.follow(7, 60, Kind::Friend, None);
            guest.follow(9, 5, Kind::Bound, None);
            guest.delay_ms = 0;
            let all = [someone(1, 0.0, 100), someone(5, 1.0, 100)];
            guest.see(&all, "m40_00", 30);
            let mut seen = 0;
            for i in 1..6u32 {
                let now = i64::from(i) * 30 + 30;
                let pose = |key, x, blows| CoopPose {
                    key,
                    x,
                    blow: 3_000,
                    blows,
                    ..CoopPose::default()
                };
                guest.incoming(
                    &CoopPoseFrame {
                        peer: HOST,
                        seq: i,
                        time_ms: i * 30,
                        world: "m40_00".into(),
                        poses: vec![pose(7, host_at, 0), pose(9, 1.0, i / 3)],
                    },
                    now,
                );
                let steps = guest.steps(&all, now, mirror, None);
                seen += (steps.iter())
                    .filter(|(_, s)| *s == Step::Blow(3_000))
                    .count();
            }
            seen
        };
        assert!(blows(30.0, 0.0) > 0);
        assert_eq!(blows(80.0, 0.0), 0);
        assert!(blows(80.0, 35.0) > 0);
        assert_eq!(blows(100.0, 35.0), 0);
    }

    #[test]
    fn who_hits_a_friend_here_does_not_count() {
        let mut r = open();
        r.follow(9, 5, Kind::Friend, None);
        r.guard(5, true, Some(&someone(5, 0.0, 100)));
        let hits = r.hits(&[someone(5, 0.0, 70)], 10);
        assert_eq!((hits[0].back, hits[0].amount), (30, 0.0));
    }

    #[test]
    fn a_guided_enemy_is_where_the_hosts_is_on_every_frame() {
        let both = Rules {
            mirrored: true,
            ..rules(true)
        };
        let mut guest = open();
        guest.follow(9, 5, Kind::Bound, None);
        // Longe do lugar dele, e a inteligência daqui já viu a pessoa.
        let mut enemy = someone(5, 9.0, 100);
        enemy.alert = Some(true);
        let all = [someone(1, 0.0, 100), enemy];
        guest.see(&all, "m40_00", 30);
        guest.delay_ms = 0;
        let mut seen = Vec::new();
        for i in 1..6u32 {
            let now = i64::from(i) * 30 + 30;
            let pose = CoopPose {
                key: 9,
                x: 1.0,
                flags: CALM,
                blow: 7,
                blows: i / 3,
                ..CoopPose::default()
            };
            let frame = CoopPoseFrame {
                peer: HOST,
                seq: i,
                time_ms: i * 30,
                world: "m40_00".into(),
                poses: vec![pose],
            };
            guest.incoming(&frame, now);
            seen.extend(guest.steps(&all, now, both, None));
        }
        let blows = seen.iter().filter(|(_, s)| *s == Step::Blow(7)).count();
        let places = seen
            .iter()
            .filter(|(_, s)| matches!(s, Step::Be(p) if p.at[0] == 1.0));
        assert_eq!((blows, places.count(), seen.len()), (1, 5, 6), "{seen:?}");
        assert_eq!(guest.spotted, 9, "quem hospeda fica sabendo");
    }

    #[test]
    fn a_mirrored_enemy_repeats_each_blow_once() {
        let mirror = Rules {
            mirrored: true,
            ..rules(false)
        };
        // No jogo de quem hospeda, dois golpes seguidos.
        let mut host = open();
        host.share(9, Some(50), 1);
        let mut told = Vec::new();
        for (i, blow) in ["", "3000", "3000", "3001", ""].into_iter().enumerate() {
            let mut enemy = someone(50, 1.0, 100);
            (enemy.striking, enemy.blow) = (!blow.is_empty(), blow.into());
            let now = 30 * (i as i64 + 1);
            host.see(&[someone(1, 0.0, 100), enemy], "m40_00", now);
            told.extend(host.outgoing(now));
        }
        // No de quem entrou, colado na pessoa: ele repete cada um uma vez, e no resto do tempo segue o de lá.
        let mut guest = open();
        guest.follow(9, 5, Kind::Bound, None);
        let mut all = [someone(1, 0.0, 100), someone(5, 1.0, 100)];
        guest.see(&all, "m40_00", 30);
        guest.delay_ms = 0;
        let mut blows = Vec::new();
        for (i, frame) in told.into_iter().enumerate() {
            let now = 30 * (i as i64 + 2);
            guest.incoming(
                &CoopPoseFrame {
                    peer: HOST,
                    ..frame
                },
                now,
            );
            for _ in 0..2 {
                for (_, step) in guest.steps(&all, now, mirror, None) {
                    match step {
                        Step::Blow(which) => {
                            (all[1].striking, all[1].blow) = (true, which.to_string());
                            blows.push(which);
                        }
                        Step::Go(way) => assert_eq!(way.ahead, [0.0; 2]),
                        other => panic!("{other:?}"),
                    }
                }
            }
        }
        assert_eq!(blows, [3000, 3001]);
    }

    /// Um chefe investe 8 m em 0,6 s, por uma rede com atraso: a cópia sai do mesmo lugar, na mesma hora das poses, e termina com ele.
    #[test]
    fn a_boss_lunges_from_the_same_place_and_ends_with_the_other() {
        let mirror = Rules {
            mirrored: true,
            ..rules(false)
        };
        let lunge = |ms: i64| ((ms - 600) as f32 / 600.0).clamp(0.0, 1.0) * 8.0;
        let mut guest = open();
        guest.follow(9, 5, Kind::Bound, None);
        // A cópia começou 2 m ao lado e virada 40 graus.
        let mut copy = someone(5, 2.0, 100);
        copy.yaw = 40.0;
        let (mut blew, mut worst, mut seq, mut idle) = (None, 0f32, 0, 0);
        for now in (0..2_400).step_by(15) {
            // A pose sai a cada 30 ms e leva 38 ms para chegar.
            if now % 30 == 0 && now >= 60 {
                seq += 1;
                let sent = now - 38;
                let pose = CoopPose {
                    key: 9,
                    x: 1.0 + lunge(sent),
                    blow: 3_005,
                    blows: u32::from(sent >= 600),
                    ..CoopPose::default()
                };
                let frame = CoopPoseFrame {
                    peer: HOST,
                    seq,
                    time_ms: sent as u32,
                    world: "m40_00".into(),
                    poses: vec![pose],
                };
                guest.incoming(&frame, now);
            }
            // O jogo daqui leva a cópia na investida, e um pouco mais longe do que devia.
            copy.striking = blew.is_some_and(|at| now - at < 600);
            copy.blow = "3005".into();
            if copy.striking {
                copy.at[0] += 8.0 * 1.2 * 15.0 / 600.0;
            }
            let all = [someone(1, 0.0, 100), copy.clone()];
            guest.see(&all, "m40_00", now);
            let steps = guest.steps(&all, now, mirror, None);
            let told = steps.iter().any(|(_, s)| matches!(s, Step::Go(_)));
            idle += u32::from(now > 300 && !told);
            for (_, step) in steps {
                match step {
                    Step::Blow(3_005) => {
                        assert!(blew.replace(now).is_none(), "uma vez só");
                        assert!((copy.at[0] - 1.0).abs() < 0.5, "saiu de {}", copy.at[0]);
                        assert!(copy.yaw.abs() < 1.0);
                    }
                    Step::Jump(at, yaw) => (copy.at, copy.yaw) = (at, yaw),
                    Step::Go(way) => copy.at[0] += way.ahead[0] * 6.0 * 0.015,
                    other => panic!("{other:?}"),
                }
            }
            if copy.striking {
                let there = 1.0 + lunge(now - 38 - i64::from(guest.delay_ms));
                worst = worst.max((copy.at[0] - there).abs());
            }
        }
        assert!(blew.is_some());
        assert_eq!(idle, 0, "sem ordem, o jogo daqui decide");
        assert!(worst < 0.8, "durante a investida, {worst} m");
        assert!((copy.at[0] - 9.0).abs() < 0.4, "terminou em {}", copy.at[0]);
    }

    #[test]
    fn a_blow_the_game_swallowed_is_asked_again_for_a_moment() {
        let mirror = Rules {
            mirrored: true,
            ..rules(false)
        };
        let mut r = open();
        r.follow(9, 5, Kind::Bound, None);
        r.delay_ms = 0;
        let mut all = [someone(1, 0.0, 100), someone(5, 1.0, 100)];
        r.see(&all, "m40_00", 30);
        for seq in 1..=2u32 {
            let pose = CoopPose {
                key: 9,
                x: 1.0,
                blow: 3_001,
                blows: seq,
                ..CoopPose::default()
            };
            let frame = CoopPoseFrame {
                peer: HOST,
                seq,
                time_ms: seq * 30,
                world: "m40_00".into(),
                poses: vec![pose],
            };
            r.incoming(&frame, i64::from(seq) * 30);
        }
        let mut blows = |all: &[Someone], from: i64, to: i64| {
            (from..to)
                .step_by(15)
                .flat_map(|now| r.steps(all, now, mirror, None))
                .filter(|(_, s)| matches!(s, Step::Blow(3_001)))
                .count()
        };
        assert_eq!(blows(&all, 60, 135), 2, "não começou: de novo");
        (all[1].striking, all[1].blow) = (true, "3001".into());
        assert_eq!(blows(&all, 135, 900), 0);
    }

    #[test]
    fn who_staggers_here_is_not_left_behind() {
        let mirror = Rules {
            mirrored: true,
            ..rules(false)
        };
        let mut r = open();
        r.follow(9, 5, Kind::Bound, None);
        r.delay_ms = 0;
        // Levou um golpe daqui e não sai do lugar; o de lá segue a 3 m/s.
        let mut all = [someone(1, 0.0, 100), someone(5, 0.0, 100)];
        r.see(&all, "m40_00", 30);
        let (mut worst, mut early) = (0f32, 0);
        for seq in 1..=60u32 {
            let there = seq as f32 * 0.09;
            let pose = CoopPose {
                key: 9,
                x: there,
                vx: 3.0,
                ..CoopPose::default()
            };
            let frame = CoopPoseFrame {
                peer: HOST,
                seq,
                time_ms: seq * 30,
                world: "m40_00".into(),
                poses: vec![pose],
            };
            let now = i64::from(seq) * 30;
            r.incoming(&frame, now);
            for (_, step) in r.steps(&all, now, mirror, None) {
                if let Step::Jump(at, yaw) = step {
                    early += u32::from(there < SLACK_M);
                    assert_eq!(yaw, all[1].yaw, "sem girar o corpo");
                    all[1].at = at;
                }
            }
            worst = worst.max(there - all[1].at[0]);
        }
        assert_eq!(early, 0, "perto, ele só anda");
        assert!((SLACK_M..1.4).contains(&worst), "ficou a {worst} m");
    }

    #[test]
    fn far_from_the_host_the_game_here_decides() {
        let mirror = Rules {
            mirrored: true,
            ..rules(false)
        };
        let mut r = open();
        r.follow(9, 5, Kind::Bound, None);
        r.follow(7, 6, Kind::Friend, None);
        let all = [someone(1, 80.0, 100), someone(5, 81.0, 100)];
        r.see(&all, "m40_00", 30);
        let mut seq = 0;
        let mut hear = |r: &mut Room, host: f32| {
            seq += 1;
            let one = |key, x| CoopPose {
                key,
                x,
                ..CoopPose::default()
            };
            let frame = CoopPoseFrame {
                peer: HOST,
                seq,
                time_ms: seq * 30,
                world: "m40_00".into(),
                poses: vec![one(9, 81.0), one(7, host)],
            };
            r.incoming(&frame, i64::from(seq) * 30);
            r.steps(&all, i64::from(seq) * 30, mirror, None)
                .into_iter()
                .filter(|(id, _)| *id == 5)
                .count()
        };
        assert_eq!(hear(&mut r, 0.0), 0);
        assert_eq!(hear(&mut r, 60.0), 1);
    }

    #[test]
    fn a_still_body_does_not_shake() {
        let mut r = open();
        r.follow(9, 5, Kind::Friend, None);
        let mut all = [someone(1, 0.0, 100), someone(5, 0.0, 100)];
        r.see(&all, "m40_00", 30);
        pose(&mut r, 1, 0.0);
        let mut face = |yaw: f32| {
            all[1].yaw = yaw;
            match r.steps(&all, 200, rules(false), None)[..] {
                [(5, Step::Go(way))] => way.yaw,
                _ => panic!("sem rumo"),
            }
        };
        assert_eq!(face(5.0), 5.0, "quase certo: fica");
        assert_eq!(face(20.0), 0.0);
        assert_eq!(face(6.0), 0.0, "vira até o fim");
        assert_eq!(face(2.0), 2.0);
        assert_eq!(face(-8.0), -8.0);
    }

    /// Um corpo do jogo: corre a 3,9 m/s, dispara a 5,7, e leva um tempo para mudar de velocidade.
    struct Runner {
        body: Someone,
        speed: [f32; 2],
        nudged: f32,
    }

    /// Como um amigo foi seguido: as distâncias, os saltos, e o que foi arrastado parado.
    #[derive(Default)]
    struct Followed {
        apart: Vec<f32>,
        jumps: Vec<(i64, f32)>,
        idle: f32,
    }

    impl Followed {
        fn told(&self) -> String {
            let mut all = self.apart.clone();
            all.sort_by(f32::total_cmp);
            let at = |p: usize| all[(all.len() - 1) * p / 100];
            format!("p50 {:.2} p95 {:.2} pior {:.2}", at(50), at(95), at(100))
        }

        fn p95(&self) -> f32 {
            let mut all = self.apart.clone();
            all.sort_by(f32::total_cmp);
            all[all.len() * 95 / 100]
        }
    }

    /// O amigo faz `path` no jogo dele; a rede leva 38 ms, mais o que `late` disser de cada quadro (`None` = perdido).
    fn follow_a_friend(
        path: impl Fn(i64) -> [f32; 3],
        late: impl Fn(u32) -> Option<i64>,
        ends: i64,
    ) -> Followed {
        const STEP: i64 = 12;
        let mut there = open();
        there.share(9, None, 1);
        let mut here = open();
        here.follow(9, 5, Kind::Friend, None);
        let mut runner = Runner {
            body: Someone {
                at: path(0),
                ..someone(5, 0.0, 100)
            },
            speed: [0.0; 2],
            nudged: 0.0,
        };
        let mut wire: Vec<(i64, CoopPoseFrame)> = Vec::new();
        let mut done = Followed::default();
        for now in (0..ends).step_by(STEP as usize) {
            let friend = Someone {
                at: path(now),
                ..someone(1, 0.0, 100)
            };
            there.see(&[friend], "m40_00", now);
            if let Some(frame) = there.outgoing(now)
                && let Some(extra) = late(frame.seq)
            {
                wire.push((now + 38 + extra, frame));
            }
            wire.sort_by_key(|(at, _)| *at);
            while wire.first().is_some_and(|(at, _)| *at <= now) {
                here.incoming(&wire.remove(0).1, now);
            }
            let me = Someone {
                at: path(now),
                ..someone(1, 0.0, 100)
            };
            let all = [me, runner.body.clone()];
            here.see(&all, "m40_00", now);
            let mut want = [0.0; 2];
            runner.nudged = 0.0;
            for (_, step) in here.steps(&all, now, rules(false), None) {
                match step {
                    Step::Go(way) => {
                        let fast = if way.sprint { 5.7 } else { 3.9 };
                        want = way.ahead.map(|v| v * fast);
                    }
                    Step::Nudge(by, ..) => {
                        runner.nudged = by[0].hypot(by[2]);
                        (0..3).for_each(|i| runner.body.at[i] += by[i]);
                    }
                    Step::Jump(at, _) => {
                        done.jumps.push((now, flat(at, runner.body.at)));
                        runner.body.at = at;
                    }
                    other => panic!("{other:?}"),
                }
            }
            let seconds = STEP as f32 / 1000.0;
            for (i, want) in want.into_iter().enumerate() {
                runner.speed[i] += (want - runner.speed[i]) * (seconds / 0.1).min(1.0);
                runner.body.at[i * 2] += runner.speed[i] * seconds;
            }
            if now > 1_000 {
                done.apart.push(flat(runner.body.at, path(now)));
                let still = flat(path(now), path(now - 1_000)) < 0.01;
                done.idle += if still { runner.nudged } else { 0.0 };
            }
        }
        done
    }

    /// Voltas num retângulo de 30 por 10 m, disparando, com paradas de repente.
    fn laps(now: i64) -> [f32; 3] {
        // 9 s disparando, 2 s parado. Leva 0,3 s para arrancar e 0,2 para parar.
        let (round, t) = (now / 11_000, (now % 11_000).min(9_000) as f32 / 1000.0);
        let start = |t: f32| if t < 0.3 { t * t / 0.6 } else { t - 0.15 };
        let end = (t - 8.8).max(0.0);
        let gone = (round as f32 * 8.75 + start(t) - end * end / 0.4) * 5.7 % 80.0;
        let (x, z) = match gone {
            g if g < 30.0 => (g, 0.0),
            g if g < 40.0 => (30.0, g - 30.0),
            g if g < 70.0 => (70.0 - g, 10.0),
            g => (0.0, 80.0 - g),
        };
        [x, 0.0, z]
    }

    #[test]
    fn a_friend_who_sprints_is_followed_without_a_jump() {
        let all = follow_a_friend(laps, |seq| Some(i64::from(seq % 4)), 60_000);
        println!("{}", all.told());
        assert_eq!(all.jumps, [], "p95 {}", all.p95());
        assert!(all.p95() < 1.1, "p95 {}", all.p95());
        assert_eq!(all.idle, 0.0, "parado, ninguém é arrastado");
    }

    #[test]
    fn losses_and_a_hiccup_do_not_make_the_friend_jump() {
        // Um em cada cem se perde, e a cada 10 s tudo para por 280 ms.
        let late = |seq: u32| {
            let in_round = i64::from(seq % 500) * 20;
            let held = (280 - in_round).max(0);
            (seq % 100 != 50).then_some(held + i64::from(seq % 4))
        };
        let all = follow_a_friend(laps, late, 60_000);
        assert_eq!(all.jumps, [], "p95 {}", all.p95());
        assert!(all.p95() < 1.3, "p95 {}", all.p95());
    }

    #[test]
    fn a_friend_who_was_taken_away_is_jumped_to_once() {
        let bonfire = |now: i64| {
            let on = now as f32 / 1000.0 * 3.9;
            if now < 5_000 {
                [on, 0.0, 0.0]
            } else {
                [on + 40.0, 6.0, 0.0]
            }
        };
        let all = follow_a_friend(bonfire, |_| Some(0), 10_000);
        assert_eq!(all.jumps.len(), 1, "{:?}", all.jumps);
        assert!((5_000..5_200).contains(&all.jumps[0].0), "{:?}", all.jumps);
    }
}
