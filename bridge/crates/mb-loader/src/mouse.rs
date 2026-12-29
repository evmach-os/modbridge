//! Um mouse que só este jogo vê: o ponteiro do Windows, e o mouse da pessoa, ficam onde estão. Serve ao laser dos menus em VR.
//!
//! O jogo pergunta de dois jeitos, e os dois são respondidos: onde o ponteiro está (`GetCursorPos`) e o que o mouse fez
//! (`WM_INPUT` com `GetRawInputData`, e `GetAsyncKeyState` para o botão). Também recebe os avisos comuns da janela.

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicU64, AtomicUsize, Ordering::*};
use std::sync::{Mutex, PoisonError};

use windows_sys::Win32::Foundation::{HWND, POINT, RECT};
use windows_sys::Win32::Graphics::Gdi::ClientToScreen;
use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryA};
use windows_sys::Win32::UI::Input::{RAWINPUT, RAWINPUTHEADER, RID_HEADER, RID_INPUT};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    GetClientRect, PostMessageW, WM_INPUT, WM_LBUTTONDOWN, WM_LBUTTONUP, WM_MOUSEMOVE,
};

use crate::hooks::InlineHook;

type Where = unsafe extern "system" fn(*mut POINT) -> i32;
type Put = unsafe extern "system" fn(i32, i32) -> i32;
type Key = unsafe extern "system" fn(i32) -> i16;
type Raw = unsafe extern "system" fn(*mut c_void, u32, *mut c_void, *mut u32, u32) -> u32;

/// Os avisos nossos têm estes números no lugar de um de verdade, que é um endereço.
const OURS: usize = 0x4D42_0000;
const SLOTS: usize = 256;
const LEFT_DOWN: u32 = 1;
const LEFT_UP: u32 = 2;

static ON: AtomicBool = AtomicBool::new(false);
static DOWN: AtomicBool = AtomicBool::new(false);
/// O ponteiro na tela: x nos 32 bits altos.
static AT: AtomicU64 = AtomicU64::new(0);
/// O que cada aviso nosso diz: quanto andou (dois números de 16 bits) e que botão mudou.
static SAID: [AtomicU64; SLOTS] = [const { AtomicU64::new(0) }; SLOTS];
static NEXT: AtomicUsize = AtomicUsize::new(0);
static REAL_WHERE: AtomicUsize = AtomicUsize::new(0);
static REAL_PUT: AtomicUsize = AtomicUsize::new(0);
static REAL_KEY: AtomicUsize = AtomicUsize::new(0);
static REAL_RAW: AtomicUsize = AtomicUsize::new(0);
static HOOKS: Mutex<Vec<InlineHook>> = Mutex::new(Vec::new());
static LAST: Mutex<Last> = Mutex::new(Last {
    at: None,
    down: false,
});

struct Last {
    at: Option<(i32, i32)>,
    down: bool,
}

/// Uma vez, antes do primeiro [`show`].
pub fn install() -> Result<(), String> {
    let mut hooks = HOOKS.lock().unwrap_or_else(PoisonError::into_inner);
    if !hooks.is_empty() {
        return Ok(());
    }
    let all = [
        (c"GetCursorPos", place as Where as usize, &REAL_WHERE),
        (c"SetCursorPos", put as Put as usize, &REAL_PUT),
        (c"GetAsyncKeyState", key as Key as usize, &REAL_KEY),
        (c"GetRawInputData", raw as Raw as usize, &REAL_RAW),
    ];
    for (name, detour, real) in all {
        // SAFETY: nomes terminados em zero; a user32 fica carregada. Cada desvio tem a assinatura da função.
        unsafe {
            let library = LoadLibraryA(c"user32.dll".as_ptr().cast());
            let target = GetProcAddress(library, name.as_ptr().cast());
            let target = target.ok_or_else(|| format!("não achei {name:?}"))? as usize;
            let mut hook = InlineHook::new(target, detour).map_err(|e| e.to_string())?;
            real.store(hook.trampoline(), Release);
            hook.install().map_err(|e| e.to_string())?;
            hooks.push(hook);
        }
    }
    Ok(())
}

