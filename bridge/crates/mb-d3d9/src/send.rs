//! Entrega cada quadro do jogo ao programa da imagem ao lado: ver [`crate::link`].
//!
//! O jogo continua mostrando a imagem dele. A do programa aparece por cima, numa janela dele; se ele sumir, volta a aparecer a do jogo.

use std::os::windows::process::CommandExt;
use std::path::PathBuf;
use std::process::{Child, Command};
use std::sync::atomic::{AtomicU32, Ordering::*};
use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

use windows::Win32::Foundation::{E_FAIL, E_POINTER, HANDLE, LUID, RECT};
use windows::Win32::Graphics::Direct3D9::*;
use windows::core::{Error, Result};

use crate::device;
use crate::link::{self, Bone, FREE, Link, READY, SLOTS, Scene, WRITING, plane, want};
use crate::scene::{self, Lens};

/// O arquivo do programa ao lado.
pub const PROGRAM: &str = "modbridge-imagem.exe";
/// Quanto esperar que ele leia as escolhas da pessoa, com o vídeo do jogo por abrir.
const ANSWER: Duration = Duration::from_secs(3);
const NO_WINDOW: u32 = 0x0800_0000;
/// O programa ao lado que passa isto sem aceitar um quadro travou.
const STUCK: Duration = Duration::from_secs(2);
/// O mesmo, enquanto ele prepara a placa.
const PREPARING: Duration = Duration::from_secs(30);
/// Uma placa que não termina uma cópia nisto está perdida.
const TOO_LONG: Duration = Duration::from_millis(200);

pub struct Options {
    /// O programa ao lado.
    pub program: PathBuf,
    /// A pasta do `vr.toml`, onde estão as escolhas da pessoa.
    pub choices: PathBuf,
    /// Perguntada quando a cena acaba de ser desenhada. `None` = não há o que seguir.
    pub look: fn() -> Option<Look>,
    /// Quanto da medida do jogo dá um metro, para o que sai da lente dele.
    pub metre: f32,
    /// Pinta o número de cada quadro no canto da imagem: só para provas.
    pub number: bool,
}

/// O que só o jogo sabe de um quadro, em metros.
#[derive(Clone, Debug, Default)]
pub struct Look {
    /// Do mundo para a câmera, como em [`Scene::view`].
    pub view: [[f32; 4]; 3],
    pub bones: Vec<Bone>,
}

struct Plane {
    /// Solta a textura e, com ela, o identificador.
    _texture: IDirect3DTexture9,
    surface: IDirect3DSurface9,
    handle: u32,
}

impl Plane {
    fn new(device: &IDirect3DDevice9, size: [u32; 2], format: D3DFORMAT) -> Result<Self> {
        let (mut texture, mut handle) = (None, HANDLE::default());
        // SAFETY: vídeo vivo; o identificador é escrito em `handle`.
        unsafe {
            device.CreateTexture(
                size[0],
                size[1],
                1,
                D3DUSAGE_RENDERTARGET as u32,
                format,
                D3DPOOL_DEFAULT,
                &mut texture,
                &mut handle,
            )?;
            let texture: IDirect3DTexture9 = texture.ok_or(Error::from(E_POINTER))?;
            Ok(Self {
                surface: texture.GetSurfaceLevel(0)?,
                _texture: texture,
                // Os identificadores divididos cabem em 32 bits, também num programa de 64.
                handle: handle.0.addr() as u32,
            })
        }
    }
}

struct Place {
    whole: Plane,
    /// Só com a profundidade do jogo aberta à leitura: a imagem limpa e ela.
    scene: Option<[Plane; 2]>,
    done: IDirect3DQuery9,
}

struct Work {
    device: IDirect3DDevice9,
    size: [u32; 2],
    turn: u32,
    places: Vec<Place>,
    /// Leva a profundidade para um formato que o outro lado lê.
    reader: Option<IDirect3DPixelShader9>,
    keep: Option<IDirect3DStateBlock9>,
}

