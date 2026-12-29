//! Um aparelho de mão com lugar no corpo e gatilho que liga: uma lanterna, um rádio. Qualquer das mãos vazias o pega; o gatilho dessa mão
//! troca entre ligado e desligado, e não chega ao jogo. Guardar segue "Segurar a arma" ([`crate::hold`]). Guardado, continua como estava.

use std::time::Instant;

use mb_vr::math::{Pose, Vec3};

use crate::hold::{Ask, Hold, Kind, Now, Slot, Thing};

/// O número não importa: cada mão só conhece este aparelho. Como uma arma de fogo, soltar guarda, e nunca arremessa.
const IT: Thing = Thing {
    id: 1,
    kind: Kind::Gun,
};
/// Apertar o gatilho, e soltar.
const PRESS: f32 = 0.6;
const LOOSE: f32 = 0.35;
/// O clique que se sente ao ligar e desligar.
const CLICK: f32 = 0.35;

/// Uma das mãos.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Reach {
    /// No espaço do lugar.
    pub at: Vec3,
    pub squeeze: f32,
    pub trigger: f32,
    /// Não segura mais nada: nem arma, nem carregador, nem a frente de uma arma longa.
    pub empty: bool,
}

/// O que se sabe neste quadro.
#[derive(Debug, Clone, Copy)]
pub struct Seen {
    /// Onde ele fica guardado, e até onde a mão o alcança. `None` = a pessoa não o tem.
    pub place: Option<(Pose, f32)>,
    /// Esquerda e direita. `None` = o headset não vê a mão.
    pub hands: [Option<Reach>; 2],
    /// O jogo o liga sozinho aqui.
    pub wanted: bool,
    /// O jogo mexe no corpo sozinho: nada se pega.
    pub acting: bool,
    /// A pessoa escolheu "Até eu guardar".
    pub keep: bool,
}

#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Did {
    /// A mão que o segura: 0 = esquerda.
    pub hand: Option<usize>,
    pub on: bool,
    /// O gatilho desta mão é dele, e o jogo não o vê. Vale até soltar o dedo, também depois de guardar.
    pub mute: [bool; 2],
    /// Esta mão está no lugar dele, ou se fechou ali: ela não pega outra coisa.
    pub busy: [bool; 2],
    pub pulse: [f32; 2],
}

#[derive(Debug, Default)]
pub struct Gadget {
    holds: [Hold; 2],
    hand: Option<usize>,
    pulled: [bool; 2],
    mute: [bool; 2],
    on: bool,
    /// Foi a pessoa quem o ligou: o jogo não o desliga ao sair de um lugar escuro.
    chosen: bool,
    /// Foi a pessoa quem o desligou: o jogo não o liga.
    refused: bool,
    wanted: bool,
}

impl Gadget {
    /// Uma vez por quadro.
    pub fn step(&mut self, now: Instant, seen: &Seen) -> Did {
        if seen.wanted != self.wanted {
            self.wanted = seen.wanted;
            if seen.wanted {
                self.on |= !self.refused;
            } else {
                self.on &= self.chosen;
            }
        }
        let mut did = Did::default();
        if seen.place.is_none() {
            (self.hand, self.on) = (None, false);
        }
        for side in 0..2 {
            let reach = seen.hands[side];
            let was = self.hand;
            if let Some((at, reaches)) = seen.place {
                let ours = was == Some(side);
                // Na mão de um lado, a outra não o acha no lugar. E uma mão cheia, ou no meio de uma animação, não o sente.
                let there = ours || was.is_none() && !seen.acting && reach.is_some_and(|r| r.empty);
                let slots = [Slot {
                    at,
                    reach: reaches,
                    thing: there.then_some(IT),
                }];
                let hold = self.holds[side].step(
                    now,
                    &Now {
                        slots: if there { &slots } else { &[] },
                        hand: reach.map(|r| (r.at, r.squeeze)),
                        in_hand: ours.then_some(IT),
                        acting: seen.acting,
                        changing: false,
                        keep: seen.keep,
                    },
                );
                match hold.ask {
                    Some(Ask::Take(_)) => self.hand = Some(side),
                    Some(Ask::PutAway) => self.hand = None,
                    Some(Ask::Again(_)) | None => {}
                }
                if self.hand != Some(side) && !ours {
                    did.busy[side] = hold.place.is_some() || hold.shut;
                }
                did.pulse[side] = hold.pulse;
            }
            let Some(reach) = reach else { continue };
            let pulled = reach.trigger > if self.pulled[side] { LOOSE } else { PRESS };
            let press = pulled && !self.pulled[side];
            self.pulled[side] = pulled;
            // Só um aperto que começou com ele já na mão.
            if press && was == Some(side) && self.hand == Some(side) {
                self.on = !self.on;
                (self.chosen, self.refused) = (self.on, !self.on);
                did.pulse[side] = CLICK;
            }
            self.mute[side] = self.hand == Some(side) || self.mute[side] && reach.trigger > 0.0;
        }
        (did.hand, did.on, did.mute) = (self.hand, self.on, self.mute);
        did
    }
}

#[cfg(test)]
mod tests {
    use std::time::Duration;

    use mb_vr::math::Quat;

    use super::*;

    const BELT: Vec3 = Vec3::new(-0.2, -0.6, 0.0);
    const FAR: Vec3 = Vec3::new(0.1, 0.0, -0.4);

