//! Geração de quadros do FSR 3 e 4, pela FidelityFX API (`amd_fidelityfx_loader_dx12.dll`).
//!
//! O jogo chama `ffxConfigure` a cada quadro com `frameGenerationEnabled`. Trocamos esse campo numa cópia.
//!
//! Estrutura descrita a partir de `ffx_api.h` e `ffx_framegeneration.h` do FidelityFX SDK, (c) 2026 Advanced Micro
//! Devices, Inc., MIT.

use std::ffi::c_void;
use std::mem::offset_of;
use std::sync::atomic::Ordering::*;

use mb_loader::hooks::InlineHook;

use crate::library::{self, Missing, Original};
use crate::seen::{Problem, Seen, short};
use crate::{EPOCH, is_forced};

/// Tipo e formato andam juntos: um formato novo ganha outro número.
const CONFIGURE_FRAME_GENERATION: u64 = 0x2_0002;
const OK: u32 = 0;

/// `ffxConfigureDescFrameGeneration`. Os `bool` são lidos como bytes: o valor vem de fora.
#[repr(C)]
#[derive(Clone, Copy)]
struct Configure {
    kind: u64,
    next: *const c_void,
    swap_chain_and_callbacks: [usize; 5],
    enabled: u8,
    async_allowed: u8,
    hudless: [u64; 6],
    flags: u32,
    only_generated: u8,
    rect: [i32; 4],
    frame: u64,
}

const _: () = {
    assert!(offset_of!(Configure, enabled) == 0x38);
    assert!(offset_of!(Configure, hudless) == 0x40);
    assert!(offset_of!(Configure, only_generated) == 0x74);
    assert!(offset_of!(Configure, frame) == 0x88);
    assert!(size_of::<Configure>() == 0x90);
};

type ConfigureFn = unsafe extern "C" fn(*mut c_void, *const Configure) -> u32;

static CONFIGURE: Original = Original::new();
pub static SEEN: Seen = Seen::new();

pub fn install() -> Result<Vec<InlineHook>, Missing> {
    let target = library::loaded("amd_fidelityfx_loader_dx12.dll")?.function(c"ffxConfigure")?;
    // SAFETY: função exportada, com a assinatura do desvio.
    Ok(vec![unsafe {
        library::install(target, configure as *const () as usize, &CONFIGURE)
    }?])
}

/// Sem nada que possa entrar em pânico, alocar ou esperar.
unsafe extern "C" fn configure(context: *mut c_void, desc: *const Configure) -> u32 {
    // SAFETY: o desvio só roda depois de `install`.
    let original = unsafe { CONFIGURE.get::<ConfigureFn>() };
    // SAFETY: todo pedido começa pelo tipo. Os outros tipos são menores: nada além dele é lido.
    if desc.is_null() || unsafe { (*desc).kind } != CONFIGURE_FRAME_GENERATION {
        // SAFETY: argumentos do jogo, sem mudança.
        return unsafe { original(context, desc) };
    }
    let epoch = EPOCH.load(Acquire);
    // SAFETY: o tipo garante o formato.
    let mut copy = unsafe { desc.read() };
    let (on, known) = (copy.enabled != 0, copy.enabled <= 1);
    let result = if is_forced(epoch) && on && known {
        copy.enabled = 0;
        // Com este ligado, a biblioteca não mostraria o quadro de verdade.
        copy.only_generated = 0;
        // SAFETY: cópia do pedido do jogo; os ponteiros dela valem durante a chamada.
        unsafe { original(context, &copy) }
    } else {
        // SAFETY: argumentos do jogo, sem mudança.
        unsafe { original(context, desc) }
    };
    let problem = match () {
        () if !known => Some(Problem::Layout),
        () if is_forced(epoch) && result != OK => Some(Problem::Refused(short(result.into()))),
        () => None,
    };
    SEEN.record(epoch, on, problem);
    result
}
