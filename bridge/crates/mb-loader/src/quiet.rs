//! O teclado, o mouse e o controle ficam com o menu do ModBridge enquanto ele está aberto, e o jogo não os vê.
//!
//! - Vale por um prazo curto, que quem usa renova ([`keep`]). Se a thread do menu parar por qualquer motivo, o jogo volta a receber tudo
//!   sozinho em [`LEASE`].
//! - Uma tecla que o jogo viu descer ele vê subir: ninguém fica andando sozinho.
//! - Shift, e o Tab com ele, sempre passam: são de quem abre a sobreposição da Steam.
//! - Os ganchos só entram na primeira vez, e fechado custam uma leitura cada um.

use std::cell::Cell;
use std::ffi::c_void;
use std::sync::atomic::{AtomicU64, AtomicUsize, Ordering::*};
use std::sync::{Mutex, OnceLock, PoisonError};
use std::time::Duration;

use windows_sys::Win32::Foundation::POINT;
use windows_sys::Win32::System::LibraryLoader::{GetModuleHandleA, GetProcAddress, LoadLibraryA};
use windows_sys::Win32::System::SystemInformation::GetTickCount64;
use windows_sys::Win32::UI::Input::{RAWINPUT, RID_INPUT, RIM_TYPEKEYBOARD, RIM_TYPEMOUSE};

use crate::hooks::InlineHook;

/// Sem renovar, tudo volta ao jogo depois disto.
pub const LEASE: Duration = Duration::from_millis(500);

const SHIFT: [i32; 3] = [0x10, 0xA0, 0xA1];
const TAB: i32 = 0x09;

/// Até quando vale. Zero = é tudo do jogo.
static UNTIL: AtomicU64 = AtomicU64::new(0);
/// O ponteiro quando começou, que o jogo segue vendo.
static AT: AtomicU64 = AtomicU64::new(0);
static HOOKS: Mutex<Vec<InlineHook>> = Mutex::new(Vec::new());
/// O controle comum, em cada versão do Windows que o jogo já tenha carregado: pelo nome, e pelo número que também dá o botão do meio.
static PADS: [AtomicUsize; 8] = [const { AtomicUsize::new(0) }; 8];
const PAD_LIBRARIES: [&std::ffi::CStr; 4] = [
    c"xinput1_4.dll",
    c"xinput1_3.dll",
    c"xinput9_1_0.dll",
    c"xinput1_2.dll",
];
const WITH_GUIDE: usize = 100;

const COUNT: usize = 7;
static REAL: [AtomicUsize; COUNT] = [const { AtomicUsize::new(0) }; COUNT];
const ASYNC: usize = 0;
const STATE: usize = 1;
const BOARD: usize = 2;
const WHERE: usize = 3;
const PUT: usize = 4;
const DATA: usize = 5;
const BUFFER: usize = 6;

/// O número do pacote e, depois dele, os 12 bytes do controle.
type Pad = unsafe extern "system" fn(u32, *mut [u32; 4]) -> u32;
type Key = unsafe extern "system" fn(i32) -> i16;
type Board = unsafe extern "system" fn(*mut u8) -> i32;
type Where = unsafe extern "system" fn(*mut POINT) -> i32;
type Put = unsafe extern "system" fn(i32, i32) -> i32;
type Data = unsafe extern "system" fn(*mut c_void, u32, *mut c_void, *mut u32, u32) -> u32;
type Buffer = unsafe extern "system" fn(*mut RAWINPUT, *mut u32, u32) -> u32;

thread_local! {
    /// Quem pergunta agora somos nós: a resposta é a de verdade.
    static OURS: Cell<bool> = const { Cell::new(false) };
}

fn now() -> u64 {
    // SAFETY: sem argumentos.
    unsafe { GetTickCount64() }
}

/// O jogo não deve ver a entrada agora?
pub fn on() -> bool {
    let until = UNTIL.load(Acquire);
    until != 0 && now() < until && !OURS.get()
}

/// Renova o prazo. O erro da primeira vez diz que parte o jogo ainda vê; o resto vale assim mesmo.
pub fn keep() -> Result<(), String> {
    static MADE: OnceLock<Result<(), String>> = OnceLock::new();
    let made = MADE.get_or_init(install).clone();
    if UNTIL.load(Acquire) == 0 {
        let mut at = POINT::default();
        // SAFETY: destino nosso.
        really(|| unsafe { windows_sys::Win32::UI::WindowsAndMessaging::GetCursorPos(&mut at) });
        let [x, y] = [at.x, at.y].map(|v| u64::from(v.cast_unsigned()));
        AT.store(x << 32 | y, Release);
    }
    UNTIL.store(now() + LEASE.as_millis() as u64, Release);
    made
}

