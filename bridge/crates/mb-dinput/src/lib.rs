//! # mb-dinput
//!
//! O movimento do mouse, contagem por contagem, num jogo que o lê pelo DirectInput 8. O jogo segue recebendo tudo como antes: aqui só
//! se anota o que passou. Pedir o mouse ao Windows por fora (Raw Input) o tiraria do DirectInput, que usa o mesmo caminho e só há um
//! por processo.

#![cfg(windows)]

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicI32, AtomicU64, AtomicUsize, Ordering::*};
use std::sync::{Mutex, PoisonError};

use mb_loader::hooks::InlineHook;
use mb_loader::quiet;
use windows::Win32::Devices::HumanInterfaceDevice::{
    DIDEVICEOBJECTDATA, DIGDD_PEEK, DIMOUSESTATE, DIMOUSESTATE2, GUID_SysMouse,
};
use windows::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};
use windows::Win32::System::SystemInformation::GetSystemDirectoryW;
use windows::core::{GUID, PCWSTR, s};

type Hr = i32;
type Raw = *mut c_void;

/// Os lugares das funções nas tabelas do DirectInput 8.
const CREATE_DEVICE: usize = 3;
const STATE: usize = 9;
const EVENTS: usize = 10;

static HOOKS: Mutex<Vec<InlineHook>> = Mutex::new(Vec::new());
static CREATE: AtomicUsize = AtomicUsize::new(0);
/// As versões ANSI e Unicode têm funções próprias.
static DEVICE: [AtomicUsize; 2] = [const { AtomicUsize::new(0) }; 2];
static READ: [AtomicUsize; 2] = [const { AtomicUsize::new(0) }; 2];
static LIST: [AtomicUsize; 2] = [const { AtomicUsize::new(0) }; 2];
/// O objeto do mouse, para não confundir com o teclado.
static MOUSE: [AtomicUsize; 2] = [const { AtomicUsize::new(0) }; 2];

static MOVED: [AtomicI32; 2] = [const { AtomicI32::new(0) }; 2];
static WHEEL: AtomicI32 = AtomicI32::new(0);
static READS: AtomicU64 = AtomicU64::new(0);
static RIGHT: AtomicBool = AtomicBool::new(false);

/// O que o mouse andou desde a última chamada: para a direita e para baixo é positivo.
pub fn take() -> [i32; 2] {
    [MOVED[0].swap(0, AcqRel), MOVED[1].swap(0, AcqRel)]
}

/// O que a roda girou desde a última chamada, em contagens (120 é um dente): para longe da pessoa é positivo.
pub fn take_wheel() -> i32 {
    WHEEL.swap(0, AcqRel)
}

/// O botão direito está apertado.
pub fn right() -> bool {
    RIGHT.load(Acquire)
}

/// Quantas vezes o jogo já leu o mouse; 0 quer dizer que ele não o lê por aqui.
pub fn reads() -> u64 {
    READS.load(Relaxed)
}

/// Nas provas, sem um mouse de verdade: o que ele anda a cada leitura (direita e baixo positivos) e os botões (1 esquerdo, 2 direito).
/// O jogo o recebe como se fosse o da pessoa. `None` devolve o de verdade.
#[cfg(debug_assertions)]
pub fn pretend(done: Option<[i32; 3]>) {
    *PRETEND.lock().unwrap_or_else(PoisonError::into_inner) = done;
}

/// Nas provas, uma tecla apertada (código `DIK_*` do DirectInput); 0, nenhuma. Vale quando o jogo lê o teclado inteiro de uma vez.
#[cfg(debug_assertions)]
pub fn pretend_key(code: u8) {
    KEY.store(code, Release);
}

/// Nas provas, quantas vezes o jogo leu o teclado: com resposta e sem.
#[cfg(debug_assertions)]
pub fn typed() -> [u32; 2] {
    [TYPED[0].load(Relaxed), TYPED[1].load(Relaxed)]
}

#[cfg(debug_assertions)]
static TYPED: [std::sync::atomic::AtomicU32; 2] =
    [const { std::sync::atomic::AtomicU32::new(0) }; 2];
#[cfg(debug_assertions)]
static KEY: std::sync::atomic::AtomicU8 = std::sync::atomic::AtomicU8::new(0);
#[cfg(debug_assertions)]
static PRETEND: Mutex<Option<[i32; 3]>> = Mutex::new(None);

/// # Safety
/// `out` é um estado de mouse em que se pode escrever.
#[cfg(debug_assertions)]
unsafe fn pretended(out: Raw) -> bool {
    let Some([x, y, buttons]) = *PRETEND.lock().unwrap_or_else(PoisonError::into_inner) else {
        return false;
    };
    let mut state = DIMOUSESTATE {
        lX: x,
        lY: y,
        ..Default::default()
    };
    for (i, button) in state.rgbButtons.iter_mut().take(2).enumerate() {
        *button = if buttons & (1 << i) != 0 { 0x80 } else { 0 };
    }
    // SAFETY: contrato; o outro estado começa por este.
    unsafe { out.cast::<DIMOUSESTATE>().write_unaligned(state) };
    true
}