impl Work {
    fn new(device: &IDirect3DDevice9, size: [u32; 2], turn: u32) -> Result<Self> {
        let place = || {
            Ok(Place {
                whole: Plane::new(device, size, D3DFMT_A8R8G8B8)?,
                scene: if scene::readable() {
                    Some([
                        Plane::new(device, size, D3DFMT_A8R8G8B8)?,
                        Plane::new(device, size, D3DFMT_R32F)?,
                    ])
                } else {
                    None
                },
                // SAFETY: vídeo vivo.
                done: unsafe { device.CreateQuery(D3DQUERYTYPE_EVENT) }?,
            })
        };
        let readable = scene::readable();
        // SAFETY: vídeo vivo; o programa é o deste crate, em palavras de 32 bits.
        let (reader, keep) = unsafe {
            let code = include_bytes!("../shaders/fundo.pso");
            let code: Vec<_> = (code.as_chunks::<4>().0.iter())
                .map(|b| u32::from_le_bytes(*b))
                .collect();
            let reader = readable.then(|| device.CreatePixelShader(code.as_ptr()));
            let keep = readable.then(|| device.CreateStateBlock(D3DSBT_ALL));
            (reader.transpose()?, keep.transpose()?)
        };
        Ok(Self {
            reader,
            keep,
            device: device.clone(),
            size,
            turn,
            places: (0..SLOTS).map(|_| place()).collect::<Result<_>>()?,
        })
    }
}

/// De onde o jogo lê os vértices: o bloco de estado devolve os buffers, mas zera o deslocamento de cada um, e o próximo desenho leria os
/// de outro.
struct Streams([(Option<IDirect3DVertexBuffer9>, u32, u32); Streams::MOST]);

impl Streams {
    /// O máximo do DirectX 9.
    const MOST: usize = 16;

    /// # Safety
    /// O vídeo é o do jogo, na thread que o desenha.
    unsafe fn of(device: &IDirect3DDevice9) -> Self {
        Self(std::array::from_fn(|i| {
            let (mut buffer, mut offset, mut stride) = (None, 0, 0);
            // SAFETY: contrato; as saídas são nossas. Se falhar, não há o que devolver.
            let _ =
                unsafe { device.GetStreamSource(i as u32, &mut buffer, &mut offset, &mut stride) };
            (buffer, offset, stride)
        }))
    }

    /// # Safety
    /// Como em [`Self::of`].
    unsafe fn back(&self, device: &IDirect3DDevice9) -> Result<()> {
        for (i, (buffer, offset, stride)) in self.0.iter().enumerate() {
            if buffer.is_some() {
                // SAFETY: contrato; é o que estava ligado.
                unsafe { device.SetStreamSource(i as u32, buffer.as_ref(), *offset, *stride) }?;
            }
        }
        Ok(())
    }
}

#[repr(C)]
struct Corner {
    /// Já na tela, com o `1 / w` no fim.
    place: [f32; 4],
    from: [f32; 2],
}

impl Work {
    /// A imagem de agora e a profundidade, para o lugar `i`. Tudo o que o jogo tinha ligado volta.
    ///
    /// # Safety
    /// O vídeo é o do jogo, na thread que o desenha.
    unsafe fn scene(
        &self,
        device: &IDirect3DDevice9,
        i: usize,
        depth: &IDirect3DTexture9,
    ) -> Result<()> {
        let (Some([clean, deep]), Some(reader), Some(keep)) =
            (&self.places[i].scene, &self.reader, &self.keep)
        else {
            return Err(Error::from(E_FAIL));
        };
        // SAFETY: contrato; as texturas são deste vídeo.
        unsafe {
            let whole = std::ptr::null();
            let target = device.GetRenderTarget(0)?;
            let bound = device.GetDepthStencilSurface().ok();
            let streams = Streams::of(device);
            keep.Capture()?;
            device.StretchRect(&target, whole, &clean.surface, whole, D3DTEXF_NONE)?;
            // Uma textura não pode ser lida e ser a profundidade ao mesmo tempo.
            device.SetDepthStencilSurface(None)?;
            device.SetRenderTarget(0, &deep.surface)?;
            let done = self.fill(device, reader, depth);
            device.SetTexture(0, None)?;
            device.SetRenderTarget(0, &target)?;
            device.SetDepthStencilSurface(bound.as_ref())?;
            keep.Apply()?;
            streams.back(device)?;
            done
        }
    }

