//! A mão desenhada: para onde ela aponta, quanto cada dedo dobra e onde fica a ponta do indicador.
//!
//! Nada aqui depende dos eixos que o jogo escolheu para cada osso: a pose de repouso do próprio esqueleto (braços abertos,
//! dedos esticados) diz onde estão a palma e os nós dos dedos, e dela saem os eixos.

use mb_vr::math::{Pose, Quat, Vec3};

use crate::fingers::Shape;
use crate::limb::{Bone, between, mix, quat};
use crate::skeleton::FINGERS as DIGITS;

/// Indicador, médio, anelar e mínimo.
const FINGERS: usize = 4;
/// Nó, meio e ponta.
const JOINTS: usize = 3;

/// Graus de cada junta, com o dedo reto e fechado na palma.
const OPEN: [f32; JOINTS] = [2.0, 4.0, 3.0];
const CLOSED: [f32; JOINTS] = [72.0, 98.0, 62.0];
/// Quanto do leque do repouso some.
const GATHER: f32 = 0.6;
/// O indicador que encontra o polegar.
const PINCH: [f32; JOINTS] = [46.0, 50.0, 24.0];
/// Na mão relaxada, os dedos fecham um pouco mais do indicador para o mínimo.
const RELAX: [f32; FINGERS] = [1.0, 1.15, 1.4, 1.65];
/// Quanto o indicador da mão da arma dobra com o gatilho todo apertado, em radianos por junta.
const PULL: f32 = 0.16;
/// Da última junta à ponta, em relação ao osso do meio.
const TIP: f32 = 0.9;

/// O mínimo que um dedo dobra em volta de uma arma longa, em graus por junta.
const HUG: [f32; JOINTS] = [24.0, 42.0, 28.0];

/// O polegar, osso a osso, em (frente, lado do polegar, lado da palma).
type Thumb = [[f32; 3]; JOINTS];
/// Em cima de um botão, com a mão aberta.
const THUMB_DOWN: Thumb = [[0.70, 0.30, 0.62], [0.90, 0.0, 0.42], [0.95, -0.18, 0.22]];
/// Por cima dos dedos fechados.
const THUMB_FIST: Thumb = [[0.62, 0.22, 0.75], [0.80, -0.25, 0.55], [0.50, -0.84, 0.20]];
/// Quanto o polegar vai para o lado, conforme o lugar em que encosta.
const THUMB_SIDE: f32 = 0.18;

/// O que não muda numa mão do esqueleto.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Hand {
    /// Dos eixos da mão (direita, frente, polegar para cima) aos do osso do pulso.
    frame: Quat,
    /// Lado da palma, no eixo "direita": -1 na mão direita, 1 na esquerda.
    palm: f32,
    /// Os ossos dentro da palma: voltam ao repouso.
    inner: [(usize, Quat); FINGERS],
    /// Onde fica o do indicador, a partir do pulso.
    inner_at: Vec3,
    fingers: [[Joint; JOINTS]; FINGERS],
    thumb: [Joint; JOINTS],
}

#[derive(Debug, Clone, Copy, PartialEq, Default)]
struct Joint {
    bone: usize,
    rest: Quat,
    /// Eixo em que o dedo fecha, nos eixos do osso.
    axis: Vec3,
    /// Quanto ele já está dobrado no repouso, em radianos.
    bent: f32,
    /// Para onde o osso vai e até onde, nos eixos dele.
    way: Vec3,
    at: Vec3,
    /// O repouso do jogo tem os dedos em leque: o giro que os aproxima.
    gather: Quat,
}

