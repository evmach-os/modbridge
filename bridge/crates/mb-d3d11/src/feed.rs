//! Entrega a imagem de um jogo em DirectX 11 à geração de quadros, que é em DirectX 12: as texturas são de memória da placa
//! compartilhada entre os dois, e nada passa pelo processador.
//!
//! ```text
//!  jogo desenha a cena ─► o HUD vai começar: copia a imagem limpa e a profundidade
//!                      ─► Present: junta tudo num lugar livre (entrega.hlsl) e avisa a placa ─► thread do monitor pega
//! ```

use std::sync::atomic::{AtomicBool, AtomicU32, Ordering::*};
use std::sync::{Mutex, MutexGuard, OnceLock, PoisonError};
use std::time::Instant;

use mb_vr::View;
use mb_vr::math::{Fov, Pose, Vec3};
use mb_vr_d3d12::Window;
use mb_vr_d3d12::capture::{Image, Picture, Taken, TakenDepth, TakenMotion};
use mb_vr_d3d12::color::Source as Color;
use mb_vr_d3d12::flat::Feed;
use mb_vr_d3d12::stereo::{Overlay, Place, Shot};
use windows::Win32::Foundation::{CloseHandle, E_NOINTERFACE, GENERIC_ALL};
use windows::Win32::Graphics::Direct3D::*;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::{IDXGIDevice, IDXGISwapChain};
use windows::core::{Error, Interface, Result};

use crate::present;
use crate::targets::{self, Bound};

const SHADER: &[u8] = include_bytes!("../shaders/entrega_cs.cso");
/// Uma sendo mostrada, uma pronta, uma a caminho e uma para o jogo.
const SLOTS: usize = 4;
const BODIES: usize = 16;
const WAIT_MS: u32 = 2000;
/// Um corpo que andou mais que isto num quadro (metros) mudou de lugar de uma vez: não há movimento a seguir.
const JUMP: f32 = 3.0;

/// Alguém que se mexe sozinho.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Body {
    /// O mesmo de um quadro para o outro.
    pub id: u64,
    pub pose: Pose,
    /// O meio e o raio da bola que o contém, em metros.
    pub middle: Vec3,
    pub radius: f32,
}

/// Como o jogo fez o quadro. Em metros, com os eixos do `mb_vr`: Y para cima e a frente em -Z.
#[derive(Clone, Debug, PartialEq)]
pub struct Scene {
    pub camera: Pose,
    pub fov: Fov,
    pub near: f32,
    pub far: Option<f32>,
    /// Perto = 1 e longe = 0.
    pub reversed: bool,
    /// Do mais perto ao mais longe.
    pub bodies: Vec<Body>,
}

/// Onde o jogo marca quem se mexe sozinho: alfa = 1.
#[derive(Clone, Copy, Debug)]
pub struct Marks {
    /// O passe desenha neste tanto de imagens ao mesmo tempo, e a marca está nesta.
    pub of: usize,
    pub index: usize,
}

/// O que só o jogo sabe.
pub struct Options {
    /// Perguntado na thread do jogo, uma vez por quadro, quando a cena começa a ser desenhada. `None` = no menu.
    pub scene: fn() -> Option<Scene>,
    pub marks: Option<Marks>,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Moved {
    place: [f32; 4],
    before: [[f32; 4]; 3],
}

/// O `Quadro` do shader.
#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Constants {
    lens: [f32; 2],
    metres: [f32; 2],
    before: [[f32; 4]; 3],
    size: [u32; 2],
    bodies: u32,
    parts: u32,
    body: [Moved; BODIES],
}

fn rows(p: Pose) -> [[f32; 4]; 3] {
    let [a, b, c] = [Vec3::RIGHT, Vec3::UP, -Vec3::FORWARD].map(|v| p.rotation.rotate(v));
    let at = p.position;
    [
        [a.x, b.x, c.x, at.x],
        [a.y, b.y, c.y, at.y],
        [a.z, b.z, c.z, at.z],
    ]
}

/// Profundidade -> 1/metros: `[0] * p + [1]`.
fn metres(s: &Scene) -> [f32; 2] {
    let (near, far) = (1.0 / s.near, s.far.map_or(0.0, |f| 1.0 / f));
    if s.reversed {
        [near - far, far]
    } else {
        [far - near, near]
    }
}

impl Constants {
    fn new(old: &Scene, new: &Scene, size: [u32; 2], parts: u32) -> Self {
        let back = old.camera.inverse();
        let mut c = Self {
            lens: [new.fov.right.tan(), new.fov.up.tan()],
            metres: metres(new),
            before: rows(back * new.camera),
            size,
            parts,
            ..Self::default()
        };
        for b in &new.bodies {
            let was = old.bodies.iter().find(|o| o.id == b.id);
            let Some(was) = was.filter(|o| o.middle.distance(b.middle) < JUMP) else {
                continue;
            };
            let Some(place) = c.body.get_mut(c.bodies as usize) else {
                break;
            };
            let at = new.camera.inverse().transform_point(b.middle);
            place.place = [at.x, at.y, at.z, b.radius];
            place.before = rows(back * (was.pose * b.pose.inverse()) * new.camera);
            c.bodies += 1;
        }
        c
    }
}

