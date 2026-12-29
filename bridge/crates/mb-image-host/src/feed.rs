//! As imagens do jogo ao lado, para a thread do monitor.
//!
//! ```text
//!  texturas do jogo (DirectX 9Ex) ─► DirectX 11: movimento, DLSS e HUD à parte ─► texturas que o 12 também enxerga ─► tela
//! ```

use std::path::PathBuf;
use std::sync::atomic::Ordering::*;
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use mb_d3d9::link::{self, Bone, FREE, Link, READING, READY, SLOTS, STEPS, Scene, plane};
use mb_dlss::{D3d12, Mode, Runtime};
use mb_vr_d3d12::Window;
use mb_vr_d3d12::capture::{Image, Picture, Taken, TakenDepth, TakenMotion};
use mb_vr_d3d12::color::Source as Color;
use mb_vr_d3d12::flat::Feed;
use mb_vr_d3d12::stereo::{Overlay, Place as Spot};
use windows::Win32::Foundation::{CloseHandle, GENERIC_ALL, HANDLE, HMODULE, HWND, LUID};
use windows::Win32::Graphics::Direct3D::*;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::{CreateDXGIFactory1, IDXGIAdapter1, IDXGIFactory4};
use windows::core::{Error, Interface, Result};

use crate::cover;
use crate::see::{self, Given, Library, See, grown};

/// Uma sendo mostrada, uma pronta e duas a caminho.
const PLACES: usize = 4;
const WAIT_MS: u32 = 2000;
/// Como o DirectX 9 guarda a cor.
const COLOR: DXGI_FORMAT = DXGI_FORMAT_B8G8R8A8_UNORM;

pub fn made<T>(value: Option<T>) -> Result<T> {
    value.ok_or_else(Error::empty)
}

/// Os dois DirectX, na placa do jogo.
struct Gpu {
    here: ID3D11Device5,
    context: ID3D11DeviceContext4,
    there: ID3D12Device,
    /// Para a baixa latência do driver, que só pede uma.
    queue: ID3D12CommandQueue,
}

impl Gpu {
    fn new(adapter: LUID) -> Result<Self> {
        let (mut here, mut context, mut there) = (None, None, None);
        // SAFETY: saídas nossas; o adaptador vive durante as chamadas.
        unsafe {
            let factory: IDXGIFactory4 = CreateDXGIFactory1()?;
            let adapter: IDXGIAdapter1 = factory.EnumAdapterByLuid(adapter)?;
            D3D11CreateDevice(
                &adapter,
                D3D_DRIVER_TYPE_UNKNOWN,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                Some(&[D3D_FEATURE_LEVEL_11_0]),
                D3D11_SDK_VERSION,
                Some(&mut here),
                None,
                Some(&mut context),
            )?;
            D3D12CreateDevice(&adapter, D3D_FEATURE_LEVEL_12_0, &mut there)?;
        }
        let there: ID3D12Device = made(there)?;
        // SAFETY: device vivo.
        let queue = unsafe { there.CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC::default()) }?;
        Ok(Self {
            here: made(here)?.cast()?,
            context: made(context)?.cast()?,
            there,
            queue,
        })
    }

    /// Uma textura que os dois enxergam.
    fn shared(&self, size: [u32; 2], format: DXGI_FORMAT) -> Result<Both> {
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
            Width: size[0].into(),
            Height: size[1],
            DepthOrArraySize: 1,
            MipLevels: 1,
            Format: format,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            // O DirectX 11 só abre as que também servem de alvo de desenho.
            Flags: D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET
                | D3D12_RESOURCE_FLAG_ALLOW_SIMULTANEOUS_ACCESS,
            ..Default::default()
        };
        let heap = D3D12_HEAP_PROPERTIES {
            Type: D3D12_HEAP_TYPE_DEFAULT,
            ..Default::default()
        };
        // SAFETY: devices vivos na mesma placa; o identificador é fechado aqui, e as texturas continuam.
        unsafe {
            let mut texture: Option<ID3D12Resource> = None;
            self.there.CreateCommittedResource(
                &heap,
                D3D12_HEAP_FLAG_SHARED,
                &desc,
                D3D12_RESOURCE_STATE_COMMON,
                None,
                &mut texture,
            )?;
            let there = made(texture)?;
            let handle = (self.there).CreateSharedHandle(&there, None, GENERIC_ALL.0, None)?;
            let here = self.here.OpenSharedResource1(handle);
            let _ = CloseHandle(handle);
            Ok(Both { here: here?, there })
        }
    }

    /// Um sinal que o 11 dá e o 12 e nós vemos.
    fn signal(&self) -> Result<(ID3D11Fence, ID3D12Fence)> {
        // SAFETY: como em `shared`.
        unsafe {
            let there: ID3D12Fence = self.there.CreateFence(0, D3D12_FENCE_FLAG_SHARED)?;
            let handle = (self.there).CreateSharedHandle(&there, None, GENERIC_ALL.0, None)?;
            let mut here: Option<ID3D11Fence> = None;
            let opened = self.here.OpenSharedFence(handle, &mut here);
            let _ = CloseHandle(handle);
            opened?;
            Ok((made(here)?, there))
        }
    }
}

