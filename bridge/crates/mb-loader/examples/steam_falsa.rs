//! `steam_api.dll` de mentira, só para o teste `steam_saves`.

use std::ffi::c_void;
use std::sync::atomic::{AtomicPtr, Ordering::SeqCst};

static CLOUD: AtomicPtr<c_void> = AtomicPtr::new(std::ptr::null_mut());

#[unsafe(no_mangle)]
pub extern "C" fn definir(cloud: *mut c_void) {
    CLOUD.store(cloud, SeqCst);
}

#[unsafe(no_mangle)]
#[allow(non_snake_case)]
pub extern "C" fn SteamRemoteStorage() -> *mut c_void {
    CLOUD.load(SeqCst)
}
