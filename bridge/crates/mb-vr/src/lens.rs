//! Das lentes do headset para os números de uma câmera de jogo, e de volta. Nada aqui aloca nem espera.

use crate::math::{Fov, Pose, Vec3};

/// Um jogo com dois olhos os cria com a mesma direção. Lentes giradas mais que isto (radianos) não dão para imitar.
const MAX_CANT: f32 = 0.02;

/// Uma lente como os jogos costumam pedir: ângulo vertical (graus), proporção e deslocamento da imagem (de -1 a 1).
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

/// A lente de uma projeção (vetor em linha).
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

pub fn window(f: Fov) -> Window {
    let (l, r, u, d) = (f.left.tan(), f.right.tan(), f.up.tan(), f.down.tan());
    Window {
        fov: 2.0 * ((u - d) / 2.0).atan().to_degrees(),
        aspect: (r - l) / (u - d),
        shift_x: -(r + l) / (r - l),
        shift_y: -(u + d) / (u - d),
    }
}

/// Com uma sobra de cada lado, em radianos, sem passar de `most`: a imagem chega um pouco atrasada, e sem a sobra a borda
/// ficaria preta ao virar a cabeça.
pub fn wider(f: Fov, margin: f32, most: f32) -> Fov {
    Fov {
        left: (f.left - margin).max(-most),
        right: (f.right + margin).min(most),
        up: (f.up + margin).min(most),
        down: (f.down - margin).max(-most),
    }
}

/// Os quatro lados, em tangentes: esquerda, direita, cima, baixo.
pub fn tangents(f: Fov) -> [f32; 4] {
    [f.left, f.right, f.up, f.down].map(f32::tan)
}

/// Diferença, em tangentes, para ser a mesma lente.
const SAME: f32 = 2e-4;

pub fn same(a: Fov, b: Fov) -> bool {
    tangents(a)
        .iter()
        .zip(tangents(b))
        .all(|(a, b)| (a - b).abs() < SAME * (1.0 + b * b))
}

/// Onde cada olho fica numa imagem de `width` pontos: início e largura.
pub fn halves(width: u32) -> [(u32, u32); 2] {
    let left = width - width / 2;
    [(0, left), (left, width / 2)]
}

/// Profundidade guardada → metros à frente da câmera, pela projeção do jogo (vetor em linha). Serve para perto = 0 ou perto = 1. `None` no infinito ou fora da imagem.
pub fn metres(view_to_clip: &[[f32; 4]; 4], depth: f32) -> Option<f32> {
    let (z, one) = (view_to_clip[2], view_to_clip[3]);
    let distance = (one[2] - depth * one[3]) / (depth * z[3] - z[2]);
    // Câmeras que olham para -Z dão o sinal trocado.
    let distance = distance * z[3].signum();
    (distance.is_finite() && distance > 0.0).then_some(distance)
}

/// O campo de visão (graus) que sobra com o zoom de uma mira.
pub fn zoomed(fov: f32, zoom: f32) -> f32 {
    if !(zoom.is_finite() && zoom > 0.0) {
        return fov;
    }
    2.0 * ((fov / 2.0).to_radians().tan() / zoom).atan().to_degrees()
}

/// O perto e o longe (`None` = infinito), em metros, de uma projeção (vetor em linha) com o perto em 1. `None` = não é uma.
pub fn planes(view_to_clip: &[[f32; 4]; 4]) -> Option<(f32, Option<f32>)> {
    // `p = a + b / z`.
    let (a, b) = (view_to_clip[2][2], view_to_clip[3][2]);
    (b > 0.0 && a.abs() < 0.5).then(|| (b / (1.0 - a), (a < 0.0).then(|| -b / a)))
}

