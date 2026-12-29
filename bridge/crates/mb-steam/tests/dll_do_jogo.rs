//! O gancho na `steam_api64.dll` de um jogo de verdade, sem abrir o jogo nem ligar a Steam:
//! `MB_STEAM_DLL=<caminho> cargo test -p mb-steam --test dll_do_jogo -- --ignored`

#![cfg(all(windows, target_arch = "x86_64"))]

use std::os::windows::ffi::OsStrExt;

use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};

#[test]
#[ignore = "precisa da DLL de um jogo instalado"]
fn the_hook_fits_the_real_library() {
    let path = std::env::var_os("MB_STEAM_DLL").expect("MB_STEAM_DLL");
    let wide: Vec<u16> = path.encode_wide().chain([0]).collect();
    let library = unsafe { LoadLibraryW(wide.as_ptr()) };
    assert!(!library.is_null());
    mb_steam::start(&std::env::temp_dir(), |text| println!("{text}")).unwrap();
    let run = unsafe { GetProcAddress(library, c"SteamAPI_RunCallbacks".as_ptr().cast()) };
    let run: unsafe extern "system" fn() = unsafe { std::mem::transmute(run.unwrap()) };
    for _ in 0..3 {
        // Sem a Steam ligada, a função do jogo não faz nada, e a nossa espera.
        unsafe { run() };
    }
}
