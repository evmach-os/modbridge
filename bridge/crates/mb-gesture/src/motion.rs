//! Movimentos sintéticos de uma pessoa em pé: servem aos testes e ao jogador de VR simulado do mock.

use crate::math::{V3, cross, dot, from_axes, norm, scale, sub};
use crate::{Gesture, Hand, HandSample, Pose, Sample};

pub const HEAD_M: f32 = 1.7;
/// Duração de cada movimento de [`gesture`], com folga para o gesto sair.
pub const GESTURE_S: f64 = 2.0;

/// Mão com os dedos e a palma nestas direções, em metros a partir da cabeça (direita, cima, frente).
pub fn hand(side: Hand, at: V3, fingers: V3, palm: V3, grip: f32, trigger: f32) -> HandSample {
    let flip = |v: V3| [v[0], v[1], -v[2]]; // frente positiva → -Z
    let (fingers, palm) = (norm(flip(fingers)).unwrap_or([0.0, -1.0, 0.0]), flip(palm));
    let y = scale(fingers, -1.0);
    // A palma fica perpendicular aos dedos.
    let palm = norm(sub(palm, scale(fingers, dot(palm, fingers)))).unwrap_or([0.0, 0.0, -1.0]);
    let x = if side == Hand::Left {
        palm
    } else {
        scale(palm, -1.0)
    };
    let position = [at[0], HEAD_M + at[1], -at[2]];
    // O raio de apontar segue os dedos.
    let z = y;
    let up = if z[1].abs() > 0.9 {
        [1.0, 0.0, 0.0]
    } else {
        [0.0, 1.0, 0.0]
    };
    let ax = norm(cross(up, z)).unwrap_or([1.0, 0.0, 0.0]);
    HandSample {
        pose: Some(Pose {
            position,
            rotation: from_axes(x, y, cross(x, y)),
        }),
        aim: Some(Pose {
            position,
            rotation: from_axes(ax, cross(z, ax), z),
        }),
        trigger,
        grip,
        holding: false,
    }
}

/// Braço solto ao lado do corpo.
pub fn arm_down(side: Hand) -> HandSample {
    let s = side_sign(side);
    hand(
        side,
        [s * 0.25, -0.8, 0.05],
        [0.0, -1.0, 0.1],
        [-s, 0.0, 0.0],
        0.0,
        0.0,
    )
}

/// De pé, olhando para a frente, com os braços soltos.
pub fn rest(time_s: f64) -> Sample {
    Sample {
        time_s,
        head: Some(Pose {
            position: [0.0, HEAD_M, 0.0],
            rotation: [0.0, 0.0, 0.0, 1.0],
        }),
        left: arm_down(Hand::Left),
        right: arm_down(Hand::Right),
    }
}

/// O gesto com uma das mãos, `at_s` segundos depois de começar; a outra fica solta.
pub fn gesture(gesture: Gesture, side: Hand, at_s: f64, time_s: f64) -> Sample {
    let s = side_sign(side);
    let swing = (at_s as f32 * std::f32::consts::TAU * 1.5).sin();
    let h = match gesture {
        Gesture::Point => hand(
            side,
            [s * 0.2, -0.2, 0.6],
            [0.0, 0.0, 1.0],
            [-s, 0.0, 0.0],
            1.0,
            0.0,
        ),
        Gesture::Wave => hand(
            side,
            [s * 0.35 + swing * 0.08, 0.05, 0.3],
            [swing * 0.4, 1.0, 0.0],
            [0.0, 0.0, 1.0],
            0.0,
            0.0,
        ),
        Gesture::Beckon => {
            // Palma para cima; os dedos vêm na direção do corpo e voltam.
            let curl = 0.7 + 0.7 * swing;
            hand(
                side,
                [s * 0.15, -0.35, 0.45],
                [0.0, curl.sin(), curl.cos()],
                [0.0, curl.cos(), -curl.sin()],
                0.0,
                0.0,
            )
        }
        Gesture::Stop => hand(
            side,
            [s * 0.15, -0.1, 0.5],
            [0.0, 1.0, 0.0],
            [0.0, 0.0, 1.0],
            0.0,
            0.0,
        ),
        Gesture::Offer => hand(
            side,
            [s * 0.1, -0.35, 0.5],
            [0.0, 0.0, 1.0],
            [0.0, 1.0, 0.0],
            0.0,
            0.0,
        ),
        Gesture::Grab => {
            let closed = ((at_s as f32 - 0.3) / 0.1).clamp(0.0, 1.0);
            hand(
                side,
                [s * 0.2, -0.4, 0.5],
                [0.0, -0.3, 1.0],
                [-s, -0.3, 0.0],
                closed,
                closed,
            )
        }
    };
    let mut sample = rest(time_s);
    match side {
        Hand::Left => sample.left = h,
        Hand::Right => sample.right = h,
    }
    sample
}

fn side_sign(side: Hand) -> f32 {
    if side == Hand::Left { -1.0 } else { 1.0 }
}