/// `window` = o número da janela do jogo (`HWND`). O ponteiro em `at` (0 a 1 na área da janela) e o botão esquerdo. `None` em `at` = onde já estava.
pub fn show(window: usize, at: Option<[f32; 2]>, down: bool) {
    let handle = window as HWND;
    let mut last = LAST.lock().unwrap_or_else(PoisonError::into_inner);
    let mut client = RECT::default();
    // SAFETY: o Windows confere a janela.
    if unsafe { GetClientRect(handle, &mut client) } == 0 {
        return;
    }
    let size = (client.right.max(1), client.bottom.max(1));
    let to = match (at, last.at) {
        (Some([x, y]), _) => (inside(x, size.0), inside(y, size.1)),
        (None, Some(at)) => at,
        (None, None) => return,
    };
    let mut point = POINT { x: to.0, y: to.1 };
    // SAFETY: o mesmo.
    unsafe { ClientToScreen(handle, &mut point) };
    AT.store(pack(point.x, point.y), Release);
    ON.store(true, Release);
    DOWN.store(down, Release);
    let from = last.at.unwrap_or((to.0 - 1, to.1));
    let by = (to.0 - from.0, to.1 - from.1);
    let button = match (last.down, down) {
        (false, true) => LEFT_DOWN,
        (true, false) => LEFT_UP,
        _ => 0,
    };
    (last.at, last.down) = (Some(to), down);
    if by == (0, 0) && button == 0 {
        return;
    }
    let slot = NEXT.fetch_add(1, Relaxed) % SLOTS;
    SAID[slot].store(told(by, button), Release);
    let place = ((to.1 as u32) << 16 | (to.0 as u32 & 0xFFFF)) as isize;
    let post = |message, w| {
        // SAFETY: a janela é deste processo, e os avisos não levam endereço nenhum.
        unsafe { PostMessageW(handle, message, w, place) };
    };
    if by != (0, 0) {
        post(WM_MOUSEMOVE, usize::from(down));
    }
    match button {
        LEFT_DOWN => post(WM_LBUTTONDOWN, 1),
        LEFT_UP => post(WM_LBUTTONUP, 0),
        _ => {}
    }
    // `RIM_INPUT` (0) diria que a janela está na frente; o Windows então soltaria um aviso que não é dele.
    // SAFETY: quem pergunta o que há neste aviso é respondido por `raw`.
    unsafe { PostMessageW(handle, WM_INPUT, 1, (OURS + slot) as isize) };
}

/// O mouse volta a ser o da pessoa.
pub fn hide(window: usize) {
    if ON.load(Acquire) {
        let down = {
            let last = LAST.lock().unwrap_or_else(PoisonError::into_inner);
            last.down
        };
        if down {
            show(window, None, false);
        }
        ON.store(false, Release);
        DOWN.store(false, Release);
        LAST.lock().unwrap_or_else(PoisonError::into_inner).at = None;
    }
}

fn inside(part: f32, size: i32) -> i32 {
    ((part.clamp(0.0, 1.0) * size as f32) as i32).min(size - 1)
}

fn pack(x: i32, y: i32) -> u64 {
    u64::from(x.cast_unsigned()) << 32 | u64::from(y.cast_unsigned())
}

fn unpack(v: u64) -> (i32, i32) {
    (((v >> 32) as u32).cast_signed(), (v as u32).cast_signed())
}

fn told((x, y): (i32, i32), button: u32) -> u64 {
    let small = |v: i32| u64::from((v.clamp(-32000, 32000) as i16).cast_unsigned());
    small(x) << 32 | small(y) << 16 | u64::from(button)
}

/// De volta: quanto andou, e que botão mudou.
fn heard(v: u64) -> ((i32, i32), u32) {
    let small = |v: u64| i32::from((v as u16).cast_signed());
    ((small(v >> 32), small(v >> 16)), v as u32 & 0xFFFF)
}

unsafe extern "system" fn place(out: *mut POINT) -> i32 {
    if ON.load(Acquire) && !out.is_null() {
        let (x, y) = unpack(AT.load(Acquire));
        // SAFETY: o espaço que o jogo deu.
        unsafe { out.write(POINT { x, y }) };
        return 1;
    }
    // SAFETY: o original foi guardado antes do gancho, com esta assinatura.
    unsafe { std::mem::transmute::<usize, Where>(REAL_WHERE.load(Acquire))(out) }
}

