//! Utilidades Win32 de janelas e monitores: busca por título/processo, foco e enumeração de
//! monitores. Handles (`HWND`, `HMONITOR`) circulam como `isize` para poderem cruzar threads.

use std::time::{Duration, Instant};

use windows::Win32::Foundation::{HWND, LPARAM, POINT, RECT};
use windows::Win32::Graphics::Dwm::{DWMWA_CLOAKED, DwmGetWindowAttribute};
use windows::Win32::Graphics::Gdi::{
    ClientToScreen, EnumDisplayMonitors, GetMonitorInfoW, HDC, HMONITOR, MONITORINFO,
};
use windows::Win32::System::Threading::{AttachThreadInput, GetCurrentThreadId};
use windows::Win32::UI::Input::KeyboardAndMouse::{
    INPUT, INPUT_0, INPUT_KEYBOARD, INPUT_MOUSE, KEYBD_EVENT_FLAGS, KEYBDINPUT, KEYEVENTF_KEYUP,
    MOUSE_EVENT_FLAGS, MOUSEINPUT, SendInput, VIRTUAL_KEY,
};
use windows::Win32::UI::WindowsAndMessaging::{
    BringWindowToTop, EnumWindows, GW_OWNER, GWL_EXSTYLE, GetClientRect, GetForegroundWindow,
    GetSystemMetrics, GetWindow, GetWindowLongW, GetWindowRect, GetWindowTextLengthW,
    GetWindowTextW, GetWindowThreadProcessId, IsIconic, IsWindow, IsWindowVisible,
    MONITORINFOF_PRIMARY, SM_CXVIRTUALSCREEN, SM_CYVIRTUALSCREEN, SM_XVIRTUALSCREEN,
    SM_YVIRTUALSCREEN, SW_RESTORE, SetCursorPos, SetForegroundWindow, ShowWindow, WS_EX_TOOLWINDOW,
};
use windows::core::BOOL;

use crate::MediaError;

/// Janela de nível superior encontrada.
#[derive(Debug, Clone)]
pub(crate) struct WindowInfo {
    pub hwnd: isize,
    pub pid: u32,
    pub title: String,
}

/// Monitor físico.
#[derive(Debug, Clone, Copy)]
pub(crate) struct MonitorInfo {
    pub handle: isize,
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
    pub primary: bool,
}

impl MonitorInfo {
    pub(crate) fn width(&self) -> i32 {
        self.right - self.left
    }
    pub(crate) fn height(&self) -> i32 {
        self.bottom - self.top
    }
}

pub(crate) fn hwnd_from(raw: isize) -> HWND {
    HWND(raw as *mut core::ffi::c_void)
}

pub(crate) fn hmonitor_from(raw: isize) -> HMONITOR {
    HMONITOR(raw as *mut core::ffi::c_void)
}

/// Todas as janelas de nível superior, na ordem Z (de cima para baixo).
fn top_level_windows() -> Vec<isize> {
    unsafe extern "system" fn collect(hwnd: HWND, lparam: LPARAM) -> BOOL {
        // SAFETY: `lparam` é o ponteiro para o Vec passado por `top_level_windows`, vivo durante
        // toda a enumeração (EnumWindows é síncrono).
        let out = unsafe { &mut *(lparam.0 as *mut Vec<isize>) };
        out.push(hwnd.0 as isize);
        BOOL(1)
    }
    let mut out: Vec<isize> = Vec::with_capacity(256);
    // SAFETY: callback com a assinatura WNDENUMPROC; o ponteiro do Vec vive até o retorno.
    let _ = unsafe { EnumWindows(Some(collect), LPARAM(&mut out as *mut Vec<isize> as isize)) };
    out
}

/// Título da janela (vazio se não houver).
pub(crate) fn window_title(hwnd: isize) -> String {
    let h = hwnd_from(hwnd);
    // SAFETY: chamadas de leitura com um HWND qualquer (inválido apenas resulta em 0).
    let len = unsafe { GetWindowTextLengthW(h) };
    if len <= 0 {
        return String::new();
    }
    let mut buf = vec![0u16; len as usize + 1];
    // SAFETY: buffer com espaço para `len` caracteres + terminador.
    let n = unsafe { GetWindowTextW(h, &mut buf) };
    if n <= 0 {
        return String::new();
    }
    String::from_utf16_lossy(&buf[..n as usize])
}

