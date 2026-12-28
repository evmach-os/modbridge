//! O tiro sai pela mão da arma: o raio do jogo, que nasce no meio da tela, passa a nascer na mão e gira para onde ela aponta.
//! Cada chumbinho mantém o seu desvio, então a abertura da arma continua a do jogo.

use mb_vr::hands::WorldView;
use mb_vr::math::{Pose, Vec3};

use crate::limb::between;

/// O tiro sai da câmera do jogo. Mais longe que isto é outro raio: ricochete, ou uma arma presa num veículo.
const FROM_CAMERA: f32 = 1.0;
/// Mais longe que isto da cabeça não é uma mão.
const ARM: f32 = 1.5;

/// Um raio no mundo do jogo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Ray {
    pub position: Vec3,
    pub forward: Vec3,
}

/// Para onde a mão aponta: a frente é +Y no jogo.
pub fn pointing(hand: Pose) -> Ray {
    Ray {
        position: hand.position,
        forward: hand.rotation.rotate(Vec3::new(0.0, 1.0, 0.0)),
    }
}

/// Com a outra mão firmando a arma, a mira é a linha entre as duas. Fora dela (a mão largou sem soltar o botão), vale a mão.
pub fn steady(aim: Pose, armed: Vec3, free: Vec3) -> Pose {
    let front = aim.rotation.rotate(Vec3::FORWARD);
    match (free - armed).normalized() {
        Some(line) if dot(front, line) > 0.7 => Pose::new(
            aim.position,
            (between(front, line) * aim.rotation).normalized(),
        ),
        _ => aim,
    }
}

/// O raio do jogo saindo pela mão (`hand` no mundo). `None` deixa o tiro como está.
pub fn from_hand(raw: Ray, view: &WorldView, hand: Pose) -> Option<Ray> {
    let length = raw.forward.length();
    if !raw.position.is_finite() || !(0.5..1.5).contains(&length) {
        return None;
    }
    let far = |a: Vec3, b: Vec3, limit: f32| {
        let d = (a - b).length();
        !d.is_finite() || d > limit
    };
    if far(raw.position, view.camera.position, FROM_CAMERA + ARM)
        || far(hand.position, view.camera.position, ARM)
    {
        return None;
    }
    let center = view.aim.rotate(Vec3::new(0.0, 1.0, 0.0));
    let forward = raw.forward * (1.0 / length);
    // Um raio que já não vinha do meio da tela não é um tiro mirado.
    if dot(forward, center) < 0.5 {
        return None;
    }
    let hand = pointing(hand);
    let turned = between(center, hand.forward).rotate(forward);
    turned.is_finite().then_some(Ray {
        position: hand.position,
        forward: turned,
    })
}

fn dot(a: Vec3, b: Vec3) -> f32 {
    a.x * b.x + a.y * b.y + a.z * b.z
}

#[cfg(test)]
mod tests {
    use mb_vr::math::Quat;

    use super::*;

    const UP: Vec3 = Vec3::new(0.0, 0.0, 1.0);

    /// A câmera olha para +Y.
    fn view() -> WorldView {
        WorldView {
            camera: Pose::new(Vec3::new(100.0, 200.0, 30.0), Quat::IDENTITY),
            aim: Quat::IDENTITY,
            head: Pose::IDENTITY,
        }
    }

    fn near(a: Vec3, b: Vec3) -> bool {
        (a - b).length() < 1e-4
    }

    #[test]
    fn a_centered_shot_goes_exactly_where_the_hand_points() {
        let v = view();
        let raw = Ray {
            position: v.camera.position,
            forward: Vec3::new(0.0, 1.0, 0.0),
        };
        for turn in [0.0, 0.7, -2.0, std::f32::consts::PI] {
            let hand = Pose::new(
                v.camera.position + Vec3::new(0.2, 0.4, -0.3),
                Quat::from_axis_angle(UP, turn),
            );
            let shot = from_hand(raw, &v, hand).unwrap();
            assert!(near(shot.position, hand.position));
            assert!(
                near(shot.forward, Vec3::new(-turn.sin(), turn.cos(), 0.0)),
                "{turn}: {shot:?}"
            );
        }
    }

    #[test]
    fn pellets_keep_their_spread() {
        let v = view();
        let hand = Pose::new(v.camera.position, Quat::from_axis_angle(UP, 1.0));
        let center = pointing(hand).forward;
        for (x, z) in [(0.02, 0.0), (0.0, -0.03), (-0.01, 0.01)] {
            let forward = Vec3::new(x, 1.0, z);
            let raw = Ray {
                position: v.camera.position,
                forward: forward * (1.0 / forward.length()),
            };
            let shot = from_hand(raw, &v, hand).unwrap();
            assert!((dot(shot.forward, center) - raw.forward.y).abs() < 1e-5);
        }
    }

    #[test]
    fn two_hands_aim_along_the_line_between_them() {
        let aim = Pose::new(Vec3::new(0.2, 1.4, -0.4), Quat::from_yaw(0.2));
        let front = |p: Pose| p.rotation.rotate(Vec3::FORWARD);
        let armed = Vec3::new(0.2, 1.4, -0.4);
        let steadied = steady(aim, armed, armed + Vec3::new(0.0, 0.1, -0.4));
        assert!(near(
            front(steadied),
            Vec3::new(0.0, 0.1, -0.4).normalized().unwrap()
        ));
        assert_eq!(steadied.position, aim.position);
        assert_eq!(steady(aim, armed, armed + Vec3::new(0.0, 0.0, 0.4)), aim);
        assert_eq!(steady(aim, armed, armed), aim);
    }

    #[test]
    fn strange_rays_are_left_alone() {
        let v = view();
        let hand = Pose::new(v.camera.position, Quat::IDENTITY);
        let good = Ray {
            position: v.camera.position,
            forward: Vec3::new(0.0, 1.0, 0.0),
        };
        assert!(from_hand(good, &v, hand).is_some());
        let far = Vec3::new(9.0, 0.0, 0.0);
        let bad = [
            Ray {
                position: v.camera.position + far,
                ..good
            },
            Ray {
                forward: Vec3::ZERO,
                ..good
            },
            Ray {
                forward: Vec3::new(f32::NAN, 0.0, 0.0),
                ..good
            },
            Ray {
                forward: UP * -1.0,
                ..good
            },
        ];
        assert!(bad.iter().all(|r| from_hand(*r, &v, hand).is_none()));
        assert!(from_hand(good, &v, Pose::new(far, Quat::IDENTITY)).is_none());
    }
}
