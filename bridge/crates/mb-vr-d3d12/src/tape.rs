//! Só para testes: grava em sequência o que o jogo apresenta, o que ele entrega ao DLSS e o que entra na conta do outro olho, sem
//! segurar o jogo.
//!
//! As cópias ficam na memória da placa e só vão para o disco depois da cena. Um arquivo por textura, sem cabeçalho e sem folga
//! entre as linhas, e uma linha dele em `fita.csv`: `tipo;número;quadro;µs;thread;largura;altura;formato;texto`.

use std::collections::BTreeMap;
use std::ffi::c_void;
use std::fmt::Write as _;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, Ordering::*};
use std::sync::{Mutex, MutexGuard, OnceLock, PoisonError};
use std::time::{Duration, Instant};

use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::System::Threading::GetCurrentThreadId;
use windows::core::{Error, Interface, Result};

use crate::gpu;

/// Imagens apresentadas são deste tipo.
pub const SHOWN: &str = "mostrada";
const MOST: usize = 64;

static ARMED: AtomicBool = AtomicBool::new(false);
/// A imagem que vai ser apresentada é uma gerada.
pub(crate) static MADE: AtomicBool = AtomicBool::new(false);
static TAPE: Mutex<Option<Tape>> = Mutex::new(None);
static NAMER: OnceLock<fn() -> usize> = OnceLock::new();

/// Quem sabe o nome do quadro que está sendo apresentado.
pub fn name_with(namer: fn() -> usize) {
    let _ = NAMER.set(namer);
}

struct Note {
    what: &'static str,
    frame: usize,
    at: Duration,
    thread: u32,
    text: String,
}

struct Reel {
    device: ID3D12Device,
    desc: D3D12_RESOURCE_DESC,
    /// Vazio enquanto a thread de gravação não cria.
    slots: Vec<ID3D12Resource>,
    lists: Vec<(ID3D12CommandAllocator, ID3D12GraphicsCommandList)>,
    notes: Vec<Note>,
}

struct Tape {
    dir: PathBuf,
    count: usize,
    kinds: usize,
    start: Instant,
    reels: BTreeMap<&'static str, Reel>,
    /// Todos os tipos têm lugar: gravando.
    running: bool,
    failed: Option<String>,
}

impl Tape {
    fn settled(&self) -> bool {
        let waited = self.start.elapsed() > Duration::from_secs(1);
        !self.reels.is_empty()
            && (waited || self.reels.contains_key(SHOWN) && self.reels.len() >= self.kinds)
    }

    /// No headset, um jogo pode não apresentar nada em DirectX 12: aí contam os outros tipos.
    fn full(&self) -> bool {
        let enough = |r: &Reel| r.notes.len() >= self.count;
        match self.reels.get(SHOWN) {
            Some(shown) => enough(shown),
            None => self.reels.values().all(enough),
        }
    }
}

fn lock() -> MutexGuard<'static, Option<Tape>> {
    TAPE.lock().unwrap_or_else(PoisonError::into_inner)
}

pub fn is_armed() -> bool {
    ARMED.load(Acquire)
}

/// Grava as próximas `count` imagens apresentadas, e o mesmo número de cada um dos outros `kinds - 1` tipos. Demora: até
/// `patience`, e mais o disco. Devolve o que gravou.
pub fn record(
    dir: PathBuf,
    count: usize,
    kinds: usize,
    patience: Duration,
) -> std::result::Result<String, String> {
    std::fs::create_dir_all(&dir).map_err(|e| e.to_string())?;
    let count = count.min(MOST);
    *lock() = Some(Tape {
        dir,
        count,
        kinds,
        start: Instant::now(),
        reels: BTreeMap::new(),
        running: false,
        failed: None,
    });
    ARMED.store(true, SeqCst);
    let until = Instant::now() + patience;
    let full = loop {
        std::thread::sleep(Duration::from_millis(5));
        // As texturas nascem fora da trava: o jogo não espera.
        let wanted: Vec<_> = match &*lock() {
            Some(t) if t.failed.is_some() => break false,
            Some(t) if t.running => {
                if t.full() {
                    break true;
                }
                Vec::new()
            }
            // O que não apareceu num segundo não vem: grava sem ele.
            Some(t) if t.settled() => (t.reels.iter())
                .map(|(what, r)| (*what, r.device.clone(), r.desc))
                .collect(),
            _ => Vec::new(),
        };
        if !wanted.is_empty() {
            let made: Result<Vec<_>> = wanted
                .into_iter()
                .map(|(what, device, desc)| Ok((what, make(&device, &desc, count, what == SHOWN)?)))
                .collect();
            if let Some(t) = &mut *lock() {
                match made {
                    Ok(all) => {
                        for (what, (slots, lists)) in all {
                            if let Some(r) = t.reels.get_mut(what) {
                                (r.slots, r.lists) = (slots, lists);
                            }
                        }
                        t.start = Instant::now();
                        t.running = true;
                    }
                    Err(e) => t.failed = Some(e.to_string()),
                }
            }
        }
        if Instant::now() > until {
            break false;
        }
    };
    ARMED.store(false, SeqCst);
    // A GPU ainda pode estar copiando as últimas.
    std::thread::sleep(Duration::from_millis(500));
    let tape = lock().take().ok_or("sem fita")?;
    let result = finish(&tape, full);
    // Só testes: três segundos a mais, e nenhuma lista do jogo ainda a usa.
    std::thread::spawn(move || {
        std::thread::sleep(Duration::from_secs(3));
        drop(tape);
    });
    result
}