impl Gpu {
    /// Uma textura do jogo, pelo identificador dela.
    fn given(&self, handle: u32) -> Result<Given> {
        let (mut texture, mut read) = (None, None);
        let handle = HANDLE(std::ptr::without_provenance_mut(handle as usize));
        // SAFETY: um identificador que não vale mais só dá erro.
        unsafe {
            self.here.OpenSharedResource(handle, &mut texture)?;
            let texture: ID3D11Texture2D = made(texture)?;
            (self.here).CreateShaderResourceView(&texture, None, Some(&mut read))?;
            Ok(Given {
                texture,
                read: made(read)?,
            })
        }
    }
}

struct Both {
    here: ID3D11Texture2D,
    there: ID3D12Resource,
}

#[derive(Clone, Copy, PartialEq)]
enum State {
    Free,
    /// Pronto quando o sinal chegar aqui.
    Copied(u64),
    Reading,
}

struct Place {
    color: Both,
    depth: Both,
    motion: Both,
    hud: Both,
    /// Como a cena foi feita, e a de antes com o instante dela, se dá para segui-la.
    scene: Option<(Scene, Option<(Scene, Instant)>)>,
    state: State,
    read_until: u64,
    number: u32,
    /// No relógio dos dois programas.
    at: Instant,
}

/// O que depende do tamanho da imagem.
struct Work {
    turn: u32,
    /// Como é mostrada.
    image: Image,
    /// Como o jogo a desenha.
    from: [u32; 2],
    /// O que foi pedido, mesmo que o DLSS não abra.
    mode: Option<Mode>,
    /// O que ele virou, e até onde amplia, com a janela de então.
    grown: Option<(Mode, [u32; 2])>,
    see: See,
    /// Quando foi a última cena.
    last: Instant,
    /// As do jogo, por lugar e por imagem: o identificador e a textura.
    theirs: [[Option<(u32, Given)>; plane::COUNT]; SLOTS],
    /// Lugares do jogo que a placa ainda lê, até este sinal.
    reading: [Option<u64>; SLOTS],
    places: Vec<Place>,
    signal: ID3D11Fence,
    copied: ID3D12Fence,
    copies: u64,
    read: ID3D12Fence,
    reads: u64,
    returned: u64,
}

