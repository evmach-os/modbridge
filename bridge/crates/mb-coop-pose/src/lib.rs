//! # mb-coop-pose
//!
//! O que os dois lados do co-op fazem com uma pose (CONTRACTS §26.7): quem manda compacta cabeça, mãos e dedos
//! ([`Body::pack`]); quem recebe confere ([`Body::unpack`]) e desliza entre os quadros ([`Clock`] e [`Track`]). Não conhece
//! jogo, protocolo nem headset: os campos de [`WireLimb`] são os de `CoopLimb`.
//!
//! Espaço do corpo: metros, a partir do ponto da pose (x, y, z), girado só pelo `yaw` dela. X para a direita, Y para cima e
//! -Z para a frente, em qualquer jogo.

mod beat;
mod ease;
mod track;

pub use beat::{Beat, PERIOD_MS};
pub use ease::{Ease, Eased, Part};
pub use track::{Clock, Moment, Pose, Track};

/// A cabeça fica no máximo a esta distância do ponto da pose, que costuma ser o chão.
pub const MAX_HEAD_M: f32 = 3.0;
/// A mão fica no máximo a esta distância da cabeça.
pub const MAX_HAND_M: f32 = 1.5;
/// Folga do arredondamento: o que foi aceito ao mandar não pode ser recusado ao chegar.
const ROUNDING_M: f32 = 0.002;

/// Metade da faixa dos 10 bits de cada componente; o zero é exato.
const HALF: f32 = 511.0;
const ROOT_HALF: f32 = std::f32::consts::FRAC_1_SQRT_2;
const FINGER_MAX: u32 = 31;

/// Onde está e para onde está virada uma parte do corpo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Limb {
    /// Metros, no espaço do corpo.
    pub at: [f32; 3],
    /// Quaternion x, y, z, w.
    pub turn: [f32; 4],
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Hand {
    /// Punho.
    pub limb: Limb,
    /// Do polegar ao mínimo: 0 = esticado, 1 = fechado.
    pub fingers: [f32; 5],
}

/// Cabeça e mãos. Sem a mão = o headset não a está vendo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Body {
    pub head: Limb,
    pub left: Option<Hand>,
    pub right: Option<Hand>,
}

/// Uma parte como vai na rede (`CoopLimb`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct WireLimb {
    /// Milímetros.
    pub x: i32,
    pub y: i32,
    pub z: i32,
    /// Ver [`pack_turn`].
    pub turn: u32,
    /// Ver [`pack_fingers`]. Zero na cabeça.
    pub fingers: u32,
}

/// O bloco como vai na rede (`CoopBody`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct WireBody {
    pub head: WireLimb,
    pub left: Option<WireLimb>,
    pub right: Option<WireLimb>,
}

impl Body {
    /// Compacta. Sem uma cabeça que preste não há bloco (`None`); mão impossível sai como mão não vista.
    pub fn pack(&self) -> Option<WireBody> {
        let head = pack_limb(&self.head).filter(|_| near(self.head.at, [0.0; 3], MAX_HEAD_M))?;
        let hand = |h: &Option<Hand>| {
            let h = h
                .as_ref()
                .filter(|h| near(h.limb.at, self.head.at, MAX_HAND_M))?;
            Some(WireLimb {
                fingers: pack_fingers(h.fingers),
                ..pack_limb(&h.limb)?
            })
        };
        Some(WireBody {
            head,
            left: hand(&self.left),
            right: hand(&self.right),
        })
    }

    /// Lê o que veio da rede. `None` = impossível: descarte.
    pub fn unpack(wire: &WireBody) -> Option<Self> {
        let head =
            unpack_limb(&wire.head).filter(|h| near(h.at, [0.0; 3], MAX_HEAD_M + ROUNDING_M))?;
        if wire.head.fingers != 0 {
            return None;
        }
        let hand = |w: &Option<WireLimb>| -> Option<Option<Hand>> {
            let Some(w) = w else { return Some(None) };
            let limb = unpack_limb(w).filter(|l| near(l.at, head.at, MAX_HAND_M + ROUNDING_M))?;
            Some(Some(Hand {
                limb,
                fingers: unpack_fingers(w.fingers)?,
            }))
        };
        Some(Self {
            head,
            left: hand(&wire.left)?,
            right: hand(&wire.right)?,
        })
    }
}

