//! O estado do co-op neste jogo: o que vai para a sala, quem segue as poses de quem, golpes e travas. Não toca no jogo.

use std::collections::{HashMap, HashSet};

use mb_coop_pose::{Body, Clock, Pose, Track};
use mb_cyberpunk_rtti::space::distance;
use mb_shim::v1::{CoopPoseFrame, CoopPuppetSpawn, Vec3};

use crate::motion::{self, AIRBORNE, At, Kind, Orders, Step, TELEPORTED, WEAPON};

/// O jogo tem um mundo só.
pub const WORLD: &str = "night_city";
/// Atraso de quem recebe, se a sala não disser.
const DELAY_MS: u32 = 75;
const PERIOD_MS: i64 = 30;
/// Sem ser lido por este tempo, saiu de perto.
const GONE_MS: i64 = 1_000;
/// Menos que isto da vida é regeneração ou arredondamento.
const SCRATCH: f64 = 0.001;
/// Protegido, ninguém passa de um restinho de vida: chegar aqui é um golpe que mataria.
const LETHAL: f64 = 0.02;
/// Quem tem menos que isto aparece com isto, ou o próximo golpe não teria o que tirar.
const SHOWN: f64 = 0.05;
/// O jogo leva uns quadros para devolver a vida.
const RESTORE_MS: i64 = 300;
/// Além disto o jogo não mantém o corpo do amigo; ele volta quando os dois se aproximam.
const FAR_M: f64 = 90.0;
/// Um corpo criado por nós que não é lido por este tempo foi apagado pelo jogo.
const LOST_MS: i64 = 3_000;
/// De quão perto se mexe num corpo ou baú com um botão, e com a mão do VR: o corpo se espalha em volta do ponto dele.
const REACH_M: f64 = 2.2;
const TOUCH_M: f64 = 1.1;
/// Um corpo que a sala não travou neste tempo não é dela.
const CLOSED_MS: i64 = 10_000;

/// Uma entidade como a leitura a viu por último.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Seen {
    pub at: At,
    pub yaw: f32,
    pub pitch: f32,
    pub health: f64,
    pub max_health: f64,
    pub alive: bool,
    pub armed: bool,
    /// Altura dos olhos; só do jogador.
    pub eyes: f32,
    pub ms: i64,
    pub(crate) velocity: [f32; 3],
    pub(crate) flags: u32,
}

impl Seen {
    fn fraction(&self) -> Option<f64> {
        (self.max_health > 0.0).then(|| (self.health / self.max_health).clamp(0.0, 1.0))
    }
}

struct Share {
    entity: u64,
    every: u32,
}

/// Quem segue as poses de uma chave.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Puppet {
    pub entity: u64,
    pub kind: Kind,
    /// Criado por nós: some no fim. Falso = é do jogo.
    pub ours: bool,
}

/// O pedido do boneco foi retirado, ou veio outro da mesma chave, antes de ele nascer.
#[derive(Debug)]
pub struct Retired;

struct Following {
    puppet: Puppet,
    /// O pedido que o pôs aqui.
    turn: u64,
    /// O id que a sala conhece; recriado, o corpo tem outro.
    first: u64,
    spawn: Option<CoopPuppetSpawn>,
    since_ms: i64,
    peer: u32,
    track: Track,
    orders: Orders,
}

/// Uma entidade em que o golpe daqui não tira vida.
#[derive(Default)]
struct Guard {
    /// A vida a mostrar aqui, de 0 a 1.
    right: Option<f64>,
    /// O tamanho da vida no jogo do host: o golpe vai nessa escala.
    scale: f64,
    /// Já contado até aqui, enquanto o jogo não devolve a vida.
    low: Option<f64>,
    asked_ms: i64,
}

/// Um golpe a contar para a sala.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Hit {
    pub entity: u64,
    pub amount: f64,
}

