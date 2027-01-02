//! A janela do jogo sem bordas, do tamanho do monitor. A tela cheia exclusiva fica fechada: nela, o jogo muda a resolução do Windows.
//!
//! O jogo desenha na resolução dele. Quem sabe mudá-la antes de o jogo abrir pergunta a [`image_for`]: a do monitor ou, com o DLSS
//! ampliando, uma menor, que o DLSS leva até a do monitor.

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicU64, AtomicUsize, Ordering::*};
use std::time::{Duration, Instant};

use mb_dlss::Mode;
use mb_vr_d3d12::Log;
use windows::Win32::Foundation::{HWND, RECT, S_OK};
use windows::Win32::Graphics::Dxgi::{DXGI_MWA_NO_ALT_ENTER, IDXGIFactory};
use windows::Win32::Graphics::Gdi::{
    DEVMODEW, ENUM_CURRENT_SETTINGS, EnumDisplaySettingsW, GetMonitorInfoW,
    MONITOR_DEFAULTTONEAREST, MONITORINFO, MONITORINFOEXW, MonitorFromWindow,
};
use windows::Win32::UI::HiDpi::{
    DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2, SetProcessDpiAwarenessContext,
};
use windows::Win32::UI::WindowsAndMessaging::*;
use windows::core::{HRESULT, Interface, PCWSTR};

use crate::{present, targets};

const LOOK_AGAIN: Duration = Duration::from_millis(500);
/// O que faz a borda de uma janela.
const FRAME: u32 =
    WS_CAPTION.0 | WS_THICKFRAME.0 | WS_MINIMIZEBOX.0 | WS_MAXIMIZEBOX.0 | WS_SYSMENU.0;

static WINDOW: AtomicUsize = AtomicUsize::new(0);
static EXCLUSIVE: AtomicBool = AtomicBool::new(false);
/// A pessoa quer a janela do tamanho do monitor.
static WANT: AtomicBool = AtomicBool::new(false);
/// O jogo desenha maior que o monitor: a janela o ocupa, escolha a pessoa o que escolher.
static LARGER: AtomicBool = AtomicBool::new(false);
/// O tamanho do monitor que a janela ocupa: largura nos 32 bits altos. Zero = ela não ocupa.
static FILLED: AtomicU64 = AtomicU64::new(0);
/// O tamanho que o headset pede, como em [`FILLED`]. Zero = o jogo não disse.
static EYES: AtomicU64 = AtomicU64::new(0);
/// A janela em que o Alt+Enter do DXGI já foi desligado.
static KEYED: AtomicUsize = AtomicUsize::new(0);
static ORIGINAL: AtomicUsize = AtomicUsize::new(0);
/// Quantas vezes a tela cheia exclusiva foi recusada.
static REFUSED: AtomicUsize = AtomicUsize::new(0);

/// A maior ampliação que o DLSS aceita.
const MOST: u32 = 3;

type SetFn = unsafe extern "system" fn(*mut c_void, i32, *mut c_void) -> HRESULT;

/// O jogo pede a tela cheia exclusiva, ou sai dela.
unsafe extern "system" fn set_exclusive(
    this: *mut c_void,
    whole: i32,
    output: *mut c_void,
) -> HRESULT {
    if whole != 0 && WANT.load(Acquire) {
        REFUSED.fetch_add(1, Relaxed);
        // Para o jogo, deu certo: com um erro, há quem peça de novo a cada quadro.
        return S_OK;
    }
    // SAFETY: gravado antes de o gancho existir; os argumentos são os do jogo.
    unsafe { std::mem::transmute::<usize, SetFn>(ORIGINAL.load(Acquire))(this, whole, output) }
}

/// Chame antes de o jogo criar a janela, se ela vai ocupar o monitor: a tela cheia exclusiva fica fechada desde o começo, e a janela
/// passa a ser medida em pontos de verdade, mesmo com a escala do Windows acima de 100%.
pub fn claim() {
    WANT.store(true, Release);
    // SAFETY: só muda este processo. Recusa se o jogo já escolheu, e então vale a escolha dele.
    let _ = unsafe { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) };
}

/// Como [`claim`], para o jogo que vai desenhar maior que o monitor por causa do headset: uma janela desse tamanho sairia da tela.
pub fn claim_larger() {
    LARGER.store(true, Release);
    claim();
}