fn add(x: i32, y: i32) {
    MOVED[0].fetch_add(x, AcqRel);
    MOVED[1].fetch_add(y, AcqRel);
}

/// Passa a acompanhar. Só vale para o que o jogo abrir depois.
pub fn start() -> Result<(), String> {
    // SAFETY: textos terminados em zero.
    let target = unsafe {
        // Pelo caminho inteiro: na pasta do jogo pode haver outra com este nome, que é a entrada do ModBridge.
        let mut path = [0u16; 280];
        let size = GetSystemDirectoryW(Some(&mut path[..260])) as usize;
        for (at, c) in path[size..]
            .iter_mut()
            .zip("\\dinput8.dll\0".encode_utf16())
        {
            *at = c;
        }
        let module =
            LoadLibraryW(PCWSTR(path.as_ptr())).map_err(|_| "o Windows não tem o dinput8")?;
        GetProcAddress(module, s!("DirectInput8Create"))
            .ok_or("o dinput8 não tem DirectInput8Create")?
    };
    // SAFETY: a função pública do DirectInput, com a assinatura do desvio.
    unsafe { enter(target as usize, create as *const () as usize, &CREATE) }
}

/// Entra na função, uma vez só.
///
/// # Safety
/// `detour` tem a assinatura de `target`, que fica carregada até o fim.
unsafe fn enter(target: usize, detour: usize, original: &AtomicUsize) -> Result<(), String> {
    let mut hooks = HOOKS.lock().unwrap_or_else(PoisonError::into_inner);
    if original.load(Acquire) != 0 {
        return Ok(());
    }
    // SAFETY: contrato; o original é guardado antes da troca.
    unsafe {
        let mut hook = InlineHook::new(target, detour).map_err(|e| format!("DirectInput: {e}"))?;
        original.store(hook.trampoline(), Release);
        if let Err(e) = hook.install() {
            original.store(0, Release);
            return Err(format!("DirectInput: {e}"));
        }
        hooks.push(hook);
    }
    Ok(())
}

/// # Safety
/// `object` é um objeto vivo do DirectInput.
unsafe fn method(object: Raw, index: usize) -> usize {
    // SAFETY: contrato.
    unsafe { *(*object.cast::<*const usize>()).add(index) }
}

type Create = unsafe extern "system" fn(Raw, u32, *const GUID, *mut Raw, Raw) -> Hr;
type Device = unsafe extern "system" fn(Raw, *const GUID, *mut Raw, Raw) -> Hr;
type Read = unsafe extern "system" fn(Raw, u32, Raw) -> Hr;
type List = unsafe extern "system" fn(Raw, u32, *mut DIDEVICEOBJECTDATA, *mut u32, u32) -> Hr;

/// `IID_IDirectInput8W`; a outra é a ANSI.
const WIDE: GUID = GUID::from_u128(0xBF798031_483A_4DA2_AA99_5D64ED369700);

unsafe extern "system" fn create(
    module: Raw,
    version: u32,
    asked: *const GUID,
    out: *mut Raw,
    outer: Raw,
) -> Hr {
    // SAFETY: os argumentos são os do jogo, e a original tem esta assinatura.
    unsafe {
        let original: Create = std::mem::transmute(CREATE.load(Acquire));
        let result = original(module, version, asked, out, outer);
        if result >= 0 && !asked.is_null() && !out.is_null() && !(*out).is_null() {
            let kind = usize::from(*asked == WIDE);
            let detour = [
                device::<0> as *const () as usize,
                device::<1> as *const () as usize,
            ];
            let _ = enter(method(*out, CREATE_DEVICE), detour[kind], &DEVICE[kind]);
        }
        result
    }
}

unsafe extern "system" fn device<const KIND: usize>(
    this: Raw,
    which: *const GUID,
    out: *mut Raw,
    outer: Raw,
) -> Hr {
    // SAFETY: como em `create`.
    unsafe {
        let original: Device = std::mem::transmute(DEVICE[KIND].load(Acquire));
        let result = original(this, which, out, outer);
        if result >= 0 && !which.is_null() && *which == GUID_SysMouse && !(*out).is_null() {
            let mouse = *out;
            let _ = enter(
                method(mouse, STATE),
                read::<KIND> as *const () as usize,
                &READ[KIND],
            );
            let _ = enter(
                method(mouse, EVENTS),
                list::<KIND> as *const () as usize,
                &LIST[KIND],
            );
            MOUSE[KIND].store(mouse as usize, Release);
        }
        result
    }
}

/// O Shift dos dois lados e o Tab, nos números do DirectInput: ver [`quiet::passes`].
const SHIFT: [usize; 2] = [0x2A, 0x36];
const TAB: usize = 0x0F;

