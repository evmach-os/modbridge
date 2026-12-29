//! O tronco do personagem fora do rosto do usuário.
//!
//! No jogo comum a câmera e o corpo se inclinam juntos. No VR só a cabeça do usuário se inclina, e uma animação pode deixar o
//! peito colado nos olhos, ou os olhos dentro do pescoço aberto. Aqui a coluna recua só o que falta, a partir da cintura: os
//! pés, as mãos e o que elas seguram ficam onde estavam.

use std::time::{Duration, Instant};

use mb_vr::body::Part;
use mb_vr::math::{Pose, Quat, Vec3};

use crate::limb::{Arm, Bone, Limb, between, mix, model, put, reach};
use crate::skeleton::name;
use crate::stance::between_bones;

const CHAIN: [u64; 5] = [
    name("Spine"),
    name("Spine1"),
    name("Spine2"),
    name("Spine3"),
    name("Neck"),
];
const HIPS: u64 = name("Hips");
const LEGS: [[u64; 3]; 2] = [
    [name("LeftUpLeg"), name("LeftLeg"), name("LeftFoot")],
    [name("RightUpLeg"), name("RightLeg"), name("RightFoot")],
];
/// O que está preso à coluna e não é dela. Um esqueleto com mais que isto não é mexido.
const KEPT: usize = 24;
/// Menos que isto ninguém vê.
const ENOUGH: f32 = 0.001;
/// Com o pescoço a isto para trás, a altura dele não importa mais: já está fora de vista. E em quanto isso muda.
const FAR: f32 = 0.36;
const FADE: f32 = 0.1;

/// A cintura fica pelo menos a isto da coluna esticada abaixo do pescoço. Ao pegar alguém o personagem se agacha por meio segundo com a
/// coluna dobrada em 13 cm, e recuá-la assim rasga o corpo. O mesmo vale para quem se agacha de verdade com o personagem em pé: o quadril
/// desce, os joelhos dobram e os pés não saem do chão.
const UPRIGHT: f32 = 0.85;
/// O quadril nunca chega a menos que isto dos pés.
const SQUAT: f32 = 0.15;
/// Quanto o pescoço de quem se inclina para a frente pode ficar acima dos olhos do usuário.
const ABOVE: f32 = 0.25;
/// Passadas para desdobrar a coluna. Numa pose comum a primeira já chega.
const PASSES: usize = 8;

/// Os ossos da coluna num esqueleto.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Torso {
    hips: usize,
    /// Da cintura ao pescoço.
    chain: [usize; 5],
    kept: [usize; KEPT],
    count: usize,
    /// As clavículas: vão com o peito.
    shoulders: [Option<usize>; 2],
    /// Coxa, joelho e pé.
    legs: [Option<Arm>; 2],
}

/// Todos os ossos que [`Torso::settle`] muda, fora os braços.
pub const MOVED: usize = 14 + KEPT;

/// Onde o pescoço pode ficar a partir dos olhos, em metros: pelo menos isto para trás e para baixo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Room {
    pub behind: f32,
    pub below: f32,
    /// Quanto mais longe que isso, para trás ou para os lados, ele pode ficar. Infinito = só recua: num banco, o encosto segura o
    /// tronco.
    pub slack: f32,
}

impl Room {
    /// Quanto o corpo inteiro anda, no chão, para o pescoço caber: para jogos em que basta levar a raiz. `neck` = o pescoço a partir
    /// dos olhos, em direita, cima e frente do corpo; a resposta usa os mesmos eixos.
    pub fn shift(&self, neck: Vec3) -> Vec3 {
        let (side, front) = self.fit(Vec3::new(neck.x, neck.z, 0.0), Vec3::ZERO);
        Vec3::new(side - neck.x, 0.0, front - neck.z)
    }

    /// Onde o pescoço em `neck` cabe, no plano, com os olhos em `eye`.
    fn fit(&self, neck: Vec3, eye: Vec3) -> (f32, f32) {
        let most = eye.y - self.behind;
        let back = neck.y.min(most).max(most - self.slack);
        let side = neck.x.min(eye.x + self.slack).max(eye.x - self.slack);
        (side, back)
    }
}

/// A postura do personagem: coluna, ombros, braços e antebraços.
pub type Stance = crate::stance::Stance<11>;

impl Torso {
    pub fn find(names: &[u64], parents: &[i16], arms: &[Arm; 2]) -> Option<Self> {
        let mut chain = [0; 5];
        for (to, name) in chain.iter_mut().zip(CHAIN) {
            *to = names.iter().position(|n| *n == name)?;
        }
        let parent = |i: usize| usize::try_from(*parents.get(i)?).ok();
        let hips = parent(chain[0])?;
        if names[hips] != HIPS || chain.windows(2).any(|w| parent(w[1]) != Some(w[0])) {
            return None;
        }
        let legs = LEGS.map(|leg| {
            let [up, low, foot] = leg.map(|n| names.iter().position(|m| *m == n));
            let (up, low, foot) = (up?, low?, foot?);
            let joined = parent(up) == Some(hips) && parent(low) == Some(up);
            (joined && parent(foot) == Some(low)).then_some([up, low, foot])
        });
        // O ombro vai com o peito; o resto do braço, não.
        let shoulders = arms.map(|a| parent(a[0]).filter(|s| parent(*s) == Some(chain[3])));
        let mut out = Self {
            hips,
            chain,
            kept: [0; KEPT],
            count: 0,
            shoulders,
            legs,
        };
        for bone in 0..parents.len() {
            let hangs = parent(bone).is_some_and(|p| chain[..4].contains(&p));
            if !hangs
                || chain.contains(&bone)
                || shoulders.contains(&Some(bone))
                || arms.iter().any(|a| a[0] == bone)
            {
                continue;
            }
            *out.kept.get_mut(out.count)? = bone;
            out.count += 1;
        }
        Some(out)
    }

