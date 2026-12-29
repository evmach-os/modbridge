//! Onde a tela virtual fica. Espaço da sessão sentada: a origem é a cabeça na hora de recentralizar, -Z é a frente.

use std::sync::atomic::{AtomicU64, Ordering::Relaxed};

use mb_vr::math::{Fov, Pose, Quat, Vec3};
use mb_vr::{Alpha, Layer, QuadId, QuadSpace};

use crate::config::ScreenConfig;

/// Abaixo disto a curva não se nota, e o raio ficaria enorme.
const FLAT: f32 = 0.02;
/// Maior arco, em radianos: a tela nunca dá a volta.
const MAX_ARC: f32 = 4.0;

/// Quanto a tela sobe ou desce com o olhar, em radianos: 10 graus.
const MAX_TILT: f32 = 0.174_533;

/// O lugar de quem olha, para a tela abrir na frente: a direção inteira para os lados, e só um pouco para cima ou para baixo.
pub fn in_front(head: Pose) -> Pose {
    let up = head.rotation.rotate(Vec3::FORWARD).y;
    let tilt = up.clamp(-1.0, 1.0).asin().clamp(-MAX_TILT, MAX_TILT);
    let turn = Quat::from_yaw(head.rotation.heading());
    Pose::new(
        head.position,
        turn * Quat::from_axis_angle(Vec3::RIGHT, tilt),
    )
}

/// A camada da tela, vista de `from`. `size` são os pixels da imagem do jogo; `curved`, se o runtime aceita tela curva.
pub fn layer(
    quad: QuadId,
    screen: &ScreenConfig,
    size: (u32, u32),
    curved: bool,
    from: Pose,
) -> Layer {
    let aspect = size.0.max(1) as f32 / size.1.max(1) as f32;
    let at = |z| from * Pose::new(Vec3::new(0.0, screen.height, z), Quat::IDENTITY);
    if curved && screen.curvature >= FLAT {
        // Com 1 o centro da curva é quem olha; com menos, fica atrás.
        let radius = screen.distance / screen.curvature;
        return Layer::Cylinder {
            quad,
            pose: at(radius - screen.distance),
            radius,
            angle: (screen.width / radius).min(MAX_ARC),
            aspect,
            space: QuadSpace::World,
            alpha: Alpha::Opaque,
        };
    }
    Layer::Quad {
        quad,
        pose: at(-screen.distance),
        size: (screen.width, screen.width / aspect),
        space: QuadSpace::World,
        alpha: Alpha::Opaque,
    }
}

/// O que a câmera comum de um jogo enxerga: `vertical` em radianos, e o centro no meio da imagem.
pub fn camera_fov(vertical: f32, size: (u32, u32)) -> Fov {
    let aspect = size.0.max(1) as f32 / size.1.max(1) as f32;
    let up = vertical / 2.0;
    let right = (up.tan() * aspect).atan();
    Fov {
        left: -right,
        right,
        up,
        down: -up,
    }
}

/// O tamanho que o headset pediu por olho na última sessão: largura nos 32 bits altos. Zero = nenhuma ainda.
static ASKED: AtomicU64 = AtomicU64::new(0);

/// Anota o que o runtime recomenda, já com o ajuste que a pessoa fez no app do headset.
pub(crate) fn asked(recommended: (u32, u32), max: (u32, u32)) {
    let (w, h) = (recommended.0.min(max.0), recommended.1.min(max.1));
    ASKED.store(u64::from(w) << 32 | u64::from(h), Relaxed);
}

/// Em que tamanho desenhar cada olho: o que o headset pede. `None` = ainda não houve sessão, e vale o
/// [`EYE_SIZE`](crate::config::EYE_SIZE).
pub fn headset_eye() -> Option<(u32, u32)> {
    let size = ASKED.load(Relaxed);
    (size != 0).then_some(((size >> 32) as u32, size as u32))
}

/// Tamanho da imagem no headset: o do jogo, reduzido até caber em `max`, sem mudar a proporção.
pub fn image_size(game: (u32, u32), max: (u32, u32)) -> (u32, u32) {
    let scale = (max.0 as f64 / game.0.max(1) as f64)
        .min(max.1 as f64 / game.1.max(1) as f64)
        .min(1.0);
    let side = |v: u32| ((v as f64 * scale).round() as u32).max(1);
    (side(game.0), side(game.1))
}

