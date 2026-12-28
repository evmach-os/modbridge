//! Em que imagens o jogo vai desenhar, a cada troca. Os ganchos ficam nas funções, que são as mesmas para todo dispositivo (a tabela
//! é que muda de um para outro).

use std::ffi::c_void;
use std::sync::atomic::{AtomicUsize, Ordering::*};
use std::sync::{Mutex, OnceLock, PoisonError};

use mb_loader::hooks::InlineHook;
use windows::Win32::Foundation::HMODULE;
use windows::Win32::Graphics::Direct3D::D3D_DRIVER_TYPE_WARP;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT;
use windows::core::{Interface, Result};

use crate::views::{self, Change};

/// O que o jogo acabou de pedir. Vale só durante a chamada, antes de o pedido chegar ao D3D11.
pub struct Bound<'a> {
    /// O principal, ou um que só monta uma lista para depois.
    pub context: &'a ID3D11DeviceContext,
    pub(crate) targets: &'a [*mut c_void],
    pub(crate) depth: *mut c_void,
}

impl Bound<'_> {
    /// Quantas imagens de verdade.
    pub fn count(&self) -> usize {
        self.targets.iter().filter(|t| !t.is_null()).count()
    }

    pub fn target(&self, i: usize) -> Option<ID3D11Texture2D> {
        texture(self.targets.get(i)?)
    }

    /// O formato em que ele vai desenhar na imagem `i`.
    pub(crate) fn format(&self, i: usize) -> Option<DXGI_FORMAT> {
        // SAFETY: como em `texture`: a vista é de um alvo de desenho, e vive durante a chamada.
        let view = unsafe { ID3D11RenderTargetView::from_raw_borrowed(self.targets.get(i)?) }?;
        let mut desc = D3D11_RENDER_TARGET_VIEW_DESC::default();
        // SAFETY: idem; estrutura nossa.
        unsafe { view.GetDesc(&mut desc) };
        Some(desc.Format)
    }

    pub fn depth(&self) -> Option<ID3D11Texture2D> {
        texture(&self.depth)
    }
}

fn texture(view: &*mut c_void) -> Option<ID3D11Texture2D> {
    // SAFETY: o jogo acabou de passar esta vista, viva durante a chamada; nulo vira `None`.
    let view = unsafe { ID3D11View::from_raw_borrowed(view) }?;
    // SAFETY: vista viva.
    unsafe { view.GetResource() }.ok()?.cast().ok()
}

/// O que fazer com o pedido do jogo.
#[derive(Default)]
pub enum Answer {
    #[default]
    Same,
    /// A mesma imagem, com a área de desenho deslocada (em pontos).
    Moved([f32; 2]),
    /// Outra imagem, tantas vezes maior.
    Instead {
        target: ID3D11RenderTargetView,
        depth: Option<ID3D11DepthStencilView>,
        times: [f32; 2],
    },
}

/// Chamado na thread que desenha, ou que monta a lista: não espere por nada.
pub type Listener = fn(&Bound) -> Answer;

/// Um para cada parte deste crate.
static LISTENERS: [OnceLock<Listener>; 2] = [const { OnceLock::new() }; 2];
pub(crate) const TRACE: usize = 0;
pub(crate) const FEED: usize = 1;

static INSTALLED: OnceLock<std::result::Result<(), String>> = OnceLock::new();
static HOOKS: Mutex<Vec<InlineHook>> = Mutex::new(Vec::new());
/// Do contexto principal e dos que montam listas.
static ORIGINALS: [AtomicUsize; 2] = [const { AtomicUsize::new(0) }; 2];

type SetFn = unsafe extern "system" fn(*mut c_void, u32, *const *mut c_void, *mut c_void);

unsafe extern "system" fn set<const K: usize>(
    this: *mut c_void,
    count: u32,
    targets: *const *mut c_void,
    depth: *mut c_void,
) {
    // SAFETY: o contexto é do jogo, que passa `count` vistas.
    unsafe {
        let original: SetFn = std::mem::transmute(ORIGINALS[K].load(Acquire));
        if views::is_ours() {
            return original(this, count, targets, depth);
        }
        let mut answer = Answer::Same;
        if let Some(context) = ID3D11DeviceContext::from_raw_borrowed(&this) {
            let targets = if targets.is_null() {
                &[]
            } else {
                std::slice::from_raw_parts(targets, count as usize)
            };
            let bound = Bound {
                context,
                targets,
                depth,
            };
            for l in LISTENERS.iter().filter_map(OnceLock::get) {
                // Um pânico nosso não pode derrubar o jogo.
                let tell = std::panic::AssertUnwindSafe(|| l(&bound));
                match std::panic::catch_unwind(tell) {
                    Ok(Answer::Same) | Err(_) => {}
                    Ok(other) => answer = other,
                }
            }
        }
        let change = match &answer {
            Answer::Same => Change::None,
            Answer::Moved(by) => Change::Move(*by),
            Answer::Instead { times, .. } => Change::Scale(*times),
        };
        match &answer {
            Answer::Instead { target, depth, .. } => {
                let depth = depth
                    .as_ref()
                    .map_or(std::ptr::null_mut(), Interface::as_raw);
                original(this, 1, &target.as_raw(), depth);
            }
            _ => original(this, count, targets, depth),
        }
        views::change::<K>(this, change);
    }
}

/// Troca uma função do D3D11 pela nossa.
pub(crate) fn hook(
    target: usize,
    detour: usize,
    original: &AtomicUsize,
) -> std::result::Result<(), String> {
    // SAFETY: função do D3D11, que não é descarregado com o jogo aberto; quem chama garante a mesma assinatura.
    let mut hook = unsafe { InlineHook::new(target, detour) }.map_err(|e| e.to_string())?;
    original.store(hook.trampoline(), Release);
    // SAFETY: o original foi guardado na linha acima.
    unsafe { hook.install() }.map_err(|e| e.to_string())?;
    (HOOKS.lock().unwrap_or_else(PoisonError::into_inner)).push(hook);
    Ok(())
}

/// Um contexto principal e um que monta listas, só para mostrar onde estão as funções.
pub(crate) fn samples() -> std::result::Result<[ID3D11DeviceContext; 2], String> {
    let (mut now, mut later) = (None, None);
    // SAFETY: estruturas nossas, vivas durante as chamadas.
    let made: Result<()> = unsafe {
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
            Some(&mut now),
        )
        .and_then(|()| {
            let device = device.ok_or_else(windows::core::Error::empty)?;
            device.CreateDeferredContext(0, Some(&mut later))
        })
    };
    made.map_err(|e| e.to_string())?;
    let (now, later) = now.zip(later).ok_or("sem contexto de exemplo")?;
    Ok([now, later])
}

pub(crate) fn listen(who: usize, listener: Listener) -> std::result::Result<(), String> {
    let _ = LISTENERS[who].set(listener);
    let install = || {
        let both = samples()?;
        views::install(&both)?;
        let [now, later] = both;
        let function = |c: &ID3D11DeviceContext| Interface::vtable(c).OMSetRenderTargets as usize;
        hook(
            function(&now),
            set::<0> as *const () as usize,
            &ORIGINALS[0],
        )?;
        hook(
            function(&later),
            set::<1> as *const () as usize,
            &ORIGINALS[1],
        )
    };
    INSTALLED.get_or_init(install).clone()
}