impl Work {
    fn new(gpu: &Gpu, turn: u32, from: [u32; 2], mode: Option<Mode>, see: See) -> Result<Self> {
        let size = see.size();
        let (signal, copied) = gpu.signal()?;
        let place = || {
            Ok(Place {
                color: gpu.shared(size, COLOR)?,
                depth: gpu.shared(from, DXGI_FORMAT_R32_FLOAT)?,
                motion: gpu.shared(from, DXGI_FORMAT_R16G16_FLOAT)?,
                hud: gpu.shared(size, DXGI_FORMAT_R8G8B8A8_UNORM)?,
                scene: None,
                state: State::Free,
                read_until: 0,
                number: 0,
                at: Instant::now(),
            })
        };
        Ok(Self {
            turn,
            image: Image {
                width: size[0],
                height: size[1],
                format: COLOR,
            },
            from,
            mode,
            grown: None,
            see,
            last: Instant::now(),
            theirs: [const { [const { None }; plane::COUNT] }; SLOTS],
            reading: [None; SLOTS],
            places: (0..PLACES).map(|_| place()).collect::<Result<_>>()?,
            signal,
            copied,
            copies: 0,
            // SAFETY: device vivo.
            read: unsafe { gpu.there.CreateFence(0, D3D12_FENCE_FLAG_NONE) }?,
            reads: 0,
            returned: 0,
        })
    }

    /// Devolve ao jogo os lugares já lidos.
    fn release(&mut self, link: &Link) {
        // SAFETY: sinal vivo.
        let done = unsafe { self.copied.GetCompletedValue() };
        for (slot, reading) in link.shared().slots.iter().zip(&mut self.reading) {
            if reading.is_some_and(|until| until <= done) {
                *reading = None;
                slot.pass(FREE);
            }
        }
    }

    /// Traz a mais nova do jogo. As mais velhas voltam para ele sem uso.
    fn bring(&mut self, gpu: &Gpu, link: &Link) -> Result<()> {
        let slots = &link.shared().slots;
        let newest = (0..SLOTS)
            .filter(|i| slots[*i].state() == READY)
            .max_by_key(|i| slots[*i].number.load(Relaxed));
        let Some(newest) = newest else { return Ok(()) };
        for (i, slot) in slots.iter().enumerate() {
            if i != newest && slot.claim(READY, READING) {
                slot.pass(FREE);
            }
        }
        // SAFETY: sinal vivo.
        let read = unsafe { self.read.GetCompletedValue() };
        let free = |p: &Place| p.state == State::Free && p.read_until <= read;
        let Some(to) = self.places.iter().position(free) else {
            return Ok(());
        };
        let slot = &slots[newest];
        if !slot.claim(READY, READING) {
            return Ok(());
        }
        // Cortado antes de sair: o lugar volta ao jogo.
        if slot.turn.load(Relaxed) != self.turn {
            slot.pass(FREE);
            return Ok(());
        }
        let handles = slot.planes.each_ref().map(|h| h.load(Relaxed));
        // Uma vez só: a geração de quadros reconhece a imagem anterior por esta hora.
        let (made, at) = (slot.scene(), instant(slot.at.load(Relaxed)));
        let copied = self.copy(gpu, newest, handles, (&made, slot.bones()), to);
        let scene = match copied {
            Ok(scene) => scene,
            Err(e) => {
                slot.pass(FREE);
                return Err(e);
            }
        };
        let place = &mut self.places[to];
        place.scene = scene.map(|(scene, old)| (scene, old.map(|o| (o, self.last))));
        self.last = at;
        place.number = slot.number.load(Relaxed);
        place.at = at;
        place.state = State::Copied(self.copies);
        self.reading[newest] = Some(self.copies);
        Ok(())
    }

