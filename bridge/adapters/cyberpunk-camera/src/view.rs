//! As contas de cada quadro. Nada aqui aloca nem espera.

use std::time::Instant;

use mb_vr::coords::EngineAxes;
use mb_vr::hands::WorldView;
use mb_vr::head;
use mb_vr::math::{Pose, Quat, Vec3};

use crate::layout::Source;

/// Unidades da posição do jogo por metro.
const FIXED: f32 = 131_072.0;
/// Até onde a câmera sai do lugar do jogo, em metros. Mais que isto é andar pelo quarto, não se inclinar.
pub const MAX_OFFSET: f32 = 1.5;
/// Tempo para entrar ou sair, em segundos.
const FADE: f32 = 0.3;
/// Um quadro muito longo (carregamento, pausa) conta só isto: a volta também é suave.
const MAX_STEP: f32 = 0.05;
/// Até quanto a inclinação do jogo balança sem a câmera se mexer, em radianos: 1 grau. A respiração do V fica dentro disso.
const STEADY: f32 = 0.017_453;
/// O mesmo para a altura, nas unidades do jogo: 5 mm.
const STEADY_HEIGHT: i32 = 655;

/// Eixos do jogo: +X direita, +Z cima, +Y frente, em metros.
pub fn axes() -> EngineAxes {
    EngineAxes::new(
        Vec3::new(1.0, 0.0, 0.0),
        Vec3::new(0.0, 0.0, 1.0),
        Vec3::new(0.0, 1.0, 0.0),
        1.0,
    )
    .expect("eixos perpendiculares")
}

/// Os dados que o jogo passa para montar a câmera: posição (3 inteiros), rotação em +0x10, campo de visão em +0x20
/// e lentes. Só a posição e a rotação mudam.
#[derive(Debug, Clone, Copy, PartialEq)]
#[repr(C, align(16))]
pub struct CameraData {
    pub position: [i32; 3],
    _pad: u32,
    pub rotation: [f32; 4],
    /// Em graus, na vertical.
    pub fov: f32,
    rest: [u8; 0x6C],
}

const _: () = assert!(size_of::<CameraData>() == 0x90);

impl CameraData {
    pub fn from_bytes(b: &[u8; 0x90]) -> Self {
        let word = |at: usize| [b[at], b[at + 1], b[at + 2], b[at + 3]];
        let mut rest = [0; 0x6C];
        rest.copy_from_slice(&b[0x24..]);
        Self {
            position: [0, 4, 8].map(|at| i32::from_le_bytes(word(at))),
            _pad: u32::from_le_bytes(word(12)),
            rotation: [16, 20, 24, 28].map(|at| f32::from_le_bytes(word(at))),
            fov: f32::from_le_bytes(word(32)),
            rest,
        }
    }

    /// A mesma câmera com a cabeça somada. `None` se a rotação do jogo não fizer sentido.
    pub fn with_head(mut self, head: Pose) -> Option<Self> {
        let [x, y, z, w] = self.rotation;
        let length = x * x + y * y + z * z + w * w;
        if !(0.9..1.1).contains(&length) || !head.position.is_finite() {
            return None;
        }
        let out = head::follow(Quat::new(x, y, z, w), head, &axes());
        let far = out.offset.length();
        let offset = out.offset
            * if far > MAX_OFFSET {
                MAX_OFFSET / far
            } else {
                1.0
            };
        for (p, d) in self.position.iter_mut().zip([offset.x, offset.y, offset.z]) {
            *p = p.wrapping_add((d * FIXED).round() as i32);
        }
        let q = out.rotation;
        self.rotation = [q.x, q.y, q.z, q.w];
        Some(self)
    }

