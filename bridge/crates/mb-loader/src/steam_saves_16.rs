//! O mesmo que [`crate::steam_saves`], para a versão 016 da nuvem da Steam, a dos jogos mais novos de 64 bits.
//!
//! Duas coisas mudam. O jogo pede a nuvem por `SteamInternal_FindOrCreateUserInterface`; e grava e lê sem esperar: recebe um número,
//! registra quem quer o resultado, e a Steam o entrega depois, dentro de `SteamAPI_RunCallbacks`. Aqui o arquivo é gravado ou lido na
//! hora, na nossa pasta, e a entrega acontece no mesmo lugar em que a Steam a faria.

use std::collections::HashMap;
use std::ffi::{CStr, CString, c_char, c_void};
use std::fs;
use std::io;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, AtomicUsize, Ordering::*};
use std::sync::{Mutex, MutexGuard, OnceLock, PoisonError};
use std::time::UNIX_EPOCH;

use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};

use crate::cloud_files::{LARGEST, list, place, write};
use crate::hooks::{InlineHook, VtableHook};
use crate::saves;
pub use crate::steam_saves::Plan;

const VERSION: &[u8] = b"STEAMREMOTESTORAGE_INTERFACE_VERSION016";
const ANY_VERSION: &[u8] = b"STEAMREMOTESTORAGE_INTERFACE_VERSION";
/// Os nossos números de pedido começam aqui, longe dos da Steam.
const FIRST_CALL: u64 = 0x4D42_0000_0000_0000;

const OK: i32 = 1;
const FAIL: i32 = 2;
const NOT_FOUND: i32 = 9;

static PLAN: OnceLock<Plan> = OnceLock::new();
static TRIED: AtomicBool = AtomicBool::new(false);
static SERVED: AtomicU32 = AtomicU32::new(0);
static ENTRIES: Mutex<Vec<InlineHook>> = Mutex::new(Vec::new());
static HOOKS: Mutex<Vec<VtableHook>> = Mutex::new(Vec::new());
/// Os nomes entregues ao jogo valem até ele pedir a contagem de novo.
static NAMES: Mutex<Vec<(CString, i32)>> = Mutex::new(Vec::new());

static FIND: AtomicUsize = AtomicUsize::new(0);
static REGISTER: AtomicUsize = AtomicUsize::new(0);
static UNREGISTER: AtomicUsize = AtomicUsize::new(0);
static RUN: AtomicUsize = AtomicUsize::new(0);

fn hold<T>(lock: &Mutex<T>) -> MutexGuard<'_, T> {
    lock.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Só nas provas: recebe uma linha por chamada do jogo.
#[cfg(debug_assertions)]
pub static TOLD: OnceLock<fn(String)> = OnceLock::new();

macro_rules! tell {
    ($($part:tt)*) => {
        #[cfg(debug_assertions)]
        if let Some(told) = TOLD.get() {
            told(format!($($part)*));
        }
    };
}

/// Quantos arquivos o jogo gravou ou leu na nossa pasta até agora.
pub fn served() -> u32 {
    SERVED.load(Relaxed)
}

