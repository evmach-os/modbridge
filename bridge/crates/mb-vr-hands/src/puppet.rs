//! O corpo de um amigo que joga em VR, por cima da animação do jogo daqui: o corpo fica embaixo dos olhos dele, abaixa com ele, o pescoço e a
//! cabeça dividem o giro, e os braços vão até as mãos. As pernas continuam as da animação, porque o headset não as vê.
//!
//! O jogo só diz onde está cada osso e aplica o giro ([`Skeleton`]). Y é para cima; a frente do corpo é +Z, e a de quem olha, −Z.

use std::f32::consts::PI;

use mb_vr::math::{Pose, Quat, Vec3};

use crate::fingers::Shape;
use crate::friend::wrist;
use crate::hand::Hand;
use crate::limb::{Bone, Limb, between, hanging, mix, model, reach, step_to};
use crate::mirror;

/// Os olhos ficam à frente da junta da cabeça; e até onde o corpo sai do lugar para ficar embaixo deles.
const EYES_M: f32 = 0.09;
const MOST_M: f32 = 0.6;
/// Quem é um pouco mais baixo que o personagem não anda de joelhos dobrados; e o mais que o corpo desce.
const SAME_M: f32 = 0.1;
const DOWN_M: f32 = 0.9;
/// Quanto do giro da cabeça é do pescoço.
const NECK_PART: f32 = 0.4;
/// Um joelho quase reto não diz para que lado dobra: aí vale a frente do corpo.
const AHEAD: f32 = 0.05;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum Part {
    Neck,
    Head,
    Chest,
    /// O osso de que o peito sai.
    Waist,
    Thigh(usize),
    Shin(usize),
    Foot(usize),
}

/// O esqueleto do amigo no jogo, neste quadro, no mundo.
pub trait Skeleton {
    fn at(&self, part: Part) -> Pose;
    /// Gira um osso no mundo, sem mudar o lugar dele no de cima. O que sai dele vai junto.
    fn turn(&mut self, part: Part, to: Quat);
    /// Leva o corpo inteiro.
    fn shift(&mut self, by: Vec3);
}

/// O espaço do corpo na rede: a partir dos pés, com −Z para a frente. `heading` = o da raiz, cuja frente é +Z.
pub fn space(feet: Vec3, heading: f32) -> Pose {
    Pose::new(feet, Quat::from_yaw(heading + PI))
}

/// Um lugar do mundo no espaço do corpo, como vai na rede.
pub fn pack(space: Pose, p: Pose) -> ([f32; 3], [f32; 4]) {
    let Pose {
        position: p,
        rotation: q,
    } = space.inverse() * p;
    ([p.x, p.y, p.z], [q.x, q.y, q.z, q.w])
}

/// O contrário de [`pack`].
pub fn unpack(space: Pose, [x, y, z]: [f32; 3], [i, j, k, w]: [f32; 4]) -> Pose {
    space * Pose::new(Vec3::new(x, y, z), Quat::new(i, j, k, w).normalized())
}

/// Gira um osso no mundo, por cima de como ele está.
fn add(s: &mut impl Skeleton, part: Part, by: Quat) {
    let now = s.at(part).rotation;
    s.turn(part, (by * now).normalized());
}

/// O corpo embaixo dos olhos dele, e a cabeça para onde ele olha. `ahead` = o giro da cabeça de quem olha para a frente, no repouso, contado do
/// corpo. `weight` 0 = como a animação o deixou.
pub fn head(s: &mut impl Skeleton, eyes: Pose, ahead: Quat, weight: f32) {
    under(s, eyes, weight);
    let to = (eyes.rotation * Quat::from_yaw(PI) * ahead).normalized();
    let part = (to * s.at(Part::Head).rotation.conjugate()).normalized();
    add(s, Part::Neck, mix(Quat::IDENTITY, part, NECK_PART * weight));
    let now = s.at(Part::Head).rotation;
    s.turn(Part::Head, mix(now, to, weight).normalized());
}

/// Em VR a pessoa anda pela sala e se abaixa sem o jogo saber.
fn under(s: &mut impl Skeleton, eyes: Pose, weight: f32) {
    let heading = Quat::from_yaw(eyes.rotation.heading());
    let by = eyes.position - heading.rotate(Vec3::FORWARD) * EYES_M;
    let by = by - s.at(Part::Head).position;
    let flat = Vec3::new(by.x, 0.0, by.z);
    let flat = flat * (weight * (MOST_M / flat.length().max(MOST_M)));
    // Se a animação já abaixou, só o que falta. Subir, nunca: os pés sairiam do chão.
    let down = missing(-by.y) * weight;
    if !(flat.is_finite() && down.is_finite()) {
        return;
    }
    s.shift(flat);
    kneel(s, down, heading.rotate(Vec3::FORWARD));
}

