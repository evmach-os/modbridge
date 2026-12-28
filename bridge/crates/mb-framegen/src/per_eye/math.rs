//! Da câmera do meio para a de um olho. Matrizes de vetor em linha, como as do Streamline.

use crate::sl::{Constants, Matrix, RayOptions};

/// Um olho em relação à câmera do meio.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Lens {
    /// Metros para a direita.
    pub aside: f32,
    /// Tangentes: esquerda, direita, cima, baixo.
    pub tangents: [f32; 4],
}

type Wide = [[f64; 4]; 4];

fn wide(m: &Matrix) -> Wide {
    m.map(|r| r.map(f64::from))
}

fn narrow(m: &Wide) -> Matrix {
    m.map(|r| r.map(|v| v as f32))
}

fn mul(a: &Wide, b: &Wide) -> Wide {
    std::array::from_fn(|r| std::array::from_fn(|c| (0..4).map(|i| a[r][i] * b[i][c]).sum()))
}

fn aside(x: f64) -> Wide {
    let mut m = [[0.0; 4]; 4];
    (0..4).for_each(|i| m[i][i] = 1.0);
    m[3][0] = x;
    m
}

fn inverse(m: &Wide) -> Option<Wide> {
    let mut a = *m;
    let mut b = aside(0.0);
    for i in 0..4 {
        let best = (i..4).max_by(|x, y| a[*x][i].abs().total_cmp(&a[*y][i].abs()))?;
        a.swap(i, best);
        b.swap(i, best);
        let p = a[i][i];
        if !p.is_finite() || p.abs() < 1e-12 {
            return None;
        }
        for c in 0..4 {
            a[i][c] /= p;
            b[i][c] /= p;
        }
        for r in (0..4).filter(|r| *r != i) {
            let f = a[r][i];
            for c in 0..4 {
                a[r][c] -= f * a[i][c];
                b[r][c] -= f * b[i][c];
            }
        }
    }
    Some(b)
}

/// A mesma projeção com outra lente.
fn projection(centre: &Wide, [l, r, u, d]: [f32; 4]) -> Wide {
    let [l, r, u, d] = [l, r, u, d].map(f64::from);
    let mut m = *centre;
    let forward = m[2][3].signum();
    m[0][0] = 2.0 / (r - l);
    m[1][1] = 2.0 / (u - d);
    m[2][0] = -forward * (r + l) / (r - l);
    m[2][1] = -forward * (u + d) / (u - d);
    m
}

/// As constantes de um quadro lado a lado, para um olho só. `jitter`: quanto vale, em pontos de um olho, um ponto do tremor
/// horizontal que o jogo informa. `None` = a câmera do jogo não faz sentido.
pub fn constants(whole: &Constants, eye: Lens, jitter: f32) -> Option<Constants> {
    let mut c = *whole;
    let centre = wide(&whole.view_to_clip);
    let back = inverse(&centre)?;
    let ours = projection(&centre, eye.tangents);
    let ours_back = inverse(&ours)?;
    c.view_to_clip = narrow(&ours);
    c.clip_to_view = narrow(&ours_back);
    // Do olho para o meio, o que a câmera andou, e de volta.
    let moved = mul(&mul(&centre, &wide(&whole.clip_to_previous)), &back);
    let x = f64::from(eye.aside);
    let moved = mul(&mul(&aside(x), &moved), &aside(-x));
    let previous = mul(&mul(&ours_back, &moved), &ours);
    if let Some(next) = inverse(&previous) {
        c.clip_to_previous = narrow(&previous);
        c.previous_to_clip = narrow(&next);
    }
    // A escala do jogo conta com a largura dos dois olhos.
    c.motion_scale[0] *= 2.0;
    c.jitter[0] *= jitter;
    for i in 0..3 {
        c.position[i] += whole.right[i] * eye.aside;
    }
    let [l, r, u, d] = eye.tangents;
    c.aspect = (r - l) / (u - d);
    Some(c)
}

/// As matrizes do Ray Reconstruction, a partir das da câmera do meio.
pub fn ray(whole: &RayOptions, eye: Lens) -> RayOptions {
    let x = f64::from(eye.aside);
    let mut o = *whole;
    o.world_to_view = narrow(&mul(&wide(&whole.world_to_view), &aside(-x)));
    o.view_to_world = narrow(&mul(&aside(x), &wide(&whole.view_to_world)));
    o
}

/// As matrizes são de vetor em linha e desta câmera?
pub fn matches(o: &RayOptions, c: &Constants) -> bool {
    let at = o.view_to_world[3];
    (0..3).all(|i| (at[i] - c.position[i]).abs() < 0.01 + 1e-5 * at[i].abs())
}

#[cfg(test)]
pub mod tests {
    use super::*;
    use crate::sl::{Base, CONSTANTS};