fn finish(tape: &Tape, full: bool) -> std::result::Result<String, String> {
    if let Some(e) = &tape.failed {
        return Err(e.clone());
    }
    let seen: Vec<_> = tape
        .reels
        .iter()
        .map(|(w, r)| format!("{w} {}", r.notes.len()))
        .collect();
    save(tape).map_err(|e| e.to_string())?;
    let seen = seen.join(", ");
    if full {
        Ok(seen)
    } else {
        Err(format!("parou antes: {seen}"))
    }
}

type Made = (
    Vec<ID3D12Resource>,
    Vec<(ID3D12CommandAllocator, ID3D12GraphicsCommandList)>,
);

fn make(
    device: &ID3D12Device,
    desc: &D3D12_RESOURCE_DESC,
    count: usize,
    lists: bool,
) -> Result<Made> {
    let slots = (0..count)
        .map(|_| {
            gpu::resource(
                device,
                D3D12_HEAP_TYPE_DEFAULT,
                desc,
                D3D12_RESOURCE_STATE_COPY_DEST,
            )
        })
        .collect::<Result<_>>()?;
    let lists = if lists { count } else { 0 };
    Ok((
        slots,
        (0..lists)
            .map(|_| gpu::command_list(device))
            .collect::<Result<_>>()?,
    ))
}

/// O lugar da próxima cópia de `source`.
fn slot(
    tape: &mut Tape,
    what: &'static str,
    source: &ID3D12Resource,
    frame: usize,
    text: String,
) -> Option<(ID3D12Resource, usize)> {
    // SAFETY: textura viva.
    let theirs = unsafe { source.GetDesc() };
    if theirs.SampleDesc.Count != 1 || theirs.DepthOrArraySize != 1 {
        return None;
    }
    let count = tape.count;
    let Some(reel) = tape.reels.get_mut(what) else {
        let mut device: Option<ID3D12Device> = None;
        // SAFETY: textura viva; destino válido.
        unsafe { source.GetDevice(&mut device) }.ok()?;
        let desc = D3D12_RESOURCE_DESC {
            MipLevels: 1,
            Flags: D3D12_RESOURCE_FLAG_NONE,
            Alignment: 0,
            Layout: D3D12_TEXTURE_LAYOUT_UNKNOWN,
            ..theirs
        };
        let (slots, lists, notes) = (Vec::new(), Vec::new(), Vec::new());
        tape.reels.insert(
            what,
            Reel {
                device: device?,
                desc,
                slots,
                lists,
                notes,
            },
        );
        return None;
    };
    let same = (reel.desc.Width, reel.desc.Height, reel.desc.Format)
        == (theirs.Width, theirs.Height, theirs.Format);
    let n = reel.notes.len();
    if !tape.running || !same || n >= count {
        return None;
    }
    // Quem apareceu depois do começo ficou sem lugar.
    let to = reel.slots.get(n)?.clone();
    // SAFETY: sem argumentos.
    let thread = unsafe { GetCurrentThreadId() };
    reel.notes.push(Note {
        what,
        frame,
        at: tape.start.elapsed(),
        thread,
        text,
    });
    Some((to, n))
}

/// # Safety
/// `list` está gravando e `from` está em `state`.
unsafe fn copy(
    list: &ID3D12GraphicsCommandList,
    from: &ID3D12Resource,
    state: D3D12_RESOURCE_STATES,
    to: &ID3D12Resource,
) {
    let read = D3D12_RESOURCE_STATE_COPY_SOURCE;
    // `COMMON` é zero: está contido em qualquer um.
    let change = state == D3D12_RESOURCE_STATE_COMMON || !state.contains(read);
    // SAFETY: contrato desta função.
    unsafe {
        if change {
            gpu::transition(list, from, state, read);
        }
        list.CopyTextureRegion(
            &gpu::first_subresource(to),
            0,
            0,
            0,
            &gpu::first_subresource(from),
            None,
        );
        if change {
            gpu::transition(list, from, read, state);
        }
    }
}

