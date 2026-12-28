//! Vetores, rotações, poses e projeção.
//!
//! Convenção do OpenXR: metros, mão direita, +X direita, +Y cima, **-Z frente**. As matrizes
//! multiplicam vetores coluna (`M * v`) e são guardadas por linhas.

use std::ops::{Add, Mul, Neg, Sub};

#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Vec3 {
    pub x: f32,
    pub y: f32,
    pub z: f32,
}

impl Vec3 {
    pub const ZERO: Self = Self::new(0.0, 0.0, 0.0);
    pub const RIGHT: Self = Self::new(1.0, 0.0, 0.0);
    pub const UP: Self = Self::new(0.0, 1.0, 0.0);
    pub const FORWARD: Self = Self::new(0.0, 0.0, -1.0);

    pub const fn new(x: f32, y: f32, z: f32) -> Self {
        Self { x, y, z }
    }

    pub fn dot(self, o: Self) -> f32 {
        self.x * o.x + self.y * o.y + self.z * o.z
    }

    pub fn cross(self, o: Self) -> Self {
        Self::new(
            self.y * o.z - self.z * o.y,
            self.z * o.x - self.x * o.z,
            self.x * o.y - self.y * o.x,
        )
    }

    pub fn length(self) -> f32 {
        self.dot(self).sqrt()
    }

    pub fn distance(self, o: Self) -> f32 {
        (self - o).length()
    }

    /// `None` para vetor nulo ou inválido.
    pub fn normalized(self) -> Option<Self> {
        let n = self.length();
        (n.is_finite() && n > 1e-6).then(|| self * (1.0 / n))
    }

    pub fn lerp(self, o: Self, t: f32) -> Self {
        self + (o - self) * t
    }

    pub fn is_finite(self) -> bool {
        self.x.is_finite() && self.y.is_finite() && self.z.is_finite()
    }
}

impl Add for Vec3 {
    type Output = Self;
    fn add(self, o: Self) -> Self {
        Self::new(self.x + o.x, self.y + o.y, self.z + o.z)
    }
}

impl Sub for Vec3 {
    type Output = Self;
    fn sub(self, o: Self) -> Self {
        Self::new(self.x - o.x, self.y - o.y, self.z - o.z)
    }
}

impl Mul<f32> for Vec3 {
    type Output = Self;
    fn mul(self, k: f32) -> Self {
        Self::new(self.x * k, self.y * k, self.z * k)
    }
}

impl Neg for Vec3 {
    type Output = Self;
    fn neg(self) -> Self {
        self * -1.0
    }
}

/// Rotação (quatérnio unitário).
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Quat {
    pub x: f32,
    pub y: f32,
    pub z: f32,
    pub w: f32,
}

impl Default for Quat {
    fn default() -> Self {
        Self::IDENTITY
    }
}

impl Quat {
    pub const IDENTITY: Self = Self::new(0.0, 0.0, 0.0, 1.0);

    pub const fn new(x: f32, y: f32, z: f32, w: f32) -> Self {
        Self { x, y, z, w }
    }

    /// Rotação de `angle` radianos em volta de `axis` (regra da mão direita).
    pub fn from_axis_angle(axis: Vec3, angle: f32) -> Self {
        let Some(a) = axis.normalized() else {
            return Self::IDENTITY;
        };
        let (s, c) = (angle * 0.5).sin_cos();
        Self::new(a.x * s, a.y * s, a.z * s, c)
    }

    /// Dos eixos já perpendiculares e de tamanho 1. `back` é o contrário da frente.
    pub fn from_axes(right: Vec3, up: Vec3, back: Vec3) -> Self {
        let (x, y, z) = (right, up, back);
        let q = if x.x + y.y + z.z > 0.0 {
            Self::new(y.z - z.y, z.x - x.z, x.y - y.x, 1.0 + x.x + y.y + z.z)
        } else if x.x > y.y && x.x > z.z {
            Self::new(1.0 + x.x - y.y - z.z, y.x + x.y, z.x + x.z, y.z - z.y)
        } else if y.y > z.z {
            Self::new(y.x + x.y, 1.0 + y.y - x.x - z.z, z.y + y.z, z.x - x.z)
        } else {
            Self::new(z.x + x.z, z.y + y.z, 1.0 + z.z - x.x - y.y, x.y - y.x)
        };
        q.normalized()
    }

    /// Giro em volta de +Y. Positivo = para a esquerda.
    pub fn from_yaw(angle: f32) -> Self {
        Self::from_axis_angle(Vec3::UP, angle)
    }

