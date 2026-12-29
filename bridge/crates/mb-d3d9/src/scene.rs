//! O que é cena e o que é HUD, num quadro em DirectX 9, e com que lente a cena foi feita.
//!
//! ```text
//!  cena ─► pós-processo, em imagens menores ─► de volta à imagem inteira ─► primeiro desenho que mistura sem olhar a profundidade: HUD
//!       ─► profundidade limpa de novo: a imagem pronta é copiada para a tela, e o brilho da pessoa vem por cima
//! ```
//!
//! A cópia do fim passa por filtros com meio ponto de desvio e borra tudo. No lugar dela volta a imagem de antes, e o brilho vale também
//! para a imagem limpa: o que sobra de diferença entre as duas é o HUD.
//!
//! A profundidade do 9 não se lê. No lugar da do jogo entra uma textura (`INTZ`) que serve de profundidade e também é lida; ela não
//! aceita amostras a mais por ponto, e por isso o serrilhado passa a ser trabalho do DLSS.
//!
//! O jogo dá aos programas da placa a conta que leva cada objeto até a tela. Dela saem a lente e o que a profundidade quer dizer, e nela
//! entra o tremor de que o DLSS precisa.

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering::*};
use std::sync::{Mutex, MutexGuard, PoisonError};

use mb_loader::hooks::VtableHook;
use windows::Win32::Foundation::HANDLE;
use windows::Win32::Graphics::Direct3D9::*;
use windows::core::Interface;

use crate::send;

type Hr = i32;
type Raw = *mut c_void;

/// Uma profundidade de 24 bits, com o recorte em 8, que também é textura. As placas a aceitam por este nome.
const INTZ: D3DFORMAT = D3DFORMAT(u32::from_le_bytes(*b"INTZ"));

/// A profundidade do jogo pode ser lida: vale desde que o vídeo abriu.
static READABLE: AtomicBool = AtomicBool::new(false);
/// O que estamos desenhando não é do jogo.
static OURS: AtomicBool = AtomicBool::new(false);
static HOOKS: Mutex<Vec<VtableHook>> = Mutex::new(Vec::new());
static MAKING: Mutex<Making> = Mutex::new(Making::new());

#[derive(Clone, Copy, PartialEq, Debug)]
enum Step {
    Scene,
    /// O pós-processo saiu da imagem inteira.
    Away,
    /// E voltou a ela.
    Back,
    Hud,
    /// A imagem está pronta, e guardada.
    Copy,
    /// E voltou à tela, sem o borrão da cópia.
    Done,
}

struct Making {
    step: Step,
    /// O tamanho da imagem inteira.
    size: [u32; 2],
    /// Deslocamento da imagem, em partes da metade dela.
    shift: [f32; 2],
    /// As lentes usadas desde que a profundidade foi limpa, e quantas vezes.
    lenses: Vec<(Lens, u32)>,
    depth: Option<IDirect3DTexture9>,
    /// A imagem pronta, antes da cópia do jogo.
    ready: Option<IDirect3DSurface9>,
}

// SAFETY: só a thread que desenha o jogo usa a textura.
unsafe impl Send for Making {}

impl Making {
    const fn new() -> Self {
        Self {
            step: Step::Scene,
            size: [0; 2],
            shift: [0.0; 2],
            lenses: Vec::new(),
            depth: None,
            ready: None,
        }
    }
}

fn making() -> MutexGuard<'static, Making> {
    MAKING.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Como a cena vira imagem.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Lens {
    /// Tangentes: metade da largura e da altura.
    pub half: [f32; 2],
    /// A profundidade é `[0] + [1] / distância`, na medida do jogo.
    pub depth: [f32; 2],
}

impl Lens {
    /// Da conta de um objeto: quatro linhas, com o deslocamento na última. `None` = não é em perspectiva, ou o objeto está torcido.
    fn of(m: &[f32; 16]) -> Option<Self> {
        let column = |i: usize| [m[i], m[4 + i], m[8 + i]];
        let dot = |a: [f32; 3], b: [f32; 3]| a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        let [x, y, z, w] = [0, 1, 2, 3].map(column);
        let ahead = dot(w, w);
        if ahead < 1e-12 {
            return None;
        }
        let [wide, high] = [x, y].map(|c| dot(c, c).sqrt());
        let deep = ahead.sqrt();
        // A lente é reta: para os lados, para cima e para a frente não se misturam.
        if dot(x, w).abs() > 1e-3 * wide * deep || dot(y, w).abs() > 1e-3 * high * deep {
            return None;
        }
        let a = dot(z, w) / ahead;
        Some(Self {
            half: [deep / wide, deep / high],
            depth: [a, m[14] - a * m[15]],
        })
    }