/// O formato com que um shader lê a textura.
fn readable(format: DXGI_FORMAT) -> DXGI_FORMAT {
    match format {
        DXGI_FORMAT_R32G8X24_TYPELESS | DXGI_FORMAT_D32_FLOAT_S8X24_UINT => {
            DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS
        }
        DXGI_FORMAT_R24G8_TYPELESS | DXGI_FORMAT_D24_UNORM_S8_UINT => {
            DXGI_FORMAT_R24_UNORM_X8_TYPELESS
        }
        DXGI_FORMAT_R32_TYPELESS | DXGI_FORMAT_D32_FLOAT => DXGI_FORMAT_R32_FLOAT,
        DXGI_FORMAT_R8G8B8A8_TYPELESS | DXGI_FORMAT_R8G8B8A8_UNORM_SRGB => {
            DXGI_FORMAT_R8G8B8A8_UNORM
        }
        DXGI_FORMAT_B8G8R8A8_TYPELESS | DXGI_FORMAT_B8G8R8A8_UNORM_SRGB => {
            DXGI_FORMAT_B8G8R8A8_UNORM
        }
        DXGI_FORMAT_R16G16B16A16_TYPELESS => DXGI_FORMAT_R16G16B16A16_FLOAT,
        other => other,
    }
}

/// O formato da cópia que aceita os dois jeitos de ler.
fn loose(format: DXGI_FORMAT) -> DXGI_FORMAT {
    match format {
        DXGI_FORMAT_D32_FLOAT_S8X24_UINT => DXGI_FORMAT_R32G8X24_TYPELESS,
        DXGI_FORMAT_D24_UNORM_S8_UINT => DXGI_FORMAT_R24G8_TYPELESS,
        DXGI_FORMAT_D32_FLOAT => DXGI_FORMAT_R32_TYPELESS,
        DXGI_FORMAT_R8G8B8A8_UNORM_SRGB | DXGI_FORMAT_R8G8B8A8_UNORM => {
            DXGI_FORMAT_R8G8B8A8_TYPELESS
        }
        DXGI_FORMAT_B8G8R8A8_UNORM_SRGB | DXGI_FORMAT_B8G8R8A8_UNORM => {
            DXGI_FORMAT_B8G8R8A8_TYPELESS
        }
        other => other,
    }
}

fn desc_of(texture: &ID3D11Texture2D) -> D3D11_TEXTURE2D_DESC {
    let mut desc = D3D11_TEXTURE2D_DESC::default();
    // SAFETY: textura viva; estrutura nossa.
    unsafe { texture.GetDesc(&mut desc) };
    desc
}

fn made<T>(value: Option<T>) -> Result<T> {
    value.ok_or_else(Error::empty)
}

/// Uma cópia nossa de uma imagem do jogo, que um shader pode ler.
struct Copy {
    texture: ID3D11Texture2D,
    view: ID3D11ShaderResourceView,
    size: (u32, u32),
    format: DXGI_FORMAT,
}

impl Copy {
    /// `None` = com amostras múltiplas, que não sabemos ler.
    fn like(device: &ID3D11Device, from: &D3D11_TEXTURE2D_DESC) -> Result<Option<Self>> {
        if from.SampleDesc.Count != 1 {
            return Ok(None);
        }
        let desc = D3D11_TEXTURE2D_DESC {
            Format: loose(from.Format),
            MipLevels: 1,
            ArraySize: 1,
            Usage: D3D11_USAGE_DEFAULT,
            BindFlags: D3D11_BIND_SHADER_RESOURCE.0 as u32,
            CPUAccessFlags: 0,
            MiscFlags: 0,
            ..*from
        };
        let how = D3D11_SHADER_RESOURCE_VIEW_DESC {
            Format: readable(from.Format),
            ViewDimension: D3D11_SRV_DIMENSION_TEXTURE2D,
            Anonymous: D3D11_SHADER_RESOURCE_VIEW_DESC_0 {
                Texture2D: D3D11_TEX2D_SRV {
                    MostDetailedMip: 0,
                    MipLevels: 1,
                },
            },
        };
        let (mut texture, mut view) = (None, None);
        // SAFETY: device vivo; estruturas completas.
        unsafe {
            device.CreateTexture2D(&desc, None, Some(&mut texture))?;
            let texture: ID3D11Texture2D = made(texture)?;
            device.CreateShaderResourceView(&texture, Some(&how), Some(&mut view))?;
            Ok(Some(Self {
                texture,
                view: made(view)?,
                size: (from.Width, from.Height),
                format: from.Format,
            }))
        }
    }

