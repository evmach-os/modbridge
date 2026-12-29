//! O mesmo que [`crate::saves`], para o jogo que grava pela nuvem da Steam. Ele pede à Steam, e quem escreve o arquivo é o programa
//! dela: o desvio de arquivos não o vê. Aqui o pedido é atendido por nós, numa pasta nossa, e a nuvem só é lida, uma vez.
//!
//! O jogo pede a nuvem com `SteamRemoteStorage()`; na primeira vez que a resposta existe, trocamos nela as funções de arquivo. O
//! resto (cota, conteúdo da oficina) segue com a Steam.

use std::ffi::{CStr, CString, c_char, c_void};
use std::fs;
use std::io;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering::*};
use std::sync::{Mutex, OnceLock, PoisonError};
use std::time::UNIX_EPOCH;

use windows_sys::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress};

use crate::cloud_files::{LARGEST, list, place, write};
use crate::hooks::{InlineHook, VtableHook};
use crate::saves;

/// O que o jogo guarda, e onde.
pub struct Plan {
    /// Onde os arquivos ficam com o mod.
    pub ours: PathBuf,
    /// O fim do nome de um save: é o que diz se a nossa pasta já está pronta.
    pub save: &'static str,
    /// Chamada uma vez, na primeira vez que o jogo pede a nuvem: quantos arquivos vieram, ou por que não deu. No erro o jogo segue
    /// na nuvem dele, e nada do mod pode ligar.
    pub ready: Box<dyn Fn(Result<usize, String>) + Send + Sync>,
}

/// As funções trocadas, na ordem de [`METHODS`].
const COUNT: usize = 13;
static ORIGINALS: [AtomicUsize; COUNT] = [const { AtomicUsize::new(0) }; COUNT];
static ASK: AtomicUsize = AtomicUsize::new(0);
static TRIED: AtomicBool = AtomicBool::new(false);
static PLAN: OnceLock<Plan> = OnceLock::new();
static ENTRY: Mutex<Option<InlineHook>> = Mutex::new(None);
static HOOKS: Mutex<Vec<VtableHook>> = Mutex::new(Vec::new());
/// Os nomes entregues ao jogo valem até ele pedir a contagem de novo.
static NAMES: Mutex<Vec<(CString, i32)>> = Mutex::new(Vec::new());

/// Prepara a troca. `library` é a DLL da Steam na pasta do jogo (`steam_api.dll`), já carregada, com a versão 011 da nuvem.
pub fn keep_apart(library: &str, plan: Plan) -> Result<(), String> {
    let mut entry = ENTRY.lock().unwrap_or_else(PoisonError::into_inner);
    if entry.is_some() {
        return Err("os saves já foram separados".into());
    }
    let name: Vec<u16> = library.encode_utf16().chain([0]).collect();
    // SAFETY: textos terminados em zero.
    let target = unsafe {
        let module = GetModuleHandleW(name.as_ptr());
        if module.is_null() {
            return Err(format!("o jogo não carregou {library}"));
        }
        GetProcAddress(module, c"SteamRemoteStorage".as_ptr().cast())
    };
    let target = target.ok_or_else(|| format!("{library} não tem a nuvem"))? as usize;
    PLAN.set(plan).map_err(|_| "os saves já foram separados")?;
    // SAFETY: função da DLL da Steam, que fica carregada; o desvio tem a mesma assinatura.
    let mut hook = unsafe { InlineHook::new(target, ask as *const () as usize) }
        .map_err(|e| format!("a nuvem da Steam: {e}"))?;
    ASK.store(hook.trampoline(), Release);
    // SAFETY: o original já está guardado, e o desvio fica até o processo acabar.
    unsafe { hook.install() }.map_err(|e| format!("a nuvem da Steam: {e}"))?;
    *entry = Some(hook);
    Ok(())
}

/// O jogo já pediu a nuvem depois de [`keep_apart`]?
pub fn asked() -> bool {
    TRIED.load(Acquire)
}

type Ask = unsafe extern "C" fn() -> *mut c_void;