    fn same(&self, o: &Self) -> bool {
        let near = |a: f32, b: f32| (a - b).abs() <= 2e-3 * a.abs().max(b.abs());
        near(self.half[0], o.half[0])
            && near(self.half[1], o.half[1])
            && near(self.depth[1], o.depth[1])
    }

    /// Perto e longe, na medida do jogo.
    pub fn range(&self) -> [f32; 2] {
        let [a, b] = self.depth;
        [-b / a, b / (1.0 - a)]
    }
}

/// Move a imagem inteira, seja qual for a distância.
fn shifted(m: &[f32; 16], by: [f32; 2]) -> [f32; 16] {
    let mut out = *m;
    for row in out.as_chunks_mut::<4>().0 {
        row[0] += by[0] * row[3];
        row[1] += by[1] * row[3];
    }
    out
}

pub fn readable() -> bool {
    READABLE.load(Relaxed)
}

/// Faz `f` sem que os nossos ganchos contem o desenho como do jogo.
pub(crate) fn aside<T>(f: impl FnOnce() -> T) -> T {
    let was = OURS.swap(true, Relaxed);
    let answer = f();
    OURS.store(was, Relaxed);
    answer
}

/// O vídeo do jogo vai abrir: alguém precisa da cena? Espera a resposta do programa ao lado.
pub(crate) fn opening(wanted: &mut D3DPRESENT_PARAMETERS) {
    if send::wants_scene() {
        READABLE.store(true, Relaxed);
        plain(wanted);
    }
}

/// Uma amostra por ponto.
pub(crate) fn plain(wanted: &mut D3DPRESENT_PARAMETERS) {
    if readable() {
        wanted.MultiSampleType = D3DMULTISAMPLE_NONE;
        wanted.MultiSampleQuality = 0;
    }
}

/// O vídeo abriu, ou foi refeito, neste tamanho. `false` = a placa não aceitou.
pub(crate) fn opened(device: &IDirect3DDevice9, wanted: &D3DPRESENT_PARAMETERS) -> bool {
    if !readable() {
        return true;
    }
    follow(device);
    let size = [wanted.BackBufferWidth, wanted.BackBufferHeight];
    let depth = deep(device, size);
    let mut kept = None;
    // SAFETY: vídeo vivo; a saída é nossa.
    let made = unsafe {
        device.CreateRenderTarget(
            size[0],
            size[1],
            D3DFMT_A8R8G8B8,
            D3DMULTISAMPLE_NONE,
            0,
            false,
            &mut kept,
            std::ptr::null_mut::<HANDLE>(),
        )
    };
    let ready = depth.is_some() && made.is_ok();
    let mut m = making();
    *m = Making {
        size,
        depth,
        ready: kept,
        ..Making::new()
    };
    if let Some(t) = m
        .depth
        .clone()
        .filter(|_| wanted.EnableAutoDepthStencil.as_bool())
    {
        drop(m);
        // SAFETY: a textura é deste vídeo; a profundidade automática dá lugar à nossa.
        let _ = aside(|| unsafe {
            t.GetSurfaceLevel(0)
                .and_then(|s| device.SetDepthStencilSurface(&s))
        });
    }
    ready
}

fn deep(device: &IDirect3DDevice9, size: [u32; 2]) -> Option<IDirect3DTexture9> {
    let mut texture = None;
    // SAFETY: vídeo vivo; a saída é nossa.
    let made = unsafe {
        device.CreateTexture(
            size[0],
            size[1],
            1,
            D3DUSAGE_DEPTHSTENCIL as u32,
            INTZ,
            D3DPOOL_DEFAULT,
            &mut texture,
            std::ptr::null_mut::<HANDLE>(),
        )
    };
    made.ok().and(texture)
}

macro_rules! original {
    ($at:ident as fn($($ty:ty),*) -> $out:ty) => {
        std::mem::transmute::<usize, unsafe extern "system" fn($($ty),*) -> $out>($at.load(Acquire))
    };
}

macro_rules! hooked {
    ($($name:ident $at:ident $index:literal),* $(,)?) => {
        $(static $at: AtomicUsize = AtomicUsize::new(0);)*
        fn all() -> Vec<(usize, usize, &'static AtomicUsize)> {
            vec![$(($index, $name as *const () as usize, &$at)),*]
        }
    };
}