impl Hand {
    /// `rest` é a pose de repouso do esqueleto, cada osso contado a partir do corpo.
    pub fn find(
        rest: &[Bone],
        parents: &[i16],
        wrist: usize,
        digits: &[usize; DIGITS],
        right: bool,
    ) -> Option<Self> {
        let at = |i: usize| {
            let b = rest.get(i)?;
            let q = quat(b.rotation);
            let length = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
            let p = position(b);
            (p.is_finite() && (0.9..1.1).contains(&length)).then(|| Pose::new(p, q.normalized()))
        };
        let local = |i: usize| {
            let parent = usize::try_from(*parents.get(i)?).ok()?;
            Some(at(parent)?.inverse() * at(i)?)
        };
        let wrist = at(wrist)?;
        // `digits`: 3 do polegar, e 4 de cada dedo: dentro da palma, nó, meio e ponta.
        let finger = |f: usize| -> [usize; 4] { std::array::from_fn(|j| digits[3 + 4 * f + j]) };
        let knuckle = |f: usize| Some(at(finger(f)[1])?.position);
        let front = (knuckle(1)? - wrist.position).normalized()?;
        let side = knuckle(0)? - knuckle(3)?;
        let up = (side - front * side.dot(front)).normalized()?;
        let palm = if right { -1.0 } else { 1.0 };
        let toward_palm = front.cross(up) * palm;

        let joint = |bone: usize, next: Option<usize>, before: Vec3, way: Option<Vec3>| {
            let pose = at(bone)?;
            let ahead = match next {
                Some(next) => at(next)?.position - pose.position,
                None => way?,
            };
            let d = ahead.normalized()?;
            let axis = d.cross(toward_palm).normalized()?;
            let back = pose.rotation.conjugate();
            let from = local(bone)?;
            Some((
                Joint {
                    bone,
                    rest: from.rotation.normalized(),
                    axis: back.rotate(axis),
                    bent: before.cross(d).dot(axis).atan2(before.dot(d)),
                    way: back.rotate(ahead),
                    at: from.position,
                    gather: Quat::IDENTITY,
                },
                ahead,
            ))
        };
        let chain = |bones: [usize; JOINTS], start: Vec3| -> Option<[Joint; JOINTS]> {
            let (a, ahead) = joint(bones[0], Some(bones[1]), start, None)?;
            let (b, middle) = joint(bones[1], Some(bones[2]), ahead.normalized()?, None)?;
            let (c, _) = joint(bones[2], None, middle.normalized()?, Some(middle * TIP))?;
            Some([a, b, c])
        };
        let mut fingers = [[Joint::default(); JOINTS]; FINGERS];
        let mut inner = [(0, Quat::IDENTITY); FINGERS];
        for f in 0..FINGERS {
            let [palm_bone, a, b, c] = finger(f);
            inner[f] = (palm_bone, local(palm_bone)?.rotation.normalized());
            let mut joints = chain([a, b, c], front)?;
            let way = at(b)?.position - at(a)?.position;
            let fan = front.cross(way).dot(toward_palm).atan2(way.dot(front));
            let axis = at(a)?.rotation.conjugate().rotate(toward_palm);
            joints[0].gather = Quat::from_axis_angle(axis, -fan * GATHER);
            fingers[f] = joints;
        }
        Some(Self {
            frame: (wrist.rotation.conjugate() * basis(front, up)?).normalized(),
            palm,
            inner,
            inner_at: local(digits[3])?.position,
            fingers,
            thumb: chain([digits[0], digits[1], digits[2]], front)?,
        })
    }

    /// O giro do osso do pulso para a mão ficar em `turn` (eixos: direita, frente, polegar para cima).
    pub fn wrist(&self, turn: Quat) -> Quat {
        (turn * self.frame.conjugate()).normalized()
    }

    /// O contrário de [`Self::wrist`]: como está a mão cujo osso do pulso está em `wrist`.
    pub fn turn(&self, wrist: Quat) -> Quat {
        (wrist * self.frame).normalized()
    }

    /// Lado da palma: -1 = à esquerda da mão.
    pub fn palm(&self) -> f32 {
        self.palm
    }

    /// Fecha os dedos. `weight`: 0 = como a animação os deixou, 1 = como `shape`.
    pub fn close(&self, bones: &mut [Bone], shape: &Shape, weight: f32) {
        for (bone, rest) in self.inner {
            blend(&mut bones[bone], rest, weight);
        }
        for (f, finger) in self.fingers.iter().enumerate() {
            let amount = match f {
                0 => shape.index,
                1 => shape.rest * (1.0 - shape.middle_out),
                _ => shape.rest,
            };
            let pinch = if f == 0 { shape.pinch } else { 0.0 };
            for (joint, turn) in finger.iter().zip(bends(f, amount, pinch)) {
                blend(&mut bones[joint.bone], joint.turned(turn), weight);
            }
        }
        for (joint, turn) in self.thumb.iter().zip(self.thumb_turns(shape)) {
            blend(&mut bones[joint.bone], turn, weight);
        }
    }

    /// Só o indicador da mão da arma: fora do gatilho estica ao lado dele; apertando, dobra um pouco mais que a animação.
    pub fn trigger(&self, bones: &mut [Bone], shape: &Shape, weight: f32) {
        self.on_trigger(bones, shape, weight, None);
    }