    /// Prepara o quadro e o põe no lugar `to`. Devolve a cena, e a de antes se dá para seguir o movimento desde ela.
    fn copy(
        &mut self,
        gpu: &Gpu,
        from: usize,
        handles: [u32; plane::COUNT],
        (scene, bones): (&Scene, Vec<Bone>),
        to: usize,
    ) -> Result<Option<(Scene, Option<Scene>)>> {
        for (handle, opened) in handles.into_iter().zip(&mut self.theirs[from]) {
            if handle != 0 && opened.as_ref().is_none_or(|(h, _)| *h != handle) {
                *opened = Some((handle, gpu.given(handle)?));
            }
        }
        let [whole, clean, depth] = self.theirs[from]
            .each_ref()
            .map(|t| t.as_ref().map(|(_, t)| t));
        let Some(whole) = whole else {
            return Err(Error::empty());
        };
        let place = &self.places[to];
        let c = &gpu.context;
        let mut seen = None;
        // SAFETY: tudo do mesmo device, com a trava do contexto; as do jogo estão paradas enquanto a vez é nossa.
        unsafe {
            if let (1, Some(clean), Some(depth)) = (scene.valid, clean, depth) {
                seen = Some(
                    (self.see.draw(c, [whole, clean, depth], scene, bones))
                        .map_err(|e| Error::new(windows::Win32::Foundation::E_FAIL, e))?,
                );
                let see = &self.see;
                #[cfg(debug_assertions)]
                c.CopyResource(&see.given.texture, &clean.texture);
                for (to, from) in [
                    (&place.color, &see.clean),
                    (&place.depth, &see.depth),
                    (&place.motion, &see.motion),
                    (&place.hud, &see.layer),
                ] {
                    c.CopyResource(&to.here, &from.texture);
                }
            } else {
                self.see.forget();
                if self.see.size() == self.from {
                    c.CopyResource(&place.color.here, &whole.texture);
                } else {
                    self.see.stretch(c, whole);
                    c.CopyResource(&place.color.here, &self.see.clean.texture);
                }
            }
            self.copies += 1;
            c.Signal(&self.signal, self.copies)?;
            c.Flush();
        }
        Ok(seen)
    }

    /// A pronta mais nova. As mais velhas ficam livres.
    fn newest(&mut self) -> Option<usize> {
        // SAFETY: sinal vivo.
        let done = unsafe { self.copied.GetCompletedValue() };
        let ready = |p: &Place| match p.state {
            State::Copied(v) if v <= done => Some(v),
            _ => None,
        };
        let (best, _) = (self.places.iter().enumerate())
            .filter_map(|(i, p)| Some((i, ready(p)?)))
            .max_by_key(|(_, v)| *v)?;
        for (i, p) in self.places.iter_mut().enumerate() {
            if i != best && ready(p).is_some() {
                p.state = State::Free;
            }
        }
        Some(best)
    }
}

impl Drop for Work {
    fn drop(&mut self) {
        // Soltar uma textura com a placa ainda usando derruba o programa.
        let copied = mb_vr_d3d12::wait(&self.copied, self.copies, WAIT_MS);
        if !copied || !mb_vr_d3d12::wait(&self.read, self.returned, WAIT_MS) {
            std::mem::forget(std::mem::take(&mut self.places));
        }
    }
}

#[derive(Default)]
struct Inner {
    gpu: Option<Gpu>,
    window: Option<Window>,
    work: Option<Work>,
    failed: Option<Error>,
    library: Library,
    /// O DLSS pedido.
    mode: Option<Mode>,
    /// A NVIDIA vai gerar quadros, e a biblioteca dela já foi aberta para isso.
    middle: (bool, bool),
    /// Por que ele não está em uso.
    refused: Option<String>,
}

// SAFETY: os objetos são livres entre threads, e o contexto só é usado com a trava.
unsafe impl Send for Inner {}

pub struct Game {
    link: Arc<Link>,
    inner: Mutex<Inner>,
    /// Onde procurar os arquivos da NVIDIA.
    folders: Vec<PathBuf>,
    #[cfg(debug_assertions)]
    pub proof: Option<crate::proof::Proof>,
}

impl Game {
    pub fn new(link: Arc<Link>, folders: Vec<PathBuf>) -> Self {
        Self {
            link,
            folders,
            inner: Mutex::default(),
            #[cfg(debug_assertions)]
            proof: crate::proof::Proof::wanted(),
        }
    }

