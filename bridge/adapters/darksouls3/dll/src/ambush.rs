//! As emboscadas do mapa: o inimigo ajoelhado, deitado ou escondido que só acorda quando a pessoa chega perto. Quem o acorda é um roteiro do
//! jogo, que procura a pessoa pelo número dela; aqui, nesses roteiros e só neles, um amigo vale como a pessoa.
//!
//! Os outros roteiros (chefes, névoas, elevadores, conversas) continuam olhando só para a pessoa: um amigo não começa nada sozinho no
//! mundo dela por andar numa área.

use std::cell::{Cell, RefCell};
use std::ops::RangeInclusive;
use std::sync::Once;
use std::sync::atomic::{AtomicUsize, Ordering::*};
use std::time::{Duration, Instant};

use mb_loader::memory::{Memory, ProcessMemory, f32_at, module_base, peek, poke, u32_at, u64_at};

use crate::awake::hook;
use crate::{objects, spent, world};

/// Onde o jogo avalia um roteiro a cada quadro, e o número do roteiro.
const RUN: u64 = 0x45_68F0;
const RUN_CODE: [u8; 16] = [
    0x48, 0x89, 0x54, 0x24, 0x10, 0x53, 0x55, 0x48, 0x83, 0xEC, 0x68, 0x8B, 0x41, 0x28, 0x48, 0x8B,
];
const SCRIPT: u64 = 0x28;
/// Os roteiros comuns de emboscada, iguais em todos os mapas.
const AMBUSHES: RangeInclusive<u32> = 20_005_100..=20_005_299;

/// A função por onde todo roteiro acha um personagem pelo número: ela o mostra a quem confere a condição.
const VISIT: u64 = 0x52_E380;
const VISIT_CODE: [u8; 16] = [
    0x44, 0x8B, 0xCA, 0xB8, 0xAD, 0x8B, 0xDB, 0x68, 0xF7, 0xEA, 0xC1, 0xFA, 0x0C, 0x8B, 0xC2, 0xC1,
];
const PERSON: u32 = 10_000;
/// Na pessoa: a ficha dela para os roteiros. Só tem a tabela, o número e, aqui, de quem é. Um personagem criado a pedido não tem uma.
const CARD: u64 = 0x2090;
const CARD_OWNER: usize = 2;

/// Quem confere "está a tantos metros de": a tabela, se vale ao contrário, o centro e quantos achou.
const NEAR: u64 = 0x27A_39B8;
const NEAR_NOT: usize = 0x0C;
const NEAR_CENTER: usize = 0x10;
const NEAR_FOUND: usize = 0x20;
/// O centro é a pessoa se está a menos disto dela.
const SAME_M: f32 = 1.0;

type Run = unsafe extern "system" fn(usize, usize, usize, usize) -> usize;
type Visit = unsafe extern "system" fn(usize, u32, usize);
type Check = unsafe extern "system" fn(usize, *const [u64; 4]);

static RUN_ORIGINAL: AtomicUsize = AtomicUsize::new(0);
static VISIT_ORIGINAL: AtomicUsize = AtomicUsize::new(0);

thread_local! {
    /// O roteiro avaliado agora é uma emboscada.
    static AMBUSH: Cell<bool> = const { Cell::new(false) };
    /// Quem está no mundo, e quando foi lido: uma vez por quadro. São uns cem roteiros seguidos, e cada um procura muitos personagens.
    static ABOUT: RefCell<Option<(Instant, Option<About>)>> = const { RefCell::new(None) };
}

/// Menos que um quadro, e mais do que os roteiros de um quadro levam.
const SAME_FRAME: Duration = Duration::from_millis(4);

struct About {
    person: [f32; 3],
    friends: Vec<Friend>,
}

struct Friend {
    /// A ficha da pessoa, com ele no lugar dela.
    card: Option<[u64; 4]>,
    at: Option<[f32; 3]>,
}

fn about<M: Memory>(m: &M, all: u64) -> Option<About> {
    let friends = world::friends(m, all);
    let me = m.ptr(all + world::WORLD_PLAYER)?;
    Some(About {
        person: world::where_is(m, me)?,
        friends: (friends.into_iter())
            .map(|f| Friend {
                card: card(m, me, f),
                at: world::where_is(m, f),
            })
            .collect(),
    })
}

unsafe extern "system" fn run(script: usize, b: usize, c: usize, d: usize) -> usize {
    let time = spent::SCRIPTS.start();
    let mut before = AMBUSH.get();
    if !spent::still() {
        // SAFETY: o jogo vai avaliar este roteiro agora, e começa lendo este mesmo número.
        let which = unsafe { peek::<u32>(script as u64 + SCRIPT) };
        // SAFETY: como acima.
        unsafe { crate::beaten::before(script, which) };
        let ambush = AMBUSHES.contains(&which);
        before = AMBUSH.replace(ambush);
    }
    drop(time);
    // SAFETY: gravado antes de o gancho existir; os argumentos são os do jogo.
    let r =
        unsafe { std::mem::transmute::<usize, Run>(RUN_ORIGINAL.load(Acquire))(script, b, c, d) };
    AMBUSH.set(before);
    r
}

/// A ficha da pessoa, com o amigo no lugar dela.
fn card<M: Memory>(m: &M, me: u64, friend: u64) -> Option<[u64; 4]> {
    let from = m.ptr(me + CARD)?;
    let mut card = [0; 4];
    for (i, v) in card.iter_mut().enumerate() {
        *v = u64::from_le_bytes(m.array(from + i as u64 * 8)?);
    }
    if card[CARD_OWNER] != me {
        return None;
    }
    card[CARD_OWNER] = friend;
    Some(card)
}

