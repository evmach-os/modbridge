//! Cor, câmera, profundidade e vetores da imagem que o jogo está mostrando têm de ser do mesmo quadro. O HUD é uma camada à
//! parte: a falta dele só é contada (ver `hud_layer`).

use std::sync::atomic::{AtomicU32, AtomicUsize, Ordering::*};

use mb_vr::head::FOLLOWING;

use crate::{buffers, hud_layer};

/// Até aqui é um número; acima, o endereço de um quadro que não o disse (ver `mb_framegen::number_of`).
const NUMBERS: usize = u32::MAX as usize + 1;
/// As primeiras `WORLD` recusam a imagem.
const PARTS: [&str; 5] = ["ordem", "câmera", "profundidade", "vetores", "HUD"];
const WORLD: usize = 4;

static LAST: AtomicUsize = AtomicUsize::new(0);
static MISSING: [AtomicU32; PARTS.len()] = [const { AtomicU32::new(0) }; PARTS.len()];

/// O aviso de "vou mostrar" pode chegar atrasado ou adiantado: aí o número repete ou pula.
fn in_order(last: usize, number: usize) -> bool {
    number != 0 && (number > NUMBERS || last == 0 || number == last + 1)
}

fn is_whole(parts: [bool; PARTS.len()]) -> bool {
    parts[..WORLD].iter().all(|part| *part)
}

/// Roda no `Present`: sem espera.
pub fn whole() -> bool {
    #[cfg(debug_assertions)]
    stall("mostrar");
    let number = mb_framegen::presenting_frame().unwrap_or(0);
    let last = LAST.swap(number, Relaxed);
    if FOLLOWING.stopped() {
        return true;
    }
    let camera = mb_framegen::presenting_camera()
        .is_some_and(|c| mb_cyberpunk_camera::read_of(c.forward, c.up).is_some());
    let [depth, motion] = buffers::has(number);
    let parts = [
        in_order(last, number),
        camera,
        depth,
        motion,
        hud_layer::has(number),
    ];
    for (part, count) in parts.iter().zip(&MISSING) {
        count.fetch_add((!part).into(), Relaxed);
    }
    is_whole(parts)
}

/// Só para testes: quantas vezes faltou cada parte.
#[cfg(debug_assertions)]
pub fn summary() -> String {
    use std::fmt::Write;
    let mut text = String::from("partes de outro quadro:");
    for (name, count) in PARTS.iter().zip(&MISSING) {
        let _ = write!(text, " {name} {}", count.load(Relaxed));
    }
    text
}

/// Só para testes: a próxima passagem por `place` demora `ms`.
#[cfg(debug_assertions)]
static STALL: std::sync::Mutex<(String, u64)> = std::sync::Mutex::new((String::new(), 0));

#[cfg(debug_assertions)]
pub fn set_stall(place: &str, ms: u64) {
    *STALL.lock().unwrap_or_else(|e| e.into_inner()) = (place.into(), ms.min(1500));
}

#[cfg(debug_assertions)]
pub fn stall(place: &str) {
    let ms = {
        let mut wanted = STALL.lock().unwrap_or_else(|e| e.into_inner());
        if wanted.0 != place {
            return;
        }
        std::mem::take(&mut *wanted).1
    };
    std::thread::sleep(std::time::Duration::from_millis(ms));
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn so_o_mundo_recusa_a_imagem() {
        assert!(is_whole([true; 5]) && is_whole([true, true, true, true, false]));
        for part in 0..WORLD {
            let mut parts = [true; 5];
            parts[part] = false;
            assert!(!is_whole(parts), "{}", PARTS[part]);
        }
    }

    #[test]
    fn o_numero_nao_repete_nem_pula() {
        assert!(in_order(0, 7) && in_order(7, 8));
        assert!(!in_order(7, 7) && !in_order(7, 9) && !in_order(7, 6) && !in_order(7, 0));
        // Só o endereço: não há ordem a conferir.
        assert!(in_order(0x7ff0_0000_0010, 0x7ff0_0000_0010));
    }
}
