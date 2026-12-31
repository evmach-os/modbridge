//! Um braço que segue a mão da pessoa: ombro, cotovelo e pulso de um esqueleto qualquer, com o pulso no lugar pedido.
//!
//! Só contas sobre a lista de ossos: cada jogo diz quais são eles e de onde a pose vem.

use mb_vr::math::{Pose, Quat, Vec3};

/// Um osso na pose do jogo, contado a partir do osso pai.
#[repr(C, align(16))]
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Bone {
    pub position: [f32; 4],
    pub rotation: [f32; 4],
    pub scale: [f32; 4],
}

const _: () = assert!(size_of::<Bone>() == 48);

/// Mais fundo que isto na árvore de ossos não é um corpo.
const DEPTH: usize = 32;

/// O braço nunca fica reto: o cotovelo mantém uns 28 graus de dobra, como numa pessoa à vontade.
pub const STRETCH: f32 = 0.97;

/// A perna de quem está em pé.
const STRAIGHT: f32 = 0.999;

/// Quanto um braço pode crescer para a mão chegar ao lugar: o do V é mais curto que muitos. Mais que isto se nota, e então é
/// melhor a mão ficar a alguns centímetros.
pub const LONGER: f32 = 1.13;

/// Quanto a clavícula gira para levar o ombro à frente, em radianos: 30 graus, o que uma pessoa consegue.
const SHRUG: f32 = 0.52;

/// Ombro, cotovelo e pulso.
pub type Arm = [usize; 3];

/// Um osso contado a partir do corpo. `None` = a árvore ou a pose não faz sentido.
pub fn model(bones: &[Bone], parents: &[i16], bone: usize) -> Option<Pose> {
    let mut out = Pose::IDENTITY;
    let mut at = bone;
    for _ in 0..DEPTH {
        let b = bones.get(at)?;
        let [x, y, z, _] = b.position;
        let [i, j, k, r] = b.rotation;
        let length = i * i + j * j + k * k + r * r;
        if !(0.9..1.1).contains(&length) || !(x + y + z).is_finite() {
            return None;
        }
        out = Pose::new(Vec3::new(x, y, z), Quat::new(i, j, k, r)) * out;
        match usize::try_from(*parents.get(at)?) {
            Ok(parent) => at = parent,
            Err(_) => return Some(out),
        }
    }
    None
}

/// Põe um osso em `at`, contado a partir do corpo.
pub fn put(bones: &mut [Bone], parents: &[i16], bone: usize, at: Pose) -> Option<()> {
    let local = match usize::try_from(*parents.get(bone)?) {
        Ok(parent) => model(bones, parents, parent)?.inverse() * at,
        Err(_) => at,
    };
    let (p, q) = (local.position, local.rotation.normalized());
    if !p.is_finite() || !(q.x + q.y + q.z + q.w).is_finite() {
        return None;
    }
    let b = bones.get_mut(bone)?;
    b.position = [p.x, p.y, p.z, b.position[3]];
    b.rotation = [q.x, q.y, q.z, q.w];
    Some(())
}

/// Um braço como a animação o deixou. Tudo o que o alonga parte daqui: dois ajustes no mesmo quadro não se somam.
#[derive(Clone, Copy)]
pub struct Limb {
    pub arm: Arm,
    /// A clavícula. `None` = o ombro não se mexe.
    shoulder: Option<usize>,
    saved: [Option<Bone>; 4],
}

impl Limb {
    pub fn new(bones: &[Bone], arm: Arm, shoulder: Option<usize>) -> Self {
        let [a, b, c] = arm;
        Self {
            arm,
            shoulder,
            saved: [shoulder, Some(a), Some(b), Some(c)].map(|i| bones.get(i?).copied()),
        }
    }

    /// Prepara o braço para chegar a `to`, contado a partir do corpo: o ombro vai à frente, e só o que ainda faltar o estica.
    pub fn extend(&self, bones: &mut [Bone], parents: &[i16], to: Vec3) -> Option<()> {
        let [a, b, c] = self.arm;
        for (i, bone) in [self.shoulder, Some(a), Some(b), Some(c)]
            .into_iter()
            .zip(self.saved)
        {
            if let Some((i, bone)) = i.zip(bone) {
                *bones.get_mut(i)? = bone;
            }
        }
        if let Some(shoulder) = self.shoulder {
            shrug(bones, parents, shoulder, self.arm, to)?;
        }
        lengthen(bones, parents, self.arm, to)
    }

