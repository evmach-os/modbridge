//! O controle do jogo: o de verdade, com o que um script pediu por cima. É assim que ele anda, rola e ataca sem teclado nem mouse.

use std::sync::atomic::{AtomicUsize, Ordering::*};
use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

use mb_loader::hooks::InlineHook;
use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};

use crate::camera;

pub const JUMP: u16 = 0x2000; // B: rola ou recua; correndo, pula
pub const RUN: u16 = 0x2000;
pub const ATTACK: u16 = 0x0200; // RB
pub const BLOCK: u16 = 0x0100; // LB
pub const USE: u16 = 0x4000; // X
/// Troca a arma da mão esquerda e a da direita.
pub const NEXT: [u16; 2] = [0x0004, 0x0008];

const NOT_CONNECTED: u32 = 1167;
/// O jogo lê a cada quadro: um toque dura alguns.
pub const TAP: Duration = Duration::from_millis(100);
const LONGEST: Duration = Duration::from_secs(60);

#[derive(Clone, Copy, Default)]
#[repr(C)]
struct Pad {
    packet: u32,
    buttons: u16,
    triggers: [u8; 2],
    sticks: [i16; 4],
}

type GetState = unsafe extern "system" fn(u32, *mut Pad) -> u32;

/// Botões e analógicos apertados até uma hora.
#[derive(Clone, Copy)]
struct Press {
    until: Instant,
    buttons: u16,
    /// Analógico esquerdo e direito, de -1 a 1.
    sticks: Option<[f32; 4]>,
}

static ORIGINAL: AtomicUsize = AtomicUsize::new(0);
static PRESSES: Mutex<Vec<Press>> = Mutex::new(Vec::new());
static PACKET: Mutex<u32> = Mutex::new(0);

fn presses() -> std::sync::MutexGuard<'static, Vec<Press>> {
    PRESSES.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Aperta por `time`. Andar de novo troca o movimento anterior.
pub fn press(buttons: u16, sticks: Option<[f32; 4]>, time: Duration) {
    let mut all = presses();
    if sticks.is_some() {
        all.retain(|p| p.sticks.is_none());
    }
    all.push(Press {
        until: Instant::now() + time.min(LONGEST),
        buttons,
        sticks,
    });
}

pub fn release() {
    presses().clear();
    camera::stop();
}

fn over(mut pad: Pad, all: &[Press], look: Option<[f32; 2]>) -> Pad {
    let to_stick = |v: f32| (v.clamp(-1.0, 1.0) * 32767.0) as i16;
    for p in all {
        pad.buttons |= p.buttons;
        // Nos testes, dois botões que o controle não tem valem os gatilhos.
        if cfg!(debug_assertions) {
            for (i, bit) in [0x0400, 0x0800].into_iter().enumerate() {
                if p.buttons & bit != 0 {
                    pad.triggers[i] = 255;
                }
            }
            pad.buttons &= !0x0C00;
        }
        if let Some(s) = p.sticks {
            pad.sticks = s.map(to_stick);
        }
    }
    if let Some(look) = look {
        let [x, y] = look.map(to_stick);
        pad.sticks[2..].copy_from_slice(&[x, y]);
    }
    pad
}

unsafe extern "system" fn get_state(index: u32, out: *mut Pad) -> u32 {
    let mut pad = Pad::default();
    // SAFETY: gravado antes de o gancho existir; a estrutura é nossa.
    let result =
        unsafe { std::mem::transmute::<usize, GetState>(ORIGINAL.load(Acquire))(index, &mut pad) };
    if index == 0 {
        crate::fallen::pad(pad.buttons, [pad.sticks[2], pad.sticks[3]]);
    }
    let mut all = presses();
    all.retain(|p| Instant::now() < p.until);
    let look = if index == 0 { camera::stick() } else { None };
    let ours = index == 0 && (!all.is_empty() || look.is_some() || cfg!(debug_assertions));
    if out.is_null() || (result != 0 && !ours) {
        return if result == 0 { NOT_CONNECTED } else { result };
    }
    if ours {
        pad = over(pad, &all, look);
        let mut packet = PACKET.lock().unwrap_or_else(PoisonError::into_inner);
        *packet = packet.wrapping_add(1);
        pad.packet = pad.packet.wrapping_add(*packet);
    }
    // SAFETY: o jogo passa uma estrutura dele, conferida acima.
    unsafe { *out = pad };
    0
}

pub fn start() -> Result<(), String> {
    let name: Vec<u16> = "XINPUT1_3.dll\0".encode_utf16().collect();
    // SAFETY: a biblioteca é a que o jogo já usa; a função 2 dela é `XInputGetState`, com a assinatura do desvio.
    unsafe {
        let module = LoadLibraryW(name.as_ptr());
        let at = GetProcAddress(module, std::ptr::without_provenance(2))
            .ok_or("não achei a leitura do controle")?;
        let mut hook = InlineHook::new(at as usize, get_state as GetState as usize)
            .map_err(|e| e.to_string())?;
        ORIGINAL.store(hook.trampoline(), Release);
        hook.install().map_err(|e| e.to_string())?;
        std::mem::forget(hook);
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_script_adds_to_the_real_controller() {
        let real = Pad {
            buttons: 1,
            sticks: [5; 4],
            ..Pad::default()
        };
        let until = Instant::now();
        let tap = Press {
            until,
            buttons: ATTACK,
            sticks: None,
        };
        let pad = over(real, &[tap], None);
        assert_eq!((pad.buttons, pad.sticks), (ATTACK | 1, [5; 4]));
        let walk = Press {
            until,
            buttons: 0,
            sticks: Some([0.0, 2.0, 0.0, -1.0]),
        };
        assert_eq!(over(real, &[walk], None).sticks, [0, 32767, 0, -32767]);
        // Andar e virar ao mesmo tempo.
        let both = over(real, &[walk], Some([1.0, 0.0])).sticks;
        assert_eq!(both, [0, 32767, 32767, 0]);
    }
}
