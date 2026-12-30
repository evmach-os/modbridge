//! O jogo levou a câmera para uma peça que a pessoa opera: uma tranca, uma alavanca, uma fresta.
//!
//! No monitor, a câmera chega perto da peça, ou mostra o personagem por fora. Em VR, quem está diante da peça já a vê: a vista continua nos
//! olhos dele. Só quando a câmera mostra outro lugar, como uma porta que se abre longe, é que os olhos não servem.

use std::f32::consts::{PI, TAU};
use std::time::{Duration, Instant};

use mb_vr::math::{Pose, Vec3};

/// Até onde uma câmera virada para o personagem está mostrando a ele, em metros, e quanto ele pode estar fora do centro, em radianos.
const WATCHES: f32 = 6.0;
const CENTRE: f32 = 0.6;
/// Uma câmera a menos que isto dos olhos, e virada quase como ele, mostra o que está diante dele.
const BESIDE: f32 = 1.5;
const ALONG: f32 = 1.2;
/// A câmera leva um instante para chegar ao lugar dela, e troca de lugar no meio: a vista só muda depois disto.
const SURE: Duration = Duration::from_millis(300);

/// Uma vez por tomada da câmera; largue quando ela voltar. `Default` = os olhos servem.
#[derive(Debug, Clone, Copy, Default)]
pub struct Shown {
    away: bool,
    since: Option<Instant>,
}

impl Shown {
    /// Uma vez por imagem. `eyes` = os olhos do personagem; `front` = o rumo do corpo, em radianos. Devolve se eles servem.
    pub fn step(&mut self, camera: Pose, eyes: Vec3, front: f32, now: Instant) -> bool {
        if serve(camera, eyes, front) != self.away {
            self.since = None;
        } else if now - *self.since.get_or_insert(now) >= SURE {
            (self.away, self.since) = (!self.away, None);
        }
        !self.away
    }
}

fn serve(camera: Pose, eyes: Vec3, front: f32) -> bool {
    let (way, there) = (
        camera.rotation.rotate(Vec3::FORWARD),
        eyes - camera.position,
    );
    let far = there.length();
    let aside = (camera.rotation.heading() - front + PI).rem_euclid(TAU) - PI;
    if far < BESIDE && aside.abs() < ALONG {
        return true;
    }
    let dot = way.x * there.x + way.y * there.y + way.z * there.z;
    far < WATCHES && dot > far * CENTRE.cos()
}

#[cfg(test)]
mod tests {
    use mb_vr::math::Quat;

    use super::*;

    const EYES: Vec3 = Vec3::new(3.0, 1.6, -2.0);

    /// A câmera em `at`, contado dos olhos de quem olha para −Z, virada `yaw`.
    fn camera(at: [f32; 3], yaw: f32) -> Pose {
        let [x, y, z] = at;
        Pose::new(EYES + Vec3::new(x, y, z), Quat::from_yaw(yaw))
    }

    #[test]
    fn who_stands_before_the_piece_sees_it_with_the_own_eyes() {
        // De perto, por cima do ombro, de frente para ele, e de lado mostrando o corpo inteiro.
        let near = camera([0.1, -0.3, -0.5], 0.2);
        let shoulder = camera([0.4, 0.1, 1.0], 0.0);
        let facing = camera([0.0, 0.0, -2.5], PI);
        let side = camera([4.0, 0.0, 0.0], PI / 2.0);
        for view in [near, shoulder, facing, side] {
            assert!(serve(view, EYES, 0.0), "{view:?}");
        }
    }

    #[test]
    fn a_door_that_opens_elsewhere_is_not_seen_from_here() {
        let far = camera([0.0, 2.0, -30.0], 0.0);
        // Ao lado, mas virada para trás dele; e a que o deixa às costas.
        let behind = camera([0.3, 0.0, 0.0], PI);
        let past = camera([0.0, 0.0, -3.0], 0.0);
        for view in [far, behind, past] {
            assert!(!serve(view, EYES, 0.0), "{view:?}");
        }
    }

    #[test]
    fn the_view_does_not_flicker_while_the_camera_travels() {
        let (here, away) = (camera([0.1, 0.0, -0.4], 0.0), camera([9.0, 0.0, -9.0], 0.0));
        let start = Instant::now();
        let at = |ms| start + Duration::from_millis(ms);
        let mut shown = Shown::default();
        assert!(shown.step(here, EYES, 0.0, at(0)));
        // Um corte curto não tira ninguém dos olhos.
        assert!(shown.step(away, EYES, 0.0, at(100)));
        assert!(shown.step(here, EYES, 0.0, at(250)));
        assert!(shown.step(away, EYES, 0.0, at(300)));
        assert!(shown.step(away, EYES, 0.0, at(590)));
        assert!(!shown.step(away, EYES, 0.0, at(610)));
        // E a volta também espera.
        assert!(!shown.step(here, EYES, 0.0, at(620)));
        assert!(shown.step(here, EYES, 0.0, at(930)));
    }
}
