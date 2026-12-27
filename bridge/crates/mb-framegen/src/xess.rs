//! Geração de quadros do XeSS (`libxess_fg.dll`).
//!
//! Aqui o jogo só chama `xefgSwapChainSetEnabled` quando a opção muda. Por isso há um segundo gancho, em
//! `xefgSwapChainSetPresentId`, que ele chama antes de cada `Present`: é ali que ligamos e desligamos. As duas funções
//! são seguras entre threads, segundo o guia da Intel.
//!
//! Só usa os nomes e as assinaturas públicas de `xefg_swapchain.h`; nada do cabeçalho foi copiado.

use std::sync::atomic::{AtomicUsize, Ordering::*};
use std::sync::{Mutex, MutexGuard, PoisonError};

use mb_loader::hooks::InlineHook;

use crate::library::{self, Missing, Original};
use crate::seen::{Problem, Seen, short};
use crate::{EPOCH, is_forced};

type SetEnabled = unsafe extern "C" fn(usize, u32) -> i32;
type SetPresentId = unsafe extern "C" fn(usize, u32) -> i32;
type Destroy = unsafe extern "C" fn(usize) -> i32;
type GetStatus = unsafe extern "C" fn(usize, *mut PresentStatus) -> i32;

#[repr(C)]
#[derive(Default)]
struct PresentStatus {
    presented: u32,
    result: i32,
    enabled: u32,
}

static SET_ENABLED: Original = Original::new();
static SET_PRESENT_ID: Original = Original::new();
static DESTROY: Original = Original::new();
/// Sem gancho: chamada só dentro do desvio de `SetPresentId`.
static GET_STATUS: AtomicUsize = AtomicUsize::new(0);
pub static SEEN: Seen = Seen::new();

/// O que se sabe de cada contexto do jogo (na prática, um).
#[derive(Clone, Copy)]
struct Context {
    /// Zero = posição livre.
    handle: usize,
    /// `None` até o jogo dizer, ou até a biblioteca informar que estava ligada.
    wants: Option<bool>,
    /// Desligado por nós.
    off: bool,
}

const FREE: Context = Context {
    handle: 0,
    wants: None,
    off: false,
};
/// A trava nunca fica presa durante uma chamada à biblioteca.
static CONTEXTS: Mutex<[Context; 4]> = Mutex::new([FREE; 4]);

fn contexts() -> MutexGuard<'static, [Context; 4]> {
    CONTEXTS.lock().unwrap_or_else(PoisonError::into_inner)
}

fn context(all: &mut [Context; 4], handle: usize) -> Option<&mut Context> {
    let at = all
        .iter()
        .position(|c| c.handle == handle)
        .or_else(|| all.iter().position(|c| c.handle == 0))?;
    let found = all.get_mut(at)?;
    found.handle = handle;
    Some(found)
}

pub fn install() -> Result<Vec<InlineHook>, Missing> {
    let module = library::loaded("libxess_fg.dll")?;
    GET_STATUS.store(
        module.function(c"xefgSwapChainGetLastPresentStatus")?,
        Release,
    );
    let destroyed = module.function(c"xefgSwapChainDestroy")?;
    let enabled = module.function(c"xefgSwapChainSetEnabled")?;
    let present = module.function(c"xefgSwapChainSetPresentId")?;
    // SAFETY: funções exportadas, com as assinaturas dos desvios. Se uma falhar, soltar as anteriores as remove.
    unsafe {
        Ok(vec![
            library::install(destroyed, destroy as *const () as usize, &DESTROY)?,
            library::install(enabled, set_enabled as *const () as usize, &SET_ENABLED)?,
            library::install(
                present,
                set_present_id as *const () as usize,
                &SET_PRESENT_ID,
            )?,
        ])
    }
}

// SAFETY: (dos três desvios) os argumentos são os do jogo e só rodam depois de `install`.

unsafe extern "C" fn destroy(handle: usize) -> i32 {
    // Antes de destruir: o mesmo endereço pode voltar num contexto novo.
    contexts()
        .iter_mut()
        .filter(|c| c.handle == handle)
        .for_each(|c| *c = FREE);
    unsafe { DESTROY.get::<Destroy>()(handle) }
}

unsafe extern "C" fn set_enabled(handle: usize, enable: u32) -> i32 {
    let epoch = EPOCH.load(Acquire);
    let forced = is_forced(epoch);
    let known = handle != 0
        && context(&mut contexts(), handle).is_some_and(|c| {
            c.wants = Some(enable != 0);
            c.off = forced;
            true
        });
    let value = if forced && known { 0 } else { enable };
    let result = unsafe { SET_ENABLED.get::<SetEnabled>()(handle, value) };
    if known {
        SEEN.record(epoch, enable != 0, refused(forced, result));
    }
    result
}

unsafe extern "C" fn set_present_id(handle: usize, id: u32) -> i32 {
    if handle != 0 {
        // SAFETY: o jogo está usando o contexto agora.
        unsafe { before_present(handle) };
    }
    unsafe { SET_PRESENT_ID.get::<SetPresentId>()(handle, id) }
}

/// Erros são negativos; avisos, positivos.
fn refused(ours: bool, result: i32) -> Option<Problem> {
    (ours && result < 0).then(|| Problem::Refused(short(result.into())))
}

/// # Safety
/// `handle` é um contexto vivo.
unsafe fn before_present(handle: usize) {
    let epoch = EPOCH.load(Acquire);
    let forced = is_forced(epoch);
    // SAFETY: `install` guardou a função, e o contexto está vivo.
    let running = forced && unsafe { is_running(handle) };
    let (wants, set) = {
        // Ocupada = o jogo está mudando a opção agora; fica para o próximo quadro.
        let Ok(mut all) = CONTEXTS.try_lock() else {
            return;
        };
        let Some(c) = context(&mut all, handle) else {
            return;
        };
        if running && c.wants.is_none() {
            c.wants = Some(true);
        }
        let wants = c.wants == Some(true);
        // `running` fala do quadro anterior: pode pedir para desligar uma vez a mais, o que não muda nada.
        let set = match forced {
            true => (running || (wants && !c.off)).then_some(0),
            false => (c.off && wants).then_some(1),
        };
        c.off = forced && (c.off || set.is_some());
        (wants, set)
    };
    let mut problem = None;
    if let Some(value) = set {
        // SAFETY: contexto vivo.
        problem = refused(true, unsafe {
            SET_ENABLED.get::<SetEnabled>()(handle, value)
        });
        // O jogo pode ter desligado entre a leitura e a nossa chamada: a escolha dele vale.
        let changed =
            value == 1 && context(&mut contexts(), handle).is_some_and(|c| c.wants == Some(false));
        if changed {
            // SAFETY: contexto vivo.
            unsafe { SET_ENABLED.get::<SetEnabled>()(handle, 0) };
        }
    }
    SEEN.record(epoch, wants, problem);
}

/// # Safety
/// `handle` é um contexto vivo.
unsafe fn is_running(handle: usize) -> bool {
    let mut status = PresentStatus::default();
    // SAFETY: endereço guardado por `install` antes dos ganchos, com esta assinatura.
    let result = unsafe {
        std::mem::transmute::<usize, GetStatus>(GET_STATUS.load(Acquire))(handle, &mut status)
    };
    result >= 0 && status.enabled != 0
}
