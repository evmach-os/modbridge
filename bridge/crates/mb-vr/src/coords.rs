//! Conversão entre os eixos do OpenXR e os de um motor.

use crate::math::{Pose, Quat, Vec3};

/// Eixos de um motor: para onde apontam a direita, o cima e a frente, e quantas unidades valem
/// um metro. Serve para motores de mão direita e de mão esquerda.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct EngineAxes {
    right: Vec3,
    up: Vec3,
    forward: Vec3,
    units_per_meter: f32,
}

impl EngineAxes {
    /// Eixos do próprio OpenXR.
    pub const OPENXR: Self = Self {
        right: Vec3::RIGHT,
        up: Vec3::UP,
        forward: Vec3::FORWARD,
        units_per_meter: 1.0,
    };

    /// Direita em +X, frente em +Y e cima em +Z, em metros.
    pub const Z_UP: Self = Self {
        right: Vec3::new(1.0, 0.0, 0.0),
        up: Vec3::new(0.0, 0.0, 1.0),
        forward: Vec3::new(0.0, 1.0, 0.0),
        units_per_meter: 1.0,
    };

    /// `None` se os eixos não forem unitários e perpendiculares, ou a escala não for positiva.
    pub fn new(right: Vec3, up: Vec3, forward: Vec3, units_per_meter: f32) -> Option<Self> {
        let unitario = |v: Vec3| (v.length() - 1.0).abs() < 1e-4;
        let perpendicular = |a: Vec3, b: Vec3| a.dot(b).abs() < 1e-4;
        let ok = [right, up, forward].into_iter().all(unitario)
            && perpendicular(right, up)
            && perpendicular(up, forward)
            && perpendicular(forward, right)
            && units_per_meter.is_finite()
            && units_per_meter > 0.0;
        ok.then_some(Self {
            right,
            up,
            forward,
            units_per_meter,
        })
    }

    /// Direção ou velocidade angular sem escala.
    pub fn direction_to_engine(&self, v: Vec3) -> Vec3 {
        self.right * v.x + self.up * v.y - self.forward * v.z
    }

    pub fn direction_from_engine(&self, v: Vec3) -> Vec3 {
        Vec3::new(self.right.dot(v), self.up.dot(v), -self.forward.dot(v))
    }

    /// Posição ou velocidade: metros viram unidades do motor.
    pub fn point_to_engine(&self, p: Vec3) -> Vec3 {
        self.direction_to_engine(p) * self.units_per_meter
    }

    pub fn point_from_engine(&self, p: Vec3) -> Vec3 {
        self.direction_from_engine(p) * (1.0 / self.units_per_meter)
    }

    /// +1 se o motor também é de mão direita, -1 se é de mão esquerda.
    fn sinal(&self) -> f32 {
        self.right.cross(self.up).dot(-self.forward).signum()
    }

    /// A identidade continua identidade: quem olhava para a frente do OpenXR olha para a frente
    /// do motor.
    pub fn rotation_to_engine(&self, q: Quat) -> Quat {
        let v = self.direction_to_engine(Vec3::new(q.x, q.y, q.z)) * self.sinal();
        Quat::new(v.x, v.y, v.z, q.w)
    }

    pub fn rotation_from_engine(&self, q: Quat) -> Quat {
        let v = self.direction_from_engine(Vec3::new(q.x, q.y, q.z)) * self.sinal();
        Quat::new(v.x, v.y, v.z, q.w)
    }

    /// Uma câmera do motor, que olha para `forward` com `up` para cima, nos nossos eixos e em metros.
    pub fn pose_looking(&self, at: Vec3, forward: Vec3, up: Vec3) -> Option<Pose> {
        let ours = |v| self.direction_from_engine(v).normalized();
        let (forward, up) = (ours(forward)?, ours(up)?);
        // Primeiro vira para a frente certa, depois acerta a inclinação.
        let axis = Vec3::FORWARD.cross(forward);
        let first = if axis.length() < 1e-4 && forward.dot(Vec3::FORWARD) < 0.0 {
            Quat::from_yaw(std::f32::consts::PI)
        } else {
            let turn = axis.length().atan2(forward.dot(Vec3::FORWARD));
            Quat::from_axis_angle(axis, turn)
        };
        let now = first.rotate(Vec3::UP);
        let roll = now.cross(up).dot(forward).atan2(now.dot(up));
        let rotation = (Quat::from_axis_angle(forward, roll) * first).normalized();
        Some(Pose::new(self.point_from_engine(at), rotation))
    }

