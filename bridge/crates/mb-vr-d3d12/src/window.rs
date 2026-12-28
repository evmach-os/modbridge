//! A janela do jogo: saber quando ela some e quando o jogo abre outra.

use windows::Win32::Foundation::HWND;
use windows::Win32::System::Threading::GetCurrentProcessId;
use windows::Win32::UI::WindowsAndMessaging::{
    FindWindowExW, GetClassNameW, GetWindowThreadProcessId, IsWindow,
};
use windows::core::PCWSTR;

#[derive(Debug, Clone)]
pub struct Window {
    handle: usize,
    /// Nome da classe, com o zero no fim.
    class: Vec<u16>,
}

impl Window {
    pub fn new(window: HWND) -> Option<Self> {
        let mut name = [0; 256];
        // SAFETY: aceita qualquer janela; escreve só dentro de `name`.
        let length = unsafe { GetClassNameW(window, &mut name) };
        let length = usize::try_from(length).ok().filter(|n| *n > 0)?;
        let mut class = name[..length].to_vec();
        class.push(0);
        Some(Self {
            handle: window.0.expose_provenance(),
            class,
        })
    }

    pub fn handle(&self) -> HWND {
        HWND(std::ptr::with_exposed_provenance_mut(self.handle))
    }

    pub fn exists(&self) -> bool {
        let window = self.handle();
        // SAFETY: aceita qualquer valor, até o de uma janela que não existe mais.
        unsafe { IsWindow(Some(window)) }.as_bool()
    }

    /// O processo tem uma janela da mesma classe?
    pub fn is_back(&self) -> bool {
        let class = PCWSTR(self.class.as_ptr());
        let mut last = None;
        // SAFETY: `class` termina em zero e vive até o fim da busca.
        while let Ok(found) = unsafe { FindWindowExW(None, last, class, None) } {
            let mut process = 0;
            // SAFETY: escreve em `process`.
            unsafe { GetWindowThreadProcessId(found, Some(&mut process)) };
            // SAFETY: sem parâmetros.
            if process == unsafe { GetCurrentProcessId() } {
                return true;
            }
            last = Some(found);
        }
        false
    }
}