/// O que um boneco faz agora.
#[derive(Debug, Clone, PartialEq)]
pub struct Move {
    pub entity: u64,
    pub step: Step,
    /// Para onde olha e onde estão os punhos, no mapa; só de quem está em VR.
    pub reach: Option<Reach>,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Reach {
    pub gaze: Option<At>,
    pub left: Option<At>,
    pub right: Option<At>,
}

#[derive(Default)]
pub struct Room {
    pub player: u64,
    seen: HashMap<u64, Seen>,
    streaming: Option<i64>,
    delay_ms: u32,
    sent_ms: i64,
    seq: u32,
    shares: HashMap<u32, Share>,
    clocks: HashMap<u32, Clock>,
    following: HashMap<u32, Following>,
    /// Quantos pedidos sobre bonecos já chegaram; numera cada um.
    turns: u64,
    /// O último pedido de boneco de cada chave que ninguém retirou.
    wanted: HashMap<u32, u64>,
    guards: HashMap<u64, Guard>,
    locks: HashSet<u64>,
    /// Corpos fechados antes de a sala pedir, e desde quando.
    closed: HashMap<u64, i64>,
    /// Inimigos divididos cuja morte já se viu.
    fallen: HashSet<u64>,
    /// Onde estão os baús.
    things: HashMap<u64, At>,
}

impl Room {
    // ---- a leitura

    pub fn see(&mut self, id: u64, mut now: Seen) {
        if let Some(old) = self.seen.get(&id).filter(|o| now.ms - o.ms < GONE_MS) {
            let seconds = (now.ms - old.ms) as f64 / 1000.0;
            (now.velocity, now.flags) = motion::speed(old.at, now.at, seconds);
        }
        if now.armed {
            now.flags |= WEAPON;
        }
        self.seen.insert(id, now);
    }

    /// Esquece quem saiu de perto.
    pub fn sweep(&mut self, now_ms: i64) {
        self.seen.retain(|_, s| now_ms - s.ms < 10 * GONE_MS);
    }

    pub fn get(&self, id: u64) -> Option<&Seen> {
        self.seen.get(&id)
    }

    /// Quem está à vista a até `radius` do jogador.
    pub fn near(&self, radius: f64, now_ms: i64) -> Vec<u64> {
        let Some(me) = self.seen.get(&self.player) else {
            return Vec::new();
        };
        let close = |s: &Seen| now_ms - s.ms < GONE_MS && distance(s.at, me.at) < radius;
        let all = self.seen.iter().filter(|(_, s)| close(s));
        all.map(|(id, _)| *id).collect()
    }

    // ---- mandar

    /// `None` = desliga.
    pub fn stream(&mut self, period_ms: Option<u32>, delay_ms: u32) {
        let period = |p| {
            if p == 0 {
                PERIOD_MS
            } else {
                i64::from(p).clamp(20, 1_000)
            }
        };
        self.streaming = period_ms.map(period);
        self.delay_ms = if delay_ms == 0 {
            DELAY_MS
        } else {
            delay_ms.min(1_000)
        };
    }

    pub fn is_open(&self) -> bool {
        self.streaming.is_some()
    }

    /// Entidade 0 = o jogador, seja quem for: carregar um save pode trocar o id.
    pub fn share(&mut self, key: u32, entity: u64, every: u32) {
        let every = every.max(1);
        self.shares.insert(key, Share { entity, every });
    }

    pub fn unshare(&mut self, key: u32) {
        self.shares.remove(&key);
    }

    /// O quadro a mandar agora, se for a hora. `body` só é pedido para o jogador.
    pub fn outgoing(
        &mut self,
        now_ms: i64,
        body: impl FnOnce(f32) -> Option<Body>,
    ) -> Option<CoopPoseFrame> {
        let period = self.streaming?;
        if now_ms - self.sent_ms < period {
            return None;
        }
        let mut poses = Vec::new();
        let mut body = Some(body);
        for (key, share) in &self.shares {
            let mine = share.entity == 0;
            let id = if mine { self.player } else { share.entity };
            let Some(s) = self.seen.get(&id).filter(|s| now_ms - s.ms < GONE_MS) else {
                continue;
            };
            let jumped = s.flags & TELEPORTED != 0;
            if !self.seq.is_multiple_of(share.every) && !jumped {
                continue;
            }
            // A leitura é de uns ms atrás: leva a pose até agora.
            let late = (now_ms - s.ms).min(100) as f32 / 1000.0;
            let up = if s.flags & AIRBORNE != 0 { 3 } else { 2 };
            let pose = Pose {
                at: std::array::from_fn(|i| {
                    s.at[i] as f32 + if i < up { s.velocity[i] * late } else { 0.0 }
                }),
                yaw: s.yaw,
                pitch: s.pitch,
                velocity: s.velocity,
                flags: s.flags,
                body: body.take_if(|_| mine).and_then(|b| b(s.eyes)),
            };
            poses.push(motion::to_wire(*key, &pose));
        }
        self.sent_ms = now_ms;
        self.seq = self.seq.wrapping_add(1);
        (!poses.is_empty()).then(|| CoopPoseFrame {
            peer: 0,
            seq: self.seq,
            time_ms: now_ms as u32,
            world: WORLD.into(),
            poses,
        })
    }

