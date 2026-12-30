//! Só para teste: o jogo que cai não abre o relator de erros dele, que junta dados da pessoa e do computador para mandar ao fabricante. No
//! lugar, um despejo mínimo fica numa pasta nossa: as threads, a pilha delas e os módulos.
//!
//! No jogo da pessoa ninguém chama isto: ali o relator continua como o fabricante o fez.

use std::ffi::{CStr, CString, c_char, c_void};
use std::os::windows::io::AsRawHandle;
use std::path::PathBuf;
use std::sync::OnceLock;
use std::sync::atomic::{AtomicUsize, Ordering::*};

use windows_sys::Win32::System::Diagnostics::Debug::{
    MINIDUMP_EXCEPTION_INFORMATION, MiniDumpNormal, MiniDumpWithIndirectlyReferencedMemory,
    MiniDumpWriteDump,
};
use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};
use windows_sys::Win32::System::Threading::{
    GetCurrentProcess, GetCurrentProcessId, GetCurrentThreadId,
};

use crate::filelog::FileLog;
use crate::hooks::InlineHook;

/// O começo de `SHELLEXECUTEINFO`; o resto não interessa.
#[repr(C)]
struct Ask<T> {
    size: u32,
    mask: u32,
    window: *mut c_void,
    verb: *const T,
    file: *const T,
    parameters: *const T,
}

type Shell<T> = unsafe extern "system" fn(*mut Ask<T>) -> i32;
#[rustfmt::skip]
type Create<T> = unsafe extern "system" fn(
    *const T, *mut T, *const c_void, *const c_void, i32, u32, *const c_void, *const T, *const c_void, *mut c_void,
) -> i32;

struct Keeper {
    program: &'static str,
    folder: PathBuf,
    log: FileLog,
    place: fn(&str) -> Option<usize>,
}

static KEEPER: OnceLock<Keeper> = OnceLock::new();
static GO: [AtomicUsize; 4] = [const { AtomicUsize::new(0) }; 4];

/// Letras de um texto do Windows, dos dois tipos.
trait Letter: Copy {
    /// # Safety
    /// `at` é nulo ou um texto terminado em zero.
    unsafe fn text(at: *const Self) -> String;
}

impl Letter for u16 {
    unsafe fn text(at: *const u16) -> String {
        if at.is_null() {
            return String::new();
        }
        // SAFETY: contrato.
        unsafe {
            let len = (0..32_768).take_while(|i| *at.add(*i) != 0).count();
            String::from_utf16_lossy(std::slice::from_raw_parts(at, len))
        }
    }
}

impl Letter for c_char {
    unsafe fn text(at: *const c_char) -> String {
        if at.is_null() {
            return String::new();
        }
        // SAFETY: contrato.
        unsafe { CStr::from_ptr(at) }.to_string_lossy().into_owned()
    }
}

/// O pedido é para abrir `program`? `file` pode vir vazio, com o programa no começo da linha de comando.
fn is_it(program: &str, file: &str, line: &str) -> bool {
    let line = line.trim_start();
    let first = match line.strip_prefix('"') {
        Some(rest) => rest.split('"').next(),
        None => line.split(' ').next(),
    };
    let whole = if file.is_empty() {
        first.unwrap_or_default()
    } else {
        file
    };
    let name = whole.rsplit(['\\', '/']).next().unwrap_or_default();
    name.eq_ignore_ascii_case(program)
}

/// `true` = era o relator, e não é para abrir.
fn stop(file: &str, line: &str) -> bool {
    let Some(keeper) = KEEPER.get().filter(|k| is_it(k.program, file, line)) else {
        return false;
    };
    let exception = (keeper.place)(line);
    // SAFETY: consulta da thread atual.
    let thread = unsafe { GetCurrentThreadId() };
    // Noutra thread: a que caiu pode estar com a pilha no fim.
    let done = std::thread::spawn(move || keep(keeper, thread, exception)).join();
    let said = match done {
        Ok(Ok(path)) => format!("despejo em {}", path.display()),
        Ok(Err(e)) => format!("sem despejo: {e}"),
        Err(_) => "sem despejo".into(),
    };
    keeper.log.last_line(format!(
        "O JOGO CAIU; {} não foi aberto (teste); {said}",
        keeper.program
    ));
    true
}