    /// Do pescoço até onde ele cabe, sem contar a altura: o que o quadril anda para a coluna ficar em pé. Ver [`crate::gait::Under`].
    pub fn need(&self, bones: &[Bone], parents: &[i16], eye: Vec3, room: Room) -> Option<Vec3> {
        let neck = model(bones, parents, self.chain[4])?.position;
        let (x, y) = room.fit(neck, eye);
        Some(Vec3::new(x - neck.x, y - neck.y, 0.0))
    }

    /// O quadril a partir do corpo, e as pernas, se o esqueleto as tem.
    pub fn stand_on(&self, bones: &[Bone], parents: &[i16]) -> Option<(Vec3, [Arm; 2])> {
        let [left, right] = self.legs;
        Some((model(bones, parents, self.hips)?.position, [left?, right?]))
    }

    /// Leva o corpo inteiro `by` metros, com as mãos e os pés.
    pub fn carry(&self, bones: &mut [Bone], parents: &[i16], by: Vec3) -> Option<()> {
        let hips = model(bones, parents, self.hips)?;
        put(
            bones,
            parents,
            self.hips,
            Pose::new(hips.position + by, hips.rotation),
        )
    }

    /// Os braços como a animação os deixou: para guardar antes de [`Self::settle`].
    pub fn limbs(&self, bones: &[Bone], arms: &[Arm; 2]) -> [Limb; 2] {
        [0, 1].map(|i| Limb::new(bones, arms[i], self.shoulders[i]))
    }

    fn stance_bones(&self, arms: &[Arm; 2]) -> [Option<usize>; 11] {
        let [a, b, c, d, e] = self.chain.map(Some);
        let [left, right] = self.shoulders;
        let [[la, lb, _], [ra, rb, _]] = arms.map(|arm| arm.map(Some));
        [a, b, c, d, e, left, right, la, lb, ra, rb]
    }

    /// A postura de agora.
    pub fn stance(&self, bones: &[Bone], arms: &[Arm; 2]) -> Stance {
        crate::stance::Stance(self.stance_bones(arms).map(|i| bones.get(i?).copied()))
    }

    /// Põe o personagem na postura `stance`, com as mãos e o que está preso ao corpo onde a animação os deixou. `weight` = quanto do
    /// caminho. Devolve os braços da postura, antes de esticados até as mãos da animação.
    pub fn stand(
        &self,
        bones: &mut [Bone],
        parents: &[i16],
        arms: &[Arm; 2],
        stance: &Stance,
        weight: f32,
    ) -> Option<[Limb; 2]> {
        if weight <= 0.0 {
            return Some(self.limbs(bones, arms));
        }
        let hands = arms.map(|a| model(bones, parents, a[2]));
        let mut kept = [Pose::IDENTITY; KEPT];
        for (pose, bone) in kept.iter_mut().zip(self.kept()) {
            *pose = model(bones, parents, *bone)?;
        }
        for (i, to) in self.stance_bones(arms).into_iter().zip(stance.0) {
            if let Some((i, to)) = i.zip(to) {
                bones[i] = between_bones(bones[i], to, weight);
            }
        }
        for (pose, bone) in kept.iter().zip(self.kept()) {
            put(bones, parents, *bone, *pose)?;
        }
        let limbs = self.limbs(bones, arms);
        for (limb, hand) in limbs.iter().zip(hands) {
            let hand = hand?;
            limb.extend(bones, parents, hand.position)?;
            reach(bones, parents, limb.arm, hand)?;
        }
        Some(limbs)
    }

    fn kept(&self) -> &[usize] {
        &self.kept[..self.count]
    }

    /// Os ossos que [`Self::settle`] muda, fora os braços.
    pub fn touched(&self) -> impl Iterator<Item = usize> {
        let own = std::iter::once(self.hips).chain(self.chain);
        let shoulders = self.shoulders.into_iter().flatten();
        let legs = self.legs.into_iter().flatten().flatten();
        own.chain(shoulders)
            .chain(legs)
            .chain(self.kept().iter().copied())
    }

