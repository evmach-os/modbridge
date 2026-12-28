//! Os ossos do personagem em primeira pessoa, achados pelos nomes.
//!
//! Braços, dedos, coluna e pernas têm os nomes que a maioria dos jogos usa (`LeftForeArm`, `RightHandIndex1`, `Spine2`). Um
//! jogo com outros nomes os troca por estes antes de procurar. O corpo olha para +Y, com +Z para cima.

use crate::limb::Arm;

/// Um nome de osso como número (FNV-1a de 64 bits).
pub const fn name(text: &str) -> u64 {
    let bytes = text.as_bytes();
    let mut hash = 0xCBF2_9CE4_8422_2325u64;
    let mut i = 0;
    while i < bytes.len() {
        hash = (hash ^ bytes[i] as u64).wrapping_mul(0x100_0000_01B3);
        i += 1;
    }
    hash
}

pub(crate) const FINGERS: usize = 20;
/// Todos os ossos que [`crate::arm::follow`] pode mudar cabem aqui.
pub const TOUCHED: usize = 6 + 2 + 2 * FINGERS;

/// Onde estão, num esqueleto, os ossos que usamos.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Skeleton {
    pub count: usize,
    pub camera: usize,
    /// Esquerdo e direito.
    pub arms: [Arm; 2],
    /// Os mesmos dedos em cada mão. Vazio se algum faltar.
    pub(crate) fingers: Option<[[usize; FINGERS]; 2]>,
    /// Onde a arma e o que a outra mão segura ficam presos: esquerda e direita.
    pub(crate) held: Option<[usize; 2]>,
}

pub(crate) const ARMS: [[u64; 3]; 2] = [
    [name("LeftArm"), name("LeftForeArm"), name("LeftHand")],
    [name("RightArm"), name("RightForeArm"), name("RightHand")],
];

macro_rules! hand {
    ($side:literal) => {
        [
            name(concat!($side, "InHandThumb")),
            name(concat!($side, "HandThumb1")),
            name(concat!($side, "HandThumb2")),
            name(concat!($side, "InHandIndex")),
            name(concat!($side, "HandIndex1")),
            name(concat!($side, "HandIndex2")),
            name(concat!($side, "HandIndex3")),
            name(concat!($side, "InHandMiddle")),
            name(concat!($side, "HandMiddle1")),
            name(concat!($side, "HandMiddle2")),
            name(concat!($side, "HandMiddle3")),
            name(concat!($side, "InHandRing")),
            name(concat!($side, "HandRing1")),
            name(concat!($side, "HandRing2")),
            name(concat!($side, "HandRing3")),
            name(concat!($side, "InHandPinky")),
            name(concat!($side, "HandPinky1")),
            name(concat!($side, "HandPinky2")),
            name(concat!($side, "HandPinky3")),
            name(concat!($side, "Hand")),
        ]
    };
}
/// O último é a própria mão: preenche o lugar e nunca é espelhado como dedo.
pub(crate) const HANDS: [[u64; FINGERS]; 2] = [hand!("Left"), hand!("Right")];

/// Os ossos que cada jogo chama do seu jeito.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Own {
    /// Onde a câmera em primeira pessoa fica presa.
    pub camera: u64,
    /// Onde fica preso o que cada mão segura: esquerda e direita. O cano da arma é o +Y dele, e o topo, o +Z.
    pub held: [u64; 2],
}

impl Skeleton {
    /// O esqueleto do jogador em primeira pessoa: só ele tem o osso da câmera e os dois braços inteiros.
    pub fn find(names: &[u64], parents: &[i16], own: &Own) -> Option<Self> {
        let at = |name: u64| names.iter().position(|n| *n == name);
        let parent = |i: usize| usize::try_from(*parents.get(i)?).ok();
        let mut arms = [[0; 3]; 2];
        for (arm, names) in arms.iter_mut().zip(ARMS) {
            let [upper, fore, hand] = [at(names[0])?, at(names[1])?, at(names[2])?];
            if parent(fore)? != upper || parent(hand)? != fore {
                return None;
            }
            *arm = [upper, fore, hand];
        }
        let mut fingers = [[0; FINGERS]; 2];
        let mut all = true;
        for (to, name) in fingers.iter_mut().flatten().zip(HANDS.iter().flatten()) {
            match at(*name) {
                Some(i) => *to = i,
                None => all = false,
            }
        }
        let held = at(own.held[0]).zip(at(own.held[1])).map(|(l, r)| [l, r]);
        Some(Self {
            count: names.len(),
            camera: at(own.camera)?,
            arms,
            fingers: all.then_some(fingers),
            held,
        })
    }

    /// Os ossos dos dedos de cada mão: 3 do polegar e 4 de cada um dos outros.
    pub fn digits(&self) -> Option<[[usize; FINGERS]; 2]> {
        self.fingers
    }

    /// Dá para pôr a arma na mão esquerda?
    pub fn can_mirror(&self) -> bool {
        self.fingers.is_some() && self.held.is_some()
    }

    /// Os ossos que [`crate::arm::follow`] pode mudar.
    pub fn touched(&self) -> impl Iterator<Item = usize> {
        let arms = self.arms.into_iter().flatten();
        let fingers = self.fingers.into_iter().flatten().flatten();
        arms.chain(fingers).chain(self.held.into_iter().flatten())
    }
}
