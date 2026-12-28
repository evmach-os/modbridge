//! O corpo da pessoa, quando o headset ou rastreadores o veem.
//!
//! ```text
//! thread de VR: Backend::read_body ─► BodyFilter ─► BODY ─► threads do jogo
//! ```
//!
//! | Fonte | O que dá |
//! | --- | --- |
//! | headset (`XR_FB_body_tracking`) | tronco, ombros e cotovelos; com `XR_META_body_tracking_full_body`, também as pernas |
//! | rastreadores (`XR_HTCX_vive_tracker_interaction`) | cada parte em que há um: cintura, peito, cotovelos, joelhos e pés |
//!
//! Onde há um rastreador, vale ele; no resto, o headset. O que ninguém vê fica com peso zero, e quem desenha o corpo usa
//! as contas dele. Cada parte entra e sai aos poucos, e um valor inválido conta como não visto.

use std::fmt;

use crate::head::Latest;
use crate::math::{Pose, Quat, Vec3};

/// O corpo deste processo.
pub static BODY: BodySlot = BodySlot::new();

/// Lugar de cada ponto em [`BodyInput::joints`]. Os que têm dois lados são o esquerdo e, logo depois, o direito.
pub mod joint {
    pub const HIPS: usize = 0;
    pub const NECK: usize = 1;
    pub const SHOULDER: usize = 2;
    pub const ELBOW: usize = 4;
    pub const WRIST: usize = 6;
    pub const THIGH: usize = 8;
    pub const KNEE: usize = 10;
    pub const ANKLE: usize = 12;
    pub const TOES: usize = 14;
    pub const COUNT: usize = 16;
}

/// Lugar de cada rastreador em [`BodyInput::trackers`], como em [`joint`].
pub mod tracker {
    pub const WAIST: usize = 0;
    pub const CHEST: usize = 1;
    pub const ELBOW: usize = 2;
    pub const KNEE: usize = 4;
    pub const FOOT: usize = 6;
    pub const COUNT: usize = 8;
}

/// O que o runtime diz do corpo num quadro, no espaço do jogo.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct BodyInput {
    pub joints: [Option<Vec3>; joint::COUNT],
    pub trackers: [Option<Pose>; tracker::COUNT],
}

/// O que o runtime sabe fazer com o corpo.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct BodySupport {
    /// O headset estima o tronco e os braços.
    pub torso: bool,
    /// E também as pernas.
    pub legs: bool,
    /// Aceita rastreadores presos ao corpo.
    pub trackers: bool,
}

impl BodySupport {
    pub fn any(self) -> bool {
        self.torso || self.trackers
    }
}

impl fmt::Display for BodySupport {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(match (self.torso, self.legs, self.trackers) {
            (false, _, false) => "sem rastreio",
            (false, _, true) => "rastreadores",
            (true, false, false) => "tronco e braços pelo headset",
            (true, true, false) => "corpo inteiro pelo headset",
            (true, false, true) => "tronco e braços pelo headset, e rastreadores",
            (true, true, true) => "corpo inteiro pelo headset, e rastreadores",
        })
    }
}

/// De onde o corpo está vindo agora.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct BodySource {
    pub headset: bool,
    pub legs: bool,
    /// Quantos rastreadores aparecem.
    pub trackers: u8,
}

impl fmt::Display for BodySource {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        let headset = match (self.headset, self.legs) {
            (false, _) => "",
            (true, false) => "tronco e braços pelo headset",
            (true, true) => "corpo inteiro pelo headset",
        };
        match (headset, self.trackers) {
            ("", 0) => f.write_str("ninguém vê; valem as contas do ModBridge"),
            ("", n) => write!(f, "{n} rastreador(es)"),
            (h, 0) => f.write_str(h),
            (h, n) => write!(f, "{h}, e {n} rastreador(es)"),
        }
    }
}

/// Uma parte vista: um vetor em metros, ou uma direção, e quanto ela vale, de 0 (use a sua conta) a 1.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Part {
    pub value: Vec3,
    pub weight: f32,
}

