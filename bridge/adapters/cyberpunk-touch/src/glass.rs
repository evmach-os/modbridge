//! Do dedo no mundo ao ponto na tela.
//!
//! O jogo só responde em que ponto da tela um raio cai, sem dizer a que distância. Com três raios dá para saber: um reto,
//! um reto ao lado (quanto vale um metro nos pontos da tela) e um inclinado (quanto mais longe a tela, mais ele se afasta).
//!
//! ```text
//!   dedo ·──────────► reto
//!        ·──────────► ao lado
//!        ·─── ─ ─ ──► inclinado
//! ```
//!
//! Serve para tela de qualquer forma, desde que ela seja quase plana debaixo do dedo.

use mb_vr::math::Vec3;

/// O raio parte daqui à frente do dedo: também acha a tela que ele já atravessou.
const AHEAD: f32 = 0.15;
/// Distância entre os raios retos, em metros.
const STEP: f32 = 0.01;
const TILT: f32 = 0.1;

/// Como o jogo recebe um raio.
#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Ray {
    pub origin: [f32; 3],
    pub direction: [f32; 3],
}

impl Ray {
    fn new(origin: Vec3, direction: Vec3) -> Self {
        Self {
            origin: [origin.x, origin.y, origin.z],
            direction: [direction.x, direction.y, direction.z],
        }
    }
}

/// O dedo diante de uma tela.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Sample {
    /// O ponto da tela, nas medidas dela: x para a direita, y para baixo.
    pub at: [f32; 2],
    /// Metros até a tela; negativo = já atravessou.
    pub depth: f32,
    /// Quantas medidas da tela cabem num metro.
    pub per_metre: f32,
}

/// `normal` sai da tela para quem olha; `pick` diz em que ponto dela um raio cai.
pub fn sample(
    tip: Vec3,
    normal: Vec3,
    mut pick: impl FnMut(&Ray) -> Option<[f32; 2]>,
) -> Option<Sample> {
    let start = tip + normal * AHEAD;
    let straight = normal * -1.0;
    let at = pick(&Ray::new(start, straight))?;
    let side = beside(normal)?;
    // Perto da borda, um dos lados cai fora da tela.
    for side in [side, side * -1.0] {
        let (Some(next), Some(tilted)) = (
            pick(&Ray::new(start + side * STEP, straight)),
            pick(&Ray::new(start, straight + side * TILT)),
        ) else {
            continue;
        };
        let step = [next[0] - at[0], next[1] - at[1]];
        let length = step[0].hypot(step[1]);
        let shift = (tilted[0] - at[0]) * step[0] + (tilted[1] - at[1]) * step[1];
        let per_metre = length / STEP;
        let depth = shift / length / per_metre / TILT - AHEAD;
        return (length > 0.0 && depth.is_finite()).then_some(Sample {
            at,
            depth,
            per_metre,
        });
    }
    None
}

/// Uma direção deitada na tela.
fn beside(normal: Vec3) -> Option<Vec3> {
    let up = if normal.z.abs() < 0.9 {
        Vec3::new(0.0, 0.0, 1.0)
    } else {
        Vec3::new(0.0, 1.0, 0.0)
    };
    normal.cross(up).normalized()
}

/// Um retângulo na tela.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Rect {
    pub min: [f32; 2],
    pub max: [f32; 2],
}

impl Rect {
    pub const EMPTY: Self = Self {
        min: [0.0; 2],
        max: [0.0; 2],
    };

    pub fn contains(&self, at: [f32; 2]) -> bool {
        (0..2).all(|i| at[i] >= self.min[i] && at[i] < self.max[i])
    }

    pub fn scaled(&self, by: f32) -> Self {
        Self {
            min: self.min.map(|v| v * by),
            max: self.max.map(|v| v * by),
        }
    }

    /// A parte comum. Sem ela, um retângulo que não contém nada.
    pub fn within(&self, other: &Self) -> Self {
        Self {
            min: [0, 1].map(|i| self.min[i].max(other.min[i])),
            max: [0, 1].map(|i| self.max[i].min(other.max[i])),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Uma tela de 1 × 0,5 m e 1920 × 960 medidas, com o centro em `centre`.
    fn screen(centre: Vec3, normal: Vec3) -> impl Fn(&Ray) -> Option<[f32; 2]> {
        let right = beside(normal).unwrap() * -1.0;
        let up = right.cross(normal) * -1.0;
        move |ray| {
            let v = |a: [f32; 3]| Vec3::new(a[0], a[1], a[2]);
            let (o, d) = (v(ray.origin), v(ray.direction));
            let t = (centre - o).dot(normal) / d.dot(normal);
            let p = o + d * t - centre;
            let (x, y) = (p.dot(right), p.dot(up));
            (t >= 0.0 && x.abs() <= 0.5 && y.abs() <= 0.25)
                .then_some([(x + 0.5) * 1920.0, (0.25 - y) * 1920.0])
        }
    }

    #[test]
    fn a_distancia_sai_dos_tres_raios() {
        let centre = Vec3::new(-13.0, 10.0, 11.0);
        for normal in [
            Vec3::new(0.0, -1.0, 0.0),
            Vec3::new(0.6, 0.0, 0.8),
            Vec3::new(0.0, 0.0, 1.0),
        ] {
            let pick = screen(centre, normal);
            for depth in [0.12, 0.05, 0.004, 0.0, -0.03, -0.09] {
                let s = sample(centre + normal * depth, normal, &pick).unwrap();
                assert!((s.depth - depth).abs() < 5e-4, "{s:?} {depth}");
                assert!((s.at[0] - 960.0).abs() < 0.5 && (s.at[1] - 480.0).abs() < 0.5);
                assert!((s.per_metre - 1920.0).abs() < 5.0, "{s:?}");
            }
        }
    }

    #[test]
    fn a_borda_funciona_e_fora_da_tela_nao_ha_nada() {
        let normal = Vec3::new(0.0, -1.0, 0.0);
        let pick = screen(Vec3::ZERO, normal);
        for x in [-0.499, 0.499] {
            let s = sample(Vec3::new(x, -0.02, 0.0), normal, &pick).unwrap();
            assert!((s.depth - 0.02).abs() < 5e-4, "{s:?}");
        }
        assert_eq!(sample(Vec3::new(0.51, -0.02, 0.0), normal, &pick), None);
        assert_eq!(sample(Vec3::new(0.0, 0.3, 0.0), normal, &pick), None);
    }

    #[test]
    fn retangulos() {
        let a = Rect {
            min: [0.0, 0.0],
            max: [10.0, 10.0],
        };
        let b = Rect {
            min: [5.0, 20.0],
            max: [15.0, 30.0],
        };
        assert!(a.contains([0.0, 9.9]) && !a.contains([10.0, 5.0]));
        assert!(!a.within(&b).contains([6.0, 15.0]));
        assert!(!Rect::EMPTY.contains([0.0, 0.0]));
        assert!(b.scaled(8.0).contains([119.0, 239.0]));
    }
}