    /// Desce o quadril `drop` metros com os pés no lugar: os joelhos dobram para a frente.
    fn squat(&self, bones: &mut [Bone], parents: &[i16], drop: f32) -> Option<()> {
        let feet = self.legs.map(|leg| model(bones, parents, leg?[2]));
        let mut hips = model(bones, parents, self.hips)?;
        let floor = feet.iter().flatten().map(|f| f.position.z);
        let floor = floor.fold(f32::NEG_INFINITY, f32::max) + SQUAT;
        let drop = drop.min((hips.position.z - floor).max(0.0));
        hips.position.z -= drop;
        put(bones, parents, self.hips, hips)?;
        for (leg, foot) in self.legs.into_iter().zip(feet) {
            let Some((leg, foot)) = leg.zip(foot) else {
                continue;
            };
            // Uma perna reta não diz para que lado o joelho dobra.
            let thigh = model(bones, parents, leg[0])?;
            let ahead = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), (drop * 2.0).min(0.6));
            let thigh = Pose::new(thigh.position, (ahead * thigh.rotation).normalized());
            put(bones, parents, leg[0], thigh)?;
            reach(bones, parents, leg, foot)?;
        }
        Some(())
    }

    /// Vira o corpo inteiro `yaw` radianos para a esquerda, em torno da linha em pé que passa por `eyes`.
    pub fn turn(&self, bones: &mut [Bone], parents: &[i16], eyes: Vec3, yaw: f32) -> Option<()> {
        let at = model(bones, parents, self.hips)?;
        let turn = Quat::from_axis_angle(Vec3::new(0.0, 0.0, 1.0), yaw);
        let to = Pose::new(
            eyes + turn.rotate(at.position - eyes),
            (turn * at.rotation).normalized(),
        );
        put(bones, parents, self.hips, to)
    }

    /// O pescoço e o quadril na pose de agora.
    pub fn ends(&self, bones: &[Bone], parents: &[i16]) -> Option<(Vec3, Vec3)> {
        let [neck, hips] = [self.chain[4], self.hips].map(|i| model(bones, parents, i));
        Some((neck?.position, hips?.position))
    }

    /// [`Self::settle_as`] sem ninguém vendo o quadril.
    pub fn settle(
        &self,
        bones: &mut [Bone],
        parents: &[i16],
        arms: &[Arm; 2],
        eye: Vec3,
        room: Room,
        weight: f32,
    ) -> Option<f32> {
        self.settle_as(bones, parents, arms, (eye, room), Part::default(), weight)
    }

    /// Recua a coluna até o pescoço caber. `eye` = os olhos do usuário, a partir do corpo; `weight` = quanto do caminho. `spine` =
    /// a direção do pescoço ao quadril da pessoa: diz quanto ela se agacha e quanto só se curva. Devolve quanto o pescoço andou,
    /// em metros. `None` = a pose não faz sentido, e pode ter ficado pela metade.
    pub fn settle_as(
        &self,
        bones: &mut [Bone],
        parents: &[i16],
        arms: &[Arm; 2],
        (eye, room): (Vec3, Room),
        spine: Part,
        weight: f32,
    ) -> Option<f32> {
        let [waist, .., neck] = self.chain;
        let mut whole = 0.0;
        for pair in self.chain.windows(2) {
            let [a, b] = [pair[0], pair[1]].map(|i| model(bones, parents, i));
            whole += a?.position.distance(b?.position);
        }
        let from = model(bones, parents, neck)?.position;
        let waist = model(bones, parents, waist)?.position;
        // Dobrada para trás, a coluna levanta o pescoço: ele pode subir, até o limite dos olhos.
        let (side, back) = room.fit(from, eye);
        let near = ((FAR - (eye.y - back)) / FADE).clamp(0.0, 1.0);
        let high = eye.z - room.below * near + ABOVE * (1.0 - near);
        let (x, y, long) = (side - waist.x, back - waist.y, from.distance(waist));
        let up = (long * long - x * x - y * y).max(0.0).sqrt();
        let up = if (side, back) == (from.x, from.y) {
            from.z
        } else {
            waist.z + up
        };
        // Inclinada para longe do quadril, a coluna desce.
        let up = if back < from.y { up.max(from.z) } else { up };
        let fits = Vec3::new(side, back, up.min(high));
        let to = from.lerp(fits, weight);
        if !to.is_finite() {
            return None;
        }
        let hips = model(bones, parents, self.hips)?.position;
        let guess = (waist.z - (to.z - UPRIGHT * whole)).max(0.0);
        let seen = (hips.z - (to.z + spine.value.z * from.distance(hips))).max(0.0);
        let drop = (guess + (seen - guess) * spine.weight) * weight;
        if from.distance(to).max(drop) < ENOUGH {
            return Some(0.0);
        }
        let mut kept = [Pose::IDENTITY; KEPT];
        for (pose, bone) in kept.iter_mut().zip(self.kept()) {
            *pose = model(bones, parents, *bone)?;
        }
        let hands = arms.map(|a| model(bones, parents, a[2]));
        let limbs = self.limbs(bones, arms);

        if drop > 0.0 {
            self.squat(bones, parents, drop)?;
        }
        // Cada junta faz a sua parte do que falta: a coluna curva, em vez de dobrar num ponto.
        for _ in 0..PASSES {
            if model(bones, parents, neck)?.position.distance(to) < ENOUGH {
                break;
            }
            for (i, bone) in self.chain[..4].iter().enumerate() {
                let at = model(bones, parents, *bone)?;
                let now = model(bones, parents, neck)?.position - at.position;
                let want = to - at.position;
                let (now, want) = now.normalized().zip(want.normalized())?;
                let part = 1.0 / (4 - i) as f32;
                let turn = mix(Quat::IDENTITY, between(now, want), part);
                put(
                    bones,
                    parents,
                    *bone,
                    Pose::new(at.position, (turn * at.rotation).normalized()),
                )?;
            }
        }
        // O que a curva não alcança, por estar longe ou perto demais: vai o quadril, com os pés no lugar. Só a cintura esticaria a
        // barriga.
        let slide = to - model(bones, parents, neck)?.position;
        if slide.length() > ENOUGH {
            let feet = self.legs.map(|leg| model(bones, parents, leg?[2]));
            self.carry(bones, parents, slide)?;
            for (leg, foot) in self.legs.into_iter().zip(feet) {
                if let Some((leg, foot)) = leg.zip(foot) {
                    reach(bones, parents, leg, foot)?;
                }
            }
        }

        for (pose, bone) in kept.iter().zip(self.kept()) {
            put(bones, parents, *bone, *pose)?;
        }
        for (limb, hand) in limbs.iter().zip(hands) {
            let hand = hand?;
            limb.extend(bones, parents, hand.position)?;
            reach(bones, parents, limb.arm, hand)?;
        }
        Some(from.distance(to))
    }
}

