//! O corpo de quem joga a partir da cabeça, e os lugares dele.

use mb_gesture::Pose;
use mb_gesture::math::{V3, dot, rotate, sub};

use crate::Anchor;

/// Ajustes de quem joga.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Fit {
    /// Multiplica as distâncias para baixo: menor que 1 para quem joga sentado.
    pub height: f32,
    /// Multiplica as distâncias para os lados.
    pub width: f32,
    pub left_handed: bool,
}

impl Default for Fit {
    fn default() -> Self {
        Self {
            height: 1.0,
            width: 1.0,
            left_handed: false,
        }
    }
}

/// Uma esfera presa ao corpo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Spot {
    pub anchor: Anchor,
    /// Direita, cima, frente.
    pub at: V3,
    pub radius: f32,
    /// Só vale com a mão atrás da linha da cabeça.
    behind: bool,
    /// Vale dos dois lados da cabeça.
    both_sides: bool,
}

const BEHIND: f32 = -0.04;

impl Spot {
    pub const fn new(anchor: Anchor, at: V3, radius: f32) -> Self {
        Self {
            anchor,
            at,
            radius,
            behind: false,
            both_sides: false,
        }
    }

    const fn body(at: V3, radius: f32) -> Self {
        Self::new(Anchor::Body, at, radius)
    }

    const fn back(at: V3, radius: f32) -> Self {
        Self {
            behind: true,
            ..Self::body(at, radius)
        }
    }

    /// `p`: a mão vista da âncora. `margin` multiplica o raio.
    pub fn contains(&self, p: V3, fit: &Fit, margin: f32) -> bool {
        let mut p = p;
        let mut at = self.at;
        if fit.left_handed && self.anchor != Anchor::OtherHand {
            p[0] = -p[0];
        }
        if self.anchor == Anchor::Body {
            p[0] /= fit.width.clamp(0.5, 1.5);
            // A altura só muda o que fica abaixo do pescoço.
            if at[1] < -0.2 {
                at[1] *= fit.height.clamp(0.5, 1.5);
            }
        }
        if self.both_sides {
            at[0] = at[0].copysign(p[0]);
        }
        let d = sub(p, at);
        let radius = self.radius * margin;
        (!self.behind || p[2] < BEHIND) && dot(d, d) < radius * radius
    }
}

/// Os lugares com nome. "Other" é o lado contrário ao da mão principal.
pub const PLACES: [(&str, Spot); 9] = [
    (
        "temple",
        Spot {
            both_sides: true,
            ..Spot::body([0.13, 0.0, 0.03], 0.10)
        },
    ),
    ("neck", Spot::body([0.0, -0.17, 0.02], 0.13)),
    ("shoulder", Spot::back([0.20, -0.14, -0.16], 0.17)),
    ("other_shoulder", Spot::back([-0.20, -0.14, -0.16], 0.17)),
    ("chest", Spot::body([0.13, -0.36, 0.10], 0.11)),
    ("other_chest", Spot::body([-0.13, -0.36, 0.10], 0.11)),
    ("hip", Spot::body([0.22, -0.66, 0.0], 0.17)),
    ("other_hip", Spot::body([-0.22, -0.66, 0.0], 0.17)),
    // TODO(fase-7, comum): conferir com pessoas no headset; o braço dobrado chega à lombar em alturas diferentes.
    ("back", Spot::back([0.0, -0.50, -0.20], 0.18)),
];

/// Virar a cabeça até aqui não vira o corpo.
const NECK_TURN: f32 = 0.6;
/// Em quanto tempo o corpo alcança a cabeça, em segundos.
const FOLLOW: f32 = 1.5;

/// Para onde o corpo está virado. O headset só mostra a cabeça: o corpo a segue com calma.
#[derive(Debug, Clone, Copy, Default)]
pub struct Body {
    yaw: Option<f32>,
}

impl Body {
    /// `seen`: para onde o tronco está virado, se alguém o vê, e quanto isso vale de 0 a 1.
    pub fn step(&mut self, head: &Pose, seen: Option<(f32, f32)>, dt: f32) {
        self.guess(head, dt);
        if let Some((yaw, (seen, weight))) = self.yaw.zip(seen) {
            self.yaw = Some(wrap(yaw + wrap(seen - yaw) * weight));
        }
    }

    fn guess(&mut self, head: &Pose, dt: f32) {
        let front = rotate(head.rotation, [0.0, 0.0, -1.0]);
        let Some(yaw) = self.yaw else {
            self.yaw = Some(heading(head));
            return;
        };
        // Olhando quase reto para cima ou para baixo, o lado da cabeça diz pouco: fica o de antes.
        if front[1].abs() > 0.9 {
            return;
        }
        let turn = wrap(heading(head) - yaw);
        let extra = turn - turn.clamp(-NECK_TURN, NECK_TURN);
        let slow = (turn - extra) * (dt / FOLLOW).clamp(0.0, 1.0);
        self.yaw = Some(wrap(yaw + extra + slow));
    }

    /// Em radianos, no espaço do headset. Positivo = esquerda.
    pub fn yaw(&self) -> f32 {
        self.yaw.unwrap_or_default()
    }

    /// Um ponto do espaço do headset, em direita, cima e frente a partir dos olhos.
    pub fn local(&self, head: &Pose, point: V3) -> V3 {
        let (sin, cos) = self.yaw().sin_cos();
        let [x, y, z] = sub(point, head.position);
        [x * cos - z * sin, y, -(x * sin + z * cos)]
    }
}

/// `point` visto de `from`: direita, cima, frente.
pub fn seen_from(from: &Pose, point: V3) -> V3 {
    let [x, y, z, w] = from.rotation;
    let p = rotate([-x, -y, -z, w], sub(point, from.position));
    [p[0], p[1], -p[2]]
}

fn heading(head: &Pose) -> f32 {
    let f = rotate(head.rotation, [0.0, 0.0, -1.0]);
    let up = rotate(head.rotation, [0.0, 1.0, 0.0]);
    let h = if f[0].hypot(f[2]) > 0.2 {
        f
    } else if f[1] < 0.0 {
        up
    } else {
        up.map(|v| -v)
    };
    (-h[0]).atan2(-h[2])
}

fn wrap(angle: f32) -> f32 {
    use std::f32::consts::{PI, TAU};
    (angle + PI).rem_euclid(TAU) - PI
}
