//! Para conhecer um jogo novo: como um quadro é feito, passo a passo. Só nas versões de teste.
//!
//! Cada linha é uma troca de imagem de desenho, de profundidade ou de tamanho, com os desenhos feitos até a próxima.

use std::collections::BTreeMap;
use std::ffi::c_void;
use std::fmt::Write as _;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering::*};
use std::sync::{Mutex, PoisonError};

use mb_loader::hooks::VtableHook;
use windows::Win32::Graphics::Direct3D9::*;
use windows::Win32::System::Diagnostics::Debug::RtlCaptureStackBackTrace;
use windows::core::Interface;

type Raw = *mut c_void;
type Hr = i32;

static ON: AtomicBool = AtomicBool::new(false);
static TEXT: Mutex<Notes> = Mutex::new(Notes::new());
static HOOKS: Mutex<Vec<VtableHook>> = Mutex::new(Vec::new());

/// Em que lugar da placa, quantas linhas e de onde no jogo.
type Numbers = (u32, u32, Vec<usize>);

struct Notes {
    text: String,
    draws: u32,
    /// Sem olhar a profundidade.
    flat: u32,
    /// Escrevem a profundidade.
    deep: u32,
    /// Misturam com o que já está lá.
    mixed: u32,
    programs: BTreeMap<usize, u32>,
    pixels: BTreeMap<usize, u32>,
    numbers: BTreeMap<Numbers, (u32, Vec<f32>)>,
}

impl Notes {
    const fn new() -> Self {
        Self {
            text: String::new(),
            draws: 0,
            flat: 0,
            deep: 0,
            mixed: 0,
            programs: BTreeMap::new(),
            pixels: BTreeMap::new(),
            numbers: BTreeMap::new(),
        }
    }

    fn close(&mut self) {
        if self.draws > 0 {
            let _ = writeln!(
                self.text,
                "    {} desenhos: {} sem profundidade, {} a escrevem, {} misturam",
                self.draws, self.flat, self.deep, self.mixed
            );
        }
        (self.draws, self.flat, self.deep, self.mixed) = (0, 0, 0, 0);
    }
}

fn note(line: std::fmt::Arguments) {
    if ON.load(Relaxed) {
        let mut n = TEXT.lock().unwrap_or_else(PoisonError::into_inner);
        n.close();
        let _ = writeln!(n.text, "{line}");
    }
}

macro_rules! hooked {
    ($($name:ident $at:ident $index:literal ($this:ident, $($arg:ident: $ty:ty),*) $body:block)*) => {
        $(static $at: AtomicUsize = AtomicUsize::new(0);
        unsafe extern "system" fn $name($this: Raw, $($arg: $ty),*) -> Hr {
            $body
            // SAFETY: o original foi guardado com esta assinatura.
            unsafe {
                std::mem::transmute::<usize, unsafe extern "system" fn(Raw, $($ty),*) -> Hr>($at.load(Acquire))($this, $($arg),*)
            }
        })*
        fn all() -> Vec<(usize, usize, &'static AtomicUsize)> {
            vec![$(($index, $name as *const () as usize, &$at)),*]
        }
    };
}

fn surface(raw: Raw) -> String {
    // SAFETY: uma superfície viva do jogo, ou nada.
    unsafe {
        let Some(s) = IDirect3DSurface9::from_raw_borrowed(&raw) else {
            return "nenhuma".into();
        };
        let mut d = D3DSURFACE_DESC::default();
        let _ = s.GetDesc(&mut d);
        format!(
            "{:X} {}x{} formato {} amostras {}",
            raw.addr(),
            d.Width,
            d.Height,
            d.Format.0,
            d.MultiSampleType.0
        )
    }
}

fn bump(of: impl Fn(&mut Notes) -> &mut BTreeMap<usize, u32>, key: usize) {
    if ON.load(Relaxed) {
        let mut n = TEXT.lock().unwrap_or_else(PoisonError::into_inner);
        *of(&mut n).entry(key).or_default() += 1;
    }
}

