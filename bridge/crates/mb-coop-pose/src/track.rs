//! Quem recebe espera um pouco (75 ms) e desliza entre as duas poses em volta desse instante, corpo, cabeça e mãos juntos.
//! Se faltou uma, segue por até 150 ms na velocidade que tinha.

use std::collections::VecDeque;

use crate::{Body, Hand, Limb};

/// Sem quadro por este tempo, o próximo começa do zero.
const QUIET_MS: i64 = 3_000;
const PREDICT_MS: f64 = 150.0;
const KEEP: usize = 32;

/// Uma pose, nas unidades de `CoopPose`.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Pose {
    pub at: [f32; 3],
    pub yaw: f32,
    pub pitch: f32,
    pub velocity: [f32; 3],
    pub flags: u32,
    pub body: Option<Body>,
}

/// O instante de um quadro no relógio de quem mandou.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Moment {
    ms: i64,
    /// Primeiro quadro, ou o primeiro depois de um silêncio.
    fresh: bool,
}

impl Moment {
    /// Comparável com [`Clock::at`].
    pub fn ms(self) -> i64 {
        self.ms
    }
}

/// O relógio de um participante (um por `CoopPoseFrame.peer`).
#[derive(Debug, Default)]
pub struct Clock {
    last: Option<Last>,
}

#[derive(Debug, Clone, Copy)]
struct Last {
    seq: u32,
    time: u32,
    /// `time` contínuo (o de 32 bits dá a volta).
    ms: i64,
    /// Relógio daqui menos o dele, no menor atraso visto.
    offset: f64,
    here: i64,
    /// Quanto cada quadro chegou depois do mais rápido, em média.
    late: f64,
}

impl Clock {
    /// Chegou um quadro. `None` = repetido ou atrasado: descarte. Um quadro pode vir em vários pacotes com o mesmo `seq`:
    /// chame uma vez por pacote, com o mesmo resultado.
    pub fn frame(&mut self, seq: u32, time_ms: u32, now_ms: i64) -> Option<Moment> {
        if let Some(last) = &self.last
            && now_ms - last.here < QUIET_MS
        {
            let ahead = seq.wrapping_sub(last.seq) as i32;
            if ahead < 0 {
                return None;
            }
            if ahead == 0 {
                return Some(Moment {
                    ms: last.ms,
                    fresh: false,
                });
            }
            let ms = last.ms + i64::from(time_ms.wrapping_sub(last.time) as i32);
            let offset = (now_ms - ms) as f64;
            let late = (offset - last.offset).max(0.0);
            let late = last.late + (late - last.late) * 0.02;
            // Sobe devagar: acompanha a diferença entre os dois relógios sem seguir um atraso passageiro.
            let offset = if offset < last.offset {
                offset
            } else {
                last.offset + (offset - last.offset).min(0.05)
            };
            self.last = Some(Last {
                seq,
                time: time_ms,
                ms,
                offset,
                here: now_ms,
                late,
            });
            return Some(Moment { ms, fresh: false });
        }
        let ms = i64::from(time_ms);
        self.last = Some(Last {
            seq,
            time: time_ms,
            ms,
            offset: (now_ms - ms) as f64,
            here: now_ms,
            late: 0.0,
        });
        Some(Moment { ms, fresh: true })
    }

    /// Quanto a chegada dos quadros oscila, em ms: a média do que cada um demorou além do mais rápido.
    pub fn jitter(&self) -> f32 {
        self.last.map_or(0.0, |l| l.late as f32)
    }

    /// O instante a mostrar agora, para [`Track::sample`].
    pub fn at(&self, now_ms: i64, delay_ms: u32) -> f64 {
        now_ms as f64 - self.last.map_or(0.0, |l| l.offset) - f64::from(delay_ms)
    }
}

struct Sample {
    ms: i64,
    /// Não deslizar até aqui.
    jump: bool,
    pose: Pose,
}

/// As últimas poses de uma chave. Trocou de mundo ou de participante: comece outra.
pub struct Track {
    samples: VecDeque<Sample>,
    /// Qual dos três eixos é a altura neste jogo.
    up: usize,
}

impl Track {
    /// `up` = o índice do eixo da altura em [`Pose::at`] (1 = Y, 2 = Z).
    pub fn new(up: usize) -> Self {
        Self {
            samples: VecDeque::new(),
            up,
        }
    }

