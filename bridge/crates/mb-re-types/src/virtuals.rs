//! Trocar uma função virtual de uma classe. A tabela delas é montada pelo motor em dados quando a classe é usada: o código do jogo
//! fica como está.

use std::ffi::c_void;

use mb_loader::memory::{Memory, ProcessMemory, is_user_address};
use windows_sys::Win32::System::Memory::{PAGE_READWRITE, VirtualProtect};

use crate::engine::Object;

/// O lugar da função número `slot` ([`crate::db::Method::slot`]) na tabela da classe deste objeto, e a função que está lá.
pub fn entry(object: Object, slot: i16) -> Option<(u64, u64)> {
    let slot = u64::try_from(slot).ok()?;
    let class = ProcessMemory.ptr(object.addr() as u64)?;
    in_class(class, slot)
}

/// A mesma coisa sem ter um objeto da classe à mão, pelo registro dela ([`crate::db::Db::record`]). `None` antes do primeiro uso.
pub fn entry_of(record: u64, slot: i16) -> Option<(u64, u64)> {
    let slot = u64::try_from(slot).ok()?;
    in_class(crate::object::table(record)?, slot)
}

fn in_class(class: u64, slot: u64) -> Option<(u64, u64)> {
    let at = ProcessMemory.ptr(class - 0x10)? + slot * 8;
    ProcessMemory.ptr(at).map(|function| (at, function))
}

/// Põe `new` no lugar achado por [`entry`]. Vale para todos os objetos da classe, até o jogo fechar.
///
/// # Safety
/// `new` tem a assinatura da função que estava lá, e fica na memória enquanto o jogo existir.
pub unsafe fn replace(at: u64, new: usize) -> Result<(), String> {
    if !is_user_address(at) || !at.is_multiple_of(8) {
        return Err("lugar sem sentido".into());
    }
    let place: *mut u64 = std::ptr::with_exposed_provenance_mut(at as usize);
    let mut before = 0;
    // SAFETY: `at` é um endereço da tabela, que acabou de ser lido; oito bytes alinhados não atravessam uma página, e a proteção volta
    // ao que era.
    unsafe {
        if VirtualProtect(place.cast::<c_void>(), 8, PAGE_READWRITE, &mut before) == 0 {
            return Err("a tabela não aceita mudança".into());
        }
        std::sync::atomic::AtomicU64::from_ptr(place)
            .store(new as u64, std::sync::atomic::Ordering::Release);
        VirtualProtect(place.cast::<c_void>(), 8, before, &mut before);
    }
    Ok(())
}