    /// O DLSS pedido. Vale na próxima imagem.
    pub fn upscale(&self, mode: Option<Mode>) {
        self.inner().mode = mode;
    }

    /// Os quadros gerados vão ser os da NVIDIA?
    pub fn generates(&self, yes: bool) {
        self.inner().middle.0 = yes;
    }

    /// Por que o DLSS pedido não está em uso. Cada razão sai uma vez.
    pub fn refused(&self) -> Option<String> {
        self.inner().refused.take()
    }

    fn inner(&self) -> MutexGuard<'_, Inner> {
        self.inner.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// O que o jogo mandou, se mudou.
    fn catch_up(&self, inner: &mut Inner) -> Result<()> {
        let shared = self.link.shared();
        let turn = shared.turn.load(Acquire);
        let size = [&shared.width, &shared.height].map(|v| v.load(Relaxed));
        // Escondida, a janela não tem tamanho: fica o que havia.
        let window = cover::size(theirs(shared));
        let fits = |w: &Work| {
            window.is_none()
                || w.mode
                    .is_none_or(|m| w.grown == Some(grown(m, size, window)))
        };
        let same = |w: &Work| w.turn == turn && w.mode == inner.mode && fits(w);
        if turn == 0 || inner.work.as_ref().is_some_and(same) {
            return Ok(());
        }
        if let Some(mut old) = inner.work.take() {
            mb_vr_d3d12::wait(&old.copied, old.copies, WAIT_MS);
            old.release(&self.link);
        }
        if inner.gpu.is_none() {
            let [low, high] = shared.adapter.each_ref().map(|v| v.load(Relaxed));
            inner.gpu = Some(Gpu::new(LUID {
                LowPart: low,
                HighPart: high as i32,
            })?);
        }
        if let Some(gpu) = &inner.gpu {
            // Repetir não faz mal.
            let there = (gpu.there.clone(), gpu.queue.clone());
            mb_latency::service::gpu(Some(mb_latency::Gpu::D3d12(there.0, there.1)));
        }
        if !inner.window.as_ref().is_some_and(Window::exists) {
            let ours = cover::open(theirs(shared))
                .map_err(|e| Error::new(windows::Win32::Foundation::E_FAIL, e))?;
            inner.window = Window::new(ours);
        }
        if let Some(gpu) = &inner.gpu {
            let (library, mode) = (&mut inner.library, inner.mode);
            shared.busy.store(1, Relaxed);
            let (see, refused) = See::new(
                &gpu.here,
                &gpu.context,
                library,
                &self.folders,
                size,
                window,
                mode,
            )?;
            if inner.middle == (true, false) {
                inner.middle.1 = true;
                // A primeira abertura leva mais de um segundo, e pararia a imagem no começo da cena. O erro, se houver, é de quem gera.
                let folders: Vec<_> = self.folders.iter().map(PathBuf::as_path).collect();
                let _ = Runtime::<D3d12>::start(&gpu.there, &folders, &std::env::temp_dir());
            }
            let steps = see.jitter(STEPS);
            for (to, from) in shared.jitter.iter().zip(&steps) {
                to[0].store(from[0].to_bits(), Relaxed);
                to[1].store(from[1].to_bits(), Relaxed);
            }
            shared.steps.store(steps.len() as u32, Relaxed);
            inner.refused = refused;
            let mut work = Work::new(gpu, turn, size, mode, see)?;
            work.grown = mode.map(|m| grown(m, size, window));
            inner.work = Some(work);
        }
        Ok(())
    }
}

/// A janela do jogo.
fn theirs(shared: &link::Shared) -> HWND {
    HWND(std::ptr::without_provenance_mut(
        shared.window.load(Relaxed) as usize,
    ))
}