    // ---- receber

    pub fn incoming(&mut self, frame: &CoopPoseFrame, now_ms: i64) {
        if frame.world != WORLD {
            return;
        }
        let clock = self.clocks.entry(frame.peer).or_default();
        let Some(when) = clock.frame(frame.seq, frame.time_ms, now_ms) else {
            return;
        };
        for p in &frame.poses {
            let Some(f) = self.following.get_mut(&p.key) else {
                continue;
            };
            if let Some(pose) = motion::from_wire(p) {
                f.peer = frame.peer;
                f.track.push(when, pose, p.flags & TELEPORTED != 0);
            }
        }
    }

    /// Chegou um pedido de boneco; ele toma o lugar de outro da mesma chave que ainda não nasceu.
    pub fn ask(&mut self, key: u32) -> u64 {
        self.turns += 1;
        self.wanted.insert(key, self.turns);
        self.turns
    }

    /// Chegou um pedido para tirar o boneco da chave, ou o de todas: quem ainda não nasceu não entra mais.
    pub fn retire(&mut self, key: Option<u32>) -> u64 {
        self.turns += 1;
        match key {
            Some(key) => drop(self.wanted.remove(&key)),
            None => self.wanted.clear(),
        }
        self.turns
    }

    /// O pedido ainda é o que vale para a chave.
    pub fn wants(&self, key: u32, turn: u64) -> bool {
        self.wanted.get(&key) == Some(&turn)
    }

    /// Repetir a chave troca o boneco; o anterior volta para quem o desfaz. Erro = o pedido foi retirado, e nada muda.
    pub fn follow(
        &mut self,
        key: u32,
        turn: u64,
        puppet: Puppet,
    ) -> Result<Option<Puppet>, Retired> {
        if !self.wants(key, turn) {
            return Err(Retired);
        }
        let new = Following {
            puppet,
            turn,
            first: puppet.entity,
            spawn: None,
            since_ms: 0,
            peer: 0,
            track: Track::new(2),
            orders: Orders::default(),
        };
        Ok(self.following.insert(key, new).map(|f| f.puppet))
    }

    /// Tira o boneco da chave, se ele é de antes do pedido `turn`.
    pub fn unfollow(&mut self, key: u32, turn: u64) -> Option<Puppet> {
        self.following.get(&key).filter(|f| f.turn < turn)?;
        self.following.remove(&key).map(|f| f.puppet)
    }

    pub fn puppet(&self, key: u32) -> Option<Puppet> {
        self.following.get(&key).map(|f| f.puppet)
    }

    pub fn is_puppet(&self, entity: u64) -> bool {
        self.following.values().any(|f| f.puppet.entity == entity)
    }

    pub fn is_friend(&self, entity: u64) -> bool {
        let mut all = self.following.values().map(|f| f.puppet);
        all.any(|p| p.entity == entity && p.kind == Kind::Friend)
    }

    /// O pedido que criou o boneco, para recriá-lo.
    pub fn remember(&mut self, key: u32, spawn: CoopPuppetSpawn, now_ms: i64) {
        if let Some(f) = self.following.get_mut(&key) {
            (f.spawn, f.since_ms) = (Some(spawn), now_ms);
        }
    }

    /// Do id que a sala conhece para o de agora.
    pub fn current(&self, first: u64) -> u64 {
        let found = self.following.values().find(|f| f.first == first);
        found.map_or(first, |f| f.puppet.entity)
    }

