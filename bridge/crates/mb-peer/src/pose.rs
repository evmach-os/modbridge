//! Poses: conferência do que vem da rede e divisão em datagramas que cabem nas VPNs.

use std::collections::HashMap;
use std::time::{Duration, Instant};

use mb_proto::v1::{CoopPose, CoopPoseFlag, CoopPoseFrame};
use prost::Message;

/// Maior datagrama (Hamachi e Radmin têm MTU menor que a placa de rede).
pub const MAX_DATAGRAM: usize = 1_100;
const MAX_POSES: usize = 128;
const MAX_WORLD: usize = 128;

/// As chaves de cada participante começam no número dele: `peer << 24 | n`. O host (1) pode mandar qualquer uma; um
/// convidado só mexe no que é dele, mesmo com um programa alterado.
pub fn owns(peer: u32, key: u32) -> bool {
    key != 0 && (peer == 1 || key >> 24 == peer)
}

/// Lê e confere um datagrama de `from`. `None` = descartar.
pub fn accept(raw: &[u8], from: u32) -> Option<CoopPoseFrame> {
    let mut frame = CoopPoseFrame::decode(raw).ok()?;
    if frame.poses.len() > MAX_POSES || frame.world.len() > MAX_WORLD {
        return None;
    }
    frame.poses.retain(|p| owns(from, p.key) && finite(p));
    (!frame.poses.is_empty()).then_some(frame)
}

fn finite(p: &CoopPose) -> bool {
    [p.x, p.y, p.z].iter().all(|v| v.is_finite() && v.abs() < 1.0e7)
        && [p.yaw, p.pitch].iter().all(|v| v.is_finite() && v.abs() <= 720.0)
        && [p.vx, p.vy, p.vz].iter().all(|v| v.is_finite() && v.abs() < 1.0e3)
}

/// Mais rápido que isto (m/s) ninguém anda, cavalga nem cai.
const MAX_SPEED: f32 = 60.0;
/// Folga para o atraso e a perda da rede.
const SLACK_M: f32 = 8.0;
/// Um salto declarado (porta, viagem) vale no máximo a cada tanto tempo.
const JUMP_EVERY: Duration = Duration::from_secs(2);
/// O aviso do salto pode ter se perdido: insistindo no lugar novo por este tempo, vale.
const SETTLE: Duration = Duration::from_secs(1);

struct Place {
    world: String,
    at: [f32; 3],
    seen: Instant,
    jumped: Option<Instant>,
    refused: Option<Instant>,
}

/// O host confere o movimento de um convidado e descarta o salto impossível.
#[derive(Default)]
pub struct Motion(HashMap<u32, Place>);

impl Motion {
    /// Tira do quadro as poses que não dá para acreditar.
    pub fn check(&mut self, frame: &mut CoopPoseFrame, now: Instant) {
        if self.0.len() > 4 * MAX_POSES {
            self.0.clear();
        }
        let world = &frame.world;
        let places = &mut self.0;
        frame.poses.retain(|p| {
            let at = [p.x, p.y, p.z];
            let Some(last) = places.get_mut(&p.key) else {
                places.insert(p.key, Place { world: world.clone(), at, seen: now, jumped: None, refused: None });
                return true;
            };
            let far = last.at.iter().zip(at).map(|(a, b)| (a - b).powi(2)).sum::<f32>().sqrt();
            let walked = last.world == *world && far <= SLACK_M + MAX_SPEED * now.duration_since(last.seen).as_secs_f32();
            if !walked {
                let declared = last.world != *world || p.flags & CoopPoseFlag::Teleported as u32 != 0;
                let rested = last.jumped.is_none_or(|t| now.duration_since(t) >= JUMP_EVERY);
                let settled = now.duration_since(*last.refused.get_or_insert(now)) >= SETTLE;
                if !(declared && rested || settled) {
                    return false;
                }
                last.jumped = Some(now);
            }
            (last.at, last.seen, last.refused) = (at, now, None);
            if last.world != *world {
                last.world.clone_from(world);
            }
            true
        });
    }
}

/// Divide o quadro em datagramas. Todos levam o mesmo `seq`: quem recebe compara o `seq` por entidade, não por quadro.
pub fn split(frame: &CoopPoseFrame) -> Vec<Vec<u8>> {
    let head = CoopPoseFrame { poses: Vec::new(), ..frame.clone() };
    let base = head.encoded_len();
    let mut out = Vec::new();
    let (mut part, mut size) = (head.clone(), base);
    for pose in &frame.poses {
        let n = pose.encoded_len() + 2;
        if size + n > MAX_DATAGRAM && !part.poses.is_empty() {
            out.push(part.encode_to_vec());
            (part, size) = (head.clone(), base);
        }
        part.poses.push(*pose);
        size += n;
    }
    if !part.poses.is_empty() {
        out.push(part.encode_to_vec());
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    fn frame(n: u32, peer: u32) -> CoopPoseFrame {
        let poses = (1..=n).map(|i| CoopPose { key: peer << 24 | i, x: 1.5, vx: 2.0, ..Default::default() }).collect();
        CoopPoseFrame { peer, seq: 9, time_ms: 1, world: "Tamriel".into(), poses }
    }

    #[test]
    fn splits_and_joins() {
        let parts = split(&frame(100, 2));
        assert!(parts.len() > 1 && parts.iter().all(|p| p.len() <= MAX_DATAGRAM));
        assert_eq!(parts.iter().map(|p| accept(p, 2).unwrap().poses.len()).sum::<usize>(), 100);
    }

    #[test]
    fn an_impossible_jump_is_dropped_until_it_settles() {
        let start = Instant::now();
        let mut motion = Motion::default();
        let mut at = |x: f32, flags: u32, ms: u64| {
            let mut f = frame(1, 2);
            (f.poses[0].x, f.poses[0].flags) = (x, flags);
            motion.check(&mut f, start + Duration::from_millis(ms));
            !f.poses.is_empty()
        };
        assert!(at(0.0, 0, 0));
        assert!(at(0.3, 0, 30));
        assert!(!at(500.0, 0, 60));
        assert!(!at(500.0, 0, 560));
        assert!(at(500.0, 0, 1_100), "insistiu: o aviso do salto se perdeu");
        assert!(!at(0.0, CoopPoseFlag::Teleported as u32, 1_200), "outro salto cedo demais");
        assert!(at(0.0, CoopPoseFlag::Teleported as u32, 3_300));
    }

    #[test]
    fn a_guest_moves_only_what_is_theirs() {
        let raw = split(&frame(2, 1)).remove(0);
        assert!(accept(&raw, 3).is_none());
        assert!(accept(&raw, 1).is_some());
        let mut bad = frame(1, 2);
        bad.poses[0].x = f32::NAN;
        assert!(accept(&bad.encode_to_vec(), 2).is_none());
        assert!(accept(b"lixo", 2).is_none());
    }
}
