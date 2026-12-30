//! O corpo de um amigo no co-op. As mãos dele vão pela rede sem os eixos do esqueleto de ninguém: quem manda as tira dos pulsos que desenhou,
//! e quem recebe as põe nos pulsos do corpo de lá. Quem joga no monitor só manda para que altura mira, e o tronco se inclina até a arma chegar
//! a ela.

use std::f32::consts::FRAC_PI_2;

use mb_vr::math::{Pose, Quat, Vec3};

use crate::hand::Hand;

const RIGHT: Vec3 = Vec3 {
    x: 1.0,
    y: 0.0,
    z: 0.0,
};
/// Mais que isto o tronco não se dobra, em radianos. Há jogo que deixa mirar a mais de 60 graus para baixo, e a animação dele fica na
/// horizontal: tudo é do tronco.
const MOST: f32 = 1.3;
/// Em quanto tempo ele chega: o coice da animação passa por cima.
const SETTLE_S: f32 = 0.12;
/// Com o que falta mudando a esta velocidade (radianos por segundo), ele chega na metade do tempo: quem vira a mira não deixa a arma para trás.
const EASY: f32 = 0.25;
/// Mais depressa que isto não é alguém virando: é outra arma, ou outra animação, e ele vai aos poucos.
const JUMP: f32 = 8.0;
/// Em quanto tempo se acredita na velocidade.
const TRUST_S: f32 = 0.08;

/// A mão como vai na rede: onde está a palma, com −Z para onde os dedos vão e +Y do lado do polegar. `palm` = do pulso à palma, nos eixos
/// do osso.
pub fn shown(hand: &Hand, wrist: Pose, palm: Vec3) -> Pose {
    let ahead = Quat::from_axis_angle(RIGHT, FRAC_PI_2);
    let turn = (hand.turn(wrist.rotation) * ahead).normalized();
    Pose::new(wrist.transform_point(palm), turn)
}

/// O contrário de [`shown`], noutro esqueleto: onde fica o osso do pulso.
pub fn wrist(hand: &Hand, shown: Pose, palm: Vec3) -> Pose {
    let ahead = Quat::from_axis_angle(RIGHT, -FRAC_PI_2);
    let turn = hand.wrist(shown.rotation * ahead);
    Pose::new(shown.position - turn.rotate(palm), turn)
}

/// Quanto o tronco se inclina ou se vira, por cima da animação, para a arma apontar para o lugar certo. Parte do que a arma já aponta: se a
/// animação já chega lá, nada se soma.
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Tilt {
    now: f32,
    /// O que faltava no quadro anterior, e com que velocidade isso muda.
    last: Option<f32>,
    pace: f32,
}

impl Tilt {
    /// Um quadro. `lacks` = quanto falta para cima ou para o lado, em radianos, medido antes de mexer; `None` = não está mirando.
    pub fn step(&mut self, lacks: Option<f32>, seconds: f32) -> f32 {
        let lacks = lacks.filter(|a| a.is_finite());
        let to = lacks.unwrap_or(0.0).clamp(-MOST, MOST);
        let pace = match (self.last, lacks) {
            (Some(last), Some(now)) if seconds > 0.0 => (now - last).abs() / seconds,
            _ => 0.0,
        };
        let pace = if pace < JUMP { pace } else { 0.0 };
        self.pace += (pace - self.pace) * (seconds / TRUST_S).clamp(0.0, 1.0);
        self.last = lacks;
        let settle = SETTLE_S / (1.0 + self.pace / EASY);
        self.now += (to - self.now) * (seconds / settle).clamp(0.0, 1.0);
        if self.now.abs() < 1e-3 {
            self.now = 0.0;
        }
        self.now
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::hand::tests::rest;
    use crate::limb::model;

    #[test]
    fn a_hand_goes_to_another_skeleton_and_comes_back() {
        for right in [false, true] {
            let (rest, parents, digits) = rest(right);
            let hand = Hand::find(&rest, &parents, 1, &digits, right).unwrap();
            let palm = Vec3::new(0.08, -0.02, 0.0);
            let at = |i: usize| model(&rest, &[-1; 32], i).unwrap();
            let bone = at(1);
            let sent = shown(&hand, bone, palm);
            let back = wrist(&hand, sent, palm);
            assert!(back.position.distance(bone.position) < 1e-4);
            let v = Vec3::new(0.2, -0.5, 0.7);
            let apart = back.rotation.rotate(v) - bone.rotation.rotate(v);
            assert!(apart.length() < 1e-4);
            // −Z vai do pulso ao nó do médio, e +Y para o lado do indicador.
            let knuckle = |f: usize| at(digits[3 + 4 * f + 1]).position;
            let ahead = (knuckle(1) - bone.position).normalized().unwrap();
            assert!(sent.rotation.rotate(Vec3::FORWARD).distance(ahead) < 1e-3);
            let side = knuckle(0) - knuckle(3);
            assert!(sent.rotation.rotate(Vec3::UP).dot(side) > 0.05);
        }
    }

    #[test]
    fn the_trunk_leans_only_for_what_the_animation_lacks() {
        let mut t = Tilt::default();
        assert_eq!(t.step(Some(0.0), 0.016), 0.0);
        let first = t.step(Some(0.5), 0.016);
        assert!(first > 0.0 && first < 0.2, "aos poucos: {first}");
        (0..60).for_each(|_| _ = t.step(Some(0.5), 0.016));
        assert!((t.now - 0.5).abs() < 0.01);
        assert!(t.step(Some(9.0), 1.0) <= MOST, "ninguém se dobra ao meio");
        (0..80).for_each(|_| _ = t.step(None, 0.016));
        assert_eq!(t.now, 0.0, "baixou a arma");
    }

    #[test]
    fn a_turning_aim_is_not_left_behind_and_a_jump_is_still_slow() {
        let mut t = Tilt::default();
        let (mut to, mut worst) = (0.0, 0.0f32);
        for i in 0..45 {
            to += 1.5 / 60.0;
            let now = t.step(Some(to), 1.0 / 60.0);
            worst = worst.max(if i > 20 { to - now } else { 0.0 });
        }
        // Só com o tempo de sempre ficaria 0,16 atrás.
        assert!(worst < 0.06, "ficou {worst} atrás");
        // Outra arma na mão: vai aos poucos.
        let mut t = Tilt::default();
        (0..60).for_each(|_| _ = t.step(Some(0.0), 0.016));
        let mut before = 0.0;
        for _ in 0..40 {
            let now = t.step(Some(0.6), 0.016);
            assert!(now - before < 0.1, "estalo de {}", now - before);
            before = now;
        }
        // O tremor de quem está parado não passa mais do que antes.
        let mut t = Tilt::default();
        let shake = |i: i32| 0.2 + if i % 2 == 0 { 0.001 } else { -0.001 };
        (0..60).for_each(|i| _ = t.step(Some(shake(i)), 0.016));
        let apart = (t.step(Some(shake(0)), 0.016) - t.step(Some(shake(1)), 0.016)).abs();
        assert!(apart < 0.001, "tremor de {apart}");
    }
}