unsafe extern "system" fn put(x: i32, y: i32) -> i32 {
    if ON.load(Acquire) {
        // O jogo põe o ponteiro no meio ao abrir um menu: não o da pessoa.
        return 1;
    }
    // SAFETY: o mesmo de `place`.
    unsafe { std::mem::transmute::<usize, Put>(REAL_PUT.load(Acquire))(x, y) }
}

/// `VK_LBUTTON`, com o bit de cima do "está apertado".
unsafe extern "system" fn key(code: i32) -> i16 {
    if code == 1 && ON.load(Acquire) {
        return if DOWN.load(Acquire) { i16::MIN } else { 0 };
    }
    // SAFETY: o mesmo de `place`.
    unsafe { std::mem::transmute::<usize, Key>(REAL_KEY.load(Acquire))(code) }
}

unsafe extern "system" fn raw(
    from: *mut c_void,
    what: u32,
    out: *mut c_void,
    size: *mut u32,
    header: u32,
) -> u32 {
    let slot = (from as usize).wrapping_sub(OURS);
    if slot >= SLOTS {
        // SAFETY: o mesmo de `place`.
        return unsafe {
            std::mem::transmute::<usize, Raw>(REAL_RAW.load(Acquire))(from, what, out, size, header)
        };
    }
    let needed = match what {
        RID_INPUT => size_of::<RAWINPUT>(),
        RID_HEADER => size_of::<RAWINPUTHEADER>(),
        _ => return u32::MAX,
    };
    if size.is_null() {
        return u32::MAX;
    }
    let all = answer(SAID[slot].load(Acquire));
    // SAFETY: o tamanho e o espaço são os que o jogo deu; só se escreve o que cabe.
    unsafe {
        if out.is_null() {
            size.write(needed as u32);
            return 0;
        }
        if (size.read() as usize) < needed {
            size.write(needed as u32);
            return u32::MAX;
        }
        std::ptr::copy_nonoverlapping((&raw const all).cast::<u8>(), out.cast(), needed);
    }
    needed as u32
}

/// `RIM_TYPEMOUSE` é zero, e `MOUSE_MOVE_RELATIVE` também.
fn answer(said: u64) -> RAWINPUT {
    let ((x, y), button) = heard(said);
    let mut all = RAWINPUT::default();
    all.header.dwSize = size_of::<RAWINPUT>() as u32;
    // Uma alça que não é de nenhum mouse de verdade, e não é nula.
    all.header.hDevice = OURS as *mut c_void;
    all.data.mouse.lLastX = x;
    all.data.mouse.lLastY = y;
    all.data.mouse.Anonymous.ulButtons = button;
    all
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_is_told_is_what_is_heard() {
        for (by, button) in [((0, 0), 0), ((-3, 7), LEFT_DOWN), ((1200, -800), LEFT_UP)] {
            assert_eq!(heard(told(by, button)), (by, button));
        }
        for at in [(0, 0), (-1920, 30), (2559, 1439)] {
            assert_eq!(unpack(pack(at.0, at.1)), at);
        }
        assert_eq!(
            [inside(1.0, 2560), inside(-3.0, 10), inside(0.5, 100)],
            [2559, 0, 50]
        );
    }

    #[test]
    fn a_question_about_ours_is_answered_in_the_two_usual_steps() {
        SAID[7].store(told((5, -6), LEFT_DOWN), Release);
        let from = (OURS + 7) as *mut c_void;
        let head = size_of::<RAWINPUTHEADER>() as u32;
        let (mut size, mut out) = (0u32, RAWINPUT::default());
        // SAFETY: o espaço tem o tamanho informado.
        unsafe {
            assert_eq!(
                raw(from, RID_INPUT, std::ptr::null_mut(), &mut size, head),
                0
            );
            assert_eq!(size as usize, size_of::<RAWINPUT>());
            assert_eq!(
                raw(from, RID_INPUT, (&raw mut out).cast(), &mut size, head),
                size
            );
            let mouse = out.data.mouse;
            assert_eq!((mouse.lLastX, mouse.lLastY), (5, -6));
            assert_eq!(mouse.Anonymous.ulButtons, LEFT_DOWN);
            size = 3;
            assert_eq!(
                raw(from, RID_INPUT, (&raw mut out).cast(), &mut size, head),
                u32::MAX
            );
        }
    }
}
