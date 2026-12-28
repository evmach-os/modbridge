//! A área em que o jogo desenha, trocada sem ele saber: deslocada por menos de um ponto para o DLSS (o tremor), ou esticada quando o
//! HUD vai para uma imagem maior. O jogo pode escolher a área antes ou depois da imagem: a conta é refeita nos dois casos.

use std::cell::Cell;
use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering::*};
use std::sync::{Mutex, MutexGuard, PoisonError};

use windows::Win32::Foundation::RECT;
use windows::Win32::Graphics::Direct3D11::{D3D11_VIEWPORT, ID3D11DeviceContext};
use windows::core::Interface;

use crate::targets::hook;

#[derive(Clone, Copy, Debug, PartialEq, Default)]
pub(crate) enum Change {
    #[default]
    None,
    /// Em pontos, para a direita e para baixo.
    Move([f32; 2]),
    Scale([f32; 2]),
}

impl Change {
    fn view(self, v: D3D11_VIEWPORT) -> D3D11_VIEWPORT {
        match self {
            Self::None => v,
            Self::Move([x, y]) => D3D11_VIEWPORT {
                TopLeftX: v.TopLeftX + x,
                TopLeftY: v.TopLeftY + y,
                ..v
            },
            Self::Scale([x, y]) => D3D11_VIEWPORT {
                TopLeftX: v.TopLeftX * x,
                TopLeftY: v.TopLeftY * y,
                Width: v.Width * x,
                Height: v.Height * y,
                ..v
            },
        }
    }

    fn rect(self, r: RECT) -> RECT {
        let Self::Scale([x, y]) = self else { return r };
        // Para fora: um corte não pode comer a borda de uma letra.
        RECT {
            left: (r.left as f32 * x).floor() as i32,
            top: (r.top as f32 * y).floor() as i32,
            right: (r.right as f32 * x).ceil() as i32,
            bottom: (r.bottom as f32 * y).ceil() as i32,
        }
    }
}

/// O que o jogo pediu num contexto.
#[derive(Default)]
struct Asked {
    context: usize,
    change: Change,
    views: Vec<D3D11_VIEWPORT>,
    rects: Vec<RECT>,
}

static ASKED: Mutex<Vec<Asked>> = Mutex::new(Vec::new());
static ON: AtomicBool = AtomicBool::new(false);
/// Do contexto principal e dos que montam listas.
static VIEWS: [AtomicUsize; 2] = [const { AtomicUsize::new(0) }; 2];
static RECTS: [AtomicUsize; 2] = [const { AtomicUsize::new(0) }; 2];

thread_local! {
    static OURS: Cell<bool> = const { Cell::new(false) };
}

/// O que `f` pedir ao D3D11 nesta thread é nosso, e não do jogo.
pub(crate) fn ours<T>(f: impl FnOnce() -> T) -> T {
    struct Back(bool);
    impl Drop for Back {
        fn drop(&mut self) {
            OURS.set(self.0);
        }
    }
    let _back = Back(OURS.replace(true));
    f()
}

pub(crate) fn is_ours() -> bool {
    OURS.get()
}

fn asked() -> MutexGuard<'static, Vec<Asked>> {
    ASKED.lock().unwrap_or_else(PoisonError::into_inner)
}

fn of(all: &mut Vec<Asked>, context: usize) -> &mut Asked {
    let i = all.iter().position(|a| a.context == context);
    let i = i.unwrap_or_else(|| {
        all.push(Asked {
            context,
            ..Asked::default()
        });
        all.len() - 1
    });
    &mut all[i]
}

type ViewsFn = unsafe extern "system" fn(*mut c_void, u32, *const D3D11_VIEWPORT);
type RectsFn = unsafe extern "system" fn(*mut c_void, u32, *const RECT);

/// As duas listas têm no máximo 16, o limite do D3D11.
unsafe fn list<'a, T>(count: u32, first: *const T) -> &'a [T] {
    if first.is_null() {
        return &[];
    }
    // SAFETY: contrato de quem chama: `count` itens a partir de `first`.
    unsafe { std::slice::from_raw_parts(first, count as usize) }
}