unsafe extern "C" fn ask() -> *mut c_void {
    // SAFETY: o original foi guardado antes do gancho, com esta assinatura.
    let cloud = unsafe { std::mem::transmute::<usize, Ask>(ASK.load(Acquire))() };
    if !cloud.is_null()
        && !TRIED.swap(true, AcqRel)
        && let Some(plan) = PLAN.get()
    {
        // SAFETY: a nuvem que a Steam acabou de entregar.
        (plan.ready)(unsafe { take_over(cloud, plan) });
    }
    cloud
}

/// # Safety
/// `cloud` é um `ISteamRemoteStorage` da versão 011, vivo até o processo acabar.
unsafe fn take_over(cloud: *mut c_void, plan: &Plan) -> Result<usize, String> {
    let fail = |e: io::Error| format!("não copiei os saves da nuvem: {e}");
    let mut made = Vec::new();
    for ((index, detour), original) in METHODS().into_iter().zip(&ORIGINALS) {
        // SAFETY: contrato; os desvios têm a assinatura de cada posição.
        let hook = unsafe { VtableHook::new(cloud, index, detour) }
            .map_err(|e| format!("a nuvem da Steam: {e}"))?;
        original.store(hook.original(), Release);
        made.push(hook);
    }
    let count = if saves::has_save(&plan.ours, plan.save).map_err(fail)? {
        0
    } else {
        // SAFETY: contrato; as funções ainda são as da Steam.
        saves::fill(&plan.ours, |half| unsafe { bring(cloud, half) }).map_err(fail)?
    };
    for hook in &mut made {
        // SAFETY: os originais já estão guardados. No erro, o `drop` dos que entraram os desfaz.
        unsafe { hook.install() }.map_err(|e| format!("a nuvem da Steam: {e}"))?;
    }
    *HOOKS.lock().unwrap_or_else(PoisonError::into_inner) = made;
    Ok(count)
}

/// # Safety
/// `name` é nulo ou um texto terminado em zero.
unsafe fn ours(name: *const c_char) -> Option<PathBuf> {
    if name.is_null() {
        return None;
    }
    // SAFETY: contrato.
    place(&PLAN.get()?.ours, unsafe { CStr::from_ptr(name) })
}

/// As funções da Steam são métodos de C++: em 32 bits, o objeto vai num registrador.
macro_rules! methods {
    ($($index:literal $name:ident $kind:ident ($($arg:ident: $ty:ty),*) -> $out:ty $body:block)*) => {
        $(
            #[cfg(target_arch = "x86")]
            type $kind = unsafe extern "thiscall" fn(*mut c_void, $($ty),*) -> $out;
            #[cfg(not(target_arch = "x86"))]
            type $kind = unsafe extern "system" fn(*mut c_void, $($ty),*) -> $out;
            #[cfg(target_arch = "x86")]
            unsafe extern "thiscall" fn $name(_this: *mut c_void, $($arg: $ty),*) -> $out $body
            #[cfg(not(target_arch = "x86"))]
            unsafe extern "system" fn $name(_this: *mut c_void, $($arg: $ty),*) -> $out $body
        )*
        /// A posição de cada função na tabela, e a nossa.
        #[allow(non_snake_case)]
        fn METHODS() -> [(usize, usize); COUNT] {
            [$(($index, $name as $kind as usize)),*]
        }
    };
}

