//! A janela do jogo sem bordas, do tamanho do monitor. O jogo continua desenhando na resolução dele: com o DLSS, ele desenha menor e a
//! imagem ampliada enche a tela.

use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering::*};
use std::time::{Duration, Instant};

use mb_vr_d3d12::Log;
use windows::Win32::Foundation::{HWND, RECT};
use windows::Win32::Graphics::Gdi::{
    GetMonitorInfoW, MONITOR_DEFAULTTONEAREST, MONITORINFO, MonitorFromWindow,
};
use windows::Win32::UI::WindowsAndMessaging::*;

use crate::present;

const LOOK_AGAIN: Duration = Duration::from_millis(500);
/// O que faz a borda de uma janela.
const FRAME: u32 =
    WS_CAPTION.0 | WS_THICKFRAME.0 | WS_MINIMIZEBOX.0 | WS_MAXIMIZEBOX.0 | WS_SYSMENU.0;

static WINDOW: AtomicUsize = AtomicUsize::new(0);
static EXCLUSIVE: AtomicBool = AtomicBool::new(false);

/// Passa a saber qual é a janela do jogo.
pub(crate) fn start() -> Result<(), String> {
    present::watch(Box::new(|swapchain| {
        if !present::frames().is_multiple_of(30) {
            return;
        }
        let mut whole = windows::core::BOOL::default();
        // SAFETY: chamado de dentro do `Present` desta swapchain.
        unsafe {
            if let Ok(desc) = swapchain.GetDesc() {
                WINDOW.store(desc.OutputWindow.0.expose_provenance(), Relaxed);
            }
            let _ = swapchain.GetFullscreenState(Some(&mut whole), None);
        }
        EXCLUSIVE.store(whole.as_bool(), Relaxed);
    }))
}

#[derive(Clone, Copy, PartialEq, Debug)]
struct Look {
    style: u32,
    at: RECT,
}

fn look(window: HWND) -> Option<Look> {
    let mut at = RECT::default();
    // SAFETY: aceita qualquer janela, até uma que não existe mais; escreve em `at`.
    unsafe {
        GetWindowRect(window, &mut at).ok()?;
        let style = GetWindowLongPtrW(window, GWL_STYLE) as u32;
        Some(Look { style, at })
    }
}

fn apply(window: HWND, look: Look) {
    let at = look.at;
    // Sem esperar pela thread da janela: ela pode estar esperando por nós.
    let how = SWP_FRAMECHANGED | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS;
    // SAFETY: idem. Não rouba o foco nem muda a ordem das janelas.
    unsafe {
        SetWindowLongPtrW(window, GWL_STYLE, look.style as isize);
        let size = [at.right - at.left, at.bottom - at.top];
        let _ = SetWindowPos(window, None, at.left, at.top, size[0], size[1], how);
    }
}

fn monitor(window: HWND) -> Option<RECT> {
    let mut info = MONITORINFO {
        cbSize: size_of::<MONITORINFO>() as u32,
        ..Default::default()
    };
    // SAFETY: estrutura com o tamanho certo.
    unsafe {
        GetMonitorInfoW(
            MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST),
            &mut info,
        )
    }
    .as_bool()
    .then_some(info.rcMonitor)
}

/// O maior lugar dentro de `screen`, no meio, com a forma de `image`.
fn fit(screen: RECT, image: [i32; 2]) -> RECT {
    let size = [screen.right - screen.left, screen.bottom - screen.top].map(i64::from);
    let [w, h] = image.map(|v| i64::from(v.max(1)));
    let (width, height) = if size[0] * h <= size[1] * w {
        (size[0], size[0] * h / w)
    } else {
        (size[1] * w / h, size[1])
    };
    // Um pixel de arredondamento não vale uma faixa.
    let close = |a: i64, b: i64| if b - a <= 2 { b } else { a };
    let (width, height) = (close(width, size[0]) as i32, close(height, size[1]) as i32);
    let left = screen.left + (size[0] as i32 - width) / 2;
    let top = screen.top + (size[1] as i32 - height) / 2;
    RECT {
        left,
        top,
        right: left + width,
        bottom: top + height,
    }
}

