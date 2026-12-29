//! Só para as provas: com `MODBRIDGE_FSR2` na abertura, guarda os programas nessa pasta e, quando aparece um arquivo `pede`, o que
//! cada um recebe durante um instante.

use std::fmt::Write;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering::*};
use std::sync::{Mutex, OnceLock, PoisonError};

use mb_dlss::keep;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::DXGI_SAMPLE_DESC;
use windows::core::Interface;

use crate::layout::{self, Kind};
use crate::views::{self, View};
use crate::{programs, uploads};

static ASKED: AtomicBool = AtomicBool::new(false);
static TEXT: Mutex<String> = Mutex::new(String::new());

fn folder() -> Option<&'static PathBuf> {
    static FOLDER: OnceLock<Option<PathBuf>> = OnceLock::new();
    let get = || std::env::var_os("MODBRIDGE_FSR2").map(PathBuf::from);
    FOLDER.get_or_init(get).as_ref()
}

pub fn start() {
    let Some(to) = folder() else { return };
    std::thread::spawn(move || {
        loop {
            std::thread::sleep(std::time::Duration::from_millis(200));
            let ask = to.join("pede");
            if !ask.exists() {
                continue;
            }
            _ = std::fs::remove_file(ask);
            ASKED.store(true, Release);
            std::thread::sleep(std::time::Duration::from_millis(60));
            ASKED.store(false, Release);
            std::thread::sleep(std::time::Duration::from_millis(50));
            let mut text =
                std::mem::take(&mut *TEXT.lock().unwrap_or_else(PoisonError::into_inner));
            _ = writeln!(
                text,
                "{} tabelas, {} memórias",
                views::heaps(),
                uploads::count()
            );
            _ = std::fs::write(to.join("visto.txt"), text);
        }
    });
}

pub fn program(number: u64, code: &[u8]) {
    if let Some(to) = folder() {
        let file = to.join(format!("{number:016x}.cso"));
        if !file.exists() {
            _ = std::fs::write(file, code);
        }
    }
}

pub fn dispatch(list: &ID3D12GraphicsCommandList, groups: [u32; 3]) {
    if !ASKED.load(Acquire) {
        return;
    }
    let raw = list.as_raw();
    let Some(bound) = keep::bound(raw) else {
        return;
    };
    let mut line = String::new();
    let number = programs::of(bound.pipeline).map(|p| p.number);
    // SAFETY: um objeto vivo começa pelo endereço da tabela dele.
    let table = unsafe { *raw.cast::<usize>() };
    _ = writeln!(
        line,
        "{:x} {number:016x?} {groups:?} tabela {table:x} {bound:x?}",
        raw as usize
    );
    if let Some(layout) = layout::of(bound.signature) {
        for r in layout.iter().filter(|r| r.kind != Kind::Sampler) {
            let constants = |at: u64| {
                let mut words = [0u32; 40];
                // SAFETY: o jogo acabou de ligar esta memória.
                let read = unsafe { uploads::read(at, &mut words) };
                let floats = words.map(f32::from_bits);
                format!("cb {at:x} {read} {words:?} {floats:?}")
            };
            match r.offset {
                None => {
                    let at = bound.constants.iter().find(|(i, _)| *i == r.parameter);
                    if let Some((_, at)) = at {
                        _ = writeln!(line, "  {:?} b{} {}", r.kind, r.register, constants(*at));
                    }
                }
                Some(offset) => {
                    let table = bound.tables.iter().find(|(i, _)| *i == r.parameter);
                    let Some((_, table)) = table else { continue };
                    for k in 0..r.count.min(32) {
                        let what = views::seen(*table, (offset + k) as usize);
                        let text = match what {
                            None => continue,
                            Some(View::Constants { at, size }) => {
                                format!("{size} {}", constants(at))
                            }
                            Some(View::Texture { texture: t, .. }) => format!(
                                "{}x{} formato {} em {:x}",
                                t.width, t.height, t.format, t.resource
                            ),
                        };
                        _ = writeln!(
                            line,
                            "  {:?} {} s{} {text}",
                            r.kind,
                            r.register + k,
                            r.space
                        );
                    }
                }
            }
        }
    }
    TEXT.lock()
        .unwrap_or_else(PoisonError::into_inner)
        .push_str(&line);
}

/// Quantos quadros seguidos de cada vez: dois pares de olhos.
const MANY: usize = 4;
/// Quantos ainda faltam.
static LEFT: AtomicUsize = AtomicUsize::new(0);
static OUTPUT: Mutex<usize> = Mutex::new(0);

