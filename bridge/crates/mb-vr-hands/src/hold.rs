//! "Segurar a arma": quando a arma na mão volta para o lugar dela no corpo.
//!
//! - **Enquanto aperto** (o padrão de todo jogo): soltar o lateral guarda, de qualquer ponto. Nada cai no chão.
//!   A arma com que o jogo começa também vai para o lugar dela, se a mão está aberta.
//! - **Até eu guardar** (`keep`): um aperto pega, e ela fica na mão até ser levada ao lugar: apertando ali, ou parando ali.
//!
//! [`LetGo`] é só a regra de soltar; [`crate::moves::Moves`] a usa. [`Hold`] é a decisão inteira de pegar, guardar e sacar de novo, para um
//! jogo que tem os lugares do corpo mas não usa o `Moves`.

use std::time::{Duration, Instant};

use mb_vr::math::{Pose, Vec3};

use crate::feel::Feel;
use crate::mount::reached;

/// Quanto o lateral precisa ficar solto para guardar: um dedo que escorrega não a perde.
pub const LET_GO: Duration = Duration::from_millis(150);
/// A arma pedida que não chegou à mão até aqui não vem mais.
const COMES: Duration = Duration::from_secs(2);

/// Soltar o lateral guarda a arma?
#[derive(Debug, Clone, Copy, Default)]
pub struct LetGo {
    /// O lateral segura a arma. A que veio de outro jeito (roda, botão) espera o primeiro aperto.
    holds: bool,
    /// Já houve uma arma na mão. A primeira é a do começo do jogo: com a mão aberta, ela vai para o lugar dela.
    begun: bool,
    /// Como o lateral estava. `None` = ainda não se viu.
    closed: Option<bool>,
    opened: Option<Instant>,
    /// Desde quando a arma pedida está a caminho da mão.
    coming: Option<Instant>,
}

impl LetGo {
    /// Nada mais na mão. O começo do jogo não volta.
    pub fn free(&mut self) {
        *self = Self {
            begun: self.begun,
            ..Self::default()
        };
    }

    /// Este aperto pediu uma arma.
    pub fn drew(&mut self, now: Instant) {
        (self.holds, self.begun) = (true, true);
        (self.closed, self.opened) = (Some(true), None);
        self.coming = Some(now);
    }

    /// Este aperto ainda segura uma arma, também a que o jogo tirou da mão por um instante?
    pub fn holds(&self) -> bool {
        self.holds
    }

    /// `has`: há uma arma na mão. `closed`: o lateral; `None` = o headset não vê o controle, e não se sabe se soltou.
    /// `true` = guarde agora.
    pub fn step(&mut self, now: Instant, keep: bool, has: bool, closed: Option<bool>) -> bool {
        let Some(closed) = closed else {
            self.opened = None;
            return false;
        };
        let first = has && !self.begun;
        self.begun |= has;
        self.holds |= first || has && closed && self.closed == Some(false);
        self.closed = Some(closed);
        if closed {
            self.opened = None;
        } else if self.holds {
            self.opened.get_or_insert(now);
        }
        if has {
            self.coming = None;
        } else {
            self.coming = self.coming.filter(|since| now - *since <= COMES);
            self.holds &= closed || self.coming.is_some();
            return false;
        }
        let away = !keep && self.opened.is_some_and(|since| now - since >= LET_GO);
        if away {
            self.holds = false;
        }
        away
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Kind {
    Gun,
    Knife,
    /// Abrir a mão é o arremesso, e não guardar.
    Grenade,
}

/// Uma coisa do jogo, pelo número dele.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Thing {
    pub id: i32,
    pub kind: Kind,
}

/// Um lugar do corpo neste quadro.
#[derive(Debug, Clone, Copy)]
pub struct Slot {
    pub at: Pose,
    pub reach: f32,
    /// A dona do lugar, também enquanto está na mão.
    pub thing: Option<Thing>,
}

/// O que o jogo diz a cada quadro.
#[derive(Debug, Clone, Copy)]
pub struct Now<'a> {
    pub slots: &'a [Slot],
    /// A mão da arma, no espaço dos lugares, e quanto o lateral está apertado. `None` = o headset não a vê.
    pub hand: Option<(Vec3, f32)>,
    pub in_hand: Option<Thing>,
    /// O jogo mexe no corpo sozinho: agarrão, cena, porta, escada.
    pub acting: bool,
    /// Uma troca pedida ainda não terminou: a mão mostra a arma de antes.
    pub changing: bool,
    /// A pessoa escolheu "Até eu guardar".
    pub keep: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Ask {
    /// Pegar o que está neste lugar.
    Take(usize),
    /// Guardar o que está na mão.
    PutAway,
    /// O jogo tirou esta arma da mão sem ninguém pedir: sacar de novo.
    Again(i32),
}

#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Did {
    pub ask: Option<Ask>,
    /// O lugar com algo em que a mão está.
    pub place: Option<usize>,
    /// Vibração, de 0 a 1.
    pub pulse: f32,
    /// A mão se fechou num lugar do corpo e ainda não abriu: isto não é erguer a arma.
    pub shut: bool,
}