/// O tamanho da imagem que o headset pede: é até ele que o DLSS amplia em VR, seja qual for o tamanho em que o jogo desenha.
pub fn for_headset(size: [u32; 2]) {
    EYES.store(u64::from(size[0]) << 32 | u64::from(size[1]), Release);
}

pub(crate) fn headset_size() -> Option<[u32; 2]> {
    let size = EYES.load(Acquire);
    (size != 0).then_some([(size >> 32) as u32, size as u32])
}

/// O tamanho do monitor que a janela do jogo ocupa por escolha da pessoa.
pub(crate) fn filled() -> Option<[u32; 2]> {
    let size = FILLED.load(Acquire);
    (size != 0).then_some([(size >> 32) as u32, size as u32])
}

/// O jogo está na tela cheia exclusiva, onde nada nosso aparece por cima.
pub(crate) fn is_exclusive() -> bool {
    EXCLUSIVE.load(Relaxed)
}

/// A resolução de agora de um monitor, em pontos de verdade. Sem nome, a do principal.
fn mode_of(device: PCWSTR) -> Option<[u32; 2]> {
    let mut mode = DEVMODEW {
        dmSize: size_of::<DEVMODEW>() as u16,
        ..Default::default()
    };
    // SAFETY: estrutura com o tamanho certo; nome terminado em zero, ou nulo.
    unsafe { EnumDisplaySettingsW(device, ENUM_CURRENT_SETTINGS, &mut mode) }
        .as_bool()
        .then_some([mode.dmPelsWidth, mode.dmPelsHeight])
        .filter(|size| !size.contains(&0))
}

/// O monitor principal: é nele que um jogo abre.
pub fn main_screen() -> Option<[u32; 2]> {
    mode_of(PCWSTR::null())
}

/// O maior tamanho dentro de `screen` com a forma de `image`.
pub(crate) fn shape(screen: [u32; 2], image: [u32; 2]) -> [u32; 2] {
    let [sw, sh] = screen.map(u64::from);
    let [w, h] = image.map(|v| u64::from(v.max(1)));
    let (width, height) = if sw * h <= sh * w {
        (sw, sw * h / w)
    } else {
        (sh * w / h, sh)
    };
    // Um pixel de arredondamento não vale uma faixa.
    let close = |a: u64, b: u64| if b - a <= 2 { b } else { a };
    [close(width, sw) as u32, close(height, sh) as u32]
}

/// Em que tamanho o jogo deve desenhar para encher `screen`, entre os que ele oferece (`sizes`). Com o DLSS ampliando, o mais perto do que
/// o modo pede; a saída dele é sempre do tamanho do monitor.
pub fn image_for(screen: [u32; 2], mode: Option<Mode>, sizes: &[[u32; 2]]) -> Option<[u32; 2]> {
    let fits = |s: &&[u32; 2]| s[0] <= screen[0] && s[1] <= screen[1];
    let full = *sizes.iter().filter(fits).max_by_key(|s| s[0])?;
    let Some(mode) = mode.filter(|m| *m != Mode::Dlaa) else {
        return Some(full);
    };
    let to = shape(screen, full);
    let ideal = mode.input(to)[0];
    let near = (sizes.iter().filter(fits))
        .filter(|s| s[0] * MOST >= to[0])
        .min_by_key(|s| s[0].abs_diff(ideal));
    Some(near.copied().unwrap_or(full))
}