/// Tudo volta ao jogo já.
pub fn give_back() {
    UNTIL.store(0, Release);
}

/// O que `f` perguntar ao Windows tem a resposta de verdade.
pub fn really<T>(f: impl FnOnce() -> T) -> T {
    struct Back(bool);
    impl Drop for Back {
        fn drop(&mut self) {
            OURS.set(self.0);
        }
    }
    let _back = Back(OURS.replace(true));
    f()
}

/// Esta tecla passa mesmo com o menu aberto? `shift`: ele está apertado.
pub fn passes(code: i32, shift: bool) -> bool {
    SHIFT.contains(&code) || code == TAB && shift
}

fn install() -> Result<(), String> {
    let all: [(&std::ffi::CStr, usize); COUNT] = [
        (c"GetAsyncKeyState", async_state as Key as usize),
        (c"GetKeyState", state as Key as usize),
        (c"GetKeyboardState", board as Board as usize),
        (c"GetCursorPos", place as Where as usize),
        (c"SetCursorPos", put as Put as usize),
        (c"GetRawInputData", data as Data as usize),
        (c"GetRawInputBuffer", buffer as Buffer as usize),
    ];
    let mut failed = Vec::new();
    for ((name, detour), real) in all.into_iter().zip(&REAL) {
        // SAFETY: nomes terminados em zero; a user32 nunca sai da memória; cada desvio tem a assinatura da função dele, e o original é
        // guardado antes da troca.
        let made = unsafe {
            let library = LoadLibraryA(c"user32.dll".as_ptr().cast());
            GetProcAddress(library, name.as_ptr().cast())
                .ok_or_else(|| "não existe".to_string())
                .and_then(|target| {
                    let mut hook =
                        InlineHook::new(target as usize, detour).map_err(|e| e.to_string())?;
                    real.store(hook.trampoline(), Release);
                    hook.install().map_err(|e| e.to_string())?;
                    Ok(hook)
                })
        };
        match made {
            Ok(hook) => (HOOKS.lock().unwrap_or_else(PoisonError::into_inner)).push(hook),
            Err(e) => failed.push(format!("{}: {e}", name.to_string_lossy())),
        }
    }
    let pads: [Pad; 8] = [
        pad::<0>, pad::<1>, pad::<2>, pad::<3>, pad::<4>, pad::<5>, pad::<6>, pad::<7>,
    ];
    for (i, (detour, real)) in pads.into_iter().zip(&PADS).enumerate() {
        // SAFETY: como acima; só as que já estão no processo, e o XInput nunca é solto por quem o usa.
        unsafe {
            let library = GetModuleHandleA(PAD_LIBRARIES[i / 2].as_ptr().cast());
            let name = if i % 2 == 0 {
                c"XInputGetState".as_ptr().cast()
            } else {
                std::ptr::without_provenance(WITH_GUIDE)
            };
            if library.is_null() {
                continue;
            }
            let Some(target) = GetProcAddress(library, name) else {
                continue;
            };
            let hook = InlineHook::new(target as usize, detour as usize).and_then(|mut hook| {
                real.store(hook.trampoline(), Release);
                hook.install().map(|()| hook)
            });
            match hook {
                Ok(hook) => (HOOKS.lock().unwrap_or_else(PoisonError::into_inner)).push(hook),
                Err(e) => failed.push(format!("controle: {e}")),
            }
        }
    }
    if failed.is_empty() {
        Ok(())
    } else {
        Err(failed.join("; "))
    }
}

macro_rules! real {
    ($at:ident as $ty:ty) => {
        std::mem::transmute::<usize, $ty>(REAL[$at].load(Acquire))
    };
}

/// # Safety
/// O original de `at` já está guardado, e é um [`Key`].
unsafe fn key<const AT: usize>(code: i32) -> i16 {
    // SAFETY: contrato.
    let ask = |code| unsafe { real!(AT as Key)(code) };
    if on() && !passes(code, code == TAB && ask(SHIFT[0]) < 0) {
        return 0;
    }
    ask(code)
}

