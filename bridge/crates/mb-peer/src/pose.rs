//! Poses: conferência do que vem da rede e divisão em datagramas que cabem nas VPNs.

use std::collections::HashMap;
use std::time::{Duration, Instant};

use mb_coop_pose::{Body, WireBody, WireLimb};
use mb_proto::v1::{CoopBody, CoopLimb, CoopPose, CoopPoseFlag, CoopPoseFrame};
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
    if raw.len() > MAX_DATAGRAM {
        return None;
    }
    let mut frame = CoopPoseFrame::decode(raw).ok()?;
    if frame.poses.len() > MAX_POSES || frame.world.len() > MAX_WORLD {
        return None;
    }
    frame
        .poses
        .retain(|p| owns(from, p.key) && finite(p) && p.body.as_ref().is_none_or(possible));
    (!frame.poses.is_empty()).then_some(frame)
}

fn finite(p: &CoopPose) -> bool {
    [p.x, p.y, p.z]
        .iter()
        .all(|v| v.is_finite() && v.abs() < 1.0e7)
        && [p.yaw, p.pitch]
            .iter()
            .all(|v| v.is_finite() && v.abs() <= 720.0)
        && [p.vx, p.vy, p.vz]
            .iter()
            .all(|v| v.is_finite() && v.abs() < 1.0e3)
}

/// Cabeça e mãos no lugar de uma pessoa.
fn possible(body: &CoopBody) -> bool {
    let limb = |l: &CoopLimb| WireLimb {
        x: l.x,
        y: l.y,
        z: l.z,
        turn: l.turn,
        fingers: l.fingers,
    };
    body.head.as_ref().is_some_and(|head| {
        let wire = WireBody {
            head: limb(head),
            left: body.left.as_ref().map(limb),
            right: body.right.as_ref().map(limb),
        };
        Body::unpack(&wire).is_some()
    })
}

/// Mais rápido que isto (m/s) ninguém anda, cavalga nem cai, se o jogo não disser outra coisa.
const DEFAULT_SPEED: f32 = 60.0;
/// O que um jogo pode pedir. Acima disso a conferência não valeria nada.
const SPEED_RANGE: std::ops::RangeInclusive<f32> = 10.0..=150.0;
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
pub struct Motion {
    places: HashMap<u32, Place>,
    max_speed: f32,
}

impl Motion {
    /// `max_speed` em m/s, do jogo do host; o que não for um número positivo vale o padrão.
    pub fn new(max_speed: f32) -> Self {
        let told = max_speed.is_finite() && max_speed > 0.0;
        let max_speed = if told {
            max_speed.clamp(*SPEED_RANGE.start(), *SPEED_RANGE.end())
        } else {
            DEFAULT_SPEED
        };
        Self {
            places: HashMap::new(),
            max_speed,
        }
    }

