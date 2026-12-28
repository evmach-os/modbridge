//! Utilitários geométricos para [`Vec3`] e [`Rotation`], e construtores de
//! [`EntityRef`]. Unidades do protocolo: metros e graus.

use crate::v1::{EntityRef, Rotation, Vec3};

impl Vec3 {
    /// Vetor nulo.
    pub const ZERO: Vec3 = Vec3 {
        x: 0.0,
        y: 0.0,
        z: 0.0,
    };

    /// Cria um vetor.
    pub const fn new(x: f64, y: f64, z: f64) -> Self {
        Vec3 { x, y, z }
    }

    /// Soma componente a componente.
    pub fn plus(&self, other: &Vec3) -> Vec3 {
        Vec3::new(self.x + other.x, self.y + other.y, self.z + other.z)
    }

    /// Subtração componente a componente (`self - other`).
    pub fn minus(&self, other: &Vec3) -> Vec3 {
        Vec3::new(self.x - other.x, self.y - other.y, self.z - other.z)
    }

    /// Multiplicação por escalar.
    pub fn scaled(&self, k: f64) -> Vec3 {
        Vec3::new(self.x * k, self.y * k, self.z * k)
    }

    /// Produto escalar.
    pub fn dot(&self, other: &Vec3) -> f64 {
        self.x * other.x + self.y * other.y + self.z * other.z
    }

    /// Comprimento.
    pub fn length(&self) -> f64 {
        self.dot(self).sqrt()
    }

    /// Comprimento no plano horizontal (XZ).
    pub fn length_xz(&self) -> f64 {
        (self.x * self.x + self.z * self.z).sqrt()
    }

    /// Distância até outro ponto.
    pub fn distance(&self, other: &Vec3) -> f64 {
        self.minus(other).length()
    }

    /// Distância horizontal (XZ) até outro ponto.
    pub fn distance_xz(&self, other: &Vec3) -> f64 {
        self.minus(other).length_xz()
    }

    /// Vetor unitário na mesma direção (nulo se o comprimento for ~0).
    pub fn normalized(&self) -> Vec3 {
        let len = self.length();
        if len <= f64::EPSILON {
            Vec3::ZERO
        } else {
            self.scaled(1.0 / len)
        }
    }

    /// Todos os componentes são finitos (sem NaN/infinito).
    pub fn is_finite(&self) -> bool {
        self.x.is_finite() && self.y.is_finite() && self.z.is_finite()
    }

    /// Ângulo entre dois vetores, em graus (0 se algum for nulo).
    pub fn angle_deg(&self, other: &Vec3) -> f64 {
        let denom = self.length() * other.length();
        if denom <= f64::EPSILON {
            return 0.0;
        }
        (self.dot(other) / denom)
            .clamp(-1.0, 1.0)
            .acos()
            .to_degrees()
    }
}

impl Rotation {
    /// Cria uma rotação (roll = 0).
    pub const fn new(yaw: f32, pitch: f32) -> Self {
        Rotation {
            yaw,
            pitch,
            roll: 0.0,
        }
    }
}

impl EntityRef {
    /// Cria uma referência de entidade.
    pub fn new(game: impl Into<String>, session: impl Into<String>, id: impl Into<String>) -> Self {
        EntityRef {
            game: game.into(),
            session: session.into(),
            id: id.into(),
        }
    }

    /// Referência vazia ("nenhuma entidade").
    pub fn is_empty(&self) -> bool {
        self.id.is_empty()
    }
}

/// Normaliza um ângulo em graus para o intervalo `[-180, 180)`.
pub fn wrap_degrees(angle: f32) -> f32 {
    let mut a = angle % 360.0;
    if a >= 180.0 {
        a -= 360.0;
    }
    if a < -180.0 {
        a += 360.0;
    }
    a
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn vector_ops() {
        let a = Vec3::new(1.0, 2.0, 2.0);
        assert!((a.length() - 3.0).abs() < 1e-9);
        let b = Vec3::new(1.0, 0.0, 0.0);
        assert!((a.minus(&b).length() - (8.0f64).sqrt()).abs() < 1e-9);
        assert!((Vec3::new(0.0, 0.0, 1.0).angle_deg(&b) - 90.0).abs() < 1e-9);
        assert_eq!(Vec3::ZERO.normalized(), Vec3::ZERO);
    }

    #[test]
    fn wraps_degrees() {
        assert!((wrap_degrees(190.0) - (-170.0)).abs() < 1e-4);
        assert!((wrap_degrees(-190.0) - 170.0).abs() < 1e-4);
        assert!((wrap_degrees(720.0)).abs() < 1e-4);
    }
}
