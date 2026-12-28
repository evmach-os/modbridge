//! # mb-proxy
//!
//! A DLL que o jogo carrega no lugar de uma DLL do sistema. Faz duas coisas:
//!
//! 1. **Repassa** todos os exports para a DLL verdadeira do `System32`. É só a tabela de exports, gerada no
//!    `build.rs`; não há código nosso no caminho (ver [`mb_loader::proxy`]).
//! 2. **Carrega** a DLL do ModBridge que estiver ao lado dela e chama `modbridge_start`.
//!
//! ## Por que quase nada acontece no `DllMain`
//!
//! O Windows chama o `DllMain` segurando a trava do carregador. Ali não se pode carregar outra DLL, esperar uma thread
//! nem fazer nada que dependa disso: o jogo travaria antes de abrir. O nosso só cria uma thread. Ela começa a rodar
//! quando o Windows solta a trava, isto é, com todas as DLLs do jogo já iniciadas, e aí sim carrega a DLL do
//! ModBridge. O `DllMain` nunca espera por ela.
//!
//! Consequência: a DLL do ModBridge começa **junto** com o `main` do jogo, sem ordem garantida entre os dois. Ganchos
//! que precisem existir antes de algo do jogo têm de conferir se já não passou da hora.
//!
//! Qualquer falha vira uma linha em `modbridge.log`, e o jogo abre normalmente.

#![cfg(windows)]

use std::ffi::{OsString, c_void};
use std::os::windows::ffi::{OsStrExt, OsStringExt};
use std::path::{Path, PathBuf};
use std::ptr;

use mb_loader::filelog::FileLog;
use mb_loader::proxy::foreign_proxies;
use windows_sys::Win32::Foundation::{CloseHandle, GetLastError, HMODULE};
use windows_sys::Win32::System::Diagnostics::Debug::{SEM_FAILCRITICALERRORS, SetThreadErrorMode};
use windows_sys::Win32::System::LibraryLoader::{
    DisableThreadLibraryCalls, GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
    GET_MODULE_HANDLE_EX_FLAG_PIN, GetModuleFileNameW, GetModuleHandleExW, GetProcAddress,
    LOAD_LIBRARY_SEARCH_DEFAULT_DIRS, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR, LoadLibraryExW,
};
use windows_sys::Win32::System::SystemServices::DLL_PROCESS_ATTACH;
use windows_sys::Win32::System::Threading::CreateThread;

// Tabela de exports encaminhados, gerada pelo `build.rs`.
include!(concat!(env!("OUT_DIR"), "/exports.rs"));

/// DLL imitada (ver `build.rs`).
const IMITATED: &str = env!("MODBRIDGE_PROXY_DLL");
/// DLL do ModBridge carregada ao lado da proxy.
const PAYLOAD: &str = env!("MODBRIDGE_PROXY_PAYLOAD");

/// Ponto de entrada da DLL do ModBridge: `extern "system" fn modbridge_start() -> u32`. 0 = ligada.
type Start = unsafe extern "system" fn() -> u32;

/// Chamada pelo Windows com a trava do carregador: só cria a thread.
///
/// # Safety
/// Só o Windows chama.
#[unsafe(no_mangle)]
pub unsafe extern "system" fn DllMain(module: HMODULE, reason: u32, _reserved: *mut c_void) -> i32 {
    if reason == DLL_PROCESS_ATTACH {
        // SAFETY: funções permitidas no DllMain; não carregam DLLs nem esperam. Se a thread não for criada, a proxy
        // continua repassando os exports e o jogo segue sem o ModBridge.
        unsafe {
            DisableThreadLibraryCalls(module);
            // Fixa a proxy na memória: a thread roda código dela.
            let mut pinned = ptr::null_mut();
            let flags = GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN;
            if GetModuleHandleExW(flags, module as *const u16, &mut pinned) != 0 {
                let thread =
                    CreateThread(ptr::null(), 0, Some(startup), module, 0, ptr::null_mut());
                if !thread.is_null() {
                    CloseHandle(thread);
                }
            }
        }
    }
    1
}