    /// O mesmo, com a frente da arma nos eixos do osso do pulso: fora do gatilho o dedo fica ao longo dela, mesmo quando a mão a segura
    /// atravessada.
    pub fn trigger_along(&self, bones: &mut [Bone], shape: &Shape, gun: Vec3) {
        self.on_trigger(bones, shape, 1.0, Some(gun));
    }

    fn on_trigger(&self, bones: &mut [Bone], shape: &Shape, weight: f32, gun: Option<Vec3>) {
        let (off, pull) = shape.on_trigger();
        let base = quat(bones[self.inner[0].0].rotation);
        for (j, (joint, turn)) in self.fingers[0].iter().zip(bends(0, 0.0, 0.0)).enumerate() {
            let more = Quat::from_axis_angle(joint.axis, PULL * pull);
            let there = quat(bones[joint.bone].rotation) * more;
            blend(&mut bones[joint.bone], there, weight);
            let mut out = joint.turned(turn);
            if let (0, Some(gun)) = (j, gun) {
                let now = (base * out).rotate(joint.way).normalized();
                let ways = now.zip(gun.normalized());
                let to = ways.map_or(Quat::IDENTITY, |(now, gun)| between(now, gun));
                out = (base.conjugate() * to * base * out).normalized();
            }
            blend(&mut bones[joint.bone], out, weight * off);
        }
    }

    /// A mão que apoia uma arma longa: um dedo que a animação deixou esticado dobra como o vizinho, e nenhum fica solto no ar. Os que já
    /// abraçam a arma não mudam.
    pub fn hug(&self, bones: &mut [Bone]) {
        let bent = |bones: &[Bone], f: usize| {
            self.fingers[f].map(|j| j.degrees(quat(bones[j.bone].rotation)))
        };
        let all: f32 = HUG.iter().sum();
        for (f, finger) in self.fingers.iter().enumerate() {
            if bent(bones, f).iter().sum::<f32>() >= all {
                continue;
            }
            let beside = bent(bones, if f == 0 { 1 } else { f - 1 });
            for (j, joint) in finger.iter().enumerate() {
                let turn = beside[j].clamp(HUG[j], CLOSED[j]);
                blend(&mut bones[joint.bone], joint.turned(turn), 1.0);
            }
        }
    }

    /// A ponta do indicador, a partir do osso da última junta.
    pub fn index_tip(&self) -> (usize, Vec3) {
        let last = self.fingers[0][JOINTS - 1];
        (last.bone, last.way)
    }

    /// Dos eixos (frente, polegar, palma) aos do osso do pulso.
    fn toward(&self, [front, up, palm]: [f32; 3]) -> Vec3 {
        self.frame
            .rotate(Vec3::new(palm * self.palm, front, up))
            .normalized()
            .unwrap_or(Vec3::ZERO)
    }

    /// O giro de cada osso do polegar.
    fn thumb_turns(&self, shape: &Shape) -> [Quat; JOINTS] {
        let mut out = [Quat::IDENTITY; JOINTS];
        // O osso anterior, a partir do pulso.
        let mut base = Pose::IDENTITY;
        // No punho o polegar passa por cima dos dedos; com o indicador esticado também.
        let over = shape.rest * (1.0 - shape.pinch);
        let meet = self.index_from_wrist(shape);
        for (i, joint) in self.thumb.iter().enumerate() {
            let here = base * Pose::new(joint.at, joint.rest);
            let open = here.rotation.rotate(joint.way).normalized();
            let open = open.unwrap_or(Vec3::ZERO);
            let side = |t: Thumb| {
                let [f, u, p] = t[i];
                self.toward([f, u + THUMB_SIDE * shape.thumb_side, p])
            };
            let down = side(THUMB_DOWN).lerp(side(THUMB_FIST), over);
            let mut to = open.lerp(down, shape.thumb);
            if shape.pinch > 0.0 && i > 0 {
                let to_index = self.meeting(i, here.position, meet);
                to = to.lerp(to_index, shape.pinch);
            }
            let turn = to
                .normalized()
                .map_or(Quat::IDENTITY, |to| between(open, to));
            let new = (turn * here.rotation).normalized();
            out[i] = (base.rotation.conjugate() * new).normalized();
            base = Pose::new(here.position, new);
        }
        out
    }

