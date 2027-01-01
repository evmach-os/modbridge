//! O arco com as duas mãos. Só contas: as mãos vêm do headset; puxar, soltar e a flecha são com o jogo.
//!
//! | O que a mão faz | Resultado |
//! | --- | --- |
//! | a mão da corda fecha perto do arco | pega a corda |
//! | puxa para trás, ainda fechada | [`Bow::draws`]: o jogo puxa a corda |
//! | abre | a flecha sai, e [`Bow::way`] guarda por um instante para onde ela ia |
//! | fecha longe do arco | nada |
//!
//! A flecha vai da mão da corda para a do arco. As poses são as do punho (-Z vai pelo cabo, para o lado do polegar), as duas no mesmo espaço.

use std::time::{Duration, Instant};

use mb_vr::math::{Pose, Quat, Vec3};

/// A mão pega a corda a menos disto do arco, em metros.
const REACH: f32 = 0.28;
/// Quanto ela se afasta de onde pegou a corda para o arco estar puxado, e para estar puxado até o fim.
const TAKES: f32 = 0.08;
const FULL: f32 = 0.4;
/// Mais perto que isto uma da outra, as mãos não dizem uma direção.
const TOO_NEAR: f32 = 0.12;
/// O jogo ainda pode terminar de puxar a corda depois de a mão abrir: até lá, vale a última direção.
const KEEPS: Duration = Duration::from_millis(1500);

#[derive(Debug, Clone, Copy, Default)]
pub struct Bow {
    closed: bool,
    /// Com a corda na mão: a distância entre as mãos quando a pegou.
    from: Option<f32>,
    draws: bool,
    pull: f32,
    way: Option<Vec3>,
    opened: Option<Instant>,
}

impl Bow {
    /// `bow` = a mão do arco; `string` = a da corda, e se está fechada.
    pub fn step(&mut self, now: Instant, bow: Option<Pose>, string: Option<(Pose, bool)>) {
        let Some((bow, (string, closed))) = bow.zip(string) else {
            *self = Self::default();
            return;
        };
        let between = bow.position - string.position;
        let far = between.length();
        if closed && !self.closed && far < REACH {
            (self.from, self.way, self.opened) = (Some(far), None, None);
        }
        self.closed = closed;
        match self.from.filter(|_| closed) {
            Some(from) => {
                self.pull = ((far - from) / FULL).clamp(0.0, 1.0);
                self.draws |= far - from > TAKES;
                if self.draws && far > TOO_NEAR {
                    self.way = between.normalized();
                }
            }
            None => {
                if self.draws {
                    self.opened = Some(now);
                }
                (self.from, self.draws, self.pull) = (None, false, 0.0);
                if self.opened.is_none_or(|t| now - t > KEEPS) {
                    self.way = None;
                }
            }
        }
    }

    /// O botão que puxa a corda do jogo fica apertado.
    pub fn draws(&self) -> bool {
        self.draws
    }

    /// Quanto a corda está puxada, de 0 a 1.
    pub fn pull(&self) -> f32 {
        self.pull
    }

    /// Para onde vai a flecha. `None` = a corda não foi puxada.
    pub fn way(&self) -> Option<Vec3> {
        self.way
    }

    /// O punho da mão do arco, que gira com a corda puxada até o arco ficar atravessado no caminho da flecha.
    pub fn held(&self, grip: Quat) -> Quat {
        let ahead = grip.rotate(-Vec3::UP);
        match self.way.filter(|_| self.draws) {
            Some(way) => turn(ahead, way, self.pull) * grip,
            None => grip,
        }
    }
}

/// A mão da corda segura a flecha como na animação do jogo, com a flecha virada para `way`. `animated` = o giro dessa mão na animação, e
/// `between`, da mão da corda para a do arco nela.
pub fn nocked(animated: Quat, between: Vec3, way: Vec3) -> Option<Quat> {
    Some(turn(between.normalized()?, way, 1.0) * animated)
}