    fn apply(m: &Matrix, p: [f64; 4]) -> [f64; 4] {
        std::array::from_fn(|c| (0..4).map(|r| p[r] * f64::from(m[r][c])).sum())
    }

    fn screen(p: [f64; 4]) -> [f64; 2] {
        [p[0] / p[3], p[1] / p[3]]
    }

    /// Câmera do meio parada em `at`, olhando para +Y do mundo e girada `yaw`.
    fn views(at: [f64; 3], yaw: f64) -> (Wide, Wide) {
        let (s, c) = yaw.sin_cos();
        // Linhas: direita, cima e frente da câmera, no mundo; a vista olha para +Z.
        let world = [
            [c, s, 0.0, 0.0],
            [0.0, 0.0, 1.0, 0.0],
            [-s, c, 0.0, 0.0],
            [at[0], at[1], at[2], 1.0],
        ];
        (inverse(&world).unwrap(), world)
    }

    pub fn game() -> (Constants, RayOptions) {
        let centre = projection(
            &[
                [0.0; 4],
                [0.0; 4],
                [0.0, 0.0, -1e-6, 1.0],
                [0.0, 0.0, 0.02, 0.0],
            ],
            [-1.3, 1.3, 1.1, -1.2],
        );
        let (now, world) = views([10.0, 20.0, 3.0], 0.2);
        let (then, _) = views([10.02, 19.97, 3.01], 0.17);
        let back = inverse(&centre).unwrap();
        let moved = mul(&mul(&mul(&back, &world), &then), &centre);
        // SAFETY: só números e ponteiros: zero é válido.
        let (mut c, mut o): (Constants, RayOptions) = unsafe { std::mem::zeroed() };
        c.base = Base {
            next: std::ptr::null(),
            kind: CONSTANTS,
            version: 2,
        };
        c.view_to_clip = narrow(&centre);
        c.clip_to_view = narrow(&back);
        c.clip_to_previous = narrow(&moved);
        c.motion_scale = [0.5, 1.0];
        c.jitter = [0.5, -0.25];
        c.position = [10.0, 20.0, 3.0];
        c.right = [0.2f32.cos(), 0.2f32.sin(), 0.0];
        o.world_to_view = narrow(&now);
        o.view_to_world = narrow(&world);
        (c, o)
    }

    #[test]
    fn cada_olho_ve_o_ponto_no_lugar_dele() {
        let (c, o) = game();
        assert!(matches(&o, &c));
        for (x, tangents) in [
            (-0.032, [-1.3, 0.9, 1.1, -1.2]),
            (0.032, [-0.9, 1.3, 1.1, -1.2]),
        ] {
            let eye = Lens { aside: x, tangents };
            let e = constants(&c, eye, 0.5).unwrap();
            let r = ray(&o, eye);
            assert!(matches(&r, &e), "a câmera do olho está no lugar do olho");
            let point = [10.4, 21.5, 3.3, 1.0];
            // A conta direta: a câmera do olho agora e antes.
            let seen = |at: [f64; 3], yaw: f64| {
                let (s, k) = yaw.sin_cos();
                let at = [at[0] + k * x as f64, at[1] + s * x as f64, at[2]];
                let v = apply(&narrow(&views(at, yaw).0), point);
                let [l, r, u, d] = tangents.map(f64::from);
                let t = [v[0] / v[2], v[1] / v[2]];
                [
                    (2.0 * t[0] - l - r) / (r - l),
                    (2.0 * t[1] - u - d) / (u - d),
                ]
            };
            let clip = apply(&e.view_to_clip, apply(&r.world_to_view, point));
            let now = seen([10.0, 20.0, 3.0], 0.2);
            let then = seen([10.02, 19.97, 3.01], 0.17);
            let close = |a: [f64; 2], b: [f64; 2]| (0..2).all(|i| (a[i] - b[i]).abs() < 1e-3);
            assert!(close(screen(clip), now), "{:?} {now:?}", screen(clip));
            let before = screen(apply(&e.clip_to_previous, clip));
            assert!(close(before, then), "{before:?} {then:?}");
            let again = apply(&e.previous_to_clip, apply(&e.clip_to_previous, clip));
            assert!(close(screen(again), now));
            assert_eq!(e.motion_scale, [1.0, 1.0]);
            assert_eq!(e.jitter, [0.25, -0.25]);
        }
    }

    #[test]
    fn camera_vazia_nao_vale() {
        let (mut c, _) = game();
        c.view_to_clip = [[0.0; 4]; 4];
        let eye = Lens {
            aside: 0.03,
            tangents: [-1.0, 1.0, 1.0, -1.0],
        };
        assert!(constants(&c, eye, 0.5).is_none());
    }
}