methods! {
    0 file_write FileWrite (name: *const c_char, data: *const c_void, len: i32) -> bool {
        let Ok(len) = usize::try_from(len) else { return false };
        // SAFETY: os argumentos são os de quem chamou, como a Steam os exige.
        let (path, data) = unsafe {
            let data = if data.is_null() { &[] } else { std::slice::from_raw_parts(data.cast::<u8>(), len) };
            (ours(name), data)
        };
        data.len() == len && path.is_some_and(|p| write(&p, data).is_ok())
    }
    1 file_read FileRead (name: *const c_char, data: *mut c_void, room: i32) -> i32 {
        // SAFETY: como em `file_write`.
        let Some(content) = unsafe { ours(name) }.and_then(|p| fs::read(p).ok()) else { return 0 };
        let len = content.len().min(usize::try_from(room).unwrap_or(0));
        if data.is_null() {
            return 0;
        }
        // SAFETY: `data` tem `room` bytes.
        unsafe { std::ptr::copy_nonoverlapping(content.as_ptr(), data.cast::<u8>(), len) };
        len as i32
    }
    2 file_forget FileForget (name: *const c_char) -> bool {
        // SAFETY: como em `file_write`. Aqui nada vai para a nuvem: não há o que esquecer.
        unsafe { ours(name) }.is_some_and(|p| p.is_file())
    }
    3 file_delete FileDelete (name: *const c_char) -> bool {
        // SAFETY: como em `file_write`.
        unsafe { ours(name) }.is_some_and(|p| fs::remove_file(p).is_ok())
    }
    4 file_share FileShare (_name: *const c_char) -> u64 {
        0
    }
    6 stream_open StreamOpen (_name: *const c_char) -> u64 {
        // Arquivo inválido: o jogo que grava aos pedaços vê o erro, em vez de gravar na nuvem.
        u64::MAX
    }
    7 stream_write StreamWrite (_file: u64, _data: *const c_void, _len: i32) -> bool {
        false
    }
    10 file_exists FileExists (name: *const c_char) -> bool {
        // SAFETY: como em `file_write`.
        unsafe { ours(name) }.is_some_and(|p| p.is_file())
    }
    11 file_persisted FilePersisted (name: *const c_char) -> bool {
        // SAFETY: como em `file_write`.
        unsafe { ours(name) }.is_some_and(|p| p.is_file())
    }
    12 file_size FileSize (name: *const c_char) -> i32 {
        // SAFETY: como em `file_write`.
        let meta = unsafe { ours(name) }.and_then(|p| p.metadata().ok());
        meta.map_or(0, |m| i32::try_from(m.len()).unwrap_or(i32::MAX))
    }
    13 file_time FileTime (name: *const c_char) -> i64 {
        // SAFETY: como em `file_write`.
        let time = unsafe { ours(name) }.and_then(|p| p.metadata().ok()?.modified().ok());
        let time = time.and_then(|t| t.duration_since(UNIX_EPOCH).ok());
        time.map_or(0, |t| t.as_secs() as i64)
    }
    15 file_count FileCount () -> i32 {
        let all = PLAN.get().map(|p| list(&p.ours)).unwrap_or_default();
        let count = all.len() as i32;
        *NAMES.lock().unwrap_or_else(PoisonError::into_inner) = all;
        count
    }
    16 file_name FileName (index: i32, size: *mut i32) -> *const c_char {
        let names = NAMES.lock().unwrap_or_else(PoisonError::into_inner);
        let found = usize::try_from(index).ok().and_then(|i| names.get(i));
        let Some((name, len)) = found else { return c"".as_ptr() };
        if !size.is_null() {
            // SAFETY: espaço de quem chamou.
            unsafe { size.write(*len) };
        }
        name.as_ptr()
    }
}

/// Traz da nuvem todos os arquivos, sem mudar nada nela.
///
/// # Safety
/// Como em [`take_over`], com os originais já guardados.
unsafe fn bring(cloud: *mut c_void, to: &Path) -> io::Result<usize> {
    let at = |i: usize| ORIGINALS[i].load(Acquire);
    // SAFETY: cada posição guarda a função da Steam com esta assinatura.
    unsafe {
        let read = std::mem::transmute::<usize, FileRead>(at(1));
        let count = std::mem::transmute::<usize, FileCount>(at(11))(cloud);
        let name_of = std::mem::transmute::<usize, FileName>(at(12));
        let mut names = Vec::new();
        for i in 0..count {
            let mut size = 0;
            let name = name_of(cloud, i, &mut size);
            if !name.is_null() && !CStr::from_ptr(name).is_empty() {
                names.push((CStr::from_ptr(name).to_owned(), size));
            }
        }
        for (name, size) in &names {
            let shown = name.to_string_lossy();
            let bad = |why: &str| io::Error::other(format!("{shown}: {why}"));
            let path = place(to, name).ok_or_else(|| bad("nome estranho"))?;
            let len = usize::try_from(*size).ok().filter(|l| *l <= LARGEST);
            let mut content = vec![0u8; len.ok_or_else(|| bad("tamanho estranho"))?];
            if !content.is_empty() {
                let got = read(cloud, name.as_ptr(), content.as_mut_ptr().cast(), *size);
                if got != *size {
                    return Err(bad("a Steam não o entregou inteiro"));
                }
            }
            write(&path, &content)?;
        }
        Ok(names.len())
    }
}