/// A altura dos olhos de quem se abaixou de verdade. O jogo também abaixa o personagem, e sem isto a vista desceria duas vezes.
#[derive(Debug, Clone, Copy, Default)]
pub struct Height {
    standing: Option<f32>,
    /// Desde quando o personagem se levanta.
    rising: Option<Instant>,
    lowered: bool,
}

/// Perto disto, em metros, da altura em pé, ele está em pé.
const STANDING: f32 = 0.12;
/// Quanto do que se mede vale a cada quadro.
const HEIGHT_LEARN: f32 = 0.02;
/// Levantar leva menos que isto.
const RISES: Duration = Duration::from_millis(1500);

impl Height {
    pub const fn new() -> Self {
        Self {
            standing: None,
            rising: None,
            lowered: false,
        }
    }

    /// `seen` = a altura dos olhos do personagem agora; `lowered` = ele se abaixou com a pessoa. Devolve de que altura a cabeça da
    /// pessoa parte. Em pé, é a altura aprendida: o balanço do passo é da animação, e não da pessoa.
    pub fn step(&mut self, seen: f32, lowered: bool, now: Instant) -> f32 {
        let standing = *self.standing.get_or_insert(seen);
        let up = (seen - standing).abs() < STANDING;
        if self.lowered && !lowered {
            self.rising = Some(now);
        }
        self.lowered = lowered;
        self.rising = (self.rising).filter(|t| !up && now.saturating_duration_since(*t) < RISES);
        if lowered || self.rising.is_some() {
            return standing;
        }
        if up {
            let learned = standing + (seen - standing) * HEIGHT_LEARN;
            self.standing = Some(learned);
            return learned;
        }
        seen
    }
}

/// A vista sobe e desce sem solavanco: o corpo que vem atrás da pessoa pisa num degrau ou num entulho, e ela não saiu do lugar.
#[derive(Debug, Clone, Copy, Default)]
pub struct Level(Option<(f32, Instant)>);

/// Quanto tempo a vista leva para acompanhar a maior parte de uma subida, em segundos.
const LEVELS: f32 = 0.15;
/// Nunca fica mais longe que isto, em metros: numa queda ela vai junto.
const LAG: f32 = 0.25;
/// Mais que isto num quadro só, em metros: o personagem foi levado a outro lugar.
const ELSEWHERE: f32 = 1.0;

impl Level {
    pub const fn new() -> Self {
        Self(None)
    }