hooked! {
    create_target CREATE_TARGET 28,
    create_depth CREATE_DEPTH 29,
    set_target SET_TARGET 37,
    clear CLEAR 43,
    draw DRAW 81,
    draw_indexed DRAW_INDEXED 82,
    draw_up DRAW_UP 83,
    draw_indexed_up DRAW_INDEXED_UP 84,
    numbers NUMBERS 94,
}

fn follow(device: &IDirect3DDevice9) {
    let mut hooks = HOOKS.lock().unwrap_or_else(PoisonError::into_inner);
    if !hooks.is_empty() {
        return;
    }
    for (index, detour, original) in all() {
        // SAFETY: funções do DirectX 9, com a assinatura de cada desvio; o original é guardado antes da troca.
        if let Ok(mut h) = unsafe { VtableHook::new(device.as_raw(), index, detour) } {
            original.store(h.original(), Release);
            // SAFETY: idem.
            if unsafe { h.install() }.is_ok() {
                hooks.push(h);
            }
        }
    }
}

unsafe extern "system" fn create_target(
    this: Raw,
    width: u32,
    height: u32,
    format: u32,
    _samples: u32,
    _quality: u32,
    lockable: i32,
    out: *mut Raw,
    shared: Raw,
) -> Hr {
    // SAFETY: os argumentos são os do jogo, com uma amostra por ponto.
    unsafe {
        original!(CREATE_TARGET as fn(Raw, u32, u32, u32, u32, u32, i32, *mut Raw, Raw) -> Hr)(
            this, width, height, format, 0, 0, lockable, out, shared,
        )
    }
}

unsafe extern "system" fn create_depth(
    this: Raw,
    width: u32,
    height: u32,
    format: u32,
    _samples: u32,
    _quality: u32,
    discard: i32,
    out: *mut Raw,
    shared: Raw,
) -> Hr {
    // SAFETY: os argumentos são os do jogo; a do tamanho da imagem passa a ser a parte única da nossa textura.
    unsafe {
        let device = IDirect3DDevice9::from_raw_borrowed(&this);
        let mut m = making();
        if let Some(device) = device.filter(|_| m.size == [width, height] && !out.is_null()) {
            if m.depth.is_none() {
                m.depth = deep(device, [width, height]);
            }
            if let Some(Ok(part)) = m.depth.as_ref().map(|t| t.GetSurfaceLevel(0)) {
                out.write(part.into_raw());
                return 0;
            }
        }
        drop(m);
        original!(CREATE_DEPTH as fn(Raw, u32, u32, u32, u32, u32, i32, *mut Raw, Raw) -> Hr)(
            this, width, height, format, 0, 0, discard, out, shared,
        )
    }
}

unsafe extern "system" fn set_target(this: Raw, index: u32, to: Raw) -> Hr {
    if index == 0
        && !OURS.load(Relaxed)
        // SAFETY: uma imagem viva do jogo, ou nada.
        && let Some(to) = unsafe { IDirect3DSurface9::from_raw_borrowed(&to) }
    {
        let mut d = D3DSURFACE_DESC::default();
        // SAFETY: idem.
        let _ = unsafe { to.GetDesc(&mut d) };
        let mut m = making();
        let whole = [d.Width, d.Height] == m.size;
        m.step = match m.step {
            Step::Scene if !whole => Step::Away,
            Step::Away if whole => Step::Back,
            step => step,
        };
    }
    // SAFETY: os argumentos são os do jogo.
    unsafe { original!(SET_TARGET as fn(Raw, u32, Raw) -> Hr)(this, index, to) }
}

unsafe extern "system" fn clear(
    this: Raw,
    count: u32,
    rects: *const D3DRECT,
    what: u32,
    color: u32,
    z: f32,
    stencil: u32,
) -> Hr {
    if what & D3DCLEAR_ZBUFFER as u32 != 0 && !OURS.load(Relaxed) {
        let step = making().step;
        match step {
            Step::Scene => making().lenses.clear(),
            // SAFETY: o vídeo do jogo, na thread dele.
            Step::Back | Step::Hud => {
                if let Some(device) = unsafe { IDirect3DDevice9::from_raw_borrowed(&this) } {
                    if step == Step::Back {
                        split(device);
                    }
                    keep(device);
                }
            }
            _ => {}
        }
    }
    // SAFETY: os argumentos são os do jogo.
    unsafe {
        original!(CLEAR as fn(Raw, u32, *const D3DRECT, u32, u32, f32, u32) -> Hr)(
            this, count, rects, what, color, z, stencil,
        )
    }
}