    pub fn conjugate(self) -> Self {
        Self::new(-self.x, -self.y, -self.z, self.w)
    }

    /// Um quatérnio nulo ou inválido vira a identidade.
    pub fn normalized(self) -> Self {
        let n = (self.x * self.x + self.y * self.y + self.z * self.z + self.w * self.w).sqrt();
        if !n.is_finite() || n < 1e-6 {
            return Self::IDENTITY;
        }
        Self::new(self.x / n, self.y / n, self.z / n, self.w / n)
    }

    pub fn rotate(self, v: Vec3) -> Vec3 {
        let q = Vec3::new(self.x, self.y, self.z);
        let t = q.cross(v) * 2.0;
        v + t * self.w + q.cross(t)
    }

    /// Só o giro horizontal: para onde a cabeça aponta, sem inclinação. Olhando reto para
    /// cima ou para baixo a frente não tem direção horizontal, então vale o topo da cabeça.
    pub fn heading(self) -> f32 {
        let f = self.rotate(Vec3::FORWARD);
        let up = self.rotate(Vec3::UP);
        let h = if f.x.hypot(f.z) > 0.2 {
            f
        } else if f.y < 0.0 {
            up
        } else {
            -up
        };
        (-h.x).atan2(-h.z)
    }
}

impl Mul for Quat {
    type Output = Self;
    /// `a * b`: aplica `b` e depois `a`.
    fn mul(self, o: Self) -> Self {
        Self::new(
            self.w * o.x + self.x * o.w + self.y * o.z - self.z * o.y,
            self.w * o.y - self.x * o.z + self.y * o.w + self.z * o.x,
            self.w * o.z + self.x * o.y - self.y * o.x + self.z * o.w,
            self.w * o.w - self.x * o.x - self.y * o.y - self.z * o.z,
        )
    }
}

/// Posição e rotação de um objeto num espaço.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Pose {
    pub position: Vec3,
    pub rotation: Quat,
}

impl Pose {
    pub const IDENTITY: Self = Self::new(Vec3::ZERO, Quat::IDENTITY);

    pub const fn new(position: Vec3, rotation: Quat) -> Self {
        Self { position, rotation }
    }

    /// Leva um ponto do espaço do objeto para o espaço de fora.
    pub fn transform_point(self, p: Vec3) -> Vec3 {
        self.position + self.rotation.rotate(p)
    }

    pub fn inverse(self) -> Self {
        let r = self.rotation.conjugate();
        Self::new(-r.rotate(self.position), r)
    }

    /// Matriz do objeto para o espaço de fora (matriz de mundo).
    pub fn to_matrix(self) -> Mat4 {
        let (x, y, z) = (
            self.rotation.rotate(Vec3::RIGHT),
            self.rotation.rotate(Vec3::UP),
            self.rotation.rotate(Vec3::new(0.0, 0.0, 1.0)),
        );
        let p = self.position;
        Mat4([
            [x.x, y.x, z.x, p.x],
            [x.y, y.y, z.y, p.y],
            [x.z, y.z, z.z, p.z],
            [0.0, 0.0, 0.0, 1.0],
        ])
    }

    /// Matriz de vista de uma câmera nesta pose.
    pub fn to_view_matrix(self) -> Mat4 {
        self.inverse().to_matrix()
    }
}

impl Mul for Pose {
    type Output = Self;
    /// `a * b`: `b` está no espaço de `a`; o resultado, no espaço em que `a` está.
    fn mul(self, o: Self) -> Self {
        Self::new(
            self.transform_point(o.position),
            (self.rotation * o.rotation).normalized(),
        )
    }
}

/// Matriz 4x4 por linhas, para vetores coluna.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Mat4(pub [[f32; 4]; 4]);

impl Mat4 {
    pub const IDENTITY: Self = Self([
        [1.0, 0.0, 0.0, 0.0],
        [0.0, 1.0, 0.0, 0.0],
        [0.0, 0.0, 1.0, 0.0],
        [0.0, 0.0, 0.0, 1.0],
    ]);

    pub fn scale(s: Vec3) -> Self {
        let mut m = Self::IDENTITY;
        m.0[0][0] = s.x;
        m.0[1][1] = s.y;
        m.0[2][2] = s.z;
        m
    }