/// Onde um ponto do mundo cai na imagem de um olho, de -1 a 1, para a direita e para cima. `half`: metade da abertura para o lado e
/// para cima, em radianos, igual dos dois lados. `None` = atrás do olho. O mundo tem Y para cima e a frente em -Z.
pub fn mark(eye: Pose, half: [f32; 2], point: Vec3) -> Option<[f32; 2]> {
    let seen = eye.inverse().transform_point(point);
    let depth = -seen.z;
    let [side, up] = half.map(f32::tan);
    (depth > 0.01).then(|| [seen.x / depth / side, seen.y / depth / up])
}

/// O ponto, afastado de `from` até pelo menos `least` metros, na mesma direção: de muito perto os olhos cruzam demais.
pub fn no_nearer(from: Vec3, point: Vec3, least: f32) -> Vec3 {
    let away = point - from;
    let far = away.length();
    if far >= least || far < 1e-4 {
        return point;
    }
    from + away * (least / far)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::math::{DepthRange, Handedness, Quat};

    #[test]
    fn a_point_in_the_world_is_seen_apart_by_each_eye() {
        let turned = Quat::from_yaw(0.7);
        let middle = Pose::new(Vec3::new(3.0, 1.6, -2.0), turned);
        let half = [50f32.to_radians(), 52f32.to_radians()];
        let eye = |x| Pose::new(middle.transform_point(Vec3::new(x, 0.0, 0.0)), turned);
        let ahead = |d: f32| middle.transform_point(Vec3::new(0.0, 0.0, -d));
        let apart = |d| {
            let [l, r] = [-0.032, 0.032].map(|x| mark(eye(x), half, ahead(d)).unwrap());
            assert!(
                l[1].abs() < 1e-5 && (l[0] + r[0]).abs() < 1e-5,
                "{l:?} {r:?}"
            );
            l[0] - r[0]
        };
        // Quanto mais perto, mais os dois olhos discordam, na medida da distância entre eles.
        assert!((apart(2.0) - 0.064 / 2.0 / half[0].tan()).abs() < 1e-5);
        assert!((apart(0.5) / apart(2.0) - 4.0).abs() < 1e-2);
        assert_eq!(mark(middle, half, ahead(-1.0)), None);
        let up = mark(
            middle,
            half,
            middle.transform_point(Vec3::new(1.0, 1.0, -2.0)),
        )
        .unwrap();
        assert!(up[0] > 0.0 && up[1] > 0.0);
    }

    #[test]
    fn what_is_too_near_moves_away_in_the_same_direction() {
        let from = Vec3::new(1.0, 1.0, 1.0);
        let moved = no_nearer(from, Vec3::new(1.0, 1.0, 0.8), 0.5);
        assert!(moved.distance(Vec3::new(1.0, 1.0, 0.5)) < 1e-5);
        let far = Vec3::new(1.0, 1.0, -3.0);
        assert_eq!(no_nearer(from, far, 0.5), far);
        assert_eq!(no_nearer(from, from, 0.5), from);
    }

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
            // Escala pelo campo de visão e pelo aspecto, e depois soma o deslocamento.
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

    #[test]
    fn os_planos_voltam_da_projecao() {
        let mut m = [[0.0; 4]; 4];
        (m[2][2], m[3][2]) = (0.0, 0.1);
        assert_eq!(planes(&m), Some((0.1, None)));
        let (n, f) = (0.1f32, 100.0f32);
        (m[2][2], m[3][2]) = (n / (n - f), f * n / (f - n));
        let (near, far) = planes(&m).unwrap();
        assert!((near - n).abs() < 1e-4 && (far.unwrap() - f).abs() < 0.1);
        // Perto em zero.
        (m[2][2], m[3][2]) = (1.0, -0.1);
        assert_eq!(planes(&m), None);
    }

    #[test]
    fn o_zoom_da_mira_fecha_a_lente() {
        let tangent = |fov: f32| (fov / 2.0).to_radians().tan();
        assert!((zoomed(59.2, 1.0) - 59.2).abs() < 1e-3);
        assert!((tangent(zoomed(59.2, 1.2)) * 1.2 - tangent(59.2)).abs() < 1e-5);
        assert_eq!(zoomed(59.2, 0.0), 59.2);
    }
}