/// PID do processo dono da janela.
pub(crate) fn window_pid(hwnd: isize) -> u32 {
    let mut pid = 0u32;
    // SAFETY: ponteiro para variável local válida.
    unsafe { GetWindowThreadProcessId(hwnd_from(hwnd), Some(&mut pid as *mut u32)) };
    pid
}

/// `true` se a janela ainda existe.
pub(crate) fn is_window_alive(hwnd: isize) -> bool {
    // SAFETY: IsWindow aceita qualquer valor.
    unsafe { IsWindow(Some(hwnd_from(hwnd))) }.as_bool()
}

fn is_cloaked(hwnd: isize) -> bool {
    let mut cloaked: u32 = 0;
    // SAFETY: buffer de 4 bytes para DWMWA_CLOAKED (DWORD).
    let r = unsafe {
        DwmGetWindowAttribute(
            hwnd_from(hwnd),
            DWMWA_CLOAKED,
            &mut cloaked as *mut u32 as *mut core::ffi::c_void,
            std::mem::size_of::<u32>() as u32,
        )
    };
    r.is_ok() && cloaked != 0
}

fn is_tool_window(hwnd: isize) -> bool {
    // SAFETY: leitura de estilo de uma janela.
    let ex = unsafe { GetWindowLongW(hwnd_from(hwnd), GWL_EXSTYLE) } as u32;
    ex & WS_EX_TOOLWINDOW.0 != 0
}

fn has_owner(hwnd: isize) -> bool {
    // SAFETY: leitura; GetWindow devolve erro quando não há dono.
    match unsafe { GetWindow(hwnd_from(hwnd), GW_OWNER) } {
        Ok(owner) => !owner.is_invalid(),
        Err(_) => false,
    }
}

fn window_area(hwnd: isize) -> i64 {
    let mut rect = RECT::default();
    // SAFETY: ponteiro para RECT local.
    if unsafe { GetWindowRect(hwnd_from(hwnd), &mut rect) }.is_err() {
        return 0;
    }
    let w = (rect.right - rect.left).max(0) as i64;
    let h = (rect.bottom - rect.top).max(0) as i64;
    w * h
}

/// Janela "de usuário": visível, não oculta pelo DWM e não é tool window.
fn is_user_window(hwnd: isize) -> bool {
    // SAFETY: leitura.
    let visible = unsafe { IsWindowVisible(hwnd_from(hwnd)) }.as_bool();
    visible && !is_cloaked(hwnd) && !is_tool_window(hwnd)
}

/// Primeira janela visível (ordem Z) cujo título contém `fragment` (sem diferenciar maiúsculas).
pub(crate) fn find_window_by_title(fragment: &str) -> Option<WindowInfo> {
    let needle = fragment.trim().to_lowercase();
    if needle.is_empty() {
        return None;
    }
    // Melhor correspondência, não a primeira: título igual > começa com > contém; empate pela
    // maior janela. Assim "Minecraft" acha a janela do jogo, e não um editor ou terminal que
    // por acaso tenha "minecraft" no meio do título.
    let mut best: Option<((u8, i64), WindowInfo)> = None;
    for hwnd in top_level_windows() {
        if !is_user_window(hwnd) {
            continue;
        }
        let title = window_title(hwnd);
        let lower = title.to_lowercase();
        let rank = if lower == needle {
            3
        } else if lower.starts_with(&needle) {
            2
        } else if lower.contains(&needle) {
            1
        } else {
            continue;
        };
        let key = (rank, window_area(hwnd));
        if best.as_ref().is_none_or(|(k, _)| key > *k) {
            best = Some((
                key,
                WindowInfo {
                    hwnd,
                    pid: window_pid(hwnd),
                    title,
                },
            ));
        }
    }
    best.map(|(_, w)| w)
}