    /// Para motores que usam vetores linha (`v * M`), como o DirectXMath.
    pub fn transposed(self) -> Self {
        let mut m = [[0.0; 4]; 4];
        for (l, linha) in m.iter_mut().enumerate() {
            for (c, v) in linha.iter_mut().enumerate() {
                *v = self.0[c][l];
            }
        }
        Self(m)
    }

    pub fn transform(self, v: [f32; 4]) -> [f32; 4] {
        self.0
            .map(|l| l[0] * v[0] + l[1] * v[1] + l[2] * v[2] + l[3] * v[3])
    }

    /// Projeta um ponto: x e y de -1 a 1 (y para cima) e a profundidade. `None` se estiver
    /// atrás da câmera.
    pub fn project(self, p: Vec3) -> Option<Vec3> {
        let [x, y, z, w] = self.transform([p.x, p.y, p.z, 1.0]);
        (w > 1e-6).then(|| Vec3::new(x / w, y / w, z / w))
    }
}

impl Mul for Mat4 {
    type Output = Self;
    fn mul(self, o: Self) -> Self {
        // (A·B)ᵀ = colunas de B transformadas por A.
        Self(o.transposed().0.map(|c| self.transform(c))).transposed()
    }
}

/// Campo de visão de um olho, em radianos a partir do centro. Esquerda e baixo são negativos.
/// Cada olho tem o seu, e não é simétrico.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Fov {
    pub left: f32,
    pub right: f32,
    pub up: f32,
    pub down: f32,
}

/// Para onde a câmera do motor olha no espaço de vista.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Handedness {
    /// Frente em -Z, como no OpenXR. É a que combina com [`Pose::to_view_matrix`].
    #[default]
    Right,
    /// Frente em +Z, comum em motores D3D.
    Left,
}

/// Como gerar a matriz de projeção no estilo D3D (profundidade de 0 a 1).
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct DepthRange {
    pub near: f32,
    /// `None` = infinito.
    pub far: Option<f32>,
    /// Perto = 1 e longe = 0. Melhor precisão; pede teste de profundidade `GREATER`.
    pub reversed: bool,
    pub handedness: Handedness,
}

impl Default for DepthRange {
    fn default() -> Self {
        Self {
            near: 0.05,
            far: None,
            reversed: true,
            handedness: Handedness::Right,
        }
    }
}