/// O corpo da pessoa. Só diferenças entre partes, nos eixos do [`crate::head::HeadSlot`]: não depende de onde ela está.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Body {
    /// Para onde o tronco está virado. Direção horizontal.
    pub torso: Part,
    /// Do pescoço ao quadril.
    pub spine: Part,
    /// Para que lado cada cotovelo aponta, visto da linha do ombro ao pulso. Direção.
    pub elbows: [Part; 2],
    /// O mesmo para os joelhos, da linha do quadril ao tornozelo.
    pub knees: [Part; 2],
    /// Do quadril a cada tornozelo, na horizontal; na vertical, quanto o pé está acima do chão.
    pub feet: [Part; 2],
    /// Para onde cada pé aponta. Direção horizontal.
    pub toes: [Part; 2],
    /// Do chão ao quadril da pessoa em pé.
    pub leg: f32,
}

const PARTS: usize = 10;

impl Body {
    /// Para onde o tronco está virado, como em [`Quat::heading`], e quanto isso vale.
    pub fn yaw(&self) -> Option<(f32, f32)> {
        let Part { value: v, weight } = self.torso;
        (weight > 0.0 && v.x.hypot(v.z) > 1e-3).then(|| ((-v.x).atan2(-v.z), weight))
    }

    fn parts(&self) -> [Part; PARTS] {
        let [e, k, f, t] = [self.elbows, self.knees, self.feet, self.toes];
        [
            self.torso, self.spine, e[0], e[1], k[0], k[1], f[0], f[1], t[0], t[1],
        ]
    }

    fn from_parts(p: [Part; PARTS], leg: f32) -> Self {
        Self {
            torso: p[0],
            spine: p[1],
            elbows: [p[2], p[3]],
            knees: [p[4], p[5]],
            feet: [p[6], p[7]],
            toes: [p[8], p[9]],
            leg,
        }
    }
}

const NUMBERS: usize = PARTS * 4 + 1;

/// O último [`Body`]. Um escritor e quantos leitores quiser.
#[derive(Debug)]
pub struct BodySlot(Latest<NUMBERS>);

impl Default for BodySlot {
    fn default() -> Self {
        Self::new()
    }
}

impl BodySlot {
    pub const fn new() -> Self {
        Self(Latest::new())
    }

    /// `None` = ninguém vê o corpo.
    pub fn publish(&self, body: Option<Body>) {
        self.0.publish(body.map(|body| {
            let mut v = [0.0; NUMBERS];
            v[NUMBERS - 1] = body.leg;
            for (to, Part { value, weight }) in
                v.as_chunks_mut::<4>().0.iter_mut().zip(body.parts())
            {
                *to = [value.x, value.y, value.z, weight];
            }
            v
        }));
    }

    /// O corpo, se for recente. Não espera nem aloca.
    pub fn read(&self) -> Option<Body> {
        let v = self.0.read()?;
        let parts = std::array::from_fn(|i| Part {
            value: Vec3::new(v[i * 4], v[i * 4 + 1], v[i * 4 + 2]),
            weight: v[i * 4 + 3].clamp(0.0, 1.0),
        });
        Some(Body::from_parts(parts, v[NUMBERS - 1]))
    }
}

/// Em quanto tempo uma parte entra ou sai de vez, em segundos.
pub const FADE: f32 = 0.3;
/// Alisa o tremor do rastreio, em segundos.
const SMOOTH: f32 = 0.025;
/// Mais longe que isto da cabeça, em metros, não é parte da pessoa.
const REACH: f32 = 2.5;
/// Quanto a pessoa fica parada, de frente, para um rastreador aprender como está preso, em segundos.
const LEARN: f32 = 0.5;
/// Do pescoço ao quadril e meia largura dos ombros e do quadril, para quem tem [`TALL`] até os olhos.
pub(crate) const SPINE: f32 = 0.52;
pub(crate) const HALF_SHOULDERS: f32 = 0.17;
pub(crate) const HALF_HIPS: f32 = 0.09;
pub(crate) const TALL: f32 = 1.62;
/// Do tornozelo ao rastreador preso no peito do pé.
const INSTEP: f32 = 0.08;

/// Uma parte que entra e sai aos poucos.
#[derive(Debug, Clone, Copy, Default)]
struct Track {
    value: Vec3,
    weight: f32,
}