    /// Para onde o osso `i` do polegar vai para a ponta dele encontrar `goal`.
    fn meeting(&self, i: usize, from: Vec3, goal: Vec3) -> Vec3 {
        let way = goal - from;
        let Some(line) = way.normalized() else {
            return Vec3::ZERO;
        };
        if i == JOINTS - 1 {
            return line;
        }
        let (a, b) = (self.thumb[1].way.length(), self.thumb[2].way.length());
        let far = way.length().clamp((a - b).abs() + 1e-3, (a + b) * 0.999);
        let along = (a * a - b * b + far * far) / (2.0 * far);
        let out = (a * a - along * along).max(0.0).sqrt();
        // A junta do polegar salta para fora da mão.
        let away = self.toward([0.2, 0.6, 0.6]);
        let away = (away - line * away.dot(line)).normalized();
        line * along + away.unwrap_or(Vec3::ZERO) * out
    }

    /// A polpa do indicador dobrado, a partir do pulso.
    fn index_from_wrist(&self, shape: &Shape) -> Vec3 {
        let (_, inner) = self.inner[0];
        let mut at = Pose::new(self.inner_at, inner);
        for (joint, turn) in self.fingers[0]
            .iter()
            .zip(bends(0, shape.index, shape.pinch))
        {
            at = at * Pose::new(joint.at, joint.turned(turn));
        }
        let last = self.fingers[0][JOINTS - 1];
        at.transform_point(last.way * 0.85)
    }
}

impl Joint {
    /// O osso com a junta dobrada `degrees` ao todo.
    fn turned(&self, degrees: f32) -> Quat {
        self.rest * self.gather * Quat::from_axis_angle(self.axis, degrees.to_radians() - self.bent)
    }

    /// Quantos graus esta junta está dobrada com o osso em `now`: o contrário de [`Self::turned`].
    fn degrees(&self, now: Quat) -> f32 {
        let q = (self.rest * self.gather).conjugate() * now;
        let along = Vec3::new(q.x, q.y, q.z).dot(self.axis);
        let angle = 2.0 * along.atan2(q.w);
        let angle =
            (angle + std::f32::consts::PI).rem_euclid(std::f32::consts::TAU) - std::f32::consts::PI;
        (angle + self.bent).to_degrees()
    }
}

/// Graus de cada junta de um dedo.
fn bends(finger: usize, amount: f32, pinch: f32) -> [f32; JOINTS] {
    let amount = (amount * RELAX[finger]).min(1.0);
    std::array::from_fn(|j| {
        let bend = OPEN[j] + (CLOSED[j] - OPEN[j]) * amount;
        bend + (PINCH[j] - bend) * pinch
    })
}

/// O giro que leva os eixos (direita, frente, cima) a uma mão com esta frente e este "cima".
fn basis(front: Vec3, up: Vec3) -> Option<Quat> {
    let first = between(Vec3::new(0.0, 1.0, 0.0), front);
    let now = first.rotate(Vec3::new(0.0, 0.0, 1.0));
    let angle = now.cross(up).dot(front).atan2(now.dot(up));
    let q = Quat::from_axis_angle(front, angle) * first;
    (q.x + q.y + q.z + q.w).is_finite().then(|| q.normalized())
}

fn blend(bone: &mut Bone, to: Quat, weight: f32) {
    let q = mix(quat(bone.rotation), to, weight);
    bone.rotation = [q.x, q.y, q.z, q.w];
}