    /// Leva o pulso a `to`, por cima da animação: `weight` 0 = como ela o deixou, 1 = no lugar. No meio, cada osso fica entre os dois.
    pub fn follow(
        &self,
        bones: &mut [Bone],
        parents: &[i16],
        to: Pose,
        pole: Vec3,
        weight: f32,
    ) -> Option<()> {
        let all = [self.shoulder]
            .into_iter()
            .flatten()
            .chain(self.arm)
            .map(|i| Some((i, *bones.get(i)?)))
            .collect::<Option<Vec<_>>>()?;
        self.extend(bones, parents, to.position)?;
        let there = reach_toward(bones, parents, self.arm, to, pole);
        let weight = there.map_or(0.0, |_| weight.clamp(0.0, 1.0));
        for (i, was) in all {
            let bone = &mut bones[i];
            for (now, was) in bone.position.iter_mut().zip(was.position) {
                *now = was + (*now - was) * weight;
            }
            let q = mix(quat(was.rotation), quat(bone.rotation), weight);
            bone.rotation = [q.x, q.y, q.z, q.w];
        }
        there.map(|_| ())
    }
}

/// Gira a clavícula só o bastante para o braço alcançar `to`, até [`SHRUG`].
fn shrug(bones: &mut [Bone], parents: &[i16], shoulder: usize, arm: Arm, to: Vec3) -> Option<()> {
    let at = model(bones, parents, shoulder)?;
    let [a, b, c] = arm.map(|i| model(bones, parents, i));
    let (a, b, c) = (a?.position, b?.position, c?.position);
    let whole = (a.distance(b) + b.distance(c)) * STRETCH;
    if a.distance(to) <= whole {
        return Some(());
    }
    let bone = a - at.position;
    let Some((from, want)) = bone.normalized().zip((to - at.position).normalized()) else {
        return Some(());
    };
    let angle = from.dot(want).clamp(-1.0, 1.0).acos();
    if angle < 1e-3 {
        return Some(());
    }
    let full = between(from, want);
    let turn = |part: f32| mix(Quat::IDENTITY, full, part);
    // O menor giro que alcança: a distância só diminui no caminho.
    let (mut low, mut high) = (0.0, (SHRUG / angle).min(1.0));
    for _ in 0..8 {
        let middle = (low + high) / 2.0;
        let there = at.position + turn(middle).rotate(bone);
        if there.distance(to) > whole {
            low = middle;
        } else {
            high = middle;
        }
    }
    let rotation = (turn(high) * at.rotation).normalized();
    put(bones, parents, shoulder, Pose::new(at.position, rotation))
}

/// Estica o braço o quanto falta para chegar a `to`, até [`LONGER`] vezes. Perto, não muda nada.
fn lengthen(bones: &mut [Bone], parents: &[i16], [upper, fore, hand]: Arm, to: Vec3) -> Option<()> {
    let [a, b, c] = [upper, fore, hand].map(|i| model(bones, parents, i));
    let (a, b, c) = (a?.position, b?.position, c?.position);
    let whole = (a.distance(b) + b.distance(c)) * STRETCH;
    let more = (a.distance(to) / whole).clamp(1.0, LONGER);
    if more > 1.0 {
        for bone in [fore, hand] {
            for v in &mut bones[bone].position[..3] {
                *v *= more;
            }
        }
    }
    Some(())
}

/// Leva o pulso até `target`. Devolve até onde ele chegou.
pub fn reach(bones: &mut [Bone], parents: &[i16], arm: Arm, target: Pose) -> Option<Vec3> {
    reach_within(bones, parents, arm, target, STRETCH)
}

/// Idem, com o membro reto até `most` do tamanho dele.
pub fn reach_within(
    bones: &mut [Bone],
    parents: &[i16],
    arm: Arm,
    target: Pose,
    most: f32,
) -> Option<Vec3> {
    solve(bones, parents, arm, target, most, None)
}

/// Como [`reach`], com o cotovelo para o lado de `pole` (ver [`hanging`]), e não para onde a animação o deixou: na pose de mira de muitos
/// jogos ele está erguido, e a manga taparia a arma de quem olha de dentro da cabeça.
pub fn reach_toward(
    bones: &mut [Bone],
    parents: &[i16],
    arm: Arm,
    target: Pose,
    pole: Vec3,
) -> Option<Vec3> {
    solve(bones, parents, arm, target, STRETCH, Some(pole))
}

/// Uma perna: o pé vai a `target`, com o joelho para o lado de `pole`. Em pé ela fica quase reta, ao contrário do braço.
pub fn step_to(
    bones: &mut [Bone],
    parents: &[i16],
    leg: Arm,
    target: Pose,
    pole: Vec3,
) -> Option<Vec3> {
    solve(bones, parents, leg, target, STRAIGHT, Some(pole))
}

