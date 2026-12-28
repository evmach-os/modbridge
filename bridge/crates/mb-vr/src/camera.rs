//! A câmera de um jogo com a cabeça do usuário. Nada aqui aloca nem espera.

use std::time::Instant;

use crate::coords::EngineAxes;
use crate::head::{self, Follow};
use crate::math::{Pose, Quat, Vec3};

/// Até onde a câmera sai do lugar do jogo, em metros. Mais que isto é andar pelo quarto, não se inclinar.
pub const MAX_OFFSET: f32 = 1.5;
/// Tempo para entrar ou sair, em segundos.
const FADE: f32 = 0.3;
/// Um quadro muito longo (carregamento, pausa) conta só isto: a volta também é suave.
const MAX_STEP: f32 = 0.05;
/// Até quanto a inclinação do jogo balança sem a câmera se mexer, em radianos: 1 grau. A respiração do personagem fica dentro
/// disso.
const STEADY: f32 = 0.017_453;
/// O mesmo para a altura, em metros.
const STEADY_HEIGHT: f64 = 0.005;

/// Quem manda na câmera do jogo agora.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Source {
    /// O jogador: posição e rotação livres.
    Player,
    /// O jogo (cena, aparelho): só a posição é livre.
    Game,
    /// Uma câmera especial (modo foto e semelhantes): não mexemos.
    Special,
}

fn is_rotation(q: Quat) -> bool {
    (0.9..1.1).contains(&(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w))
}

/// A cabeça somada a uma câmera com a rotação `camera`, sem passar de [`MAX_OFFSET`]. `None` se algum valor não fizer sentido.
pub fn with_head(camera: Quat, head: Pose, axes: &EngineAxes) -> Option<Follow> {
    if !is_rotation(camera) || !head.position.is_finite() {
        return None;
    }
    let mut out = head::follow(camera, head, axes);
    let far = out.offset.length() / axes.point_to_engine(Vec3::UP).length();
    if far > MAX_OFFSET {
        out.offset = out.offset * (MAX_OFFSET / far);
    }
    Some(out)
}

/// A câmera do jogo sem o balanço de quem respira: no headset ele mexe o mundo inteiro e cansa.
///
/// A inclinação e a altura só andam quando as do jogo passam de 1 grau e de 5 mm, e andam só o que passou: não há salto nem
/// atraso. O giro e o lugar no chão não mudam.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Steady {
    held: Option<(Quat, f64)>,
}

impl Default for Steady {
    fn default() -> Self {
        Self::new()
    }
}

impl Steady {
    pub const fn new() -> Self {
        Self { held: None }
    }