/// Janela principal do processo `pid`: visível, sem dono, com título; a de maior área.
pub(crate) fn find_main_window(pid: u32) -> Option<WindowInfo> {
    let mut best: Option<(i64, WindowInfo)> = None;
    for hwnd in top_level_windows() {
        if window_pid(hwnd) != pid || !is_user_window(hwnd) || has_owner(hwnd) {
            continue;
        }
        let title = window_title(hwnd);
        // Janelas sem título só valem se não houver outra.
        let area = window_area(hwnd) + if title.is_empty() { 0 } else { i64::MAX / 4 };
        if best.as_ref().is_none_or(|(a, _)| area > *a) {
            best = Some((area, WindowInfo { hwnd, pid, title }));
        }
    }
    best.map(|(_, w)| w)
}

/// Monitores, com o primário primeiro e os demais ordenados por (esquerda, topo).
pub(crate) fn monitors() -> Vec<MonitorInfo> {
    unsafe extern "system" fn collect(
        hmon: HMONITOR,
        _hdc: HDC,
        _rect: *mut RECT,
        lparam: LPARAM,
    ) -> BOOL {
        // SAFETY: `lparam` aponta para o Vec de `monitors`, vivo durante a enumeração síncrona.
        let out = unsafe { &mut *(lparam.0 as *mut Vec<MonitorInfo>) };
        let mut mi = MONITORINFO {
            cbSize: std::mem::size_of::<MONITORINFO>() as u32,
            ..Default::default()
        };
        // SAFETY: estrutura com cbSize preenchido.
        if unsafe { GetMonitorInfoW(hmon, &mut mi) }.as_bool() {
            out.push(MonitorInfo {
                handle: hmon.0 as isize,
                left: mi.rcMonitor.left,
                top: mi.rcMonitor.top,
                right: mi.rcMonitor.right,
                bottom: mi.rcMonitor.bottom,
                primary: mi.dwFlags & MONITORINFOF_PRIMARY != 0,
            });
        }
        BOOL(1)
    }
    let mut out: Vec<MonitorInfo> = Vec::new();
    // SAFETY: callback MONITORENUMPROC; ponteiro do Vec vivo até o retorno.
    let _ = unsafe {
        EnumDisplayMonitors(
            None,
            None,
            Some(collect),
            LPARAM(&mut out as *mut Vec<MonitorInfo> as isize),
        )
    };
    out.sort_by_key(|m| (!m.primary, m.left, m.top));
    out
}

/// Retângulo da área de trabalho virtual: (x, y, largura, altura).
pub(crate) fn virtual_desktop() -> (i32, i32, i32, i32) {
    // SAFETY: GetSystemMetrics não tem pré-condições.
    unsafe {
        (
            GetSystemMetrics(SM_XVIRTUALSCREEN),
            GetSystemMetrics(SM_YVIRTUALSCREEN),
            GetSystemMetrics(SM_CXVIRTUALSCREEN).max(1),
            GetSystemMetrics(SM_CYVIRTUALSCREEN).max(1),
        )
    }
}

fn foreground() -> isize {
    // SAFETY: sem pré-condições.
    unsafe { GetForegroundWindow() }.0 as isize
}

/// Entrada "vazia" (movimento de mouse 0,0): faz este processo ter recebido o último evento de
/// input, condição para o Windows permitir `SetForegroundWindow`.
fn send_dummy_input() {
    let input = INPUT {
        r#type: INPUT_MOUSE,
        Anonymous: INPUT_0 {
            mi: MOUSEINPUT {
                dx: 0,
                dy: 0,
                mouseData: 0,
                dwFlags: MOUSE_EVENT_FLAGS(0x0001), // MOUSEEVENTF_MOVE
                time: 0,
                dwExtraInfo: 0,
            },
        },
    };
    // SAFETY: slice válido de INPUT e tamanho da estrutura correto.
    unsafe { SendInput(&[input], std::mem::size_of::<INPUT>() as i32) };
}

