//! A janela do jogo no tamanho do olho do headset, com o jogo já aberto.
//!
//! Para um jogo que desenha um olho inteiro por imagem e refaz os alvos de desenho quando a janela muda: a imagem nasce no
//! tamanho e na proporção certos, sem esticar nem recortar. A janela passa das bordas do monitor; nenhuma opção do jogo nem do
//! Windows muda, e [`give_back`] a deixa como estava.

use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

use windows::Win32::Foundation::{HWND, RECT};
use windows::Win32::UI::WindowsAndMessaging::*;

use crate::window::Window;

/// A janela da imagem que o jogo está mostrando. A captura a anota.
static GAME: Mutex<Option<Window>> = Mutex::new(None);
/// A janela que mudamos, e onde ela estava.
static CHANGED: Mutex<Option<(Window, RECT)>> = Mutex::new(None);
/// Quanto esperar a janela mudar.
const PATIENCE: Duration = Duration::from_secs(1);
/// Mover sem ativar nem passar na frente de ninguém. Sem o aviso de "vai mudar", o Windows não corta no tamanho do monitor.
const QUIET: SET_WINDOW_POS_FLAGS = SET_WINDOW_POS_FLAGS(
    SWP_NOACTIVATE.0 | SWP_NOZORDER.0 | SWP_NOOWNERZORDER.0 | SWP_NOSENDCHANGING.0,
);

pub(crate) fn note(window: Option<Window>) {
    *GAME.lock().unwrap_or_else(PoisonError::into_inner) = window;
}

/// O tamanho da imagem do jogo agora, em VR ou no monitor. `None` = ele ainda não mostrou nenhuma.
pub fn size() -> Option<(u32, u32)> {
    let window = GAME.lock().unwrap_or_else(PoisonError::into_inner).clone();
    let window = window.filter(Window::exists)?;
    inner(window.handle()).ok().filter(|(w, h)| w * h > 0)
}

/// Põe a imagem do jogo em `size` pixels. Pode ser chamada de novo com outro tamanho. Não chame da thread da janela.
pub fn fit(size: (u32, u32)) -> Result<(), String> {
    let window = GAME.lock().unwrap_or_else(PoisonError::into_inner).clone();
    let window = window
        .filter(Window::exists)
        .ok_or("não achei a janela do jogo")?;
    let mut changed = CHANGED.lock().unwrap_or_else(PoisonError::into_inner);
    let handle = window.handle();
    let (outer, inner) = (outer(handle)?, inner(handle)?);
    if inner == size {
        return Ok(());
    }
    // O que a janela tem além da imagem: bordas e título.
    let [w, h] = [
        outer.right - outer.left - inner.0 as i32 + size.0 as i32,
        outer.bottom - outer.top - inner.1 as i32 + size.1 as i32,
    ];
    if changed.as_ref().is_none_or(|(w, _)| w.handle() != handle) {
        *changed = Some((window, outer));
    }
    place(handle, [outer.left, outer.top, w, h])?;
    settled(handle, size)
}

/// Guarda onde a janela está agora: é para ali que [`give_back`] a leva. Chame antes de o jogo sair da tela cheia.
pub fn remember() {
    let window = GAME.lock().unwrap_or_else(PoisonError::into_inner).clone();
    let Some(window) = window.filter(Window::exists) else {
        return;
    };
    let mut changed = CHANGED.lock().unwrap_or_else(PoisonError::into_inner);
    let handle = window.handle();
    if changed.as_ref().is_none_or(|(w, _)| w.handle() != handle)
        && let Ok(outer) = outer(handle)
    {
        *changed = Some((window, outer));
    }
}

/// Devolve a janela. Repetir não faz mal.
pub fn give_back() -> Result<(), String> {
    let changed = CHANGED
        .lock()
        .unwrap_or_else(PoisonError::into_inner)
        .take();
    let Some((window, was)) = changed.filter(|(w, _)| w.exists()) else {
        return Ok(());
    };
    let size = [was.right - was.left, was.bottom - was.top];
    place(window.handle(), [was.left, was.top, size[0], size[1]])
}

fn place(window: HWND, [x, y, w, h]: [i32; 4]) -> Result<(), String> {
    // SAFETY: aceita qualquer janela; uma que não existe mais vira erro.
    unsafe { SetWindowPos(window, None, x, y, w, h, QUIET) }
        .map_err(|e| format!("a janela não mudou de tamanho: {e}"))
}

fn settled(window: HWND, size: (u32, u32)) -> Result<(), String> {
    let begun = Instant::now();
    loop {
        let now = inner(window)?;
        if now == size {
            return Ok(());
        }
        if begun.elapsed() > PATIENCE {
            return Err(format!("a janela ficou em {}x{}", now.0, now.1));
        }
        std::thread::sleep(Duration::from_millis(5));
    }
}

fn outer(window: HWND) -> Result<RECT, String> {
    let mut r = RECT::default();
    // SAFETY: escreve em `r`.
    unsafe { GetWindowRect(window, &mut r) }.map_err(|e| e.to_string())?;
    Ok(r)
}

/// O tamanho da imagem dentro da janela.
fn inner(window: HWND) -> Result<(u32, u32), String> {
    let mut r = RECT::default();
    // SAFETY: escreve em `r`.
    unsafe { GetClientRect(window, &mut r) }.map_err(|e| e.to_string())?;
    Ok((r.right.max(0) as u32, r.bottom.max(0) as u32))
}
