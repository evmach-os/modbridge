//! Andar para onde a pessoa olha, ou para onde a mão aponta.
//!
//! O jogo anda a partir da mira dele, que no VR não acompanha a cabeça: sem isto, "em frente" seria para onde o corpo estava
//! virado no último giro. Aqui o analógico gira o quanto a cabeça (ou a mão) está virada em relação a essa mira.

use mb_vr::coords::EngineAxes;
use mb_vr::math::{Quat, Vec3};

/// Olhando ou apontando quase reto para cima ou para baixo, o lado diz pouco: vale o de antes.
const STEEP: f32 = 0.95;

/// Quanto o analógico gira, em radianos; positivo = para a esquerda.
#[derive(Debug, Default, Clone, Copy)]
pub struct Walk {
    turn: f32,
}

impl Walk {
    pub const fn new() -> Self {
        Self { turn: 0.0 }
    }

    /// `aim` = a mira do jogo; `toward` = a cabeça ou a mão. As duas no mundo do jogo, que tem os eixos `axes`.
    pub fn step(
        &mut self,
        axes: &EngineAxes,
        aim: Quat,
        toward: Quat,
        stick: [i16; 2],
    ) -> [i16; 2] {
        let heading = |q: Quat| {
            let front = q.rotate(axes.direction_to_engine(Vec3::FORWARD));
            let front = axes.direction_from_engine(front);
            (front.y.abs() < STEEP).then(|| (-front.x).atan2(-front.z))
        };
        if let Some((aim, toward)) = heading(aim).zip(heading(toward)) {
            self.turn = toward - aim;
        }
        let [x, y] = stick.map(f32::from);
        let (sin, cos) = self.turn.sin_cos();
        [x * cos - y * sin, x * sin + y * cos].map(|v| v.round() as i16)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::f32::consts::FRAC_PI_2;

    /// Os do Cyberpunk: a frente em +Y e o cima em +Z.
    fn axes() -> EngineAxes {
        let [x, y, z] =
            [[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0]].map(|[x, y, z]| Vec3::new(x, y, z));
        EngineAxes::new(x, z, y, 1.0).unwrap()
    }

    fn turned(left: f32) -> Quat {
        Quat::from_axis_angle(Vec3::new(0.0, 0.0, 1.0), left)
    }

    #[test]
    fn ahead_is_where_the_person_looks() {
        let mut walk = Walk::default();
        let ahead = [0, 20000];
        assert_eq!(walk.step(&axes(), turned(1.0), turned(1.0), ahead), ahead);
        assert_eq!(
            walk.step(&axes(), turned(0.3), turned(0.3 + FRAC_PI_2), ahead),
            [-20000, 0]
        );
        assert_eq!(
            walk.step(&axes(), turned(3.0), turned(3.0 - FRAC_PI_2), ahead),
            [20000, 0]
        );
        // De lado continua sendo de lado, a partir de para onde se olha.
        assert_eq!(
            walk.step(&axes(), turned(0.0), turned(FRAC_PI_2), [20000, 0]),
            [0, 20000]
        );
        // Um canto do analógico não passa do limite do jogo.
        let corner = walk.step(
            &axes(),
            turned(0.0),
            turned(FRAC_PI_2 / 2.0),
            [32767, 32767],
        );
        assert_eq!(corner, [0, 32767]);
    }

    #[test]
    fn looking_straight_down_keeps_the_way() {
        let mut walk = Walk::default();
        walk.step(&axes(), turned(0.0), turned(FRAC_PI_2), [0, 100]);
        let down = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), -1.5);
        assert_eq!(walk.step(&axes(), turned(0.0), down, [0, 100]), [-100, 0]);
    }
}