    /// `to` = a altura no mundo em que a vista deveria estar. Devolve onde ela fica neste quadro.
    pub fn step(&mut self, to: f32, now: Instant) -> f32 {
        let at = match self.0 {
            Some((at, then)) if (to - at).abs() < ELSEWHERE => {
                let dt = now.saturating_duration_since(then).as_secs_f32();
                let at = at + (to - at) * (1.0 - (-dt / LEVELS).exp());
                at.clamp(to - LAG, to + LAG)
            }
            _ => to,
        };
        self.0 = Some((at, now));
        at
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::limb::quat;
    use crate::skeleton::Skeleton;

    const ROOM: Room = Room {
        behind: 0.26,
        below: 0.11,
        slack: 0.08,
    };

    const NEAR: Room = Room {
        behind: 0.1,
        below: 0.15,
        slack: 0.08,
    };

    fn bone(p: [f32; 3], axis: Vec3, angle: f32) -> Bone {
        let q = Quat::from_axis_angle(axis, angle);
        Bone {
            position: [p[0], p[1], p[2], 1.0],
            rotation: [q.x, q.y, q.z, q.w],
            scale: [1.0; 4],
        }
    }

    /// Quadril, coluna inclinada de `lean` em cada junta, câmera presa ao peito e os dois braços.
    fn body(lean: f32) -> (Vec<Bone>, Vec<i16>, Torso, [Arm; 2]) {
        let x = Vec3::new(1.0, 0.0, 0.0);
        let mut names = vec![name("Hips")];
        let mut parents = vec![-1i16];
        let mut bones = vec![bone([0.0, 0.0, 1.0], x, 0.0)];
        for (i, n) in CHAIN.into_iter().enumerate() {
            names.push(n);
            parents.push(i as i16);
            bones.push(bone([0.0, 0.0, 0.12], x, -lean));
        }
        names.push(name("Camera"));
        parents.push(4);
        bones.push(bone([0.0, 0.1, 0.25], x, 0.3));
        let mut arms = [[0; 3]; 2];
        for (side, arm) in [-1.0f32, 1.0].into_iter().zip(&mut arms) {
            let first = bones.len() as i16;
            names.extend(["Shoulder", "Arm", "ForeArm", "Hand"].map(name));
            parents.extend([4, first, first + 1, first + 2]);
            bones.push(bone([0.05 * side, 0.0, 0.08], x, 0.0));
            bones.push(bone([0.12 * side, 0.0, 0.0], x, -0.9));
            bones.push(bone([0.0, 0.29, 0.0], x, 0.9));
            bones.push(bone([0.0, 0.27, 0.0], x, 0.2));
            *arm = [1, 2, 3].map(|n| first as usize + n);
        }
        for (side, leg) in [-0.1f32, 0.1].into_iter().zip(LEGS) {
            let first = bones.len() as i16;
            names.extend(leg);
            parents.extend([0, first, first + 1]);
            bones.push(bone([side, 0.0, -0.05], x, 0.0));
            bones.push(bone([0.0, 0.0, -0.45], x, 0.0));
            bones.push(bone([0.0, 0.0, -0.44], x, 0.0));
        }
        let t = Torso::find(&names, &parents, &arms).unwrap();
        (bones, parents, t, arms)
    }

    fn at(b: &[Bone], p: &[i16], i: usize) -> Vec3 {
        model(b, p, i).unwrap().position
    }

    #[test]
    fn a_body_that_fits_is_the_games() {
        let (mut b, p, t, arms) = body(0.0);
        let before = b.clone();
        let eye = Vec3::new(0.0, 0.15, 1.8);
        assert_eq!(t.settle(&mut b, &p, &arms, eye, NEAR, 1.0), Some(0.0));
        assert_eq!(b, before);
    }

    #[test]
    fn a_leaning_body_moves_back_and_the_rest_stays() {
        let (mut b, p, t, arms) = body(0.25);
        let neck = at(&b, &p, 5);
        let eye = Vec3::new(0.0, neck.y, neck.z + 0.2);
        let still = [0, 6, arms[0][2], arms[1][2]];
        let was = still.map(|i| at(&b, &p, i));
        let moved = t.settle(&mut b, &p, &arms, eye, NEAR, 1.0).unwrap();
        assert!((0.08..0.15).contains(&moved), "andou {moved}");
        let now = at(&b, &p, 5);
        assert!(now.y <= eye.y - NEAR.behind + 0.005, "{now:?}");
        for (i, was) in still.into_iter().zip(was) {
            // O quadril completa o que a curva da coluna não alcança.
            let most = if i == 0 { 0.025 } else { 1e-3 };
            let far = at(&b, &p, i).distance(was);
            assert!(far < most, "osso {i} andou {far}");
        }
        // O braço continua preso ao ombro: nada esticou.
        let [a, e, w] = arms[1].map(|i| at(&b, &p, i));
        assert!((a.distance(e) - 0.29).abs() < 1e-3 && (e.distance(w) - 0.27).abs() < 1e-3);
    }

    #[test]
    fn a_kept_stance_brings_the_chest_and_the_elbows_back_but_not_the_hands() {
        let (still, p, t, arms) = body(0.0);
        let stance = t.stance(&still, &arms);
        // A arma inclina o tronco e leva as mãos para outro lugar.
        let (mut b, ..) = body(0.12);
        let wrists = arms.map(|a| at(&b, &p, a[2]));
        let limbs = t.stand(&mut b, &p, &arms, &stance, 1.0).unwrap();
        for i in 1..=5 {
            assert!(at(&b, &p, i).distance(at(&still, &p, i)) < 1e-3, "osso {i}");
        }
        for (arm, was) in arms.iter().zip(wrists) {
            assert!(at(&b, &p, arm[2]).distance(was) < 2e-3);
        }
        // Uma mão ao alcance: o braço nasce do ombro da postura, mesmo que a mão da animação o tenha esticado.
        for (limb, arm) in limbs.iter().zip(arms) {
            limb.extend(&mut b, &p, at(&still, &p, arm[2])).unwrap();
            assert!(at(&b, &p, arm[0]).distance(at(&still, &p, arm[0])) < 1e-3);
        }
        assert!(t.stance(&b, &arms).apart(&stance) < 1e-2);
        // Sem peso, nada muda.
        let (mut b, ..) = body(0.12);
        let before = b.clone();
        t.stand(&mut b, &p, &arms, &stance, 0.0).unwrap();
        assert_eq!(b, before);
        assert!((t.stance(&b, &arms).apart(&stance) - 0.6).abs() < 1e-2);
    }

    #[test]
    fn half_the_weight_is_half_the_way_and_any_pose_fits() {
        let (b, p, t, arms) = body(0.25);
        let neck = at(&b, &p, 5);
        let go = |eye: Vec3, weight: f32| {
            let mut b = b.clone();
            t.settle(&mut b, &p, &arms, eye, NEAR, weight).unwrap();
            at(&b, &p, 5)
        };
        let half = go(Vec3::new(0.0, neck.y, neck.z + 0.2), 0.5);
        assert!((neck.y - half.y - 0.05).abs() < 0.002, "{half:?}");
        // Deitado sobre o próprio peito.
        let eye = neck - Vec3::new(0.0, 0.6, 0.5);
        let end = go(eye, 1.0);
        assert!(end.y < eye.y - 0.099 && end.z < eye.z - 0.149, "{end:?}");
        // Curvado para a frente, o tronco vai junto, sem passar do rosto. Num banco, ele fica.
        let eye = neck + Vec3::new(0.0, 0.4, 0.1);
        let far = go(eye, 1.0);
        assert!((far.y - (eye.y - 0.18)).abs() < 2e-3, "{far:?}");
        let mut b = b.clone();
        let seat = Room {
            slack: f32::INFINITY,
            ..NEAR
        };
        assert_eq!(t.settle(&mut b, &p, &arms, eye, seat, 1.0), Some(0.0));
    }

    /// Sobre poses gravadas no jogo (`record`): `MB_CAMERA=osso MB_CORPO=a.bin,b.bin cargo test ... recorded -- --ignored --nocapture`.
    #[test]
    #[ignore = "precisa de uma gravação feita no jogo"]
    fn recorded_poses_fit_and_never_jump() {
        const HEAD: usize = 25;
        // Quanto a pessoa se agacha de verdade, em metros.
        let low = std::env::var("MB_BAIXO").map_or(0.0, |l| l.parse::<f32>().unwrap());
        for path in std::env::var("MB_CORPO").unwrap().split(',') {
            let raw = std::fs::read(path).unwrap();
            let f = |at: usize| f32::from_le_bytes(raw[at..at + 4].try_into().unwrap());
            let count = u32::from_le_bytes(raw[..4].try_into().unwrap()) as usize;
            let own = |i: usize| 4 + i * 60;
            let names: Vec<u64> = (0..count)
                .map(|i| u64::from_le_bytes(raw[own(i)..][..8].try_into().unwrap()))
                .collect();
            let parents: Vec<i16> = (0..count)
                .map(|i| i32::from_le_bytes(raw[own(i) + 8..][..4].try_into().unwrap()) as i16)
                .collect();
            let own_names = crate::skeleton::Own {
                camera: name(&std::env::var("MB_CAMERA").unwrap()),
                ..crate::arm::tests::OWN
            };
            let s = Skeleton::find(&names, &parents, &own_names).unwrap();
            let t = Torso::find(&names, &parents, &s.arms).unwrap();
            let each = (HEAD + count * 24) * 4;
            let (mut last, mut jump, mut most, mut least) = (None::<Vec3>, 0f32, 0f32, 9f32);
            let mut spent = std::time::Duration::ZERO;
            // Da cintura ao pescoço, em partes da coluna esticada: do jogo e nossa. E a cintura abaixo dos olhos.
            let (mut game, mut ours, mut waist, mut sway) = (9f32, 9f32, 9f32, 0f32);
            let (mut foot, mut knee) = (0f32, 9f32);
            let mut before = None::<(f32, Vec3)>;
            let straight = |b: &[Bone]| {
                let p = t.chain.map(|i| model(b, &parents, i).unwrap().position);
                let whole: f32 = p.windows(2).map(|w| w[0].distance(w[1])).sum();
                (p[0].distance(p[4]) / whole, p[0])
            };
            let (mut longer, mut off, mut wrong) = ([1f32; 2], 0f32, [0; 2]);
            let frames = (raw.len() - own(count)) / each;
            for n in 0..frames {
                let at = own(count) + n * each;
                let v = |i: usize| f(at + i * 4);
                let q = |i: usize| Quat::new(v(i), v(i + 1), v(i + 2), v(i + 3));
                let mut bones: Vec<Bone> = (0..count)
                    .map(|b| {
                        let w = |i: usize| v(HEAD + b * 12 + i);
                        Bone {
                            position: std::array::from_fn(w),
                            rotation: std::array::from_fn(|i| w(4 + i)),
                            scale: std::array::from_fn(|i| w(8 + i)),
                        }
                    })
                    .collect();
                let head = Vec3::new(v(13), -v(15), v(14) - low);
                let camera = model(&bones, &parents, s.camera).unwrap().position;
                let eye = camera + q(20).conjugate().rotate(q(9).rotate(head));
                let hands = s
                    .arms
                    .map(|a| model(&bones, &parents, a[2]).unwrap().position);
                let long = |b: &[Bone], a: &Arm| {
                    let [u, f, h] = a.map(|i| model(b, &parents, i).unwrap().position);
                    u.distance(f) + f.distance(h)
                };
                let whole = s.arms.map(|a| long(&bones, &a));
                let legs = |b: &[Bone]| {
                    t.legs
                        .map(|l| l.unwrap().map(|i| model(b, &parents, i).unwrap().position))
                };
                let stood = legs(&bones);
                game = game.min(straight(&bones).0);
                let start = std::time::Instant::now();
                let moved = t.settle(&mut bones, &parents, &s.arms, eye, ROOM, 1.0);
                spent += start.elapsed();
                for (was, now) in stood.iter().zip(legs(&bones)) {
                    foot = foot.max(was[2].distance(now[2]));
                    // O joelho à frente da linha do quadril ao pé.
                    knee = knee.min(now[1].y - (now[0].y + now[2].y) / 2.0);
                }
                let (chord, at) = straight(&bones);
                (ours, waist) = (ours.min(chord), waist.min(eye.z - at.z));
                if let Some((ms, was)) = before
                    && v(0) - ms < 50.0
                {
                    sway = sway.max((at - eye).distance(was));
                }
                before = Some((v(0), at - eye));
                assert!(chord > 0.7, "{path} {n}: coluna dobrada, {chord}");
                most = most.max(moved.unwrap());
                let neck = model(&bones, &parents, t.chain[4]).unwrap().position - eye;
                least = least.min(-neck.y);
                assert!(neck.y < -ROOM.behind + 0.002, "{path} {n}: {neck:?}");
                assert_eq!(model(&bones, &parents, s.camera).unwrap().position, camera);
                for (i, arm) in s.arms.iter().enumerate() {
                    longer[i] = longer[i].max(long(&bones, arm) / whole[i]);
                }
                for (arm, was) in s.arms.iter().zip(hands) {
                    let now = model(&bones, &parents, arm[2]).unwrap().position;
                    off = off.max(now.distance(was));
                    for (count, limit) in wrong.iter_mut().zip([0.02, 0.04]) {
                        *count += (now.distance(was) > limit) as u32;
                    }
                }
                if let Some(last) = last {
                    jump = jump.max(neck.distance(last));
                }
                last = Some(neck);
            }
            println!(
                "{path}: {frames} quadros, recuo até {most:.3}, pescoço a pelo menos {least:.3} para trás, maior salto {jump:.3}, braços até {longer:.2?} vezes, coluna {game:.2} -> {ours:.2}, cintura a pelo menos {waist:.2} e até {sway:.3} por quadro, pés a até {foot:.3}, joelho à frente ao menos {knee:.2}, mãos a até {off:.3} (mais de 2 e 4 cm: {wrong:?}), {:?} por quadro",
                spent / frames.max(1) as u32
            );
        }
    }

    /// O personagem agachado, com o quadril quase na altura dos olhos e a coluna dobrada ao meio.
    #[test]
    fn a_folded_spine_opens_below_the_eyes() {
        let (mut b, p, t, arms) = body(0.1);
        let bend = |b: &mut [Bone], i: usize, angle: f32| {
            let q = quat(b[i].rotation) * Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), angle);
            b[i].rotation = [q.x, q.y, q.z, q.w];
        };
        for i in 2..5 {
            bend(&mut b, i, 0.9);
        }
        let points = |b: &[Bone]| t.chain.map(|i| at(b, &p, i));
        let part = |c: [Vec3; 5]| {
            c[0].distance(c[4]) / c.windows(2).map(|w| w[0].distance(w[1])).sum::<f32>()
        };
        let was = points(&b);
        assert!(part(was) < 0.7);
        let eye = Vec3::new(0.0, was[4].y + 0.1, was[4].z + 0.11);
        t.settle(&mut b, &p, &arms, eye, ROOM, 1.0).unwrap();
        let now = points(&b);
        assert!(part(now) > 0.7, "{now:?}");
        assert!((now[4].y - (eye.y - ROOM.behind)).abs() < 2e-3);
        assert!(now[0].z < was[0].z);
    }

    #[test]
    fn who_ducks_goes_down_only_once() {
        let mut h = Height::new();
        let begin = Instant::now();
        let mut at =
            |ms: u64, seen, lowered| h.step(seen, lowered, begin + Duration::from_millis(ms));
        assert_eq!(at(0, 1.6, false), 1.6);
        // Abaixado pelo botão: a vista vai com ele.
        assert_eq!(at(100, 1.1, false), 1.1);
        assert_eq!(at(200, 1.6, false), 1.6);
        assert_eq!([at(300, 1.4, true), at(400, 1.1, true)], [1.6; 2]);
        assert_eq!(
            [at(500, 1.1, false), at(600, 1.4, false)],
            [1.6; 2],
            "ele ainda se levanta"
        );
        assert!((at(700, 1.58, false) - 1.6).abs() < 0.001);
        // O balanço do passo não chega à vista.
        for i in 0..200u64 {
            let bob = 1.6 + 0.05 * (i as f32 * 0.175).sin();
            let seen = at(711 + i * 11, bob, false);
            assert!((seen - 1.6).abs() < 0.012, "{seen}");
        }
    }

    #[test]
    fn a_step_under_the_body_does_not_shake_the_view() {
        let begin = Instant::now();
        let at = |ms: u64| begin + Duration::from_millis(ms);
        let mut level = Level::new();
        assert_eq!(level.step(1.6, at(0)), 1.6);
        // Um degrau de 15 cm: nenhum quadro sobe mais que 1,2 cm, e em meio segundo ela chegou.
        let mut was = 1.6;
        for i in 1..=46 {
            let now = level.step(1.75, at(i * 11));
            assert!(now >= was && now - was < 0.012, "{was} {now}");
            was = now;
        }
        assert!(was > 1.74, "{was}");
        // Numa queda ela vai junto, e num salto para outro lugar já chega lá.
        assert!((level.step(1.0, at(520)) - 1.25).abs() < 1e-5);
        assert_eq!(level.step(9.0, at(530)), 9.0);
    }

    #[test]
    fn the_whole_body_moves_only_what_is_missing() {
        let room = Room {
            behind: 0.2,
            below: 0.0,
            slack: 0.05,
        };
        // Cabe: ninguém se mexe.
        assert_eq!(room.shift(Vec3::new(0.02, -0.15, -0.22)), Vec3::ZERO);
        let moved = room.shift(Vec3::new(0.15, -0.15, -0.08));
        assert!(
            moved.distance(Vec3::new(-0.10, 0.0, -0.12)) < 1e-5,
            "{moved:?}"
        );
        // Longe demais para trás: volta até a folga.
        let moved = room.shift(Vec3::new(0.0, -0.15, -0.40));
        assert!(
            moved.distance(Vec3::new(0.0, 0.0, 0.15)) < 1e-5,
            "{moved:?}"
        );
    }

    /// O usuário se agacha de verdade e o personagem continua em pé no jogo.
    #[test]
    fn someone_crouching_bends_the_knees_and_keeps_the_feet() {
        let (mut b, p, t, arms) = body(0.0);
        let leg = |b: &[Bone], side: usize| t.legs[side].unwrap().map(|i| at(b, &p, i));
        let (neck, stood) = (at(&b, &p, 5), [leg(&b, 0), leg(&b, 1)]);
        let eye = Vec3::new(0.0, neck.y + 0.15, neck.z + 0.1 - 0.4);
        t.settle(&mut b, &p, &arms, eye, ROOM, 1.0).unwrap();
        for (side, was) in stood.iter().enumerate() {
            let [hip, knee, foot] = leg(&b, side);
            assert!(foot.distance(was[2]) < 0.01, "{foot:?}");
            assert!(hip.z < was[0].z - 0.3, "{hip:?}");
            assert!(knee.y > hip.y + 0.2 && knee.z > foot.z, "{knee:?}");
        }
    }

    /// Com a cabeça à mesma altura, quem se curva mantém o quadril em cima e quem se agacha o leva para baixo.
    #[test]
    fn a_seen_hip_tells_bowing_from_squatting() {
        let hip = |spine: Vec3, weight: f32| {
            let (mut b, p, t, arms) = body(0.0);
            let neck = at(&b, &p, 5);
            let eye = Vec3::new(0.0, neck.y + 0.15, neck.z + 0.1 - 0.3);
            let spine = Part {
                value: spine.normalized().unwrap(),
                weight,
            };
            t.settle_as(&mut b, &p, &arms, (eye, ROOM), spine, 1.0)
                .unwrap();
            at(&b, &p, 0).z
        };
        let squat = hip(Vec3::new(0.0, 0.0, -1.0), 1.0);
        let bow = hip(Vec3::new(0.0, -0.8, -0.6), 1.0);
        let guess = hip(Vec3::new(0.0, 0.0, -1.0), 0.0);
        assert!(squat < guess && guess < bow, "{squat} {guess} {bow}");
        assert!(bow - squat > 0.15);
    }

    /// O recuo e a mão do usuário no mesmo quadro: o braço cresce uma vez só.
    #[test]
    fn two_stretches_do_not_add_up() {
        let (mut b, p, t, arms) = body(0.25);
        let long = |b: &[Bone]| {
            let [u, f, h] = arms[1].map(|i| at(b, &p, i));
            u.distance(f) + f.distance(h)
        };
        let (whole, limbs) = (long(&b), t.limbs(&b, &arms));
        let neck = at(&b, &p, 5);
        let eye = Vec3::new(0.0, neck.y, neck.z + 0.2);
        t.settle(&mut b, &p, &arms, eye, ROOM, 1.0).unwrap();
        let far = at(&b, &p, arms[1][2]) + Vec3::new(0.0, 3.0, 0.0);
        limbs[1].extend(&mut b, &p, far).unwrap();
        assert!((long(&b) / whole - crate::limb::LONGER).abs() < 1e-3);
    }

    /// A pessoa a meio metro de onde centralizou: a cintura não sai do quadril, para nenhum lado.
    #[test]
    fn the_belly_never_stretches() {
        for way in [[0.0, 0.5], [0.0, -0.6], [0.5, 0.0], [-0.4, -0.4]] {
            let (mut b, p, t, arms) = body(0.1);
            let long = |b: &[Bone]| at(b, &p, 0).distance(at(b, &p, 1));
            let waist = long(&b);
            let neck = at(&b, &p, 5);
            let eye = neck + Vec3::new(way[0], way[1] + 0.3, 0.15);
            t.settle(&mut b, &p, &arms, eye, ROOM, 1.0).unwrap();
            assert!((long(&b) - waist).abs() < 1e-3, "{way:?}");
            let now = at(&b, &p, 5);
            let (x, y) = ROOM.fit(neck, eye);
            assert!(
                (now.x - x).abs() < 0.01 && (now.y - y).abs() < 0.01,
                "{now:?}"
            );
        }
    }

    #[test]
    fn the_whole_body_turns_around_the_eyes() {
        let (mut b, p, t, arms) = body(0.1);
        let eyes = Vec3::new(0.0, 0.2, 1.7);
        let (neck, hand) = (at(&b, &p, 5), at(&b, &p, arms[0][2]));
        t.turn(&mut b, &p, eyes, std::f32::consts::FRAC_PI_2)
            .unwrap();
        for (was, bone) in [(neck, 5), (hand, arms[0][2])] {
            let from = was - eyes;
            let want = eyes + Vec3::new(-from.y, from.x, from.z);
            assert!(at(&b, &p, bone).distance(want) < 1e-3);
        }
    }
}