/// O começo de uma conferência.
const CHECK: usize = 0x24;

/// Esta conferência mede a distância até a pessoa, e ainda não achou ninguém.
fn waits_for_person(check: &[u8; CHECK], near: u64, person: [f32; 3]) -> bool {
    let center: [f32; 3] =
        std::array::from_fn(|i| f32_at(check, NEAR_CENTER + i * 4).unwrap_or(f32::NAN));
    u64_at(check, 0) == Some(near)
        && check[NEAR_NOT] == 0
        && u32_at(check, NEAR_FOUND) == Some(0)
        && world::distance(center, person) <= SAME_M
}

unsafe extern "system" fn visit(people: usize, number: u32, check: usize) {
    // SAFETY: gravado antes de o gancho existir; os argumentos são os do jogo.
    let original = unsafe { std::mem::transmute::<usize, Visit>(VISIT_ORIGINAL.load(Acquire)) };
    // SAFETY: a mesma chamada que o jogo fez.
    unsafe { original(people, number, check) };
    if !AMBUSH.get() {
        return;
    }
    let _time = spent::AMBUSHES.start();
    let near = module_base() + NEAR;
    // SAFETY: o jogo acabou de usar esta conferência, que começa pela tabela dela.
    if number != PERSON && unsafe { peek::<u64>(check as u64) } != near {
        return;
    }
    let m = &ProcessMemory;
    // Fora do lugar enquanto se usa: a conferência é código do jogo e pode voltar aqui.
    let known = ABOUT.take().filter(|(then, _)| then.elapsed() < SAME_FRAME);
    let known = known.unwrap_or_else(|| {
        let all = objects::get(objects::WORLD).and_then(|w| about(m, w));
        (Instant::now(), all)
    });
    if let Some(about) = &known.1 {
        // SAFETY: a mesma chamada que o jogo fez.
        unsafe { show(original, about, near, people, number, check) };
    }
    ABOUT.set(Some(known));
}

/// Mostra os amigos a quem procura a pessoa.
///
/// # Safety
/// Só dentro de [`visit`], com o que o jogo passou a ela.
unsafe fn show(
    original: Visit,
    about: &About,
    near: u64,
    people: usize,
    number: u32,
    check: usize,
) {
    if number == PERSON {
        for card in about.friends.iter().filter_map(|f| f.card.as_ref()) {
            // SAFETY: é assim que o jogo mostra a pessoa a quem confere, e ele acabou de fazer isso com esta conferência; a ficha é igual à
            // dela, só com outro dono, e vale até voltar.
            unsafe {
                let look = peek::<usize>(peek::<u64>(check as u64));
                std::mem::transmute::<usize, Check>(look)(check, card);
            }
        }
        return;
    }
    let center = check as u64 + NEAR_CENTER as u64;
    for at in about.friends.iter().filter_map(|f| f.at) {
        // SAFETY: quem chama já viu que é uma conferência de distância, e o jogo acabou de usá-la.
        let now = unsafe { peek::<[u8; CHECK]>(check as u64) };
        if !waits_for_person(&now, near, about.person) {
            return;
        }
        // SAFETY: o centro é um campo dela, que o jogo mesmo grava; ele volta ao que era.
        unsafe {
            poke(center, at);
            original(people, number, check);
            poke(center, about.person);
        }
    }
}

/// Uma vez; sem amigos no mundo, não muda nada.
pub fn start() {
    static ONCE: Once = Once::new();
    ONCE.call_once(|| {
        let base = module_base();
        hook(base + RUN, RUN_CODE, run as Run as usize, &RUN_ORIGINAL);
        hook(
            base + VISIT,
            VISIT_CODE,
            visit as Visit as usize,
            &VISIT_ORIGINAL,
        );
    });
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::fake::{BASE, Fake};

    #[test]
    fn a_friend_counts_only_where_the_person_would() {
        let (near, me) = (BASE + 0x800, [10.0f32, 0.0, 5.0]);
        let mut check = [0u8; CHECK];
        check[..8].copy_from_slice(&near.to_le_bytes());
        assert!(!waits_for_person(&check, near, me)); // o centro é outra coisa
        for (i, v) in me.iter().enumerate() {
            check[NEAR_CENTER + i * 4..][..4].copy_from_slice(&v.to_le_bytes());
        }
        assert!(waits_for_person(&check, near, me));
        check[NEAR_NOT] = 1;
        assert!(!waits_for_person(&check, near, me)); // "ninguém por perto": o amigo não muda
        check[NEAR_NOT] = 0;
        check[NEAR_FOUND] = 1;
        assert!(!waits_for_person(&check, near, me)); // a pessoa já basta
    }

    #[test]
    fn the_card_of_a_friend_is_the_one_of_the_person() {
        let m = Fake::new(0x4000);
        let (me, friend, at) = (BASE + 0x100, BASE + 0x3000, BASE + 0x2800);
        assert_eq!(card(&m, me, friend), None);
        m.pointer(me + CARD, at);
        m.pointer(at, 7);
        assert_eq!(card(&m, me, friend), None); // não é a ficha dela
        m.pointer(at + 16, me);
        assert_eq!(card(&m, me, friend), Some([7, 0, friend, 0]));
    }

    #[test]
    fn bosses_and_doors_are_not_ambushes() {
        assert!(AMBUSHES.contains(&20_005_210));
        assert!(!AMBUSHES.contains(&20_005_800) && !AMBUSHES.contains(&14_005_800));
    }
}
