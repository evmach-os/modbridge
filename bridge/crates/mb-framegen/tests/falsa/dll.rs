//! DLLs falsas com a forma das de verdade. Cada teste compila a que precisa, com `--cfg dlss`, `fsr` ou `xess`.
//! `estado(0)` = ligada?, `estado(1)` = chamadas recebidas, `estado(2)` = soma de conferência do último pedido.
#![allow(non_snake_case)]

use std::ffi::c_void;
use std::sync::atomic::{AtomicI64, Ordering::SeqCst};

static STATE: [AtomicI64; 3] = [const { AtomicI64::new(0) }; 3];

#[unsafe(no_mangle)]
pub extern "C" fn estado(i: usize) -> i64 {
    STATE[i].load(SeqCst)
}

fn note(on: i64, sum: i64) {
    STATE[0].store(on, SeqCst);
    STATE[1].fetch_add(1, SeqCst);
    STATE[2].store(sum, SeqCst);
}

/// Soma das palavras de 32 bits de `from` até `to`.
#[cfg(any(dlss, fsr))]
unsafe fn sum(p: *const u8, from: usize, to: usize) -> i64 {
    (from..to)
        .step_by(4)
        .map(|i| unsafe { p.add(i).cast::<u32>().read() } as i64)
        .sum()
}

#[cfg(dlss)]
mod dlss {
    use super::*;
    static READY: AtomicI64 = AtomicI64::new(0);

    #[unsafe(no_mangle)]
    pub extern "C" fn pronta(ready: i64) {
        READY.store(ready, SeqCst);
    }

    unsafe extern "C" fn set_options(viewport: *const u32, options: *const u8) -> i32 {
        unsafe {
            if viewport.is_null() || options.is_null() {
                return 25;
            }
            // Menos o modo, que fica em 0x20.
            note(
                options.add(0x20).cast::<u32>().read() as i64,
                sum(options, 0, 0x20) + sum(options, 0x24, 0x68),
            );
        }
        0
    }

    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn slGetFeatureFunction(
        feature: u32,
        name: *const i8,
        out: *mut *mut c_void,
    ) -> i32 {
        let name = unsafe { std::ffi::CStr::from_ptr(name) };
        if READY.load(SeqCst) == 0 {
            return 31;
        }
        let function = match (feature, name.to_bytes()) {
            (1000, b"slDLSSGSetOptions") => set_options as *mut c_void,
            (4, b"slPCLSetMarker") => set_marker as *mut c_void,
            _ => return 31,
        };
        unsafe { *out = function };
        0
    }

    unsafe extern "C" fn set_marker(marker: u32, frame: *const u8) -> i32 {
        note(marker as i64, frame as i64);
        7
    }

    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn slSetConstants(
        values: *const u8,
        frame: *const u8,
        viewport: *const u8,
    ) -> i32 {
        note(frame as i64, unsafe { sum(values, 0, 0x1B4) } + viewport as i64);
        9
    }
}

#[cfg(fsr)]
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ffxConfigure(_context: *mut c_void, desc: *const u8) -> u32 {
    unsafe {
        if desc.is_null() {
            return 6;
        }
        if desc.cast::<u64>().read() == 0x20002 {
            note(
                desc.add(0x38).read() as i64,
                sum(desc, 0, 0x38) + sum(desc, 0x40, 0x74) + sum(desc, 0x78, 0x90),
            );
        } else {
            note(-1, 0);
        }
    }
    0
}

#[cfg(xess)]
mod xess {
    use super::*;

    #[unsafe(no_mangle)]
    pub extern "C" fn xefgSwapChainSetEnabled(handle: usize, enable: u32) -> i32 {
        note(enable as i64, handle as i64);
        if handle == 666 { -8 } else { 0 }
    }
    #[unsafe(no_mangle)]
    pub extern "C" fn xefgSwapChainSetPresentId(handle: usize, id: u32) -> i32 {
        STATE[2].store((handle + id as usize) as i64, SeqCst);
        0
    }
    #[unsafe(no_mangle)]
    pub extern "C" fn xefgSwapChainDestroy(handle: usize) -> i32 {
        note(0, handle as i64);
        0
    }
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn xefgSwapChainGetLastPresentStatus(
        _handle: usize,
        out: *mut u32,
    ) -> i32 {
        unsafe { out.add(2).write(STATE[0].load(SeqCst) as u32) };
        0
    }
}