/// Quando aparece um arquivo `foto`, guarda em `foto-*.raw` as texturas dos próximos quadros: as de entrada, e a grande depois de
/// pronta.
pub fn frame(list: &ID3D12GraphicsCommandList, all: &[(&str, &ID3D12Resource)], about: String) {
    let Some(to) = folder() else { return };
    if LEFT.load(Acquire) == 0 {
        let ask = to.join("foto");
        if !ask.exists() || std::fs::remove_file(ask).is_err() {
            return;
        }
        LEFT.store(MANY, Release);
    }
    for (name, texture) in all {
        note(list, name, texture);
    }
    let n = MANY - LEFT.load(Acquire);
    _ = std::fs::write(to.join(format!("foto-{n}.txt")), about);
}

/// Mais uma textura do quadro sendo guardado, legível.
pub fn note(list: &ID3D12GraphicsCommandList, name: &str, texture: &ID3D12Resource) {
    let read = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
    let left = LEFT.load(Acquire);
    if let Some(to) = folder().filter(|_| left > 0) {
        let to = to.join(format!("foto-{}-{name}", MANY - left));
        // SAFETY: lista aberta e texturas legíveis, como em `Frame`.
        _ = unsafe { shoot(list, texture, read, to) };
    }
}

/// O último passo vai escrever nesta textura.
pub fn output(resource: usize) {
    *OUTPUT.lock().unwrap_or_else(PoisonError::into_inner) = resource;
}

/// O passo acabou de ser gravado, pelo jogo ou por nós.
pub fn after(list: &ID3D12GraphicsCommandList) {
    let output = std::mem::take(&mut *OUTPUT.lock().unwrap_or_else(PoisonError::into_inner));
    let left = LEFT.load(Acquire);
    if output == 0 || left == 0 {
        return;
    }
    let at = std::ptr::with_exposed_provenance_mut(output);
    let write = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
    // SAFETY: o jogo acabou de escrever nesta textura.
    if let (Some(to), Some(texture)) = (folder(), unsafe { ID3D12Resource::from_raw_borrowed(&at) })
    {
        let to = to.join(format!("foto-{}-saida", MANY - left));
        _ = unsafe { shoot(list, texture, write, to) };
    }
    LEFT.store(left - 1, Release);
}

/// # Safety
/// Lista aberta; textura viva, em `read`.
unsafe fn shoot(
    list: &ID3D12GraphicsCommandList,
    texture: &ID3D12Resource,
    read: D3D12_RESOURCE_STATES,
    to: PathBuf,
) -> windows::core::Result<()> {
    // SAFETY: contrato desta função; o que é nosso vive na thread até a placa terminar.
    unsafe {
        let mut device: Option<ID3D12Device> = None;
        texture.GetDevice(&mut device)?;
        let device = device.ok_or_else(windows::core::Error::empty)?;
        let desc = texture.GetDesc();
        let mut shape = D3D12_PLACED_SUBRESOURCE_FOOTPRINT::default();
        let mut size = 0;
        device.GetCopyableFootprints(
            &desc,
            0,
            1,
            0,
            Some(&mut shape),
            None,
            None,
            Some(&mut size),
        );
        let heap = D3D12_HEAP_PROPERTIES {
            Type: D3D12_HEAP_TYPE_READBACK,
            ..Default::default()
        };
        let buffer = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
            Width: size,
            Height: 1,
            DepthOrArraySize: 1,
            MipLevels: 1,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            ..Default::default()
        };
        let mut made: Option<ID3D12Resource> = None;
        let state = D3D12_RESOURCE_STATE_COPY_DEST;
        device.CreateCommittedResource(
            &heap,
            D3D12_HEAP_FLAG_NONE,
            &buffer,
            state,
            None,
            &mut made,
        )?;
        let made = made.ok_or_else(windows::core::Error::empty)?;
        let copy = D3D12_RESOURCE_STATE_COPY_SOURCE;
        crate::own::barriers(list, [(texture, read, copy)]);
        let from = crate::own::place(texture);
        let mut target = crate::own::place(&made);
        target.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        target.Anonymous.PlacedFootprint = shape;
        list.CopyTextureRegion(&target, 0, 0, 0, &from, None);
        crate::own::barriers(list, [(texture, copy, read)]);
        let f = shape.Footprint;
        let info = format!("{} {} {} {}", f.Width, f.Height, f.RowPitch, f.Format.0);
        // As referências ficam: é só uma prova.
        let at = made.into_raw().expose_provenance();
        std::thread::spawn(move || {
            std::thread::sleep(std::time::Duration::from_secs(1));
            let made = ID3D12Resource::from_raw(std::ptr::with_exposed_provenance_mut(at));
            let mut data = std::ptr::null_mut();
            if made.Map(0, None, Some(&mut data)).is_ok() {
                let all = std::slice::from_raw_parts(data.cast::<u8>(), size as usize);
                _ = std::fs::write(to.with_extension("raw"), all);
                _ = std::fs::write(to.with_extension("txt"), info);
            }
        });
    }
    Ok(())
}
