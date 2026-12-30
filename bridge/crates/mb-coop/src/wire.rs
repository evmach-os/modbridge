//! A cabeça e as mãos entre a sala e a rede: os campos são os mesmos, e quem compacta e confere é o `mb-coop-pose`.

use mb_coop_pose::{WireBody, WireLimb};
use mb_shim::v1::{CoopBody, CoopLimb};

use crate::Body;

/// `None` = impossível: a pose não vai com corpo.
pub fn write(body: &Body) -> Option<CoopBody> {
    let limb = |l: WireLimb| CoopLimb {
        x: l.x,
        y: l.y,
        z: l.z,
        turn: l.turn,
        fingers: l.fingers,
    };
    let b = body.pack()?;
    Some(CoopBody {
        head: Some(limb(b.head)),
        left: b.left.map(limb),
        right: b.right.map(limb),
    })
}

/// `None` = impossível: descarte.
pub fn read(body: &CoopBody) -> Option<Body> {
    let limb = |l: &CoopLimb| WireLimb {
        x: l.x,
        y: l.y,
        z: l.z,
        turn: l.turn,
        fingers: l.fingers,
    };
    Body::unpack(&WireBody {
        head: limb(body.head.as_ref()?),
        left: body.left.as_ref().map(limb),
        right: body.right.as_ref().map(limb),
    })
}

#[cfg(test)]
pub mod tests {
    use super::*;
    use crate::{Hand, Limb};

    /// Sem a mão esquerda, que o headset não vê.
    pub fn body() -> Body {
        let limb = |at| Limb {
            at,
            turn: [0.0, 0.0, 0.0, 1.0],
        };
        Body {
            head: limb([0.0, 1.7, 0.0]),
            left: None,
            right: Some(Hand {
                limb: limb([0.3, 1.3, -0.4]),
                fingers: [0.0, 1.0, 1.0, 1.0, 1.0],
            }),
        }
    }

    #[test]
    fn a_body_goes_and_comes_back() {
        let back = read(&write(&body()).unwrap()).unwrap();
        assert_eq!(back.left, None);
        assert_eq!(back.right.unwrap().fingers, body().right.unwrap().fingers);
        assert!((back.head.at[1] - 1.7).abs() < 1e-3);
        assert_eq!(read(&CoopBody::default()), None);
    }
}
