//! Contas do corpo: do que a leitura viu para a pose da sala, e da pose recebida para o próximo passo do boneco.
//!
//! No Cyberpunk, Z é a altura e o `yaw` do contrato é 0 = +Y, 90 = +X. O espaço do corpo (CONTRACTS §26.7) é X para a direita,
//! Y para cima e -Z para a frente.

use mb_coop_pose::{Body, Hand, Limb, Pose, WireBody, WireLimb};
use mb_shim::v1::{CoopBody, CoopLimb, CoopPose, VrFrame, VrPose};

pub const TELEPORTED: u32 = 256;
pub const AIRBORNE: u32 = 16;
pub const WEAPON: u32 = 32;
const RUNNING: u32 = 1;
const SPRINTING: u32 = 2;

/// O V anda a uns 2 m/s, corre a 5 e dispara a 8.
const RUN: f32 = 3.0;
const SPRINT: f32 = 6.5;
/// Mais rápido que isto entre duas leituras é teleporte (os carros não passam de uns 100 m/s).
const JUMP: f64 = 150.0;

pub type At = [f64; 3];

fn length(v: &[f32]) -> f32 {
    v.iter().map(|v| v * v).sum::<f32>().sqrt()
}

/// Velocidade entre duas leituras e os bits que saem dela.
pub fn speed(from: At, to: At, seconds: f64) -> ([f32; 3], u32) {
    if seconds <= 0.0 {
        return ([0.0; 3], 0);
    }
    let v: [f64; 3] = std::array::from_fn(|i| (to[i] - from[i]) / seconds);
    if v.iter().map(|v| v * v).sum::<f64>().sqrt() > JUMP {
        return ([0.0; 3], TELEPORTED);
    }
    let v = v.map(|v| v as f32);
    let mut flags = match length(&v[..2]) {
        s if s >= SPRINT => RUNNING | SPRINTING,
        s if s >= RUN => RUNNING,
        _ => 0,
    };
    // Escada e rampa sobem menos que isto; cair e pular, mais.
    if v[2].abs() > 2.5 {
        flags |= AIRBORNE;
    }
    (v, flags)
}

/// Diferença entre dois ângulos, em graus, de -180 a 180.
pub fn turn(from: f32, to: f32) -> f32 {
    (to - from + 180.0).rem_euclid(360.0) - 180.0
}

// ---- a rede

fn wire(l: WireLimb) -> CoopLimb {
    CoopLimb {
        x: l.x,
        y: l.y,
        z: l.z,
        turn: l.turn,
        fingers: l.fingers,
    }
}

fn unwire(l: &CoopLimb) -> WireLimb {
    WireLimb {
        x: l.x,
        y: l.y,
        z: l.z,
        turn: l.turn,
        fingers: l.fingers,
    }
}

pub fn to_wire(key: u32, p: &Pose) -> CoopPose {
    let ([x, y, z], [vx, vy, vz]) = (p.at, p.velocity);
    let body = p.body.and_then(|b| b.pack());
    CoopPose {
        key,
        x,
        y,
        z,
        yaw: p.yaw,
        pitch: p.pitch,
        vx,
        vy,
        vz,
        flags: p.flags,
        body: body.map(|b| CoopBody {
            head: Some(wire(b.head)),
            left: b.left.map(wire),
            right: b.right.map(wire),
        }),
        seen_by: 0,
        blow: 0,
        blows: 0,
    }
}

/// `None` = impossível: descarte.
pub fn from_wire(p: &CoopPose) -> Option<Pose> {
    let numbers = [p.x, p.y, p.z, p.yaw, p.pitch, p.vx, p.vy, p.vz];
    if numbers.iter().any(|v| !v.is_finite() || v.abs() > 16_000.0) {
        return None;
    }
    let body = match &p.body {
        None => None,
        Some(b) => Some(Body::unpack(&WireBody {
            head: unwire(b.head.as_ref()?),
            left: b.left.as_ref().map(unwire),
            right: b.right.as_ref().map(unwire),
        })?),
    };
    Some(Pose {
        at: [p.x, p.y, p.z],
        yaw: p.yaw,
        pitch: p.pitch,
        velocity: [p.vx, p.vy, p.vz],
        flags: p.flags,
        body,
    })
}

// ---- cabeça e mãos

type Quat = [f32; 4];