fn position(bone: &Bone) -> Vec3 {
    let [x, y, z, _] = bone.position;
    Vec3::new(x, y, z)
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;
    use crate::limb::model;

    /// A mão direita do jogo, em repouso: braço aberto, palma para baixo, polegar para a frente. Só as posições importam;
    /// os giros são quaisquer, para nada depender deles. A esquerda é o espelho.
    pub fn rest(right: bool) -> (Vec<Bone>, Vec<i16>, [usize; DIGITS]) {
        let side = if right { 1.0 } else { -1.0 };
        let wrist = [0.746, -0.058, 1.490];
        let chains: [&[[f32; 3]]; 5] = [
            &[
                [0.766, -0.041, 1.474],
                [0.793, -0.014, 1.460],
                [0.816, 0.009, 1.447],
            ],
            &[
                [0.764, -0.041, 1.489],
                [0.829, -0.034, 1.491],
                [0.868, -0.029, 1.492],
                [0.892, -0.027, 1.493],
            ],
            &[
                [0.765, -0.051, 1.493],
                [0.827, -0.056, 1.496],
                [0.873, -0.060, 1.498],
                [0.900, -0.062, 1.499],
            ],
            &[
                [0.766, -0.063, 1.494],
                [0.821, -0.076, 1.494],
                [0.860, -0.086, 1.494],
                [0.885, -0.092, 1.494],
            ],
            &[
                [0.764, -0.071, 1.489],
                [0.816, -0.096, 1.490],
                [0.841, -0.109, 1.490],
                [0.858, -0.117, 1.490],
            ],
        ];
        let bone = |p: [f32; 3], n: usize| {
            let axis = Vec3::new(0.3, 1.0, n as f32 % 5.0).normalized().unwrap();
            let q = Quat::from_axis_angle(axis, n as f32 * 0.7);
            Bone {
                position: [p[0] * side, p[1], p[2], 1.0],
                rotation: [q.x, q.y, q.z, q.w],
                scale: [1.0; 4],
            }
        };
        let mut bones = vec![bone([0.0; 3], 0), bone(wrist, 1)];
        let mut parents = vec![-1i16, 0];
        let mut digits = [1; DIGITS];
        let mut n = 0;
        for chain in chains {
            for (i, p) in chain.iter().enumerate() {
                digits[n] = bones.len();
                parents.push(if i == 0 { 1 } else { bones.len() as i16 - 1 });
                bones.push(bone(*p, bones.len()));
                n += 1;
            }
        }
        (bones, parents, digits)
    }

    /// A mesma pose com cada osso contado a partir do pai, como o jogo anima.
    pub fn local(rest: &[Bone], parents: &[i16]) -> Vec<Bone> {
        let pose = |b: &Bone| Pose::new(position(b), quat(b.rotation));
        let each = rest.iter().zip(parents).map(|(b, parent)| {
            let p = match usize::try_from(*parent) {
                Ok(parent) => pose(&rest[parent]).inverse() * pose(b),
                Err(_) => pose(b),
            };
            Bone {
                position: [p.position.x, p.position.y, p.position.z, 1.0],
                rotation: [p.rotation.x, p.rotation.y, p.rotation.z, p.rotation.w],
                ..*b
            }
        });
        each.collect()
    }

    /// Uma mão fechada em `shape`, com a frente em +Y e o polegar para cima. Devolve cada ponta e cada nó.
    struct Seen {
        tips: [Vec3; 5],
        knuckles: [Vec3; 5],
    }

    fn see(right: bool, shape: Shape) -> Seen {
        let (rest, parents, digits) = rest(right);
        let hand = Hand::find(&rest, &parents, 1, &digits, right).unwrap();
        let mut bones = local(&rest, &parents);
        let q = hand.wrist(Quat::IDENTITY);
        bones[0].rotation = [0.0, 0.0, 0.0, 1.0];
        bones[1].rotation = [q.x, q.y, q.z, q.w];
        bones[1].position = [0.0; 4];
        hand.close(&mut bones, &shape, 1.0);
        let chains = [
            hand.thumb,
            hand.fingers[0],
            hand.fingers[1],
            hand.fingers[2],
            hand.fingers[3],
        ];
        let at = |j: Joint, p: Vec3| model(&bones, &parents, j.bone).unwrap().transform_point(p);
        Seen {
            tips: chains.map(|c| at(c[2], c[2].way)),
            knuckles: chains.map(|c| at(c[0], Vec3::ZERO)),
        }
    }

    fn table(thumb: f32, index: f32, rest: f32, pinch: f32) -> Shape {
        Shape {
            thumb,
            index,
            rest,
            pinch,
            ..Default::default()
        }
    }

    #[test]
    fn an_open_hand_points_ahead_with_the_thumb_up() {
        for right in [true, false] {
            let s = see(right, table(0.0, 0.0, 0.0, 0.0));
            for f in 1..5 {
                let way = (s.tips[f] - s.knuckles[f]).normalized().unwrap();
                assert!(way.y > 0.9, "{right} {f}: {way:?}");
            }
            assert!(
                s.knuckles[1].z > s.knuckles[4].z + 0.04,
                "indicador em cima"
            );
            assert!(s.tips[0].z > s.knuckles[1].z, "polegar acima");
        }
    }

    #[test]
    fn a_fist_closes_on_the_palm_side_without_crossing_it() {
        for (right, side) in [(true, -1.0), (false, 1.0)] {
            let s = see(right, table(1.0, 1.0, 1.0, 0.0));
            for f in 1..5 {
                let (tip, knuckle) = (s.tips[f], s.knuckles[f]);
                assert!(tip.x * side > 0.005, "{right} {f}: na palma, {tip:?}");
                assert!(
                    tip.x * side < 0.06 && tip.y < knuckle.y - 0.005,
                    "{f}: {tip:?}"
                );
            }
            // O polegar passa por fora dos dedos fechados.
            assert!(
                s.tips[0].x * side > 0.03 && s.tips[0].z < s.knuckles[1].z + 0.01,
                "{:?}",
                s.tips[0]
            );
        }
    }

    #[test]
    fn off_the_trigger_the_finger_lies_along_the_gun() {
        for right in [true, false] {
            let (rest, parents, digits) = rest(right);
            let hand = Hand::find(&rest, &parents, 1, &digits, right).unwrap();
            let mut bones = local(&rest, &parents);
            bones[1].rotation = [0.0, 0.0, 0.0, 1.0];
            hand.close(&mut bones, &table(1.0, 0.6, 1.0, 0.0), 1.0);
            // A mão segura a arma atravessada, a 40 graus da frente dela.
            let across = Quat::from_axis_angle(Vec3::new(0.0, 0.0, 1.0), 0.7);
            let gun = hand.frame.rotate(across.rotate(Vec3::new(0.0, 1.0, 0.0)));
            hand.trigger_along(&mut bones, &table(1.0, 0.0, 1.0, 0.0), gun);
            let wrist = model(&bones, &parents, 1).unwrap().inverse();
            let at = |j: usize| model(&bones, &parents, hand.fingers[0][j].bone).unwrap();
            let way = wrist.rotation.rotate(at(1).position - at(0).position);
            let straight = way.normalized().unwrap().dot(gun);
            assert!(straight > 0.99, "{right}: {straight}");
        }
    }

    #[test]
    fn a_supporting_hand_leaves_no_finger_out() {
        for right in [true, false] {
            let (rest, parents, digits) = rest(right);
            let hand = Hand::find(&rest, &parents, 1, &digits, right).unwrap();
            let mut bones = local(&rest, &parents);
            hand.close(&mut bones, &table(1.0, 0.0, 0.6, 0.0), 1.0);
            let bend = |bones: &[Bone], f: usize| -> f32 {
                let all = hand.fingers[f].map(|j| j.degrees(quat(bones[j.bone].rotation)));
                all.iter().sum()
            };
            let before = [0, 1, 2, 3].map(|f| bend(&bones, f));
            assert!((before[0] - 9.0).abs() < 0.5, "esticado: {before:?}");
            hand.hug(&mut bones);
            let after = [0, 1, 2, 3].map(|f| bend(&bones, f));
            assert!((after[0] - before[1]).abs() < 0.5, "{after:?}");
            for f in 1..FINGERS {
                assert!((after[f] - before[f]).abs() < 0.01, "o que já abraça fica");
            }
            // Todos esticados: cada um dobra ao menos o mínimo.
            hand.close(&mut bones, &table(0.0, 0.0, 0.0, 0.0), 1.0);
            hand.hug(&mut bones);
            assert!((0..FINGERS).all(|f| bend(&bones, f) > 93.0));
        }
    }

    #[test]
    fn pointing_leaves_only_the_index_out() {
        for right in [true, false] {
            let s = see(right, table(1.0, 0.0, 1.0, 0.0));
            assert!(s.tips[1].y - s.knuckles[1].y > 0.07);
            for f in 2..5 {
                assert!(s.tips[f].y < s.knuckles[f].y);
            }
        }
    }

    #[test]
    fn a_pinch_meets_the_index() {
        for right in [true, false] {
            let s = see(right, table(1.0, 1.0, 0.18, 1.0));
            let gap = s.tips[0].distance(s.tips[1]);
            assert!(gap < 0.015, "{right}: {gap}");
            assert!(s.tips[2].distance(s.tips[0]) > 0.02, "o médio fica fora");
        }
    }

    #[test]
    fn half_the_weight_is_half_way_and_none_is_the_animation() {
        let (rest, parents, digits) = rest(true);
        let hand = Hand::find(&rest, &parents, 1, &digits, true).unwrap();
        let start = local(&rest, &parents);
        let mut bones = start.clone();
        hand.close(&mut bones, &table(1.0, 1.0, 1.0, 0.0), 0.0);
        for (a, b) in bones.iter().zip(&start) {
            let same = quat(a.rotation).conjugate() * quat(b.rotation);
            assert!(same.w.abs() > 0.9999);
        }
    }

    #[test]
    fn a_rest_pose_that_makes_no_sense_is_refused() {
        let (mut rest, parents, digits) = rest(true);
        rest[digits[7]].position = [f32::NAN; 4];
        assert!(Hand::find(&rest, &parents, 1, &digits, true).is_none());
        assert!(Hand::find(&[], &parents, 1, &digits, true).is_none());
    }
}