// SAFETY: (de todos os desvios) o original foi guardado antes do gancho, com a mesma assinatura; os argumentos são os do jogo.

unsafe extern "system" fn async_state(code: i32) -> i16 {
    unsafe { key::<ASYNC>(code) }
}

unsafe extern "system" fn state(code: i32) -> i16 {
    unsafe { key::<STATE>(code) }
}

unsafe extern "system" fn board(out: *mut u8) -> i32 {
    unsafe {
        let done = real!(BOARD as Board)(out);
        if done != 0 && !out.is_null() && on() {
            let shift = *out.add(SHIFT[0] as usize) & 0x80 != 0;
            for code in (0..256).filter(|c| !passes(*c, shift)) {
                // O bit de baixo é o do Caps Lock, que não é um aperto.
                *out.add(code as usize) &= 0x7F;
            }
        }
        done
    }
}

unsafe extern "system" fn place(out: *mut POINT) -> i32 {
    unsafe {
        let done = real!(WHERE as Where)(out);
        if done != 0 && !out.is_null() && on() {
            let at = AT.load(Acquire);
            let [x, y] = [(at >> 32) as u32, at as u32].map(u32::cast_signed);
            out.write(POINT { x, y });
        }
        done
    }
}

unsafe extern "system" fn put(x: i32, y: i32) -> i32 {
    if on() {
        // O jogo prende o ponteiro no meio da tela a cada quadro: agora ele é do menu.
        return 1;
    }
    unsafe { real!(PUT as Put)(x, y) }
}

unsafe extern "system" fn data(
    from: *mut c_void,
    what: u32,
    out: *mut c_void,
    size: *mut u32,
    header: u32,
) -> u32 {
    unsafe {
        let read = real!(DATA as Data)(from, what, out, size, header);
        let whole = read != u32::MAX && read as usize >= size_of::<RAWINPUT>();
        let small = read != u32::MAX && read as usize >= 40;
        if what == RID_INPUT && !out.is_null() && (whole || small) && on() {
            hush(out.cast(), read as usize);
        }
        read
    }
}

unsafe extern "system" fn buffer(out: *mut RAWINPUT, size: *mut u32, header: u32) -> u32 {
    unsafe {
        let count = real!(BUFFER as Buffer)(out, size, header);
        if out.is_null() || count == u32::MAX || !on() {
            return count;
        }
        if cfg!(target_pointer_width = "32") {
            // Num jogo de 32 bits o Windows deixa um espaço que as estruturas não dizem: melhor não entregar nada.
            return 0;
        }
        let mut at = out.cast::<u8>();
        for _ in 0..count {
            let long = (*at.cast::<RAWINPUT>()).header.dwSize as usize;
            hush(at.cast(), long);
            at = at.add(long.next_multiple_of(8));
        }
        count
    }
}

unsafe extern "system" fn pad<const AT: usize>(user: u32, out: *mut [u32; 4]) -> u32 {
    unsafe {
        let real = std::mem::transmute::<usize, Pad>(PADS[AT].load(Acquire));
        let result = real(user, out);
        if result == 0 && !out.is_null() && on() {
            // Parado, e com um número novo de pacote: o jogo vê que tudo foi solto.
            let packet = (*out)[0].wrapping_add(1);
            out.write([packet, 0, 0, 0]);
        }
        result
    }
}