impl Fov {
    /// Projeção assimétrica exata: as bordas da imagem caem nos ângulos que o headset pediu.
    pub fn projection(self, d: DepthRange) -> Mat4 {
        let (l, r) = (self.left.tan(), self.right.tan());
        let (t, b) = (self.up.tan(), self.down.tan());
        // Sinal da frente no espaço de vista.
        let s = match d.handedness {
            Handedness::Right => -1.0,
            Handedness::Left => 1.0,
        };
        let n = d.near;
        // Em função da distância à frente (w): z/w = a + c/w.
        let (a, c) = match (d.far, d.reversed) {
            (Some(f), false) => (f / (f - n), -n * f / (f - n)),
            (Some(f), true) => (-n / (f - n), n * f / (f - n)),
            (None, false) => (1.0, -n),
            (None, true) => (0.0, n),
        };
        Mat4([
            [2.0 / (r - l), 0.0, -s * (r + l) / (r - l), 0.0],
            [0.0, 2.0 / (t - b), -s * (t + b) / (t - b), 0.0],
            [0.0, 0.0, s * a, c],
            [0.0, 0.0, s, 0.0],
        ])
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::f32::consts::{FRAC_PI_2, PI};

    pub fn perto(a: Vec3, b: Vec3) {
        assert!(a.distance(b) < 1e-4, "{a:?} != {b:?}");
    }

    const OLHO: Fov = Fov {
        left: -0.94,
        right: 0.70,
        up: 0.77,
        down: -0.96,
    };

    fn na_borda(horizontal: f32, vertical: f32, dist: f32) -> Vec3 {
        Vec3::new(horizontal.tan() * dist, vertical.tan() * dist, -dist)
    }

    #[test]
    fn bordas_do_campo_de_visao_caem_nas_bordas_da_imagem() {
        for far in [None, Some(500.0)] {
            for reversed in [false, true] {
                let m = OLHO.projection(DepthRange {
                    far,
                    reversed,
                    ..Default::default()
                });
                let a = m.project(na_borda(OLHO.left, OLHO.up, 3.0)).unwrap();
                let b = m.project(na_borda(OLHO.right, OLHO.down, 7.0)).unwrap();
                assert!(
                    (a.x + 1.0).abs() < 1e-5 && (a.y - 1.0).abs() < 1e-5,
                    "{a:?}"
                );
                assert!(
                    (b.x - 1.0).abs() < 1e-5 && (b.y + 1.0).abs() < 1e-5,
                    "{b:?}"
                );
            }
        }
    }

    #[test]
    fn profundidade_normal_invertida_e_infinita() {
        let z = |far, reversed, dist: f32| {
            OLHO.projection(DepthRange {
                near: 0.1,
                far,
                reversed,
                ..Default::default()
            })
            .project(Vec3::new(0.0, 0.0, -dist))
            .unwrap()
            .z
        };
        for (far, longe) in [(Some(100.0), 100.0), (None, 1e6)] {
            assert!(z(far, false, 0.1).abs() < 1e-5);
            assert!((z(far, false, longe) - 1.0).abs() < 1e-5);
            assert!((z(far, true, 0.1) - 1.0).abs() < 1e-5);
            assert!(z(far, true, longe).abs() < 1e-5);
            assert!(z(far, true, 1.0) > z(far, true, 2.0));
        }
    }

    #[test]
    fn mao_esquerda_projeta_igual_com_z_trocado() {
        for reversed in [false, true] {
            let base = DepthRange {
                far: Some(50.0),
                reversed,
                ..Default::default()
            };
            let rh = OLHO.projection(base);
            let lh = OLHO.projection(DepthRange {
                handedness: Handedness::Left,
                ..base
            });
            let a = rh.project(Vec3::new(0.3, -0.2, -4.0)).unwrap();
            let b = lh.project(Vec3::new(0.3, -0.2, 4.0)).unwrap();
            perto(a, b);
        }
    }

    #[test]
    fn paralaxe_e_a_esperada() {
        // Olhos paralelos: a diferença entre as imagens é ipd / distância (em tangente).
        let (ipd, dist) = (0.063, 2.0);
        let ponto = Vec3::new(0.0, 0.0, -dist);
        let x = |lado: f32| {
            let olho = Pose::new(Vec3::new(lado * ipd / 2.0, 0.0, 0.0), Quat::IDENTITY);
            (OLHO.projection(DepthRange::default()) * olho.to_view_matrix())
                .project(ponto)
                .unwrap()
                .x
        };
        let largura = OLHO.right.tan() - OLHO.left.tan();
        let tangente = (x(-1.0) - x(1.0)) * largura / 2.0;
        assert!((tangente - ipd / dist).abs() < 1e-5, "{tangente}");
    }

    #[test]
    fn pose_inversa_e_matrizes_concordam() {
        let p = Pose::new(
            Vec3::new(1.0, 2.0, -3.0),
            Quat::from_yaw(0.7) * Quat::from_axis_angle(Vec3::RIGHT, -0.4),
        );
        let v = Vec3::new(0.2, -0.5, 0.9);
        perto((p * p.inverse()).transform_point(v), v);
        let m = p.to_matrix().transform([v.x, v.y, v.z, 1.0]);
        perto(Vec3::new(m[0], m[1], m[2]), p.transform_point(v));
        let id = p.to_view_matrix() * p.to_matrix();
        perto(id.project(v).unwrap(), v);
    }

    #[test]
    fn giro_horizontal_ignora_inclinacao() {
        for yaw in [-2.5, -1.0, 0.0, 0.5, 3.0] {
            for pitch in [-FRAC_PI_2, -1.5, -0.6, 0.0, 0.9, FRAC_PI_2] {
                let q = Quat::from_yaw(yaw) * Quat::from_axis_angle(Vec3::RIGHT, pitch);
                let erro = (q.heading() - yaw + PI).rem_euclid(2.0 * PI) - PI;
                assert!(
                    erro.abs() < 1e-3,
                    "yaw {yaw} pitch {pitch}: {}",
                    q.heading()
                );
            }
        }
        // Positivo é para a esquerda.
        perto(
            Quat::from_yaw(FRAC_PI_2).rotate(Vec3::FORWARD),
            Vec3::new(-1.0, 0.0, 0.0),
        );
    }

    #[test]
    fn quaternio_invalido_vira_identidade() {
        assert_eq!(Quat::new(0.0, 0.0, 0.0, 0.0).normalized(), Quat::IDENTITY);
        assert_eq!(
            Quat::new(f32::NAN, 0.0, 0.0, 1.0).normalized(),
            Quat::IDENTITY
        );
    }
}