    fn take(
        to: &mut Option<Self>,
        context: &ID3D11DeviceContext,
        from: &ID3D11Texture2D,
    ) -> Result<bool> {
        let desc = desc_of(from);
        let same = |c: &Self| c.size == (desc.Width, desc.Height) && c.format == desc.Format;
        if !to.as_ref().is_some_and(same) {
            // SAFETY: textura viva.
            let device = unsafe { from.GetDevice() }?;
            *to = Self::like(&device, &desc)?;
        }
        let Some(c) = to else { return Ok(false) };
        // SAFETY: objetos do mesmo device; a primeira subimagem das duas tem o mesmo tamanho.
        unsafe { context.CopySubresourceRegion(&c.texture, 0, 0, 0, 0, from, 0, None) };
        Ok(true)
    }
}

/// O quadro que o jogo está fazendo.
#[derive(Default)]
struct Making {
    scene: Option<Scene>,
    marks: Option<ID3D11Texture2D>,
    /// A imagem que já apareceu sem profundidade: o pós-processo terminou nela.
    bare: usize,
    /// A imagem limpa e a profundidade já foram copiadas.
    clean: bool,
}

/// As nossas cópias, no device do jogo.
#[derive(Default)]
struct Copies {
    clean: Option<Copy>,
    depth: Option<Copy>,
    marks: Option<Copy>,
    shown: Option<Copy>,
}

struct Shared {
    here: ID3D11Texture2D,
    there: ID3D12Resource,
}

struct Slot {
    color: Shared,
    depth: Shared,
    motion: Shared,
    hud: Shared,
    /// Profundidade, movimento e HUD.
    outputs: [Option<ID3D11UnorderedAccessView>; 3],
    state: State,
    /// Livre de verdade quando a fence `read` chegar aqui.
    read_until: u64,
    about: Option<About>,
}

#[derive(Clone, Copy, PartialEq)]
enum State {
    Free,
    Copied(u64),
    Reading,
}

/// Como foi feita a imagem de um lugar.
#[derive(Clone)]
struct About {
    at: Instant,
    before: Option<(Scene, Instant)>,
    scene: Option<Scene>,
    has_hud: bool,
}

/// O que depende do device e do tamanho da imagem.
struct Work {
    image: Image,
    game: ID3D11Device,
    context: ID3D11DeviceContext4,
    /// Guarda o que o jogo deixou ligado enquanto usamos o contexto.
    ours: ID3DDeviceContextState,
    shader: ID3D11ComputeShader,
    constants: ID3D11Buffer,
    device: ID3D12Device,
    slots: Vec<Slot>,
    copied: ID3D12Fence,
    signal: ID3D11Fence,
    copies: u64,
    read: ID3D12Fence,
    reads: u64,
    /// A última leitura que já foi mandada à placa.
    returned: u64,
    /// Separa os lugares destes dos de um tamanho anterior.
    turn: usize,
}

#[derive(Default)]
struct Inner {
    game: Option<ID3D11Device>,
    window: Option<Window>,
    image: Option<Image>,
    work: Option<Work>,
    turn: usize,
    making: Making,
    copies: Copies,
    last: Option<(Scene, Instant)>,
    /// O que deu errado na thread do jogo.
    failed: Option<Error>,
}

// SAFETY: os objetos do D3D11 e do D3D12 são livres entre threads; o contexto principal só é usado na thread que apresenta.
unsafe impl Send for Inner {}

static INNER: Mutex<Option<Inner>> = Mutex::new(None);
static OPTIONS: OnceLock<Options> = OnceLock::new();
static WANT: AtomicBool = AtomicBool::new(false);
/// Quadros entregues e quadros sem lugar livre, desde a última pergunta.
static GIVEN: [AtomicU32; 2] = [const { AtomicU32::new(0) }; 2];

fn inner() -> MutexGuard<'static, Option<Inner>> {
    INNER.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Uma textura que os dois lados enxergam. `write` = um shader do jogo escreve nela.
fn shared(here: &ID3D11Device1, there: &ID3D12Device, image: Image, write: bool) -> Result<Shared> {
    // O D3D11 só abre as que também servem de alvo de desenho.
    let mut flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
    if write {
        flags |= D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
    }
    let desc = D3D12_RESOURCE_DESC {
        Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
        Width: image.width.into(),
        Height: image.height,
        DepthOrArraySize: 1,
        MipLevels: 1,
        Format: image.format,
        SampleDesc: DXGI_SAMPLE_DESC {
            Count: 1,
            Quality: 0,
        },
        Flags: flags | D3D12_RESOURCE_FLAG_ALLOW_SIMULTANEOUS_ACCESS,
        ..Default::default()
    };
    let heap = D3D12_HEAP_PROPERTIES {
        Type: D3D12_HEAP_TYPE_DEFAULT,
        ..Default::default()
    };
    // SAFETY: devices vivos na mesma placa; o identificador é fechado aqui, e as texturas continuam.
    unsafe {
        let mut texture: Option<ID3D12Resource> = None;
        there.CreateCommittedResource(
            &heap,
            D3D12_HEAP_FLAG_SHARED,
            &desc,
            D3D12_RESOURCE_STATE_COMMON,
            None,
            &mut texture,
        )?;
        let texture = made(texture)?;
        let handle = there.CreateSharedHandle(&texture, None, GENERIC_ALL.0, None)?;
        let opened = here.OpenSharedResource1(handle);
        let _ = CloseHandle(handle);
        Ok(Shared {
            here: opened?,
            there: texture,
        })
    }
}