/// Prepara a troca. `library` é o caminho da `steam_api64.dll` do jogo. Chamar antes de o jogo abrir a Steam: depois é tarde, e volta
/// erro sem nada trocado.
pub fn keep_apart(library: &Path, plan: Plan) -> Result<(), String> {
    use std::os::windows::ffi::OsStrExt;
    let mut entries = hold(&ENTRIES);
    if !entries.is_empty() {
        return Err("os saves já foram separados".into());
    }
    let name: Vec<u16> = library.as_os_str().encode_wide().chain([0]).collect();
    // SAFETY: texto terminado em zero. O jogo usa esta mesma DLL, e ela fica carregada.
    let module = unsafe { LoadLibraryW(name.as_ptr()) };
    if module.is_null() {
        return Err(format!("não abri {}", library.display()));
    }
    let find = |name: &CStr| {
        // SAFETY: módulo carregado, nome terminado em zero.
        let at = unsafe { GetProcAddress(module, name.as_ptr().cast()) };
        at.map(|f| f as usize)
            .ok_or_else(|| format!("a DLL da Steam não tem {name:?}"))
    };
    let user = find(c"SteamAPI_GetHSteamUser")?;
    let all: [(&CStr, usize, &AtomicUsize); 4] = [
        (
            c"SteamInternal_FindOrCreateUserInterface",
            find_interface as Find as usize,
            &FIND,
        ),
        (
            c"SteamAPI_RegisterCallResult",
            register as Register as usize,
            &REGISTER,
        ),
        (
            c"SteamAPI_UnregisterCallResult",
            unregister as Register as usize,
            &UNREGISTER,
        ),
        (c"SteamAPI_RunCallbacks", run as Run as usize, &RUN),
    ];
    let mut made = Vec::new();
    for (name, detour, original) in all {
        // SAFETY: função da DLL da Steam, que fica carregada; o desvio tem a mesma assinatura.
        let hook = unsafe { InlineHook::new(find(name)?, detour) }
            .map_err(|e| format!("a nuvem da Steam: {name:?}: {e}"))?;
        original.store(hook.trampoline(), Release);
        made.push(hook);
    }
    PLAN.set(plan).map_err(|_| "os saves já foram separados")?;
    for hook in &mut made {
        // SAFETY: os originais já estão guardados. No erro, o `drop` dos que entraram os desfaz.
        unsafe { hook.install() }.map_err(|e| format!("a nuvem da Steam: {e}"))?;
    }
    // SAFETY: não recebe nada e devolve o número da conta aberta, ou zero.
    let open = unsafe { std::mem::transmute::<usize, User>(user)() } != 0;
    if open && !TRIED.load(Acquire) {
        return Err("o jogo já tinha aberto a nuvem da Steam".into());
    }
    *entries = made;
    Ok(())
}

type User = unsafe extern "C" fn() -> i32;
type Find = unsafe extern "C" fn(i32, *const c_char) -> *mut c_void;
type Register = unsafe extern "C" fn(*mut c_void, u64);
type Run = unsafe extern "C" fn();

unsafe extern "C" fn find_interface(user: i32, version: *const c_char) -> *mut c_void {
    // SAFETY: o original foi guardado antes do gancho, com esta assinatura; `version` é um texto terminado em zero.
    let (found, version) = unsafe {
        let original = std::mem::transmute::<usize, Find>(FIND.load(Acquire));
        let found = original(user, version);
        if found.is_null() || version.is_null() {
            return found;
        }
        (found, CStr::from_ptr(version).to_bytes())
    };
    if version.starts_with(ANY_VERSION)
        && !TRIED.swap(true, AcqRel)
        && let Some(plan) = PLAN.get()
    {
        let result = if version == VERSION {
            // SAFETY: a nuvem que a Steam acabou de entregar, na versão conferida.
            unsafe { take_over(found, plan) }
        } else {
            let version = String::from_utf8_lossy(version);
            Err(format!("versão desconhecida da nuvem: {version}"))
        };
        (plan.ready)(result);
    }
    found
}

/// # Safety
/// `cloud` é um `ISteamRemoteStorage` da versão 016, vivo até o processo acabar.
unsafe fn take_over(cloud: *mut c_void, plan: &Plan) -> Result<usize, String> {
    let fail = |e: io::Error| format!("não copiei os saves da nuvem: {e}");
    let count = if saves::has_save(&plan.ours, plan.save).map_err(fail)? {
        0
    } else {
        // SAFETY: contrato; as funções ainda são as da Steam.
        saves::fill(&plan.ours, |half| unsafe { bring(cloud, half) }).map_err(fail)?
    };
    let mut made = Vec::new();
    for (index, detour) in methods() {
        // SAFETY: contrato; os desvios têm a assinatura de cada posição.
        let hook = unsafe { VtableHook::new(cloud, index, detour) }
            .map_err(|e| format!("a nuvem da Steam: {e}"))?;
        made.push(hook);
    }
    for hook in &mut made {
        // SAFETY: nenhum desvio chama o original. No erro, o `drop` dos que entraram os desfaz.
        unsafe { hook.install() }.map_err(|e| format!("a nuvem da Steam: {e}"))?;
    }
    *hold(&HOOKS) = made;
    Ok(count)
}

