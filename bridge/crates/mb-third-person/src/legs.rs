//! Passos por baixo de uma pose de mira: para um jogo que só sabia mirar parado. O tronco e os braços são os do jogo; aqui saem os
//! ângulos a somar nas pernas. O ciclo anda pela distância percorrida, e não pelo tempo: o pé não patina quando a pessoa freia.

use std::f32::consts::{PI, TAU};

use crate::ease;

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Stride {
    /// O chão coberto por um ciclo inteiro, de dois passos.
    pub length: f32,
    /// O quanto a coxa vai para a frente e para trás, em radianos.
    pub swing: f32,
    /// O quanto o joelho dobra com o pé no ar.
    pub knee: f32,
}

/// A somar em cada perna, esquerda e direita: coxa para trás, joelho dobrado e pé, em radianos.
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Pose {
    pub thigh: [f32; 2],
    pub knee: [f32; 2],
    pub ankle: [f32; 2],
    /// O giro do quadril para o lado do passo, na convenção do giro.
    pub hips: f32,
}

#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Legs {
    phase: f32,
    size: f32,
    hips: f32,
}

impl Legs {
    pub const fn new() -> Self {
        Self {
            phase: 0.0,
            size: 0.0,
            hips: 0.0,
        }
    }

    /// `step` é o que se andou neste quadro, `[direita, frente]` em relação a para onde o tronco olha. Sem valor, as pernas estão
    /// como o jogo as deixou.
    pub fn walk(&mut self, step: [f32; 2], full: f32, stride: &Stride, dt: f32) -> Option<Pose> {
        let gone = step[0].hypot(step[1]);
        let moving = gone.is_finite() && gone > 1e-3;
        let mut side = if moving { step[0].atan2(step[1]) } else { 0.0 };
        // Para trás se anda de costas, sem virar o quadril para lá.
        let mut way = 1.0;
        if side.abs() > 1.75 {
            way = -1.0;
            side -= PI.copysign(side);
        }
        let share = ease(dt, 0.08);
        let size = if moving && full > 0.0 {
            (gone / full).min(1.0)
        } else {
            0.0
        };
        let hips = if moving { -side.clamp(-1.2, 1.2) } else { 0.0 };
        self.size += (size - self.size) * share;
        self.hips += (hips - self.hips) * share;
        if moving {
            self.phase = (self.phase + way * gone / stride.length.max(1.0) * TAU).rem_euclid(TAU);
        }
        if self.size < 0.01 && self.hips.abs() < 0.01 {
            *self = Self {
                phase: self.phase,
                ..Self::default()
            };
            return None;
        }
        let mut pose = Pose {
            hips: self.hips,
            ..Pose::default()
        };
        for leg in 0..2 {
            let phase = self.phase + PI * leg as f32;
            pose.thigh[leg] = -stride.swing * self.size * phase.sin();
            // Dobra enquanto a perna vai para a frente, no ar.
            pose.knee[leg] = self.size * (stride.knee * (way * phase.cos()).max(0.0) + 0.08);
            // O pé fica quase plano.
            pose.ankle[leg] = -0.6 * (pose.thigh[leg] + pose.knee[leg]);
        }
        Some(pose)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const STRIDE: Stride = Stride {
        length: 1400.0,
        swing: 0.45,
        knee: 0.7,
    };

    fn run(legs: &mut Legs, step: [f32; 2], frames: u32, fps: f32) -> Option<Pose> {
        let full = 1300.0 / fps;
        let step = step.map(|v| v * full);
        (0..frames).fold(None, |_, _| legs.walk(step, full, &STRIDE, 1.0 / fps))
    }

    #[test]
    fn the_legs_take_turns_and_rest_when_the_person_stops() {
        let mut legs = Legs::default();
        assert_eq!(run(&mut legs, [0.0, 0.0], 10, 60.0), None);
        let pose = run(&mut legs, [0.0, 1.0], 47, 60.0).unwrap();
        assert!((pose.thigh[0] + pose.thigh[1]).abs() < 1e-4);
        assert!(pose.thigh[0].abs() > 0.1 && pose.hips.abs() < 1e-4);
        assert_eq!(run(&mut legs, [0.0, 0.0], 60, 60.0), None);
    }

    #[test]
    fn the_same_ground_is_the_same_step_at_any_frame_rate() {
        let (mut slow, mut fast) = (Legs::default(), Legs::default());
        run(&mut slow, [0.0, 1.0], 30, 30.0);
        run(&mut fast, [0.0, 1.0], 120, 120.0);
        assert!((slow.phase - fast.phase).abs() < 1e-2);
    }

    #[test]
    fn the_hips_follow_the_side_and_never_turn_around() {
        // Virar para a direita diminui o giro.
        let mut legs = Legs::default();
        assert!(run(&mut legs, [1.0, 0.0], 60, 60.0).unwrap().hips < -1.0);
        let mut legs = Legs::default();
        assert!(run(&mut legs, [0.0, -1.0], 60, 60.0).unwrap().hips.abs() < 1e-3);
        // Para trás o ciclo anda ao contrário.
        let mut legs = Legs::default();
        run(&mut legs, [0.0, -1.0], 6, 60.0);
        assert!(legs.phase > PI);
    }

    #[test]
    fn a_bad_number_does_not_reach_the_bones() {
        let mut legs = Legs::default();
        run(&mut legs, [0.0, 1.0], 30, 60.0);
        let pose = legs
            .walk([f32::NAN, 1.0], 20.0, &STRIDE, 1.0 / 60.0)
            .unwrap();
        assert!(pose.thigh.iter().chain(&pose.knee).all(|v| v.is_finite()));
    }
}
