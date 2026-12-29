//! O laser dos menus: sai do controle e para na tela parada, onde o jogo mostra o ponteiro dele. O jogo pede com [`Beam::want`], lê com
//! [`Beam::read`] onde a pessoa aponta e faz disso o ponteiro que quiser. Com o mundo em volta da pessoa não há laser.

use std::sync::atomic::{AtomicBool, Ordering::Relaxed};
use std::sync::{Mutex, PoisonError};

use mb_vr::math::{Pose, Quat, Vec3};
use mb_vr::{HandInput, InputState, Layer};

pub static BEAM: Beam = Beam::new();

/// A grossura do laser, em metros.
const THICK: f32 = 0.004;
/// Começa um pouco à frente da mão.
const START: f32 = 0.06;
/// O gatilho apertado, e solto de novo.
const PULL: [f32; 2] = [0.6, 0.35];

/// Onde a pessoa aponta.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Pointed {
    /// Na imagem do jogo: 0 a 1 a partir do canto de cima, à esquerda.
    pub at: [f32; 2],
    /// O gatilho da mão que aponta.
    pub pulled: bool,
}

#[derive(Debug)]
pub struct Beam {
    wanted: AtomicBool,
    now: Mutex<Option<Pointed>>,
    /// A mão que aponta, e se o gatilho de cada uma está apertado.
    hand: Mutex<(usize, [bool; 2])>,
}

impl Beam {
    const fn new() -> Self {
        Self {
            wanted: AtomicBool::new(false),
            now: Mutex::new(None),
            hand: Mutex::new((1, [false; 2])),
        }
    }

    /// Este jogo sabe o que fazer com o laser.
    pub fn want(&self, wanted: bool) {
        self.wanted.store(wanted, Relaxed);
    }