/// A cena acabou: entrega a imagem limpa e a profundidade.
fn split(device: &IDirect3DDevice9) {
    let (lens, depth) = {
        let mut m = making();
        m.step = Step::Hud;
        let best = m.lenses.iter().max_by_key(|(_, n)| *n).map(|(l, _)| *l);
        (best, m.depth.clone())
    };
    if let (Some(lens), Some(depth)) = (lens, depth) {
        aside(|| send::split(device, lens, &depth));
    }
}

/// A imagem está pronta: guarda-a, antes que o jogo a copie.
fn keep(device: &IDirect3DDevice9) {
    let Some(ready) = making().ready.clone() else {
        return;
    };
    let whole = std::ptr::null();
    // SAFETY: imagens vivas deste vídeo, na thread dele.
    let kept = aside(|| unsafe {
        let from = device.GetRenderTarget(0)?;
        device.StretchRect(&from, whole, &ready, whole, D3DTEXF_NONE)
    });
    making().step = if kept.is_ok() { Step::Copy } else { Step::Done };
}

/// Põe a imagem pronta no lugar da cópia do jogo.
fn put_back(device: &IDirect3DDevice9) {
    let Some(ready) = making().ready.clone() else {
        return;
    };
    let whole = std::ptr::null();
    // SAFETY: como em `keep`.
    let _ = aside(|| unsafe {
        let to = device.GetRenderTarget(0)?;
        device.StretchRect(&ready, whole, &to, whole, D3DTEXF_NONE)
    });
    making().step = Step::Done;
}

/// O jogo terminou de desenhar o quadro, e vai mostrá-lo.
pub(crate) fn finish(device: &IDirect3DDevice9) {
    let step = making().step;
    if step == Step::Copy {
        put_back(device);
    }
    // O que vier agora é nosso.
    making().step = Step::Done;
}

/// Um desenho do jogo. `again` o faz de novo, no que estiver ligado.
fn drawing(this: Raw, again: impl Fn()) {
    if OURS.load(Relaxed) {
        return;
    }
    let step = making().step;
    if !matches!(step, Step::Back | Step::Copy | Step::Done) {
        return;
    }
    // SAFETY: o vídeo do jogo, na thread dele.
    let Some(device) = (unsafe { IDirect3DDevice9::from_raw_borrowed(&this) }) else {
        return;
    };
    let on = |s| {
        let mut v = 0;
        // SAFETY: idem.
        unsafe { device.GetRenderState(s, &mut v) }.is_ok() && v != 0
    };
    if !on(D3DRS_ALPHABLENDENABLE) || on(D3DRS_ZENABLE) {
        return;
    }
    if step == Step::Back {
        return split(device);
    }
    if step == Step::Copy {
        put_back(device);
    }
    // O brilho vale também para a imagem sem o HUD.
    let Some(clean) = send::clean() else {
        return;
    };
    // SAFETY: idem; o que estava ligado volta.
    let _ = aside(|| unsafe {
        let (to, mut view) = (device.GetRenderTarget(0)?, D3DVIEWPORT9::default());
        device.GetViewport(&mut view)?;
        device.SetRenderTarget(0, &clean)?;
        device.SetViewport(&view)?;
        again();
        device.SetRenderTarget(0, &to)?;
        device.SetViewport(&view)
    });
}

unsafe extern "system" fn draw(this: Raw, kind: u32, start: u32, count: u32) -> Hr {
    // SAFETY: os argumentos são os do jogo, vivos durante a chamada.
    let go =
        || unsafe { original!(DRAW as fn(Raw, u32, u32, u32) -> Hr)(this, kind, start, count) };
    drawing(this, || {
        go();
    });
    go()
}

unsafe extern "system" fn draw_indexed(
    this: Raw,
    kind: u32,
    base: i32,
    min: u32,
    vertices: u32,
    start: u32,
    count: u32,
) -> Hr {
    // SAFETY: os argumentos são os do jogo, vivos durante a chamada.
    let go = || unsafe {
        original!(DRAW_INDEXED as fn(Raw, u32, i32, u32, u32, u32, u32) -> Hr)(
            this, kind, base, min, vertices, start, count,
        )
    };
    drawing(this, || {
        go();
    });
    go()
}

unsafe extern "system" fn draw_up(
    this: Raw,
    kind: u32,
    count: u32,
    data: *const c_void,
    stride: u32,
) -> Hr {
    // SAFETY: os argumentos são os do jogo, vivos durante a chamada.
    let go = || unsafe {
        original!(DRAW_UP as fn(Raw, u32, u32, *const c_void, u32) -> Hr)(
            this, kind, count, data, stride,
        )
    };
    drawing(this, || {
        go();
    });
    go()
}