/// Quanto o corpo tem de descer para quem está `below` metros abaixo dos olhos dele.
pub fn missing(below: f32) -> f32 {
    (below - SAME_M).clamp(0.0, DOWN_M)
}

/// O corpo desce `down` metros dobrando os joelhos para `ahead`, com os pés onde estão. Serve ao amigo e a quem joga aqui: sem isto, os olhos
/// de quem se abaixa chegam ao peito do próprio personagem, e ao que está preso nele.
pub fn kneel(s: &mut impl Skeleton, down: f32, ahead: Vec3) {
    if !(down.is_finite() && down > 0.0) {
        return;
    }
    let feet = [0, 1].map(|side| s.at(Part::Foot(side)));
    s.shift(-Vec3::UP * down);
    for (side, foot) in feet.into_iter().enumerate() {
        stand(s, side, foot, ahead);
    }
}

/// O pé volta para onde estava, e o joelho dobra para o lado em que já dobrava.
fn stand(s: &mut impl Skeleton, side: usize, foot: Pose, ahead: Vec3) {
    let parts = [Part::Thigh(side), Part::Shin(side), Part::Foot(side)];
    let [hip, knee, ankle] = parts.map(|p| s.at(p));
    let line = (ankle.position - hip.position).normalized();
    let line = line.unwrap_or(-Vec3::UP);
    let bent = knee.position - hip.position;
    let pole = bent - line * bent.dot(line) + ahead * AHEAD;
    let local = |p: Pose| Bone {
        position: [p.position.x, p.position.y, p.position.z, 1.0],
        rotation: [p.rotation.x, p.rotation.y, p.rotation.z, p.rotation.w],
        scale: [1.0; 4],
    };
    let mut bones = [
        local(hip),
        local(hip.inverse() * knee),
        local(knee.inverse() * ankle),
    ];
    const PARENTS: [i16; 3] = [-1, 0, 1];
    if step_to(&mut bones, &PARENTS, [0, 1, 2], foot, pole).is_none() {
        return;
    }
    for (i, part) in parts.into_iter().enumerate() {
        if let Some(to) = model(&bones, &PARENTS, i) {
            s.turn(part, to.rotation);
        }
    }
}

/// Para onde algo aponta: o giro em volta de Y a partir de +Z, e a altura, em radianos. `None` = quase a prumo, sem giro que se leia.
pub fn aim(ahead: Vec3) -> Option<[f32; 2]> {
    let ahead = ahead.normalized()?;
    let flat = ahead.x.hypot(ahead.z);
    (flat > 0.1).then(|| [ahead.x.atan2(ahead.z), ahead.y.atan2(flat)])
}

/// O contrário de [`aim`].
fn toward([side, up]: [f32; 2]) -> Vec3 {
    Vec3::new(side.sin() * up.cos(), up.sin(), side.cos() * up.cos())
}

/// A volta mais curta, em radianos.
pub fn around(angle: f32) -> f32 {
    (angle + PI).rem_euclid(2.0 * PI) - PI
}

/// O tronco leva o que aponta para `now` ([`aim`]) mais `side` para o lado e `up` para cima, metade em cada osso.
pub fn lean(s: &mut impl Skeleton, now: [f32; 2], [side, up]: [f32; 2]) {
    let to = [now[0] + side, (now[1] + up).clamp(-1.5, 1.5)];
    let turn = between(toward(now), toward(to));
    if !(turn.x + turn.y + turn.z + turn.w).is_finite() {
        return;
    }
    let half = mix(Quat::IDENTITY, turn, 0.5);
    add(s, Part::Waist, half);
    add(s, Part::Chest, half);
}

/// Um giro em três números: o eixo vezes o ângulo, em radianos.
pub fn axis(turn: Quat) -> [f32; 3] {
    let q = turn.normalized();
    let q = if q.w < 0.0 {
        [-q.x, -q.y, -q.z, -q.w]
    } else {
        [q.x, q.y, q.z, q.w]
    };
    let long = (q[0] * q[0] + q[1] * q[1] + q[2] * q[2]).sqrt();
    let by = if long > 1e-6 {
        2.0 * long.atan2(q[3]) / long
    } else {
        2.0
    };
    [q[0] * by, q[1] * by, q[2] * by]
}

/// O contrário de [`axis`].
pub fn turned([x, y, z]: [f32; 3]) -> Quat {
    let axis = Vec3::new(x, y, z);
    match axis.normalized() {
        Some(way) => Quat::from_axis_angle(way, axis.length()),
        None => Quat::IDENTITY,
    }
}