/// Toque de Alt (último recurso do truque de foco).
fn send_alt_tap() {
    let key = |up: bool| INPUT {
        r#type: INPUT_KEYBOARD,
        Anonymous: INPUT_0 {
            ki: KEYBDINPUT {
                wVk: VIRTUAL_KEY(0x12), // VK_MENU
                wScan: 0,
                dwFlags: if up {
                    KEYEVENTF_KEYUP
                } else {
                    KEYBD_EVENT_FLAGS(0)
                },
                time: 0,
                dwExtraInfo: 0,
            },
        },
    };
    // SAFETY: slice válido de INPUT.
    unsafe {
        SendInput(
            &[key(false), key(true)],
            std::mem::size_of::<INPUT>() as i32,
        )
    };
}

/// Traz `hwnd` para o primeiro plano, contornando a trava de foco do Windows.
///
/// Ordem: restaura se minimizada → `SetForegroundWindow` direto → input "vazio" →
/// `AttachThreadInput` com a thread da janela em foco → toque de Alt. Espera até 500 ms pela
/// confirmação.
pub(crate) fn bring_to_foreground(hwnd: isize) -> Result<(), MediaError> {
    let h = hwnd_from(hwnd);
    if !is_window_alive(hwnd) {
        return Err(MediaError::invalid("a janela não existe mais"));
    }
    // SAFETY: chamadas de gerenciamento de janela com um HWND válido (conferido acima); o
    // AttachThreadInput é desfeito logo em seguida na mesma thread.
    unsafe {
        if IsIconic(h).as_bool() {
            let _ = ShowWindow(h, SW_RESTORE);
        }
        if foreground() == hwnd {
            return Ok(());
        }
        let _ = SetForegroundWindow(h);
        if foreground() != hwnd {
            send_dummy_input();
            let _ = SetForegroundWindow(h);
        }
        if foreground() != hwnd {
            let fg = GetForegroundWindow();
            let fg_thread = GetWindowThreadProcessId(fg, None);
            let me = GetCurrentThreadId();
            let attached = fg_thread != 0
                && fg_thread != me
                && AttachThreadInput(me, fg_thread, true).as_bool();
            let _ = BringWindowToTop(h);
            let _ = SetForegroundWindow(h);
            if attached {
                let _ = AttachThreadInput(me, fg_thread, false);
            }
        }
        if foreground() != hwnd {
            send_alt_tap();
            let _ = SetForegroundWindow(h);
        }
    }
    let deadline = Instant::now() + Duration::from_millis(500);
    while Instant::now() < deadline {
        if foreground() == hwnd {
            return Ok(());
        }
        std::thread::sleep(Duration::from_millis(20));
    }
    if foreground() == hwnd {
        Ok(())
    } else {
        Err(MediaError::failed(
            "o Windows não permitiu trazer a janela para o primeiro plano",
        ))
    }
}

/// Põe o cursor no centro da área cliente da janela. O Windows entrega cliques à janela sob o
/// cursor (não à janela em foco); sem isto, um clique "na janela focada" pode cair em outra.
pub(crate) fn center_cursor_in(hwnd: isize) -> Result<(), MediaError> {
    let h = hwnd_from(hwnd);
    let mut rect = RECT::default();
    // SAFETY: HWND de janela existente e ponteiros para structs locais.
    unsafe {
        GetClientRect(h, &mut rect)
            .map_err(|e| MediaError::failed(format!("GetClientRect falhou: {e}")))?;
        let mut center = POINT {
            x: (rect.right - rect.left) / 2,
            y: (rect.bottom - rect.top) / 2,
        };
        if !ClientToScreen(h, &mut center).as_bool() {
            return Err(MediaError::failed("ClientToScreen falhou"));
        }
        SetCursorPos(center.x, center.y)
            .map_err(|e| MediaError::failed(format!("SetCursorPos falhou: {e}")))?;
    }
    Ok(())
}

/// Foca a primeira janela visível cujo título contém `fragment` (operação bloqueante).
pub(crate) fn focus_window_by_title(fragment: &str) -> Result<WindowInfo, MediaError> {
    let info = find_window_by_title(fragment).ok_or_else(|| {
        MediaError::invalid(format!(
            "nenhuma janela visível com título contendo \"{}\"",
            fragment.trim()
        ))
    })?;
    bring_to_foreground(info.hwnd)?;
    tracing::debug!(title = %info.title, pid = info.pid, "janela em primeiro plano");
    Ok(info)
}