unsafe extern "system" fn draw_indexed_up(
    this: Raw,
    kind: u32,
    min: u32,
    vertices: u32,
    count: u32,
    index: *const c_void,
    format: u32,
    data: *const c_void,
    stride: u32,
) -> Hr {
    // SAFETY: os argumentos são os do jogo, vivos durante a chamada.
    let go = || unsafe {
        original!(
            DRAW_INDEXED_UP
                as fn(Raw, u32, u32, u32, u32, *const c_void, u32, *const c_void, u32) -> Hr
        )(
            this, kind, min, vertices, count, index, format, data, stride,
        )
    };
    drawing(this, || {
        go();
    });
    go()
}

unsafe extern "system" fn numbers(this: Raw, start: u32, data: *const f32, count: u32) -> Hr {
    // SAFETY: os argumentos são os do jogo: `count` linhas de quatro números.
    unsafe {
        let call = original!(NUMBERS as fn(Raw, u32, *const f32, u32) -> Hr);
        if start == 0
            && count == 4
            && !OURS.load(Relaxed)
            && let Some(m) = data.cast::<[f32; 16]>().as_ref()
            && let Some(lens) = Lens::of(m)
        {
            let mut making = making();
            if making.step == Step::Scene {
                match making.lenses.iter_mut().find(|(l, _)| l.same(&lens)) {
                    Some((_, n)) => *n += 1,
                    None => making.lenses.push((lens, 1)),
                }
                let by = making.shift;
                drop(making);
                let moved = shifted(m, by);
                return call(this, start, moved.as_ptr(), count);
            }
        }
        call(this, start, data, count)
    }
}

/// O quadro acabou. `jitter`: quanto deslocar o próximo, em pontos.
pub(crate) fn next(jitter: [f32; 2]) {
    let mut m = making();
    m.step = Step::Scene;
    m.lenses.clear();
    let [w, h] = m.size.map(|v| v.max(1) as f32);
    // Para a direita e para baixo; na conta do jogo, cima é positivo.
    m.shift = [jitter[0] * 2.0 / w, -jitter[1] * 2.0 / h];
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Uma lente de 1,608 x 2,859, girada e com escala, como as que o jogo manda.
    fn object(near: f32, far: f32) -> [f32; 16] {
        let (sin, cos) = 0.7_f32.sin_cos();
        let scale = 0.01;
        let a = far / (far - near);
        let b = -near * a;
        let view = [
            [cos * scale, 0.0, -sin * scale, 0.0],
            [0.0, scale, 0.0, 0.0],
            [sin * scale, 0.0, cos * scale, 0.0],
            [30.0, -20.0, 500.0, 1.0],
        ];
        let mut out = [0.0; 16];
        for (r, row) in view.iter().enumerate() {
            let [x, y, z, one] = *row;
            out[r * 4..r * 4 + 4].copy_from_slice(&[1.608 * x, 2.859 * y, a * z + b * one, z]);
        }
        out
    }

    #[test]
    fn the_lens_comes_out_of_any_object() {
        let m = object(100.0, 1_000_000.0);
        let lens = Lens::of(&m).unwrap();
        assert!((lens.half[0] - 1.0 / 1.608).abs() < 1e-4);
        assert!((lens.half[1] - 1.0 / 2.859).abs() < 1e-4);
        let [near, far] = lens.range();
        assert!((near - 100.0).abs() < 0.1, "{near}");
        assert!(far > 500_000.0, "{far}");
        // Uma tela reta não tem lente.
        let mut flat = [0.0; 16];
        (flat[0], flat[5], flat[10], flat[15]) = (0.004, -0.006, 1.0, 1.0);
        assert_eq!(Lens::of(&flat), None);
    }

    #[test]
    fn the_shift_is_the_same_near_and_far() {
        let m = object(100.0, 1_000_000.0);
        let moved = shifted(&m, [0.01, -0.02]);
        let project = |m: &[f32; 16], p: [f32; 3]| {
            let at = |c: usize| p[0] * m[c] + p[1] * m[4 + c] + p[2] * m[8 + c] + m[12 + c];
            [at(0) / at(3), at(1) / at(3)]
        };
        for p in [[0.0, 0.0, 0.0], [900.0, 400.0, 9000.0]] {
            let (a, b) = (project(&m, p), project(&moved, p));
            assert!((b[0] - a[0] - 0.01).abs() < 1e-4 && (b[1] - a[1] + 0.02).abs() < 1e-4);
        }
    }
}