/// A janela como o jogo a deixou, enquanto a nossa forma vale.
#[derive(Default)]
pub(crate) struct Full {
    before: Option<(usize, Look, [i32; 2])>,
    looked: Option<Instant>,
}

impl Full {
    /// Acompanha a escolha da pessoa e o que o jogo faz com a janela.
    pub fn turn(&mut self, want: bool, log: &Log) {
        if self.looked.is_some_and(|at| at.elapsed() < LOOK_AGAIN) {
            return;
        }
        self.looked = Some(Instant::now());
        let handle = WINDOW.load(Relaxed);
        let window = HWND(std::ptr::with_exposed_provenance_mut(handle));
        if !want || EXCLUSIVE.load(Relaxed) {
            if let Some((_, old, _)) = self.before.take().filter(|b| b.0 == handle && !want) {
                apply(window, old);
                log.line("a janela do jogo voltou a ser como era");
            }
            return;
        }
        let Some(now) = look(window).filter(|_| handle != 0) else {
            return;
        };
        // SAFETY: aceita qualquer janela.
        if unsafe { IsIconic(window) }.as_bool() {
            return;
        }
        // Com borda, é a do jogo: a primeira vez, ou ele a refez ao mudar de resolução.
        if now.style & WS_CAPTION.0 == WS_CAPTION.0 || self.before.is_none() {
            let mut inside = RECT::default();
            // SAFETY: escreve em `inside`.
            if unsafe { GetClientRect(window, &mut inside) }.is_err() || inside.right <= 0 {
                return;
            }
            self.before = Some((handle, now, [inside.right, inside.bottom]));
            log.line("a janela do jogo ocupa o monitor, sem bordas");
        }
        let Some(((_, _, image), screen)) = self.before.zip(monitor(window)) else {
            return;
        };
        let ours = Look {
            style: now.style & !FRAME,
            at: fit(screen, image),
        };
        if ours != now {
            apply(window, ours);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows::core::w;

    const SCREEN: RECT = RECT {
        left: 100,
        top: 0,
        right: 2660,
        bottom: 1440,
    };

    #[test]
    fn the_image_keeps_its_shape_and_touches_the_edges() {
        assert_eq!(fit(SCREEN, [1280, 720]), SCREEN);
        assert_eq!(fit(SCREEN, [1366, 768]), SCREEN);
        let square = fit(SCREEN, [800, 600]);
        assert_eq!([square.right - square.left, square.bottom], [1920, 1440]);
        assert_eq!(square.left - SCREEN.left, SCREEN.right - square.right);
    }

    #[test]
    fn a_window_fills_the_monitor_and_comes_back() {
        // SAFETY: uma janela nossa, nunca mostrada, usada e destruída nesta thread.
        unsafe {
            let style = WS_OVERLAPPEDWINDOW;
            let window = CreateWindowExW(
                WS_EX_NOACTIVATE,
                w!("STATIC"),
                w!("teste"),
                style,
                10,
                10,
                656,
                399,
                None,
                None,
                None,
                None,
            )
            .unwrap();
            WINDOW.store(window.0.expose_provenance(), Relaxed);
            let log = Log::new(|_| {});
            let first = look(window).unwrap();
            let mut full = Full::default();
            full.turn(true, &log);
            let now = look(window).unwrap();
            assert_eq!(now.style & WS_CAPTION.0, 0);
            let screen = monitor(window).unwrap();
            assert!(now.at.left == screen.left || now.at.top == screen.top);
            full.looked = None;
            full.turn(false, &log);
            assert_eq!(look(window).unwrap(), first);
            DestroyWindow(window).unwrap();
        }
    }
}