    /// `teleported` = o bit `TELEPORTED` da pose.
    pub fn push(&mut self, when: Moment, pose: Pose, teleported: bool) {
        if when.fresh {
            self.samples.clear();
        }
        if self.samples.back().is_some_and(|s| s.ms >= when.ms) {
            return;
        }
        let jump = self.samples.is_empty() || teleported;
        self.samples.push_back(Sample {
            ms: when.ms,
            jump,
            pose,
        });
        while self.samples.len() > KEEP {
            self.samples.pop_front();
        }
    }

    /// Onde está no instante `at` ([`Clock::at`]). `airborne` diz se a pose está no ar
    /// (o bit `AIRBORNE`): aí a altura também continua.
    pub fn sample(&self, at: f64, airborne: impl Fn(&Pose) -> bool) -> Option<Pose> {
        let next = self.samples.partition_point(|s| s.ms as f64 <= at);
        let Some(a) = next.checked_sub(1).map(|i| &self.samples[i]) else {
            return self.samples.front().map(|s| s.pose);
        };
        let Some(b) = self.samples.get(next) else {
            let mut pose = a.pose;
            let ahead = ((at - a.ms as f64).clamp(0.0, PREDICT_MS) / 1000.0) as f32;
            for axis in 0..3 {
                if axis != self.up || airborne(&pose) {
                    pose.at[axis] += pose.velocity[axis] * ahead;
                }
            }
            return Some(pose);
        };
        if b.jump {
            return Some(a.pose);
        }
        let k = ((at - a.ms as f64) / (b.ms - a.ms) as f64).clamp(0.0, 1.0) as f32;
        Some(blend(&a.pose, &b.pose, k))
    }
}

fn mix(a: f32, b: f32, k: f32) -> f32 {
    a + (b - a) * k
}

fn mix_all<const N: usize>(a: [f32; N], b: [f32; N], k: f32) -> [f32; N] {
    std::array::from_fn(|i| mix(a[i], b[i], k))
}

fn blend(a: &Pose, b: &Pose, k: f32) -> Pose {
    let turn = (b.yaw - a.yaw + 180.0).rem_euclid(360.0) - 180.0;
    Pose {
        at: mix_all(a.at, b.at, k),
        yaw: a.yaw + turn * k,
        pitch: mix(a.pitch, b.pitch, k),
        velocity: mix_all(a.velocity, b.velocity, k),
        flags: a.flags,
        // Uma parte que só existe numa das duas poses aparece ou some quando a hora dela chega.
        body: a.body.map(|x| match b.body {
            Some(y) => Body {
                head: limb(&x.head, &y.head, k),
                left: hand(x.left, y.left, k),
                right: hand(x.right, y.right, k),
            },
            None => x,
        }),
    }
}

fn hand(a: Option<Hand>, b: Option<Hand>, k: f32) -> Option<Hand> {
    match (a, b) {
        (Some(a), Some(b)) => Some(Hand {
            limb: limb(&a.limb, &b.limb, k),
            fingers: mix_all(a.fingers, b.fingers, k),
        }),
        _ => a,
    }
}