impl Work {
    fn new(game: &ID3D11Device, image: Image, turn: usize) -> Result<Self> {
        // SAFETY: devices e estruturas vivos durante as chamadas; o shader é o deste crate.
        unsafe {
            let adapter = game.cast::<IDXGIDevice>()?.GetAdapter()?;
            let mut device: Option<ID3D12Device> = None;
            D3D12CreateDevice(&adapter, D3D_FEATURE_LEVEL_12_0, &mut device)?;
            let device = made(device)?;
            let (game1, game5): (ID3D11Device1, ID3D11Device5) = (game.cast()?, game.cast()?);

            let copied: ID3D12Fence = device.CreateFence(0, D3D12_FENCE_FLAG_SHARED)?;
            let handle = device.CreateSharedHandle(&copied, None, GENERIC_ALL.0, None)?;
            let mut signal: Option<ID3D11Fence> = None;
            let opened = game5.OpenSharedFence(handle, &mut signal);
            let _ = CloseHandle(handle);
            opened?;

            let mut ours = None;
            if game.GetCreationFlags() & D3D11_CREATE_DEVICE_SINGLETHREADED.0 != 0 {
                // O jogo prometeu usar o device numa thread só: não dá para preparar nada fora dela.
                return Err(Error::new(E_NOINTERFACE, "o jogo só aceita uma thread"));
            }
            game1.CreateDeviceContextState(
                0,
                &[D3D_FEATURE_LEVEL_11_0],
                D3D11_SDK_VERSION,
                &ID3D11Device::IID,
                None,
                Some(&mut ours),
            )?;

            let mut shader = None;
            game.CreateComputeShader(SHADER, None, Some(&mut shader))?;
            let mut constants = None;
            game.CreateBuffer(
                &D3D11_BUFFER_DESC {
                    ByteWidth: size_of::<Constants>() as u32,
                    Usage: D3D11_USAGE_DEFAULT,
                    BindFlags: D3D11_BIND_CONSTANT_BUFFER.0 as u32,
                    ..Default::default()
                },
                None,
                Some(&mut constants),
            )?;

            let slot = || -> Result<Slot> {
                let one = |format, write| shared(&game1, &device, Image { format, ..image }, write);
                let depth = one(DXGI_FORMAT_R32_FLOAT, true)?;
                let motion = one(DXGI_FORMAT_R16G16_FLOAT, true)?;
                let hud = one(DXGI_FORMAT_R8G8B8A8_TYPELESS, true)?;
                let write = |s: &Shared, format| {
                    let how = D3D11_UNORDERED_ACCESS_VIEW_DESC {
                        Format: format,
                        ViewDimension: D3D11_UAV_DIMENSION_TEXTURE2D,
                        ..Default::default()
                    };
                    let mut view = None;
                    game.CreateUnorderedAccessView(&s.here, Some(&how), Some(&mut view))
                        .map(|()| view)
                };
                Ok(Slot {
                    color: one(image.format, false)?,
                    outputs: [
                        write(&depth, DXGI_FORMAT_R32_FLOAT)?,
                        write(&motion, DXGI_FORMAT_R16G16_FLOAT)?,
                        write(&hud, DXGI_FORMAT_R8G8B8A8_UNORM)?,
                    ],
                    depth,
                    motion,
                    hud,
                    state: State::Free,
                    read_until: 0,
                    about: None,
                })
            };
            let slots = (0..SLOTS).map(|_| slot()).collect::<Result<_>>()?;
            Ok(Self {
                image,
                game: game.clone(),
                context: game.GetImmediateContext()?.cast()?,
                ours: made(ours)?,
                shader: made(shader)?,
                constants: made(constants)?,
                read: device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?,
                device,
                slots,
                copied,
                signal: made(signal)?,
                copies: 0,
                reads: 0,
                returned: 0,
                turn,
            })
        }
    }

    fn free(&self) -> Option<usize> {
        // SAFETY: fence viva.
        let read = unsafe { self.read.GetCompletedValue() };
        self.slots
            .iter()
            .position(|s| s.state == State::Free && s.read_until <= read)
    }