/// Para onde cai o cotovelo de quem segura algo à frente: para baixo, um pouco para fora e para trás. `shoulder` é o deste braço e `other`, o
/// do outro.
pub fn hanging(shoulder: Vec3, other: Vec3, up: Vec3, right: bool) -> Vec3 {
    let out = shoulder - other;
    let out = (out - up * out.dot(up)).normalized().unwrap_or(Vec3::ZERO);
    let ahead = up.cross(out) * if right { 1.0 } else { -1.0 };
    out * 0.45 - up - ahead * 0.2
}

fn solve(
    bones: &mut [Bone],
    parents: &[i16],
    arm: Arm,
    target: Pose,
    most: f32,
    pole: Option<Vec3>,
) -> Option<Vec3> {
    let [shoulder, elbow, wrist] = [0, 1, 2].map(|i| model(bones, parents, arm[i]));
    let (shoulder, elbow, wrist) = (shoulder?, elbow?, wrist?);
    let (upper, fore) = (
        elbow.position - shoulder.position,
        wrist.position - elbow.position,
    );
    let (a, b) = (upper.length(), fore.length());
    let way = target.position - shoulder.position;
    let line = way.normalized()?;
    if !target.position.is_finite() || a < 0.01 || b < 0.01 {
        return None;
    }
    let far = way.length().clamp((a - b).abs() + 0.01, (a + b) * most);
    // Sem outro pedido, o cotovelo fica do lado em que a animação o deixou.
    let side = |v: Vec3| (v - line * v.dot(line)).normalized();
    let side = (pole.and_then(side))
        .or_else(|| side(upper))
        .or_else(|| side(Vec3::new(0.0, 0.0, -1.0)))?;
    let along = (a * a - b * b + far * far) / (2.0 * far);
    let out = (a * a - along * along).max(0.0).sqrt();
    let new_elbow = line * along + side * out;
    let end = line * far;

    let turn = between(upper.normalized()?, new_elbow.normalized()?);
    let new_upper = turn * shoulder.rotation;
    let bent = turn.rotate(fore).normalized()?;
    let new_fore = between(bent, (end - new_elbow).normalized()?) * turn * elbow.rotation;
    let parent = shoulder.rotation * quat(bones[arm[0]].rotation).conjugate();
    let new = [
        parent.conjugate() * new_upper,
        new_upper.conjugate() * new_fore,
        new_fore.conjugate() * target.rotation,
    ]
    .map(Quat::normalized);
    if !new.iter().all(|q| (q.x + q.y + q.z + q.w).is_finite()) {
        return None;
    }
    for (bone, q) in arm.into_iter().zip(new) {
        bones[bone].rotation = [q.x, q.y, q.z, q.w];
    }
    Some(shoulder.position + end)
}

pub fn quat([x, y, z, w]: [f32; 4]) -> Quat {
    Quat::new(x, y, z, w)
}

/// O menor giro que leva `a` até `b` (os dois com tamanho 1).
pub fn between(a: Vec3, b: Vec3) -> Quat {
    let d = a.dot(b);
    if d < -0.9999 {
        // Opostos: qualquer eixo perpendicular serve.
        let axis = if a.x.abs() < 0.9 {
            Vec3::new(1.0, 0.0, 0.0)
        } else {
            Vec3::new(0.0, 1.0, 0.0)
        };
        let c = a.cross(axis);
        return Quat::new(c.x, c.y, c.z, 0.0).normalized();
    }
    let c = a.cross(b);
    Quat::new(c.x, c.y, c.z, 1.0 + d).normalized()
}

