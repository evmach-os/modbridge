//! Só para testes: de onde, no executável do jogo, veio uma chamada ([`callers`]), e que trecho dele grava num endereço ([`watch`]). Um registrador do processador vigia o lugar em todas as linhas de execução, e
//! cada gravação é dita, com quem a chamou.

use std::ffi::c_void;
use std::sync::{Mutex, Once, OnceLock, PoisonError};

use crate::memory::{Memory, ProcessMemory, module_base};

const FLAGS: usize = 0x30;
const WATCHED: usize = 0x48;
const HAPPENED: usize = 0x68;
const CONTROL: usize = 0x70;
/// Os registradores de vigia, neste processador.
const DEBUG_REGISTERS: u32 = 0x0010_0010;
/// O primeiro ligado, em 4 bytes, só para gravação.
const WRITES_OF_4: u64 = 0x1 | 0x1 << 16 | 0x3 << 18;
/// Idem, para leitura também.
const ALL_OF_4: u64 = 0x1 | 0x3 << 16 | 0x3 << 18;
const SINGLE_STEP: u32 = 0x8000_0004;
const ACCESS: u32 = 0x0002 | 0x0008 | 0x0010;

#[repr(C, align(16))]
struct Context([u8; 1232]);

#[repr(C)]
struct Entry {
    size: u32,
    usage: u32,
    thread: u32,
    process: u32,
    rest: [i32; 3],
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn AddVectoredExceptionHandler(first: u32, f: Handler) -> *mut c_void;
    fn CreateToolhelp32Snapshot(what: u32, process: u32) -> *mut c_void;
    fn Thread32First(all: *mut c_void, entry: *mut Entry) -> i32;
    fn Thread32Next(all: *mut c_void, entry: *mut Entry) -> i32;
    fn OpenThread(access: u32, inherit: i32, id: u32) -> *mut c_void;
    fn SuspendThread(thread: *mut c_void) -> u32;
    fn ResumeThread(thread: *mut c_void) -> u32;
    fn GetThreadContext(thread: *mut c_void, to: *mut Context) -> i32;
    fn SetThreadContext(thread: *mut c_void, from: *const Context) -> i32;
    fn CloseHandle(what: *mut c_void) -> i32;
    fn GetCurrentProcessId() -> u32;
    fn GetCurrentThreadId() -> u32;
    fn RtlCaptureStackBackTrace(skip: u32, count: u32, all: *mut usize, hash: *mut u32) -> u16;
}

/// Quem escreve no log o que se viu.
static SAY: OnceLock<fn(&str)> = OnceLock::new();

/// O tamanho do executável do jogo na memória.
fn image_size(base: u64) -> Option<usize> {
    let header = base + u64::from(ProcessMemory.u32(base + 0x3C)?);
    ProcessMemory.u32(header + 0x50).map(|n| n as usize)
}

/// Os trechos do jogo por onde esta chamada passou, do mais perto ao mais longe, a partir do começo do executável.
pub fn callers() -> Vec<usize> {
    let mut all = [0usize; 24];
    // SAFETY: a lista é nossa e tem este tamanho.
    let n = unsafe { RtlCaptureStackBackTrace(1, 24, all.as_mut_ptr(), std::ptr::null_mut()) };
    let base = module_base();
    let size = image_size(base).unwrap_or(0);
    let base = base as usize;
    let of_game = all[..usize::from(n)]
        .iter()
        .filter_map(|at| at.checked_sub(base));
    of_game.filter(|at| *at < size).collect()
}

/// [`callers`] num texto.
pub fn told() -> String {
    text(&callers())
}

fn text(all: &[usize]) -> String {
    let all: Vec<_> = all.iter().map(|at| format!("{at:x}")).collect();
    all.join(" ")
}