    /// Junta o quadro no lugar `i` e manda à placa.
    fn give(
        &mut self,
        i: usize,
        copies: &mut Copies,
        making: &Making,
        about: About,
        back: &ID3D11Texture2D,
    ) -> Result<()> {
        let slot = &mut self.slots[i];
        let context = &self.context;
        let has = |c: &Option<Copy>| {
            let size = (self.image.width, self.image.height);
            c.as_ref().is_some_and(|c| c.size == size)
        };
        let clean = making.clean && has(&copies.clean) && has(&copies.depth);
        // SAFETY: objetos do device do jogo, na thread que usa o contexto principal; o que ele tinha ligado volta no fim.
        unsafe {
            if let (true, Some(scene)) = (clean, &about.scene) {
                let marks = match &making.marks {
                    Some(m) => Copy::take(&mut copies.marks, context, m)? && has(&copies.marks),
                    None => false,
                };
                Copy::take(&mut copies.shown, context, back)?;
                let old = about.before.as_ref().map_or(scene, |(s, _)| s);
                let size = [self.image.width, self.image.height];
                let c = Constants::new(old, scene, size, u32::from(marks) | 2);
                context.UpdateSubresource(&self.constants, 0, None, (&raw const c).cast(), 0, 0);
                let mut theirs = None;
                context.SwapDeviceContextState(&self.ours, Some(&mut theirs));
                let view = |c: &Option<Copy>| c.as_ref().map(|c| c.view.clone());
                let inputs = [
                    view(&copies.depth),
                    view(&copies.marks).filter(|_| marks),
                    view(&copies.shown),
                    view(&copies.clean),
                ];
                context.CSSetShader(&self.shader, None);
                context.CSSetConstantBuffers(0, Some(&[Some(self.constants.clone())]));
                context.CSSetShaderResources(0, Some(&inputs));
                context.CSSetUnorderedAccessViews(0, 3, Some(slot.outputs.as_ptr()), None);
                context.Dispatch(size[0].div_ceil(8), size[1].div_ceil(8), 1);
                context.ClearState();
                if let Some(t) = &theirs {
                    context.SwapDeviceContextState(t, None);
                }
            }
            let color = match &copies.clean {
                Some(c) if clean && about.scene.is_some() => &c.texture,
                _ => back,
            };
            context.CopySubresourceRegion(&slot.color.here, 0, 0, 0, 0, color, 0, None);
            self.copies += 1;
            context.Signal(&self.signal, self.copies)?;
            context.Flush();
        }
        slot.about = Some(About {
            has_hud: clean && about.scene.is_some(),
            scene: about.scene.filter(|_| clean),
            ..about
        });
        slot.state = State::Copied(self.copies);
        Ok(())
    }

    /// A pronta mais nova. As mais velhas ficam livres.
    fn newest(&mut self) -> Option<usize> {
        // SAFETY: fence viva.
        let done = unsafe { self.copied.GetCompletedValue() };
        let ready = |s: &Slot| match s.state {
            State::Copied(v) if v <= done => Some(v),
            _ => None,
        };
        let (best, _) = (self.slots.iter().enumerate())
            .filter_map(|(i, s)| Some((i, ready(s)?)))
            .max_by_key(|(_, v)| *v)?;
        for (i, s) in self.slots.iter_mut().enumerate() {
            if i != best && ready(s).is_some() {
                s.state = State::Free;
            }
        }
        Some(best)
    }
}

impl Drop for Work {
    fn drop(&mut self) {
        // Soltar uma textura com a placa ainda usando, de qualquer um dos lados, derruba o jogo.
        let copied = mb_vr_d3d12::wait(&self.copied, self.copies, WAIT_MS);
        if !copied || !mb_vr_d3d12::wait(&self.read, self.returned, WAIT_MS) {
            std::mem::forget(std::mem::take(&mut self.slots));
        }
    }
}

fn shot(s: &Scene) -> Shot {
    let view = View {
        pose: s.camera,
        fov: s.fov,
    };
    Shot::Same { views: [view; 2] }
}

/// O jogo trocou de imagem de desenho.
fn on_targets(bound: &Bound) {
    if !WANT.load(Relaxed) {
        return;
    }
    let Some(options) = OPTIONS.get() else { return };
    let count = bound.count();
    let gbuffer = options.marks.filter(|m| m.of == count);
    if count != 1 && gbuffer.is_none() {
        return;
    }
    let mut guard = inner();
    let Some(inner) = guard.as_mut() else { return };
    let Some(image) = inner.image else { return };
    let making = &mut inner.making;
    if let Some(m) = gbuffer {
        if making.scene.is_none() {
            making.scene = (options.scene)();
            making.marks = bound.target(m.index);
        }
        return;
    }
    if making.clean {
        return;
    }
    let Some(target) = bound.target(0) else {
        return;
    };
    let desc = desc_of(&target);
    let whole = (desc.Width, desc.Height) == (image.width, image.height)
        && readable(desc.Format) == readable(image.format);
    if !whole {
        return;
    }
    let id = target.as_raw() as usize;
    let Some(depth) = bound.depth() else {
        making.bare = id;
        return;
    };
    // SAFETY: contexto vivo. As listas montadas para depois não estão na ordem do quadro.
    if making.bare != id || unsafe { bound.context.GetType() } != D3D11_DEVICE_CONTEXT_IMMEDIATE {
        return;
    }
    // O pós-processo terminou nela e a profundidade voltou: daqui em diante é o HUD.
    let copies = &mut inner.copies;
    let done = Copy::take(&mut copies.clean, bound.context, &target)
        .and_then(|a| Ok(a && Copy::take(&mut copies.depth, bound.context, &depth)?));
    match done {
        Ok(done) => making.clean = done,
        Err(e) => inner.failed = Some(e),
    }
}

