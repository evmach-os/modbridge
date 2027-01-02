//! As armas que a pessoa leva no corpo, num jogo com armas para as duas mãos, e o frasco do cinto.
//!
//! Cada mão pega as dela: fechar a mão no lugar de uma a empunha, e fechá-la no lugar da que já está na mão a guarda. Com
//! `keep`, abrir a mão não guarda nada, porque a luta é longa; sem ele, guarda. O frasco fica na mão enquanto ela está fechada, e levado à boca é bebido.

use std::time::Instant;

use mb_vr::math::{Pose, Vec3};

use crate::body::Place;
use crate::feel::Feel;
use crate::hold::LetGo;
use crate::mount::reached;

/// Armas por mão.
pub const EACH: usize = 3;

/// O que uma arma é, para saber onde ela fica.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Gear {
    /// Espada, machado, maça: cabe na cintura.
    Blade,
    Dagger,
    /// Arma enorme, lança e cajado: comprida demais para a cintura.
    Long,
    /// Arco e besta.
    Bow,
    Shield,
    /// Talismã, sino e chama: pequenos.
    Charm,
}

/// O lugar de cada arma da mão esquerda (0) e da direita (1). A barriga fica para o frasco.
///
/// Primeiro cada uma no lugar preferido, na ordem do jogo; a que ficou sem vai para o livre mais perto dele. São sete lugares para seis
/// armas: nenhuma fica sem.
pub fn lay(hands: [[Option<Gear>; EACH]; 2]) -> [[Option<Place>; EACH]; 2] {
    let mut out = [[None; EACH]; 2];
    for first in [true, false] {
        // A direita antes: é a mão da arma.
        for hand in [1, 0] {
            for (n, gear) in hands[hand].iter().enumerate() {
                let Some(gear) = gear.filter(|_| out[hand][n].is_none()) else {
                    continue;
                };
                let all = order(gear, hand == 1);
                let some = if first { &all[..1] } else { &all[..] };
                let taken: Vec<Place> = out.iter().flatten().flatten().copied().collect();
                out[hand][n] = some.iter().copied().find(|p| !taken.contains(p));
            }
        }
    }
    out
}

/// Todos os lugares, do melhor ao pior.
fn order(gear: Gear, right: bool) -> [Place; 7] {
    use Place::*;
    let all = match gear {
        // A espada sai do quadril do outro lado, atravessada.
        Gear::Blade => [
            OtherHip,
            Hip,
            Shoulder,
            Back,
            OtherShoulder,
            Chest,
            OtherChest,
        ],
        Gear::Dagger => [
            OtherChest,
            Chest,
            Hip,
            OtherHip,
            Back,
            Shoulder,
            OtherShoulder,
        ],
        Gear::Long => [
            Shoulder,
            OtherShoulder,
            Back,
            Hip,
            OtherHip,
            Chest,
            OtherChest,
        ],
        Gear::Charm => [
            Hip,
            Chest,
            OtherChest,
            OtherHip,
            Back,
            Shoulder,
            OtherShoulder,
        ],
        // Estes ficam no ombro esquerdo, seja de que mão forem.
        Gear::Bow | Gear::Shield => {
            return [
                OtherShoulder,
                Back,
                Shoulder,
                OtherHip,
                Hip,
                OtherChest,
                Chest,
            ];
        }
    };
    if right { all } else { all.map(mirrored) }
}

fn mirrored(place: Place) -> Place {
    use Place::*;
    match place {
        Shoulder => OtherShoulder,
        OtherShoulder => Shoulder,
        Hip => OtherHip,
        OtherHip => Hip,
        Chest => OtherChest,
        OtherChest => Chest,
        same => same,
    }
}

/// Onde uma coisa está agora, e até onde a mão a alcança.
pub type Spot = (Pose, f32);