/// Tamanho da imagem de um olho no headset. Os lados são reduzidos em separado: quem manda na proporção é o campo de
/// visão. Nunca aumenta, porque não traria detalhe.
pub fn eye_size(
    game: (u32, u32),
    recommended: (u32, u32),
    scale: f32,
    max: (u32, u32),
) -> (u32, u32) {
    let side = |game: u32, recommended: u32, max: u32| {
        let wanted = (recommended as f32 * scale).round() as u32;
        game.min(wanted).min(max).max(1)
    };
    (
        side(game.0, recommended.0, max.0),
        side(game.1, recommended.1, max.1),
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::fake::FakeRuntime;
    use mb_vr::{SessionConfig, VrSession};

    fn quad() -> QuadId {
        VrSession::open(&mut FakeRuntime::default(), SessionConfig::default())
            .unwrap()
            .create_quad(1, 1)
            .unwrap()
    }

    #[test]
    fn plana_a_frente_e_na_proporcao_do_jogo() {
        let s = ScreenConfig {
            width: 3.2,
            distance: 2.0,
            height: 0.1,
            curvature: 1.0,
            ..Default::default()
        };
        // Sem suporte a curva, fica plana.
        let Layer::Quad { pose, size, .. } = layer(quad(), &s, (1920, 1080), false, Pose::IDENTITY)
        else {
            panic!()
        };
        assert_eq!(pose.position, Vec3::new(0.0, 0.1, -2.0));
        assert!((size.0 - 3.2).abs() < 1e-6 && (size.1 - 1.8).abs() < 1e-4);
    }

    #[test]
    fn abre_para_onde_a_pessoa_olha_e_quase_na_altura_dos_olhos() {
        let s = ScreenConfig {
            distance: 2.0,
            height: 0.0,
            ..Default::default()
        };
        let eye = Vec3::new(0.3, 1.5, -0.2);
        for (yaw, pitch, tilt) in [
            (0.0, 0.0, 0.0),
            (170.0, 5.0, 5.0),
            (-90.0, -60.0, -10.0),
            (45.0, 80.0, 10.0),
        ] {
            let (yaw, pitch): (f32, f32) = (f32::to_radians(yaw), f32::to_radians(pitch));
            let look = Quat::from_yaw(yaw) * Quat::from_axis_angle(Vec3::RIGHT, pitch);
            let from = in_front(Pose::new(eye, look));
            let Layer::Quad { pose, .. } = layer(quad(), &s, (1920, 1080), false, from) else {
                panic!()
            };
            let tilt = f32::to_radians(tilt);
            let to = Quat::from_yaw(yaw).rotate(Vec3::new(0.0, tilt.sin(), -tilt.cos()));
            let wanted = eye + to * 2.0;
            assert!(pose.position.distance(wanted) < 1e-3, "{pose:?} {wanted:?}");
            // De frente para ela.
            let front = pose.rotation.rotate(Vec3::new(0.0, 0.0, 1.0));
            assert!((front.dot(to) + 1.0).abs() < 1e-4);
        }
    }

    #[test]
    fn o_angulo_da_camera_segue_a_proporcao_da_imagem() {
        let f = camera_fov(60f32.to_radians(), (1920, 1080));
        assert!((f.up - f.down - 60f32.to_radians()).abs() < 1e-6);
        assert_eq!((f.left, f.down), (-f.right, -f.up));
        assert!((f.right.tan() / f.up.tan() - 16.0 / 9.0).abs() < 1e-5);
    }

    #[test]
    fn curva_mantem_a_distancia_do_meio_e_a_largura() {
        for curvature in [0.25, 0.5, 1.0] {
            let s = ScreenConfig {
                width: 3.0,
                distance: 2.0,
                curvature,
                ..Default::default()
            };
            let Layer::Cylinder {
                pose,
                radius,
                angle,
                aspect,
                ..
            } = layer(quad(), &s, (2000, 1000), true, Pose::IDENTITY)
            else {
                panic!()
            };
            // O meio da imagem fica em -raio a partir do centro.
            assert!((pose.position.z - radius + 2.0).abs() < 1e-5);
            assert!((radius * angle - 3.0).abs() < 1e-5);
            assert_eq!(aspect, 2.0);
        }
    }

    #[test]
    fn olho_nunca_passa_do_pedido_nem_do_jogo() {
        let quest = (2064, 2208);
        assert_eq!(
            eye_size((3840, 2160), quest, 1.0, (8192, 8192)),
            (2064, 2160)
        );
        assert_eq!(
            eye_size((3840, 2160), quest, 0.5, (8192, 8192)),
            (1032, 1104)
        );
        assert_eq!(eye_size((1000, 1000), quest, 2.0, (8192, 900)), (1000, 900));
    }

    #[test]
    fn reduz_sem_esticar() {
        assert_eq!(image_size((1920, 1080), (3840, 4096)), (1920, 1080));
        assert_eq!(image_size((5120, 2160), (2560, 4096)), (2560, 1080));
        assert_eq!(image_size((1080, 3840), (3840, 1920)), (540, 1920));
        assert_eq!(image_size((7680, 1), (640, 640)), (640, 1));
    }
}