    /// Esta câmera, já com `head`, para pôr as mãos no mundo. `aim` é a rotação que ela tinha sem a cabeça.
    pub fn world(&self, aim: [f32; 4], head: Pose) -> WorldView {
        let quat = |[x, y, z, w]: [f32; 4]| Quat::new(x, y, z, w);
        let [x, y, z] = self
            .position
            .map(|v| (f64::from(v) / f64::from(FIXED)) as f32);
        WorldView {
            camera: Pose::new(Vec3::new(x, y, z), quat(self.rotation)),
            aim: quat(aim),
            head,
        }
    }
}

/// A câmera do jogo sem o balanço de quem respira: no headset ele mexe o mundo inteiro e cansa.
///
/// A inclinação e a altura só andam quando as do jogo passam de [`STEADY`] e [`STEADY_HEIGHT`], e andam só o que passou: não
/// há salto nem atraso. O giro e o lugar no chão não mudam.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Steady(Option<(Quat, i32)>);

impl Steady {
    pub const fn new() -> Self {
        Self(None)
    }

    /// Um quadro novo. Fora do controle do jogador, a câmera é a do jogo.
    pub fn step(&mut self, data: &mut CameraData, source: Source) {
        if source != Source::Player {
            self.0 = None;
            return;
        }
        let Some((turn, tilt)) = split(data.rotation) else {
            return;
        };
        let height = data.position[2];
        let height = self.0.map_or(height, |(_, held)| {
            let away = height.wrapping_sub(held);
            held.wrapping_add(away - away.clamp(-STEADY_HEIGHT, STEADY_HEIGHT))
        });
        let held = self.0.map_or(tilt, |(held, _)| {
            let mut away = (held.conjugate() * tilt).normalized();
            if away.w < 0.0 {
                away = Quat::new(-away.x, -away.y, -away.z, -away.w);
            }
            let axis = Vec3::new(away.x, away.y, away.z);
            let angle = 2.0 * axis.length().atan2(away.w);
            if angle <= STEADY {
                held
            } else {
                (held * Quat::from_axis_angle(axis, angle - STEADY)).normalized()
            }
        });
        self.0 = Some((held, height));
        self.apply(data, turn);
    }

    /// A mesma inclinação do último quadro, noutra leitura dele.
    pub fn again(&self, data: &mut CameraData) {
        if let Some((turn, _)) = split(data.rotation) {
            self.apply(data, turn);
        }
    }

    fn apply(&self, data: &mut CameraData, turn: Quat) {
        if let Some((held, height)) = self.0 {
            data.position[2] = height;
            let q = axes().rotation_to_engine((turn * held).normalized());
            data.rotation = [q.x, q.y, q.z, q.w];
        }
    }
}

/// O giro e a inclinação, nos eixos do VR.
fn split([x, y, z, w]: [f32; 4]) -> Option<(Quat, Quat)> {
    let length = x * x + y * y + z * z + w * w;
    if !(0.9..1.1).contains(&length) {
        return None;
    }
    let camera = axes().rotation_from_engine(Quat::new(x, y, z, w).normalized());
    let turn = Quat::from_yaw(camera.heading());
    Some((turn, turn.conjugate() * camera))
}

/// Entrada e saída suaves entre um quadro e outro.
#[derive(Debug, Default)]
pub struct Blend {
    last: Option<Instant>,
    head: Pose,
    position: f32,
    rotation: f32,
}

impl Blend {
    pub const fn new() -> Self {
        Self {
            last: None,
            head: Pose::IDENTITY,
            position: 0.0,
            rotation: 0.0,
        }
    }

