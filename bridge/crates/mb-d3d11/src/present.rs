//! Avisa antes de cada quadro que o jogo mostra, na thread dele.

use std::cell::Cell;
use std::ffi::c_void;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::atomic::{AtomicU64, AtomicUsize, Ordering::*};
use std::sync::{Mutex, OnceLock, PoisonError};

use mb_loader::hooks::VtableHook;
use windows::Win32::Foundation::HMODULE;
use windows::Win32::Graphics::Direct3D::D3D_DRIVER_TYPE_WARP;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;
pub use windows::Win32::Graphics::Dxgi::IDXGISwapChain;
use windows::Win32::Graphics::Dxgi::*;
use windows::core::{HRESULT, Interface, Result};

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
static LISTENER: OnceLock<Listener> = OnceLock::new();
static HOOKS: Mutex<Vec<VtableHook>> = Mutex::new(Vec::new());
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
fn sample() -> Result<IDXGISwapChain1> {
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

/// Passa a avisar `listener`, até o processo acabar. Só o primeiro vale. Não chame da thread de desenho do jogo.
pub fn watch(listener: Listener) -> std::result::Result<(), String> {
    LISTENER
        .set(listener)
        .map_err(|_| "a imagem do jogo já está sendo acompanhada".to_string())?;
    let sample = sample().map_err(|e| format!("não criei a swapchain de exemplo: {e}"))?;
    let index = |at: usize| at / size_of::<usize>();
    let all = [
        (
            index(std::mem::offset_of!(IDXGISwapChain_Vtbl, Present)),
            present as *const () as usize,
        ),
        (
            index(std::mem::offset_of!(IDXGISwapChain1_Vtbl, Present1)),
            present1 as *const () as usize,
        ),
    ];
    let mut hooks = HOOKS.lock().unwrap_or_else(PoisonError::into_inner);
    for ((index, detour), original) in all.into_iter().zip(&ORIGINALS) {
        // SAFETY: objeto vivo, com mais de `index` funções (posição tirada do tipo dele); os desvios têm a mesma assinatura, e o
        // DXGI nunca é descarregado com o jogo aberto.
        let mut hook = unsafe { VtableHook::new(sample.as_raw(), index, detour) }
            .map_err(|e| e.to_string())?;
        original.store(hook.original(), Release);
        // SAFETY: o original foi guardado na linha acima.
        unsafe { hook.install() }.map_err(|e| e.to_string())?;
        hooks.push(hook);
    }
    Ok(())
}

/// Avisa, se este é o `Present` de fora e um quadro de verdade. Devolve se é o de fora.
fn tell(this: *mut c_void, flags: DXGI_PRESENT) -> bool {
    let outer = !INSIDE.replace(true);
    if outer && flags.0 & DXGI_PRESENT_TEST.0 == 0 {
        FRAMES.fetch_add(1, Relaxed);
        // SAFETY: o jogo está usando este objeto agora.
        let swapchain = unsafe { IDXGISwapChain::from_raw_borrowed(&this) };
        if let Some((s, listener)) = swapchain.zip(LISTENER.get()) {
            // Um pânico nosso não pode derrubar o jogo.
            let _ = catch_unwind(AssertUnwindSafe(|| listener(s)));
        }
    }
    outer
}

unsafe extern "system" fn present(this: *mut c_void, sync: u32, flags: DXGI_PRESENT) -> HRESULT {
    let outer = tell(this, flags);
    // SAFETY: gravado antes de o gancho existir; os argumentos são os do jogo.
    let result = unsafe {
        std::mem::transmute::<usize, PresentFn>(ORIGINALS[0].load(Acquire))(this, sync, flags)
    };
    if outer {
        INSIDE.set(false);
    }
    result
}

unsafe extern "system" fn present1(
    this: *mut c_void,
    sync: u32,
    flags: DXGI_PRESENT,
    parameters: *const DXGI_PRESENT_PARAMETERS,
) -> HRESULT {
    let outer = tell(this, flags);
    // SAFETY: idem.
    let result = unsafe {
        std::mem::transmute::<usize, Present1Fn>(ORIGINALS[1].load(Acquire))(
            this, sync, flags, parameters,
        )
    };
    if outer {
        INSIDE.set(false);
    }
    result
}

#[cfg(test)]
mod tests {
    use std::sync::Arc;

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
