//! O corpo da pessoa no do personagem: o que o headset ou os rastreadores veem entra no lugar das nossas contas, na medida
//! do peso de cada parte. Com peso zero, nada muda.
//!
//! | Parte vista | Onde entra |
//! | --- | --- |
//! | tronco virado | [`crate::body::Body::step`] |
//! | do pescoço ao quadril | [`Person::hip`], [`crate::torso::Torso::settle_as`] |
//! | cotovelos e joelhos | [`swivel`] |
//! | pés | [`crate::gait::Gait::step_as`], só parado no analógico |

use mb_vr::body::{self, Part};
use mb_vr::coords::EngineAxes;
use mb_vr::math::{Pose, Quat, Vec3};

use crate::limb::{Arm, Bone, model, put};

/// O corpo da pessoa a partir do corpo do personagem, nos eixos dele.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Person {
    /// Do pescoço ao quadril: direção.
    pub spine: Part,
    pub elbows: [Part; 2],
    pub knees: [Part; 2],
    /// Do quadril a cada tornozelo; para cima, a altura do pé. Em metros da pessoa.
    pub feet: [Part; 2],
    pub toes: [Part; 2],
    /// Do chão ao quadril da pessoa em pé, em metros.
    pub leg: f32,
}

/// Os pés da pessoa, nas medidas do personagem.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Steps {
    /// Do quadril a cada pé, no plano, e a altura dele.
    pub feet: [Vec3; 2],
    /// Para onde cada pé aponta. `None` = para a frente do corpo.
    pub toes: [Option<Vec3>; 2],
}

/// O pé do personagem não vai mais longe que isto do quadril, em metros.
const FAR: f32 = 0.6;
const HIGH: f32 = 0.5;

impl Person {
    /// `turn`: do espaço do headset, já nos eixos do jogo, para o corpo do personagem.
    pub fn new(seen: &body::Body, axes: &EngineAxes, turn: Quat) -> Self {
        let part = |p: Part| Part {
            value: turn.rotate(axes.direction_to_engine(p.value)),
            weight: p.weight,
        };
        Self {
            spine: Part {
                value: part(seen.spine).value.normalized().unwrap_or(Vec3::ZERO),
                weight: seen.spine.weight,
            },
            elbows: seen.elbows.map(part),
            knees: seen.knees.map(part),
            feet: seen.feet.map(part),
            toes: seen.toes.map(part),
            leg: seen.leg,
        }
    }

    /// Quanto o quadril anda no plano. `by`: pela nossa conta; `need`: quanto o pescoço anda; `hip` e `neck`: na animação.
    pub fn hip(&self, by: Vec3, need: Vec3, hip: Vec3, neck: Vec3) -> Vec3 {
        let under = self.spine.value * hip.distance(neck);
        let to = need + under - (hip - neck);
        let to = Vec3::new(to.x, to.y, 0.0);
        let far = to.length();
        let to = to * (crate::gait::LEASH / far.max(crate::gait::LEASH));
        by.lerp(to, self.spine.weight)
    }

    /// Os pés, se os dois são vistos. `leg`: do chão ao quadril do personagem em pé.
    pub fn steps(&self, leg: f32) -> Option<Steps> {
        if self.feet.iter().any(|f| f.weight < 0.5) || self.leg < 0.3 {
            return None;
        }
        let scale = leg / self.leg;
        let feet = self.feet.map(|f| {
            let p = f.value * scale;
            let far = p.x.hypot(p.y);
            let near = FAR / far.max(FAR);
            Vec3::new(p.x * near, p.y * near, p.z.clamp(0.0, HIGH))
        });
        let toes = self.toes.map(|t| (t.weight > 0.5).then_some(t.value));
        Some(Steps { feet, toes })
    }
}

/// Um membro mais reto que isto, em metros do meio dele à linha, não tem lado; e em quanto isso muda.
const STRAIGHT: f32 = 0.02;
const FADE: f32 = 0.03;
/// Mais que isto o ombro não gira.
const MOST: f32 = 2.0;

