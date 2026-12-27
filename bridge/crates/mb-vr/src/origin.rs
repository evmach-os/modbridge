//! Postura e recentralizar: onde fica a origem do espaço que o jogo recebe.
//!
//! | Postura | Origem | Altura zero |
//! | --- | --- | --- |
//! | Sentado | a cabeça, na hora de recentralizar | altura dos olhos |
//! | Em pé | o chão, embaixo da cabeça | o chão |
//!
//! Nas duas, -Z é para onde o usuário olhava. Só o giro horizontal entra: a cabeça inclinada
//! não pode inclinar o mundo.

use crate::math::{Pose, Quat, Vec3};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Posture {
    #[default]
    Seated,
    Standing,
}

/// Espaço de referência do runtime usado como base.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum BaseSpace {
    /// Origem perto da cabeça; a altura do chão não é conhecida.
    Local,
    /// Origem no chão da área de jogo.
    Stage,
}

/// Espaço do jogo: uma base do runtime mais um deslocamento nosso.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Origin {
    pub base: BaseSpace,
    /// A origem do jogo, vista da base.
    pub offset: Pose,
}

impl Origin {
    /// Base para a postura. Em pé sem `Stage` (área não configurada) usa `Local`, e a altura do
    /// chão passa a ser estimada.
    pub fn base_for(posture: Posture, has_stage: bool) -> BaseSpace {
        match posture {
            Posture::Standing if has_stage => BaseSpace::Stage,
            _ => BaseSpace::Local,
        }
    }

    /// Origem usada antes da primeira pose da cabeça.
    pub fn initial(posture: Posture, has_stage: bool, eye_height: f32) -> Self {
        let base = Self::base_for(posture, has_stage);
        let y = match (posture, base) {
            (Posture::Standing, BaseSpace::Local) => -eye_height,
            _ => 0.0,
        };
        Self {
            base,
            offset: Pose::new(Vec3::new(0.0, y, 0.0), Quat::IDENTITY),
        }
    }

    /// Recentraliza. `head` é a cabeça vista da base; `eye_height` é a altura dos olhos em pé,
    /// usada só quando o chão não é conhecido.
    pub fn recentered(posture: Posture, has_stage: bool, eye_height: f32, head: Pose) -> Self {
        let base = Self::base_for(posture, has_stage);
        let y = match (posture, base) {
            (Posture::Seated, _) => head.position.y,
            (Posture::Standing, BaseSpace::Stage) => 0.0,
            (Posture::Standing, BaseSpace::Local) => head.position.y - eye_height,
        };
        Self {
            base,
            offset: Pose::new(
                Vec3::new(head.position.x, y, head.position.z),
                Quat::from_yaw(head.rotation.heading()),
            ),
        }
    }

    /// Leva uma pose da base para o espaço do jogo.
    pub fn from_base(&self, pose: Pose) -> Pose {
        self.offset.inverse() * pose
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn cabeca() -> Pose {
        // De lado, longe do centro, olhando 100° para a esquerda e 30° para baixo.
        Pose::new(
            Vec3::new(0.8, 1.7, -0.5),
            Quat::from_yaw(1.745) * Quat::from_axis_angle(Vec3::RIGHT, -0.52),
        )
    }

    fn perto(a: Vec3, b: Vec3) {
        assert!(a.distance(b) < 1e-4, "{a:?} != {b:?}");
    }

    #[test]
    fn sentado_poe_a_cabeca_na_origem_olhando_para_a_frente() {
        let o = Origin::recentered(Posture::Seated, true, 1.6, cabeca());
        assert_eq!(o.base, BaseSpace::Local);
        let p = o.from_base(cabeca());
        perto(p.position, Vec3::ZERO);
        assert!(p.rotation.heading().abs() < 1e-4);
        // A inclinação da cabeça continua sendo dela, não do mundo.
        assert!((p.rotation.rotate(Vec3::FORWARD).y + 0.52f32.sin()).abs() < 1e-4);
        perto(o.offset.rotation.rotate(Vec3::UP), Vec3::UP);
    }

    #[test]
    fn em_pe_mantem_o_chao() {
        let o = Origin::recentered(Posture::Standing, true, 1.6, cabeca());
        assert_eq!(o.base, BaseSpace::Stage);
        perto(o.from_base(cabeca()).position, Vec3::new(0.0, 1.7, 0.0));
    }

    #[test]
    fn em_pe_sem_area_estima_o_chao() {
        let o = Origin::recentered(Posture::Standing, false, 1.6, cabeca());
        assert_eq!(o.base, BaseSpace::Local);
        perto(o.from_base(cabeca()).position, Vec3::new(0.0, 1.6, 0.0));
        let i = Origin::initial(Posture::Standing, false, 1.6);
        perto(
            i.from_base(Pose::IDENTITY).position,
            Vec3::new(0.0, 1.6, 0.0),
        );
    }

    #[test]
    fn andar_depois_de_recentralizar_segue_a_nova_frente() {
        let o = Origin::recentered(Posture::Seated, true, 1.6, cabeca());
        let frente = Quat::from_yaw(1.745).rotate(Vec3::FORWARD);
        let mut c = cabeca();
        c.position = c.position + frente * 0.5;
        perto(o.from_base(c).position, Vec3::new(0.0, 0.0, -0.5));
    }
}