/// O instante de [`link::now`] no relógio do Rust.
fn instant(at: u64) -> Instant {
    let now = Instant::now();
    let ago = Duration::from_secs_f64(link::ms(at, link::now()) / 1000.0);
    now.checked_sub(ago).unwrap_or(now)
}

impl Feed for Game {
    fn device(&self) -> Option<ID3D12Device> {
        Some(self.inner().gpu.as_ref()?.there.clone())
    }

    fn window(&self) -> Option<Window> {
        self.inner().window.clone()
    }

    fn set_want(&self, want: bool) {
        if !want {
            let old = self.inner().work.take();
            if let Some(mut old) = old {
                mb_vr_d3d12::wait(&old.copied, old.copies, WAIT_MS);
                old.release(&self.link);
            }
        }
    }

    fn prepare(&self) -> Result<()> {
        let mut inner = self.inner();
        if let Some(e) = inner.failed.take() {
            return Err(e);
        }
        self.catch_up(&mut inner)
    }

    fn take(&self) -> Option<Picture> {
        let mut guard = self.inner();
        let inner = &mut *guard;
        let (gpu, work) = (inner.gpu.as_ref()?, inner.work.as_mut()?);
        work.release(&self.link);
        if let Err(e) = work.bring(gpu, &self.link) {
            inner.failed = Some(e);
            return None;
        }
        let i = work.newest()?;
        work.reads += 1;
        let place = &mut work.places[i];
        place.state = State::Reading;
        place.read_until = work.reads;
        #[cfg(debug_assertions)]
        if let Some(proof) = &self.proof {
            // Com cena, o número pintado está na camada do HUD.
            let image = if place.scene.is_some() {
                &place.hud
            } else {
                &place.color
            };
            proof.check(&gpu.here, &gpu.context, &image.here, place.number);
            proof.photo(
                &gpu.here,
                &gpu.context,
                place.number,
                place.scene.as_ref().map(|(s, _)| s),
                [
                    &place.color.here,
                    &place.depth.here,
                    &place.motion.here,
                    &place.hud.here,
                    &work.see.given.texture,
                ],
            );
        }
        let color = Color {
            format: work.image.format,
            declared: None,
            hdr_output: false,
        };
        let mut left = Taken::from_elsewhere(
            place.color.there.clone(),
            work.image,
            color,
            (work.read.clone(), work.reads),
            work.turn as usize * PLACES + i,
        );
        left.at = place.at;
        if let Some((scene, old)) = &place.scene {
            left.shot = Some(see::shot(scene));
            left.before = (old.as_ref()).map(|(old, at)| (see::shot(old), *at));
            let area = [0, 0, work.from[0], work.from[1]];
            left.depth = Some(TakenDepth {
                texture: place.depth.there.clone(),
                format: DXGI_FORMAT_R32_FLOAT,
                near: scene.near,
                far: see::far(scene),
                reversed: false,
                area,
                hands: None,
                camera: Some(see::pose(scene)),
                motion: Some(TakenMotion {
                    texture: place.motion.there.clone(),
                    format: DXGI_FORMAT_R16G16_FLOAT,
                    area,
                    scale: [1.0, 1.0],
                }),
            });
            left.overlay = Some(Overlay {
                texture: place.hud.there.clone(),
                place: Spot::Image,
                wrist: None,
            });
        }
        Some(Picture { left, right: None })
    }

    fn give_back(&self, picture: Picture, used: bool) {
        let mut guard = self.inner();
        let Some(work) = guard.work.as_mut() else {
            return;
        };
        for t in picture.images() {
            if t.index() / PLACES != work.turn as usize {
                continue;
            }
            let place = &mut work.places[t.index() % PLACES];
            place.state = State::Free;
            if used {
                work.returned = work.returned.max(t.value);
            } else {
                place.read_until = 0;
            }
        }
    }

    fn untouched(&self, f: &mut dyn FnMut()) -> std::result::Result<(), String> {
        // Este programa é nosso: não há ganchos.
        f();
        Ok(())
    }
}