pub(crate) fn limb(a: &Limb, b: &Limb, k: f32) -> Limb {
    // q e -q são o mesmo giro: vai pelo lado mais curto.
    let dot: f32 = a.turn.iter().zip(b.turn).map(|(a, b)| a * b).sum();
    let to = if dot < 0.0 {
        b.turn.map(|v| -v)
    } else {
        b.turn
    };
    let turn = mix_all(a.turn, to, k);
    let len = turn.iter().map(|v| v * v).sum::<f32>().sqrt();
    Limb {
        at: mix_all(a.at, b.at, k),
        turn: if len > 1.0e-3 {
            turn.map(|v| v / len)
        } else {
            a.turn
        },
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn pose(x: f32) -> Pose {
        let turn = |deg: f32| {
            [
                0.0,
                (deg.to_radians() / 2.0).sin(),
                0.0,
                (deg.to_radians() / 2.0).cos(),
            ]
        };
        let hand = Hand {
            limb: Limb {
                at: [x / 10.0, 1.2, -0.3],
                turn: turn(x * 90.0),
            },
            fingers: [x; 5],
        };
        Pose {
            at: [x, 0.0, 0.0],
            yaw: 170.0 + 20.0 * x,
            velocity: [10.0, 0.0, 5.0],
            body: Some(Body {
                head: Limb {
                    at: [0.0, 1.7, 0.0],
                    turn: turn(0.0),
                },
                left: None,
                right: Some(hand),
            }),
            ..Default::default()
        }
    }

    fn at(track: &Track, ms: f64) -> Pose {
        track.sample(ms, |_| false).unwrap()
    }

    fn two(teleported: bool) -> Track {
        let (mut clock, mut track) = (Clock::default(), Track::new(2));
        track.push(clock.frame(1, 1_000, 0).unwrap(), pose(0.0), false);
        track.push(clock.frame(2, 1_030, 30).unwrap(), pose(1.0), teleported);
        track
    }

    #[test]
    fn body_and_hands_slide_together() {
        let half = at(&two(false), 1_015.0);
        assert!((half.at[0] - 0.5).abs() < 1.0e-4 && (half.yaw - 180.0).abs() < 1.0e-3);
        let body = half.body.unwrap();
        let hand = body.right.unwrap();
        assert!(body.left.is_none());
        assert!((hand.limb.at[0] - 0.05).abs() < 1.0e-5 && (hand.fingers[4] - 0.5).abs() < 1.0e-5);
        assert!(
            (hand.limb.turn[1] - 22.5f32.to_radians().sin()).abs() < 1.0e-4,
            "metade de 90 graus"
        );
    }

    #[test]
    fn a_jump_is_not_crossed_slowly() {
        let track = two(true);
        assert_eq!(at(&track, 1_029.0), pose(0.0));
        assert_eq!(at(&track, 1_030.0).body, pose(1.0).body);
    }

    #[test]
    fn a_missing_frame_is_predicted_for_a_moment_and_the_hands_wait() {
        let track = two(false);
        let late = at(&track, 1_130.0);
        assert!(
            (late.at[0] - 2.0).abs() < 1.0e-3 && late.at[2] == 0.0,
            "no chão a altura não continua"
        );
        assert_eq!(late.body, pose(1.0).body);
        assert_eq!(at(&track, 9_000.0).at[0], 2.5);
        assert!(track.sample(1_130.0, |_| true).unwrap().at[2] > 0.4);
    }

    #[test]
    fn a_hand_that_appears_or_vanishes_does_not_fly() {
        let (mut clock, mut track) = (Clock::default(), Track::new(2));
        let blind = Pose {
            body: pose(0.0).body.map(|b| Body { right: None, ..b }),
            ..pose(0.0)
        };
        for (seq, p) in [
            (1, blind),
            (2, pose(1.0)),
            (
                3,
                Pose {
                    body: None,
                    ..blind
                },
            ),
        ] {
            track.push(clock.frame(seq, seq * 30, 0).unwrap(), p, false);
        }
        assert!(at(&track, 45.0).body.unwrap().right.is_none());
        assert!(at(&track, 75.0).body.unwrap().right.is_some());
        assert!(at(&track, 90.0).body.is_none());
    }

    #[test]
    fn old_frames_are_dropped_and_the_clock_wraps() {
        let mut clock = Clock::default();
        let first = clock.frame(u32::MAX, u32::MAX - 9, 0).unwrap();
        let second = clock.frame(0, 20, 30).unwrap();
        assert_eq!(second.ms - first.ms, 30);
        assert_eq!(
            clock.frame(0, 20, 31),
            Some(Moment {
                fresh: false,
                ..second
            }),
            "o mesmo quadro em dois pacotes"
        );
        assert_eq!(clock.frame(u32::MAX, 0, 32), None);
        assert!(
            clock.frame(5, 1, 9_000).unwrap().fresh,
            "depois de um silêncio, recomeça"
        );
        assert_eq!(clock.at(9_100, 75), 26.0);
    }

    #[test]
    fn jitter_does_not_move_the_clock() {
        let mut clock = Clock::default();
        for i in 0..100u32 {
            clock
                .frame(
                    i,
                    i * 30,
                    i64::from(i) * 30 + if i % 3 == 0 { 0 } else { 40 },
                )
                .unwrap();
        }
        assert!((clock.at(2_970, 0) - 2_970.0).abs() < 1.0);
    }
}