/// Uma textura do jogo, na lista em que ele está gravando.
///
/// # Safety
/// `commands` é uma lista aberta e `resource` uma textura viva, no estado `state`.
pub unsafe fn input(
    what: &'static str,
    commands: *mut c_void,
    resource: *mut c_void,
    state: u32,
    frame: usize,
    text: String,
) {
    if !is_armed() {
        return;
    }
    // SAFETY: contrato desta função.
    let (list, source) = unsafe {
        (
            ID3D12GraphicsCommandList::from_raw_borrowed(&commands),
            ID3D12Resource::from_raw_borrowed(&resource),
        )
    };
    let (Some(list), Some(source)) = (list, source) else {
        return;
    };
    let mut tape = lock();
    if let Some((to, _)) = tape
        .as_mut()
        .and_then(|t| slot(t, what, source, frame, text))
    {
        // SAFETY: contrato desta função; a textura nossa vive até ser gravada em disco.
        unsafe { copy(list, source, D3D12_RESOURCE_STATES(state as i32), &to) };
    }
}

/// Uma imagem que vai para o monitor, em `PRESENT`, na thread do `Present`.
pub(crate) fn shown(queue: &ID3D12CommandQueue, buffer: &ID3D12Resource) {
    let frame = NAMER.get().map_or(0, |f| f());
    let mut held = lock();
    let Some(tape) = held.as_mut() else { return };
    let text = if MADE.load(Relaxed) { "gerada" } else { "" };
    let Some((to, n)) = slot(tape, SHOWN, buffer, frame, text.into()) else {
        return;
    };
    let Some((allocator, list)) = tape.reels.get(SHOWN).and_then(|r| r.lists.get(n)) else {
        return;
    };
    // SAFETY: cada lista é usada uma vez; a imagem está em `PRESENT` nesta fila.
    let sent = unsafe {
        (|| {
            allocator.Reset()?;
            list.Reset(allocator, None)?;
            copy(list, buffer, D3D12_RESOURCE_STATE_PRESENT, &to);
            list.Close()?;
            queue.ExecuteCommandLists(&[Some(list.cast()?)]);
            Ok::<_, Error>(())
        })()
    };
    if let Err(e) = sent {
        tape.failed = Some(e.to_string());
    }
}

fn save(tape: &Tape) -> Result<()> {
    let mut index = String::new();
    for reel in tape.reels.values() {
        if reel.slots.is_empty() {
            continue;
        }
        let mut place = D3D12_PLACED_SUBRESOURCE_FOOTPRINT::default();
        let (mut rows, mut row, mut total) = (0, 0, 0);
        // SAFETY: (toda a função) device vivo e objetos só nossos; a fila é outra, e as cópias do jogo já terminaram.
        unsafe {
            reel.device.GetCopyableFootprints(
                &reel.desc,
                0,
                1,
                0,
                Some(&mut place),
                Some(&mut rows),
                Some(&mut row),
                Some(&mut total),
            );
            let queue: ID3D12CommandQueue = reel
                .device
                .CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC::default())?;
            let fence: ID3D12Fence = reel.device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?;
            let (allocator, list) = gpu::command_list(&reel.device)?;
            let buffer = gpu::resource(
                &reel.device,
                D3D12_HEAP_TYPE_READBACK,
                &D3D12_RESOURCE_DESC {
                    Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
                    Width: total,
                    Height: 1,
                    DepthOrArraySize: 1,
                    MipLevels: 1,
                    SampleDesc: gpu::ONE_SAMPLE,
                    Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
                    ..Default::default()
                },
                D3D12_RESOURCE_STATE_COPY_DEST,
            )?;
            for (n, note) in reel.notes.iter().enumerate() {
                allocator.Reset()?;
                list.Reset(&allocator, None)?;
                let texture = &reel.slots[n];
                gpu::transition(
                    &list,
                    texture,
                    D3D12_RESOURCE_STATE_COPY_DEST,
                    D3D12_RESOURCE_STATE_COPY_SOURCE,
                );
                let mut to = gpu::first_subresource(&buffer);
                to.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
                to.Anonymous.PlacedFootprint = place;
                list.CopyTextureRegion(&to, 0, 0, 0, &gpu::first_subresource(texture), None);
                list.Close()?;
                queue.ExecuteCommandLists(&[Some(list.cast()?)]);
                queue.Signal(&fence, n as u64 + 1)?;
                gpu::wait(&fence, n as u64 + 1, 5000);
                let mut data = std::ptr::null_mut();
                buffer.Map(0, None, Some(&mut data))?;
                let all = std::slice::from_raw_parts(data.cast::<u8>(), total as usize);
                let tight: Vec<u8> = (0..rows as usize)
                    .flat_map(|r| &all[r * place.Footprint.RowPitch as usize..][..row as usize])
                    .copied()
                    .collect();
                buffer.Unmap(0, None);
                let _ = std::fs::write(tape.dir.join(format!("{}-{n:02}.bin", note.what)), tight);
                let _ = writeln!(
                    index,
                    "{};{n};{:#x};{};{};{};{rows};{};{}",
                    note.what,
                    note.frame,
                    note.at.as_micros(),
                    note.thread,
                    reel.desc.Width,
                    reel.desc.Format.0,
                    note.text
                );
            }
        }
    }
    let _ = std::fs::write(tape.dir.join("fita.csv"), index);
    Ok(())
}