unsafe extern "system" fn startup(module: *mut c_void) -> u32 {
    // Um pânico aqui não pode derrubar o jogo.
    let _ = std::panic::catch_unwind(|| run(module));
    0
}

fn run(module: HMODULE) {
    let Some(own) = module_path(module) else {
        return;
    };
    let Some(dir) = own.parent() else { return };
    let log = FileLog::open(dir, "proxy");
    log.trim();
    let host = module_path(ptr::null_mut()).unwrap_or_default();
    log.line(format!(
        "proxy carregada em {} (repassa para System32\\{IMITATED})",
        host.display()
    ));

    match load_payload(&dir.join(PAYLOAD)) {
        Ok(0) => log.line(format!("{PAYLOAD} ligada")),
        Ok(code) => log.line(format!(
            "{PAYLOAD} carregada, mas ficou desligada (código {code}); veja as linhas dela"
        )),
        Err(reason) => log.line(format!("o jogo segue sem o ModBridge: {reason}")),
    }

    // Depois da DLL, para não atrasá-la: lê alguns arquivos da pasta.
    let system32 =
        PathBuf::from(std::env::var_os("SystemRoot").unwrap_or_default()).join("System32");
    let own_name = own.file_name().and_then(|n| n.to_str()).unwrap_or(IMITATED);
    for other in foreign_proxies(dir, &system32, own_name) {
        log.line(format!(
            "aviso: outro mod nesta pasta usa {}: {}. Se o jogo falhar, teste sem ele",
            other.file, other.description
        ));
    }
}

fn load_payload(path: &Path) -> Result<u32, String> {
    if !path.is_file() {
        return Err(format!("{PAYLOAD} não está na pasta da proxy"));
    }
    // TODO(fase-8, comum): conferir assinatura/hash da DLL antes de carregar.
    let wide: Vec<u16> = path.as_os_str().encode_wide().chain([0]).collect();
    // Sem isto, um arquivo estragado abriria uma janela de erro do Windows por cima do jogo.
    // SAFETY: vale só para esta thread.
    unsafe { SetThreadErrorMode(SEM_FAILCRITICALERRORS, ptr::null_mut()) };
    let flags = LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS;
    // SAFETY: caminho completo terminado em zero; esta thread não segura a trava do carregador.
    let module = unsafe { LoadLibraryExW(wide.as_ptr(), ptr::null_mut(), flags) };
    if module.is_null() {
        let error = std::io::Error::last_os_error();
        return Err(format!("{PAYLOAD} não carregou: {error}"));
    }
    // SAFETY: módulo recém-carregado; nome terminado em zero.
    let Some(start) = (unsafe { GetProcAddress(module, c"modbridge_start".as_ptr().cast()) })
    else {
        // SAFETY: só lê o último erro.
        let code = unsafe { GetLastError() };
        return Err(format!("{PAYLOAD} não tem modbridge_start (erro {code})"));
    };
    // SAFETY: assinatura combinada entre a proxy e as DLLs do ModBridge.
    let start =
        unsafe { std::mem::transmute::<unsafe extern "system" fn() -> isize, Start>(start) };
    // SAFETY: chamada única, fora do DllMain.
    Ok(unsafe { start() })
}

/// Caminho do arquivo de um módulo (nulo = o executável).
fn module_path(module: HMODULE) -> Option<PathBuf> {
    let mut buffer = vec![0u16; 32 * 1024];
    // SAFETY: buffer com o tamanho informado.
    let n =
        unsafe { GetModuleFileNameW(module, buffer.as_mut_ptr(), buffer.len() as u32) } as usize;
    (n > 0 && n < buffer.len()).then(|| PathBuf::from(OsString::from_wide(&buffer[..n])))
}
