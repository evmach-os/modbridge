//! O HUD no pulso, como um relógio: aparece quando as costas da mão estão viradas para a pessoa e ela olha para lá.
//!
//! O jogo diz que pedaços do HUD vão para o relógio ([`Patch`]); eles saem da tela, e o resto continua nela.

use std::time::Instant;

use mb_vr::Eye;
use mb_vr::math::{Pose, Vec3};
use mb_vr::runtime::InputState;

/// Um pedaço do HUD: canto, largura e altura, de 0 a 1, na camada e no mostrador.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Patch {
    pub from: [f32; 4],
    pub to: [f32; 4],
    /// O que há nele começa na esquerda do lugar, mesmo que o jogo o alinhe à direita. Só o primeiro assim vale.
    pub flush: bool,
}

/// Os pedaços que o pintor aceita.
pub const PATCHES: usize = 8;

/// O mostrador, em metros.
pub const SIZE: [f32; 2] = [0.2, 0.2];
/// Do punho do controle ao pulso, e do pulso ao mostrador.
const BACK: f32 = 0.10;
const ABOVE: f32 = 0.06;
/// Mais longe que um braço dobrado ninguém lê o pulso.
const REACH: f32 = 0.75;
/// Entre as costas da mão e o olho, e entre o olhar e o pulso, em graus: para aparecer, e para sumir.
const FACING: [f32; 2] = [50.0, 62.0];
const LOOKING: [f32; 2] = [25.0, 35.0];
/// Aparecer ou sumir, em segundos.
const FADE: f32 = 0.15;

/// O mostrador à vista, no espaço da sessão.
#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) struct Dial {
    center: Vec3,
    right: Vec3,
    up: Vec3,
    /// De 0 a 1.
    shown: f32,
}

#[derive(Debug, Default)]
pub(crate) struct Glance {
    on: bool,
    shown: f32,
    last: Option<(Instant, Dial)>,
}

impl Glance {
    /// `hand`: a que não segura a arma. `None` = nada à vista.
    pub(crate) fn step(
        &mut self,
        now: Instant,
        head: Option<Pose>,
        input: &InputState,
        hand: Eye,
    ) -> Option<Dial> {
        let seen = head.and_then(|head| look(head, input, hand, usize::from(self.on)));
        self.on = seen.is_some();
        let dt = self
            .last
            .map_or(0.0, |(at, _)| (now - at).as_secs_f32().min(0.1));
        let way = if self.on { dt } else { -dt };
        self.shown = (self.shown + way / FADE).clamp(0.0, 1.0);
        // Ao sumir, fica onde estava.
        let dial = seen.or(self.last.map(|(_, dial)| dial))?;
        self.last = Some((now, dial));
        if !self.on && self.shown <= 0.0 {
            self.last = None;
        }
        (self.shown > 0.0).then_some(Dial {
            shown: self.shown,
            ..dial
        })
    }
}

/// O mostrador, se a pessoa olha para o pulso. `slack`: 1 = já estava olhando.
fn look(head: Pose, input: &InputState, hand: Eye, slack: usize) -> Option<Dial> {
    let left = hand == Eye::Left;
    let held = &input.hands[usize::from(!left)];
    let (grip, aim) = (held.grip?.pose, held.aim?);
    let wrist = grip.position + aim.rotation.rotate(Vec3::new(0.0, 0.0, BACK));
    let back = aim
        .rotation
        .rotate(Vec3::new(if left { -1.0 } else { 1.0 }, 0.0, 0.0));
    let to_eye = head.position - wrist;
    let near = to_eye.length() < REACH;
    let to_eye = to_eye.normalized()?;
    let within = |a: Vec3, b: Vec3, degrees: [f32; 2]| a.dot(b) > degrees[slack].to_radians().cos();
    let forward = head.rotation.rotate(Vec3::new(0.0, 0.0, -1.0));
    if !(near && within(back, to_eye, FACING) && within(forward, -to_eye, LOOKING)) {
        return None;
    }
    // Virado para o olho e em pé para quem lê, seja qual for o ângulo do braço.
    let right = head.rotation.rotate(Vec3::UP).cross(to_eye).normalized()?;
    Some(Dial {
        center: wrist + to_eye * ABOVE,
        right,
        up: to_eye.cross(right),
        shown: 0.0,
    })
}

impl Dial {
    /// Da direção vista (x, y, 1, em tangentes) para o mostrador, em três linhas: `(a, b, w)`, com o ponto em `(a, b) / w` e
    /// `w` positivo à frente. O quarto valor da primeira é quanto ele aparece.
    pub(crate) fn seen_by(&self, eye: Pose) -> [[f32; 4]; 3] {
        let back = eye.rotation.conjugate();
        let c = eye.inverse().transform_point(self.center);
        let [r, u] = [self.right, self.up].map(|v| back.rotate(v));
        // Do olho para o mostrador.
        let n = u.cross(r);
        let k = c.dot(n);
        let a = (r * k - n * c.dot(r)) * (1.0 / SIZE[0]) + n * 0.5;
        let b = n * 0.5 - (u * k - n * c.dot(u)) * (1.0 / SIZE[1]);
        let row = |v: Vec3, last: f32| [v.x, v.y, -v.z, last];
        [row(a, self.shown), row(b, 0.0), row(n, 0.0)]
    }
}