    /// O contrário de [`Room::current`].
    pub fn first(&self, entity: u64) -> u64 {
        let found = self.following.values().find(|f| f.puppet.entity == entity);
        found.map_or(entity, |f| f.first)
    }

    /// Os corpos de amigos que o jogo apagou e já podem voltar, cada um com o número do pedido e onde o amigo está agora.
    pub fn lost(&mut self, now_ms: i64) -> Vec<(u32, u64, CoopPuppetSpawn)> {
        let Some(me) = self
            .seen
            .get(&self.player)
            .filter(|s| now_ms - s.ms < GONE_MS)
        else {
            return Vec::new();
        };
        let mut all = Vec::new();
        for (key, f) in &mut self.following {
            let last = self.seen.get(&f.puppet.entity).map_or(f.since_ms, |s| s.ms);
            let (Some(spawn), Some(clock)) = (&f.spawn, self.clocks.get(&f.peer)) else {
                continue;
            };
            if f.puppet.kind != Kind::Friend || now_ms - last.max(f.since_ms) < LOST_MS {
                continue;
            }
            let goal = f.track.sample(clock.at(now_ms, self.delay_ms), |_| false);
            let Some(at) = goal.map(|g| g.at.map(f64::from)) else {
                continue;
            };
            if distance(at, me.at) < FAR_M {
                f.since_ms = now_ms;
                let [x, y, z] = at;
                let position = Some(Vec3 { x, y, z });
                all.push((
                    *key,
                    f.turn,
                    CoopPuppetSpawn {
                        position,
                        ..spawn.clone()
                    },
                ));
            }
        }
        all
    }

    /// O corpo recriado toma o lugar do que sumiu. Falso = ninguém mais o quer.
    pub fn replace(&mut self, key: u32, turn: u64, entity: u64) -> bool {
        let same = |f: &&mut Following| f.turn == turn && f.spawn.is_some();
        let Some(f) = self.following.get_mut(&key).filter(same) else {
            return false;
        };
        let old = std::mem::replace(&mut f.puppet.entity, entity);
        f.orders = Orders::default();
        if let Some(g) = self.guards.remove(&old) {
            self.guards.insert(entity, g);
        }
        if self.locks.remove(&old) {
            self.locks.insert(entity);
        }
        true
    }

    pub fn moves(&mut self, now_ms: i64) -> Vec<Move> {
        let mut all = Vec::new();
        let me = self.seen.get(&self.player).map(|s| s.at);
        for f in self.following.values_mut() {
            let Some(clock) = self.clocks.get(&f.peer) else {
                continue;
            };
            let id = f.puppet.entity;
            let Some(s) = self
                .seen
                .get(&id)
                .filter(|s| s.alive && now_ms - s.ms < GONE_MS)
            else {
                continue;
            };
            let at = clock.at(now_ms, self.delay_ms);
            let Some(goal) = f.track.sample(at, |p| p.flags & AIRBORNE != 0) else {
                continue;
            };
            if me.is_none_or(|me| distance(me, goal.at.map(f64::from)) > FAR_M) {
                continue;
            }
            let step = f.orders.next(f.puppet.kind, s.at, s.yaw, &goal, now_ms);
            // Sem VR vai vazio, para soltar o que estiver preso.
            let hand = |h: Option<mb_coop_pose::Hand>| Some(motion::in_world(&goal, h?.limb.at));
            let reach = (f.puppet.kind == Kind::Friend).then(|| Reach {
                gaze: goal.body.map(|b| motion::gaze(&goal, &b.head)),
                left: goal.body.and_then(|b| hand(b.left)),
                right: goal.body.and_then(|b| hand(b.right)),
            });
            if step != Step::Stay || reach.is_some() {
                all.push(Move {
                    entity: id,
                    step,
                    reach,
                });
            }
        }
        all
    }

    // ---- vida

    pub fn guard(&mut self, entity: u64, on: bool) {
        if on {
            // A vida de antes: um golpe pode cair já no próximo instante, antes da primeira conta.
            let right = self.seen.get(&entity).and_then(Seen::fraction);
            let fresh = || Guard {
                right,
                ..Guard::default()
            };
            self.guards.entry(entity).or_insert_with(fresh);
        } else {
            self.guards.remove(&entity);
        }
    }