/// O menu do ModBridge está aberto: o teclado (256 teclas) e o mouse (o resto) dizem que nada está apertado nem andou.
fn hush(state: &mut [u8]) {
    let shift = state.len() == 256 && SHIFT.iter().any(|k| state[*k] & 0x80 != 0);
    let keeps = |i: usize| state.len() == 256 && (SHIFT.contains(&i) || i == TAB && shift);
    let kept: Vec<_> = (0..state.len())
        .filter(|i| keeps(*i))
        .map(|i| (i, state[i]))
        .collect();
    state.fill(0);
    kept.into_iter().for_each(|(i, v)| state[i] = v);
}

/// O mesmo para uma novidade: o que desceu diz que subiu, e o que andou não andou.
fn quiet_event(at: u32, data: u32, mouse: bool) -> u32 {
    let passes = !mouse && (SHIFT.contains(&(at as usize)) || at as usize == TAB);
    if passes { data } else { 0 }
}

unsafe extern "system" fn read<const KIND: usize>(this: Raw, size: u32, out: Raw) -> Hr {
    // SAFETY: como em `create`; o tamanho diz que o jogo pediu um estado de mouse, que começa por `lX`, `lY` e `lZ`.
    unsafe {
        let original: Read = std::mem::transmute(READ[KIND].load(Acquire));
        let result = original(this, size, out);
        let whole = [size_of::<DIMOUSESTATE>(), size_of::<DIMOUSESTATE2>()];
        #[cfg(debug_assertions)]
        if size == 256 {
            TYPED[usize::from(result < 0)].fetch_add(1, Relaxed);
        }
        #[cfg(debug_assertions)]
        if size == 256 && KEY.load(Acquire) != 0 {
            if result < 0 {
                out.cast::<u8>().write_bytes(0, 256);
            }
            out.cast::<u8>()
                .add(usize::from(KEY.load(Acquire)))
                .write(0x80);
            return 0;
        }
        #[cfg(debug_assertions)]
        let result = if MOUSE[KIND].load(Acquire) == this as usize
            && whole.contains(&(size as usize))
            && pretended(out)
        {
            0
        } else {
            result
        };
        if result >= 0 && quiet::on() {
            hush(std::slice::from_raw_parts_mut(out.cast(), size as usize));
        }
        if result >= 0
            && MOUSE[KIND].load(Acquire) == this as usize
            && whole.contains(&(size as usize))
        {
            READS.fetch_add(1, Relaxed);
            let [x, y, wheel] = out.cast::<[i32; 3]>().read_unaligned();
            add(x, y);
            WHEEL.fetch_add(wheel, AcqRel);
            // O segundo botão, depois dos três números.
            RIGHT.store(out.cast::<u8>().add(13).read() & 0x80 != 0, Release);
        }
        result
    }
}

unsafe extern "system" fn list<const KIND: usize>(
    this: Raw,
    size: u32,
    out: *mut DIDEVICEOBJECTDATA,
    count: *mut u32,
    flags: u32,
) -> Hr {
    // SAFETY: como em `create`; o DirectInput escreveu `count` itens em `out`.
    unsafe {
        let original: List = std::mem::transmute(LIST[KIND].load(Acquire));
        let result = original(this, size, out, count, flags);
        let whole = size as usize == size_of::<DIDEVICEOBJECTDATA>();
        if result >= 0 && whole && !out.is_null() && !count.is_null() && quiet::on() {
            let mouse = MOUSE[KIND].load(Acquire) == this as usize;
            for i in 0..*count as usize {
                let mut event = out.add(i).read_unaligned();
                event.dwData = quiet_event(event.dwOfs, event.dwData, mouse);
                out.add(i).write_unaligned(event);
            }
        }
        if result >= 0
            && MOUSE[KIND].load(Acquire) == this as usize
            && size as usize == size_of::<DIDEVICEOBJECTDATA>()
            && !out.is_null()
            && !count.is_null()
            && flags & DIGDD_PEEK == 0
        {
            READS.fetch_add(1, Relaxed);
            for i in 0..*count as usize {
                let event = out.add(i).read_unaligned();
                match event.dwOfs {
                    0 => add(event.dwData as i32, 0),
                    4 => add(0, event.dwData as i32),
                    8 => {
                        WHEEL.fetch_add(event.dwData as i32, AcqRel);
                    }
                    13 => RIGHT.store(event.dwData & 0x80 != 0, Release),
                    _ => {}
                }
            }
        }
        result
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_menu_keeps_the_keyboard_and_the_store_keeps_its_keys() {
        let mut keys = [0u8; 256];
        (keys[0x11], keys[TAB]) = (0x80, 0x80);
        hush(&mut keys);
        assert!(keys.iter().all(|k| *k == 0));
        (keys[0x11], keys[TAB], keys[SHIFT[0]]) = (0x80, 0x80, 0x80);
        hush(&mut keys);
        assert_eq!((keys[0x11], keys[TAB], keys[SHIFT[0]]), (0, 0x80, 0x80));
        let mut mouse = [9u8; 16];
        hush(&mut mouse);
        assert_eq!(mouse, [0; 16]);
        assert_eq!(quiet_event(0x11, 0x80, false), 0);
        assert_eq!(quiet_event(SHIFT[1] as u32, 0x80, false), 0x80);
        assert_eq!(quiet_event(0, 7, true), 0);
    }
}