    /// # Safety
    /// Como em [`Self::scene`].
    unsafe fn fill(
        &self,
        device: &IDirect3DDevice9,
        reader: &IDirect3DPixelShader9,
        depth: &IDirect3DTexture9,
    ) -> Result<()> {
        let [w, h] = self.size.map(|v| v as f32);
        // No DirectX 9 o meio de um ponto da imagem é um número inteiro.
        let corners = [[0.0, 0.0], [1.0, 0.0], [0.0, 1.0], [1.0, 1.0]].map(|[x, y]| Corner {
            place: [x * w - 0.5, y * h - 0.5, 0.0, 1.0],
            from: [x, y],
        });
        // SAFETY: contrato; os cantos vivem durante o desenho.
        unsafe {
            for (state, value) in [
                (D3DRS_ZENABLE, 0),
                (D3DRS_ZWRITEENABLE, 0),
                (D3DRS_ALPHABLENDENABLE, 0),
                (D3DRS_ALPHATESTENABLE, 0),
                (D3DRS_STENCILENABLE, 0),
                (D3DRS_SCISSORTESTENABLE, 0),
                (D3DRS_FOGENABLE, 0),
                (D3DRS_SRGBWRITEENABLE, 0),
                (D3DRS_CLIPPLANEENABLE, 0),
                (D3DRS_CULLMODE, D3DCULL_NONE.0 as u32),
                (D3DRS_FILLMODE, D3DFILL_SOLID.0 as u32),
                (D3DRS_COLORWRITEENABLE, 15),
            ] {
                device.SetRenderState(state, value)?;
            }
            for (state, value) in [
                (D3DSAMP_MINFILTER, D3DTEXF_POINT.0),
                (D3DSAMP_MAGFILTER, D3DTEXF_POINT.0),
                (D3DSAMP_MIPFILTER, D3DTEXF_NONE.0),
                (D3DSAMP_ADDRESSU, D3DTADDRESS_CLAMP.0),
                (D3DSAMP_ADDRESSV, D3DTADDRESS_CLAMP.0),
                (D3DSAMP_SRGBTEXTURE, 0),
            ] {
                device.SetSamplerState(0, state, value as u32)?;
            }
            device.SetTexture(0, depth)?;
            device.SetVertexShader(None)?;
            device.SetPixelShader(reader)?;
            device.SetFVF(D3DFVF_XYZRHW | D3DFVF_TEX1)?;
            let stride = size_of::<Corner>() as u32;
            device.DrawPrimitiveUP(D3DPT_TRIANGLESTRIP, 2, corners.as_ptr().cast(), stride)
        }
    }
}

// SAFETY: só a thread que mostra os quadros usa, sob a trava.
unsafe impl Send for Work {}

struct Sender {
    link: Link,
    options: Options,
    child: Option<Child>,
    work: Option<Work>,
    turn: u32,
    number: u32,
    /// O lugar do quadro que o jogo está fazendo, com a cena já copiada.
    open: Option<(usize, Scene)>,
    /// O deslocamento deste quadro.
    jitter: [f32; 2],
    /// Desde quando não há lugar livre.
    full: Option<Instant>,
    failed: bool,
}

static SENDER: Mutex<Option<Sender>> = Mutex::new(None);
static COST: Cost = Cost::new();

/// Quanto a entrega segura o jogo, em milésimos de milissegundo.
struct Cost {
    frames: AtomicU32,
    copy: AtomicU32,
    wait: AtomicU32,
    scene: AtomicU32,
    worst: AtomicU32,
}

impl Cost {
    const fn new() -> Self {
        Self {
            frames: AtomicU32::new(0),
            copy: AtomicU32::new(0),
            wait: AtomicU32::new(0),
            scene: AtomicU32::new(0),
            worst: AtomicU32::new(0),
        }
    }

    fn add(&self, copy: Duration, wait: Duration) {
        let us = |d: Duration| d.as_micros() as u32;
        self.frames.fetch_add(1, Relaxed);
        self.copy.fetch_add(us(copy), Relaxed);
        self.wait.fetch_add(us(wait), Relaxed);
        self.worst.fetch_max(us(copy + wait), Relaxed);
    }
}

/// Desde a última pergunta: quadros, a média para guardar a cena, copiar a imagem e esperar a placa, e a pior entrega, em
/// milissegundos.
pub fn cost() -> (u32, [f32; 3], f32) {
    let take = |a: &AtomicU32| a.swap(0, Relaxed);
    let n = take(&COST.frames);
    let mean = |a: &AtomicU32| take(a) as f32 / 1000.0 / n.max(1) as f32;
    let means = [&COST.scene, &COST.copy, &COST.wait].map(mean);
    (n, means, take(&COST.worst) as f32 / 1000.0)
}