    /// Um quadro novo: a rotação do jogo e a altura em metros. Fora do controle do jogador, a câmera é a do jogo.
    pub fn step(
        &mut self,
        camera: Quat,
        height: f64,
        source: Source,
        axes: &EngineAxes,
    ) -> (Quat, f64) {
        if source != Source::Player {
            self.held = None;
            return (camera, height);
        }
        let Some((_, tilt)) = split(camera, axes) else {
            return (camera, height);
        };
        let height = self.held.map_or(height, |(_, held)| {
            let away = height - held;
            held + (away - away.clamp(-STEADY_HEIGHT, STEADY_HEIGHT))
        });
        let held = self.held.map_or(tilt, |(held, _)| {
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
        self.held = Some((held, height));
        self.again(camera, height, axes)
    }

    /// A mesma inclinação e altura do último quadro, noutra leitura dele.
    pub fn again(&self, camera: Quat, height: f64, axes: &EngineAxes) -> (Quat, f64) {
        match (self.held, split(camera, axes)) {
            (Some((tilt, height)), Some((turn, _))) => {
                (axes.rotation_to_engine((turn * tilt).normalized()), height)
            }
            _ => (camera, height),
        }
    }
}

/// O giro e a inclinação, nos eixos do VR.
fn split(camera: Quat, axes: &EngineAxes) -> Option<(Quat, Quat)> {
    let camera = is_rotation(camera).then(|| axes.rotation_from_engine(camera.normalized()))?;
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

    const AXES: EngineAxes = EngineAxes::Z_UP;

    /// A câmera do jogo virada `yaw` e inclinada `pitch`, em graus.
    fn aimed(yaw: f32, pitch: f32) -> Quat {
        let right = Vec3::new(1.0, 0.0, 0.0);
        let q = Quat::from_yaw(yaw.to_radians()) * Quat::from_axis_angle(right, pitch.to_radians());
        AXES.rotation_to_engine(q)
    }

    fn pitch(camera: Quat) -> f32 {
        let (_, tilt) = split(camera, &AXES).unwrap();
        tilt.rotate(Vec3::FORWARD).y.asin().to_degrees()
    }

    #[test]
    fn breathing_does_not_move_the_camera_but_aiming_does() {
        let mut steady = Steady::new();
        let mut step = |yaw, pitch| steady.step(aimed(yaw, pitch), 1.7, Source::Player, &AXES).0;
        let still = pitch(step(20.0, -10.0));
        assert!((still + 10.0).abs() < 0.01, "começa igual ao jogo");
        for i in 0..200 {
            let yaw = 20.0 + i as f32 * 0.5;
            let now = step(yaw, -10.0 + 0.8 * (i as f32 * 0.1).sin());
            assert!(
                (pitch(now) - still).abs() < 0.01,
                "balançou: {}",
                pitch(now)
            );
            let turn = split(now, &AXES).unwrap().0.heading();
            assert!((turn - yaw.to_radians()).abs() < 1e-3, "o giro não muda");
        }
        // Mirar para cima de verdade: segue sem salto, no máximo 1 grau atrás.
        let mut before = still;
        for i in 0..=300 {
            let wanted = -10.0 + i as f32 * 0.1;
            let now = pitch(step(20.0, wanted));
            assert!(now - before < 0.11 && now >= before - 0.01, "salto");
            assert!((wanted - now).abs() < 1.02);
            before = now;
        }
    }

    #[test]
    fn the_height_ignores_breathing_and_follows_steps() {
        let mut steady = Steady::new();
        let mut seen = |mm: f64| {
            steady
                .step(aimed(0.0, 0.0), mm / 1000.0, Source::Player, &AXES)
                .1
                * 1000.0
        };
        assert!((seen(1700.0) - 1700.0).abs() < 0.1);
        for i in 0..200 {
            assert!((seen(1700.0 + 3.5 * (f64::from(i) * 0.1).sin()) - 1700.0).abs() < 0.1);
        }
        assert!((seen(1100.0) - 1105.0).abs() < 0.1, "agachou");
    }

    #[test]
    fn a_scene_is_untouched_and_the_height_is_exact() {
        let mut steady = Steady::new();
        steady.step(aimed(0.0, 5.0), 1.7, Source::Player, &AXES);
        let scene = aimed(0.0, 5.3);
        assert_eq!(
            steady.step(scene, 1.702, Source::Game, &AXES),
            (scene, 1.702)
        );
        assert_eq!(steady, Steady::new());
    }

    #[test]
    fn the_head_stops_at_the_limit_in_any_unit() {
        // Centímetros.
        let [right, up, forward] = [
            Vec3::new(1.0, 0.0, 0.0),
            Vec3::new(0.0, 0.0, 1.0),
            Vec3::new(0.0, 1.0, 0.0),
        ];
        let axes = EngineAxes::new(right, up, forward, 100.0).unwrap();
        let head = |x| Pose::new(Vec3::new(x, 0.0, 0.0), Quat::IDENTITY);
        let out = with_head(Quat::IDENTITY, head(9.0), &axes).unwrap();
        assert!((out.offset.x - 150.0).abs() < 0.01, "{:?}", out.offset);
        let out = with_head(Quat::IDENTITY, head(0.2), &axes).unwrap();
        assert!((out.offset.x - 20.0).abs() < 0.01);
        assert!(with_head(Quat::IDENTITY, head(f32::NAN), &axes).is_none());
        assert!(with_head(Quat::new(0.0, 0.0, 0.0, 0.0), head(0.1), &axes).is_none());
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