/// O que se sabe nesta leitura. Mãos: esquerda e direita, todas no mesmo espaço dos lugares.
#[derive(Debug, Clone, Copy, Default)]
pub struct Seen {
    pub places: [[Option<Spot>; EACH]; 2],
    /// A arma de cada mão que o jogo tem empunhada.
    pub now: [usize; 2],
    /// Cada mão, e quanto o lateral está apertado. `None` = o headset não a vê.
    pub hands: [Option<(Vec3, f32)>; 2],
    /// `None` = não há o que beber.
    pub flask: Option<Spot>,
    pub mouth: Vec3,
    /// O jogo mexe no corpo sozinho: nada se pega nem se guarda.
    pub acting: bool,
    /// A arma fica na mão até ser levada ao lugar dela. Sem isto, abrir a mão a guarda.
    pub keep: bool,
}

#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Did {
    /// Empunhar esta arma.
    pub take: [Option<usize>; 2],
    /// A arma da mão está guardada no lugar dela.
    pub stowed: [bool; 2],
    /// Este aperto é daqui, e o jogo não o vê.
    pub mute: [bool; 2],
    /// A mão que segura o frasco.
    pub flask: Option<usize>,
    /// Beber agora: uma vez a cada frasco levado à boca.
    pub drink: bool,
    pub pulse: [f32; 2],
}

const CLOSE: f32 = 0.6;
const OPEN: f32 = 0.4;
/// Da mão com o frasco à boca.
const SIP: f32 = 0.15;
/// O que se sente ao pegar, guardar e beber.
const CLICK: f32 = 0.5;

#[derive(Debug, Clone, Copy, Default)]
struct Side {
    closed: bool,
    /// Fechada num lugar do corpo, e ainda não aberta.
    shut: bool,
    at: Option<usize>,
    stowed: bool,
    /// A arma que estava na mão na última leitura.
    had: Option<usize>,
    /// A que a pessoa pegou e o jogo ainda não trouxe.
    coming: Option<usize>,
    feel: Feel,
    let_go: LetGo,
}

#[derive(Debug, Clone, Copy, Default)]
pub struct Belt {
    sides: [Side; 2],
    flask: Option<usize>,
    sipped: bool,
}

impl Belt {
    /// A pessoa pediu a arma de outro jeito, como por um botão.
    pub fn draw(&mut self, hand: usize) {
        self.sides[hand].stowed = false;
    }

    pub fn is_stowed(&self, hand: usize) -> bool {
        self.sides[hand].stowed
    }

    pub fn step(&mut self, now: Instant, seen: &Seen) -> Did {
        let mut did = Did::default();
        for hand in 0..2 {
            let other_has_flask = self.flask == Some(1 - hand);
            let s = &mut self.sides[hand];
            let current = seen.now[hand];
            // Trocada pelo jogo ou por um botão: a nova vem para a mão.
            if s.had.replace(current).is_some_and(|had| had != current)
                && s.coming.take() != Some(current)
            {
                s.stowed = false;
            }
            let Some((at, squeeze)) = seen.hands[hand] else {
                (s.at, s.shut, s.closed) = (None, false, false);
                if self.flask == Some(hand) {
                    self.flask = None;
                }
                did.stowed[hand] = s.stowed;
                continue;
            };
            let was = s.closed;
            s.closed = squeeze > if was { OPEN } else { CLOSE };
            s.shut &= s.closed;
            if self.flask == Some(hand) && !s.closed {
                self.flask = None;
            }
            let mut spots = [None; EACH + 1];
            if !seen.acting {
                spots[..EACH].copy_from_slice(&seen.places[hand]);
                spots[EACH] = seen.flask.filter(|_| !other_has_flask);
            }
            s.at = reached(at, &spots, s.at);
            did.pulse[hand] = s.feel.step(now, s.at.map(|i| (i, true)));
            // Quem chega já fechada não pega nada.
            if let Some(i) = s.at.filter(|_| s.closed && !was) {
                s.shut = true;
                did.pulse[hand] = CLICK;
                if i == EACH {
                    (self.flask, self.sipped) = (Some(hand), false);
                } else if i == current {
                    s.stowed = !s.stowed;
                } else {
                    (s.stowed, s.coming) = (false, Some(i));
                    did.take[hand] = Some(i);
                }
            }
            let drew = s.shut && !was && !s.stowed;
            if drew && self.flask != Some(hand) {
                s.let_go.drew(now);
            }
            let armed = !s.stowed && seen.places[hand][current].is_some();
            let closed = Some(s.closed);
            if !seen.acting && s.let_go.step(now, seen.keep, armed, closed) {
                s.stowed = true;
                did.pulse[hand] = CLICK;
            }
            if self.flask == Some(hand)
                && !self.sipped
                && !seen.acting
                && at.distance(seen.mouth) < SIP
            {
                self.sipped = true;
                did.drink = true;
                did.pulse[hand] = CLICK;
            }
            did.mute[hand] = s.shut;
            did.stowed[hand] = s.stowed;
        }
        did.flask = self.flask;
        did
    }
}