/// Fechar a mão, e abri-la.
const CLOSE: f32 = 0.6;
const OPEN: f32 = 0.4;
/// Parar com a arma no lugar dela a guarda: por quanto tempo, e o quanto a mão pode andar (m/s).
const STILL: Duration = Duration::from_millis(300);
const SLOW: f32 = 0.5;
/// O que se sente ao guardar.
const PUT: f32 = 0.5;

#[derive(Debug, Default)]
pub struct Hold {
    let_go: LetGo,
    back: Back,
    feel: Feel,
    closed: bool,
    shut: bool,
    place: Option<usize>,
    last: Option<(Instant, Vec3)>,
    /// A arma já esteve longe do lugar dela, e desde quando está parada nele.
    away: bool,
    rests: Option<Instant>,
}

impl Hold {
    /// O jogo tirou a arma de propósito, ou ela acabou: não a traga de volta.
    pub fn forget(&mut self) {
        self.let_go.free();
        self.back = Back::default();
    }

    /// A arma que o jogo tirou ainda vai voltar?
    pub fn returns(&self, in_hand: Option<Thing>) -> bool {
        self.back.gun.is_some_and(|gun| Some(gun) != in_hand)
    }

    pub fn step(&mut self, now: Instant, seen: &Now) -> Did {
        let was = self.closed;
        if let Some((_, squeeze)) = seen.hand {
            self.closed = squeeze > if was { OPEN } else { CLOSE };
            self.shut &= self.closed;
        }
        let mut did = self.at_place(now, seen);
        // Fechar a mão num lugar vem antes de tudo; quem chega já fechada não pega nada.
        let thing = did.place.and_then(|i| seen.slots[i].thing);
        let shuts = seen.hand.is_some() && self.closed && !was;
        if let Some(thing) = thing.filter(|_| shuts) {
            self.shut = true;
            did.shut = true;
            if Some(thing) == seen.in_hand {
                self.put(&mut did);
            } else {
                self.let_go.drew(now);
                self.back.blade = thing.kind == Kind::Knife;
                did.ask = did.place.map(Ask::Take);
            }
            return did;
        }
        did.shut = self.shut;
        // Na troca, a que ainda está na mão não é a pedida. A granada sai pelo arremesso.
        let real = seen.in_hand.filter(|_| !seen.changing);
        let has = real.is_some_and(|t| t.kind != Kind::Grenade);
        let closed = seen.hand.map(|_| self.closed);
        if real.is_some_and(|t| t.kind == Kind::Grenade) {
            self.let_go.free();
        } else if self.let_go.step(now, seen.keep, has, closed) || has && self.rested(now, seen) {
            self.put(&mut did);
            return did;
        }
        // Quem soltou o lateral enquanto o jogo a tirava não a quer de volta.
        let wanted = seen.keep || self.let_go.holds() || seen.hand.is_none();
        if !wanted && seen.in_hand.is_none() {
            self.back.gun = None;
        }
        let again = (self.back).step(now, seen.in_hand, seen.acting, seen.changing);
        did.ask = again.map(Ask::Again);
        did
    }

    fn put(&mut self, did: &mut Did) {
        self.forget();
        (self.away, self.rests) = (false, None);
        did.ask = Some(Ask::PutAway);
        did.pulse = did.pulse.max(PUT);
    }

