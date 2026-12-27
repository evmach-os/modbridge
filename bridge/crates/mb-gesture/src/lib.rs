//! # mb-gesture
//!
//! Poses da cabeça e das mãos no tempo → gestos. Não conhece jogo, protocolo nem headset: recebe [`Sample`] a cada
//! quadro e devolve o que começou agora. Cada gesto sai uma vez; para sair de novo, a mão precisa desfazê-lo.
//!
//! Espaço: metros, X para a direita, Y para cima, -Z para a frente (o do OpenXR). A mão usa a pose de punho (*grip*) do
//! OpenXR: dedos em -Y, polegar em -Z, e a palma olha para +X na esquerda e -X na direita.
//!
//! | Gesto | O que precisa |
//! |---|---|
//! | apontar | braço esticado e parado, lateral apertado, indicador solto, raio na direção do braço |
//! | acenar | mão erguida, dedos para cima, vai e vem de lado |
//! | chamar | mão aberta à frente, vai e vem na direção do corpo, palma sem olhar para a frente |
//! | parar | mão aberta à frente, dedos para cima, palma para a frente, parada |
//! | oferecer | mão à frente com a palma para cima, parada (o único que vale com a mão ocupada) |
//! | pegar | braço à frente e a mão fecha rápido (lateral e indicador) |
// TODO(fase-7, comum): conferir os limites com pessoas de verdade no headset; hoje vêm de movimentos sintéticos.

pub mod wheel;

pub mod math;
pub mod motion;

use math::{V3, add, cross, dot, len, norm, rotate, scale, sub};

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Pose {
    pub position: [f32; 3],
    /// Quaternion x, y, z, w.
    pub rotation: [f32; 4],
}