/// Entre dois giros próximos, pelo caminho curto.
pub fn mix(a: Quat, b: Quat, t: f32) -> Quat {
    let same = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
    let s = if same < 0.0 { -t } else { t };
    Quat::new(
        a.x * (1.0 - t) + b.x * s,
        a.y * (1.0 - t) + b.y * s,
        a.z * (1.0 - t) + b.z * s,
        a.w * (1.0 - t) + b.w * s,
    )
    .normalized()
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Corpo, clavícula, braço, antebraço e mão, com o cotovelo dobrado.
    fn body() -> (Vec<Bone>, Vec<i16>, Limb) {
        let x = Vec3::new(1.0, 0.0, 0.0);
        let bone = |p: [f32; 3], angle: f32| {
            let q = Quat::from_axis_angle(x, angle);
            Bone {
                position: [p[0], p[1], p[2], 1.0],
                rotation: [q.x, q.y, q.z, q.w],
                scale: [1.0; 4],
            }
        };
        let bones = vec![
            bone([0.0, 0.0, 1.0], 0.0),
            bone([0.05, 0.0, 0.4], 0.0),
            bone([0.12, 0.0, 0.0], -0.9),
            bone([0.0, 0.29, 0.0], 0.9),
            bone([0.0, 0.27, 0.0], 0.0),
        ];
        let limb = Limb::new(&bones, [2, 3, 4], Some(1));
        (bones, vec![-1, 0, 1, 2, 3], limb)
    }

    #[test]
    fn the_elbow_never_goes_straight() {
        let (start, parents, limb) = body();
        for ahead in [0.3, 0.5, 0.6, 0.7, 3.0] {
            let mut bones = start.clone();
            let to = Pose::new(Vec3::new(0.17, ahead, 1.3), Quat::IDENTITY);
            limb.extend(&mut bones, &parents, to.position).unwrap();
            let end = reach(&mut bones, &parents, limb.arm, to).unwrap();
            let [a, b, c] = limb
                .arm
                .map(|i| model(&bones, &parents, i).unwrap().position);
            let bend = (b - a)
                .normalized()
                .unwrap()
                .dot((c - b).normalized().unwrap());
            assert!(bend.acos().to_degrees() > 25.0, "{ahead}: {bend}");
            assert!(ahead > 0.6 || end.distance(to.position) < 1e-3, "{ahead}");
        }
    }

    #[test]
    fn an_arm_goes_little_by_little_from_the_animation_to_the_hand() {
        let (start, parents, limb) = body();
        let to = Pose::new(Vec3::new(0.2, 0.4, 1.2), Quat::from_yaw(0.4));
        let wrist = |weight| {
            let mut bones = start.clone();
            let pole = Vec3::new(0.3, 0.0, -1.0);
            limb.follow(&mut bones, &parents, to, pole, weight).unwrap();
            model(&bones, &parents, limb.arm[2]).unwrap()
        };
        let was = model(&start, &parents, limb.arm[2]).unwrap().position;
        assert!(wrist(0.0).position.distance(was) < 1e-4);
        let there = wrist(1.0);
        assert!(there.position.distance(to.position) < 1e-3);
        let ahead = there.rotation.rotate(Vec3::FORWARD);
        assert!(ahead.distance(to.rotation.rotate(Vec3::FORWARD)) < 1e-3);
        let far = |w| wrist(w).position.distance(to.position);
        assert!(far(0.1) < far(0.0) && far(0.9) < far(0.5) && far(0.5) < far(0.1));
    }

    #[test]
    fn a_raised_elbow_comes_down_and_out_of_the_way() {
        let (_, parents, limb) = body();
        let up = Vec3::new(0.0, 0.0, 1.0);
        for right in [false, true] {
            let side = if right { 1.0 } else { -1.0 };
            for (x, ahead, high) in [(0.05, 0.4, 1.45), (0.2, 0.3, 1.1), (0.15, 0.5, 1.4)] {
                let (mut bones, _, _) = body();
                bones[1].position[0] *= side;
                bones[2].position[0] *= side;
                // A animação deixa o cotovelo no alto.
                let q = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), 1.2);
                bones[2].rotation = [q.x, q.y, q.z, q.w];
                let at = |bones: &[Bone], i| model(bones, &parents, i).unwrap().position;
                let shoulder = at(&bones, limb.arm[0]);
                let other = Vec3::new(-shoulder.x, shoulder.y, shoulder.z);
                let to = Pose::new(Vec3::new(x * side, ahead, high), Quat::IDENTITY);
                let pole = hanging(shoulder, other, up, right);
                let end = reach_toward(&mut bones, &parents, limb.arm, to, pole).unwrap();
                let elbow = at(&bones, limb.arm[1]);
                let middle = (shoulder + end) * 0.5;
                assert!(
                    end.distance(to.position) < 1e-3,
                    "{x} {ahead} {high}: {end:?}"
                );
                assert!(elbow.z < middle.z - 0.05, "{x} {ahead} {high}: {elbow:?}");
                assert!(
                    (elbow.x - middle.x) * side > 0.0,
                    "{x} {ahead} {high}: {elbow:?}"
                );
                assert!(elbow.distance(shoulder) - 0.29 < 1e-3);
            }
        }
    }

    #[test]
    fn too_far_the_arm_points_there() {
        let (mut bones, parents, limb) = body();
        let shoulder = model(&bones, &parents, limb.arm[0]).unwrap().position;
        let t = Pose::new(shoulder + Vec3::new(0.0, 3.0, 0.0), Quat::IDENTITY);
        let end = reach(&mut bones, &parents, limb.arm, t).unwrap();
        assert!(
            end.distance(shoulder + Vec3::new(0.0, 0.56 * STRETCH, 0.0)) < 1e-3,
            "{end:?}"
        );
    }
}