/// Passa a saber qual é a janela do jogo.
pub(crate) fn start() -> Result<(), String> {
    let sample = present::sample().map_err(|e| e.to_string())?;
    let at = Interface::vtable(&sample).base__.SetFullscreenState as usize;
    targets::hook(at, set_exclusive as *const () as usize, &ORIGINAL)?;
    present::watch(Box::new(|swapchain| {
        if !present::frames().is_multiple_of(30) {
            return;
        }
        let mut whole = windows::core::BOOL::default();
        // SAFETY: chamado de dentro do `Present` desta swapchain.
        unsafe {
            if let Ok(desc) = swapchain.GetDesc() {
                let window = desc.OutputWindow;
                let new = window.0.expose_provenance();
                WINDOW.store(new, Relaxed);
                if WANT.load(Relaxed) && KEYED.swap(new, Relaxed) != new {
                    // Alt+Enter é do DXGI, e não passa pelo jogo.
                    let factory = swapchain.GetParent::<IDXGIFactory>();
                    let _ = factory.map(|f| f.MakeWindowAssociation(window, DXGI_MWA_NO_ALT_ENTER));
                }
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

/// Onde está o monitor da janela, e a resolução dele.
fn monitor(window: HWND) -> Option<(RECT, Option<[u32; 2]>)> {
    let mut info = MONITORINFOEXW::default();
    info.monitorInfo.cbSize = size_of::<MONITORINFOEXW>() as u32;
    // SAFETY: a estrutura maior começa pela menor, e o tamanho diz qual é.
    unsafe {
        GetMonitorInfoW(
            MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST),
            (&raw mut info).cast::<MONITORINFO>(),
        )
    }
    .as_bool()
    .then(|| {
        (
            info.monitorInfo.rcMonitor,
            mode_of(PCWSTR(info.szDevice.as_ptr())),
        )
    })
}

/// O maior lugar dentro de `screen`, no meio, com a forma de `image`.
fn fit(screen: RECT, image: [i32; 2]) -> RECT {
    let size = [screen.right - screen.left, screen.bottom - screen.top];
    let whole = |v: i32| v.max(1) as u32;
    let [width, height] = shape(size.map(whole), image.map(whole)).map(|v| v as i32);
    let left = screen.left + (size[0] - width) / 2;
    let top = screen.top + (size[1] - height) / 2;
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
    refused: bool,
}

impl Full {
    /// Acompanha a escolha da pessoa e o que o jogo faz com a janela.
    pub fn turn(&mut self, want: bool, log: &Log) {
        let want = want || LARGER.load(Acquire);
        WANT.store(want, Release);
        if self.looked.is_some_and(|at| at.elapsed() < LOOK_AGAIN) {
            return;
        }
        self.looked = Some(Instant::now());
        let handle = WINDOW.load(Relaxed);
        let window = HWND(std::ptr::with_exposed_provenance_mut(handle));
        if !self.refused && REFUSED.load(Relaxed) > 0 {
            self.refused = true;
            log.line("o jogo pediu a tela cheia exclusiva, que muda a resolução do monitor: fica em janela, sem bordas");
        }
        if !want || EXCLUSIVE.load(Relaxed) {
            FILLED.store(0, Release);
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
        let Some(((_, _, image), (screen, size))) = self.before.zip(monitor(window)) else {
            return;
        };
        let size = size.map_or(0, |[w, h]| u64::from(w) << 32 | u64::from(h));
        FILLED.store(size, Release);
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

    const SIZES: [[u32; 2]; 12] = [
        [800, 450],
        [1024, 576],
        [1152, 648],
        [1280, 720],
        [1440, 810],
        [1600, 900],
        [1680, 945],
        [1920, 1080],
        [2048, 1152],
        [2560, 1440],
        [3200, 1800],
        [3840, 2160],
    ];

    #[test]
    fn the_game_draws_at_the_monitor_or_at_what_dlss_asks() {
        let at = |screen, mode| image_for(screen, mode, &SIZES).unwrap();
        let two_k = [2560, 1440];
        assert_eq!(at(two_k, None), two_k);
        assert_eq!(at(two_k, Some(Mode::Dlaa)), two_k);
        assert_eq!(at(two_k, Some(Mode::Quality)), [1680, 945]);
        assert_eq!(at(two_k, Some(Mode::Performance)), [1280, 720]);
        // 800x450 está mais perto, mas passaria do que o DLSS amplia.
        assert_eq!(at(two_k, Some(Mode::Ultra)), [1024, 576]);
        assert_eq!(at([3840, 2160], Some(Mode::Quality)), two_k);
        assert_eq!(at([1920, 1080], Some(Mode::Quality)), [1280, 720]);
        // Mais largo do que o jogo sabe: a altura manda.
        assert_eq!(at([3440, 1440], None), two_k);
        assert_eq!(image_for([640, 360], None, &SIZES), None);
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
            let (screen, size) = monitor(window).unwrap();
            assert_eq!(filled(), size);
            assert!(size.is_some());
            // SAFETY: recusada antes de olhar o objeto.
            let said = set_exclusive(std::ptr::null_mut(), 1, std::ptr::null_mut());
            assert_eq!((said, REFUSED.load(Relaxed)), (S_OK, 1));
            assert!(now.at.left == screen.left || now.at.top == screen.top);
            full.looked = None;
            full.turn(false, &log);
            assert_eq!(look(window).unwrap(), first);
            assert_eq!(filled(), None);
            DestroyWindow(window).unwrap();
        }
    }
}