/// A mão vai ao lugar em que segura uma coisa, `weight` do caminho entre a animação e ele, só com o braço: o ombro não se mexe. `None` = o
/// esqueleto não é o esperado.
pub fn hold(
    bones: &mut [Bone],
    parents: &[i16],
    arm: [usize; 3],
    at: Pose,
    weight: f32,
) -> Option<()> {
    let now = model(bones, parents, arm[2])?;
    let to = Pose::new(
        now.position + (at.position - now.position) * weight,
        mix(now.rotation, at.rotation, weight),
    );
    reach(bones, parents, arm, to).map(|_| ())
}

/// A mão que ele mostrou: a palma, no mundo ([`crate::friend::shown`]), quanto fecham o polegar, o indicador e os outros, e quanto vale por
/// cima da animação.
#[derive(Clone, Copy, Debug)]
pub struct Seen {
    pub palm: Pose,
    pub fingers: [f32; 3],
    pub weight: f32,
}

/// Os dois braços de um esqueleto: o esquerdo e o direito, com as juntas de cada um na mesma ordem a partir da clavícula.
pub struct Arms<'a> {
    pub parents: &'a [i16],
    pub first: [usize; 2],
    /// Quantas juntas tem cada braço.
    pub each: usize,
    pub hands: &'a [Hand; 2],
    /// Do pulso à palma, nos eixos do osso.
    pub palms: [Vec3; 2],
    /// As mãos mais perto que isto uma da outra seguram a mesma coisa, em metros.
    pub held_m: f32,
}