fn keep(keeper: &Keeper, thread: u32, exception: Option<usize>) -> Result<PathBuf, String> {
    let now = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH);
    let name = format!("queda-{}.dmp", now.map_or(0, |t| t.as_secs()));
    let path = keeper.folder.join(name);
    std::fs::create_dir_all(&keeper.folder).map_err(|e| e.to_string())?;
    let file = std::fs::File::create(&path).map_err(|e| e.to_string())?;
    let about = exception.map(|at| MINIDUMP_EXCEPTION_INFORMATION {
        ThreadId: thread,
        ExceptionPointers: at as *mut _,
        // O Windows lê o endereço como o de outro processo: se estiver errado, falha em vez de cair.
        ClientPointers: 1,
    });
    let write = |about: Option<&MINIDUMP_EXCEPTION_INFORMATION>| {
        // SAFETY: arquivo aberto; o resto é nulo ou vive durante a chamada.
        unsafe {
            MiniDumpWriteDump(
                GetCurrentProcess(),
                GetCurrentProcessId(),
                file.as_raw_handle(),
                MiniDumpNormal | MiniDumpWithIndirectlyReferencedMemory,
                about.map_or(std::ptr::null(), |a| a),
                std::ptr::null(),
                std::ptr::null(),
            ) != 0
        }
    };
    if write(about.as_ref()) || (about.is_some() && write(None)) {
        return Ok(path);
    }
    Err(std::io::Error::last_os_error().to_string())
}

fn original<F: Copy>(which: usize) -> F {
    const { assert!(size_of::<F>() == size_of::<usize>()) };
    let at = GO[which].load(Acquire);
    // SAFETY: gravado antes de o desvio valer, com o caminho para a função que ele trocou.
    unsafe { std::mem::transmute_copy(&at) }
}

unsafe extern "system" fn shell<T: Letter, const N: usize>(ask: *mut Ask<T>) -> i32 {
    // SAFETY: os argumentos são de quem chamou, repassados sem mudança.
    unsafe {
        if let Some(a) = ask.as_ref()
            && stop(&T::text(a.file), &T::text(a.parameters))
        {
            return 0;
        }
        original::<Shell<T>>(N)(ask)
    }
}

#[rustfmt::skip]
unsafe extern "system" fn create<T: Letter, const N: usize>(
    file: *const T, line: *mut T, a: *const c_void, b: *const c_void, c: i32, d: u32, e: *const c_void, f: *const T, g: *const c_void, h: *mut c_void,
) -> i32 {
    // SAFETY: os argumentos são de quem chamou, repassados sem mudança.
    unsafe {
        if stop(&T::text(file), &T::text(line)) {
            return 0;
        }
        original::<Create<T>>(N)(file, line, a, b, c, d, e, f, g, h)
    }
}

/// Daqui em diante este processo não abre `program`; quando tentar, o despejo vai para `folder`. `place` tira da linha de comando do relator o
/// endereço dos dados da exceção, se o jogo o passar.
pub fn instead_of(
    program: &'static str,
    folder: PathBuf,
    log: &FileLog,
    place: fn(&str) -> Option<usize>,
) -> Result<(), String> {
    let keeper = Keeper {
        program,
        folder,
        log: log.clone(),
        place,
    };
    KEEPER.set(keeper).map_err(|_| "já está ligado")?;
    let all = [
        (
            "shell32.dll",
            "ShellExecuteExW",
            shell::<u16, 0> as *const () as usize,
        ),
        (
            "shell32.dll",
            "ShellExecuteExA",
            shell::<c_char, 1> as *const () as usize,
        ),
        (
            "kernel32.dll",
            "CreateProcessW",
            create::<u16, 2> as *const () as usize,
        ),
        (
            "kernel32.dll",
            "CreateProcessA",
            create::<c_char, 3> as *const () as usize,
        ),
    ];
    for (n, (dll, name, ours)) in all.into_iter().enumerate() {
        let wide: Vec<u16> = dll.encode_utf16().chain([0]).collect();
        let text = CString::new(name).map_err(|e| e.to_string())?;
        // SAFETY: DLLs do Windows, nunca soltas; o desvio tem a assinatura da função trocada.
        unsafe {
            let at = GetProcAddress(LoadLibraryW(wide.as_ptr()), text.as_ptr().cast());
            let at = at.ok_or_else(|| format!("não achei {name}"))? as usize;
            let mut hook = InlineHook::new(at, ours).map_err(|e| format!("{name}: {e}"))?;
            GO[n].store(hook.trampoline(), Release);
            hook.install().map_err(|e| format!("{name}: {e}"))?;
            std::mem::forget(hook);
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_the_reporter_is_stopped() {
        for (file, line) in [
            (".\\CrashReport.exe", "7ff7 0 2f3c"),
            ("C:\\Um jogo\\crashreport.EXE", ""),
            ("", "\"C:\\Um jogo\\CrashReport.exe\" 1 2"),
            ("", "CrashReport.exe 1"),
        ] {
            assert!(is_it("CrashReport.exe", file, line), "{file} {line}");
        }
        for (file, line) in [
            ("C:\\jogo.exe", "CrashReport.exe"),
            ("", "jogo.exe CrashReport.exe"),
            ("NaoCrashReport.exe", ""),
            ("", ""),
        ] {
            assert!(!is_it("CrashReport.exe", file, line), "{file} {line}");
        }
    }
}
