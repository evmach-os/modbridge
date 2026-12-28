//! Avisa antes de cada quadro que o jogo mostra, na thread dele.

use std::cell::Cell;
use std::ffi::c_void;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::atomic::{AtomicU64, AtomicUsize, Ordering::*};
use std::sync::{OnceLock, PoisonError, RwLock};

use windows::Win32::Foundation::HMODULE;
use windows::Win32::Graphics::Direct3D::D3D_DRIVER_TYPE_WARP;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;
pub use windows::Win32::Graphics::Dxgi::IDXGISwapChain;
use windows::Win32::Graphics::Dxgi::*;
use windows::core::{HRESULT, Interface, Result};

use crate::targets;

/// Chamado na thread do jogo, com a imagem pronta e ainda não mostrada: não espere por nada.
pub type Listener = Box<dyn Fn(&IDXGISwapChain) + Send + Sync>;

type PresentFn = unsafe extern "system" fn(*mut c_void, u32, DXGI_PRESENT) -> HRESULT;
type Present1Fn = unsafe extern "system" fn(
    *mut c_void,
    u32,
    DXGI_PRESENT,
    *const DXGI_PRESENT_PARAMETERS,
) -> HRESULT;

static ORIGINALS: [AtomicUsize; 2] = [const { AtomicUsize::new(0) }; 2];
static LISTENERS: RwLock<Vec<Listener>> = RwLock::new(Vec::new());
static INSTALLED: OnceLock<std::result::Result<(), String>> = OnceLock::new();
static FRAMES: AtomicU64 = AtomicU64::new(0);

thread_local! {
    /// Um `Present` que chama o outro conta uma vez só.
    static INSIDE: Cell<bool> = const { Cell::new(false) };
}

/// Quadros mostrados desde que começamos a olhar.
pub fn frames() -> u64 {
    FRAMES.load(Relaxed)
}

/// Uma swapchain nossa, sem janela, só para mostrar a tabela de funções. A do jogo usa a mesma.
pub(crate) fn sample() -> Result<IDXGISwapChain1> {
    // SAFETY: estruturas completas, vivas durante as chamadas.
    unsafe {
        let mut device = None;
        D3D11CreateDevice(
            None,
            D3D_DRIVER_TYPE_WARP,
            HMODULE::default(),
            D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            None,
            D3D11_SDK_VERSION,
            Some(&mut device),
            None,
            None,
        )?;
        let device = device.ok_or_else(windows::core::Error::empty)?;
        let factory: IDXGIFactory2 = CreateDXGIFactory1()?;
        let desc = DXGI_SWAP_CHAIN_DESC1 {
            Width: 16,
            Height: 16,
            Format: DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            BufferUsage: DXGI_USAGE_RENDER_TARGET_OUTPUT,
            BufferCount: 2,
            Scaling: DXGI_SCALING_STRETCH,
            SwapEffect: DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
            AlphaMode: DXGI_ALPHA_MODE_IGNORE,
            ..Default::default()
        };
        factory.CreateSwapChainForComposition(&device, &desc, None)
    }
}

/// Passa a avisar `listener`, até o processo acabar. Não chame da thread de desenho do jogo.
pub fn watch(listener: Listener) -> std::result::Result<(), String> {
    (LISTENERS.write().unwrap_or_else(PoisonError::into_inner)).push(listener);
    INSTALLED.get_or_init(install).clone()
}

/// Os ganchos ficam nas funções, e não na tabela do DXGI. A sobreposição da Steam olha a tabela quando uma swapchain nasce, prende-se à
/// função que estiver lá e só lembra da última: com o nosso desvio na tabela, a nossa saída o faria sumir do caminho do jogo.
fn install() -> std::result::Result<(), String> {
    let sample = sample().map_err(|e| format!("não criei a swapchain de exemplo: {e}"))?;
    let table = Interface::vtable(&sample);
    let shown = table.base__.Present as usize;
    let shown1 = table.Present1 as usize;
    targets::hook(shown, present as *const () as usize, &ORIGINALS[0])?;
    targets::hook(shown1, present1 as *const () as usize, &ORIGINALS[1])
}