#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct HandSample {
    /// Punho. `None` = o headset não está vendo a mão.
    pub pose: Option<Pose>,
    /// Raio para apontar (a frente é -Z). Sem ele, vale a direção do braço.
    pub aim: Option<Pose>,
    /// Indicador, 0 a 1.
    pub trigger: f32,
    /// Lateral, 0 a 1.
    pub grip: f32,
    /// Segura algo do jogo.
    pub holding: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Sample {
    /// Relógio que só cresce, em segundos.
    pub time_s: f64,
    pub head: Option<Pose>,
    pub left: HandSample,
    pub right: HandSample,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum Gesture {
    Point,
    Wave,
    Beckon,
    Stop,
    Offer,
    Grab,
}

impl Gesture {
    pub const ALL: [Gesture; 6] = [
        Gesture::Point,
        Gesture::Wave,
        Gesture::Beckon,
        Gesture::Stop,
        Gesture::Offer,
        Gesture::Grab,
    ];

    /// O nome no evento `vr.gesture`.
    pub fn name(self) -> &'static str {
        match self {
            Gesture::Point => "point",
            Gesture::Wave => "wave",
            Gesture::Beckon => "beckon",
            Gesture::Stop => "stop",
            Gesture::Offer => "offer",
            Gesture::Grab => "grab",
        }
    }

    pub fn from_name(name: &str) -> Option<Gesture> {
        Self::ALL.into_iter().find(|g| g.name() == name)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum Hand {
    Left,
    Right,
}

impl Hand {
    pub fn name(self) -> &'static str {
        match self {
            Hand::Left => "left",
            Hand::Right => "right",
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Recognized {
    pub gesture: Gesture,
    pub hand: Hand,
}

/// Mais que isso sem quadro: o que veio antes não conta.
const MAX_GAP_S: f64 = 0.25;
/// Abaixo disso (m/s) a mão está parada.
const STILL: f32 = 0.35;
/// Quanto a pose precisa durar.
const POINT_HOLD_S: f64 = 0.35;
const STOP_HOLD_S: f64 = 0.4;
const OFFER_HOLD_S: f64 = 0.6;
/// Quanto a pose precisa ficar desfeita para valer de novo.
const REARM_S: f64 = 0.3;
/// Vai e vem: idas e voltas necessárias, em quanto tempo, e o tamanho e a duração de cada uma.
const STROKES: usize = 3;
const STROKES_WINDOW_S: f64 = 1.8;
const STROKE_M: f32 = 0.07;
const STROKE_S: std::ops::Range<f64> = 0.08..0.7;
/// Do punho até a ponta dos dedos: quem acena só com o pulso quase não move o punho.
const FINGERS_M: f32 = 0.12;
/// Tempo máximo para a mão aberta virar punho fechado.
const GRAB_S: f64 = 0.25;

/// Reconhece os gestos das duas mãos. Um por jogador.
#[derive(Debug, Clone, Default)]
pub struct Recognizer {
    last_s: Option<f64>,
    /// Frente do corpo no plano do chão, suavizada: virar a cabeça não vira o corpo na hora.
    forward: Option<V3>,
    left: HandState,
    right: HandState,
}

impl Recognizer {
    pub fn new() -> Self {
        Self::default()
    }

    /// Um quadro. Devolve os gestos que começaram nele.
    pub fn update(&mut self, sample: &Sample) -> Vec<Recognized> {
        let dt = self.last_s.map(|t| sample.time_s - t);
        if dt.is_some_and(|dt| dt == 0.0) {
            return Vec::new();
        }
        self.last_s = Some(sample.time_s);
        let head = sample.head.filter(finite);
        let (Some(head), true) = (head, dt.is_none_or(|dt| dt > 0.0 && dt <= MAX_GAP_S)) else {
            *self = Recognizer {
                last_s: self.last_s,
                ..Default::default()
            };
            return Vec::new();
        };
        let dt = dt.unwrap_or(0.0) as f32;
        let looking = flat_forward(&head);
        let forward = match self.forward {
            Some(old) => {
                norm(add(old, scale(sub(looking, old), (dt / 0.3).min(1.0)))).unwrap_or(looking)
            }
            None => looking,
        };
        self.forward = Some(forward);
        let body = Body {
            head: head.position,
            forward,
            right: cross(forward, [0.0, 1.0, 0.0]),
        };

        let mut out = Vec::new();
        for (hand, state, input) in [
            (Hand::Left, &mut self.left, &sample.left),
            (Hand::Right, &mut self.right, &sample.right),
        ] {
            if let Some(gesture) = state.update(&body, hand, input, sample.time_s, dt) {
                out.push(Recognized { gesture, hand });
            }
        }
        out
    }
}

fn finite(p: &Pose) -> bool {
    p.position.iter().chain(&p.rotation).all(|v| v.is_finite())
}

/// Para onde a pessoa olha, no plano do chão. Olhando para os pés ou para o céu, vale o topo da cabeça.
fn flat_forward(head: &Pose) -> V3 {
    let f = rotate(head.rotation, [0.0, 0.0, -1.0]);
    let v = if f[1].abs() > 0.85 {
        scale(rotate(head.rotation, [0.0, 1.0, 0.0]), -f[1].signum())
    } else {
        f
    };
    norm([v[0], 0.0, v[2]]).unwrap_or([0.0, 0.0, -1.0])
}

struct Body {
    head: V3,
    forward: V3,
    right: V3,
}

/// A mão vista do corpo.
struct View {
    /// Da cabeça até a mão: direita, cima, frente.
    at: V3,
    /// Do ombro até a mão.
    arm: V3,
    arm_m: f32,
    fingers: V3,
    palm: V3,
    palm_forward: f32,
    aim: V3,
    tip: V3,
}

impl View {
    fn new(body: &Body, hand: Hand, pose: &Pose, aim: Option<&Pose>) -> View {
        let side = if hand == Hand::Left { -1.0 } else { 1.0 };
        let d = sub(pose.position, body.head);
        let shoulder = add(
            add(body.head, scale(body.right, side * 0.18)),
            [0.0, -0.22, 0.0],
        );
        let reach = sub(pose.position, shoulder);
        let arm = norm(reach).unwrap_or(body.forward);
        let fingers = rotate(pose.rotation, [0.0, -1.0, 0.0]);
        let palm = rotate(pose.rotation, [-side, 0.0, 0.0]);
        View {
            at: [dot(d, body.right), d[1], dot(d, body.forward)],
            arm,
            arm_m: len(reach),
            fingers,
            palm,
            palm_forward: dot(palm, body.forward),
            aim: aim.map_or(arm, |a| rotate(a.rotation, [0.0, 0.0, -1.0])),
            tip: add(pose.position, scale(fingers, FINGERS_M)),
        }
    }
}

#[derive(Debug, Clone, Default)]
struct HandState {
    last: Option<(V3, V3)>,
    speed: f32,
    point: Hold,
    stop: Hold,
    offer: Hold,
    wave: Swing,
    beckon: Swing,
    /// Última vez com a mão aberta.
    open_at: Option<f64>,
}

impl HandState {
    fn update(
        &mut self,
        body: &Body,
        hand: Hand,
        input: &HandSample,
        now: f64,
        dt: f32,
    ) -> Option<Gesture> {
        let Some(pose) = input.pose.filter(finite) else {
            *self = HandState::default();
            return None;
        };
        let v = View::new(body, hand, &pose, input.aim.as_ref().filter(|a| finite(a)));
        let moved = match self.last {
            Some((at, tip)) if dt > 0.0 => {
                let speed = len(sub(pose.position, at)) / dt;
                self.speed += (speed - self.speed) * (dt / 0.05).min(1.0);
                sub(v.tip, tip)
            }
            _ => [0.0; 3],
        };
        self.last = Some((pose.position, v.tip));
        // Quanto a ponta dos dedos andou: direita, cima, frente.
        let moved = [dot(moved, body.right), moved[1], dot(moved, body.forward)];

        let still = self.speed < STILL;
        let free = !input.holding;
        let open = free && input.grip < 0.4 && input.trigger < 0.4;
        let in_front = v.at[2] > 0.25;

        let point = free
            && still
            && input.grip > 0.5
            && input.trigger < 0.15
            && v.arm_m > 0.42
            && v.arm[1] > -0.6
            && dot(v.aim, v.arm) > 0.75;
        let stop = open
            && still
            && in_front
            && (-0.5..0.25).contains(&v.at[1])
            && v.fingers[1] > 0.5
            && v.palm_forward > 0.6;
        let offer = (open || input.holding)
            && still
            && v.at[2] > 0.3
            && (-0.65..-0.1).contains(&v.at[1])
            && v.palm[1] > 0.7;
        let wave = free && v.at[1] > -0.35 && v.fingers[1] > 0.35;
        let beckon = open && in_front && (-0.6..0.15).contains(&v.at[1]) && v.palm_forward < 0.35;

        // Todos andam a cada quadro, mesmo que outro já tenha saído.
        let wave = self.wave.update(
            wave,
            moved,
            now,
            |d| d[0].abs() >= 1.2 * d[1].abs().max(d[2].abs()),
            0,
        );
        let beckon = self.beckon.update(
            beckon,
            moved,
            now,
            |d| d[2].abs() >= 1.2 * d[0].abs() && d[2].abs() >= 0.6 * d[1].abs(),
            2,
        );
        let point = self.point.update(point, now, POINT_HOLD_S);
        let stop = self.stop.update(stop, now, STOP_HOLD_S);
        let offer = self.offer.update(offer, now, OFFER_HOLD_S);

        if input.grip < 0.3 && input.trigger < 0.3 && free {
            self.open_at = Some(now);
        }
        let fist = input.grip > 0.7 && input.trigger > 0.6;
        // Quem pega passa a segurar no mesmo quadro: aqui a mão ocupada não impede.
        let grab = fist
            && in_front
            && v.arm_m > 0.35
            && v.at[1] > -0.75
            && self.open_at.take().is_some_and(|at| now - at <= GRAB_S);

        [
            (wave, Gesture::Wave),
            (beckon, Gesture::Beckon),
            (grab, Gesture::Grab),
            (point, Gesture::Point),
            (stop, Gesture::Stop),
            (offer, Gesture::Offer),
        ]
        .into_iter()
        .find_map(|(yes, g)| yes.then_some(g))
    }
}

/// Uma pose mantida por um tempo.
#[derive(Debug, Clone, Default)]
struct Hold {
    since: Option<f64>,
    fired: bool,
    off_since: Option<f64>,
}

impl Hold {
    fn update(&mut self, on: bool, now: f64, hold_s: f64) -> bool {
        if !on {
            self.since = None;
            let off = *self.off_since.get_or_insert(now);
            if now - off >= REARM_S {
                self.fired = false;
            }
            return false;
        }
        self.off_since = None;
        let since = *self.since.get_or_insert(now);
        if self.fired || now - since < hold_s {
            return false;
        }
        self.fired = true;
        true
    }
}

/// Vai e vem num eixo.
#[derive(Debug, Clone, Default)]
struct Swing {
    at: V3,
    /// Onde a ida ou a volta atual começou, e o ponto mais longe dela.
    start: (V3, f64),
    far: (V3, f64),
    direction: f32,
    strokes: Vec<f64>,
    /// Já saiu: espera a mão parar de ir e vir.
    fired_at: Option<f64>,
}

impl Swing {
    /// `fits`: a ida ou a volta, `[direita, cima, frente]`, é neste eixo?
    fn update(
        &mut self,
        on: bool,
        moved: V3,
        now: f64,
        fits: impl Fn(V3) -> bool,
        axis: usize,
    ) -> bool {
        if !on {
            *self = Swing {
                fired_at: self.fired_at,
                ..Default::default()
            };
            self.start.1 = now;
            self.far.1 = now;
            return false;
        }
        self.at = add(self.at, moved);
        if self.direction == 0.0 {
            // Ainda sem sentido: decide quando andar o bastante.
            let d = self.at[axis] - self.start.0[axis];
            if d.abs() > STROKE_M * 0.3 {
                self.direction = d.signum();
                self.far = (self.at, now);
            }
        } else if (self.at[axis] - self.far.0[axis]) * self.direction >= 0.0 {
            self.far = (self.at, now);
        } else if (self.far.0[axis] - self.at[axis]) * self.direction > STROKE_M * 0.3 {
            // Virou: a ida (ou a volta) terminou no ponto mais longe.
            let d = sub(self.far.0, self.start.0);
            if d[axis].abs() >= STROKE_M
                && fits(d)
                && STROKE_S.contains(&(self.far.1 - self.start.1))
            {
                self.strokes.push(now);
                if let Some(at) = &mut self.fired_at {
                    *at = now;
                }
            } else {
                self.strokes.clear();
            }
            self.start = self.far;
            self.far = (self.at, now);
            self.direction = -self.direction;
        }
        self.strokes.retain(|t| now - t <= STROKES_WINDOW_S);
        if self.fired_at.is_some_and(|t| now - t < 1.0) {
            return false;
        }
        if self.fired_at.take().is_some() {
            self.strokes.clear();
        }
        if self.strokes.len() < STROKES {
            return false;
        }
        self.strokes.clear();
        self.fired_at = Some(now);
        true
    }
}

#[cfg(test)]
mod tests;
