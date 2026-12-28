//! O que o jogo desenha em um quadro, na ordem: em que imagens, com que profundidade e quantos desenhos. É como se descobre, num jogo
//! novo, onde estão a profundidade, o movimento e a imagem sem o HUD.

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering::*};
use std::sync::{Mutex, PoisonError};

use mb_loader::hooks::VtableHook;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT;
use windows::core::{Interface, Result};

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
static HOOKS: Mutex<Vec<VtableHook>> = Mutex::new(Vec::new());

/// Do contexto principal e dos que montam listas: são tabelas de funções diferentes.
static TARGETS: [AtomicUsize; 2] = [const { AtomicUsize::new(0) }; 2];
static DRAW: [AtomicUsize; 2] = [const { AtomicUsize::new(0) }; 2];
static DRAW_INDEXED: [AtomicUsize; 2] = [const { AtomicUsize::new(0) }; 2];

type TargetsFn = unsafe extern "system" fn(*mut c_void, u32, *const *mut c_void, *mut c_void);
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

unsafe extern "system" fn set_targets<const K: usize>(
    this: *mut c_void,
    count: u32,
    views: *const *mut c_void,
    depth: *mut c_void,
) {
    if ON.load(Relaxed) {
        let views = if views.is_null() {
            &[]
        } else {
            // SAFETY: o jogo passa `count` vistas.
            unsafe { std::slice::from_raw_parts(views, count as usize) }
        };
        let targets = views.iter().filter_map(|v| image(*v, target_format));
        let pass = Pass {
            context: this as usize,
            targets: targets.collect(),
            depth: image(depth, depth_format),
            draws: 0,
        };
        passes().push(pass);
    }
    // SAFETY: gravado antes de o gancho existir; argumentos do jogo.
    unsafe {
        std::mem::transmute::<usize, TargetsFn>(TARGETS[K].load(Acquire))(this, count, views, depth)
    }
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

fn hook<const K: usize>(context: &ID3D11DeviceContext) -> std::result::Result<(), String> {
    let index = |at: usize| at / size_of::<usize>();
    let all = [
        (
            index(std::mem::offset_of!(
                ID3D11DeviceContext_Vtbl,
                OMSetRenderTargets
            )),
            set_targets::<K> as *const () as usize,
            &TARGETS[K],
        ),
        (
            index(std::mem::offset_of!(ID3D11DeviceContext_Vtbl, Draw)),
            draw::<K> as *const () as usize,
            &DRAW[K],
        ),
        (
            index(std::mem::offset_of!(ID3D11DeviceContext_Vtbl, DrawIndexed)),
            draw_indexed::<K> as *const () as usize,
            &DRAW_INDEXED[K],
        ),
    ];
    for (index, detour, original) in all {
        // SAFETY: objeto vivo; posição tirada do tipo dele e desvio com a mesma assinatura.
        let mut hook = unsafe { VtableHook::new(context.as_raw(), index, detour) }
            .map_err(|e| e.to_string())?;
        original.store(hook.original(), Release);
        // SAFETY: o original foi guardado na linha acima.
        unsafe { hook.install() }.map_err(|e| e.to_string())?;
        (HOOKS.lock().unwrap_or_else(PoisonError::into_inner)).push(hook);
    }
    Ok(())
}

/// Põe os ganchos no contexto do jogo. Chame uma vez.
pub fn install(device: &ID3D11Device) -> std::result::Result<(), String> {
    // SAFETY: objeto vivo.
    let made: Result<_> = unsafe {
        device.GetImmediateContext().and_then(|now| {
            let mut later = None;
            device.CreateDeferredContext(0, Some(&mut later))?;
            Ok((now, later))
        })
    };
    let (now, later) = made.map_err(|e| e.to_string())?;
    hook::<0>(&now)?;
    let own = |c: &ID3D11DeviceContext| Interface::vtable(c) as *const _ as usize;
    match later {
        Some(later) if own(&later) != own(&now) => hook::<1>(&later),
        _ => Ok(()),
    }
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