/// Um lugar vigiado pode ser gravado milhares de vezes: cada caminho sai uma vez.
fn tell_new() {
    const MOST: usize = 300;
    static SEEN: Mutex<Vec<Vec<usize>>> = Mutex::new(Vec::new());
    let all = callers();
    let key = all[..all.len().min(6)].to_vec();
    let mut seen = SEEN.lock().unwrap_or_else(PoisonError::into_inner);
    if seen.contains(&key) || seen.len() > MOST {
        return;
    }
    seen.push(key);
    drop(seen);
    if let Some(say) = SAY.get() {
        say(&text(&all));
    }
}

type Handler = unsafe extern "system" fn(*const [*mut u8; 2]) -> i32;

unsafe extern "system" fn seen(about: *const [*mut u8; 2]) -> i32 {
    // SAFETY: o Windows passa a exceção e o estado da linha de execução, válidos até voltar.
    unsafe {
        let [what, state] = *about;
        let happened = state.add(HAPPENED).cast::<u64>();
        if what.cast::<u32>().read() != SINGLE_STEP || happened.read() & 1 == 0 {
            return 0;
        }
        happened.write(0);
    }
    tell_new();
    -1
}

/// Vigia `at` em todas as linhas de execução de agora; 0 = para. `say` recebe cada caminho novo por onde ele foi gravado; vale o primeiro.
pub fn watch(at: u64, reads: bool, say: fn(&str)) -> usize {
    let _ = SAY.set(say);
    static ONCE: Once = Once::new();
    // SAFETY: só nos testes; a função fica no lugar enquanto o jogo existir.
    ONCE.call_once(|| unsafe {
        AddVectoredExceptionHandler(1, seen);
    });
    let mut done = 0;
    // SAFETY: estruturas nossas, do tamanho que o Windows espera; cada linha de execução fica parada só enquanto se troca o registrador.
    unsafe {
        let all = CreateToolhelp32Snapshot(4, 0);
        let mut entry: Entry = std::mem::zeroed();
        entry.size = size_of::<Entry>() as u32;
        let mut more = Thread32First(all, &mut entry);
        while more != 0 {
            if entry.process == GetCurrentProcessId() && entry.thread != GetCurrentThreadId() {
                let thread = OpenThread(ACCESS, 0, entry.thread);
                if !thread.is_null() {
                    let mut state = Context([0; 1232]);
                    state.0[FLAGS..FLAGS + 4].copy_from_slice(&DEBUG_REGISTERS.to_le_bytes());
                    SuspendThread(thread);
                    if GetThreadContext(thread, &mut state) != 0 {
                        let control = match (at, reads) {
                            (0, _) => 0,
                            (_, true) => ALL_OF_4,
                            _ => WRITES_OF_4,
                        };
                        state.0[WATCHED..WATCHED + 8].copy_from_slice(&at.to_le_bytes());
                        state.0[CONTROL..CONTROL + 8].copy_from_slice(&control.to_le_bytes());
                        done += usize::from(SetThreadContext(thread, &state) != 0);
                    }
                    ResumeThread(thread);
                    CloseHandle(thread);
                }
            }
            more = Thread32Next(all, &mut entry);
        }
        CloseHandle(all);
    }
    done
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn it_says_who_called_and_who_wrote() {
        assert!(!callers().is_empty(), "este teste é o próprio executável");
        assert!(
            told()
                .split(' ')
                .all(|at| usize::from_str_radix(at, 16).is_ok())
        );

        static HEARD: Mutex<Vec<String>> = Mutex::new(Vec::new());
        let place = std::sync::Arc::new(std::sync::atomic::AtomicU32::new(0));
        let (go, wait) = std::sync::mpsc::channel::<()>();
        let there = place.clone();
        // A linha que grava já tem de existir: só as de agora são vigiadas.
        let writes = std::thread::spawn(move || {
            wait.recv().unwrap();
            there.store(7, std::sync::atomic::Ordering::SeqCst);
        });
        let at = place.as_ptr() as u64;
        assert!(watch(at, false, |t| HEARD.lock().unwrap().push(t.into())) > 0);
        go.send(()).unwrap();
        writes.join().unwrap();
        watch(0, false, |_| {});
        assert_eq!(HEARD.lock().unwrap().len(), 1);
    }
}