fn near(a: [f32; 3], b: [f32; 3], max: f32) -> bool {
    // Com NaN a comparação é falsa: recusado.
    a.iter()
        .zip(b)
        .map(|(a, b)| (a - b).powi(2))
        .sum::<f32>()
        .sqrt()
        <= max
}

fn pack_limb(l: &Limb) -> Option<WireLimb> {
    let [x, y, z] = l.at.map(|v| (v * 1000.0).round() as i32);
    Some(WireLimb {
        x,
        y,
        z,
        turn: pack_turn(l.turn)?,
        fingers: 0,
    })
}

fn unpack_limb(w: &WireLimb) -> Option<Limb> {
    Some(Limb {
        at: [w.x, w.y, w.z].map(|v| v as f32 / 1000.0),
        turn: unpack_turn(w.turn)?,
    })
}

/// Quaternion em 32 bits, com erro de até 0,3°: 2 bits dizem qual componente é o maior (x, y, z, w) e fica de fora; os
/// outros três vão em ordem, 10 bits cada, de -0,7071 (0) a 0,7071 (1022). `None` = não é um quaternion.
pub fn pack_turn(q: [f32; 4]) -> Option<u32> {
    let len = q.iter().map(|v| v * v).sum::<f32>().sqrt();
    if !len.is_finite() || len < 1.0e-3 {
        return None;
    }
    let big = (0..4).fold(0, |m, i| if q[i].abs() > q[m].abs() { i } else { m });
    // q e -q são o mesmo giro: o que fica de fora é sempre positivo.
    let scale = q[big].signum() / len / ROOT_HALF;
    let rest = (0..4).filter(|i| *i != big);
    Some(rest.fold(big as u32, |bits, i| {
        bits << 10 | ((q[i] * scale).clamp(-1.0, 1.0) * HALF + HALF).round() as u32
    }))
}

/// O contrário de [`pack_turn`]. `None` = bits que ele nunca escreve, zero inclusive (campo que não veio).
pub fn unpack_turn(bits: u32) -> Option<[f32; 4]> {
    let big = (bits >> 30) as usize;
    let mut q = [0.0f32; 4];
    for (slot, i) in (0..4).filter(|i| *i != big).enumerate() {
        let level = bits >> (20 - 10 * slot) & 1023;
        if level > 2 * HALF as u32 {
            return None;
        }
        q[i] = (level as f32 - HALF) / HALF * ROOT_HALF;
    }
    let rest = q.iter().map(|v| v * v).sum::<f32>();
    // O maior dos quatro nunca tem menos que 1/4 do total.
    if rest > 0.755 {
        return None;
    }
    q[big] = (1.0 - rest).sqrt();
    Some(q)
}

/// Cinco dedos, 5 bits cada, o polegar nos bits mais baixos. O que não for número vira dedo esticado.
pub fn pack_fingers(fingers: [f32; 5]) -> u32 {
    fingers.iter().rev().fold(0, |bits, f| {
        bits << 5 | (f.clamp(0.0, 1.0) * FINGER_MAX as f32).round() as u32
    })
}

/// O contrário de [`pack_fingers`]. `None` = bits a mais.
pub fn unpack_fingers(bits: u32) -> Option<[f32; 5]> {
    (bits >> 25 == 0)
        .then(|| std::array::from_fn(|i| (bits >> (5 * i) & FINGER_MAX) as f32 / FINGER_MAX as f32))
}

#[cfg(test)]
mod tests {
    use super::*;

    const AHEAD: [f32; 4] = [0.0, 0.0, 0.0, 1.0];

    fn body() -> Body {
        let hand = |x: f32| Hand {
            limb: Limb {
                at: [x, 1.2, -0.4],
                turn: [0.5, -0.5, 0.5, 0.5],
            },
            fingers: [0.0, 0.25, 0.5, 0.75, 1.0],
        };
        Body {
            head: Limb {
                at: [0.0, 1.7, 0.0],
                turn: AHEAD,
            },
            left: Some(hand(-0.3)),
            right: Some(hand(0.3)),
        }
    }