// ---- os arquivos

/// # Safety
/// `name` é nulo ou um texto terminado em zero.
unsafe fn ours(name: *const c_char) -> Option<PathBuf> {
    if name.is_null() {
        return None;
    }
    // SAFETY: contrato.
    place(&PLAN.get()?.ours, unsafe { CStr::from_ptr(name) })
}

/// # Safety
/// `data` tem `len` bytes, ou é nulo.
unsafe fn store(name: *const c_char, data: *const c_void, len: usize) -> bool {
    if data.is_null() && len > 0 {
        return false;
    }
    // SAFETY: contrato, e o nome é o de quem chamou.
    let (path, data) = unsafe {
        let data = if len == 0 {
            &[]
        } else {
            std::slice::from_raw_parts(data.cast::<u8>(), len)
        };
        (ours(name), data)
    };
    let done = path.is_some_and(|p| write(&p, data).is_ok());
    SERVED.fetch_add(done.into(), Relaxed);
    done
}

// ---- os pedidos que terminam depois

struct Call {
    /// O que a Steam entregaria: o conteúdo da resposta, na ordem dela.
    answer: Vec<u64>,
    /// O que foi lido, até o jogo buscar.
    content: Option<Vec<u8>>,
    /// Quem espera (`CCallbackBase`).
    waiting: Option<usize>,
}

static NEXT: AtomicU64 = AtomicU64::new(FIRST_CALL);
static CALLS: Mutex<Option<HashMap<u64, Call>>> = Mutex::new(None);

fn call(answer: impl FnOnce(u64) -> Vec<u64>, content: Option<Vec<u8>>) -> u64 {
    let id = NEXT.fetch_add(1, Relaxed);
    let new = Call {
        answer: answer(id),
        content,
        waiting: None,
    };
    hold(&CALLS).get_or_insert_default().insert(id, new);
    id
}

fn is_ours(id: u64) -> bool {
    (FIRST_CALL..NEXT.load(Relaxed)).contains(&id)
}

unsafe extern "C" fn register(who: *mut c_void, id: u64) {
    if !is_ours(id) {
        // SAFETY: como em `find_interface`.
        return unsafe { std::mem::transmute::<usize, Register>(REGISTER.load(Acquire))(who, id) };
    }
    tell!("espera por {id:X}");
    if let Some(call) = hold(&CALLS).as_mut().and_then(|c| c.get_mut(&id)) {
        call.waiting = Some(who as usize);
    }
}

unsafe extern "C" fn unregister(who: *mut c_void, id: u64) {
    if !is_ours(id) {
        // SAFETY: como em `find_interface`.
        return unsafe {
            std::mem::transmute::<usize, Register>(UNREGISTER.load(Acquire))(who, id)
        };
    }
    if let Some(calls) = hold(&CALLS).as_mut() {
        calls.remove(&id);
    }
}

/// Entrega o resultado: a primeira função da tabela de `CCallbackBase`.
type Deliver = unsafe extern "system" fn(*mut c_void, *mut c_void, bool, u64);