/// Gira um membro em volta da linha da raiz à ponta até o meio dele (cotovelo ou joelho) apontar para `side`, a partir do
/// corpo. A ponta não sai do lugar.
pub fn swivel(
    bones: &mut [Bone],
    parents: &[i16],
    limb: Arm,
    side: Vec3,
    weight: f32,
) -> Option<()> {
    if weight <= 0.0 {
        return Some(());
    }
    let [root, middle, end] = limb.map(|i| model(bones, parents, i));
    let (root, middle, end) = (root?, middle?, end?);
    let Some(line) = (end.position - root.position).normalized() else {
        return Some(());
    };
    let across = |v: Vec3| v - line * v.dot(line);
    let (now, want) = (across(middle.position - root.position), across(side));
    let bent = ((now.length() - STRAIGHT) / FADE).clamp(0.0, 1.0);
    // Quase na linha do membro, o lado pedido não diz nada.
    let clear = ((want.length() - 0.2) / 0.2).clamp(0.0, 1.0);
    let angle = now.cross(want).dot(line).atan2(now.dot(want));
    let angle = angle.clamp(-MOST, MOST) * bent * clear * weight.min(1.0);
    if !angle.is_finite() || angle.abs() < 1e-4 {
        return Some(());
    }
    let turned = (Quat::from_axis_angle(line, angle) * root.rotation).normalized();
    put(bones, parents, limb[0], Pose::new(root.position, turned))?;
    put(bones, parents, limb[2], end)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn limb(bend: f32) -> (Vec<Bone>, Vec<i16>) {
        let bone = |p: [f32; 3], angle: f32| {
            let q = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), angle);
            Bone {
                position: [p[0], p[1], p[2], 1.0],
                rotation: [q.x, q.y, q.z, q.w],
                scale: [1.0; 4],
            }
        };
        let bones = vec![
            bone([0.2, 0.0, 1.4], 0.3),
            bone([0.0, 0.3, 0.0], bend),
            bone([0.0, 0.27, 0.0], 0.4),
        ];
        (bones, vec![-1, 0, 1])
    }

    fn at(b: &[Bone], p: &[i16], i: usize) -> Pose {
        model(b, p, i).unwrap()
    }

    #[test]
    fn the_elbow_turns_and_the_wrist_stays() {
        for side in [
            Vec3::new(1.0, 0.0, 0.0),
            Vec3::new(-0.7, 0.0, -0.7),
            Vec3::new(0.3, 0.1, -0.9),
        ] {
            let (mut b, p) = limb(0.9);
            let (root, end) = (at(&b, &p, 0), at(&b, &p, 2));
            swivel(&mut b, &p, [0, 1, 2], side, 1.0).unwrap();
            let now = at(&b, &p, 2);
            assert!(now.position.distance(end.position) < 1e-4);
            let q = now.rotation * end.rotation.conjugate();
            assert!(q.w.abs() > 0.9999, "a mão girou: {q:?}");
            let line = (end.position - root.position).normalized().unwrap();
            let across = |v: Vec3| (v - line * v.dot(line)).normalized().unwrap();
            let out = across(at(&b, &p, 1).position - root.position);
            assert!(out.distance(across(side)) < 1e-3, "{out:?} {side:?}");
        }
    }

    #[test]
    fn no_weight_a_straight_limb_and_a_useless_side_change_nothing() {
        let side = Vec3::new(1.0, 0.0, 0.0);
        let (mut b, p) = limb(0.9);
        let was = b.clone();
        swivel(&mut b, &p, [0, 1, 2], side, 0.0).unwrap();
        let line = at(&b, &p, 2).position - at(&b, &p, 0).position;
        swivel(&mut b, &p, [0, 1, 2], line, 1.0).unwrap();
        swivel(&mut b, &p, [0, 1, 2], Vec3::new(f32::NAN, 0.0, 0.0), 1.0).unwrap();
        assert_eq!(b, was);
        let (mut b, p) = limb(0.02);
        let was = b.clone();
        swivel(&mut b, &p, [0, 1, 2], side, 1.0).unwrap();
        assert_eq!(b, was);
    }

    fn standing() -> body::Body {
        let sure = |x, y, z| Part {
            value: Vec3::new(x, y, z),
            weight: 1.0,
        };
        body::Body {
            spine: sure(0.0, -0.5, 0.0),
            feet: [sure(-0.1, 0.0, 0.0), sure(0.1, 0.2, -0.3)],
            toes: [sure(0.0, 0.0, -1.0), Part::default()],
            leg: 0.9,
            ..Default::default()
        }
    }

    /// Direita, cima e frente do headset são X, Z e Y do personagem, e o corpo já virado desconta o giro.
    #[test]
    fn the_person_faces_the_way_the_character_does() {
        let turn = Quat::from_axis_angle(Vec3::new(0.0, 0.0, 1.0), -0.5);
        let mut seen = standing();
        let ahead = Quat::from_yaw(0.5);
        seen.feet[1].value = ahead.rotate(seen.feet[1].value);
        let p = Person::new(&seen, &EngineAxes::Z_UP, turn);
        let foot = p.steps(1.8).unwrap().feet[1];
        assert!(
            foot.distance(Vec3::new(0.2, 0.6, 0.4) * 1.0) < 0.06,
            "{foot:?}"
        );
        assert!((foot.x / foot.y - 1.0 / 3.0).abs() < 1e-3);
        assert!(p.spine.value.distance(Vec3::new(0.0, 0.0, -1.0)) < 1e-4);
    }

    #[test]
    fn one_unseen_foot_leaves_both_to_us() {
        let mut seen = standing();
        seen.feet[0].weight = 0.3;
        let p = Person::new(&seen, &EngineAxes::Z_UP, Quat::IDENTITY);
        assert_eq!(p.steps(1.0), None);
    }

    #[test]
    fn the_hip_stays_behind_who_bows() {
        let (hip, neck) = (Vec3::new(0.0, 0.0, 1.0), Vec3::new(0.0, 0.0, 1.5));
        let need = Vec3::new(0.0, 0.4, 0.0);
        let mut seen = standing();
        seen.spine.value = Vec3::new(0.0, -0.3, 0.4);
        let p = Person::new(&seen, &EngineAxes::Z_UP, Quat::IDENTITY);
        // Curvado: a cabeça foi 40 cm à frente, e o quadril fica.
        assert!(p.hip(need, need, hip, neck).length() < 1e-3);
        seen.spine.weight = 0.0;
        let p = Person::new(&seen, &EngineAxes::Z_UP, Quat::IDENTITY);
        assert_eq!(p.hip(need, need, hip, neck), need);
    }
}