/// Antes de cada `Present` do jogo.
fn on_present(swapchain: &IDXGISwapChain) {
    let mut guard = inner();
    let Some(inner) = guard.as_mut() else { return };
    // SAFETY: a swapchain é a do jogo, viva durante a chamada. Uma em DirectX 12, como a nossa, não tem um device destes.
    let Ok(device) = (unsafe { swapchain.GetDevice::<ID3D11Device>() }) else {
        return;
    };
    if inner.game.as_ref() != Some(&device) {
        mb_latency::service::gpu(Some(mb_latency::Gpu::D3d11(device.clone())));
        *inner = Inner {
            turn: inner.turn + 1,
            game: Some(device),
            ..Inner::default()
        };
    }
    let making = std::mem::take(&mut inner.making);
    if !WANT.load(Relaxed) {
        inner.last = None;
        return;
    }
    // SAFETY: idem.
    let Ok(back) = (unsafe { swapchain.GetBuffer::<ID3D11Texture2D>(0) }) else {
        return;
    };
    let desc = desc_of(&back);
    let image = Image {
        width: desc.Width,
        height: desc.Height,
        format: readable(desc.Format),
    };
    if inner.image.replace(image) != Some(image) || inner.window.is_none() {
        // SAFETY: idem.
        let desc = unsafe { swapchain.GetDesc() };
        inner.window = desc.ok().and_then(|d| Window::new(d.OutputWindow));
    }
    let now = Instant::now();
    let before = inner.last.take();
    inner.last = making
        .scene
        .clone()
        .filter(|_| making.clean)
        .map(|s| (s, now));
    let Some(work) = inner.work.as_mut().filter(|w| w.image == image) else {
        return;
    };
    let Some(i) = work.free() else {
        GIVEN[1].fetch_add(1, Relaxed);
        return;
    };
    let about = About {
        at: now,
        before,
        scene: making.scene.clone(),
        has_hud: false,
    };
    match work.give(i, &mut inner.copies, &making, about, &back) {
        Ok(()) => drop(GIVEN[0].fetch_add(1, Relaxed)),
        Err(e) => inner.failed = Some(e),
    }
}

/// Passa a acompanhar o jogo, até o processo acabar. Não chame da thread de desenho do jogo.
pub fn start(options: Options) -> std::result::Result<Game, String> {
    (OPTIONS.set(options)).map_err(|_| "a imagem do jogo já está sendo entregue".to_string())?;
    *inner() = Some(Inner::default());
    present::watch(Box::new(on_present))?;
    targets::listen(targets::FEED, on_targets)?;
    Ok(Game)
}

/// Quadros entregues e perdidos desde a última pergunta.
pub fn given() -> [u32; 2] {
    GIVEN.each_ref().map(|n| n.swap(0, Relaxed))
}

/// As imagens do jogo, para a geração.
pub struct Game;

impl Feed for Game {
    fn device(&self) -> Option<ID3D12Device> {
        Some(inner().as_ref()?.work.as_ref()?.device.clone())
    }

    fn window(&self) -> Option<Window> {
        inner().as_ref()?.window.clone()
    }

    fn set_want(&self, want: bool) {
        WANT.store(want, Relaxed);
        if !want {
            let old = inner().as_mut().and_then(|inner| {
                inner.copies = Copies::default();
                inner.work.take()
            });
            // Fora da trava: espera a placa.
            drop(old);
        }
    }

    fn prepare(&self) -> Result<()> {
        let (game, image, turn, old) = {
            let mut guard = inner();
            let Some(inner) = guard.as_mut() else {
                return Ok(());
            };
            if let Some(e) = inner.failed.take() {
                return Err(e);
            }
            let (Some(game), Some(image)) = (inner.game.clone(), inner.image) else {
                return Ok(());
            };
            if (inner.work.as_ref()).is_some_and(|w| w.image == image && w.game == game) {
                return Ok(());
            }
            inner.turn += 1;
            (game, image, inner.turn, inner.work.take())
        };
        drop(old);
        // Fora da trava: leva décimos de segundo, e o jogo não pode esperar.
        let work = Work::new(&game, image, turn)?;
        if let Some(inner) = inner().as_mut().filter(|i| i.turn == turn) {
            inner.work = Some(work);
        }
        Ok(())
    }