unsafe extern "C" fn run() {
    // SAFETY: como em `find_interface`.
    unsafe { std::mem::transmute::<usize, Run>(RUN.load(Acquire))() };
    // Só os que já esperavam: quem pedir de novo ao receber fica para a próxima vez.
    let mut ready: Vec<u64> = match hold(&CALLS).as_ref() {
        Some(calls) => (calls.iter().filter(|(_, c)| c.waiting.is_some()))
            .map(|(id, _)| *id)
            .collect(),
        None => return,
    };
    ready.sort_unstable();
    for id in ready {
        // Um a um, e sem a trava na hora de entregar: quem recebe pode desistir dos outros ou fazer novos pedidos.
        let taken = {
            let mut calls = hold(&CALLS);
            let Some(calls) = calls.as_mut() else { return };
            let Some(call) = calls.get_mut(&id) else {
                continue;
            };
            let taken = (call.waiting.take(), std::mem::take(&mut call.answer));
            if call.content.is_none() {
                calls.remove(&id);
            }
            taken
        };
        let (Some(who), mut answer) = taken else {
            continue;
        };
        let who = who as *mut c_void;
        // SAFETY: o jogo mantém vivo quem registrou até receber ou desistir, como a Steam exige.
        unsafe {
            let table = *who.cast::<*const usize>();
            let deliver = std::mem::transmute::<usize, Deliver>(*table);
            deliver(who, answer.as_mut_ptr().cast(), false, id);
            tell!("entregue {id:X}");
        }
    }
}

// ---- as funções da nuvem

/// Um argumento, para o rastro das provas.
#[cfg(debug_assertions)]
struct Shown(String);

#[cfg(debug_assertions)]
impl std::fmt::Debug for Shown {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(&self.0)
    }
}

#[cfg(debug_assertions)]
macro_rules! shown {
    ($($ty:ty),*) => { $(impl From<$ty> for Shown { fn from(v: $ty) -> Self { Self(format!("{v:?}")) } })* };
}

#[cfg(debug_assertions)]
shown!(i32, u32, u64, *mut c_void, *const c_void, *mut i32);

#[cfg(debug_assertions)]
impl From<*const c_char> for Shown {
    fn from(name: *const c_char) -> Self {
        if name.is_null() {
            return Self("nulo".into());
        }
        // SAFETY: os textos que o jogo passa à Steam terminam em zero.
        Self(format!("{:?}", unsafe { CStr::from_ptr(name) }))
    }
}

macro_rules! methods {
    ($($index:literal $name:ident $kind:ident ($($arg:ident: $ty:ty),*) -> $out:ty $body:block)*) => {
        $(
            type $kind = unsafe extern "system" fn(*mut c_void, $($ty),*) -> $out;
            unsafe extern "system" fn $name(_this: *mut c_void, $($arg: $ty),*) -> $out {
                let run = || -> $out { $body };
                let out = run();
                tell!("{}{:?} = {out:?}", stringify!($kind), ($(Shown::from($arg),)*));
                out
            }
        )*
        /// A posição de cada função na tabela, e a nossa.
        fn methods() -> Vec<(usize, usize)> {
            vec![$(($index, $name as $kind as usize)),*]
        }
    };
}

/// A posição das que usamos para trazer os arquivos.
const READ: usize = 1;
const COUNT: usize = 18;
const NAME: usize = 19;