/// `(por segundo, folga)`: quanto o valor pode mudar sem ser um salto do rastreio.
type Limit = (f32, f32);
const TURNS: Limit = (15.0, 0.4);
const BENDS: Limit = (30.0, 0.6);
const LEANS: Limit = (5.0, 0.1);
const KICKS: Limit = (12.0, 0.15);

impl Track {
    /// Um salto conta como perda: o valor antigo sai aos poucos, e só então o novo entra.
    fn step(&mut self, seen: Option<(Vec3, f32)>, (speed, spare): Limit, dt: f32) {
        let seen = seen.filter(|(v, w)| v.is_finite() && w.is_finite());
        let near = seen.filter(|(v, _)| {
            self.weight <= 0.0 || v.distance(self.value) <= speed * dt.max(0.011) + spare
        });
        let target = match near {
            Some((value, weight)) => {
                let quick = if self.weight <= 0.0 {
                    1.0
                } else {
                    1.0 - (-dt / SMOOTH).exp()
                };
                self.value = self.value.lerp(value, quick);
                weight.clamp(0.0, 1.0)
            }
            None => 0.0,
        };
        let most = dt / FADE;
        self.weight += (target - self.weight).clamp(-most, most);
    }

    fn part(&self) -> Part {
        let w = self.weight.clamp(0.0, 1.0);
        Part {
            value: self.value,
            weight: w * w * (3.0 - 2.0 * w),
        }
    }
}

/// Como um rastreador está preso: do rastreador à parte do corpo.
#[derive(Debug, Clone, Copy, Default)]
struct Mount {
    is: Option<Pose>,
    /// Falta aprender (de novo).
    learned: bool,
    still: f32,
}

/// Junta as fontes, joga fora o que não faz sentido e suaviza. Um por sessão.
#[derive(Debug, Default)]
pub struct BodyFilter {
    tracks: [Track; PARTS],
    mounts: [Mount; tracker::COUNT],
    floor: Option<f32>,
    leg: f32,
    source: BodySource,
    /// O que [`Self::changed`] já contou, e há quanto tempo é outra coisa.
    told: BodySource,
    differs: f32,
}

fn flat(v: Vec3) -> Vec3 {
    Vec3::new(v.x, 0.0, v.z)
}

/// Para que lado o meio de um membro aponta, e quanto dá para confiar: quase esticado, não aponta para lado nenhum.
fn bend(root: Vec3, middle: Vec3, end: Vec3) -> Option<(Vec3, f32)> {
    let along = (end - root).normalized()?;
    let v = middle - root;
    let side = v - along * v.dot(along);
    let far = side.length();
    (far > 0.02).then(|| (side * (1.0 / far), ((far - 0.02) / 0.04).min(1.0)))
}

fn sure(v: Vec3) -> (Vec3, f32) {
    (v, 1.0)
}

impl BodyFilter {
    /// A origem mudou: a pessoa está de frente e em pé, boa hora de aprender como os rastreadores estão presos.
    pub fn recentered(&mut self) {
        for m in &mut self.mounts {
            (m.learned, m.still) = (false, 0.0);
        }
        self.floor = None;
    }

    /// Sem sessão: a próxima vez entra aos poucos.
    pub fn lost(&mut self) {
        self.tracks = Default::default();
        self.source = BodySource::default();
    }

    pub fn source(&self) -> BodySource {
        self.source
    }

    /// A fonte, quando ela muda e fica assim por um segundo.
    pub fn changed(&mut self) -> Option<BodySource> {
        (self.differs >= 1.0).then(|| {
            self.differs = 0.0;
            self.told = self.source;
            self.source
        })
    }

    /// `head` e `hands` no mesmo espaço de `input`; `height` é a altura da cabeça na posição neutra. `None` = ninguém vê
    /// nada.
    pub fn step(
        &mut self,
        input: &BodyInput,
        head: Option<Pose>,
        height: f32,
        hands: [Option<Vec3>; 2],
        dt: f32,
    ) -> Option<Body> {
        let dt = if dt.is_finite() {
            dt.clamp(0.0, 0.1)
        } else {
            0.0
        };
        let mut to = [None; PARTS];
        self.source = BodySource::default();
        if let Some(head) = head.filter(|h| h.position.is_finite()) {
            self.see(input, head, height, hands, dt, &mut to);
        }
        let limits = [
            TURNS, LEANS, BENDS, BENDS, BENDS, BENDS, KICKS, KICKS, TURNS, TURNS,
        ];
        for ((track, seen), limit) in self.tracks.iter_mut().zip(to).zip(limits) {
            track.step(seen, limit, dt);
        }
        self.differs = if self.source == self.told {
            0.0
        } else {
            self.differs + dt
        };
        self.tracks
            .iter()
            .any(|t| t.weight > 0.0)
            .then(|| Body::from_parts(self.tracks.map(|t| t.part()), self.leg))
    }