    fn hand(at: Vec3, squeeze: f32, trigger: f32) -> Option<Reach> {
        Some(Reach {
            at,
            squeeze,
            trigger,
            empty: true,
        })
    }

    struct Test {
        gadget: Gadget,
        start: Instant,
        ms: u64,
        seen: Seen,
    }

    impl Test {
        fn new() -> Self {
            let seen = Seen {
                place: Some((Pose::new(BELT, Quat::IDENTITY), 0.13)),
                hands: [hand(FAR, 0.0, 0.0); 2],
                wanted: false,
                acting: false,
                keep: false,
            };
            Self {
                gadget: Gadget::default(),
                start: Instant::now(),
                ms: 0,
                seen,
            }
        }

        /// 300 ms com esta mão assim; devolve o último quadro.
        fn go(&mut self, side: usize, at: Vec3, squeeze: f32, trigger: f32) -> Did {
            self.seen.hands[side] = hand(at, squeeze, trigger);
            self.wait()
        }

        fn wait(&mut self) -> Did {
            let mut did = Did::default();
            for _ in 0..30 {
                self.ms += 10;
                let now = self.start + Duration::from_millis(self.ms);
                did = self.gadget.step(now, &self.seen);
            }
            did
        }
    }

    #[test]
    fn either_hand_takes_it_and_the_trigger_switches_it() {
        for side in [0, 1] {
            let mut t = Test::new();
            assert!(t.go(side, BELT, 0.0, 0.0).busy[side]);
            assert_eq!(t.go(side, BELT, 1.0, 0.0).hand, Some(side));
            let did = t.go(side, FAR, 1.0, 1.0);
            assert!(did.on && did.mute[side] && !did.mute[1 - side]);
            assert!(t.go(side, FAR, 1.0, 0.0).on, "soltar o dedo não desliga");
            assert!(!t.go(side, FAR, 1.0, 1.0).on);
        }
    }

    #[test]
    fn let_go_it_returns_to_the_belt_still_on() {
        let mut t = Test::new();
        t.go(0, BELT, 0.0, 0.0);
        t.go(0, BELT, 1.0, 0.0);
        t.go(0, FAR, 1.0, 1.0);
        // Com o dedo ainda no gatilho, o jogo não pode ver um aperto que era da lanterna.
        let did = t.go(0, FAR, 0.0, 1.0);
        assert_eq!((did.hand, did.on, did.mute[0]), (None, true, true));
        assert!(!t.go(0, FAR, 0.0, 0.0).mute[0]);
        // Em "Até eu guardar", ela fica.
        t.seen.keep = true;
        t.go(0, BELT, 0.0, 0.0);
        t.go(0, BELT, 1.0, 0.0);
        assert_eq!(t.go(0, FAR, 0.0, 0.0).hand, Some(0));
        assert_eq!(t.go(0, BELT, 1.0, 0.0).hand, None);
    }

    #[test]
    fn a_full_or_closed_hand_takes_nothing() {
        let mut t = Test::new();
        t.go(1, FAR, 1.0, 0.0);
        assert_eq!(t.go(1, BELT, 1.0, 0.0).hand, None, "já chegou fechada");
        t.go(1, FAR, 0.0, 0.0);
        let full = |s| {
            Some(Reach {
                empty: false,
                ..hand(BELT, s, 0.0).unwrap()
            })
        };
        t.seen.hands[1] = full(0.0);
        t.wait();
        t.seen.hands[1] = full(1.0);
        assert_eq!(t.wait().hand, None);
        // Uma a segura: a outra não a tira do lugar vazio.
        t.go(1, FAR, 0.0, 0.0);
        t.go(0, BELT, 0.0, 0.0);
        t.go(0, BELT, 1.0, 0.0);
        t.go(1, BELT, 0.0, 0.0);
        assert_eq!(t.go(1, BELT, 1.0, 0.0).hand, Some(0));
    }

    #[test]
    fn the_game_lights_it_in_the_dark_unless_the_person_refused() {
        let mut t = Test::new();
        t.seen.wanted = true;
        assert!(t.wait().on, "o porão a acende guardada");
        t.seen.wanted = false;
        assert!(!t.wait().on, "e a saída a apaga");
        t.seen.wanted = true;
        t.go(0, BELT, 0.0, 0.0);
        t.go(0, BELT, 1.0, 0.0);
        assert!(!t.go(0, FAR, 1.0, 1.0).on);
        t.seen.wanted = false;
        t.go(0, FAR, 1.0, 0.0);
        t.seen.wanted = true;
        assert!(!t.wait().on, "apagada de propósito");
        assert!(t.go(0, FAR, 1.0, 1.0).on);
        t.seen.wanted = false;
        assert!(t.wait().on, "acesa de propósito");
    }

    #[test]
    fn a_hidden_hand_or_a_scene_does_not_take_it() {
        let mut t = Test::new();
        t.go(0, BELT, 0.0, 0.0);
        t.go(0, BELT, 1.0, 0.0);
        t.seen.hands[0] = None;
        assert_eq!(t.wait().hand, Some(0), "o headset não vê o controle");
        t.seen.acting = true;
        assert_eq!(t.go(0, FAR, 1.0, 0.0).hand, Some(0));
        assert_eq!(t.go(0, FAR, 0.0, 0.0).hand, None);
        t.go(0, BELT, 0.0, 0.0);
        assert_eq!(t.go(0, BELT, 1.0, 0.0).hand, None);
    }
}