/// O giro mais curto de uma direção até outra, feito só em parte (`share` de 0 a 1).
fn turn(from: Vec3, to: Vec3, share: f32) -> Quat {
    let axis = from.cross(to).normalized().unwrap_or(Vec3::RIGHT);
    let angle = from.dot(to).clamp(-1.0, 1.0).acos();
    Quat::from_axis_angle(axis, angle * share)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn at(x: f32, y: f32, z: f32) -> Pose {
        Pose::new(Vec3::new(x, y, z), Quat::IDENTITY)
    }

    fn ms(n: u64) -> Duration {
        Duration::from_millis(n)
    }

    #[test]
    fn the_string_is_taken_near_the_bow_drawn_and_let_go() {
        let (mut b, now) = (Bow::default(), Instant::now());
        let bow = Some(at(0.0, 1.4, -0.6));
        b.step(now, bow, Some((at(0.0, 1.4, -0.45), false)));
        b.step(now, bow, Some((at(0.0, 1.4, -0.45), true)));
        assert!(!b.draws() && b.way().is_none(), "só pegou a corda");
        b.step(now, bow, Some((at(0.3, 1.4, -0.2), true)));
        assert!(b.draws() && b.pull() > 0.8);
        let way = b.way().unwrap();
        assert!(way.distance(Vec3::new(-0.6, 0.0, -0.8)) < 1e-3, "{way:?}");
        // Abriu: a mão já foi para outro lado, e a flecha vai para onde ia.
        b.step(now + ms(10), bow, Some((at(0.5, 1.0, 0.0), false)));
        assert!(!b.draws() && b.way() == Some(way));
        b.step(now + ms(1600), bow, Some((at(0.5, 1.0, 0.0), false)));
        assert!(b.way().is_none());
    }

    #[test]
    fn a_hand_that_closes_away_from_the_bow_does_nothing() {
        let (mut b, now) = (Bow::default(), Instant::now());
        let bow = Some(at(0.0, 1.4, -0.6));
        // Fechou longe, veio até o arco fechada e puxou.
        for z in [0.0, -0.5, 0.0] {
            b.step(now, bow, Some((at(0.0, 1.4, z), true)));
            assert!(!b.draws());
        }
        // Sem uma das mãos, a corda não fica presa.
        b.step(now, bow, Some((at(0.0, 1.4, -0.5), false)));
        b.step(now, bow, Some((at(0.0, 1.4, -0.5), true)));
        b.step(now, bow, Some((at(0.0, 1.4, -0.1), true)));
        assert!(b.draws());
        b.step(now, bow, None);
        assert!(!b.draws() && b.way().is_none());
    }

    #[test]
    fn the_arrow_turns_with_the_hands() {
        // Na animação, a flecha aponta para +X; aqui, para a frente.
        let hand = nocked(Quat::IDENTITY, Vec3::new(0.7, 0.0, 0.0), Vec3::FORWARD).unwrap();
        assert!(hand.rotate(Vec3::RIGHT).distance(Vec3::FORWARD) < 1e-3);
        assert!(nocked(Quat::IDENTITY, Vec3::ZERO, Vec3::FORWARD).is_none());
    }

    #[test]
    fn the_bow_stands_across_the_arrow() {
        let (mut b, now) = (Bow::default(), Instant::now());
        let bow = Some(at(0.0, 1.4, -0.6));
        assert_eq!(b.held(Quat::IDENTITY), Quat::IDENTITY);
        b.step(now, bow, Some((at(0.0, 1.4, -0.5), true)));
        b.step(now, bow, Some((at(0.0, 1.4, 0.0), true)));
        let held = b.held(Quat::IDENTITY);
        assert!(held.rotate(-Vec3::UP).distance(Vec3::FORWARD) < 1e-3);
        assert!(held.rotate(Vec3::FORWARD).distance(Vec3::UP) < 1e-3);
    }
}
