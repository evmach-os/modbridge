//! O que o jogo desenha em um quadro, na ordem: em que imagens, com que profundidade e quantos desenhos. É como se descobre, num jogo
//! novo, onde estão a profundidade, o movimento e a imagem sem o HUD.

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering::*};
use std::sync::{Mutex, PoisonError};

use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::Interface;

use crate::targets::{self, Answer, Bound};

/// Uma imagem usada pelo jogo.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Image {
    /// Serve para comparar: o objeto pode já não existir.
    pub id: usize,
    pub width: u32,
    pub height: u32,
    pub format: i32,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Pass {
    /// Em que lista de comandos: o jogo pode montar várias ao mesmo tempo.
    pub context: usize,
    pub targets: Vec<Image>,
    pub depth: Option<Image>,
    pub draws: u32,
}

/// Ligado = guardando este quadro.
static ON: AtomicBool = AtomicBool::new(false);
static PASSES: Mutex<Vec<Pass>> = Mutex::new(Vec::new());

/// Do contexto principal e dos que montam listas: são tabelas de funções diferentes.
static DRAW: [AtomicUsize; 2] = [const { AtomicUsize::new(0) }; 2];
static DRAW_INDEXED: [AtomicUsize; 2] = [const { AtomicUsize::new(0) }; 2];

type DrawFn = unsafe extern "system" fn(*mut c_void, u32, u32);
type DrawIndexedFn = unsafe extern "system" fn(*mut c_void, u32, u32, i32);

fn image(view: *mut c_void, format: impl Fn(&ID3D11View) -> DXGI_FORMAT) -> Option<Image> {
    // SAFETY: o jogo acabou de passar esta vista, viva durante a chamada; nulo vira `None`.
    unsafe {
        let view = ID3D11View::from_raw_borrowed(&view)?;
        let texture: ID3D11Texture2D = view.GetResource().ok()?.cast().ok()?;
        let mut desc = D3D11_TEXTURE2D_DESC::default();
        texture.GetDesc(&mut desc);
        Some(Image {
            id: texture.as_raw() as usize,
            width: desc.Width,
            height: desc.Height,
            format: format(view).0,
        })
    }
}

fn target_format(view: &ID3D11View) -> DXGI_FORMAT {
    let mut desc = D3D11_RENDER_TARGET_VIEW_DESC::default();
    if let Ok(v) = view.cast::<ID3D11RenderTargetView>() {
        // SAFETY: estrutura nossa.
        unsafe { v.GetDesc(&mut desc) };
    }
    desc.Format
}

fn depth_format(view: &ID3D11View) -> DXGI_FORMAT {
    let mut desc = D3D11_DEPTH_STENCIL_VIEW_DESC::default();
    if let Ok(v) = view.cast::<ID3D11DepthStencilView>() {
        // SAFETY: estrutura nossa.
        unsafe { v.GetDesc(&mut desc) };
    }
    desc.Format
}

fn passes() -> std::sync::MutexGuard<'static, Vec<Pass>> {
    PASSES.lock().unwrap_or_else(PoisonError::into_inner)
}

fn drew(context: *mut c_void) {
    if ON.load(Relaxed) {
        let mut all = passes();
        let last = all.iter_mut().rev().find(|p| p.context == context as usize);
        if let Some(p) = last {
            p.draws += 1;
        }
    }
}

fn on_targets(bound: &Bound) -> Answer {
    if ON.load(Relaxed) {
        let targets = bound
            .targets
            .iter()
            .filter_map(|v| image(*v, target_format));
        let pass = Pass {
            context: bound.context.as_raw() as usize,
            targets: targets.collect(),
            depth: image(bound.depth, depth_format),
            draws: 0,
        };
        passes().push(pass);
    }
    Answer::Same
}

unsafe extern "system" fn draw<const K: usize>(this: *mut c_void, count: u32, start: u32) {
    drew(this);
    // SAFETY: idem.
    unsafe { std::mem::transmute::<usize, DrawFn>(DRAW[K].load(Acquire))(this, count, start) }
}

unsafe extern "system" fn draw_indexed<const K: usize>(
    this: *mut c_void,
    count: u32,
    start: u32,
    base: i32,
) {
    drew(this);
    // SAFETY: idem.
    unsafe {
        std::mem::transmute::<usize, DrawIndexedFn>(DRAW_INDEXED[K].load(Acquire))(
            this, count, start, base,
        )
    }
}

/// Põe os ganchos. Chame uma vez.
pub fn install() -> std::result::Result<(), String> {
    targets::listen(targets::TRACE, on_targets)?;
    let [now, later] = targets::samples()?;
    let (n, l) = (Interface::vtable(&now), Interface::vtable(&later));
    let all = [
        (n.Draw as usize, draw::<0> as *const () as usize, &DRAW[0]),
        (l.Draw as usize, draw::<1> as *const () as usize, &DRAW[1]),
        (
            n.DrawIndexed as usize,
            draw_indexed::<0> as *const () as usize,
            &DRAW_INDEXED[0],
        ),
        (
            l.DrawIndexed as usize,
            draw_indexed::<1> as *const () as usize,
            &DRAW_INDEXED[1],
        ),
    ];
    all.into_iter()
        .try_for_each(|(target, detour, original)| targets::hook(target, detour, original))
}

/// Começa a guardar.
pub fn start() {
    passes().clear();
    ON.store(true, Release);
}

/// Para e devolve o que foi guardado.
pub fn stop() -> Vec<Pass> {
    ON.store(false, Release);
    std::mem::take(&mut *passes())
}

#[cfg(test)]
mod tests {
    use windows::Win32::Foundation::HMODULE;
    use windows::Win32::Graphics::Direct3D::D3D_DRIVER_TYPE_WARP;

    use super::*;

    #[test]
    fn sees_what_is_drawn_on_any_device() {
        // SAFETY: objetos vivos, nesta thread.
        unsafe {
            let mut device = None;
            D3D11CreateDevice(
                None,
                D3D_DRIVER_TYPE_WARP,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_FLAG(0),
                None,
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                None,
            )
            .unwrap();
            let device: ID3D11Device = device.unwrap();
            install().unwrap();
            let desc = D3D11_TEXTURE2D_DESC {
                Width: 32,
                Height: 8,
                MipLevels: 1,
                ArraySize: 1,
                Format: DXGI_FORMAT_R16G16_FLOAT,
                SampleDesc: DXGI_SAMPLE_DESC {
                    Count: 1,
                    Quality: 0,
                },
                BindFlags: D3D11_BIND_RENDER_TARGET.0 as u32,
                ..Default::default()
            };
            let (mut texture, mut view) = (None, None);
            device
                .CreateTexture2D(&desc, None, Some(&mut texture))
                .unwrap();
            device
                .CreateRenderTargetView(texture.as_ref().unwrap(), None, Some(&mut view))
                .unwrap();
            let mut later = None;
            device.CreateDeferredContext(0, Some(&mut later)).unwrap();
            let now = device.GetImmediateContext().unwrap();
            start();
            for context in [&now, later.as_ref().unwrap()] {
                context.OMSetRenderTargets(Some(std::slice::from_ref(&view)), None);
                context.Draw(3, 0);
            }
            let seen = stop();
            assert_eq!(seen.len(), 2);
            for p in seen {
                assert_eq!((p.draws, p.targets.len()), (1, 1));
                assert_eq!((p.targets[0].width, p.targets[0].height), (32, 8));
            }
        }
    }
}