    fn take(&self) -> Option<Picture> {
        let mut guard = inner();
        let work = guard.as_mut()?.work.as_mut()?;
        let i = work.newest()?;
        work.reads += 1;
        let slot = &mut work.slots[i];
        slot.state = State::Reading;
        let about = slot.about.take()?;
        let color = Color {
            format: work.image.format,
            declared: None,
            hdr_output: false,
        };
        let mut left = Taken::from_elsewhere(
            slot.color.there.clone(),
            work.image,
            color,
            (work.read.clone(), work.reads),
            work.turn * SLOTS + i,
        );
        slot.read_until = work.reads;
        left.at = about.at;
        left.before = about.before.map(|(s, at)| (shot(&s), at));
        let whole = [0, 0, work.image.width, work.image.height];
        if let Some(s) = &about.scene {
            left.shot = Some(shot(s));
            left.depth = Some(TakenDepth {
                texture: slot.depth.there.clone(),
                format: DXGI_FORMAT_R32_FLOAT,
                near: s.near,
                far: s.far,
                reversed: s.reversed,
                area: whole,
                hands: None,
                camera: Some(s.camera),
                motion: Some(TakenMotion {
                    texture: slot.motion.there.clone(),
                    format: DXGI_FORMAT_R16G16_FLOAT,
                    area: whole,
                    scale: [1.0, 1.0],
                }),
            });
        }
        left.overlay = about.has_hud.then(|| Overlay {
            texture: slot.hud.there.clone(),
            place: Place::Image,
            wrist: None,
        });
        Some(Picture { left, right: None })
    }

    fn give_back(&self, picture: Picture, used: bool) {
        let mut guard = inner();
        let Some(work) = guard.as_mut().and_then(|i| i.work.as_mut()) else {
            return;
        };
        for t in picture.images() {
            if t.index() / SLOTS != work.turn {
                continue;
            }
            let slot = &mut work.slots[t.index() % SLOTS];
            slot.state = State::Free;
            if used {
                work.returned = work.returned.max(t.value);
            } else {
                slot.read_until = 0;
            }
        }
    }

