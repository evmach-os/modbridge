//! # mb-vr-api
//!
//! O VR de qualquer jogo na API `vr.*` (CONTRACTS §27): do `mb-vr` para o protocolo. O jogo só diz com que eixos trabalha e o que
//! cada mão segura.

#![cfg(all(windows, target_arch = "x86_64"))]

use std::sync::PoisonError;
use std::time::Duration;

use mb_shim::v1::{
    Vec3, VrFrame, VrHand, VrHandState, VrHapticsRequest, VrInput, VrPose, VrPosture, VrRotation,
    VrStatus,
};
use mb_vr::coords::EngineAxes;
use mb_vr::hands::{HANDS, RUMBLE, WORLD, WorldView};
use mb_vr::head::SLOT;
use mb_vr::math::{Pose, Vec3 as V};
use mb_vr::origin::Posture;
use mb_vr::session::{CURRENT, Current};
use mb_vr::{Hand, HandInput};
use mb_vr_d3d12::{Status, Vr};

/// Cabeça, mãos e botões de agora. Desligado (`vr` = `None` antes de começar), só o estado, com o motivo.
pub fn frame(vr: Option<&Vr>, holding: [bool; 2], axes: &EngineAxes) -> VrFrame {
    let state = vr.map_or(Status::Off, Vr::status);
    let current = CURRENT.lock().unwrap_or_else(PoisonError::into_inner);
    let status = status(&state, current.as_ref());
    if !status.active {
        return VrFrame {
            status: Some(status),
            ..VrFrame::default()
        };
    }
    let input = HANDS.read().unwrap_or_default();
    // Sem a câmera na cabeça (tela virtual, menu), as mãos não têm lugar no mundo.
    let world = WORLD.read().map(|view| (view, axes));
    let [left, right] = holding;
    VrFrame {
        captured_us: 0, // quem publica carimba
        status: Some(status),
        head: Some(pose(SLOT.read(), None, world)),
        left: Some(hand(input.hand(Hand::Left), left, world)),
        right: Some(hand(input.hand(Hand::Right), right, world)),
    }
}

/// Vibra os controles, ou diz por que não.
pub fn haptics(vr: Option<&Vr>, r: &VrHapticsRequest) -> Result<(), String> {
    let status = status(&vr.map_or(Status::Off, Vr::status), None);
    if !status.active {
        return Err(status.failure);
    }
    let hands: &[Hand] = match r.hand() {
        VrHand::Left => &[Hand::Left],
        VrHand::Right => &[Hand::Right],
        VrHand::Both | VrHand::Unspecified => &Hand::BOTH,
    };
    for hand in hands {
        let time = Duration::from_millis(r.duration_ms.into());
        RUMBLE.pulse(*hand, r.strength, time);
    }
    Ok(())
}

fn status(state: &Status, current: Option<&Current>) -> VrStatus {
    let failure = match state {
        Status::Showing => "",
        Status::Off => "o VR está desligado no jogo",
        Status::Starting => "o VR está começando",
        Status::Asleep => "o headset está fora da cabeça",
        Status::Waiting(why) | Status::Failed(why) => why,
    };
    let mut out = VrStatus {
        active: failure.is_empty() && *state == Status::Showing,
        failure: failure.into(),
        ..VrStatus::default()
    };
    if let (true, Some(c)) = (*state != Status::Off, current) {
        out.runtime.clone_from(&c.runtime);
        out.headset.clone_from(&c.headset);
        if c.period_ns > 0 {
            out.refresh_hz = (1e9 / c.period_ns as f64) as f32;
        }
        out.posture = match c.posture {
            Posture::Seated => VrPosture::Seated,
            Posture::Standing => VrPosture::Standing,
        } as i32;
    }
    out
}

fn vec3(v: V) -> Vec3 {
    Vec3 {
        x: v.x.into(),
        y: v.y.into(),
        z: v.z.into(),
    }
}

/// Sem pose = o headset não está vendo.
fn pose(p: Option<Pose>, velocity: Option<V>, world: Option<(WorldView, &EngineAxes)>) -> VrPose {
    let Some(p) = p else {
        return VrPose::default();
    };
    let q = p.rotation;
    let forward = |axes: &EngineAxes| axes.direction_to_engine(V::FORWARD);
    let world = world.map(|(w, axes)| (w.place(p, axes), forward(axes)));
    VrPose {
        tracked: true,
        position: Some(vec3(p.position)),
        rotation: Some(VrRotation {
            x: q.x,
            y: q.y,
            z: q.z,
            w: q.w,
        }),
        velocity: velocity.map(vec3),
        world_position: world.map(|(w, _)| vec3(w.position)),
        world_forward: world.map(|(w, forward)| vec3(w.rotation.rotate(forward))),
    }
}

