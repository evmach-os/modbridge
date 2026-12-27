//! Achar uma biblioteca já carregada pelo jogo e enganchar funções dela.

use std::ffi::CStr;
use std::ptr;
use std::sync::atomic::{AtomicUsize, Ordering::*};
use std::time::Duration;

use mb_loader::hooks::{HookError, InlineHook};
use windows_sys::Win32::Foundation::HMODULE;
use windows_sys::Win32::System::LibraryLoader::{
    GET_MODULE_HANDLE_EX_FLAG_PIN, GetModuleHandleExW, GetProcAddress,
};

/// Por que não há gancho.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Missing {
    Absent,
    /// Está no jogo, mas ele não a carregou. Pode mudar com o jogo aberto.
    Idle,
    /// Pode mudar com o jogo aberto.
    Reason(String),
    /// O gancho não pôde ser feito: não adianta repetir.
    Refused(String),
}

/// Função original de um desvio, pelo trampolim.
pub struct Original(AtomicUsize);

impl Original {
    pub const fn new() -> Self {
        Self(AtomicUsize::new(0))
    }

    #[cfg(test)]
    pub fn put(&self, function: usize) {
        self.0.store(function, Release);
    }

    /// # Safety
    /// `F` é o tipo da função enganchada, e [`install`] já preencheu o valor (sempre, dentro do desvio).
    pub unsafe fn get<F: Copy>(&self) -> F {
        const { assert!(size_of::<F>() == size_of::<usize>()) };
        // SAFETY: mesmo tamanho; o resto é garantido por quem chama.
        unsafe { std::mem::transmute_copy::<usize, F>(&self.0.load(Acquire)) }
    }
}

pub struct Module(HMODULE);

/// O módulo, se o jogo já o carregou. Nunca carrega nada.
///
/// Fica preso no processo: um gancho numa DLL descarregada derrubaria o jogo.
pub fn loaded(name: &str) -> Result<Module, Missing> {
    let wide: Vec<u16> = name.encode_utf16().chain([0]).collect();
    let mut module = ptr::null_mut();
    // SAFETY: nome terminado em zero e saída válida.
    let ok =
        unsafe { GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_PIN, wide.as_ptr(), &mut module) };
    if ok == 0 || module.is_null() {
        Err(Missing::Absent)
    } else {
        Ok(Module(module))
    }
}

impl Module {
    pub fn function(&self, name: &CStr) -> Result<usize, Missing> {
        // SAFETY: módulo preso no processo e nome terminado em zero.
        unsafe { GetProcAddress(self.0, name.as_ptr().cast()) }
            .map(|f| f as usize)
            .ok_or_else(|| {
                Missing::Reason(format!(
                    "versão da biblioteca sem {}",
                    name.to_string_lossy()
                ))
            })
    }
}

/// Engancha uma função, tentando de novo enquanto alguma thread estiver no começo dela.
///
/// # Safety
/// `target` é uma função de um módulo preso no processo, e `detour` tem a mesma assinatura.
pub unsafe fn install(
    target: usize,
    detour: usize,
    original: &Original,
) -> Result<InlineHook, Missing> {
    const TRIES: u32 = 100;
    let refused = |e: HookError| Missing::Refused(e.to_string());
    // SAFETY: garantido por quem chama.
    let mut hook = unsafe { InlineHook::new(target, detour) }.map_err(refused)?;
    original.0.store(hook.trampoline(), Release);
    let mut tries = 0;
    loop {
        // SAFETY: o desvio já consegue ler o trampolim.
        match unsafe { hook.install() } {
            Ok(()) => return Ok(hook),
            Err(HookError::Busy(_)) if tries < TRIES => {
                tries += 1;
                std::thread::sleep(Duration::from_millis(2));
            }
            Err(e @ HookError::Busy(_)) => return Err(Missing::Reason(e.to_string())),
            Err(e) => return Err(refused(e)),
        }
    }
}
