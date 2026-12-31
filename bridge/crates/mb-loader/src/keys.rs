//! O teclado, sem gancho: só com o jogo na frente.

use windows_sys::Win32::UI::Input::KeyboardAndMouse::{GetAsyncKeyState, VK_TAB};
use windows_sys::Win32::UI::WindowsAndMessaging::{GetForegroundWindow, GetWindowThreadProcessId};

pub const TAB: u16 = VK_TAB;

/// O jogo está na frente das outras janelas?
pub fn in_front() -> bool {
    let mut owner = 0;
    // SAFETY: só leituras; o número do processo é nosso.
    unsafe { GetWindowThreadProcessId(GetForegroundWindow(), &mut owner) };
    owner == std::process::id()
}

/// Esta tecla está apertada, e o jogo está na frente?
pub fn pressed(code: u16) -> bool {
    // SAFETY: só leitura.
    in_front() && unsafe { GetAsyncKeyState(i32::from(code)) } < 0
}
