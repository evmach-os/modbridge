//! O corpo do amigo entre a animação do jogo e as mãos do headset dele: cada parte chega e sai aos poucos.

use crate::track::limb;
use crate::{Body, Hand, Limb};

/// Em quanto tempo uma parte passa da animação ao headset, e volta.
const CHANGE_S: f32 = 0.2;
/// Mais que isto entre dois quadros foi uma pausa.
const PAUSE_S: f32 = 0.5;

/// Uma parte e quanto ela vale: 0 = a animação, 1 = o headset.
pub type Part<T> = Option<(T, f32)>;

#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Eased {
    pub head: Part<Limb>,
    /// Esquerda e direita.
    pub hands: [Part<Hand>; 2],
}

/// Guarda o último lugar visto: a mão que o headset perdeu volta à animação a partir de onde estava.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Ease {
    now: Eased,
}

impl Ease {
    /// Um quadro, `seconds` depois do anterior. `None` = o amigo joga no monitor, ou tirou o headset.
    pub fn step(&mut self, body: Option<&Body>, seconds: f32) -> Eased {
        let step = if (0.0..PAUSE_S).contains(&seconds) {
            seconds / CHANGE_S
        } else {
            1.0
        };
        let now = &mut self.now;
        ease(&mut now.head, body.map(|b| b.head), step);
        ease(&mut now.hands[0], body.and_then(|b| b.left), step);
        ease(&mut now.hands[1], body.and_then(|b| b.right), step);
        // Entra e sai sem tranco.
        let soft = |w: f32| w * w * (3.0 - 2.0 * w);
        Eased {
            head: now.head.map(|(l, w)| (l, soft(w))),
            hands: now.hands.map(|h| h.map(|(h, w)| (h, soft(w)))),
        }
    }
}

fn ease<T>(part: &mut Part<T>, seen: Option<T>, step: f32) {
    let was = part.as_ref().map_or(0.0, |p| p.1);
    *part = match (seen, part.take()) {
        (Some(new), _) => Some((new, (was + step).min(1.0))),
        (None, Some((last, w))) if w > step => Some((last, w - step)),
        _ => None,
    };
}

impl Limb {
    /// De `self` (0) a `to` (1).
    pub fn toward(&self, to: &Self, t: f32) -> Self {
        limb(self, to, t)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn hand(x: f32) -> Hand {
        let limb = Limb {
            at: [x, 1.2, -0.4],
            turn: [0.0, 0.0, 0.0, 1.0],
        };
        Hand {
            limb,
            fingers: [0.0; 5],
        }
    }

    fn body(left: Option<Hand>) -> Body {
        Body {
            head: hand(0.0).limb,
            left,
            right: Some(hand(0.3)),
        }
    }

    #[test]
    fn a_hand_lost_from_sight_goes_back_to_the_animation_slowly() {
        let mut e = Ease::default();
        let both = body(Some(hand(-0.3)));
        let first = e.step(Some(&both), 0.02);
        assert!(first.head.unwrap().1 < 0.1, "não aparece de uma vez");
        (0..20).for_each(|_| _ = e.step(Some(&both), 0.02));
        let all = e.step(Some(&both), 0.02);
        assert!(all.hands.iter().all(|h| h.unwrap().1 == 1.0));

        let lost = e.step(Some(&body(None)), 0.02).hands;
        let (at, weight) = lost[0].unwrap();
        assert!(weight > 0.9 && weight < 1.0, "sai aos poucos: {weight}");
        assert_eq!(at, hand(-0.3), "de onde estava");
        assert_eq!(lost[1].unwrap().1, 1.0, "a outra segue");
        (0..12).for_each(|_| _ = e.step(Some(&body(None)), 0.02));
        assert_eq!(e.step(Some(&body(None)), 0.02).hands[0], None);
    }

    #[test]
    fn without_the_headset_only_the_animation_is_left() {
        let mut e = Ease::default();
        assert_eq!(e.step(None, 0.02), Eased::default());
        e.step(Some(&body(None)), 10.0);
        let mut last = 1.0;
        for _ in 0..9 {
            let now = e.step(None, 0.02).head.unwrap().1;
            assert!(now < last && last - now < 0.2);
            last = now;
        }
        (0..3).for_each(|_| _ = e.step(None, 0.02));
        assert_eq!(e.step(None, 0.02), Eased::default());
    }
}