    fn see(
        &mut self,
        input: &BodyInput,
        head: Pose,
        height: f32,
        hands: [Option<Vec3>; 2],
        dt: f32,
        to: &mut [Option<(Vec3, f32)>; PARTS],
    ) {
        let near = |p: &Vec3| p.is_finite() && p.distance(head.position) < REACH;
        let mut joints = input.joints.map(|p| p.filter(near));
        // Um esqueleto cujo pescoço não está na cabeça da pessoa é de outro lugar.
        if joints[joint::NECK].is_none_or(|n| n.distance(head.position) > 0.6) {
            joints = [None; joint::COUNT];
        }
        let trackers = input.trackers.map(|p| {
            p.filter(|p| {
                let q = p.rotation;
                let norm = (q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w).sqrt();
                near(&p.position) && (norm - 1.0).abs() < 0.1
            })
        });
        self.source = BodySource {
            headset: joints[joint::NECK].is_some(),
            legs: joints[joint::ANKLE].is_some() || joints[joint::ANKLE + 1].is_some(),
            trackers: trackers.iter().flatten().count() as u8,
        };
        if self.source == BodySource::default() {
            return;
        }

        let size = if height > 1.2 {
            (height / TALL).clamp(0.8, 1.2)
        } else {
            1.0
        };
        let down = |m: f32| Vec3::UP * -m;
        let neck = joints[joint::NECK]
            .unwrap_or_else(|| head.transform_point(Vec3::new(0.0, -0.1, 0.08)) + down(0.08));
        let facing = Quat::from_yaw(head.rotation.heading());
        let level = head.rotation.rotate(Vec3::FORWARD).y.abs() < 0.35
            && (head.position.y - height).abs() < 0.12;
        let hips = joints[joint::HIPS].unwrap_or(neck + down(SPINE * size));
        let mut held = [None; tracker::COUNT];
        for (i, seen) in trackers.iter().enumerate() {
            let Some(seen) = seen else { continue };
            let is = match i {
                tracker::WAIST => hips,
                tracker::CHEST => neck,
                _ => seen.position,
            };
            let mount = &mut self.mounts[i];
            if !mount.learned {
                mount.still = if level { mount.still + dt } else { 0.0 };
                if mount.still >= LEARN {
                    mount.is = Some(seen.inverse() * Pose::new(is, facing));
                    mount.learned = true;
                }
            }
            held[i] = mount.is.map(|m| *seen * m);
        }

        let ahead = |p: Pose| flat(p.rotation.rotate(Vec3::FORWARD)).normalized();
        let by_shoulders = || {
            let across = flat(joints[joint::SHOULDER + 1]? - joints[joint::SHOULDER]?);
            (across.length() > 0.1).then(|| Vec3::UP.cross(across).normalized())?
        };
        let torso = held[tracker::CHEST]
            .and_then(ahead)
            .or_else(|| held[tracker::WAIST].and_then(ahead))
            .or_else(by_shoulders);
        to[0] = torso.map(sure);
        let front = torso.unwrap_or_else(|| facing.rotate(Vec3::FORWARD));
        let right = front.cross(Vec3::UP);
        let side = |s: usize| right * (s as f32 * 2.0 - 1.0);

        let hips = held[tracker::WAIST]
            .map(|p| p.position)
            .or(joints[joint::HIPS])
            .filter(|h| (0.25..0.9).contains(&h.distance(neck)));
        to[1] = hips.map(|h| sure(h - neck));

        let place = |t: usize, j: usize| trackers[t].map(|p| p.position).or(joints[j]);
        for s in [0, 1] {
            let shoulder = joints[joint::SHOULDER + s]
                .unwrap_or(neck + side(s) * (HALF_SHOULDERS * size) + down(0.05));
            let wrist = joints[joint::WRIST + s].or(hands[s].filter(near));
            let elbow = place(tracker::ELBOW + s, joint::ELBOW + s)
                .filter(|e| (0.1..0.5).contains(&e.distance(shoulder)));
            to[2 + s] = elbow.zip(wrist).and_then(|(e, w)| bend(shoulder, e, w));
        }

        let Some(hips) = hips else { return };
        let ankles = [0, 1].map(|s| {
            let by_tracker = trackers[tracker::FOOT + s].map(|p| {
                let ahead = held[tracker::FOOT + s].and_then(ahead);
                p.position - ahead.unwrap_or(Vec3::ZERO) * INSTEP
            });
            by_tracker
                .or(joints[joint::ANKLE + s])
                .filter(|a| (0.2..1.3).contains(&a.distance(hips)))
        });
        let Some(lowest) = ankles.iter().flatten().map(|a| a.y).reduce(f32::min) else {
            return;
        };
        // O chão desce na hora e sobe devagar: um pulo não o leva junto.
        let floor = self.floor.map_or(lowest, |f| lowest.min(f + 0.05 * dt));
        self.floor = Some(floor);
        let tall = hips.y - floor;
        self.leg = self.leg.max(tall).clamp(0.85 * size, 1.1);
        // Numa cadeira a cabeça está na altura de sempre e o quadril não: as pernas da pessoa não servem ao jogo.
        let sitting = tall < 0.7 * self.leg && head.position.y > height - 0.15;
        for s in [0, 1] {
            let Some(ankle) = ankles[s].filter(|_| !sitting) else {
                continue;
            };
            let mut foot = ankle - hips;
            foot.y = (ankle.y - floor).max(0.0);
            to[6 + s] = Some(sure(foot));
            let thigh = joints[joint::THIGH + s].unwrap_or(hips + side(s) * HALF_HIPS);
            to[4 + s] = place(tracker::KNEE + s, joint::KNEE + s)
                .filter(|k| (0.1..0.7).contains(&k.distance(thigh)))
                .and_then(|k| bend(thigh, k, ankle));
            to[8 + s] = held[tracker::FOOT + s]
                .and_then(ahead)
                .or_else(|| {
                    let toes = flat(joints[joint::TOES + s]? - joints[joint::ANKLE + s]?);
                    (toes.length() > 0.04).then(|| toes.normalized())?
                })
                .map(sure);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::fake::FakeBody as Model;

    const DT: f32 = 1.0 / 90.0;
    const TALL_EYES: f32 = 1.62;

    fn model() -> Model {
        Model {
            head: Pose::new(Vec3::new(0.0, TALL_EYES, 0.0), Quat::IDENTITY),
            yaw: 0.0,
            height: TALL_EYES,
            hands: [Vec3::new(-0.25, 1.2, -0.3), Vec3::new(0.25, 1.2, -0.3)],
            elbows_out: 0.3,
            feet: [Vec3::ZERO; 2],
        }
    }

    fn whole(m: &Model) -> BodyInput {
        BodyInput {
            joints: m.joints(),
            ..Default::default()
        }
    }

    fn torso_only(m: &Model) -> BodyInput {
        let mut b = whole(m);
        b.joints[joint::THIGH..].fill(None);
        b
    }

    fn run(f: &mut BodyFilter, m: &Model, input: &BodyInput, seconds: f32) -> Option<Body> {
        let hands = m.hands.map(Some);
        let mut last = None;
        for _ in 0..(seconds / DT) as usize {
            last = f.step(input, Some(m.head), TALL_EYES, hands, DT);
        }
        last
    }

    #[test]
    fn nobody_sees_nothing_is_published() {
        let (mut f, m) = (BodyFilter::default(), model());
        assert_eq!(run(&mut f, &m, &BodyInput::default(), 1.0), None);
        assert_eq!(f.source(), BodySource::default());
        assert_eq!(f.changed(), None);
    }

    #[test]
    fn torso_only_leaves_the_legs_alone() {
        let mut m = model();
        m.yaw = 0.6;
        let mut f = BodyFilter::default();
        let b = run(&mut f, &m, &torso_only(&m), 1.2).unwrap();
        let (yaw, weight) = b.yaw().unwrap();
        assert!((yaw - 0.6).abs() < 1e-3 && weight == 1.0, "{yaw} {weight}");
        assert!(b.spine.weight == 1.0 && (b.spine.value.y + SPINE).abs() < 1e-3);
        assert!(b.elbows.iter().all(|e| e.weight > 0.9));
        assert!(
            b.feet
                .iter()
                .chain(&b.knees)
                .chain(&b.toes)
                .all(|p| p.weight == 0.0)
        );
        let source = f.changed().unwrap();
        assert!(source.headset && !source.legs);
        assert_eq!(f.changed(), None);
    }

    #[test]
    fn the_whole_body_and_a_lifted_foot() {
        let (mut f, mut m) = (BodyFilter::default(), model());
        run(&mut f, &m, &whole(&m), 0.5);
        m.feet[1] = Vec3::new(0.0, 0.2, 0.3);
        let b = run(&mut f, &m, &whole(&m), 0.6).unwrap();
        assert!(b.feet[0].value.y.abs() < 0.01);
        let right = b.feet[1].value;
        assert!(
            (right.y - 0.2).abs() < 0.04 && (right.z + 0.3).abs() < 0.01,
            "{right:?}"
        );
        assert!(b.knees[1].value.z < -0.8 && b.toes[1].value.z < -0.99);
        // Agachar aproxima o quadril do chão, e as pernas continuam valendo.
        m.feet[1] = Vec3::ZERO;
        m.head.position.y -= 0.4;
        let b = run(&mut f, &m, &whole(&m), 0.6).unwrap();
        assert!(b.feet.iter().all(|p| p.weight == 1.0));
    }

    /// Recentralizado numa cadeira: a cabeça está na altura neutra, e o quadril perto do chão.
    #[test]
    fn a_chair_does_not_fold_the_legs() {
        let mut m = model();
        m.head.position.y = 1.15;
        let mut f = BodyFilter::default();
        let input = whole(&m);
        let mut b = None;
        for _ in 0..90 {
            b = f.step(&input, Some(m.head), 1.15, [None; 2], DT);
        }
        let b = b.unwrap();
        assert!(b.torso.weight == 1.0 && b.feet.iter().all(|p| p.weight == 0.0));
    }

    /// Rastreadores presos de qualquer jeito: valem depois que a pessoa fica de frente por meio segundo.
    #[test]
    fn trackers_learn_how_they_are_strapped() {
        let (mut f, mut m) = (BodyFilter::default(), model());
        let strap = Pose::new(
            Vec3::new(0.02, 0.05, 0.12),
            Quat::from_axis_angle(Vec3::new(0.6, 0.8, 0.0), 1.9),
        );
        let input = |m: &Model| {
            let j = m.joints();
            let turn = Quat::from_yaw(m.yaw);
            let mut b = BodyInput::default();
            let on = |i: usize| j[i].map(|p| Pose::new(p, turn) * strap);
            b.trackers[tracker::WAIST] = on(joint::HIPS);
            for s in [0, 1] {
                b.trackers[tracker::FOOT + s] = on(joint::ANKLE + s);
                b.trackers[tracker::KNEE + s] = on(joint::KNEE + s);
            }
            b
        };
        let first = run(&mut f, &m, &input(&m), 0.3);
        assert!(first.is_none_or(|b| b.torso.weight == 0.0));
        run(&mut f, &m, &input(&m), 1.0);
        assert_eq!(f.source().trackers, 5);
        // O corpo gira e a cabeça não.
        for _ in 0..50 {
            m.yaw += 0.01;
            run(&mut f, &m, &input(&m), 1.5 * DT);
        }
        let b = run(&mut f, &m, &input(&m), 0.5).unwrap();
        assert!((b.yaw().unwrap().0 - 0.5).abs() < 0.01);
        assert!((b.spine.value.y + SPINE).abs() < 0.02, "{:?}", b.spine);
        assert!(b.feet.iter().all(|p| p.weight == 1.0));
    }

    /// Com os dois, o rastreador vale na parte dele e o headset no resto.
    #[test]
    fn a_tracker_wins_where_there_is_one() {
        let (mut f, m) = (BodyFilter::default(), model());
        let mut input = torso_only(&m);
        let j = m.joints();
        let other = j[joint::SHOULDER].unwrap() + Vec3::new(-0.2, -0.1, -0.1);
        input.trackers[tracker::ELBOW] = Some(Pose::new(other, Quat::IDENTITY));
        let b = run(&mut f, &m, &input, 1.0).unwrap();
        assert!(b.elbows[0].value.x < -0.9, "{:?}", b.elbows[0]);
        assert!(b.elbows[1].value.y < -0.5);
        assert!(b.torso.weight == 1.0);
    }

    /// Perder e voltar: nenhum quadro muda mais que a parte dele do tempo de transição.
    #[test]
    fn losing_and_coming_back_never_jumps() {
        let (mut f, mut m) = (BodyFilter::default(), model());
        run(&mut f, &m, &whole(&m), 1.0);
        let mut last = 1.0f32;
        for n in 0..180 {
            // Volta noutro lugar.
            if n == 60 {
                m.yaw = 1.5;
            }
            let input = if (10..60).contains(&n) {
                BodyInput::default()
            } else {
                whole(&m)
            };
            let b = run(&mut f, &m, &input, 1.5 * DT);
            let w = b.map_or(0.0, |b| b.torso.weight);
            assert!((w - last).abs() < 0.06, "{n}: {last} -> {w}");
            if (45..60).contains(&n) {
                assert_eq!(b, None);
            }
            if let Some(b) = b {
                let yaw = b.yaw().map_or(0.0, |y| y.0);
                assert!(yaw.abs() < 0.01 || (yaw - 1.5).abs() < 0.01, "{yaw}");
            }
            last = w;
        }
        assert_eq!(last, 1.0);
        // A cabeça sumiu: também sai aos poucos.
        let b = f.step(&whole(&m), None, TALL_EYES, [None; 2], DT).unwrap();
        assert!(b.torso.weight > 0.9);
    }

    #[test]
    fn a_jump_waits_for_the_old_value_to_leave() {
        let (mut f, mut m) = (BodyFilter::default(), model());
        run(&mut f, &m, &torso_only(&m), 1.0);
        // Um quadro ruim não aparece.
        let good = m;
        m.yaw = 2.5;
        let b = run(&mut f, &m, &torso_only(&m), 1.5 * DT).unwrap();
        assert!(b.yaw().unwrap().0.abs() < 1e-3 && b.torso.weight > 0.9);
        run(&mut f, &good, &torso_only(&good), 0.2);
        // Se fica, vale.
        let b = run(&mut f, &m, &torso_only(&m), 1.0).unwrap();
        assert!((b.yaw().unwrap().0 - 2.5).abs() < 1e-3);
    }

    #[test]
    fn invalid_values_never_get_out() {
        let bad = [
            Vec3::new(f32::NAN, 0.0, 0.0),
            Vec3::new(f32::INFINITY, 1.0, 0.0),
            Vec3::new(0.0, 900.0, 0.0),
            Vec3::ZERO,
        ];
        for bad in bad {
            let (mut f, m) = (BodyFilter::default(), model());
            run(&mut f, &m, &whole(&m), 1.0);
            for i in 0..joint::COUNT {
                let mut input = whole(&m);
                input.joints[i] = Some(bad);
                let b = run(&mut f, &m, &input, 0.05);
                for p in b.iter().flat_map(Body::parts) {
                    assert!(p.value.is_finite() && p.value.length() < 1.4, "{i} {p:?}");
                    assert!((0.0..=1.0).contains(&p.weight));
                }
            }
            let all = BodyInput {
                joints: [Some(bad); joint::COUNT],
                trackers: [Some(Pose::new(bad, Quat::new(0.0, 0.0, 0.0, 0.0))); tracker::COUNT],
            };
            assert_eq!(run(&mut f, &m, &all, 1.0), None);
        }
    }

    #[test]
    fn the_slot_gives_back_what_it_got() {
        let slot = BodySlot::new();
        assert_eq!(slot.read(), None);
        let (mut f, m) = (BodyFilter::default(), model());
        let b = run(&mut f, &m, &whole(&m), 1.0).unwrap();
        slot.publish(Some(b));
        assert_eq!(slot.read(), Some(b));
        slot.publish(None);
        assert_eq!(slot.read(), None);
    }
}