/// O que fazer depois do `Present`.
struct Outer {
    /// É o de fora.
    outer: bool,
    /// E um quadro do jogo.
    frame: bool,
}

impl Outer {
    fn before(this: *mut c_void, flags: DXGI_PRESENT) -> Self {
        let outer = !INSIDE.replace(true);
        // SAFETY: quem chamou está usando este objeto agora.
        let swapchain = unsafe { IDXGISwapChain::from_raw_borrowed(&this) };
        // Uma em DirectX 12 é a nossa saída, e não o jogo.
        // SAFETY: idem.
        let game = |s: &IDXGISwapChain| unsafe { s.GetDevice::<ID3D11Device>() }.is_ok();
        let frame = outer && flags.0 & DXGI_PRESENT_TEST.0 == 0 && swapchain.is_some_and(game);
        if let Some(s) = swapchain.filter(|_| frame) {
            FRAMES.fetch_add(1, Relaxed);
            // Um pânico nosso não pode derrubar o jogo.
            let _ = catch_unwind(AssertUnwindSafe(|| {
                for l in &*LISTENERS.read().unwrap_or_else(PoisonError::into_inner) {
                    l(s);
                }
                mb_latency::service::before_present();
            }));
        }
        Self { outer, frame }
    }

    fn after(self) {
        if self.frame {
            let _ = catch_unwind(mb_latency::service::after_present);
        }
        if self.outer {
            INSIDE.set(false);
        }
    }
}

unsafe extern "system" fn present(this: *mut c_void, sync: u32, flags: DXGI_PRESENT) -> HRESULT {
    let outer = Outer::before(this, flags);
    // SAFETY: gravado antes de o gancho existir; os argumentos são os do jogo.
    let result = unsafe {
        std::mem::transmute::<usize, PresentFn>(ORIGINALS[0].load(Acquire))(this, sync, flags)
    };
    outer.after();
    mb_vr_d3d12::flat::answer(result)
}

unsafe extern "system" fn present1(
    this: *mut c_void,
    sync: u32,
    flags: DXGI_PRESENT,
    parameters: *const DXGI_PRESENT_PARAMETERS,
) -> HRESULT {
    let outer = Outer::before(this, flags);
    // SAFETY: idem.
    let result = unsafe {
        std::mem::transmute::<usize, Present1Fn>(ORIGINALS[1].load(Acquire))(
            this, sync, flags, parameters,
        )
    };
    outer.after();
    mb_vr_d3d12::flat::answer(result)
}

#[cfg(test)]
mod tests {
    use std::sync::{Arc, Mutex};

    use super::*;

    #[test]
    fn each_shown_frame_is_told_once_and_can_be_copied() {
        let seen = Arc::new(Mutex::new(Vec::new()));
        let ours = seen.clone();
        watch(Box::new(move |s| {
            ours.lock().unwrap().push(crate::picture::take(s).unwrap());
        }))
        .unwrap();
        let swapchain = sample().unwrap();
        // SAFETY: objetos vivos, nesta thread.
        unsafe {
            let device: ID3D11Device = swapchain.GetDevice().unwrap();
            let context = device.GetImmediateContext().unwrap();
            let buffer: ID3D11Texture2D = swapchain.GetBuffer(0).unwrap();
            let mut view = None;
            device
                .CreateRenderTargetView(&buffer, None, Some(&mut view))
                .unwrap();
            context.ClearRenderTargetView(view.as_ref().unwrap(), &[1.0, 0.0, 0.2, 1.0]);
            swapchain.Present(0, DXGI_PRESENT(0)).ok().unwrap();
            let none = DXGI_PRESENT_PARAMETERS::default();
            swapchain.Present1(0, DXGI_PRESENT(0), &none).ok().unwrap();
            let _ = swapchain.Present(0, DXGI_PRESENT_TEST);
        }
        let seen = seen.lock().unwrap();
        assert_eq!(seen.len(), 2);
        assert_eq!((seen[0].width, seen[0].height), (16, 16));
        assert_eq!(seen[0].rgba[..4], [255, 0, 51, 255]);
    }
}
