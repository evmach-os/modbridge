//! A sobreposição da Steam (Shift+Tab) neste jogo. Ela desenha na imagem do jogo: aberta, nada nosso pode ficar por cima, e o teclado é dela.

use windows::Win32::Foundation::HMODULE;
use windows::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress};
use windows::core::{s, w};

fn module() -> Option<HMODULE> {
    let name = if cfg!(target_pointer_width = "64") {
        w!("GameOverlayRenderer64.dll")
    } else {
        w!("GameOverlayRenderer.dll")
    };
    // SAFETY: texto fixo terminado em zero.
    unsafe { GetModuleHandleW(name) }.ok()
}

/// A Steam pôs a sobreposição neste jogo? Ela só responde ao atalho se vir os quadros dele.
pub fn here() -> bool {
    module().is_some()
}

/// Ela está aberta?
pub fn open() -> bool {
    type Using = unsafe extern "C" fn() -> bool;
    #[cfg(debug_assertions)]
    if PRETEND.load(std::sync::atomic::Ordering::Relaxed) {
        return true;
    }
    let Some(module) = module() else {
        return false;
    };
    let asks = [
        s!("SteamOverlayIsUsingKeyboard"),
        s!("SteamOverlayIsUsingMouse"),
    ];
    // SAFETY: funções públicas da DLL, sem argumentos; ela não sai do processo.
    asks.into_iter().any(|ask| unsafe {
        GetProcAddress(module, ask).is_some_and(|f| {
            std::mem::transmute::<unsafe extern "system" fn() -> isize, Using>(f)()
        })
    })
}

/// Só para testes: vale como aberta.
#[cfg(debug_assertions)]
pub static PRETEND: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);