/// De onde, no jogo, vem cada conta dada aos programas da placa, com a primeira de cada lugar.
fn matrix(start: u32, data: *const f32, count: u32) {
    if !ON.load(Relaxed) || data.is_null() {
        return;
    }
    let mut from = [std::ptr::null_mut(); 6];
    // SAFETY: escreve só dentro de `from`; o jogo passou `count` linhas de quatro números.
    let (found, values) = unsafe {
        let found = RtlCaptureStackBackTrace(2, &mut from, None);
        let values = std::slice::from_raw_parts(data, count.min(4) as usize * 4);
        (found as usize, values)
    };
    let from: Vec<_> = from[..found].iter().map(|p| p.addr()).collect();
    let mut n = TEXT.lock().unwrap_or_else(PoisonError::into_inner);
    let seen = (n.numbers.entry((start, count, from))).or_insert_with(|| (0, values.to_vec()));
    seen.0 += 1;
}

fn draw(this: Raw) {
    if !ON.load(Relaxed) {
        return;
    }
    // SAFETY: o vídeo do jogo, na thread dele.
    let Some(device) = (unsafe { IDirect3DDevice9::from_raw_borrowed(&this) }) else {
        return;
    };
    let state = |s| {
        let mut v = 0;
        // SAFETY: idem.
        let _ = unsafe { device.GetRenderState(s, &mut v) };
        v != 0
    };
    let z = state(D3DRS_ZENABLE);
    let mut n = TEXT.lock().unwrap_or_else(PoisonError::into_inner);
    n.draws += 1;
    n.flat += u32::from(!z);
    n.deep += u32::from(z && state(D3DRS_ZWRITEENABLE));
    n.mixed += u32::from(state(D3DRS_ALPHABLENDENABLE));
}

hooked! {
    stretch STRETCH 34 (this, from: Raw, a: *const c_void, to: Raw, b: *const c_void, filter: u32) {
        note(format_args!("copia {} para {}", surface(from), surface(to)));
    }
    target TARGET 37 (this, index: u32, to: Raw) {
        note(format_args!("imagem {index}: {}", surface(to)));
    }
    depth DEPTH 39 (this, to: Raw) {
        note(format_args!("profundidade: {}", surface(to)));
    }
    clear CLEAR 43 (this, count: u32, rects: *const c_void, what: u32, color: u32, z: f32, stencil: u32) {
        note(format_args!("limpa {what:X} cor {color:08X} z {z}"));
    }
    view VIEW 47 (this, view: *const D3DVIEWPORT9) {
        // SAFETY: a estrutura do jogo, se houver.
        if let Some(v) = unsafe { view.as_ref() } {
            let (x, y, w, h) = (v.X, v.Y, v.Width, v.Height);
            note(format_args!("parte {x},{y} {w}x{h} z {}..{}", v.MinZ, v.MaxZ));
        }
    }
    numbers NUMBERS 94 (this, start: u32, data: *const f32, count: u32) { matrix(start, data, count); }
    program PROGRAM 92 (this, to: Raw) { bump(|n| &mut n.programs, to.addr()); }
    pixel PIXEL 107 (this, to: Raw) { bump(|n| &mut n.pixels, to.addr()); }
    draw_a DRAW_A 81 (this, kind: u32, start: u32, count: u32) { draw(this); }
    draw_b DRAW_B 82 (this, kind: u32, base: i32, min: u32, vertices: u32, start: u32, count: u32) { draw(this); }
    draw_c DRAW_C 83 (this, kind: u32, count: u32, data: *const c_void, stride: u32) { draw(this); }
    draw_d DRAW_D 84 (this, kind: u32, min: u32, vertices: u32, count: u32, index: *const c_void, format: u32, data: *const c_void, stride: u32) { draw(this); }
}

/// Começa a anotar no próximo quadro. Chame ao mostrar um.
pub fn begin(device: &IDirect3DDevice9) {
    let mut hooks = HOOKS.lock().unwrap_or_else(PoisonError::into_inner);
    if hooks.is_empty() {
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
    *TEXT.lock().unwrap_or_else(PoisonError::into_inner) = Notes::new();
    ON.store(true, Relaxed);
}

/// O que foi feito desde [`begin`]. Para de anotar.
pub fn end() -> String {
    ON.store(false, Relaxed);
    let mut n = TEXT.lock().unwrap_or_else(PoisonError::into_inner);
    n.close();
    let mut text = std::mem::take(&mut n.text);
    let _ = writeln!(
        text,
        "programas: {} de vértice, {} de ponto",
        n.programs.len(),
        n.pixels.len()
    );
    for ((start, count, from), (times, values)) in &n.numbers {
        let _ = writeln!(
            text,
            "conta c{start} x{count}, {times} vezes, de {from:X?}: {values:.3?}"
        );
    }
    text
}