    fn at_place(&mut self, now: Instant, seen: &Now) -> Did {
        let Some((hand, _)) = seen.hand else {
            self.place = None;
            return Did::default();
        };
        let all: Vec<_> = seen.slots.iter().map(|s| Some((s.at, s.reach))).collect();
        let full: Vec<_> = (all.iter().zip(seen.slots))
            .map(|(at, slot)| at.filter(|_| slot.thing.is_some()))
            .collect();
        self.place = reached(hand, &full, self.place);
        // Um lugar vazio também se sente, mais de leve.
        let empty = || reached(hand, &all, None).filter(|i| full[*i].is_none());
        let felt = (self.place.map(|i| (i, true))).or_else(|| empty().map(|i| (i, false)));
        Did {
            place: self.place,
            pulse: self.feel.step(now, felt),
            ..Did::default()
        }
    }

    /// Em "Até eu guardar", parar com a arma no lugar dela a guarda.
    fn rested(&mut self, now: Instant, seen: &Now) -> bool {
        let Some((hand, _)) = seen.hand else {
            (self.last, self.rests) = (None, None);
            return false;
        };
        let before = self.last.replace((now, hand));
        let home = self
            .place
            .is_some_and(|i| seen.slots[i].thing == seen.in_hand);
        self.away |= !home;
        let slow = before.is_some_and(|(at, from)| {
            hand.distance(from) <= SLOW * (now - at).as_secs_f32().max(1e-3)
        });
        if !(seen.keep && home && self.away && slow) {
            self.rests = None;
            return false;
        }
        now - *self.rests.get_or_insert(now) >= STILL
    }
}

/// A arma que o jogo tirou da mão sem a pessoa pedir (um agarrão, uma cena, uma porta) volta sozinha. Também quando ele a troca pela
/// faca, como ao se soltar de alguém.
#[derive(Debug, Default)]
struct Back {
    gun: Option<Thing>,
    lost: Option<Instant>,
    tries: u32,
    /// Foi a pessoa quem sacou a faca.
    blade: bool,
}

impl Back {
    /// Esperar o jogo terminar o que faz, entre um pedido e outro.
    const WAIT: Duration = Duration::from_millis(800);
    const TRIES: u32 = 4;

    /// `leaving` = a pessoa a guardou ou trocou, e o jogo ainda não a tirou. `Some` = a arma a sacar de novo.
    fn step(
        &mut self,
        now: Instant,
        has: Option<Thing>,
        acting: bool,
        leaving: bool,
    ) -> Option<i32> {
        let kind = has.map(|t| t.kind);
        let knife = kind == Some(Kind::Knife);
        let blade = self.blade && (knife || leaving || has.is_none());
        if leaving {
            *self = Self {
                blade,
                ..Self::default()
            };
            return None;
        }
        let swapped = knife && !blade && self.gun.is_some();
        if has.is_some() && !swapped {
            *self = Self {
                gun: has.filter(|t| t.kind == Kind::Gun),
                blade,
                ..Self::default()
            };
            return None;
        }
        let gun = self.gun?;
        if acting {
            self.lost = None;
            return None;
        }
        if now - *self.lost.get_or_insert(now) < Self::WAIT {
            return None;
        }
        self.lost = Some(now);
        self.tries += 1;
        if self.tries >= Self::TRIES {
            self.gun = None;
        }
        Some(gun.id)
    }
}

#[cfg(test)]
mod tests {
    use mb_vr::math::Quat;

    use super::*;

    const GUN: Thing = Thing {
        id: 1,
        kind: Kind::Gun,
    };
    const LONG: Thing = Thing {
        id: 2,
        kind: Kind::Gun,
    };
    const KNIFE: Thing = Thing {
        id: 3,
        kind: Kind::Knife,
    };
    const BOMB: Thing = Thing {
        id: 4,
        kind: Kind::Grenade,
    };
    const ALL: [Thing; 4] = [GUN, LONG, KNIFE, BOMB];
    /// Longe de todos os lugares.
    const FRONT: Vec3 = Vec3::new(9.0, 0.0, 0.0);