/// Uma entrada que não é do jogo vira algo que não faz nada: a tecla que desceu diz que subiu, e o mouse não andou.
///
/// # Safety
/// `raw` aponta para `size` bytes de um `RAWINPUT` inteiro do tipo que o cabeçalho diz.
unsafe fn hush(raw: *mut RAWINPUT, size: usize) {
    const UP: u16 = 1;
    /// Os bits de "soltou" dos cinco botões do mouse.
    const BUTTONS_UP: u16 = 0x0002 | 0x0008 | 0x0020 | 0x0080 | 0x0200;
    const KEY_UP: u32 = 0x0101;
    let begins = std::mem::offset_of!(RAWINPUT, data);
    // SAFETY: contrato; cada parte só é tocada se couber.
    unsafe {
        let kind = (*raw).header.dwType;
        if kind == RIM_TYPEKEYBOARD && size >= begins + size_of_val(&(*raw).data.keyboard) {
            let key = &raw mut (*raw).data.keyboard;
            let code = i32::from((*key).VKey);
            let shift = really(|| real!(ASYNC as Key)(SHIFT[0])) < 0;
            if !passes(code, shift) {
                (*key).Flags |= UP;
                (*key).Message = KEY_UP;
            }
        } else if kind == RIM_TYPEMOUSE && size >= begins + size_of_val(&(*raw).data.mouse) {
            let mouse = &raw mut (*raw).data.mouse;
            (*mouse).usFlags = 0;
            ((*mouse).lLastX, (*mouse).lLastY) = (0, 0);
            (*mouse).Anonymous.Anonymous.usButtonFlags &= BUTTONS_UP;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows_sys::Win32::UI::Input::KeyboardAndMouse::{
        GetKeyState, GetKeyboardState, SetKeyboardState,
    };
    use windows_sys::Win32::UI::WindowsAndMessaging::{GetCursorPos, SetCursorPos};

    #[test]
    fn shift_and_tab_open_the_overlay_of_the_store() {
        assert!(passes(0x10, true) && passes(0xA0, false) && passes(TAB, true));
        assert!(!passes(TAB, false) && !passes(0x57, true) && !passes(1, false));
    }

    #[test]
    fn a_key_that_goes_down_says_it_went_up_and_the_mouse_stays() {
        let mut raw = RAWINPUT::default();
        raw.header.dwType = RIM_TYPEKEYBOARD;
        raw.data.keyboard.VKey = 0x57;
        REAL[ASYNC]
            .compare_exchange(0, none as Key as usize, SeqCst, SeqCst)
            .ok();
        // SAFETY: estruturas inteiras.
        unsafe {
            hush(&mut raw, size_of::<RAWINPUT>());
            assert_eq!(raw.data.keyboard.Flags & 1, 1);
            raw = RAWINPUT::default();
            raw.header.dwType = RIM_TYPEMOUSE;
            raw.data.mouse.lLastX = 90;
            raw.data.mouse.Anonymous.Anonymous.usButtonFlags = 0x0001 | 0x0002 | 0x0400;
            hush(&mut raw, size_of::<RAWINPUT>());
            assert_eq!(raw.data.mouse.lLastX, 0);
            let left = raw.data.mouse.Anonymous.Anonymous.usButtonFlags;
            assert_eq!(left, 0x0002, "só o soltar passa: nem o aperto, nem a roda");
        }
    }

    unsafe extern "system" fn none(_: i32) -> i16 {
        0
    }

    /// Numa thread só, com o teclado dela: nada é digitado de verdade.
    #[test]
    fn everything_comes_back_even_if_nobody_gives_it_back() {
        // O Backspace: as letras o Windows às vezes não deixa um programa dizer que estão apertadas.
        let w = 0x08usize;
        let mut keys = [0u8; 256];
        (keys[w], keys[0x10], keys[TAB as usize]) = (0x80, 0x80, 0x80);
        // SAFETY: tabelas de 256 teclas; o ponteiro só é lido, e o pedido de mudá-lo é recusado.
        unsafe {
            assert_ne!(SetKeyboardState(keys.as_ptr()), 0);
            assert!(GetKeyState(w as i32) < 0);
            let mut before = POINT::default();
            GetCursorPos(&mut before);
            assert_eq!(keep(), Ok(()));
            assert!(on());
            assert_eq!(GetKeyState(w as i32), 0);
            assert!(GetKeyState(0x10) < 0 && GetKeyState(TAB) < 0);
            let mut seen = [0u8; 256];
            GetKeyboardState(seen.as_mut_ptr());
            assert_eq!((seen[w], seen[0x10]), (0, 0x80));
            assert!(
                really(|| GetKeyState(w as i32)) < 0,
                "o menu vê a de verdade"
            );
            assert_eq!(SetCursorPos(before.x + 300, before.y), 1);
            let mut after = POINT::default();
            really(|| GetCursorPos(&mut after));
            assert!(
                (after.x - before.x).abs() < 200,
                "o ponteiro da pessoa não saltou"
            );
            // Ninguém renova: volta sozinho.
            std::thread::sleep(LEASE + Duration::from_millis(60));
            assert!(!on() && GetKeyState(w as i32) < 0);
            keep().unwrap();
            give_back();
            assert!(!on() && GetKeyState(w as i32) < 0);
        }
    }
}