/// Abre o programa ao lado. Antes ou depois do vídeo do jogo.
pub fn start(options: Options) -> std::result::Result<(), String> {
    let mut sender = SENDER.lock().unwrap_or_else(PoisonError::into_inner);
    if sender.is_some() {
        return Err("a imagem já está sendo entregue".into());
    }
    let id = std::process::id();
    let link = Link::open(id).map_err(|e| e.to_string())?;
    link.shared().version.store(link::VERSION, Release);
    let child = Command::new(&options.program)
        .arg(id.to_string())
        .arg(&options.choices)
        .creation_flags(NO_WINDOW)
        .spawn()
        .map_err(|e| format!("{}: {e}", options.program.display()))?;
    *sender = Some(Sender {
        link,
        options,
        child: Some(child),
        work: None,
        turn: 0,
        number: 0,
        open: None,
        jitter: [0.0; 2],
        full: None,
        failed: false,
    });
    Ok(())
}

/// Um quadro pronto para ir à tela. Chame antes de o jogo o mostrar, na thread que o mostra. Uma falha para a entrega, e só.
pub fn frame(device: &IDirect3DDevice9) -> std::result::Result<(), String> {
    let mut sender = SENDER.lock().unwrap_or_else(PoisonError::into_inner);
    let Some(s) = sender.as_mut().filter(|s| !s.failed) else {
        return Ok(());
    };
    let gone = (s.child.as_mut()).is_none_or(|c| !matches!(c.try_wait(), Ok(None)));
    let result = if gone {
        Err("o programa da imagem fechou: segue a imagem do jogo".to_string())
    } else {
        scene::aside(|| s.give(device)).map_err(|e| format!("a imagem não saiu: {e}"))
    };
    let shared = s.link.shared();
    let store = mb_menu::store::open();
    shared.store.store(store.into(), Relaxed);
    // Enquanto ele prepara a placa, a imagem do jogo segue.
    let shown = !store && shared.shown.load(Relaxed) == 1 && shared.busy.load(Relaxed) == 0;
    let shown = shown && result.is_ok();
    device::cover(shown);
    s.move_on();
    if result.is_err() {
        s.failed = true;
        s.work = None;
        // Sem nós, a imagem dele ficaria parada por cima da do jogo.
        if let Some(mut c) = s.child.take() {
            let _ = c.kill();
        }
    }
    result
}

fn claim(shared: &link::Shared) -> Option<usize> {
    (shared.slots.iter()).position(|s| s.claim(FREE, WRITING))
}

/// O programa ao lado vai querer a cena? Espera ele ler as escolhas da pessoa.
pub(crate) fn wants_scene() -> bool {
    let sender = SENDER.lock().unwrap_or_else(PoisonError::into_inner);
    let Some(s) = sender.as_ref() else {
        return false;
    };
    let shared = s.link.shared();
    let from = Instant::now();
    while shared.ready.load(Acquire) == 0 {
        if from.elapsed() > ANSWER {
            return false;
        }
        std::thread::sleep(Duration::from_millis(5));
    }
    shared.wants.load(Relaxed) == want::SCENE
}

/// A cena acabou e o HUD vai começar: guarda a imagem limpa e a profundidade.
pub(crate) fn split(device: &IDirect3DDevice9, lens: Lens, depth: &IDirect3DTexture9) {
    let mut sender = SENDER.lock().unwrap_or_else(PoisonError::into_inner);
    if let Some(s) = sender.as_mut().filter(|s| !s.failed) {
        // Sem ela, o quadro vai inteiro, como num menu.
        let _ = s.split(device, lens, depth);
    }
}

/// A imagem limpa deste quadro, se a cena já foi guardada.
pub(crate) fn clean() -> Option<IDirect3DSurface9> {
    let sender = SENDER.lock().unwrap_or_else(PoisonError::into_inner);
    let s = sender.as_ref()?;
    let place = s.work.as_ref()?.places.get(s.open.as_ref()?.0)?;
    Some(place.scene.as_ref()?[0].surface.clone())
}