    fn degrees(a: [f32; 4], b: [f32; 4]) -> f32 {
        // Pela distância, não pelo cosseno, que em f32 não enxerga ângulos pequenos.
        let side = |s: f32| {
            a.iter()
                .zip(b)
                .map(|(a, b)| (a - s * b).powi(2))
                .sum::<f32>()
                .sqrt()
        };
        (4.0 * (side(1.0).min(side(-1.0)) / 2.0).asin()).to_degrees()
    }

    #[test]
    fn what_goes_comes_back() {
        let back = Body::unpack(&body().pack().unwrap()).unwrap();
        assert_eq!(back.head.turn, AHEAD, "olhar para a frente é exato");
        let (sent, got) = (body().right.unwrap(), back.right.unwrap());
        assert!(
            near(sent.limb.at, got.limb.at, 0.001) && degrees(sent.limb.turn, got.limb.turn) < 0.2
        );
        assert!(
            sent.fingers
                .iter()
                .zip(got.fingers)
                .all(|(a, b)| (a - b).abs() < 0.02)
        );
        let blind = Body {
            left: None,
            right: None,
            ..body()
        };
        assert_eq!(Body::unpack(&blind.pack().unwrap()).unwrap().left, None);
    }

    #[test]
    fn any_turn_fits_in_32_bits() {
        let mut seed = 7u32;
        let mut next = || {
            seed = seed.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
            (seed >> 8) as f32 / (1u32 << 24) as f32 * 2.0 - 1.0
        };
        for _ in 0..20_000 {
            let q = [next(), next(), next(), next()];
            let len = q.iter().map(|v| v * v).sum::<f32>().sqrt();
            if len < 0.01 {
                continue;
            }
            let back = unpack_turn(pack_turn(q).unwrap()).unwrap();
            assert!(degrees(q.map(|v| v / len), back) < 0.3, "{q:?}");
        }
    }

    #[test]
    fn the_sender_never_sends_what_would_be_refused() {
        let mut far = body();
        far.left.as_mut().unwrap().limb.at = [-3.0, 1.2, 0.0];
        far.right.as_mut().unwrap().limb.turn = [0.0; 4];
        let sent = far.pack().unwrap();
        assert_eq!((sent.left, sent.right), (None, None));
        for bad in [f32::NAN, f32::INFINITY, 50.0] {
            let mut b = body();
            b.head.at[1] = bad;
            assert!(b.pack().is_none());
        }
        let mut edge = body();
        edge.right.as_mut().unwrap().limb.at = [1.06066, 1.7, -1.06066];
        let sent = edge.pack().unwrap();
        assert!(sent.right.is_some() && Body::unpack(&sent).is_some());
        assert_eq!(pack_fingers([f32::NAN, 2.0, -1.0, 0.0, 0.0]) >> 5, 31);
    }

    #[test]
    fn nonsense_from_the_network_is_refused() {
        let good = body().pack().unwrap();
        let hand = good.left.unwrap();
        let with = |left: WireLimb| WireBody {
            left: Some(left),
            ..good
        };
        for (bad, why) in [
            (with(WireLimb { x: -1_600, ..hand }), "mão longe"),
            (
                with(WireLimb {
                    y: i32::MIN,
                    ..hand
                }),
                "mão no fim do mundo",
            ),
            (with(WireLimb { turn: 0, ..hand }), "sem giro"),
            (
                with(WireLimb {
                    turn: u32::MAX,
                    ..hand
                }),
                "giro impossível",
            ),
            (
                with(WireLimb {
                    fingers: 1 << 25,
                    ..hand
                }),
                "dedos demais",
            ),
            (
                WireBody {
                    head: WireLimb {
                        y: 3_100,
                        ..good.head
                    },
                    ..good
                },
                "cabeça longe",
            ),
            (
                WireBody {
                    head: WireLimb {
                        fingers: 1,
                        ..good.head
                    },
                    ..good
                },
                "cabeça com dedos",
            ),
            (WireBody::default(), "vazio"),
        ] {
            assert!(Body::unpack(&bad).is_none(), "{why}");
        }
    }
}
