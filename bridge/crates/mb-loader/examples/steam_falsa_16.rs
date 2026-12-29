//! `steam_api64.dll` de mentira, só para o teste `steam_saves_16`. Conta o que chega a ela.
#![allow(non_snake_case)]

use std::ffi::{c_char, c_void};
use std::sync::atomic::{AtomicPtr, AtomicU32, Ordering::SeqCst};

static CLOUD: AtomicPtr<c_void> = AtomicPtr::new(std::ptr::null_mut());
static CALLS: AtomicU32 = AtomicU32::new(0);

#[unsafe(no_mangle)]
pub extern "C" fn definir(cloud: *mut c_void) {
    CLOUD.store(cloud, SeqCst);
}

/// Quantos registros de resultado passaram para a Steam.
#[unsafe(no_mangle)]
pub extern "C" fn registros() -> u32 {
    CALLS.load(SeqCst)
}

#[unsafe(no_mangle)]
pub extern "C" fn SteamAPI_GetHSteamUser() -> i32 {
    i32::from(!CLOUD.load(SeqCst).is_null())
}

#[unsafe(no_mangle)]
pub extern "C" fn SteamInternal_FindOrCreateUserInterface(
    _user: i32,
    _version: *const c_char,
) -> *mut c_void {
    CLOUD.load(SeqCst)
}

#[unsafe(no_mangle)]
pub extern "C" fn SteamAPI_RegisterCallResult(_who: *mut c_void, _id: u64) {
    CALLS.fetch_add(1, SeqCst);
}

#[unsafe(no_mangle)]
pub extern "C" fn SteamAPI_UnregisterCallResult(_who: *mut c_void, _id: u64) {
    CALLS.fetch_add(100, SeqCst);
}

#[unsafe(no_mangle)]
pub extern "C" fn SteamAPI_RunCallbacks() {
    CALLS.fetch_add(10_000, SeqCst);
}