    pub fn is_guarded(&self, entity: u64) -> bool {
        self.guards.contains_key(&entity)
    }

    /// O host disse quanta vida há. Devolve a fração a aplicar aqui; o máximo de cada jogo pode ser outro.
    pub fn impose(&mut self, entity: u64, health: f64, max_health: f64) -> Option<f64> {
        let local = self.seen.get(&entity).map_or(0.0, |s| s.max_health);
        let scale = if max_health > 0.0 { max_health } else { local };
        if scale <= 0.0 || !health.is_finite() || !scale.is_finite() {
            return None;
        }
        let mut right = (health / scale).clamp(0.0, 1.0);
        if let Some(g) = self.guards.get_mut(&entity) {
            right = right.max(SHOWN);
            // Até o jogo mostrar a vida nova, a de antes não é um golpe.
            let now = self.seen.get(&entity).and_then(Seen::fraction);
            let known = g.low.or(g.right);
            // Mas o que baixou e ainda não foi contado é.
            let uncounted = known.filter(|known| now.is_some_and(|now| now < known - SCRATCH));
            let low = uncounted.or(now.filter(|now| *now < right - SCRATCH));
            *g = Guard {
                right: Some(right),
                scale,
                low,
                asked_ms: g.asked_ms,
            };
        }
        Some(right)
    }

    /// Os golpes desde a última vez e a vida a devolver a quem os levou.
    pub fn hits(&mut self, now_ms: i64) -> (Vec<Hit>, Vec<(u64, f64)>) {
        let (mut hits, mut back) = (Vec::new(), Vec::new());
        for (id, g) in &mut self.guards {
            let Some(s) = self.seen.get(id).filter(|s| now_ms - s.ms < GONE_MS) else {
                continue;
            };
            let Some(now) = s.fraction() else { continue };
            let right = *g.right.get_or_insert(now);
            let known = g.low.unwrap_or(right);
            if now < known - SCRATCH {
                let scale = if g.scale > 0.0 { g.scale } else { s.max_health };
                let lost = if now <= LETHAL {
                    known + LETHAL
                } else {
                    known - now
                };
                hits.push(Hit {
                    entity: *id,
                    amount: lost * scale,
                });
                g.low = Some(now);
                g.asked_ms = i64::MIN / 2;
            } else if now >= right - SCRATCH {
                g.low = None;
            }
            if g.low.is_some() && now_ms - g.asked_ms >= RESTORE_MS {
                g.asked_ms = now_ms;
                back.push((*id, right));
            }
        }
        (hits, back)
    }

    // ---- travas

    pub fn lock(&mut self, entity: u64, on: bool) {
        self.closed.remove(&entity);
        if on {
            self.locks.insert(entity);
        } else {
            self.locks.remove(&entity);
        }
    }

    pub fn place(&mut self, thing: u64, at: At) {
        self.things.insert(thing, at);
    }

    /// Os corpos a fechar agora, antes de a sala pedir: entre a morte e o pedido dela, o jogo entregaria o saque por fora. E os
    /// que ela não quis, a abrir de novo.
    pub fn closing(&mut self, now_ms: i64) -> (Vec<u64>, Vec<u64>) {
        let enemies = self
            .following
            .values()
            .filter(|f| f.puppet.kind == Kind::Enemy)
            .map(|f| f.puppet.entity);
        let shared = self.shares.values().map(|s| s.entity).filter(|e| *e != 0);
        let all: HashSet<u64> = enemies.chain(shared).collect();
        self.fallen.retain(|id| all.contains(id));
        let mut close = Vec::new();
        for id in all {
            if self.seen.get(&id).is_some_and(|s| !s.alive) && self.fallen.insert(id) {
                close.push(id);
                if !self.locks.contains(&id) {
                    self.closed.insert(id, now_ms);
                }
            }
        }
        let late = |_: &u64, since: &mut i64| now_ms - *since > CLOSED_MS;
        let open = self.closed.extract_if(late).map(|(id, _)| id).collect();
        (close, open)
    }

