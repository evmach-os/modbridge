//! O Reflex do mod (`mb-reflex`) no lugar do do Cyberpunk. O jogo chama o dele no começo de cada quadro: é ali que o nosso espera.

use std::sync::atomic::{AtomicBool, Ordering::*};
use std::sync::{Mutex, PoisonError};

use mb_framegen::reflex;
use mb_reflex::service::{self, Place};
use mb_vr_d3d12::config::Reflex;

static IN_VR: AtomicBool = AtomicBool::new(false);
static CHOICE: Mutex<Reflex> = Mutex::new(Reflex::On);

/// O que o arquivo pede.
pub fn configure(choice: Reflex) {
    *CHOICE.lock().unwrap_or_else(PoisonError::into_inner) = choice;
    follow();
}

/// O VR ligou ou desligou. Fora dele, vale o do jogo.
pub fn in_vr(on: bool) {
    IN_VR.store(on, Release);
    follow();
}

fn follow() {
    // Presa até o fim: as duas trocas são uma só.
    let choice = CHOICE.lock().unwrap_or_else(PoisonError::into_inner);
    match choice.ours().filter(|_| IN_VR.load(Acquire)) {
        Some(mode) => {
            service::choose(Some((mode, Place::Game)));
            reflex::replace(Some(|| {
                service::begin();
            }));
        }
        None => {
            // O nosso sai do driver antes de o do jogo voltar.
            service::choose(None);
            reflex::replace(None);
        }
    }
}