methods! {
    0 file_write FileWrite (name: *const c_char, data: *const c_void, len: i32) -> bool {
        // SAFETY: os argumentos são os de quem chamou, como a Steam os exige.
        usize::try_from(len).is_ok_and(|len| unsafe { store(name, data, len) })
    }
    1 file_read FileRead (name: *const c_char, data: *mut c_void, room: i32) -> i32 {
        // SAFETY: como em `file_write`.
        let Some(content) = unsafe { ours(name) }.and_then(|p| fs::read(p).ok()) else { return 0 };
        if data.is_null() {
            return 0;
        }
        let len = content.len().min(usize::try_from(room).unwrap_or(0));
        // SAFETY: `data` tem `room` bytes.
        unsafe { std::ptr::copy_nonoverlapping(content.as_ptr(), data.cast::<u8>(), len) };
        SERVED.fetch_add(1, Relaxed);
        len as i32
    }
    2 file_write_async FileWriteAsync (name: *const c_char, data: *const c_void, len: u32) -> u64 {
        // SAFETY: como em `file_write`.
        let done = unsafe { store(name, data, len as usize) };
        call(|_| vec![if done { OK } else { FAIL } as u64], None)
    }
    3 file_read_async FileReadAsync (name: *const c_char, from: u32, len: u32) -> u64 {
        // SAFETY: como em `file_write`.
        let content = unsafe { ours(name) }.and_then(|p| fs::read(p).ok());
        let part = content.map(|mut all| {
            all.drain(..all.len().min(from as usize));
            all.truncate(len as usize);
            all
        });
        SERVED.fetch_add(part.is_some().into(), Relaxed);
        let result = if part.is_some() { OK } else { NOT_FOUND } as u64;
        let size = part.as_ref().map_or(0, Vec::len) as u64;
        // O número do pedido, o resultado, onde começou e quantos bytes vieram.
        call(|id| vec![id, result | u64::from(from) << 32, size], part)
    }
    4 file_read_complete FileReadComplete (id: u64, data: *mut c_void, room: u32) -> bool {
        let mut calls = hold(&CALLS);
        let found = calls.as_mut().and_then(|c| c.remove(&id)).and_then(|c| c.content);
        let Some(content) = found.filter(|c| c.len() <= room as usize && !data.is_null()) else { return false };
        // SAFETY: `data` tem `room` bytes.
        unsafe { std::ptr::copy_nonoverlapping(content.as_ptr(), data.cast::<u8>(), content.len()) };
        true
    }
    5 file_forget FileForget (name: *const c_char) -> bool {
        // SAFETY: como em `file_write`. Aqui nada vai para a nuvem: não há o que esquecer.
        unsafe { ours(name) }.is_some_and(|p| p.is_file())
    }
    6 file_delete FileDelete (name: *const c_char) -> bool {
        // SAFETY: como em `file_write`.
        unsafe { ours(name) }.is_some_and(|p| fs::remove_file(p).is_ok())
    }
    7 file_share FileShare (_name: *const c_char) -> u64 {
        0
    }
    8 set_platforms SetPlatforms (_name: *const c_char, _platforms: i32) -> bool {
        true
    }
    9 stream_open StreamOpen (_name: *const c_char) -> u64 {
        // Arquivo inválido: o jogo que grava aos pedaços vê o erro, em vez de gravar na nuvem.
        u64::MAX
    }
    10 stream_write StreamWrite (_file: u64, _data: *const c_void, _len: i32) -> bool {
        false
    }
    13 file_exists FileExists (name: *const c_char) -> bool {
        // SAFETY: como em `file_write`.
        unsafe { ours(name) }.is_some_and(|p| p.is_file())
    }
    14 file_persisted FilePersisted (name: *const c_char) -> bool {
        // SAFETY: como em `file_write`.
        unsafe { ours(name) }.is_some_and(|p| p.is_file())
    }
    15 file_size FileSize (name: *const c_char) -> i32 {
        // SAFETY: como em `file_write`.
        let meta = unsafe { ours(name) }.and_then(|p| p.metadata().ok());
        meta.map_or(0, |m| i32::try_from(m.len()).unwrap_or(i32::MAX))
    }
    16 file_time FileTime (name: *const c_char) -> i64 {
        // SAFETY: como em `file_write`.
        let time = unsafe { ours(name) }.and_then(|p| p.metadata().ok()?.modified().ok());
        let time = time.and_then(|t| t.duration_since(UNIX_EPOCH).ok());
        time.map_or(0, |t| t.as_secs() as i64)
    }
    18 file_count FileCount () -> i32 {
        let all = PLAN.get().map(|p| list(&p.ours)).unwrap_or_default();
        let count = all.len() as i32;
        *hold(&NAMES) = all;
        count
    }
    19 file_name FileName (index: i32, size: *mut i32) -> *const c_char {
        let names = hold(&NAMES);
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
/// Como em [`take_over`], antes de trocar as funções.
unsafe fn bring(cloud: *mut c_void, to: &Path) -> io::Result<usize> {
    // SAFETY: na versão 016, cada posição guarda a função da Steam com esta assinatura.
    unsafe {
        let table = *cloud.cast::<*const usize>();
        let read = std::mem::transmute::<usize, FileRead>(*table.add(READ));
        let count = std::mem::transmute::<usize, FileCount>(*table.add(COUNT))(cloud);
        let name_of = std::mem::transmute::<usize, FileName>(*table.add(NAME));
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