    /// Um lugar por metro, na ordem de [`ALL`], e um jogo que obedece na hora.
    struct Player {
        hold: Hold,
        start: Instant,
        ms: u64,
        hand: Vec3,
        squeeze: f32,
        seen: bool,
        has: Option<Thing>,
        acting: bool,
        keep: bool,
        asked: Vec<Ask>,
        last: Did,
    }

    fn at(i: usize) -> Vec3 {
        Vec3::new(i as f32, 0.0, 0.0)
    }

    impl Player {
        fn new(keep: bool, has: Option<Thing>) -> Self {
            Self {
                hold: Hold::default(),
                start: Instant::now(),
                ms: 0,
                hand: FRONT,
                squeeze: 0.0,
                seen: true,
                has,
                acting: false,
                keep,
                asked: Vec::new(),
                last: Did::default(),
            }
        }

        fn wait(&mut self, ms: u64) -> Vec<Ask> {
            let slots: Vec<_> = (ALL.iter().enumerate())
                .map(|(i, thing)| Slot {
                    at: Pose::new(at(i), Quat::IDENTITY),
                    reach: 0.2,
                    thing: Some(*thing),
                })
                .collect();
            for _ in 0..ms / 10 {
                self.ms += 10;
                let now = self.start + Duration::from_millis(self.ms);
                self.last = self.hold.step(
                    now,
                    &Now {
                        slots: &slots,
                        hand: self.seen.then_some((self.hand, self.squeeze)),
                        in_hand: self.has,
                        acting: self.acting,
                        changing: false,
                        keep: self.keep,
                    },
                );
                let Some(ask) = self.last.ask else { continue };
                self.asked.push(ask);
                match ask {
                    Ask::Take(i) => self.has = Some(ALL[i]),
                    Ask::PutAway => self.has = None,
                    Ask::Again(id) => self.has = ALL.into_iter().find(|t| t.id == id),
                }
            }
            std::mem::take(&mut self.asked)
        }

        fn squeezes(&mut self, on: bool) -> Vec<Ask> {
            self.squeeze = f32::from(u8::from(on));
            self.wait(300)
        }

        fn goes(&mut self, to: Vec3) -> Vec<Ask> {
            self.hand = to;
            self.wait(1000)
        }
    }

    #[test]
    fn while_squeezed_letting_go_anywhere_puts_it_away() {
        for i in [0, 1, 2] {
            let mut p = Player::new(false, None);
            p.goes(at(i));
            assert_eq!(p.squeezes(true), [Ask::Take(i)]);
            assert!(p.last.shut);
            assert_eq!(p.goes(FRONT), []);
            // O dedo escorrega, e o headset perde o controle.
            p.squeeze = 0.0;
            assert_eq!(p.wait(100), []);
            assert_eq!(p.squeezes(true), []);
            (p.seen, p.squeeze) = (false, 0.0);
            assert_eq!(p.wait(3000), []);
            (p.seen, p.squeeze) = (true, 1.0);
            assert_eq!(p.wait(1000), []);
            assert_eq!(p.squeezes(false), [Ask::PutAway], "uma vez só");
            assert_eq!(p.wait(5000), [], "e não volta sozinha");
        }
    }

    #[test]
    fn only_the_first_weapon_of_the_game_goes_away_before_a_squeeze() {
        let mut p = Player::new(false, Some(GUN));
        assert_eq!(p.wait(500), [Ask::PutAway], "a do começo do jogo");
        p.has = Some(LONG);
        assert_eq!(p.wait(5000), [], "não some sozinha");
        assert_eq!(p.squeezes(true), []);
        assert_eq!(p.squeezes(false), [Ask::PutAway]);
        // Já apertado quando ela aparece: ainda não é um aperto nela.
        p.squeezes(true);
        p.has = Some(GUN);
        p.wait(500);
        assert_eq!(p.squeezes(false), []);
    }

    #[test]
    fn kept_until_put_away_at_its_place() {
        for by_rest in [false, true] {
            let mut p = Player::new(true, None);
            p.goes(at(0));
            assert_eq!(p.squeezes(true), [Ask::Take(0)]);
            assert_eq!(p.squeezes(false), [], "nem parada onde foi pega");
            assert_eq!(p.wait(1000), []);
            assert_eq!(p.goes(FRONT), []);
            assert_eq!(p.squeezes(true), []);
            assert_eq!(p.squeezes(false), []);
            // Parar no lugar de outra não guarda.
            assert_eq!(p.goes(at(1)), []);
            p.hand = at(0);
            if by_rest {
                assert_eq!(p.wait(1000), [Ask::PutAway]);
            } else {
                p.wait(50);
                assert_eq!(p.squeezes(true), [Ask::PutAway]);
            }
        }
    }