impl Arms<'_> {
    /// Leva os braços até as mãos dele. `armed` = o lado que tem algo na mão: os dedos dela são os da animação, que a seguram. `bones` são no
    /// mundo, a partir da primeira junta. `None` = o esqueleto não é o esperado.
    pub fn reach(
        &self,
        bones: &mut [Bone],
        seen: [Option<Seen>; 2],
        armed: Option<usize>,
    ) -> Option<()> {
        let limbs = (self.first).map(|a| Limb::new(bones, [a + 1, a + 2, a + 3], Some(a)));
        let [left, right] = (self.first).map(|a| model(bones, self.parents, a + 1));
        let (left, right) = (left?.position, right?.position);
        let poles = [
            hanging(left, right, Vec3::UP, false),
            hanging(right, left, Vec3::UP, true),
        ];
        let near = seen[0].zip(seen[1]);
        let near =
            near.is_some_and(|(l, r)| l.palm.position.distance(r.palm.position) < self.held_m);
        for side in [0, 1] {
            let Some(hand) = seen[side] else { continue };
            let to = wrist(&self.hands[side], hand.palm, self.palms[side]);
            let reached = limbs[side].follow(bones, self.parents, to, poles[side], hand.weight);
            let holds = armed.is_some_and(|armed| side == armed || near);
            if reached.is_some() && !holds {
                let [thumb, index, rest] = hand.fingers;
                let shape = Shape {
                    thumb,
                    index,
                    rest,
                    ..Shape::default()
                };
                self.hands[side].close(bones, &shape, hand.weight);
            }
        }
        Some(())
    }

    /// Ele é canhoto, e o jogo só sabe segurar com a direita: cada braço passa a fazer o que o outro fazia. `held` = o que está na mão direita,
    /// no mundo; devolve o lugar dele a partir da esquerda.
    pub fn swap(&self, bones: &mut [Bone], held: Option<Pose>) -> Option<Pose> {
        let right = self.hand(bones, 1);
        let kept = held.zip(right);
        let kept = kept.map(|(held, right)| mirror::pose(right.inverse() * held));
        mirror::swap(bones, self.first, self.each);
        kept
    }

    /// O pulso deste lado, no mundo.
    pub fn hand(&self, bones: &[Bone], side: usize) -> Option<Pose> {
        model(bones, self.parents, self.first[side] + 3)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::HashMap;

    const FRONT: Vec3 = Vec3 {
        x: 0.0,
        y: 0.0,
        z: 1.0,
    };

    /// Pés no chão, quadril a 1 m, cabeça a 1,6 m, e o joelho um pouco à frente.
    struct Doll {
        at: Vec3,
        turns: HashMap<Part, Quat>,
    }

    impl Doll {
        fn new() -> Self {
            Self {
                at: Vec3::ZERO,
                turns: HashMap::new(),
            }
        }

        fn parent(part: Part) -> (Option<Part>, Vec3) {
            let x = |side| if side == 0 { 0.1 } else { -0.1 };
            match part {
                Part::Waist => (None, Vec3::new(0.0, 1.1, 0.0)),
                Part::Chest => (Some(Part::Waist), Vec3::new(0.0, 0.2, 0.0)),
                Part::Neck => (Some(Part::Chest), Vec3::new(0.0, 0.2, 0.0)),
                Part::Head => (Some(Part::Neck), Vec3::new(0.0, 0.1, 0.0)),
                Part::Thigh(s) => (None, Vec3::new(x(s), 1.0, 0.0)),
                Part::Shin(s) => (Some(Part::Thigh(s)), Vec3::new(0.0, -0.48, 0.02)),
                Part::Foot(s) => (Some(Part::Shin(s)), Vec3::new(0.0, -0.46, -0.02)),
            }
        }
    }

    impl Skeleton for Doll {
        fn at(&self, part: Part) -> Pose {
            let (up, off) = Self::parent(part);
            let up = up.map_or(Pose::new(self.at, Quat::IDENTITY), |up| self.at(up));
            let turn = self.turns.get(&part).copied().unwrap_or(Quat::IDENTITY);
            up * Pose::new(off, turn)
        }
        fn turn(&mut self, part: Part, to: Quat) {
            let up = Self::parent(part).0;
            let up = up.map_or(Quat::IDENTITY, |up| self.at(up).rotation);
            self.turns.insert(part, (up.conjugate() * to).normalized());
        }
        fn shift(&mut self, by: Vec3) {
            self.at = self.at + by;
        }
    }

    #[test]
    fn the_trunk_takes_the_barrel_to_where_the_other_one_points() {
        for (to_side, to_up) in [(0.3, -0.2), (-0.25, 0.4), (0.0, 0.5), (0.4, 0.0)] {
            let mut d = Doll::new();
            // O cano, preso ao peito, já aponta um pouco para o lado e para baixo.
            let barrel = |d: &Doll| aim(d.at(Part::Chest).rotation.rotate(toward([0.1, -0.3])));
            let now = barrel(&d).unwrap();
            lean(&mut d, now, [around(to_side - now[0]), to_up - now[1]]);
            let [side, up] = barrel(&d).unwrap();
            assert!((side - to_side).abs() < 1e-3 && (up - to_up).abs() < 1e-3);
        }
        assert!(aim(Vec3::UP).is_none() && aim(Vec3::ZERO).is_none());
        assert!((around(6.0) - (6.0 - 2.0 * PI)).abs() < 1e-5);
    }

    /// O braço esquerdo que a animação deixou no ar vai à arma, e a volta é aos poucos.
    #[test]
    fn a_hand_goes_to_the_thing_it_holds() {
        let bone = |p: [f32; 3], angle: f32| {
            let q = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), angle);
            Bone {
                position: [p[0], p[1], p[2], 1.0],
                rotation: [q.x, q.y, q.z, q.w],
                scale: [1.0; 4],
            }
        };
        let rest = [
            bone([0.0, 1.4, 0.0], 0.0),
            bone([0.15, 0.0, 0.0], 0.3),
            bone([0.0, -0.29, 0.0], -0.5),
            bone([0.0, -0.27, 0.0], 0.0),
        ];
        let (parents, arm) = ([-1, 0, 1, 2], [1, 2, 3]);
        let to = Pose::new(Vec3::new(0.0, 1.25, 0.35), Quat::from_yaw(0.8));
        let was = model(&rest, &parents, 3).unwrap();
        for (weight, left) in [(0.0, 1.0), (0.5, 0.5), (1.0, 0.0)] {
            let mut bones = rest;
            hold(&mut bones, &parents, arm, to, weight).unwrap();
            let now = model(&bones, &parents, 3).unwrap();
            let (far, all) = (
                now.position.distance(to.position),
                was.position.distance(to.position),
            );
            assert!((far - all * left).abs() < 2e-3, "{weight}: {far} de {all}");
            assert_eq!(bones[0].rotation, rest[0].rotation, "o ombro não se mexe");
        }
    }

    /// Os olhos de quem olha para a frente do corpo (+Z).
    fn eyes(x: f32, y: f32, z: f32) -> Pose {
        Pose::new(Vec3::new(x, y, z + EYES_M), Quat::from_yaw(PI))
    }

    fn bend(d: &Doll) -> f32 {
        let [a, b, c] = [Part::Thigh(0), Part::Shin(0), Part::Foot(0)].map(|p| d.at(p).position);
        (a - b)
            .normalized()
            .unwrap()
            .dot((c - b).normalized().unwrap())
            .acos()
            .to_degrees()
    }

    #[test]
    fn crouching_bends_the_knees_ahead_and_keeps_the_feet() {
        let mut d = Doll::new();
        let feet = [0, 1].map(|s| d.at(Part::Foot(s)).position);
        head(&mut d, eyes(0.0, 1.1, 0.0), Quat::IDENTITY, 1.0);
        assert!(
            (d.at(Part::Head).position.y - 1.2).abs() < 1e-3,
            "desceu 40 cm"
        );
        for (s, was) in feet.into_iter().enumerate() {
            assert!(d.at(Part::Foot(s)).position.distance(was) < 0.01);
            assert!(
                d.at(Part::Shin(s)).position.z > 0.2,
                "o joelho vai à frente"
            );
        }
        assert!(bend(&d) < 130.0, "{}", bend(&d));
    }

    #[test]
    fn the_own_body_goes_down_with_the_eyes() {
        assert_eq!(
            (missing(0.05), missing(-0.4), missing(9.0)),
            (0.0, 0.0, DOWN_M)
        );
        let mut d = Doll::new();
        let was = [Part::Chest, Part::Foot(0)].map(|p| d.at(p).position);
        kneel(&mut d, missing(0.4), FRONT);
        let now = [Part::Chest, Part::Foot(0)].map(|p| d.at(p).position);
        assert!((was[0].y - now[0].y - 0.3).abs() < 1e-3, "o peito desce");
        assert!(was[1].distance(now[1]) < 0.01, "o pé fica");
        kneel(&mut d, f32::NAN, FRONT);
        assert!(d.at(Part::Chest).position.is_finite());
    }

    #[test]
    fn who_only_walks_in_the_room_keeps_the_legs() {
        let mut d = Doll::new();
        let was = bend(&d);
        // Oito centímetros mais baixo que o personagem, a 30 cm do lugar.
        head(&mut d, eyes(0.3, 1.52, 0.0), Quat::IDENTITY, 1.0);
        assert!((bend(&d) - was).abs() < 1e-3);
        assert!((d.at.x - 0.3).abs() < 1e-3 && d.at.y == 0.0);
        // Mais alto: os pés não saem do chão. Longe demais: o corpo não vai junto.
        let mut d = Doll::new();
        head(&mut d, eyes(5.0, 2.4, 0.0), Quat::IDENTITY, 1.0);
        assert!(d.at.y == 0.0 && (d.at.x - MOST_M).abs() < 1e-3);
    }

    #[test]
    fn standing_up_is_gradual() {
        let height = |y| {
            let mut d = Doll::new();
            head(&mut d, eyes(0.0, y, 0.0), Quat::IDENTITY, 1.0);
            (d.at(Part::Head).position.y, d.at(Part::Shin(0)).position)
        };
        let mut last = height(1.0);
        for i in 1..=120 {
            let now = height(1.0 + i as f32 * 0.005);
            assert!((now.0 - last.0).abs() < 0.006);
            assert!(now.1.distance(last.1) < 0.04, "o joelho não pula: {i}");
            last = now;
        }
    }

    #[test]
    fn the_neck_and_the_head_share_the_turn() {
        let mut d = Doll::new();
        let side = Quat::from_yaw(PI + 1.0);
        let to = Pose::new(eyes(0.0, 1.6, 0.0).position, side);
        head(&mut d, to, Quat::IDENTITY, 1.0);
        let yaw = |q: Quat| q.rotate(FRONT).x.atan2(q.rotate(FRONT).z);
        assert!((yaw(d.at(Part::Head).rotation) - 1.0).abs() < 1e-3);
        assert!((yaw(d.at(Part::Neck).rotation) - NECK_PART).abs() < 0.02);
        let mut d = Doll::new();
        head(&mut d, to, Quat::IDENTITY, 0.0);
        assert!(yaw(d.at(Part::Head).rotation).abs() < 1e-3 && d.at == Vec3::ZERO);
        // O que não é número não estraga o corpo.
        head(&mut d, eyes(f32::NAN, 1.0, 0.0), Quat::IDENTITY, 1.0);
        assert_eq!(d.at, Vec3::ZERO);
    }

    #[test]
    fn a_place_crosses_the_network_and_comes_back() {
        let space = space(Vec3::new(5.0, 2.0, -3.0), 0.7);
        let p = Pose::new(Vec3::new(4.4, 3.3, -3.2), Quat::from_yaw(1.4));
        let (at, turn) = pack(space, p);
        let back = unpack(space, at, turn);
        assert!(back.position.distance(p.position) < 1e-4);
        assert!(
            back.rotation
                .rotate(FRONT)
                .distance(p.rotation.rotate(FRONT))
                < 1e-4
        );
    }
}