impl Sender {
    fn split(
        &mut self,
        device: &IDirect3DDevice9,
        lens: Lens,
        depth: &IDirect3DTexture9,
    ) -> Result<()> {
        let shared = self.link.shared();
        let work = self.work.as_ref().filter(|w| w.device == *device);
        let Some(work) = work.filter(|_| self.open.is_none()) else {
            return Ok(());
        };
        if shared.wants.load(Relaxed) != want::SCENE {
            return Ok(());
        }
        let began = Instant::now();
        let Some(look) = (self.options.look)() else {
            return Ok(());
        };
        let Some(i) = claim(shared) else {
            return Ok(());
        };
        // SAFETY: o vídeo do jogo, na thread dele, com os nossos ganchos quietos.
        if let Err(e) = unsafe { work.scene(device, i, depth) } {
            shared.slots[i].pass(FREE);
            return Err(e);
        }
        COST.scene
            .fetch_add(began.elapsed().as_micros() as u32, Relaxed);
        let metre = self.options.metre;
        let [near, far] = lens.range().map(|v| v / metre);
        let scene = Scene {
            valid: 1,
            cut: 0,
            view: look.view,
            lens: lens.half,
            near,
            far,
            jitter: self.jitter,
        };
        shared.slots[i].set_bones(&look.bones);
        self.open = Some((i, scene));
        Ok(())
    }

    /// O tremor do próximo quadro.
    fn move_on(&mut self) {
        let shared = self.link.shared();
        let steps = shared.steps.load(Relaxed) as usize;
        self.jitter = match self.number as usize % steps.max(1) {
            i if steps > 0 && !self.failed => shared.jitter[i % link::STEPS]
                .each_ref()
                .map(|v| f32::from_bits(v.load(Relaxed))),
            _ => [0.0; 2],
        };
        // A imagem anda para o lado contrário do ponto amostrado.
        scene::next(self.jitter.map(|v| -v));
    }

    fn give(&mut self, device: &IDirect3DDevice9) -> Result<()> {
        if self.link.shared().wants.load(Relaxed) == want::NOTHING {
            return Ok(());
        }
        let began = Instant::now();
        // SAFETY: o vídeo do jogo, na thread dele.
        unsafe {
            let back = device.GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO)?;
            let mut desc = D3DSURFACE_DESC::default();
            back.GetDesc(&mut desc)?;
            let size = [desc.Width, desc.Height];
            let same = |w: &Work| w.size == size && w.device == *device;
            if !self.work.as_ref().is_some_and(same) {
                self.open(device, size)?;
            }
            let Some(work) = &self.work else {
                return Ok(());
            };
            self.number += 1;
            let shared = self.link.shared();
            let open = self.open.take().filter(|(i, _)| *i < work.places.len());
            let taken = match open {
                Some((i, scene)) => Some((i, scene)),
                None => claim(shared).map(|i| (i, Scene::default())),
            };
            let Some((i, scene)) = taken else {
                shared.lost.fetch_add(1, Relaxed);
                let limit = if shared.busy.load(Relaxed) == 1 {
                    PREPARING
                } else {
                    STUCK
                };
                if self.full.get_or_insert(began).elapsed() > limit {
                    return Err(Error::new(E_FAIL, "o programa ao lado travou"));
                }
                return Ok(());
            };
            let slot = &shared.slots[i];
            self.full = None;
            let place = &work.places[i];
            let whole = std::ptr::null();
            device.StretchRect(&back, whole, &place.whole.surface, whole, D3DTEXF_NONE)?;
            if self.options.number {
                paint(device, &place.whole.surface, self.number)?;
            }
            place.done.Issue(D3DISSUE_END)?;
            let copied = began.elapsed();
            finish(&place.done)?;
            slot.planes[plane::WHOLE].store(place.whole.handle, Relaxed);
            if let Some([clean, depth]) = &place.scene {
                slot.planes[plane::CLEAN].store(clean.handle, Relaxed);
                slot.planes[plane::DEPTH].store(depth.handle, Relaxed);
            }
            slot.number.store(self.number, Relaxed);
            slot.turn.store(work.turn, Relaxed);
            slot.at.store(link::now(), Relaxed);
            slot.set_scene(scene);
            slot.pass(READY);
            shared.sent.fetch_add(1, Relaxed);
            self.link.fresh.ring();
            COST.add(copied, began.elapsed() - copied);
        }
        Ok(())
    }

    fn open(&mut self, device: &IDirect3DDevice9, size: [u32; 2]) -> Result<()> {
        self.turn += 1;
        if let Some((i, _)) = self.open.take() {
            self.link.shared().slots[i].pass(FREE);
        }
        let new = Work::new(device, size, self.turn)?;
        let shared = self.link.shared();
        let mut id = LUID::default();
        // SAFETY: vídeo vivo; as saídas são nossas.
        let window = unsafe {
            let mut how = D3DDEVICE_CREATION_PARAMETERS::default();
            device.GetCreationParameters(&mut how)?;
            let ex = device::newer(device).ok_or_else(|| Error::new(E_FAIL, "sem o 9Ex"))?;
            let d3d: IDirect3D9Ex = windows::core::Interface::cast(&ex.GetDirect3D()?)?;
            d3d.GetAdapterLUID(how.AdapterOrdinal, &mut id)?;
            let mut show = D3DPRESENT_PARAMETERS::default();
            device.GetSwapChain(0)?.GetPresentParameters(&mut show)?;
            if show.hDeviceWindow.is_invalid() {
                how.hFocusWindow
            } else {
                show.hDeviceWindow
            }
        };
        shared.adapter[0].store(id.LowPart, Relaxed);
        shared.adapter[1].store(id.HighPart as u32, Relaxed);
        shared.window.store(window.0.addr() as u32, Relaxed);
        shared.width.store(size[0], Relaxed);
        shared.height.store(size[1], Relaxed);
        shared.turn.store(self.turn, Release);
        self.work = Some(new);
        Ok(())
    }
}

