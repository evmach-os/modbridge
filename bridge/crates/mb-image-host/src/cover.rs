//! A nossa janela, sempre logo acima da do jogo e do tamanho dela. Não recebe foco, mouse nem teclado: tudo segue indo para o jogo.

use std::sync::mpsc::channel;
use std::time::Duration;

use windows::Win32::Foundation::{HWND, LPARAM, LRESULT, POINT, RECT, WPARAM};
use windows::Win32::Graphics::Gdi::ClientToScreen;
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::UI::WindowsAndMessaging::*;
use windows::core::{Result, w};

const FOLLOW_MS: u32 = 50;

/// Fecha com o programa.
pub fn open(game: HWND) -> std::result::Result<HWND, String> {
    let (tell, made) = channel();
    let game = game.0.expose_provenance();
    std::thread::Builder::new()
        .name("modbridge-janela".into())
        .spawn(move || {
            let game = HWND(std::ptr::with_exposed_provenance_mut(game));
            match create(game) {
                Ok(window) => {
                    let _ = tell.send(Ok(window.0.expose_provenance()));
                    follow(window, game);
                }
                Err(e) => drop(tell.send(Err(e.to_string()))),
            }
        })
        .map_err(|e| e.to_string())?;
    let window = (made.recv_timeout(Duration::from_secs(5))).map_err(|e| e.to_string())??;
    Ok(HWND(std::ptr::with_exposed_provenance_mut(window)))
}

unsafe extern "system" fn answer(w: HWND, message: u32, a: WPARAM, b: LPARAM) -> LRESULT {
    match message {
        WM_MOUSEACTIVATE => LRESULT(MA_NOACTIVATE as isize),
        // SAFETY: os argumentos são os do Windows.
        _ => unsafe { DefWindowProcW(w, message, a, b) },
    }
}

fn create(game: HWND) -> Result<HWND> {
    let class = w!("ModBridgeImagem");
    // SAFETY: estruturas completas; a janela é desta thread, que cuida das mensagens dela.
    unsafe {
        let instance = GetModuleHandleW(None)?.into();
        RegisterClassW(&WNDCLASSW {
            lpfnWndProc: Some(answer),
            hInstance: instance,
            lpszClassName: class,
            ..Default::default()
        });
        CreateWindowExW(
            WS_EX_NOACTIVATE
                | WS_EX_TOOLWINDOW
                | WS_EX_TRANSPARENT
                | WS_EX_LAYERED
                | WS_EX_NOREDIRECTIONBITMAP,
            class,
            w!("ModBridge"),
            WS_POPUP,
            0,
            0,
            16,
            16,
            // Com dono, o Windows a mantém logo acima dele, e a esconde quando ele é minimizado.
            Some(game),
            None,
            Some(instance),
            None,
        )
    }
}

/// Onde a imagem do jogo está na tela.
fn place(game: HWND) -> Option<RECT> {
    let (mut size, mut corner) = (RECT::default(), POINT::default());
    // SAFETY: a janela pode ter sumido: aí as chamadas só falham.
    unsafe {
        if IsIconic(game).as_bool() || !IsWindowVisible(game).as_bool() {
            return None;
        }
        GetClientRect(game, &mut size).ok()?;
        if !ClientToScreen(game, &mut corner).as_bool() || size.right == 0 || size.bottom == 0 {
            return None;
        }
    }
    Some(RECT {
        left: corner.x,
        top: corner.y,
        right: corner.x + size.right,
        bottom: corner.y + size.bottom,
    })
}

/// O tamanho dela. `None` = escondida.
pub fn size(game: HWND) -> Option<[u32; 2]> {
    let r = place(game)?;
    Some([r.right - r.left, r.bottom - r.top].map(|v| v as u32))
}

fn follow(window: HWND, game: HWND) {
    let mut last = None;
    // SAFETY: janela desta thread.
    unsafe {
        SetTimer(Some(window), 1, FOLLOW_MS, None);
        let mut message = MSG::default();
        while GetMessageW(&mut message, None, 0, 0).0 > 0 {
            DispatchMessageW(&message);
            if message.message != WM_TIMER {
                continue;
            }
            let now = place(game);
            if now == last {
                continue;
            }
            last = now;
            match now {
                Some(r) => {
                    let how = SWP_NOACTIVATE | SWP_NOZORDER | SWP_SHOWWINDOW;
                    let size = (r.right - r.left, r.bottom - r.top);
                    let _ = SetWindowPos(window, None, r.left, r.top, size.0, size.1, how);
                }
                None => drop(ShowWindow(window, SW_HIDE)),
            }
        }
    }
}