#[cfg(test)]
mod tests {
    use mb_vr::math::Quat;

    use super::*;

    #[test]
    fn six_weapons_always_have_a_place_each() {
        let kinds = [
            None,
            Some(Gear::Blade),
            Some(Gear::Dagger),
            Some(Gear::Long),
            Some(Gear::Bow),
            Some(Gear::Shield),
            Some(Gear::Charm),
        ];
        for n in 0..kinds.len().pow(6) {
            let pick = |i: usize| kinds[n / kinds.len().pow(i as u32) % kinds.len()];
            let hands = [[pick(0), pick(1), pick(2)], [pick(3), pick(4), pick(5)]];
            let places = lay(hands);
            let mut all: Vec<Place> = places.iter().flatten().flatten().copied().collect();
            let count = all.len();
            all.sort_by_key(|p| p.index());
            all.dedup();
            assert_eq!(all.len(), count, "{hands:?} {places:?}");
            assert_eq!(count, hands.iter().flatten().flatten().count());
            assert!(!all.contains(&Place::Belly));
        }
    }

    #[test]
    fn the_usual_sets_look_as_people_wear_them() {
        use Gear::*;
        use Place::*;
        let knight = lay([[Some(Shield), None, None], [Some(Blade), None, None]]);
        assert_eq!(
            (knight[0][0], knight[1][0]),
            (Some(OtherShoulder), Some(OtherHip))
        );
        let mage = lay([
            [Some(Shield), None, None],
            [Some(Long), Some(Blade), Some(Charm)],
        ]);
        assert_eq!(mage[1], [Some(Shoulder), Some(OtherHip), Some(Hip)]);
        assert_eq!(mage[0][0], Some(OtherShoulder));
        // O cajado na esquerda fica no ombro dela.
        assert_eq!(
            lay([[Some(Long), None, None], [None; 3]])[0][0],
            Some(OtherShoulder)
        );
    }

    const HIP: Vec3 = Vec3::new(-0.2, -0.6, 0.0);
    const BACK: Vec3 = Vec3::new(0.2, -0.1, 0.2);
    const BELLY: Vec3 = Vec3::new(0.0, -0.55, -0.17);
    const MOUTH: Vec3 = Vec3::new(0.0, -0.08, -0.1);
    const FAR: Vec3 = Vec3::new(0.2, -0.3, -0.5);

    struct Try {
        belt: Belt,
        start: Instant,
        ms: u64,
        seen: Seen,
    }

    impl Try {
        fn new() -> Self {
            let at = |p| Some((Pose::new(p, Quat::IDENTITY), 0.12));
            Self {
                belt: Belt::default(),
                start: Instant::now(),
                ms: 0,
                seen: Seen {
                    places: [[None; 3], [at(HIP), at(BACK), None]],
                    flask: at(BELLY),
                    mouth: MOUTH,
                    keep: true,
                    ..Seen::default()
                },
            }
        }

        fn right(&mut self, at: Vec3, squeeze: f32) -> Did {
            self.ms += 11;
            self.seen.hands[1] = Some((at, squeeze));
            let now = self.start + std::time::Duration::from_millis(self.ms);
            self.belt.step(now, &self.seen)
        }
    }

