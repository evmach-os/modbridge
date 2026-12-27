//! A mira do teste do olho principal: com os dois olhos abertos, a pessoa cobre um alvo distante com a ponta do controle.
//! Sem perceber, ela usa o olho principal: a linha do alvo até o controle, continuada para trás, passa por ele.
//!
//! Quem mostra o alvo e a ponta do controle somos nós, então não importa se o jogo mostra as mãos.

use mb_vr::head::Eyes;
use mb_vr::math::{Fov, Pose, Vec3};
use mb_vr::{Eye, InputState};

/// Mais perto do rosto que isto, em metros, não é mirar.
const NEAREST: f32 = 0.15;
/// Parte da distância do meio até o olho em que não dá para dizer qual é.
const MIDDLE: f32 = 0.35;
/// Até onde a linha ainda é uma mira, na mesma medida.
const FARTHEST: f32 = 2.2;
/// Longe o bastante para os dois olhos verem o alvo no mesmo lugar, em metros.
pub const FAR: f32 = 1000.0;

fn middle(eyes: &Eyes) -> Vec3 {
    let [a, b] = eyes.views.map(|v| v.pose.position);
    a.lerp(b, 0.5)
}

/// O alvo: em frente, na altura dos olhos.
pub fn target(eyes: &Eyes) -> Option<Vec3> {
    let ahead = eyes.views[0].pose.rotation.rotate(Vec3::FORWARD);
    Vec3::new(ahead.x, 0.0, ahead.z).normalized()
}

/// A ponta do controle que está na frente do rosto, o mais perto da linha do alvo.
pub fn tip(eyes: &Eyes, input: &InputState, target: Vec3) -> Option<Vec3> {
    let off = |p: Vec3| {
        let from = p - middle(eyes);
        let along = from.dot(target);
        (along > NEAREST).then(|| (from - target * along).length() / along)
    };
    input
        .hands
        .iter()
        .filter_map(|h| Some(h.aim.or(h.grip.map(|g| g.pose))?.position))
        .filter_map(|p| Some((p, off(p)?)))
        .min_by(|a, b| a.1.total_cmp(&b.1))
        .map(|(p, _)| p)
}

/// O olho por onde passa a linha. `None` = ela não passa por nenhum, ou passa no meio.
pub fn eye(eyes: &Eyes, tip: Vec3, target: Vec3) -> Option<Eye> {
    let from = tip - middle(eyes);
    let right = target.cross(Vec3::UP).normalized()?;
    let [a, b] = eyes.views.map(|v| v.pose.position);
    let side = from.dot(right) / (a.distance(b) / 2.0);
    (from.dot(target) > NEAREST && (MIDDLE..FARTHEST).contains(&side.abs()))
        .then(|| Eye::BOTH[usize::from(side > 0.0)])
}

/// Onde um ponto aparece para um olho: tangentes para a direita e para cima.
pub fn seen_from(eye: Pose, point: Vec3) -> Option<[f32; 2]> {
    let p = eye.inverse().transform_point(point);
    (p.z < -0.05).then(|| [p.x / -p.z, p.y / -p.z])
}

/// Os lados de um campo de visão, em tangentes: esquerda, cima, e quanto anda por ponto para a direita e para baixo.
pub fn tangents(fov: Fov, (width, height): (u32, u32)) -> [f32; 4] {
    let [l, r, u, d] = [fov.left, fov.right, fov.up, fov.down].map(f32::tan);
    [l, u, (r - l) / width as f32, (d - u) / height as f32]
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::math::Quat;
    use mb_vr::{HandInput, View};

    #[test]
    fn a_linha_diz_o_olho() {
        // Uma pessoa virada para o lado e olhando um pouco para baixo.
        let head = Pose::new(
            Vec3::new(0.3, 0.1, -0.2),
            Quat::from_yaw(0.7) * Quat::from_axis_angle(Vec3::RIGHT, -0.2),
        );
        let eyes = Eyes {
            views: [-0.032, 0.032].map(|x| View {
                pose: head * Pose::new(Vec3::new(x, 0.0, 0.0), Quat::IDENTITY),
                fov: mb_vr::fake::quest3_fov(true),
            }),
            main: Eye::Right,
        };
        let far = target(&eyes).unwrap();
        assert!(far.y == 0.0 && (far.length() - 1.0).abs() < 1e-5);
        for e in Eye::BOTH {
            let from = eyes.views[e.index()].pose.position;
            // A outra mão, abaixada, não conta.
            let hand = |p| HandInput {
                aim: Some(Pose::new(p, Quat::IDENTITY)),
                ..Default::default()
            };
            let input = InputState {
                hands: [
                    hand(from + far * 0.2 + Vec3::new(0.0, -0.8, 0.0)),
                    hand(from + far * 0.55),
                ],
            };
            let tip = tip(&eyes, &input, far).unwrap();
            assert_eq!(super::eye(&eyes, tip, far), Some(e));
            // Para esse olho, e só para ele, a ponta cobre o alvo.
            let apart = |i: usize| {
                let at = eyes.views[i].pose;
                let a = seen_from(at, tip).unwrap();
                let b = seen_from(at, at.position + far * FAR).unwrap();
                (a[0] - b[0]).hypot(a[1] - b[1])
            };
            assert!(apart(e.index()) < 1e-3 && apart(1 - e.index()) > 0.08);
        }
        let middle = middle(&eyes);
        assert_eq!(super::eye(&eyes, middle + far * 0.5, far), None, "no meio");
        let aside = far.cross(Vec3::UP) * 0.2;
        assert_eq!(super::eye(&eyes, middle + far * 0.5 + aside, far), None);
        assert_eq!(tip(&eyes, &InputState::default(), far), None);
    }
}