/// Espera a placa terminar a cópia: sem isso o outro lado leria um quadro pela metade.
fn finish(done: &IDirect3DQuery9) -> Result<()> {
    let from = Instant::now();
    let mut answer = 0_u32;
    loop {
        // SAFETY: a resposta cabe em `answer`. `S_FALSE` = ainda não, e o `windows` não a separa do sucesso.
        let result = unsafe {
            (windows::core::Interface::vtable(done).GetData)(
                windows::core::Interface::as_raw(done),
                (&raw mut answer).cast(),
                4,
                D3DGETDATA_FLUSH,
            )
        };
        result.ok()?;
        if result.0 == 0 {
            return Ok(());
        }
        if from.elapsed() > TOO_LONG {
            return Err(Error::new(E_FAIL, "a placa não terminou a cópia"));
        }
        std::thread::yield_now();
    }
}

/// O número do quadro em 16 quadrados no canto: branco = 1. [`read`] lê de volta.
///
/// # Safety
/// Na thread do vídeo, com uma imagem dele.
unsafe fn paint(device: &IDirect3DDevice9, to: &IDirect3DSurface9, number: u32) -> Result<()> {
    for i in 0..16 {
        let left = i * SQUARE as i32;
        let place = RECT {
            left,
            top: 0,
            right: left + SQUARE as i32,
            bottom: SQUARE as i32,
        };
        let color = if number >> i & 1 == 1 {
            u32::MAX
        } else {
            0xFF00_0000
        };
        // SAFETY: contrato.
        unsafe { device.ColorFill(to, &place, color) }?;
    }
    Ok(())
}

/// O lado de cada quadrado do número, em pontos.
pub const SQUARE: usize = 8;

/// O número pintado nas primeiras linhas de uma imagem de quatro bytes por ponto. `None` = não há número ali.
pub fn read(bytes: &[u8], pitch: usize) -> Option<u32> {
    (0..16).try_fold(0, |number, i| {
        let at = SQUARE / 2 * pitch + (i * SQUARE + SQUARE / 2) * 4;
        let point = bytes.get(at..at + 3)?;
        if point.iter().all(|v| *v > 220) {
            return Some(number | 1 << i);
        }
        point.iter().all(|v| *v < 35).then_some(number)
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_number_on_the_picture_is_read_back() {
        let pitch = 16 * SQUARE * 4;
        let mut bytes = vec![0_u8; pitch * SQUARE];
        for x in [0, 2, 15] {
            for y in 0..SQUARE {
                let at = y * pitch + x * SQUARE * 4;
                bytes[at..at + SQUARE * 4].fill(255);
            }
        }
        assert_eq!(read(&bytes, pitch), Some(0b1000_0000_0000_0101));
        bytes.fill(128);
        assert_eq!(read(&bytes, pitch), None);
    }
}