    pub fn pose_to_engine(&self, p: Pose) -> Pose {
        Pose::new(
            self.point_to_engine(p.position),
            self.rotation_to_engine(p.rotation),
        )
    }

    pub fn pose_from_engine(&self, p: Pose) -> Pose {
        Pose::new(
            self.point_from_engine(p.position),
            self.rotation_from_engine(p.rotation),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn perto(a: Vec3, b: Vec3) {
        assert!(a.distance(b) < 1e-3, "{a:?} != {b:?}");
    }

    fn motores() -> [EngineAxes; 3] {
        let (x, y, z) = (
            Vec3::new(1.0, 0.0, 0.0),
            Vec3::new(0.0, 1.0, 0.0),
            Vec3::new(0.0, 0.0, 1.0),
        );
        [
            // Z para cima, Y para a frente, mão direita, em metros.
            EngineAxes::new(x, z, y, 1.0).unwrap(),
            // Y para cima, Z para a frente, mão esquerda.
            EngineAxes::new(x, y, z, 1.0).unwrap(),
            // X para a frente, Y direita, Z cima, mão esquerda, em centímetros.
            EngineAxes::new(y, z, x, 100.0).unwrap(),
        ]
    }

    #[test]
    fn eixos_e_escala() {
        let [zup, _, cm] = motores();
        perto(
            zup.point_to_engine(Vec3::new(1.0, 2.0, -3.0)),
            Vec3::new(1.0, 3.0, 2.0),
        );
        perto(
            cm.point_to_engine(Vec3::new(1.0, 2.0, -3.0)),
            Vec3::new(300.0, 100.0, 200.0),
        );
    }

    #[test]
    fn girar_e_converter_da_no_mesmo() {
        let q = Quat::from_yaw(0.8) * Quat::from_axis_angle(Vec3::RIGHT, 0.5);
        let v = Vec3::new(0.3, -1.0, 2.0);
        for m in motores() {
            perto(
                m.rotation_to_engine(q).rotate(m.direction_to_engine(v)),
                m.direction_to_engine(q.rotate(v)),
            );
        }
    }

    #[test]
    fn ida_e_volta() {
        let p = Pose::new(Vec3::new(0.1, 1.7, -0.4), Quat::from_yaw(-1.2));
        for m in motores() {
            let r = m.pose_from_engine(m.pose_to_engine(p));
            perto(r.position, p.position);
            perto(
                r.rotation.rotate(Vec3::FORWARD),
                p.rotation.rotate(Vec3::FORWARD),
            );
        }
    }

    #[test]
    fn eixos_invalidos_sao_recusados() {
        assert!(EngineAxes::new(Vec3::RIGHT, Vec3::RIGHT, Vec3::FORWARD, 1.0).is_none());
        assert!(EngineAxes::new(Vec3::RIGHT, Vec3::UP, Vec3::FORWARD, 0.0).is_none());
    }

    #[test]
    fn a_camera_do_jogo_vira_a_nossa() {
        let v = |[x, y, z]: [f32; 3]| Vec3::new(x, y, z);
        let ours = |[x, y, z]: [f32; 3]| Vec3::new(x, z, -y);
        for (forward, up) in [
            ([0.0, 1.0, 0.0], [0.0, 0.0, 1.0]),
            ([0.0, -1.0, 0.0], [0.0, 0.0, 1.0]),
            ([1.0, 0.0, 0.0], [0.0, 0.6, 0.8]),
            ([0.0, 0.6, -0.8], [0.0, 0.8, 0.6]),
        ] {
            let pose = EngineAxes::Z_UP
                .pose_looking(v([1.0, 2.0, 3.0]), v(forward), v(up))
                .unwrap();
            assert_eq!(pose.position, Vec3::new(1.0, 3.0, -2.0));
            assert!(pose.rotation.rotate(Vec3::FORWARD).distance(ours(forward)) < 1e-3);
            assert!(pose.rotation.rotate(Vec3::UP).distance(ours(up)) < 1e-3);
        }
    }
}