    pub fn read(&self) -> Option<Pointed> {
        *self.now.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// `screen` = a tela parada, se é ela que a pessoa vê. Devolve de onde a onde o laser vai.
    pub(crate) fn step(&self, screen: Option<&Layer>, input: &InputState) -> Option<[Vec3; 2]> {
        let mut state = self.hand.lock().unwrap_or_else(PoisonError::into_inner);
        let (hand, pulled) = &mut *state;
        for (side, h) in input.hands.iter().enumerate() {
            let on = h.trigger > PULL[usize::from(pulled[side])];
            // Quem puxa o gatilho passa a ser quem aponta.
            if on && !pulled[side] && h.aim.is_some() {
                *hand = side;
            }
            pulled[side] = on;
        }
        let screen = screen.filter(|_| self.wanted.load(Relaxed));
        let seen = |h: &HandInput| {
            let aim = h.aim?;
            let (at, to) = hit(screen?, aim)?;
            Some((at, [aim.transform_point(Vec3::FORWARD * START), to]))
        };
        let first = seen(&input.hands[*hand]).map(|s| (*hand, s));
        let found = first.or_else(|| {
            let other = 1 - *hand;
            seen(&input.hands[other]).map(|s| (other, s))
        });
        let now = found.map(|(side, (at, line))| {
            *hand = side;
            let pulled = pulled[side];
            (Pointed { at, pulled }, line)
        });
        *self.now.lock().unwrap_or_else(PoisonError::into_inner) = now.map(|(p, _)| p);
        now.map(|(_, line)| line)
    }
}

/// Onde a linha da mão fura a tela: na imagem (0 a 1) e no espaço da sessão.
fn hit(screen: &Layer, aim: Pose) -> Option<([f32; 2], Vec3)> {
    let local = |pose: Pose| {
        let to = pose.inverse();
        let from = to.transform_point(aim.position);
        (
            from,
            to.transform_point(aim.transform_point(Vec3::FORWARD)) - from,
        )
    };
    let (at, point) = match *screen {
        Layer::Quad { pose, size, .. } => {
            let (from, way) = local(pose);
            // Só de frente: a face fica em z = 0, virada para +z.
            if from.z <= 0.0 || way.z >= -1e-3 {
                return None;
            }
            let p = from + way * (from.z / -way.z);
            (
                [p.x / size.0 + 0.5, 0.5 - p.y / size.1],
                pose.transform_point(p),
            )
        }
        Layer::Cylinder {
            pose,
            radius,
            angle,
            aspect,
            ..
        } => {
            let (from, way) = local(pose);
            // De dentro do cilindro, a saída é a raiz maior.
            let a = way.x * way.x + way.z * way.z;
            let b = from.x * way.x + from.z * way.z;
            let c = from.x * from.x + from.z * from.z - radius * radius;
            let inside = b * b - a * c;
            if a < 1e-6 || c > 0.0 || inside < 0.0 {
                return None;
            }
            let p = from + way * ((inside.sqrt() - b) / a);
            let turn = p.x.atan2(-p.z);
            let height = radius * angle / aspect;
            (
                [turn / angle + 0.5, 0.5 - p.y / height],
                pose.transform_point(p),
            )
        }
        _ => return None,
    };
    let inside = at.iter().all(|v| (0.0..=1.0).contains(v));
    inside.then_some((at, point))
}

/// A tira do laser entre dois pontos, com a face virada para quem olha de `eye`.
pub(crate) fn strip([from, to]: [Vec3; 2], eye: Vec3) -> Option<(Pose, (f32, f32))> {
    let middle = from.lerp(to, 0.5);
    let along = (to - from).normalized()?;
    let up = (eye - middle).cross(along).normalized()?;
    let front = along.cross(up);
    let turn = Quat::from_axes(along, up, front);
    Some((Pose::new(middle, turn), (from.distance(to), THICK)))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::config::ScreenConfig;
    use crate::screen;
    use mb_vr::fake::FakeRuntime;
    use mb_vr::{Alpha, QuadId, QuadSpace, SessionConfig, VrSession};

    fn quad() -> QuadId {
        VrSession::open(&mut FakeRuntime::default(), SessionConfig::default())
            .unwrap()
            .create_quad(1, 1)
            .unwrap()
    }

    fn flat() -> Layer {
        Layer::Quad {
            quad: quad(),
            pose: Pose::new(Vec3::new(0.0, 0.0, -2.0), Quat::IDENTITY),
            size: (3.2, 1.8),
            space: QuadSpace::World,
            alpha: Alpha::Opaque,
        }
    }

    fn pointing(at: Vec3, yaw: f32, trigger: f32) -> HandInput {
        HandInput {
            aim: Some(Pose::new(at, Quat::from_yaw(yaw))),
            trigger,
            ..HandInput::default()
        }
    }

    #[test]
    fn straight_ahead_is_the_middle_on_both_screens() {
        let round = screen::layer(
            quad(),
            &ScreenConfig {
                curvature: 0.6,
                height: 0.0,
                ..ScreenConfig::default()
            },
            (1920, 1080),
            true,
            Pose::IDENTITY,
        );
        assert!(matches!(round, Layer::Cylinder { .. }));
        for layer in [flat(), round] {
            let (at, _) = hit(&layer, Pose::IDENTITY).unwrap();
            assert!(at.iter().all(|v| (v - 0.5).abs() < 1e-4), "{at:?}");
            // Para a direita e para cima, na imagem também.
            let turn = Quat::from_yaw(-0.2) * Quat::from_axis_angle(Vec3::RIGHT, 0.1);
            let ([x, y], _) = hit(&layer, Pose::new(Vec3::ZERO, turn)).unwrap();
            assert!(x > 0.55 && y < 0.48, "{x} {y}");
            let away = Pose::new(Vec3::ZERO, Quat::from_yaw(3.0));
            assert!(hit(&layer, away).is_none());
        }
    }

    #[test]
    fn the_hand_that_pulls_the_trigger_points() {
        let beam = Beam::new();
        beam.want(true);
        let hands = |left, right| InputState {
            hands: [
                pointing(Vec3::new(-0.3, 0.0, 0.0), 0.0, left),
                pointing(Vec3::new(0.3, 0.0, 0.0), 0.0, right),
            ],
        };
        let screen = flat();
        let at = |left, right| {
            beam.step(Some(&screen), &hands(left, right));
            let p = beam.read().unwrap();
            (p.at[0] > 0.5, p.pulled)
        };
        assert_eq!(at(0.0, 0.0), (true, false));
        assert_eq!(at(1.0, 0.0), (false, true));
        // Solto até a metade ainda está apertado.
        assert_eq!(at(0.5, 0.0), (false, true));
        assert_eq!(at(0.0, 0.0), (false, false));
        beam.step(None, &hands(0.0, 0.0));
        assert_eq!(beam.read(), None);
        beam.want(false);
        assert!(beam.step(Some(&screen), &hands(0.0, 0.0)).is_none());
    }

    #[test]
    fn the_strip_goes_from_the_hand_to_the_screen() {
        let line = [Vec3::new(0.2, -0.4, -0.3), Vec3::new(0.5, 0.2, -2.0)];
        let (pose, (length, _)) = strip(line, Vec3::ZERO).unwrap();
        for (end, x) in line.into_iter().zip([-0.5, 0.5]) {
            let p = pose.transform_point(Vec3::new(length * x, 0.0, 0.0));
            assert!(p.distance(end) < 1e-3, "{p:?}");
        }
        let front = pose.rotation.rotate(Vec3::new(0.0, 0.0, 1.0));
        assert!(front.dot(Vec3::ZERO - pose.position) > 0.0);
    }
}