    #[test]
    fn closing_the_hand_at_its_place_stows_and_draws_again() {
        let mut t = Try::new();
        assert!(!t.right(FAR, 0.0).stowed[1]);
        t.right(HIP, 0.0);
        let did = t.right(HIP, 1.0);
        assert!(did.stowed[1] && did.mute[1] && did.take[1].is_none());
        // Abrir a mão longe não muda nada, e o aperto só volta ao jogo depois de ela abrir.
        assert!(t.right(FAR, 1.0).mute[1]);
        let did = t.right(FAR, 0.0);
        assert!(did.stowed[1] && !did.mute[1]);
        t.right(HIP, 0.0);
        assert!(!t.right(HIP, 1.0).stowed[1]);
    }

    #[test]
    fn letting_go_or_passing_by_never_loses_the_weapon() {
        let mut t = Try::new();
        for (at, squeeze) in [(FAR, 1.0), (HIP, 1.0), (BACK, 1.0), (FAR, 0.0), (HIP, 0.0)] {
            let did = t.right(at, squeeze);
            assert!(!did.stowed[1] && did.take[1].is_none() && !did.mute[1]);
        }
    }

    #[test]
    fn without_keep_an_open_hand_stows() {
        let mut t = Try::new();
        t.seen.keep = false;
        // O jogo começa com a arma na mão, e a mão está aberta.
        assert!((0..30).any(|_| t.right(FAR, 0.0).stowed[1]));
        t.right(HIP, 0.0);
        assert!(!t.right(HIP, 1.0).stowed[1]);
        t.right(FAR, 1.0);
        assert!(!t.right(FAR, 0.0).stowed[1], "um dedo que escorrega");
        assert!((0..30).any(|_| t.right(FAR, 0.0).stowed[1]));
        t.right(HIP, 0.0);
        assert!(!t.right(HIP, 1.0).stowed[1]);
        (0..30).for_each(|_| assert!(!t.right(FAR, 1.0).stowed[1]));
        assert!((0..30).any(|_| t.right(FAR, 0.0).stowed[1]));
    }

    #[test]
    fn another_place_brings_the_other_weapon_once() {
        let mut t = Try::new();
        t.right(HIP, 0.0);
        assert!(t.right(HIP, 1.0).stowed[1]);
        t.right(BACK, 0.0);
        let did = t.right(BACK, 1.0);
        assert_eq!((did.take[1], did.stowed[1]), (Some(1), false));
        assert_eq!(t.right(BACK, 1.0).take[1], None);
        t.seen.now[1] = 1;
        assert!(!t.right(FAR, 0.0).stowed[1]);
    }

    #[test]
    fn a_swap_by_button_brings_the_weapon_to_the_hand() {
        let mut t = Try::new();
        t.right(HIP, 0.0);
        assert!(t.right(HIP, 1.0).stowed[1]);
        t.seen.now[1] = 1;
        assert!(!t.right(FAR, 0.0).stowed[1]);
    }

    #[test]
    fn the_flask_is_drunk_once_at_the_mouth_and_goes_back_when_let_go() {
        let mut t = Try::new();
        t.right(BELLY, 0.0);
        let did = t.right(BELLY, 1.0);
        assert!(did.flask == Some(1) && !did.drink && did.mute[1]);
        assert!(t.right(MOUTH, 1.0).drink);
        assert!(!t.right(MOUTH, 1.0).drink);
        assert_eq!(t.right(FAR, 0.0).flask, None);
        // Só a mão na boca, sem o frasco, não bebe.
        assert!(!t.right(MOUTH, 1.0).drink);
    }

    #[test]
    fn nothing_is_taken_while_the_game_moves_the_body() {
        let mut t = Try::new();
        t.seen.acting = true;
        t.right(HIP, 0.0);
        let did = t.right(HIP, 1.0);
        assert!(!did.stowed[1] && !did.mute[1]);
    }
}