    /// Um quadro novo. Devolve a parte da cabeça que entra na câmera, ou `None` se não é para mexer.
    pub fn step(&mut self, now: Instant, head: Option<Pose>, source: Source) -> Option<Pose> {
        let elapsed = self
            .last
            .map_or(0.0, |l| now.duration_since(l).as_secs_f32().min(MAX_STEP));
        self.last = Some(now);
        if source == Source::Special {
            (self.position, self.rotation) = (0.0, 0.0);
            return None;
        }
        // Sem pose, a última conhecida sai aos poucos.
        self.head = head.unwrap_or(self.head);
        let change = (elapsed / FADE).min(1.0);
        let toward = |v: f32, on: bool| {
            if on {
                (v + change).min(1.0)
            } else {
                (v - change).max(0.0)
            }
        };
        self.position = toward(self.position, head.is_some());
        self.rotation = toward(self.rotation, head.is_some() && source == Source::Player);
        let any = self.position > 0.0 || self.rotation > 0.0;
        any.then(|| head::partial(self.head, self.position, self.rotation))
    }
}

#[cfg(test)]
mod tests {
    use std::time::Duration;

    use super::*;

    /// A câmera do jogo virada `yaw` e inclinada `pitch`, em graus.
    fn aimed(yaw: f32, pitch: f32) -> CameraData {
        let right = Vec3::new(1.0, 0.0, 0.0);
        let q = Quat::from_yaw(yaw.to_radians()) * Quat::from_axis_angle(right, pitch.to_radians());
        let q = axes().rotation_to_engine(q);
        let mut d = data();
        d.rotation = [q.x, q.y, q.z, q.w];
        d
    }

    fn pitch(d: &CameraData) -> f32 {
        let (_, tilt) = split(d.rotation).unwrap();
        tilt.rotate(Vec3::new(0.0, 0.0, -1.0)).y.asin().to_degrees()
    }

    #[test]
    fn breathing_does_not_move_the_camera_but_aiming_does() {
        let mut steady = Steady::new();
        let mut first = aimed(20.0, -10.0);
        steady.step(&mut first, Source::Player);
        let still = pitch(&first);
        assert!((still + 10.0).abs() < 0.01, "começa igual ao jogo");
        for i in 0..200 {
            let sway = 0.8 * (i as f32 * 0.1).sin();
            let mut d = aimed(20.0 + i as f32, -10.0 + sway);
            let turn = split(d.rotation).unwrap().0;
            steady.step(&mut d, Source::Player);
            assert!((pitch(&d) - still).abs() < 0.01, "balançou: {}", pitch(&d));
            let same = split(d.rotation).unwrap().0;
            assert!(
                (same.heading() - turn.heading()).abs() < 1e-3,
                "o giro não muda"
            );
        }
        // Mirar para cima de verdade: segue sem salto, no máximo 1 grau atrás.
        let mut before = still;
        for i in 0..=300 {
            let wanted = -10.0 + i as f32 * 0.1;
            let mut d = aimed(20.0, wanted);
            steady.step(&mut d, Source::Player);
            let now = pitch(&d);
            assert!(now - before < 0.11 && now >= before - 0.01, "salto");
            assert!((wanted - now).abs() < 1.02);
            before = now;
        }
    }

    #[test]
    fn the_height_ignores_breathing_and_follows_steps() {
        let mut steady = Steady::new();
        let at = |mm: f32| {
            let mut d = data();
            d.position[2] = (mm * FIXED / 1000.0) as i32;
            d
        };
        let mut seen = |mm: f32| {
            let mut d = at(mm);
            steady.step(&mut d, Source::Player);
            assert_eq!(d.position[..2], at(mm).position[..2], "o chão não muda");
            d.position[2] as f32 * 1000.0 / FIXED
        };
        assert!((seen(1700.0) - 1700.0).abs() < 0.1);
        for i in 0..200 {
            let mm = 1700.0 + 3.5 * (i as f32 * 0.1).sin();
            assert!((seen(mm) - 1700.0).abs() < 0.1);
        }
        assert!((seen(1100.0) - 1105.0).abs() < 0.1, "agachou");
    }

