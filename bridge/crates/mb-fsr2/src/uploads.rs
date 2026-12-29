//! A memória em que o jogo escreve as constantes que a placa lê: do endereço da placa para o do processo.

use std::ffi::c_void;
use std::sync::{PoisonError, RwLock};

use windows::Win32::Graphics::Direct3D12::ID3D12Resource;
use windows::core::Interface;

struct Upload {
    gpu: u64,
    size: u64,
    cpu: usize,
}

static ALL: RwLock<Vec<Upload>> = RwLock::new(Vec::new());

/// O jogo criou uma.
///
/// # Safety
/// `resource` é um buffer vivo, do tipo em que o processo escreve.
pub unsafe fn made(resource: *mut c_void) {
    // SAFETY: contrato desta função. Abrir duas vezes é permitido, e fechar é por conta de quem abriu: a nossa vai com o buffer.
    let found = unsafe {
        let Some(buffer) = ID3D12Resource::from_raw_borrowed(&resource) else {
            return;
        };
        let mut cpu = std::ptr::null_mut();
        let size = buffer.GetDesc().Width;
        (buffer.Map(0, None, Some(&mut cpu)).is_ok() && !cpu.is_null()).then(|| Upload {
            gpu: buffer.GetGPUVirtualAddress(),
            size,
            cpu: cpu.expose_provenance(),
        })
    };
    if let Some(new) = found {
        let mut all = ALL.write().unwrap_or_else(PoisonError::into_inner);
        // O endereço de um que já foi solto pode ser usado de novo.
        all.retain(|u| u.gpu >= new.gpu + new.size || new.gpu >= u.gpu + u.size);
        all.push(new);
    }
}

/// Copia as constantes que começam em `gpu`. `false` = não estão numa destas.
///
/// # Safety
/// O jogo está usando esta memória agora.
pub unsafe fn read(gpu: u64, out: &mut [u32]) -> bool {
    let all = ALL.read().unwrap_or_else(PoisonError::into_inner);
    let want = size_of_val(out) as u64;
    let found = (all.iter()).find(|u| gpu >= u.gpu && gpu + want <= u.gpu + u.size);
    let Some(u) = found else {
        return false;
    };
    let from = u.cpu + (gpu - u.gpu) as usize;
    // SAFETY: contrato desta função, e o trecho cabe na memória.
    unsafe {
        std::ptr::copy_nonoverlapping(
            std::ptr::with_exposed_provenance::<u8>(from),
            out.as_mut_ptr().cast::<u8>(),
            want as usize,
        );
    }
    true
}

pub fn count() -> usize {
    ALL.read().unwrap_or_else(PoisonError::into_inner).len()
}
