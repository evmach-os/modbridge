//! As contas: das lentes do headset para os campos da câmera do jogo. Nada aqui aloca nem espera.

use mb_vr::math::{Fov, Pose};

/// Campos da câmera de desenho (`0x3E0` bytes).
pub mod camera {
    /// Campo de visão vertical, em graus. Zero = câmera sem perspectiva.
    pub const FOV: usize = 0x20;
    /// Largura sobre altura.
    pub const ASPECT: usize = 0x28;
    pub const ZOOM: usize = 0x2C;
    /// Deslocamento da imagem, de -1 a 1.
    pub const SHIFT_X: usize = 0x30;
    pub const SHIFT_Y: usize = 0x34;
    pub const PROJECTION: usize = 0x190;
    /// 1 = esquerdo, 2 = direito.
    pub const EYE: usize = 0x398;
    /// Bit 0: tem as câmeras dos olhos. Bit 1: é a câmera de um olho.
    pub const FLAGS: usize = 0x399;
    /// Distância entre os olhos e até onde eles convergem, em metros.
    pub const SEPARATION: usize = 0x3C0;
    pub const CONVERGENCE: usize = 0x3C4;
    pub const LEFT: usize = 0x3D0;
    pub const RIGHT: usize = 0x3D8;
    pub const SIZE: usize = 0x3E0;
}

/// Longe o bastante para os dois olhos olharem em paralelo, como no headset.
pub const PARALLEL: f32 = 1.0e6;
/// O jogo cria os olhos com a mesma direção. Lentes giradas mais que isto (radianos) não dão para imitar.
const MAX_CANT: f32 = 0.02;

/// Uma janela, nos termos do jogo.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Window {
    pub fov: f32,
    pub aspect: f32,
    pub shift_x: f32,
    pub shift_y: f32,
}

/// Os olhos do headset, prontos para o jogo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Eyes {
    /// Metros.
    pub separation: f32,
    /// A câmera do meio, que decide o que é visível: cobre os dois olhos.
    pub centre: Window,
    /// Esquerdo e direito.
    pub eye: [Window; 2],
    rendered: [Fov; 2],
}

impl Eyes {
    /// `views`: pose e lente do olho esquerdo e do direito, como o OpenXR entrega.
    pub fn new(views: [(Pose, Fov); 2]) -> Result<Self, String> {
        let [(left, _), (right, _)] = views;
        let separation = left.position.distance(right.position);
        if !(0.04..=0.09).contains(&separation) {
            return Err(format!(
                "distância entre os olhos fora do comum: {separation:.3} m"
            ));
        }
        let (a, b) = (left.rotation, right.rotation);
        let dot = (a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w).abs();
        if 2.0 * dot.min(1.0).acos() > MAX_CANT {
            return Err(
                "as lentes deste headset são giradas, e o jogo só faz olhos paralelos".into(),
            );
        }
        let half_turn = std::f32::consts::FRAC_PI_2;
        let valid = |f: Fov| {
            f.left < f.right
                && f.down < f.up
                && [f.left, f.right, f.up, f.down]
                    .iter()
                    .all(|a| a.abs() < half_turn)
        };
        if !views.iter().all(|(_, f)| valid(*f)) {
            return Err("lentes do headset inválidas".into());
        }
        // O jogo usa a mesma altura para os dois: a que cobre ambos.
        let up = views[0].1.up.max(views[1].1.up);
        let down = views[0].1.down.min(views[1].1.down);
        let rendered = views.map(|(_, f)| Fov { up, down, ..f });
        let widest = rendered
            .iter()
            .flat_map(|f| [f.left.abs(), f.right.abs()])
            .fold(0.0, f32::max);
        let centre = Fov {
            left: -widest,
            right: widest,
            up,
            down,
        };
        Ok(Self {
            separation,
            centre: window(centre),
            eye: rendered.map(window),
            rendered,
        })
    }

    /// A lente com que cada olho é desenhado de verdade: é ela que vai para o headset junto com a imagem.
    pub fn rendered(&self) -> [Fov; 2] {
        self.rendered
    }
}

/// A lente de uma projeção (`cameraViewToClip`, vetor em linha), na conta do jogo.
pub fn fov_of(view_to_clip: &[[f32; 4]; 4]) -> Option<Fov> {
    let m = view_to_clip;
    let (x, y) = (m[0][0], m[1][1]);
    let forward = m[2][3].signum();
    let shift = [m[2][0] * forward, m[2][1] * forward];
    let fov = Fov {
        left: ((-1.0 - shift[0]) / x).atan(),
        right: ((1.0 - shift[0]) / x).atan(),
        up: ((1.0 - shift[1]) / y).atan(),
        down: ((-1.0 - shift[1]) / y).atan(),
    };
    let valid = x > 0.0
        && y > 0.0
        && [fov.left, fov.right, fov.up, fov.down]
            .iter()
            .all(|a| a.is_finite());
    valid.then_some(fov)
}

pub(crate) fn window(f: Fov) -> Window {
    let (l, r, u, d) = (f.left.tan(), f.right.tan(), f.up.tan(), f.down.tan());
    Window {
        fov: 2.0 * ((u - d) / 2.0).atan().to_degrees(),
        aspect: (r - l) / (u - d),
        shift_x: -(r + l) / (r - l),
        shift_y: -(u + d) / (u - d),
    }
}

/// Onde cada olho fica numa imagem de `width` pontos: início e largura.
pub fn halves(width: u32) -> [(u32, u32); 2] {
    let left = width - width / 2;
    [(0, left), (left, width / 2)]
}