    /// A coisa travada ao alcance do jogador, a mais perto. `palm` = a mão que se fechou, no mapa.
    pub fn at_hand(&self, palm: Option<At>) -> Option<u64> {
        let (from, reach) = match palm {
            Some(palm) => (palm, TOUCH_M),
            None => (self.seen.get(&self.player)?.at, REACH_M),
        };
        let far = |id: &&u64| {
            let at = self.seen.get(id).map(|s| s.at);
            at.or_else(|| self.things.get(id).copied())
                .map_or(f64::MAX, |at| distance(at, from))
        };
        let best = self.locks.iter().min_by(|a, b| far(a).total_cmp(&far(b)))?;
        (far(&best) <= reach).then_some(*best)
    }

    /// Fim da sala. Devolve o que há para desfazer no jogo.
    /// Fica só o boneco pedido depois de `turn`: ele já é da próxima sala.
    pub fn reset(&mut self, turn: u64) -> Leftovers {
        let mut old = std::mem::take(self);
        self.player = old.player;
        self.seen = old.seen;
        self.turns = old.turns;
        self.wanted = old.wanted;
        self.following = old.following.extract_if(|_, f| f.turn > turn).collect();
        for f in self.following.values() {
            let id = f.puppet.entity;
            self.guards.extend(old.guards.remove_entry(&id));
            self.locks.extend(old.locks.take(&id));
        }
        Leftovers {
            puppets: old.following.into_values().map(|f| f.puppet).collect(),
            guards: old.guards.into_keys().collect(),
            locks: old
                .locks
                .into_iter()
                .chain(old.closed.into_keys())
                .collect(),
        }
    }
}

#[derive(Debug, Default, PartialEq, Eq)]
pub struct Leftovers {
    pub puppets: Vec<Puppet>,
    pub guards: Vec<u64>,
    pub locks: Vec<u64>,
}

impl Leftovers {
    pub fn is_empty(&self) -> bool {
        *self == Leftovers::default()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const ME: u64 = 1;
    const HIM: u64 = 2;

    fn seen(x: f64, health: f64, ms: i64) -> Seen {
        Seen {
            at: [x, 0.0, 0.0],
            health,
            max_health: 100.0,
            alive: health > 0.0,
            eyes: 1.7,
            ms,
            ..Seen::default()
        }
    }

    fn room() -> Room {
        let mut r = Room {
            player: ME,
            ..Room::default()
        };
        r.see(ME, seen(0.0, 100.0, 0));
        r
    }

    #[test]
    fn so_manda_com_a_sala_aberta_e_no_ritmo() {
        let mut r = room();
        r.share(7, 0, 1);
        assert!(r.outgoing(100, |_| None).is_none());
        r.stream(Some(30), 0);
        r.see(ME, seen(0.2, 100.0, 50));
        let f = r.outgoing(100, |_| None).unwrap();
        assert_eq!((f.poses[0].key, f.world.as_str()), (7, WORLD));
        // 4 m/s, mais 50 ms de estrada.
        assert!((f.poses[0].vx - 4.0).abs() < 1e-3 && (f.poses[0].x - 0.4).abs() < 1e-3);
        assert!(r.outgoing(110, |_| None).is_none());
        // Num carregamento ninguém é lido, e nada vai.
        assert!(r.outgoing(5_000, |_| None).is_none());
    }

    #[test]
    fn o_boneco_segue_a_pose_do_amigo() {
        let (mut a, mut b) = (room(), room());
        a.stream(Some(30), 0);
        a.share(7, 0, 1);
        b.stream(Some(30), 0);
        let turn = b.ask(7);
        let him = Puppet {
            entity: HIM,
            kind: Kind::Friend,
            ours: true,
        };
        b.follow(7, turn, him).unwrap();
        for i in 0..20 {
            let ms = i * 50;
            a.see(ME, seen(3.0 + 0.1 * i as f64, 100.0, ms));
            b.see(HIM, seen(3.0, 100.0, ms));
            if let Some(f) = a.outgoing(ms, |_| None) {
                b.incoming(&f, ms);
            }
        }
        let all = b.moves(950);
        let Step::Walk { to, .. } = all[0].step else {
            panic!("{all:?}")
        };
        // Vai aonde ele estava há 75 ms, mais um pouco à frente.
        assert!(all[0].entity == HIM && (to[0] - 5.55).abs() < 0.2, "{to:?}");
        // De outro mundo, ou de chave que ninguém segue, não vale.
        let mut lost = a.outgoing(2_000, |_| None).unwrap_or_default();
        lost.world = "outro".into();
        b.incoming(&lost, 2_000);
    }

    #[test]
    fn o_corpo_que_o_jogo_apagou_volta_com_o_mesmo_nome_para_a_sala() {
        let (mut a, mut b) = (room(), room());
        a.stream(Some(30), 0);
        a.share(7, 0, 1);
        let him = Puppet {
            entity: HIM,
            kind: Kind::Friend,
            ours: true,
        };
        let turn = b.ask(7);
        b.follow(7, turn, him).unwrap();
        b.remember(7, CoopPuppetSpawn::default(), 0);
        b.guard(HIM, true);
        for ms in (0..4_000).step_by(50) {
            // Ele foi até 200 m e o corpo sumiu daqui; depois voltou.
            let x = if ms < 3_500 { 200.0 } else { 20.0 };
            a.see(ME, seen(x, 100.0, ms));
            b.see(ME, seen(0.0, 100.0, ms));
            if let Some(f) = a.outgoing(ms, |_| None) {
                b.incoming(&f, ms);
            }
            if ms < 3_500 {
                assert!(b.lost(ms).is_empty());
            }
        }
        let back = b.lost(4_000);
        assert_eq!((back.len(), back[0].2.position.unwrap().x), (1, 20.0));
        assert!(b.lost(4_050).is_empty(), "um pedido por vez");
        assert!(!b.replace(7, turn + 1, 44), "de outro pedido");
        assert!(b.replace(7, turn, 33));
        assert_eq!((b.current(HIM), b.first(33)), (33, HIM));
        assert!(b.is_guarded(33) && !b.is_guarded(HIM));
        let end = b.retire(None);
        b.reset(end);
        assert!(!b.replace(7, turn, 44));
    }

    #[test]
    fn golpe_vira_aviso_uma_vez_so() {
        let mut r = room();
        r.guard(HIM, true);
        r.see(HIM, seen(1.0, 100.0, 0));
        assert_eq!(r.hits(0), (vec![], vec![]));
        // No jogo do host ele tem 400 de vida, e metade.
        assert_eq!(r.impose(HIM, 200.0, 400.0), Some(0.5));
        r.see(HIM, seen(1.0, 50.0, 50));
        assert!(r.hits(50).0.is_empty());
        r.see(HIM, seen(1.0, 40.0, 100));
        let (hits, back) = r.hits(100);
        assert_eq!((hits.len(), hits[0].entity), (1, HIM));
        assert!((hits[0].amount - 40.0).abs() < 1e-6);
        assert_eq!(back, [(HIM, 0.5)]);
        // O jogo ainda não devolveu a vida: não é outro golpe. Mas o que baixar dali é.
        r.see(HIM, seen(1.0, 40.0, 150));
        assert_eq!(r.hits(150), (vec![], vec![]));
        r.see(HIM, seen(1.0, 35.0, 200));
        assert!((r.hits(200).0[0].amount - 20.0).abs() < 1e-6);
        r.see(HIM, seen(1.0, 50.0, 250));
        assert_eq!(r.hits(250), (vec![], vec![]));
        r.guard(HIM, false);
        r.see(HIM, seen(1.0, 10.0, 300));
        assert_eq!(r.hits(300), (vec![], vec![]));
    }

    #[test]
    fn golpe_logo_ao_proteger_nao_se_perde() {
        // O golpe cai entre a proteção e a primeira conta.
        let mut r = room();
        r.see(HIM, seen(1.0, 100.0, 0));
        r.guard(HIM, true);
        r.see(HIM, seen(1.0, 40.0, 20));
        assert!((r.hits(20).0[0].amount - 60.0).abs() < 1e-6);
        // E antes dessa conta ainda chega a vida do host, que não sabe do golpe.
        let mut r = room();
        r.see(HIM, seen(1.0, 100.0, 0));
        r.guard(HIM, true);
        r.see(HIM, seen(1.0, 40.0, 20));
        assert_eq!(r.impose(HIM, 100.0, 100.0), Some(1.0));
        let (hits, back) = r.hits(20);
        assert!((hits[0].amount - 60.0).abs() < 1e-6);
        assert_eq!(back, [(HIM, 1.0)]);
        assert!(r.hits(70).0.is_empty(), "uma vez só");
    }

    #[test]
    fn subir_a_vida_nao_e_golpe() {
        let mut r = room();
        r.see(HIM, seen(1.0, 5.0, 0));
        r.guard(HIM, true);
        assert_eq!(r.impose(HIM, 400.0, 400.0), Some(1.0));
        assert!(r.hits(10).0.is_empty(), "o jogo ainda não aplicou");
        r.see(HIM, seen(1.0, 100.0, 50));
        assert!(r.hits(50).0.is_empty());
        r.see(HIM, seen(1.0, 90.0, 100));
        assert!((r.hits(100).0[0].amount - 40.0).abs() < 0.1);
    }

    #[test]
    fn quase_morto_ainda_pode_morrer() {
        let mut r = room();
        r.see(HIM, seen(1.0, 100.0, 0));
        r.guard(HIM, true);
        // Restam 4 de 400 no jogo do host; aqui ele aparece com 5%.
        assert_eq!(r.impose(HIM, 4.0, 400.0), Some(SHOWN));
        r.see(HIM, seen(1.0, 5.0, 50));
        assert_eq!(r.hits(50), (vec![], vec![]));
        r.see(HIM, seen(1.0, 1.0, 100));
        assert!(r.hits(100).0[0].amount >= 4.0);
    }

    #[test]
    fn so_o_travado_ao_alcance() {
        let mut r = room();
        r.see(HIM, seen(1.5, 0.0, 0));
        assert_eq!(r.at_hand(None), None);
        r.lock(HIM, true);
        r.lock(99, true);
        assert_eq!(r.at_hand(None), Some(HIM));
        // A mão precisa estar nele.
        assert_eq!(r.at_hand(Some([0.2, 0.0, 0.0])), None);
        assert_eq!(r.at_hand(Some([1.4, 0.0, 0.8])), Some(HIM));
        r.see(HIM, seen(9.0, 0.0, 50));
        assert_eq!(r.at_hand(None), None);
        r.place(99, [0.0, 1.0, 0.0]);
        assert_eq!(r.at_hand(None), Some(99));
    }

    #[test]
    fn o_corpo_fecha_antes_de_a_sala_pedir() {
        let mut r = room();
        r.share(9, HIM, 1);
        r.see(HIM, seen(1.0, 50.0, 0));
        assert_eq!(r.closing(0), (vec![], vec![]));
        r.see(HIM, seen(1.0, 0.0, 50));
        assert_eq!(r.closing(50), (vec![HIM], vec![]));
        assert_eq!(r.closing(100), (vec![], vec![]), "uma vez só");
        assert_eq!(r.at_hand(None), None, "a sala ainda não sabe dele");
        r.lock(HIM, true);
        assert_eq!(r.closing(60_000), (vec![], vec![]));
        // Um que a sala não quis volta a ser do jogo; e o fim da sala também solta.
        r.share(10, 3, 1);
        r.see(3, seen(1.0, 0.0, 60_000));
        assert_eq!(r.closing(60_000), (vec![3], vec![]));
        assert_eq!(r.closing(80_000), (vec![], vec![3]));
        r.share(11, 4, 1);
        r.see(4, seen(1.0, 0.0, 80_000));
        r.closing(80_000);
        let mut left = r.reset(1).locks;
        left.sort_unstable();
        assert_eq!(left, [HIM, 4]);
    }

    #[test]
    fn o_fim_devolve_tudo_e_pode_repetir() {
        let mut r = room();
        let him = Puppet {
            entity: HIM,
            kind: Kind::Friend,
            ours: true,
        };
        r.stream(Some(30), 0);
        r.share(7, 0, 1);
        let turn = r.ask(8);
        r.follow(8, turn, him).unwrap();
        r.guard(HIM, true);
        r.lock(HIM, true);
        let end = r.retire(None);
        let left = r.reset(end);
        assert_eq!(
            (left.puppets, left.guards, left.locks),
            (vec![him], vec![HIM], vec![HIM])
        );
        assert!(r.reset(end).is_empty() && !r.is_open() && r.player == ME);
    }
}