unsafe extern "system" fn views<const K: usize>(
    this: *mut c_void,
    count: u32,
    first: *const D3D11_VIEWPORT,
) {
    // SAFETY: o endereço foi guardado antes de o gancho entrar; o jogo passa `count` áreas.
    unsafe {
        let original: ViewsFn = std::mem::transmute(VIEWS[K].load(Acquire));
        if !ON.load(Relaxed) || is_ours() {
            return original(this, count, first);
        }
        let new: Vec<_> = {
            let mut all = asked();
            let a = of(&mut all, this as usize);
            a.views = list(count, first).to_vec();
            a.views.iter().map(|v| a.change.view(*v)).collect()
        };
        original(this, new.len() as u32, new.as_ptr());
    }
}

unsafe extern "system" fn rects<const K: usize>(this: *mut c_void, count: u32, first: *const RECT) {
    // SAFETY: como em `views`.
    unsafe {
        let original: RectsFn = std::mem::transmute(RECTS[K].load(Acquire));
        if !ON.load(Relaxed) || is_ours() {
            return original(this, count, first);
        }
        let new: Vec<_> = {
            let mut all = asked();
            let a = of(&mut all, this as usize);
            a.rects = list(count, first).to_vec();
            a.rects.iter().map(|r| a.change.rect(*r)).collect()
        };
        original(this, new.len() as u32, new.as_ptr());
    }
}

/// A imagem em que o contexto `this` desenha mudou: a área que o jogo já tinha pedido passa a valer com `change`.
///
/// # Safety
/// `this` é um contexto vivo, do tipo `K`, na thread que o usa.
pub(crate) unsafe fn change<const K: usize>(this: *mut c_void, change: Change) {
    if !ON.load(Relaxed) {
        return;
    }
    let (views, rects) = {
        let mut all = asked();
        let a = of(&mut all, this as usize);
        if a.change == change {
            return;
        }
        a.change = change;
        let views: Vec<_> = a.views.iter().map(|v| change.view(*v)).collect();
        let rects: Vec<_> = a.rects.iter().map(|r| change.rect(*r)).collect();
        (views, rects)
    };
    // SAFETY: contrato desta função; com `ON`, os ganchos já entraram.
    unsafe {
        if !views.is_empty() {
            let set: ViewsFn = std::mem::transmute(VIEWS[K].load(Acquire));
            set(this, views.len() as u32, views.as_ptr());
        }
        if !rects.is_empty() {
            let set: RectsFn = std::mem::transmute(RECTS[K].load(Acquire));
            set(this, rects.len() as u32, rects.as_ptr());
        }
    }
}

/// Desligado, o jogo fala direto com o D3D11.
pub(crate) fn turn(on: bool) {
    if ON.swap(on, AcqRel) != on {
        asked().clear();
    }
}

pub(crate) fn install([now, later]: &[ID3D11DeviceContext; 2]) -> std::result::Result<(), String> {
    let at = |c: &ID3D11DeviceContext| {
        let t = Interface::vtable(c);
        (t.RSSetViewports as usize, t.RSSetScissorRects as usize)
    };
    let (a, b) = (at(now), at(later));
    hook(a.0, views::<0> as *const () as usize, &VIEWS[0])?;
    hook(b.0, views::<1> as *const () as usize, &VIEWS[1])?;
    hook(a.1, rects::<0> as *const () as usize, &RECTS[0])?;
    hook(b.1, rects::<1> as *const () as usize, &RECTS[1])
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_area_moves_or_grows() {
        let v = D3D11_VIEWPORT {
            TopLeftX: 10.0,
            TopLeftY: 20.0,
            Width: 100.0,
            Height: 50.0,
            MinDepth: 0.0,
            MaxDepth: 1.0,
        };
        let moved = Change::Move([0.25, -0.5]).view(v);
        assert_eq!(
            [moved.TopLeftX, moved.TopLeftY, moved.Width],
            [10.25, 19.5, 100.0]
        );
        let grown = Change::Scale([1.5, 2.0]).view(v);
        assert_eq!([grown.TopLeftX, grown.Width], [15.0, 150.0]);
        assert_eq!([grown.TopLeftY, grown.Height], [40.0, 100.0]);
        let r = Change::Scale([1.5, 1.5]).rect(RECT {
            left: 1,
            top: 1,
            right: 3,
            bottom: 3,
        });
        assert_eq!([r.left, r.top, r.right, r.bottom], [1, 1, 5, 5]);
    }
}
