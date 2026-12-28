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

/// Quanto a área deslocada passa de cada borda, em pontos. A placa corta a área em pontos inteiros: sem isto, a última coluna ou a
/// última linha ficaria sem desenho em parte dos quadros, piscando. A imagem cresce um ponto no total.
const SPARE: f32 = 0.5;

impl Change {
    fn view(self, v: D3D11_VIEWPORT) -> D3D11_VIEWPORT {
        match self {
            Self::None => v,
            Self::Move([x, y]) => D3D11_VIEWPORT {
                TopLeftX: v.TopLeftX + x - SPARE,
                TopLeftY: v.TopLeftY + y - SPARE,
                Width: v.Width + 2.0 * SPARE,
                Height: v.Height + 2.0 * SPARE,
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
    use windows::Win32::Graphics::Direct3D::{
        D3D_DRIVER_TYPE, D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP,
    };
    use windows::Win32::Graphics::Direct3D11::*;
    use windows::Win32::Graphics::Dxgi::Common::*;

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
            [9.75, 19.0, 101.0]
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

    /// Quantos pontos da última coluna e da última linha ficam sem desenho, com o tremor `by`.
    fn left_out(driver: D3D_DRIVER_TYPE, by: [f32; 2]) -> [usize; 2] {
        use windows::Win32::Graphics::Direct3D::Fxc::D3DCompile;
        use windows::Win32::Graphics::Direct3D::*;
        const SIZE: u32 = 64;
        // Um triângulo que passa de todas as bordas, como a cena de um jogo.
        const CODE: &str = "float4 v(uint i : SV_VertexID) : SV_Position \
            { return float4(i == 2 ? 9 : -3, i == 1 ? 9 : -3, 0.5, 1); } \
            float4 p() : SV_Target { return 1; }";
        // SAFETY: objetos vivos, nesta thread.
        unsafe {
            let (mut device, mut context) = (None, None);
            D3D11CreateDevice(
                None,
                driver,
                Default::default(),
                D3D11_CREATE_DEVICE_FLAG(0),
                None,
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                Some(&mut context),
            )
            .unwrap();
            let (device, context) = (device.unwrap(), context.unwrap());
            let code = |entry, target| {
                let mut out = None;
                D3DCompile(
                    CODE.as_ptr().cast(),
                    CODE.len(),
                    None,
                    None,
                    None,
                    entry,
                    target,
                    0,
                    0,
                    &mut out,
                    None,
                )
                .unwrap();
                let out: ID3DBlob = out.unwrap();
                std::slice::from_raw_parts(out.GetBufferPointer().cast::<u8>(), out.GetBufferSize())
                    .to_vec()
            };
            let (mut vertex, mut pixel) = (None, None);
            let bytes = code(windows::core::s!("v"), windows::core::s!("vs_5_0"));
            device
                .CreateVertexShader(&bytes, None, Some(&mut vertex))
                .unwrap();
            let bytes = code(windows::core::s!("p"), windows::core::s!("ps_5_0"));
            device
                .CreatePixelShader(&bytes, None, Some(&mut pixel))
                .unwrap();
            let desc = D3D11_TEXTURE2D_DESC {
                Width: SIZE,
                Height: SIZE,
                MipLevels: 1,
                ArraySize: 1,
                Format: DXGI_FORMAT_R8G8B8A8_UNORM,
                SampleDesc: DXGI_SAMPLE_DESC {
                    Count: 1,
                    Quality: 0,
                },
                BindFlags: D3D11_BIND_RENDER_TARGET.0 as u32,
                ..Default::default()
            };
            let (mut texture, mut target) = (None, None);
            device
                .CreateTexture2D(&desc, None, Some(&mut texture))
                .unwrap();
            let texture = texture.unwrap();
            device
                .CreateRenderTargetView(&texture, None, Some(&mut target))
                .unwrap();
            let whole = D3D11_VIEWPORT {
                Width: SIZE as f32,
                Height: SIZE as f32,
                MaxDepth: 1.0,
                ..Default::default()
            };
            context.RSSetViewports(Some(&[Change::Move(by).view(whole)]));
            context.OMSetRenderTargets(Some(&[target]), None);
            context.IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            context.VSSetShader(vertex.as_ref(), None);
            context.PSSetShader(pixel.as_ref(), None);
            context.Draw(3, 0);
            let raw = crate::picture::raw(&texture).unwrap();
            let empty = |x: usize, y: usize| raw.bytes[y * raw.pitch as usize + x * 4] == 0;
            let last = SIZE as usize - 1;
            let edges = [0, last];
            [
                (0..=last)
                    .filter(|i| edges.iter().any(|e| empty(*e, *i)))
                    .count(),
                (0..=last)
                    .filter(|i| edges.iter().any(|e| empty(*i, *e)))
                    .count(),
            ]
        }
    }

    fn no_edge_is_left_out(driver: D3D_DRIVER_TYPE) {
        for frame in 0..32 {
            let by = mb_dlss::jitter(frame, [1, 1], [2, 2]);
            assert_eq!(left_out(driver, by), [0, 0], "{by:?}");
        }
    }

    #[test]
    fn the_shake_leaves_no_edge_undrawn() {
        no_edge_is_left_out(D3D_DRIVER_TYPE_WARP);
    }

    /// `cargo test -p mb-d3d11 -- --ignored`.
    #[test]
    #[ignore = "precisa da placa de vídeo"]
    fn the_shake_leaves_no_edge_undrawn_on_the_card() {
        no_edge_is_left_out(D3D_DRIVER_TYPE_HARDWARE);
    }
}
