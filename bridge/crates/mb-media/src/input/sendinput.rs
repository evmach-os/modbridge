//! Montagem e envio de eventos `SendInput` (Windows).

use windows::Win32::UI::Input::KeyboardAndMouse::{
    INPUT, INPUT_0, INPUT_KEYBOARD, INPUT_MOUSE, KEYBD_EVENT_FLAGS, KEYBDINPUT,
    KEYEVENTF_EXTENDEDKEY, KEYEVENTF_KEYUP, KEYEVENTF_SCANCODE, KEYEVENTF_UNICODE,
    MAPVK_VK_TO_VSC_EX, MOUSE_EVENT_FLAGS, MOUSEINPUT, MapVirtualKeyW, SendInput, VIRTUAL_KEY,
};

use super::keyboard::KeySpec;
use crate::MediaError;

/// Envia os eventos; erro se o sistema não aceitou todos (UIPI, desktop seguro...).
pub(crate) fn send(inputs: &[INPUT]) -> Result<(), MediaError> {
    if inputs.is_empty() {
        return Ok(());
    }
    // SAFETY: slice válido de estruturas INPUT inicializadas; cbsize é o tamanho de INPUT.
    let sent = unsafe { SendInput(inputs, std::mem::size_of::<INPUT>() as i32) };
    if sent as usize != inputs.len() {
        let err = windows::core::Error::from_thread();
        return Err(MediaError::failed(format!(
            "SendInput aceitou {sent} de {} eventos ({err}); a janela alvo pode estar elevada \
             (UIPI) ou a área de trabalho bloqueada",
            inputs.len()
        )));
    }
    Ok(())
}

/// Scan code (sem prefixo) e flag "estendida" para a tecla; `None` = usar o VK diretamente.
fn scan_code(spec: KeySpec) -> Option<(u16, bool)> {
    if spec.vk_only {
        return None;
    }
    match spec.vk {
        // Print Screen: E0 37 (MapVirtualKey devolveria o SysRq 0x54).
        0x2C => return Some((0x37, true)),
        // Pause: E1 1D 45, não representável com KEYEVENTF_SCANCODE.
        0x13 => return None,
        _ => {}
    }
    // SAFETY: função pura de consulta ao layout de teclado atual.
    let sc = unsafe { MapVirtualKeyW(spec.vk as u32, MAPVK_VK_TO_VSC_EX) };
    let low = (sc & 0xFF) as u16;
    if low == 0 {
        return None;
    }
    let prefix = sc & 0xFF00;
    let extended = spec.extended || prefix == 0xE000 || prefix == 0xE100;
    Some((low, extended))
}

/// Evento de tecla (scan code quando possível, para jogos que leem scan codes/raw input).
pub(crate) fn key_event(spec: KeySpec, up: bool) -> INPUT {
    let mut flags = 0u32;
    let (vk, scan) = match scan_code(spec) {
        Some((scan, extended)) => {
            flags |= KEYEVENTF_SCANCODE.0;
            if extended {
                flags |= KEYEVENTF_EXTENDEDKEY.0;
            }
            (spec.vk, scan)
        }
        None => {
            if spec.extended {
                flags |= KEYEVENTF_EXTENDEDKEY.0;
            }
            (spec.vk, 0)
        }
    };
    if up {
        flags |= KEYEVENTF_KEYUP.0;
    }
    INPUT {
        r#type: INPUT_KEYBOARD,
        Anonymous: INPUT_0 {
            ki: KEYBDINPUT {
                wVk: VIRTUAL_KEY(vk),
                wScan: scan,
                dwFlags: KEYBD_EVENT_FLAGS(flags),
                time: 0,
                dwExtraInfo: 0,
            },
        },
    }
}

/// Evento de caractere Unicode (uma unidade UTF-16).
pub(crate) fn unicode_event(unit: u16, up: bool) -> INPUT {
    let mut flags = KEYEVENTF_UNICODE.0;
    if up {
        flags |= KEYEVENTF_KEYUP.0;
    }
    INPUT {
        r#type: INPUT_KEYBOARD,
        Anonymous: INPUT_0 {
            ki: KEYBDINPUT {
                wVk: VIRTUAL_KEY(0),
                wScan: unit,
                dwFlags: KEYBD_EVENT_FLAGS(flags),
                time: 0,
                dwExtraInfo: 0,
            },
        },
    }
}

/// Evento de mouse genérico.
pub(crate) fn mouse_event(dx: i32, dy: i32, data: u32, flags: u32) -> INPUT {
    INPUT {
        r#type: INPUT_MOUSE,
        Anonymous: INPUT_0 {
            mi: MOUSEINPUT {
                dx,
                dy,
                mouseData: data,
                dwFlags: MOUSE_EVENT_FLAGS(flags),
                time: 0,
                dwExtraInfo: 0,
            },
        },
    }
}