fn multiply([ax, ay, az, aw]: Quat, [bx, by, bz, bw]: Quat) -> Quat {
    [
        aw * bx + ax * bw + ay * bz - az * by,
        aw * by - ax * bz + ay * bw + az * bx,
        aw * bz + ax * by - ay * bx + az * bw,
        aw * bw - ax * bx - ay * by - az * bz,
    ]
}

fn rotate(q: Quat, [x, y, z]: [f32; 3]) -> [f32; 3] {
    let back = [-q[0], -q[1], -q[2], q[3]];
    let [x, y, z, _] = multiply(multiply(q, [x, y, z, 0.0]), back);
    [x, y, z]
}

/// O corpo a partir do headset, com a cabeça a `eyes` metros do chão. No VR deste jogo o `yaw` da pose já é o da câmera, com a
/// cabeça junto: por isso o giro dela para os lados sai daqui.
pub fn body(frame: &VrFrame, eyes: f32) -> Option<Body> {
    if !frame.status.as_ref()?.active {
        return None;
    }
    let read = |p: &VrPose| {
        let (at, q) = (p.position.as_ref()?, p.rotation.as_ref()?);
        let limb = Limb {
            at: [at.x as f32, at.y as f32, at.z as f32],
            turn: [q.x, q.y, q.z, q.w],
        };
        p.tracked.then_some(limb)
    };
    let head = read(frame.head.as_ref()?)?;
    let [x, _, z] = rotate(head.turn, [0.0, 0.0, -1.0]);
    let half = x.atan2(-z) / 2.0;
    // Girar em volta de Y por `side` deixa a frente da cabeça em -Z.
    let side = [0.0, half.sin(), 0.0, half.cos()];
    let limb = |l: Limb| {
        let from = std::array::from_fn(|i| l.at[i] - head.at[i]);
        let [x, y, z] = rotate(side, from);
        Limb {
            at: [x, y + eyes, z],
            turn: multiply(side, l.turn),
        }
    };
    let hand = |h: &Option<mb_shim::v1::VrHandState>| {
        let h = h.as_ref()?;
        let input = h.input.unwrap_or_default();
        Some(Hand {
            limb: limb(read(h.pose.as_ref()?)?),
            fingers: [0.0, input.trigger, input.grip, input.grip, input.grip],
        })
    };
    Some(Body {
        head: limb(head),
        left: hand(&frame.left),
        right: hand(&frame.right),
    })
}

/// Um ponto do espaço do corpo no mapa do jogo.
pub fn in_world(pose: &Pose, [x, y, z]: [f32; 3]) -> At {
    let (sin, cos) = f64::from(pose.yaw).to_radians().sin_cos();
    let (right, up, ahead) = (f64::from(x), f64::from(y), f64::from(-z));
    let [px, py, pz] = pose.at.map(f64::from);
    [
        px + right * cos + ahead * sin,
        py - right * sin + ahead * cos,
        pz + up,
    ]
}

/// Para onde a cabeça olha, 5 m à frente.
pub fn gaze(pose: &Pose, head: &Limb) -> At {
    let ahead = rotate(head.turn, [0.0, 0.0, -5.0]);
    in_world(pose, std::array::from_fn(|i| head.at[i] + ahead[i]))
}