    #[test]
    fn another_place_swaps_and_a_shut_hand_takes_nothing() {
        let mut p = Player::new(true, Some(GUN));
        p.goes(at(1));
        assert_eq!(p.squeezes(true), [Ask::Take(1)]);
        assert_eq!(p.goes(at(0)), [], "chegou já fechada");
        let mut p = Player::new(false, None);
        p.squeezes(true);
        assert_eq!(p.goes(at(0)), []);
    }

    #[test]
    fn a_grenade_leaves_by_the_throw() {
        let mut p = Player::new(false, None);
        p.goes(at(3));
        assert_eq!(p.squeezes(true), [Ask::Take(3)]);
        p.goes(FRONT);
        assert_eq!(p.squeezes(false), []);
        // Quem a lança fica de mão vazia, e nada volta.
        p.has = None;
        assert_eq!(p.wait(5000), []);
    }

    #[test]
    fn what_the_game_took_comes_back_only_to_a_hand_that_still_holds() {
        let holding = || {
            let mut p = Player::new(false, None);
            p.goes(at(0));
            p.squeezes(true);
            p.goes(FRONT);
            (p.has, p.acting) = (None, true);
            assert_eq!(p.wait(3000), [], "ainda agarrado");
            p
        };
        let mut p = holding();
        p.acting = false;
        assert_eq!(p.wait(1000), [Ask::Again(GUN.id)]);
        assert_eq!(
            p.squeezes(false),
            [Ask::PutAway],
            "a regra continua valendo"
        );
        let mut p = holding();
        p.squeezes(false);
        p.acting = false;
        assert_eq!(p.wait(5000), []);
        // Em "Até eu guardar", o lateral não importa.
        let mut p = Player::new(true, Some(GUN));
        p.wait(500);
        p.has = None;
        assert_eq!(p.wait(1000), [Ask::Again(GUN.id)]);
    }

    #[test]
    fn it_gives_up_when_the_game_does_not_let_it() {
        let start = Instant::now();
        let at = |ms| start + Duration::from_millis(ms);
        let mut back = Back::default();
        back.step(at(0), Some(GUN), false, false);
        back.step(at(100), None, false, false);
        for ms in [900, 1800, 2700, 3600] {
            assert_eq!(back.step(at(ms), None, false, false), Some(GUN.id));
        }
        assert_eq!(back.step(at(4500), None, false, false), None);
        back.step(at(5000), Some(GUN), false, false);
        back.step(at(5100), Some(GUN), false, true);
        assert_eq!(
            back.step(at(9000), None, false, false),
            None,
            "a pessoa a guardou"
        );
    }

    #[test]
    fn the_gun_comes_back_from_a_knife_only_the_game_drew() {
        let start = Instant::now();
        let at = |ms| start + Duration::from_millis(ms);
        let mut back = Back::default();
        back.step(at(0), Some(GUN), false, false);
        assert_eq!(
            back.step(at(100), Some(KNIFE), true, false),
            None,
            "no golpe"
        );
        assert_eq!(back.step(at(1000), Some(KNIFE), false, false), None);
        let again = back.step(at(1900), Some(KNIFE), false, false);
        assert_eq!(again, Some(GUN.id));
        back.step(at(2000), Some(GUN), false, false);
        // A pessoa pega a faca: a pistola ainda está na mão por um instante.
        back.blade = true;
        back.step(at(2100), Some(GUN), false, true);
        for ms in [2200, 4000, 9000] {
            assert_eq!(
                back.step(at(ms), Some(KNIFE), false, false),
                None,
                "ela quis"
            );
        }
        back.step(at(9100), Some(GUN), false, false);
        back.step(at(9200), Some(KNIFE), false, false);
        let again = back.step(at(10100), Some(KNIFE), false, false);
        assert_eq!(again, Some(GUN.id));
    }
}