/// Profundidade guardada → metros à frente da câmera, pela projeção que o próprio jogo informa ao Streamline
/// (`cameraViewToClip`, vetor em linha). Serve para perto = 0 ou perto = 1. `None` no infinito ou fora da imagem.
pub fn metres(view_to_clip: &[[f32; 4]; 4], depth: f32) -> Option<f32> {
    let (z, one) = (view_to_clip[2], view_to_clip[3]);
    let distance = (one[2] - depth * one[3]) / (depth * z[3] - z[2]);
    // Câmeras que olham para -Z dão o sinal trocado.
    let distance = distance * z[3].signum();
    (distance.is_finite() && distance > 0.0).then_some(distance)
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::math::{DepthRange, Handedness, Quat, Vec3};

    fn quest() -> [(Pose, Fov); 2] {
        let eye = |x: f32, left: f32, right: f32| {
            let fov = Fov {
                left: left.to_radians(),
                right: right.to_radians(),
                up: 44f32.to_radians(),
                down: -55f32.to_radians(),
            };
            (Pose::new(Vec3::new(x, 0.0, 0.0), Quat::from_yaw(0.0)), fov)
        };
        [eye(-0.032, -54.0, 40.0), eye(0.032, -40.0, 54.0)]
    }

    #[test]
    fn a_janela_do_jogo_da_a_mesma_projecao_do_headset() {
        let eyes = Eyes::new(quest()).unwrap();
        assert!((eyes.separation - 0.064).abs() < 1e-6);
        for (w, f) in eyes.eye.iter().zip(eyes.rendered()) {
            // Como 0x5E3A90 faz: escala pelo campo de visão e pelo aspecto, e depois soma o deslocamento.
            let y = 1.0 / (w.fov.to_radians() / 2.0).tan();
            let ours = [y / w.aspect, y, w.shift_x, w.shift_y];
            let m = f.projection(DepthRange {
                handedness: Handedness::Left,
                ..DepthRange::default()
            });
            // A borda de cada lente cai na borda da imagem.
            for (angle, scale, shift, edge) in [
                (f.left, ours[0], ours[2], -1.0),
                (f.right, ours[0], ours[2], 1.0),
                (f.up, ours[1], ours[3], 1.0),
                (f.down, ours[1], ours[3], -1.0),
            ] {
                assert!((angle.tan() * scale + shift - edge).abs() < 1e-5);
            }
            assert!(
                m.0.iter()
                    .flatten()
                    .any(|v| (v.abs() - ours[0]).abs() < 1e-5)
            );
        }
        assert!(eyes.eye[0].shift_x > 0.2 && eyes.eye[1].shift_x < -0.2);
        assert_eq!(eyes.eye[0].fov, eyes.centre.fov);
        assert_eq!(eyes.centre.shift_x, 0.0);
        assert!(eyes.centre.aspect > eyes.eye[0].aspect);
    }

    #[test]
    fn a_lente_volta_da_projecao() {
        let views = quest();
        let wide = Fov {
            right: views[1].1.right,
            ..views[0].1
        };
        assert_eq!(wide.right, -wide.left);
        for f in [wide, views[0].1] {
            let w = window(f);
            let y = 1.0 / (w.fov.to_radians() / 2.0).tan();
            let mut m = [[0.0; 4]; 4];
            m[0][0] = y / w.aspect;
            m[1][1] = y;
            m[2] = [w.shift_x, w.shift_y, 0.0, 1.0];
            let back = fov_of(&m).unwrap();
            for (a, b) in [
                (back.left, f.left),
                (back.right, f.right),
                (back.up, f.up),
                (back.down, f.down),
            ] {
                assert!((a - b).abs() < 1e-5);
            }
        }
        assert_eq!(fov_of(&[[0.0; 4]; 4]), None);
    }

    #[test]
    fn headset_que_o_jogo_nao_imita_e_recusado() {
        let mut canted = quest();
        canted[1].0.rotation = Quat::from_yaw(0.1);
        assert!(Eyes::new(canted).unwrap_err().contains("giradas"));
        let mut far = quest();
        far[1].0.position.x = 0.2;
        assert!(Eyes::new(far).is_err());
        let mut flat = quest();
        flat[0].1.right = flat[0].1.left;
        assert!(Eyes::new(flat).is_err());
        flat[0].1.right = f32::NAN;
        assert!(Eyes::new(flat).is_err());
    }

    #[test]
    fn metade_de_cada_olho() {
        assert_eq!(halves(2560), [(0, 1280), (1280, 1280)]);
        assert_eq!(halves(1537), [(0, 769), (769, 768)]);
    }

    #[test]
    fn profundidade_vira_metros_nas_duas_convencoes() {
        let (n, f) = (0.1f32, 8000.0f32);
        let near_zero = [f / (f - n), -f * n / (f - n)];
        let near_one = [n / (n - f), f * n / (f - n)];
        for [scale, offset] in [near_zero, near_one, [0.0, n]] {
            let mut m = [[0.0; 4]; 4];
            m[2] = [0.0, 0.0, scale, 1.0];
            m[3] = [0.0, 0.0, offset, 0.0];
            for z in [0.2f32, 3.0, 50.0] {
                let depth = (z * scale + offset) / z;
                let back = metres(&m, depth).unwrap();
                assert!((back / z - 1.0).abs() < 0.01, "{z} {back}");
            }
        }
        assert_eq!(metres(&[[0.0; 4]; 4], 0.5), None);
    }
}