    #[test]
    fn the_steady_camera_is_the_same_in_both_readings_and_scenes_are_untouched() {
        let mut steady = Steady::new();
        steady.step(&mut aimed(0.0, 5.0), Source::Player);
        let (mut a, mut b) = (aimed(0.0, 5.7), aimed(0.0, 5.7));
        steady.step(&mut a, Source::Player);
        steady.again(&mut b);
        assert_eq!(a, b);
        let scene = aimed(0.0, 5.3);
        let mut d = scene;
        steady.step(&mut d, Source::Game);
        assert_eq!((d, steady), (scene, Steady::new()));
    }

    fn data() -> CameraData {
        let mut b = [7u8; 0x90];
        for (i, v) in [-1000 * 131_072, 2000 * 131_072, 30 * 131_072i32]
            .iter()
            .enumerate()
        {
            b[i * 4..][..4].copy_from_slice(&v.to_le_bytes());
        }
        for (i, v) in [0.0, 0.0, 0.0, 1.0, 59.2f32].iter().enumerate() {
            b[16 + i * 4..][..4].copy_from_slice(&v.to_le_bytes());
        }
        CameraData::from_bytes(&b)
    }

    fn meters(d: &CameraData) -> [f64; 3] {
        d.position.map(|p| f64::from(p) / 131_072.0)
    }

    #[test]
    fn so_posicao_e_rotacao_mudam() {
        let head = Pose::new(Vec3::new(0.1, 0.2, -0.3), Quat::from_yaw(0.5));
        let d = data().with_head(head).unwrap();
        for (a, b) in meters(&d).iter().zip([-999.9, 2000.3, 30.2]) {
            assert!((a - b).abs() < 1e-5, "{a} {b}");
        }
        // Virar para a esquerda é girar para +Z, de +Y para -X.
        assert!((d.rotation[2] - 0.25f32.sin()).abs() < 1e-5);
        assert_eq!((d.fov, d.rest), (59.2, data().rest));
        assert_eq!(data().with_head(Pose::IDENTITY).unwrap(), data());
    }

    #[test]
    fn longe_demais_para_no_limite_e_lixo_e_recusado() {
        let head = |x| Pose::new(Vec3::new(x, 0.0, 0.0), Quat::IDENTITY);
        let d = data().with_head(head(9.0)).unwrap();
        assert!((meters(&d)[0] + 998.5).abs() < 1e-4);
        assert_eq!(data().with_head(head(f32::NAN)), None);
        let mut bad = data();
        bad.rotation = [0.0; 4];
        assert_eq!(bad.with_head(head(0.1)), None);
        bad.rotation[0] = f32::NAN;
        assert_eq!(bad.with_head(head(0.1)), None);
    }

    #[test]
    fn entra_e_sai_sem_salto_e_respeita_as_cenas() {
        let head = Pose::new(Vec3::new(0.0, 0.0, -0.2), Quat::from_yaw(1.0));
        let (mut b, start) = (Blend::new(), Instant::now());
        let mut ms = 0;
        let mut run = |b: &mut Blend, frames: u32, head: Option<Pose>, source| {
            let mut last = None;
            for _ in 0..frames {
                ms += 10;
                last = b.step(start + Duration::from_millis(ms), head, source);
            }
            last
        };
        let first = run(&mut b, 2, Some(head), Source::Player);
        assert!(first.unwrap().position.length() < 0.02);
        let full = run(&mut b, 60, Some(head), Source::Player);
        assert!((full.unwrap().rotation.heading() - 1.0).abs() < 1e-3);
        // Cena: a posição fica, a rotação sai.
        let scene = run(&mut b, 60, Some(head), Source::Game);
        assert_eq!(scene, Some(Pose::new(head.position, Quat::IDENTITY)));
        // Headset sem rastreamento: some aos poucos, depois não mexe mais.
        let leaving = run(&mut b, 10, None, Source::Game);
        assert!(leaving.unwrap().position.length() > 0.05);
        assert_eq!(run(&mut b, 60, None, Source::Game), None);
        run(&mut b, 60, Some(head), Source::Player);
        assert_eq!(run(&mut b, 1, Some(head), Source::Special), None);
    }
}