    /// Tira do quadro as poses que não dá para acreditar.
    pub fn check(&mut self, frame: &mut CoopPoseFrame, now: Instant) {
        if self.places.len() > 4 * MAX_POSES {
            self.places.clear();
        }
        let world = &frame.world;
        let (places, max_speed) = (&mut self.places, self.max_speed);
        frame.poses.retain(|p| {
            let at = [p.x, p.y, p.z];
            let Some(last) = places.get_mut(&p.key) else {
                places.insert(
                    p.key,
                    Place {
                        world: world.clone(),
                        at,
                        seen: now,
                        jumped: None,
                        refused: None,
                    },
                );
                return true;
            };
            let far = last
                .at
                .iter()
                .zip(at)
                .map(|(a, b)| (a - b).powi(2))
                .sum::<f32>()
                .sqrt();
            let walked = last.world == *world
                && far <= SLACK_M + max_speed * now.duration_since(last.seen).as_secs_f32();
            if !walked {
                let declared =
                    last.world != *world || p.flags & CoopPoseFlag::Teleported as u32 != 0;
                let rested = last
                    .jumped
                    .is_none_or(|t| now.duration_since(t) >= JUMP_EVERY);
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
    let head = CoopPoseFrame {
        poses: Vec::new(),
        ..frame.clone()
    };
    let base = head.encoded_len();
    let mut out = Vec::new();
    let (mut part, mut size) = (head.clone(), base);
    for pose in &frame.poses {
        let len = pose.encoded_len();
        let n = 1 + prost::length_delimiter_len(len) + len;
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
        let poses = (1..=n)
            .map(|i| CoopPose {
                key: peer << 24 | i,
                x: 1.5,
                vx: 2.0,
                ..Default::default()
            })
            .collect();
        CoopPoseFrame {
            peer,
            seq: 9,
            time_ms: 1,
            world: "Tamriel".into(),
            poses,
        }
    }

    #[test]
    fn splits_and_joins() {
        let parts = split(&frame(100, 2));
        assert!(parts.len() > 1 && parts.iter().all(|p| p.len() <= MAX_DATAGRAM));
        assert_eq!(
            parts
                .iter()
                .map(|p| accept(p, 2).unwrap().poses.len())
                .sum::<usize>(),
            100
        );
    }

    #[test]
    fn an_impossible_jump_is_dropped_until_it_settles() {
        let start = Instant::now();
        let mut motion = Motion::new(0.0);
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
        assert!(
            !at(0.0, CoopPoseFlag::Teleported as u32, 1_200),
            "outro salto cedo demais"
        );
        assert!(at(0.0, CoopPoseFlag::Teleported as u32, 3_300));
    }

    #[test]
    fn the_game_says_how_fast_is_too_fast() {
        let after_a_second = |max_speed: f32, x: f32| {
            let (mut motion, start) = (Motion::new(max_speed), Instant::now());
            motion.check(&mut frame(1, 2), start);
            let mut f = frame(1, 2);
            f.poses[0].x += x;
            motion.check(&mut f, start + Duration::from_secs(1));
            !f.poses.is_empty()
        };
        for unknown in [0.0, -5.0, f32::NAN, f32::INFINITY] {
            assert!(after_a_second(unknown, 67.0) && !after_a_second(unknown, 69.0));
        }
        assert!(after_a_second(100.0, 107.0) && !after_a_second(100.0, 109.0));
        assert!(
            after_a_second(5_000.0, 157.0) && !after_a_second(5_000.0, 159.0),
            "o teto do bridge"
        );
    }

    fn with_hands(mut frame: CoopPoseFrame) -> CoopPoseFrame {
        let ahead = mb_coop_pose::pack_turn([0.0, 0.0, 0.0, 1.0]).unwrap();
        let limb = |x, y, fingers| {
            Some(CoopLimb {
                x,
                y,
                z: -300,
                turn: ahead,
                fingers,
            })
        };
        for p in &mut frame.poses {
            p.body = Some(CoopBody {
                head: limb(0, 1_700, 0),
                left: limb(-300, 1_200, 0),
                right: limb(300, 1_200, 0x1FF_FFFF),
            });
        }
        frame
    }

    #[test]
    fn hands_fit_and_impossible_ones_drop_only_that_pose() {
        let sent = with_hands(frame(40, 2));
        let parts = split(&sent);
        assert!(parts.len() > 1 && parts.iter().all(|p| p.len() <= MAX_DATAGRAM));
        let got: Vec<_> = parts
            .iter()
            .flat_map(|p| accept(p, 2).unwrap().poses)
            .collect();
        assert_eq!(got, sent.poses);
        assert!(
            sent.poses[0].encoded_len() - frame(1, 2).poses[0].encoded_len() <= 64,
            "o que as mãos custam na rede"
        );

        let break_one = |f: &dyn Fn(&mut CoopBody)| {
            let mut bad = with_hands(frame(2, 2));
            f(bad.poses[0].body.as_mut().unwrap());
            accept(&bad.encode_to_vec(), 2).unwrap().poses.len()
        };
        assert_eq!(break_one(&|_| ()), 2);
        assert_eq!(
            break_one(&|b| b.left = None),
            2,
            "a mão pode não estar à vista"
        );
        assert_eq!(break_one(&|b| b.head = None), 1);
        assert_eq!(break_one(&|b| b.left.as_mut().unwrap().x = -2_000), 1);
        assert_eq!(break_one(&|b| b.right.as_mut().unwrap().turn = 0), 1);
        assert_eq!(
            break_one(&|b| b.right.as_mut().unwrap().fingers = u32::MAX),
            1
        );
    }

    #[test]
    fn oversized_and_random_packets_are_dropped() {
        let big = CoopPoseFrame {
            poses: with_hands(frame(40, 2)).poses,
            ..frame(0, 2)
        }
        .encode_to_vec();
        assert!(big.len() > MAX_DATAGRAM && accept(&big, 2).is_none());
        let good = split(&with_hands(frame(5, 2))).remove(0);
        for cut in 0..good.len() {
            let _ = accept(&good[..cut], 2);
            let mut bad = good.clone();
            bad[cut] ^= 0xA5;
            for p in accept(&bad, 2).into_iter().flat_map(|f| f.poses) {
                assert!(finite(&p) && p.body.as_ref().is_none_or(possible));
            }
        }
    }

    /// Os dois sentidos: quem não conhece o bloco ignora o campo, e quem conhece aceita uma pose sem ele.
    #[test]
    fn a_pose_without_the_block_is_the_same_bytes_as_before() {
        #[derive(Clone, PartialEq, Message)]
        struct OldPose {
            #[prost(uint32, tag = "1")]
            key: u32,
            #[prost(float, tag = "2")]
            x: f32,
            #[prost(float, tag = "7")]
            vx: f32,
        }
        let (plain, hands) = (frame(1, 2).poses[0], with_hands(frame(1, 2)).poses[0]);
        let old = OldPose {
            key: plain.key,
            x: plain.x,
            vx: plain.vx,
        };
        assert_eq!(plain.encode_to_vec(), old.encode_to_vec());
        assert_eq!(
            OldPose::decode(hands.encode_to_vec().as_slice()).unwrap(),
            old
        );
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