// ---- o boneco

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Kind {
    /// O corpo de um amigo: vai aonde ele vai.
    Friend,
    /// Um inimigo do host: a mente é a do jogo daqui, e só volta ao lugar se for longe demais.
    Enemy,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Step {
    Stay,
    /// Anda até o ponto; o passo é o `moveMovementType` do jogo.
    Walk {
        to: At,
        gait: &'static str,
    },
    Teleport {
        to: At,
        yaw: f32,
    },
}

/// Fora disto, andar não alcança mais.
const LOST_M: f64 = 6.0;
const FLOOR_M: f64 = 2.5;
const NEAR_M: f64 = 0.35;
const AGAIN_MS: i64 = 1_000;
const TURN_MS: i64 = 300;
const TURN_DEG: f32 = 20.0;

/// A última ordem dada a um boneco: repetir a mesma a cada quadro faria ele tropeçar.
#[derive(Debug, Clone, Copy, Default)]
pub struct Orders {
    to: At,
    gait: &'static str,
    at_ms: Option<i64>,
}

impl Orders {
    /// O que fazer agora com um boneco que está em `here`, virado para `yaw`, e devia estar em `goal`.
    pub fn next(&mut self, kind: Kind, here: At, yaw: f32, goal: &Pose, now_ms: i64) -> Step {
        let to = goal.at.map(f64::from);
        let far = (to[0] - here[0]).hypot(to[1] - here[1]);
        let since = self.at_ms.map_or(i64::MAX, |t| now_ms - t);
        if far > LOST_M || (to[2] - here[2]).abs() > FLOOR_M {
            // A leitura ainda não viu o teleporte anterior.
            if self.gait.is_empty() && since < TURN_MS {
                return Step::Stay;
            }
            return self.teleport(to, goal.yaw, now_ms);
        }
        if kind == Kind::Enemy {
            return Step::Stay;
        }
        let moving = length(&goal.velocity[..2]);
        if far > NEAR_M {
            // Mira um pouco à frente, para não parar a cada pose.
            let to = std::array::from_fn(|i| to[i] + 0.4 * f64::from(goal.velocity[i]));
            let gait = match moving + 1.5 * (far as f32 - 1.0).max(0.0) {
                s if s >= SPRINT => "Sprint",
                s if s >= RUN => "Run",
                _ => "Walk",
            };
            let same = self.gait == gait && mb_cyberpunk_rtti::space::distance(self.to, to) < 0.4;
            if same && since < AGAIN_MS || since < 100 {
                return Step::Stay;
            }
            *self = Orders {
                to,
                gait,
                at_ms: Some(now_ms),
            };
            return Step::Walk { to, gait };
        }
        if moving < 0.3 && turn(yaw, goal.yaw).abs() > TURN_DEG && since >= TURN_MS {
            return self.teleport(here, goal.yaw, now_ms);
        }
        Step::Stay
    }

    fn teleport(&mut self, to: At, yaw: f32, now_ms: i64) -> Step {
        *self = Orders {
            to,
            gait: "",
            at_ms: Some(now_ms),
        };
        Step::Teleport { to, yaw }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_shim::v1::{Vec3, VrHandState, VrInput, VrRotation, VrStatus};

    fn close(a: &[f64], b: &[f64]) -> bool {
        a.iter().zip(b).all(|(a, b)| (a - b).abs() < 1e-3)
    }

    #[test]
    fn velocidade_e_teleporte() {
        let (v, flags) = speed([0.0; 3], [0.0, 0.25, 0.0], 0.05);
        assert!((v[1] - 5.0).abs() < 1e-4 && flags == RUNNING);
        assert_eq!(speed([0.0; 3], [0.0, 0.0, -0.3], 0.05).1, AIRBORNE);
        assert_eq!(
            speed([0.0; 3], [50.0, 0.0, 0.0], 0.05),
            ([0.0; 3], TELEPORTED)
        );
        assert_eq!(speed([0.0; 3], [1.0; 3], 0.0), ([0.0; 3], 0));
        assert!((turn(350.0, 10.0) - 20.0).abs() < 1e-3 && (turn(10.0, 350.0) + 20.0).abs() < 1e-3);
    }

    #[test]
    fn espaco_do_corpo_no_mapa() {
        let at = [10.0, 20.0, 5.0];
        let p = |yaw| Pose {
            at,
            yaw,
            ..Pose::default()
        };
        // Virado para +Y: a direita é +X. Virado para +X: a direita é -Y.
        assert!(close(
            &in_world(&p(0.0), [1.0, 1.7, -2.0]),
            &[11.0, 22.0, 6.7]
        ));
        assert!(close(
            &in_world(&p(90.0), [1.0, 1.7, -2.0]),
            &[12.0, 19.0, 6.7]
        ));
        let ahead = Limb {
            at: [0.0, 1.7, 0.0],
            turn: [0.0, 0.0, 0.0, 1.0],
        };
        assert!(close(&gaze(&p(90.0), &ahead), &[15.0, 20.0, 6.7]));
    }

    fn frame(degrees: f32) -> VrFrame {
        // Yaw do OpenXR: positivo = para a esquerda.
        let half = degrees.to_radians() / 2.0;
        let turn = VrRotation {
            x: 0.0,
            y: half.sin(),
            z: 0.0,
            w: half.cos(),
        };
        let pose = |x: f64, y: f64, z: f64| VrPose {
            tracked: true,
            position: Some(Vec3 { x, y, z }),
            rotation: Some(turn),
            ..VrPose::default()
        };
        // Meio metro à frente da cabeça, para onde ela olha.
        let r = f64::from(degrees).to_radians();
        VrFrame {
            status: Some(VrStatus {
                active: true,
                ..VrStatus::default()
            }),
            head: Some(pose(1.0, 0.1, 2.0)),
            right: Some(VrHandState {
                pose: Some(pose(1.0 - 0.5 * r.sin(), -0.3, 2.0 - 0.5 * r.cos())),
                input: Some(VrInput {
                    trigger: 1.0,
                    ..VrInput::default()
                }),
                ..VrHandState::default()
            }),
            ..VrFrame::default()
        }
    }

    #[test]
    fn a_mao_a_frente_do_rosto_fica_a_frente_do_corpo() {
        for degrees in [0.0, 90.0, -140.0] {
            let b = body(&frame(degrees), 1.7).unwrap();
            let hand = b.right.unwrap();
            let got = hand.limb.at.map(f64::from);
            assert!(close(&got, &[0.0, 1.3, -0.5]), "{degrees}: {got:?}");
            assert!(hand.limb.turn[1].abs() < 1e-4, "o giro da cabeça saiu");
            assert_eq!((hand.fingers[1], b.left), (1.0, None));
            assert!(b.pack().is_some());
        }
        let mut off = frame(0.0);
        off.status.as_mut().unwrap().active = false;
        assert!(body(&off, 1.7).is_none());
    }

    #[test]
    fn pose_impossivel_e_descartada() {
        let good = to_wire(7, &Pose::default());
        assert!(from_wire(&good).is_some());
        assert!(
            from_wire(&CoopPose {
                x: f32::NAN,
                ..good
            })
            .is_none()
        );
        let empty = CoopBody::default();
        assert!(
            from_wire(&CoopPose {
                body: Some(empty),
                ..good
            })
            .is_none()
        );
    }

    #[test]
    fn o_amigo_anda_perto_e_teleporta_longe() {
        let mut o = Orders::default();
        let goal = |x: f32, v: f32| Pose {
            at: [x, 0.0, 0.0],
            yaw: 90.0,
            velocity: [v, 0.0, 0.0],
            ..Pose::default()
        };
        let gait = |s: Step| match s {
            Step::Walk { gait, .. } => gait,
            _ => "",
        };
        assert_eq!(
            gait(o.next(Kind::Friend, [0.0; 3], 90.0, &goal(1.0, 2.0), 0)),
            "Walk"
        );
        // A mesma ordem não se repete.
        assert_eq!(
            o.next(Kind::Friend, [0.1, 0.0, 0.0], 90.0, &goal(1.1, 2.0), 200),
            Step::Stay
        );
        assert_eq!(
            gait(o.next(Kind::Friend, [0.0; 3], 90.0, &goal(3.0, 7.0), 400)),
            "Sprint"
        );
        let far = o.next(Kind::Friend, [0.0; 3], 90.0, &goal(30.0, 0.0), 600);
        assert_eq!(
            far,
            Step::Teleport {
                to: [30.0, 0.0, 0.0],
                yaw: 90.0
            }
        );
        assert_eq!(
            o.next(Kind::Friend, [0.0; 3], 90.0, &goal(30.0, 0.0), 700),
            Step::Stay
        );
        // Parado no lugar certo, só vira.
        let turned = o.next(Kind::Friend, [30.0, 0.0, 0.0], 0.0, &goal(30.0, 0.0), 1_500);
        assert_eq!(
            turned,
            Step::Teleport {
                to: [30.0, 0.0, 0.0],
                yaw: 90.0
            }
        );
        assert_eq!(
            o.next(
                Kind::Friend,
                [30.0, 0.0, 0.0],
                85.0,
                &goal(30.0, 0.0),
                2_500
            ),
            Step::Stay
        );
    }

    #[test]
    fn o_inimigo_so_volta_se_for_longe() {
        let mut o = Orders::default();
        let goal = Pose {
            at: [5.0, 0.0, 0.0],
            ..Pose::default()
        };
        assert_eq!(o.next(Kind::Enemy, [0.0; 3], 0.0, &goal, 0), Step::Stay);
        let back = o.next(Kind::Enemy, [-5.0, 0.0, 0.0], 0.0, &goal, 100);
        assert!(matches!(back, Step::Teleport { .. }));
    }
}