    fn untouched(&self, f: &mut dyn FnMut()) -> std::result::Result<(), String> {
        // Os nossos ganchos não estão na tabela que ela olha.
        f();
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use mb_vr::math::Quat;

    use super::*;

    fn scene(x: f32, body: f32) -> Scene {
        Scene {
            camera: Pose::new(Vec3::new(x, 0.0, 0.0), Quat::IDENTITY),
            fov: Fov {
                left: -0.7,
                right: 0.7,
                up: 0.4,
                down: -0.4,
            },
            near: 0.1,
            far: Some(1000.0),
            reversed: false,
            bodies: vec![Body {
                id: 7,
                pose: Pose::new(Vec3::new(body, 0.0, -5.0), Quat::IDENTITY),
                middle: Vec3::new(body, 1.0, -5.0),
                radius: 1.5,
            }],
        }
    }

    fn through(m: [[f32; 4]; 3], [x, y, z]: [f32; 3]) -> [f32; 3] {
        m.map(|r| r[0] * x + r[1] * y + r[2] * z + r[3])
    }

    fn near(a: [f32; 3], b: [f32; 3]) {
        assert!(
            a.iter().zip(b).all(|(a, b)| (a - b).abs() < 1e-4),
            "{a:?} {b:?}"
        );
    }

    #[test]
    fn a_body_that_walks_with_the_camera_does_not_move_on_screen() {
        let c = Constants::new(&scene(1.0, 1.0), &scene(1.5, 1.5), [16, 9], 3);
        // O mundo parado veio de meio metro para a direita; o corpo, do mesmo lugar.
        near(through(c.before, [0.0, 0.0, -5.0]), [0.5, 0.0, -5.0]);
        assert_eq!(c.bodies, 1);
        near(
            through(c.body[0].before, [0.0, 0.0, -5.0]),
            [0.0, 0.0, -5.0],
        );
        assert_eq!(c.body[0].place, [0.0, 1.0, -5.0, 1.5]);
        // Um salto não é movimento.
        assert_eq!(
            Constants::new(&scene(0.0, 0.0), &scene(0.0, 9.0), [16, 9], 3).bodies,
            0
        );
        // O tamanho que o shader espera.
        assert_eq!(size_of::<Constants>(), 80 + 64 * BODIES);
    }

    #[test]
    fn the_depth_goes_back_to_metres() {
        let mut s = scene(0.0, 0.0);
        let at = |s: &Scene, p: f32| 1.0 / (metres(s)[0] * p + metres(s)[1]);
        assert!((at(&s, 0.0) - 0.1).abs() < 1e-5 && (at(&s, 1.0) - 1000.0).abs() < 1.0);
        s.reversed = true;
        assert!((at(&s, 1.0) - 0.1).abs() < 1e-5 && (at(&s, 0.0) - 1000.0).abs() < 1.0);
    }

    /// Precisa de uma placa de verdade: `cargo test -p mb-d3d11 -- --ignored`.
    #[test]
    #[ignore = "precisa da placa de vídeo"]
    fn the_hud_and_the_motion_come_out_of_the_frame() {
        use windows::Win32::Foundation::HMODULE;

        let size = Image {
            width: 64,
            height: 32,
            format: DXGI_FORMAT_R8G8B8A8_UNORM,
        };
        // SAFETY: objetos vivos, nesta thread.
        unsafe {
            let (mut device, mut context) = (None, None);
            D3D11CreateDevice(
                None,
                D3D_DRIVER_TYPE_HARDWARE,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_FLAG(0),
                None,
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                Some(&mut context),
            )
            .unwrap();
            let (device, context): (ID3D11Device, ID3D11DeviceContext) =
                (device.unwrap(), context.unwrap());
            let texture = |format, bind: D3D11_BIND_FLAG| {
                let desc = D3D11_TEXTURE2D_DESC {
                    Width: size.width,
                    Height: size.height,
                    MipLevels: 1,
                    ArraySize: 1,
                    Format: format,
                    SampleDesc: DXGI_SAMPLE_DESC {
                        Count: 1,
                        Quality: 0,
                    },
                    BindFlags: bind.0 as u32,
                    ..Default::default()
                };
                let mut t = None;
                device.CreateTexture2D(&desc, None, Some(&mut t)).unwrap();
                t.unwrap()
            };
            let paint =
                |t: &ID3D11Texture2D, color, rect: Option<windows::Win32::Foundation::RECT>| {
                    let mut view = None;
                    device
                        .CreateRenderTargetView(t, None, Some(&mut view))
                        .unwrap();
                    let context: ID3D11DeviceContext1 = context.cast().unwrap();
                    context.ClearView(
                        view.as_ref().unwrap(),
                        &color,
                        rect.as_ref().map(std::slice::from_ref),
                    );
                };
            let clean = texture(size.format, D3D11_BIND_RENDER_TARGET);
            paint(&clean, [0.2, 0.4, 0.6, 1.0], None);
            let back = texture(size.format, D3D11_BIND_RENDER_TARGET);
            paint(&back, [0.2, 0.4, 0.6, 1.0], None);
            let corner = windows::Win32::Foundation::RECT {
                right: 8,
                bottom: 8,
                ..Default::default()
            };
            paint(&back, [1.0, 0.0, 0.0, 1.0], Some(corner));
            let depth = texture(DXGI_FORMAT_R32G8X24_TYPELESS, D3D11_BIND_DEPTH_STENCIL);
            let how = D3D11_DEPTH_STENCIL_VIEW_DESC {
                Format: DXGI_FORMAT_D32_FLOAT_S8X24_UINT,
                ViewDimension: D3D11_DSV_DIMENSION_TEXTURE2D,
                ..Default::default()
            };
            let mut view = None;
            device
                .CreateDepthStencilView(&depth, Some(&how), Some(&mut view))
                .unwrap();
            // A cinco metros, com a lente de `scene`.
            let (new, old) = (scene(1.0, 100.0), scene(0.5, 100.0));
            let [a, b] = metres(&new);
            let clear = D3D11_CLEAR_DEPTH.0;
            context.ClearDepthStencilView(view.as_ref().unwrap(), clear, (0.2 - b) / a, 0);

            let mut work = Work::new(&device, size, 1).unwrap();
            let mut copies = Copies::default();
            assert!(Copy::take(&mut copies.clean, &context, &clean).unwrap());
            assert!(Copy::take(&mut copies.depth, &context, &depth).unwrap());
            let making = Making {
                clean: true,
                ..Making::default()
            };
            let now = Instant::now();
            let about = About {
                at: now,
                before: Some((old, now)),
                scene: Some(new),
                has_hud: false,
            };
            context.OMSetRenderTargets(None, view.as_ref());
            work.give(0, &mut copies, &making, about, &back).unwrap();
            // O que o jogo tinha ligado continua ligado.
            let mut still = None;
            context.OMGetRenderTargets(None, Some(&mut still));
            assert_eq!(still, view);

            let slot = &work.slots[0];
            assert!(slot.about.as_ref().unwrap().has_hud);
            let at = |s: &Shared, x: usize, y: usize| {
                let r = crate::picture::raw(&s.here).unwrap();
                let i = y * r.pitch as usize + x * 4;
                <[u8; 4]>::try_from(&r.bytes[i..i + 4]).unwrap()
            };
            assert_eq!(at(&slot.hud, 4, 4), [255, 0, 0, 255]);
            assert_eq!(at(&slot.hud, 40, 20), [0; 4]);
            assert_eq!(at(&slot.color, 4, 4), [51, 102, 153, 255]);
            let motion = at(&slot.motion, 32, 16);
            let half = u16::from_le_bytes([motion[0], motion[1]]);
            // Andar meio metro para a direita: o ponto estava mais à direita na imagem anterior.
            let want = 0.5 / 5.0 / 0.7f32.tan() / 2.0;
            let got = (1.0 + f32::from(half & 1023) / 1024.0)
                * 2f32.powi(i32::from(half >> 10 & 31) - 15);
            assert!((got - want).abs() < 1e-3, "{got} {want}");
        }
    }
}