fn hand(h: &HandInput, holding: bool, world: Option<(WorldView, &EngineAxes)>) -> VrHandState {
    VrHandState {
        pose: Some(pose(
            h.grip.map(|g| g.pose),
            h.grip.and_then(|g| g.velocity),
            world,
        )),
        aim: Some(pose(h.aim, None, world)),
        input: Some(VrInput {
            trigger: h.trigger,
            grip: h.squeeze,
            stick_x: h.stick[0],
            stick_y: h.stick[1],
            stick_click: h.stick_click,
            primary: h.primary,
            secondary: h.secondary,
            menu: h.menu,
        }),
        holding,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::InputState;
    use mb_vr::runtime::Grip;

    #[test]
    fn desligado_diz_o_motivo_e_nao_vibra() {
        let f = frame(None, [false; 2], &EngineAxes::Z_UP);
        let s = f.status.unwrap();
        assert!(!s.active && f.head.is_none());
        assert_eq!(s.failure, "o VR está desligado no jogo");
        let r = VrHapticsRequest {
            strength: 1.0,
            duration_ms: 50,
            ..VrHapticsRequest::default()
        };
        assert_eq!(haptics(None, &r), Err(s.failure));
        assert_eq!(RUMBLE.read(), [0.0; 2]);
    }

    #[test]
    fn ligado_diz_o_headset_e_a_taxa() {
        let c = Current {
            runtime: "R".into(),
            headset: "H".into(),
            posture: Posture::Standing,
            period_ns: 8_333_333,
        };
        let s = status(&Status::Showing, Some(&c));
        assert!(s.active && s.failure.is_empty());
        assert_eq!((s.runtime.as_str(), s.headset.as_str()), ("R", "H"));
        assert!((s.refresh_hz - 120.0).abs() < 0.1);
        assert_eq!(s.posture(), VrPosture::Standing);
        let s = status(&Status::Waiting("sem headset".into()), Some(&c));
        assert!(!s.active);
        assert_eq!(s.failure, "sem headset");
    }

    #[test]
    fn maos_vao_com_pose_velocidade_e_botoes() {
        let mut input = InputState::default();
        input.hands[1] = HandInput {
            grip: Some(Grip {
                pose: Pose::new(V::new(0.2, -0.3, -0.4), Default::default()),
                velocity: Some(V::new(1.0, 0.0, 0.0)),
                ..Grip::default()
            }),
            trigger: 0.7,
            squeeze: 0.4,
            stick: [0.1, -0.2],
            primary: true,
            ..HandInput::default()
        };
        let h = hand(input.hand(Hand::Right), true, None);
        let p = h.pose.unwrap();
        assert!(p.tracked && (p.position.unwrap().z + 0.4).abs() < 1e-6);
        assert!((p.velocity.unwrap().x - 1.0).abs() < 1e-6);
        assert!(!h.aim.unwrap().tracked, "sem raio de apontar");
        let i = h.input.unwrap();
        assert_eq!((i.trigger, i.grip, i.primary), (0.7, 0.4, true));
        assert!(
            h.holding && p.world_position.is_none(),
            "sem câmera, sem mundo"
        );
        assert!(
            !hand(input.hand(Hand::Left), false, None)
                .pose
                .unwrap()
                .tracked
        );
    }

    #[test]
    fn a_mao_ganha_lugar_no_mundo_do_jogo() {
        // Olhos a 1,7 m, olhando para +Y, o norte do jogo. A mão está 40 cm à frente, 20 à direita e 30 abaixo.
        let head = Pose::new(V::new(0.0, 1.7, 0.0), Default::default());
        let world = WorldView {
            camera: Pose::new(V::new(100.0, 50.0, 11.7), Default::default()),
            aim: Default::default(),
            head,
        };
        let at = Pose::new(V::new(0.2, 1.4, -0.4), Default::default());
        let p = pose(Some(at), None, Some((world, &EngineAxes::Z_UP)));
        let (w, f) = (p.world_position.unwrap(), p.world_forward.unwrap());
        let near = |a: f64, b: f64| (a - b).abs() < 1e-4;
        assert!(
            near(w.x, 100.2) && near(w.y, 50.4) && near(w.z, 11.4),
            "{w:?}"
        );
        assert!(near(f.x, 0.0) && near(f.y, 1.0) && near(f.z, 0.0), "{f:?}");
    }
}