/// Qual deles começa na esquerda, contando de 1. 0 = nenhum.
pub(crate) fn flush(patches: &[Patch]) -> f32 {
    let at = patches.iter().take(PATCHES).position(|p| p.flush);
    at.map_or(0.0, |i| (i + 1) as f32)
}

/// Como o pintor os recebe: canto, largura e altura em 8 bits cada, da camada e do mostrador.
pub(crate) fn packed(patches: &[Patch]) -> [[u32; 2]; PATCHES] {
    let pack =
        |r: [f32; 4]| u32::from_le_bytes(r.map(|v| (v.clamp(0.0, 1.0) * 255.0).round() as u8));
    let mut all = [[0; 2]; PATCHES];
    for (to, p) in all.iter_mut().zip(patches) {
        *to = [pack(p.from), pack(p.to)];
    }
    all
}

#[cfg(test)]
mod tests {
    use std::time::Duration;

    use mb_vr::math::Quat;
    use mb_vr::runtime::{Grip, HandInput};

    use super::*;

    /// A mão esquerda à frente do peito. `roll`: quanto ela gira em torno do antebraço, em graus; 0 = palma para dentro.
    fn hands(roll: f32) -> InputState {
        // O antebraço cruza o peito: a mão aponta para a direita.
        let across = Quat::from_axis_angle(Vec3::UP, -90f32.to_radians());
        let turn = Quat::from_axis_angle(Vec3::new(0.0, 0.0, 1.0), roll.to_radians());
        let pose = Pose::new(Vec3::new(0.05, 1.35, -0.32), across * turn);
        let mut input = InputState::default();
        input.hands[0] = HandInput {
            grip: Some(Grip {
                pose,
                velocity: None,
                angular_velocity: None,
            }),
            aim: Some(pose),
            ..Default::default()
        };
        input
    }

    fn head(down: f32) -> Pose {
        let turn = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), -down.to_radians());
        Pose::new(Vec3::new(0.0, 1.6, 0.0), turn)
    }

    #[test]
    fn it_shows_only_with_the_back_of_the_hand_and_the_eyes_on_it() {
        // Com o braço cruzado, as costas da mão ficam para a frente; girar 180 graus as vira para o peito.
        let shows = |down, roll, slack| look(head(down), &hands(roll), Eye::Left, slack).is_some();
        let facing = (0..360)
            .step_by(5)
            .filter(|r| shows(38.0, *r as f32, 0))
            .count();
        assert!((10..=21).contains(&facing), "{facing}");
        let best = (0..360)
            .step_by(5)
            .map(|r| r as f32)
            .filter(|r| shows(38.0, *r, 0));
        let best = best.clone().sum::<f32>() / best.count() as f32;
        assert!(shows(38.0, best, 0));
        assert!(!shows(38.0, best + 180.0, 0), "a palma");
        assert!(!shows(0.0, best, 0), "olhando para a frente");
        // Já à vista, aguenta um pouco mais.
        assert!(!shows(9.0, best, 0) && shows(9.0, best, 1));
        assert!(look(head(38.0), &hands(best), Eye::Right, 0).is_none());
    }

    #[test]
    fn it_fades_where_it_was() {
        let roll = (0..360)
            .map(|r| r as f32)
            .find(|r| look(head(38.0), &hands(*r + 20.0), Eye::Left, 0).is_some())
            .unwrap()
            + 20.0;
        let (mut g, start) = (Glance::default(), Instant::now());
        let mut at = |ms: u64, down: f32| {
            let now = start + Duration::from_millis(ms);
            g.step(now, Some(head(down)), &hands(roll), Eye::Left)
        };
        assert!(at(0, 0.0).is_none());
        at(10, 38.0);
        let half = at(85, 38.0).unwrap();
        assert!((half.shown - 0.5).abs() < 0.01);
        assert_eq!(at(180, 38.0).unwrap().shown, 1.0);
        let going = at(255, 0.0).unwrap();
        assert!((going.shown - 0.5).abs() < 0.01 && going.center == half.center);
        assert!(at(350, 0.0).is_none() && at(360, 0.0).is_none());
    }

    #[test]
    fn each_direction_lands_on_its_place_of_the_dial() {
        let n = Vec3::new(0.2, 0.5, 0.8).normalized().unwrap();
        let right = Vec3::UP.cross(n).normalized().unwrap();
        let dial = Dial {
            center: Vec3::new(0.1, 1.3, -0.4),
            right,
            up: n.cross(right),
            shown: 0.7,
        };
        let eye = head(30.0);
        let rows = dial.seen_by(eye);
        assert_eq!(rows[0][3], 0.7);
        for (a, b) in [(0.5, 0.5), (0.0, 0.0), (1.0, 0.25)] {
            let point =
                dial.center + dial.right * ((a - 0.5) * SIZE[0]) + dial.up * ((0.5 - b) * SIZE[1]);
            let p = eye.inverse().transform_point(point);
            let (x, y) = (-p.x / p.z, -p.y / p.z);
            let [i, j, w] = rows.map(|r| r[0] * x + r[1] * y + r[2]);
            assert!(w > 0.0 && (i / w - a).abs() < 1e-4 && (j / w - b).abs() < 1e-4);
        }
    }
}
