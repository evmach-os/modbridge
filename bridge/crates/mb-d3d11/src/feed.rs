//! Entrega a imagem de um jogo em DirectX 11 à geração de quadros, que é em DirectX 12: as texturas são de memória da placa
//! compartilhada entre os dois, e nada passa pelo processador.
//!
//! ```text
//!  jogo desenha a cena ─► o HUD vai começar: copia a imagem limpa e a profundidade
//!                      ─► Present: junta tudo num lugar livre (entrega.hlsl) e avisa a placa ─► thread do monitor pega
//! ```

use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, Ordering::*};
use std::sync::{Mutex, MutexGuard, OnceLock, PoisonError};
use std::time::Instant;

use mb_dlss::Mode;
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

use crate::grow::{Grow, Paper, Small};
use crate::notice::{Board, Head};
use crate::targets::{self, Answer, Bound};
use crate::{present, views};

const SHADERS: [&[u8]; 4] = [
    include_bytes!("../shaders/visto_cs.cso"),
    include_bytes!("../shaders/camada_cs.cso"),
    include_bytes!("../shaders/estica_cs.cso"),
    include_bytes!("../shaders/sobra_cs.cso"),
];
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
    /// Com o headset: de que olhos este quadro foi feito, no espaço da cabeça. Sem isto, a imagem aparece numa tela.
    pub shot: Option<Shot>,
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
    /// Do meio de um corpo até logo acima da cabeça, em metros.
    pub head: f32,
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
pub(crate) fn readable(format: DXGI_FORMAT) -> DXGI_FORMAT {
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

/// O formato que aceita mais de um jeito de ler e de escrever.
pub(crate) fn loose(format: DXGI_FORMAT) -> DXGI_FORMAT {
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

pub(crate) fn made<T>(value: Option<T>) -> Result<T> {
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
            Format: if from.BindFlags & D3D11_BIND_DEPTH_STENCIL.0 as u32 != 0 {
                loose(from.Format)
            } else {
                readable(from.Format)
            },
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
    /// A profundidade comum já diz quem é personagem.
    marked: bool,
    /// A imagem que já apareceu sem profundidade: o pós-processo terminou nela.
    bare: usize,
    /// A imagem limpa e a profundidade já foram copiadas.
    clean: bool,
    /// A profundidade comum e o movimento estão prontos.
    seen: bool,
    /// O DLSS já ampliou a imagem limpa.
    grown: bool,
    /// Uma lista montada à parte desenha na imagem inteira: o jogo a roda depois da nossa cópia e antes do HUD. É onde fica a suavização
    /// de bordas do Dark Souls III.
    late: bool,
    /// O HUD está indo para a nossa imagem grande.
    redirected: bool,
    /// Onde o jogo pensa que o desenha.
    hud: Option<ID3D11Texture2D>,
    jitter: [f32; 2],
}

/// As nossas cópias, no device do jogo.
#[derive(Default)]
struct Copies {
    clean: Option<Copy>,
    depth: Option<Copy>,
    marks: Option<Copy>,
    shown: Option<Copy>,
    hud: Option<Copy>,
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
    /// Para escrever em `hud`.
    layer: Option<ID3D11UnorderedAccessView>,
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
    marked: bool,
    has_hud: bool,
}

/// O que depende do device e do tamanho da imagem.
struct Work {
    /// Como o jogo desenha.
    image: Image,
    /// Como é mostrada.
    shown: Image,
    grow: Option<Grow>,
    /// O que foi pedido, mesmo que o DLSS não abra.
    wish: Wish,
    /// A profundidade comum e o movimento do quadro que o jogo está fazendo.
    depth: Paper,
    motion: Paper,
    stretched: Paper,
    game: ID3D11Device,
    context: ID3D11DeviceContext4,
    /// Guarda o que o jogo deixou ligado enquanto usamos o contexto.
    ours: ID3DDeviceContextState,
    shaders: Vec<ID3D11ComputeShader>,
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
    /// Já não serve, e espera a thread do jogo para ser solto.
    old: Vec<Grow>,
    turn: usize,
    making: Making,
    copies: Copies,
    last: Option<(Scene, Instant)>,
    frames: u64,
    jitter: [f32; 2],
    /// Os avisos, na imagem do jogo e na ampliada.
    boards: [Board; 2],
    /// O que deu errado na thread do jogo.
    failed: Option<Error>,
}

impl Inner {
    /// O que resta pode ser solto em qualquer thread.
    fn retire(&mut self) -> Option<Work> {
        let mut work = self.work.take()?;
        self.old.extend(work.grow.take());
        Some(work)
    }
}

// SAFETY: os objetos do D3D11 e do D3D12 são livres entre threads; o contexto principal só é usado na thread que apresenta.
unsafe impl Send for Inner {}

static INNER: Mutex<Option<Inner>> = Mutex::new(None);
static OPTIONS: OnceLock<Options> = OnceLock::new();
static WANT: AtomicBool = AtomicBool::new(false);
static UPSCALE: Mutex<Option<Mode>> = Mutex::new(None);
/// Por que o DLSS pedido não está em uso, para o log.
static REFUSED: Mutex<Option<String>> = Mutex::new(None);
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
    fn new(game: &ID3D11Device, image: Image, turn: usize, wish: Wish) -> Result<Self> {
        let open = |m| Grow::new(game, image, m, wish.screen).map_err(refuse).ok();
        let grow = wish.mode.and_then(open);
        let small = [image.width, image.height];
        let [width, height] = grow.as_ref().map_or(small, Grow::size);
        let shown = Image {
            width,
            height,
            ..image
        };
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

            let shader = |code: &&[u8]| {
                let mut shader = None;
                game.CreateComputeShader(code, None, Some(&mut shader))?;
                made(shader)
            };
            let shaders = SHADERS.iter().map(shader).collect::<Result<_>>()?;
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
                let one = |of, format, write| {
                    let image = Image { format, ..of };
                    shared(&game1, &device, image, write)
                };
                let hud = one(shown, DXGI_FORMAT_R8G8B8A8_TYPELESS, true)?;
                let how = D3D11_UNORDERED_ACCESS_VIEW_DESC {
                    Format: DXGI_FORMAT_R8G8B8A8_UNORM,
                    ViewDimension: D3D11_UAV_DIMENSION_TEXTURE2D,
                    ..Default::default()
                };
                let mut layer = None;
                game.CreateUnorderedAccessView(&hud.here, Some(&how), Some(&mut layer))?;
                Ok(Slot {
                    color: one(shown, image.format, false)?,
                    depth: one(image, DXGI_FORMAT_R32_FLOAT, false)?,
                    motion: one(image, DXGI_FORMAT_R16G16_FLOAT, false)?,
                    hud,
                    layer,
                    state: State::Free,
                    read_until: 0,
                    about: None,
                })
            };
            let slots = (0..SLOTS).map(|_| slot()).collect::<Result<_>>()?;
            Ok(Self {
                image,
                shown,
                grow,
                wish,
                depth: Paper::new(game, small, DXGI_FORMAT_R32_FLOAT)?,
                motion: Paper::new(game, small, DXGI_FORMAT_R16G16_FLOAT)?,
                stretched: Paper::new(game, [width, height], image.format)?,
                game: game.clone(),
                context: game.GetImmediateContext()?.cast()?,
                ours: made(ours)?,
                shaders,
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

    /// Faz `f` com o nosso estado no contexto, e devolve o do jogo como estava.
    fn aside<T>(&self, f: impl FnOnce(&ID3D11DeviceContext4) -> T) -> T {
        let context = &self.context;
        // SAFETY: objetos do device do jogo, na thread que usa o contexto principal.
        views::ours(|| unsafe {
            let mut theirs = None;
            context.SwapDeviceContextState(&self.ours, Some(&mut theirs));
            let answer = f(context);
            context.ClearState();
            if let Some(t) = &theirs {
                context.SwapDeviceContextState(t, None);
            }
            answer
        })
    }

    /// # Safety
    /// Com o nosso estado no contexto (ver [`Self::aside`]); as vistas são do mesmo device.
    unsafe fn run(
        &self,
        shader: usize,
        inputs: [Option<ID3D11ShaderResourceView>; 4],
        outputs: [Option<ID3D11UnorderedAccessView>; 3],
        size: Image,
    ) {
        let c = &self.context;
        // SAFETY: contrato desta função.
        unsafe {
            c.CSSetShader(&self.shaders[shader], None);
            c.CSSetConstantBuffers(0, Some(&[Some(self.constants.clone())]));
            c.CSSetShaderResources(0, Some(&inputs));
            c.CSSetUnorderedAccessViews(0, 3, Some(outputs.as_ptr()), None);
            c.Dispatch(size.width.div_ceil(8), size.height.div_ceil(8), 1);
            // O próximo programa lê o que este escreveu.
            c.CSSetUnorderedAccessViews(0, 3, Some([None, None, None].as_ptr()), None);
        }
    }

    fn fits(&self, c: &Option<Copy>) -> bool {
        let size = (self.image.width, self.image.height);
        c.as_ref().is_some_and(|c| c.size == size)
    }

    /// O pós-processo terminou e o HUD vai começar: a profundidade comum, o movimento e o DLSS.
    fn see(&mut self, copies: &mut Copies, making: &mut Making, old: Option<&Scene>) -> Result<()> {
        let Some(scene) = &making.scene else {
            return Ok(());
        };
        if !self.fits(&copies.clean) || !self.fits(&copies.depth) {
            return Ok(());
        }
        let marks = match &making.marks {
            Some(m) => Copy::take(&mut copies.marks, &self.context, m)? && self.fits(&copies.marks),
            None => false,
        };
        let size = [self.image.width, self.image.height];
        let c = Constants::new(old.unwrap_or(scene), scene, size, u32::from(marks));
        let view = |c: &Option<Copy>| c.as_ref().map(|c| c.view.clone());
        let inputs = [
            view(&copies.depth),
            view(&copies.marks).filter(|_| marks),
            None,
            None,
        ];
        let outputs = [self.depth.write.clone(), self.motion.write.clone(), None];
        let mut grow = self.grow.take();
        let grown = self.aside(|context| {
            // SAFETY: objetos do device do jogo, com o nosso estado no contexto.
            unsafe {
                context.UpdateSubresource(&self.constants, 0, None, (&raw const c).cast(), 0, 0);
                self.run(0, inputs, outputs, self.image);
            }
            let (Some(g), Some(clean)) = (&mut grow, &copies.clean) else {
                return Ok(false);
            };
            let small = Small {
                color: &clean.texture,
                depth: &self.depth.texture,
                motion: &self.motion.texture,
                reversed: scene.reversed,
                jitter: making.jitter,
                reset: old.is_none(),
                sharpness: mb_dlss::service::sharpness(),
            };
            g.draw(context, &small).map(|()| true)
        });
        self.grow = grow;
        making.seen = true;
        making.marked = marks;
        match grown {
            Ok(grown) => making.grown = grown,
            Err(e) => {
                // Daqui em diante, a imagem do jogo esticada.
                self.grow = None;
                refuse(e);
            }
        }
        Ok(())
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
        // Uma saída que não sabe pôr o HUD por cima recebe a imagem inteira, já com ele.
        let ready =
            making.seen && about.scene.is_some() && mb_vr_d3d12::flat::paints(self.shown.format);
        // Uma lista montada antes de o HUD começar ainda desenha na imagem do jogo, que a nossa cobre.
        let left_over = match making.hud.as_ref().filter(|_| ready && making.redirected) {
            Some(hud) => Copy::take(&mut copies.hud, &self.context, hud)? && self.fits(&copies.hud),
            None => false,
        };
        let slot = &self.slots[i];
        let view = |c: &Option<Copy>| c.as_ref().map(|c| c.view.clone());
        let grow = self.grow.as_ref().filter(|_| making.grown);
        if !making.redirected || !ready {
            Copy::take(&mut copies.shown, &self.context, back)?;
        }
        if ready {
            let [with, without] = match grow.filter(|_| making.redirected) {
                Some(g) => {
                    // Lida direto, ela chega preta no Dark Souls III, não se sabe por quê. A cópia chega certa.
                    let (to, from) = (&self.stretched.texture, g.canvas());
                    // SAFETY: do mesmo device, tamanho e família de formato.
                    unsafe {
                        self.context
                            .CopySubresourceRegion(to, 0, 0, 0, 0, from, 0, None);
                    }
                    [&self.stretched, &g.clean].map(|p| Some(p.read.clone()))
                }
                None => [view(&copies.shown), view(&copies.clean)],
            };
            let inputs = [None, None, with, without];
            let outputs = [None, None, slot.layer.clone()];
            // SAFETY: vistas do device do jogo, com o nosso estado no contexto.
            self.aside(|_| unsafe {
                if left_over {
                    let rest = [None, None, view(&copies.hud), view(&copies.clean)];
                    self.run(1, rest, outputs.clone(), self.shown);
                    self.run(3, inputs, outputs, self.shown);
                } else {
                    self.run(1, inputs, outputs, self.shown);
                }
            });
        }
        let same = self.shown == self.image;
        let source = match (grow, &copies.clean) {
            (Some(g), _) if ready => &g.clean.texture,
            (None, Some(c)) if ready && same => &c.texture,
            _ if same => back,
            _ => {
                let of = if ready { &copies.clean } else { &copies.shown };
                let inputs = [None, None, view(of), None];
                let outputs = [None, None, self.stretched.write.clone()];
                // SAFETY: idem.
                self.aside(|_| unsafe { self.run(2, inputs, outputs, self.shown) });
                &self.stretched.texture
            }
        };
        let context = &self.context;
        // SAFETY: objetos do device do jogo, na thread que usa o contexto principal; tamanhos iguais dos dois lados.
        unsafe {
            context.CopySubresourceRegion(&slot.color.here, 0, 0, 0, 0, source, 0, None);
            if ready {
                for (to, from) in [(&slot.depth, &self.depth), (&slot.motion, &self.motion)] {
                    context.CopySubresourceRegion(&to.here, 0, 0, 0, 0, &from.texture, 0, None);
                }
            }
            self.copies += 1;
            context.Signal(&self.signal, self.copies)?;
            context.Flush();
        }
        let slot = &mut self.slots[i];
        slot.about = Some(About {
            has_hud: ready,
            scene: about.scene.filter(|_| ready),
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

fn refuse(why: String) {
    *REFUSED.lock().unwrap_or_else(PoisonError::into_inner) = Some(why);
}

/// Por que o DLSS pedido não está em uso. Cada razão sai uma vez.
pub fn refused() -> Option<String> {
    (REFUSED.lock().unwrap_or_else(PoisonError::into_inner)).take()
}

/// O último quadro que saiu do DLSS para a tela, em milésimos desde [`began`], mais um. 0 = nenhum.
static ENLARGED: AtomicU64 = AtomicU64::new(0);
/// Um quadro sem a cena, como o de um menu, não quer dizer que o DLSS parou.
const STILL_MS: u64 = 1000;

fn since_start() -> u64 {
    static BEGAN: OnceLock<Instant> = OnceLock::new();
    BEGAN.get_or_init(Instant::now).elapsed().as_millis() as u64 + 1
}

fn still(last: u64, now: u64) -> bool {
    last != 0 && now.saturating_sub(last) <= STILL_MS
}

/// A imagem na tela sai mesmo do DLSS do mod. Falso com ele escolhido, mas parado: placa que não o tem, tela cheia exclusiva, falha.
/// É por aqui que um adaptador decide se a suavização do próprio jogo fica desligada.
pub fn enlarges() -> bool {
    still(ENLARGED.load(Relaxed), since_start())
}

/// O DLSS do mod no jogo inteiro: a imagem mostrada fica maior que a do jogo, conforme o modo. Vale na próxima imagem.
pub fn upscale(mode: Option<Mode>) {
    *UPSCALE.lock().unwrap_or_else(PoisonError::into_inner) = mode;
}

/// O DLSS pedido, e o tamanho a que ele leva a imagem: o que o headset pede ou, sem ele, o do monitor se a janela o ocupa.
#[derive(Clone, Copy, PartialEq, Debug, Default)]
struct Wish {
    mode: Option<Mode>,
    screen: Option<[u32; 2]>,
}

fn wanted() -> Wish {
    let mode = *UPSCALE.lock().unwrap_or_else(PoisonError::into_inner);
    let to = if crate::headset::is_ours() {
        crate::full::headset_size()
    } else {
        crate::full::filled()
    };
    Wish {
        mode,
        screen: to.filter(|_| mode.is_some()),
    }
}

/// Sem os olhos do quadro, no monitor vale a câmera do jogo; no headset, nada: a imagem vai para a tela.
fn shot(s: &Scene, headset: bool) -> Option<Shot> {
    if headset {
        return s.shot;
    }
    let view = View {
        pose: s.camera,
        fov: s.fov,
    };
    Some(Shot::Same { views: [view; 2] })
}

/// O jogo trocou de imagem de desenho.
fn on_targets(bound: &Bound) -> Answer {
    look(bound).unwrap_or_default()
}

fn look(bound: &Bound) -> Option<Answer> {
    if !WANT.load(Relaxed) {
        return None;
    }
    let options = OPTIONS.get()?;
    let count = bound.count();
    let gbuffer = options.marks.filter(|m| m.of <= count);
    if count != 1 && gbuffer.is_none() {
        return None;
    }
    let mut guard = inner();
    let inner = guard.as_mut()?;
    let image = inner.image?;
    let grows = (inner.work.as_ref()).is_some_and(|w| w.image == image && w.grow.is_some());
    let making = &mut inner.making;
    if let Some(m) = gbuffer {
        if making.scene.is_none() && m.of == count {
            making.scene = (options.scene)();
            making.marks = bound.target(m.index);
            making.jitter = inner.jitter;
        }
        // A imagem anda para o lado contrário do ponto amostrado.
        return grows.then(|| Answer::Moved(inner.jitter.map(|v| -v)));
    }
    let target = bound.target(0)?;
    // SAFETY: contexto vivo.
    let now = unsafe { bound.context.GetType() } == D3D11_DEVICE_CONTEXT_IMMEDIATE;
    if making.clean {
        // As listas já rodaram: a imagem sem o HUD é a de agora.
        if making.late && !making.redirected && now && making.bare == target.as_raw() as usize {
            making.late = false;
            if let Err(e) = Copy::take(&mut inner.copies.clean, bound.context, &target) {
                inner.failed = Some(e);
                return None;
            }
        }
        let ours = making.redirected && making.bare == target.as_raw() as usize;
        let grow = inner.work.as_ref().filter(|_| ours)?.grow.as_ref()?;
        return grow.instead(bound);
    }
    let desc = desc_of(&target);
    let whole = (desc.Width, desc.Height) == (image.width, image.height)
        && readable(desc.Format) == readable(image.format);
    if !whole {
        return None;
    }
    let id = target.as_raw() as usize;
    let Some(depth) = bound.depth() else {
        making.bare = id;
        making.late |= !now;
        return None;
    };
    // As listas montadas para depois não estão na ordem do quadro.
    if making.bare != id || !now {
        return None;
    }
    // O pós-processo terminou nela e a profundidade voltou: daqui em diante é o HUD.
    let copies = &mut inner.copies;
    let done = Copy::take(&mut copies.clean, bound.context, &target)
        .and_then(|a| Ok(a && Copy::take(&mut copies.depth, bound.context, &depth)?));
    let work = inner.work.as_mut().filter(|w| w.image == image);
    let seen = done.and_then(|done| {
        making.clean = done;
        let old = inner.last.as_ref().map(|(s, _)| s);
        work.filter(|_| done)
            .map_or(Ok(()), |w| w.see(copies, making, old))
    });
    if let Err(e) = seen {
        inner.failed = Some(e);
        return None;
    }
    // Só com a nossa saída na tela: na do jogo, o HUD sumiria.
    if !making.grown || !covers() {
        return None;
    }
    let answer = inner.work.as_ref()?.grow.as_ref()?.instead(bound)?;
    making.redirected = true;
    making.hud = Some(target);
    Some(answer)
}

/// A nossa imagem está por cima da do jogo.
fn covers() -> bool {
    mb_vr_d3d12::flat::takes_layer() && !crate::full::is_exclusive()
}

/// Onde está a cabeça de cada amigo nesta imagem. `seen`: a cena com que o quadro foi feito, se já a perguntamos.
fn heads(seen: Option<&Scene>) -> Vec<Head> {
    let wanted = crate::notice::wanted_heads();
    let Some(options) = OPTIONS.get().filter(|_| wanted.iter().any(Option::is_some)) else {
        return Vec::new();
    };
    let asked = seen.is_none().then(options.scene).flatten();
    let Some(scene) = seen.or(asked.as_ref()) else {
        return Vec::new();
    };
    let at = |id: u64| {
        let body = scene.bodies.iter().find(|b| b.id == id)?;
        let top = body.middle + Vec3::UP * options.head;
        crate::notice::seen_at(scene.camera, scene.fov, top)
    };
    wanted.into_iter().map(|id| at(id?)).collect()
}

fn put_notices(
    boards: &mut [Board; 2],
    device: &ID3D11Device,
    images: [Option<&ID3D11Texture2D>; 2],
    heads: &[Head],
) -> Result<()> {
    // SAFETY: o device do jogo, na thread que apresenta.
    let context = unsafe { device.GetImmediateContext()? };
    for (board, image) in boards.iter_mut().zip(images) {
        if let Some(image) = image {
            board.draw(device, &context, image, heads)?;
        }
    }
    Ok(())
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
        // SAFETY: só leituras do device do jogo.
        let card =
            unsafe { (device.cast::<IDXGIDevice>()).and_then(|d| d.GetAdapter()?.GetDesc()) };
        mb_menu::perf::adapter(card.map_or(0, |d| {
            i64::from(d.AdapterLuid.HighPart) << 32 | i64::from(d.AdapterLuid.LowPart)
        }));
        *inner = Inner {
            turn: inner.turn + 1,
            game: Some(device),
            ..Inner::default()
        };
    }
    mb_menu::perf::frame(Instant::now(), None);
    let making = std::mem::take(&mut inner.making);
    if making.grown && (covers() || crate::headset::is_ours()) {
        ENLARGED.store(since_start(), Relaxed);
    }
    views::ours(|| inner.old.clear());
    inner.frames += 1;
    let grow = inner.work.as_ref().and_then(|w| w.grow.as_ref());
    inner.jitter = grow.map_or([0.0; 2], |g| g.jitter(inner.frames));
    // SAFETY: idem.
    let back = unsafe { swapchain.GetBuffer::<ID3D11Texture2D>(0) };
    if let Some(device) = &inner.game {
        // Com o HUD na nossa, a do jogo está coberta.
        let theirs = back.as_ref().ok().filter(|_| !making.redirected);
        let images = [theirs, grow.map(Grow::canvas)];
        // Um aviso que não sai não pode parar a imagem.
        if let Err(e) = put_notices(
            &mut inner.boards,
            device,
            images,
            &heads(making.scene.as_ref()),
        ) {
            crate::notice::cannot(e.message());
        }
    }
    if !WANT.load(Relaxed) {
        inner.last = None;
        return;
    }
    let Ok(back) = back else { return };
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
        marked: making.marked,
        has_hud: false,
    };
    let given = work.give(i, &mut inner.copies, &making, about, &back);
    #[cfg(debug_assertions)]
    if STAGES.load(Relaxed) {
        *STAGE.lock().unwrap_or_else(PoisonError::into_inner) =
            stages(work, i, &inner.copies, &making, &back);
        STAGES.store(false, Relaxed);
    }
    match given {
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

#[cfg(debug_assertions)]
static STAGES: AtomicBool = AtomicBool::new(false);
#[cfg(debug_assertions)]
static STAGE: Mutex<String> = Mutex::new(String::new());

/// Só para testes: o brilho médio da imagem em cada etapa do próximo quadro.
#[cfg(debug_assertions)]
pub fn look_inside() -> String {
    STAGES.store(true, Relaxed);
    for _ in 0..100 {
        std::thread::sleep(std::time::Duration::from_millis(10));
        if !STAGES.load(Relaxed) {
            break;
        }
    }
    std::mem::take(&mut *STAGE.lock().unwrap_or_else(PoisonError::into_inner))
}

#[cfg(debug_assertions)]
fn stages(work: &Work, i: usize, copies: &Copies, m: &Making, back: &ID3D11Texture2D) -> String {
    let mean = |t: &ID3D11Texture2D| {
        let bytes = crate::picture::raw(t).map(|r| r.bytes).unwrap_or_default();
        let sum = |from: usize| -> u64 {
            (bytes.iter().skip(from).step_by(4))
                .map(|v| u64::from(*v))
                .sum()
        };
        [0, 3].map(|from| sum(from) as f32 / (bytes.len() as f32 / 4.0))
    };
    let mut text = format!(
        "cena {}, limpa {}, vista {}, ampliada {}, HUD na grande {}\n",
        m.scene.is_some(),
        m.clean,
        m.seen,
        m.grown,
        m.redirected
    );
    let mut say = |name: &str, t: Option<&ID3D11Texture2D>| {
        if let Some(t) = t {
            text += &format!("{name} {:.1?}\n", mean(t));
        }
    };
    say("do jogo", Some(back));
    say("limpa", copies.clean.as_ref().map(|c| &c.texture));
    say("movimento", Some(&work.motion.texture));
    say("profundidade", Some(&work.depth.texture));
    say("DLSS", work.grow.as_ref().map(|g| &g.clean.texture));
    say("com o HUD", work.grow.as_ref().map(Grow::canvas));
    say("entregue", Some(&work.slots[i].color.here));
    say("HUD", Some(&work.slots[i].hud.here));
    text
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
            views::turn(false);
            let old = inner().as_mut().and_then(|inner| {
                inner.copies = Copies::default();
                inner.retire()
            });
            // Fora da trava: espera a placa.
            drop(old);
        }
    }

    fn prepare(&self) -> Result<()> {
        let wish = wanted();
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
            let same = |w: &Work| w.image == image && w.game == game && w.wish == wish;
            if inner.work.as_ref().is_some_and(same) {
                return Ok(());
            }
            inner.turn += 1;
            (game, image, inner.turn, inner.retire())
        };
        drop(old);
        // Fora da trava: leva décimos de segundo, e o jogo não pode esperar.
        let work = Work::new(&game, image, turn, wish)?;
        views::turn(work.grow.is_some());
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
            format: work.shown.format,
            declared: None,
            hdr_output: false,
        };
        let mut left = Taken::from_elsewhere(
            slot.color.there.clone(),
            work.shown,
            color,
            (work.read.clone(), work.reads),
            work.turn * SLOTS + i,
        );
        slot.read_until = work.reads;
        left.at = about.at;
        let headset = crate::headset::is_ours();
        left.before = (about.before).and_then(|(s, at)| Some((shot(&s, headset)?, at)));
        let whole = [0, 0, work.image.width, work.image.height];
        if let Some(s) = &about.scene {
            left.shot = shot(s, headset);
            left.depth = Some(TakenDepth {
                texture: slot.depth.there.clone(),
                format: DXGI_FORMAT_R32_FLOAT,
                near: s.near,
                far: s.far,
                reversed: s.reversed,
                area: whole,
                hands: None,
                marked: about.marked,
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
            place: hud_place(headset && left.shot.is_some()),
            wrist: crate::headset::wrist().filter(|_| headset && left.shot.is_some()),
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
}

/// Onde o HUD fica. Com a vista nos olhos (`eyes`), cada olho vê só o meio da imagem do jogo, e as bordas dela, onde o HUD mora, ficariam de
/// fora: ele vai inteiro para um painel.
fn hud_place(eyes: bool) -> Place {
    if eyes { Place::AHEAD } else { Place::Image }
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
            shot: None,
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
    fn the_dlss_counts_only_while_its_image_is_on_screen() {
        assert!(!still(0, 5)); // escolhido, e nunca apareceu
        assert!(still(10, 10 + STILL_MS)); // um menu no meio
        assert!(!still(10, 11 + STILL_MS)); // tela cheia exclusiva, falha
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
            width: 256,
            height: 128,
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

            let folder = std::env::var("MB_DLSS_PASTA").ok();
            mb_dlss::service::configure(folder.iter().map(Into::into).collect(), |_| {});
            let modes = [None, folder.is_some().then_some(Mode::Quality)];
            for mode in modes {
                let wish = Wish { mode, screen: None };
                let mut work = Work::new(&device, size, 1, wish).unwrap();
                assert_eq!(refused(), None);
                assert_eq!(work.grow.is_some(), mode.is_some());
                let (old, new) = (old.clone(), new.clone());
                let mut copies = Copies::default();
                assert!(Copy::take(&mut copies.clean, &context, &clean).unwrap());
                assert!(Copy::take(&mut copies.depth, &context, &depth).unwrap());
                let mut making = Making {
                    clean: true,
                    scene: Some(new.clone()),
                    ..Making::default()
                };
                let now = Instant::now();
                context.OMSetRenderTargets(None, view.as_ref());
                work.see(&mut copies, &mut making, Some(&old)).unwrap();
                let about = About {
                    marked: false,
                    at: now,
                    before: Some((old, now)),
                    scene: Some(new),
                    has_hud: false,
                };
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
                let color = at(&slot.color, 4, 4);
                let close = color.iter().zip([51, 102, 153, 255]);
                assert!(close.clone().all(|(a, b)| a.abs_diff(b) < 3), "{color:?}");
                let motion = at(&slot.motion, 128, 64);
                let half = u16::from_le_bytes([motion[0], motion[1]]);
                // Andar meio metro para a direita: o ponto estava mais à direita na imagem anterior.
                let want = 0.5 / 5.0 / 0.7f32.tan() / 2.0;
                let got = (1.0 + f32::from(half & 1023) / 1024.0)
                    * 2f32.powi(i32::from(half >> 10 & 31) - 15);
                assert!((got - want).abs() < 1e-3, "{got} {want}");

                // O HUD desenhado direto na grande, que o jogo deixa ligada até o fim.
                if let Some(g) = &work.grow {
                    let g_times = [
                        100 * g.size()[0] as usize / size.width as usize,
                        100 * g.size()[1] as usize / size.height as usize,
                    ];
                    let target = g.target(size.format).unwrap();
                    let context: ID3D11DeviceContext1 = context.cast().unwrap();
                    context.OMSetRenderTargets(Some(&[Some(target.clone())]), None);
                    context.ClearView(target, &[0.0, 1.0, 0.0, 1.0], Some(&[corner]));
                    making.redirected = true;
                    // E a parte que uma lista já montada pôs na do jogo.
                    let late = windows::Win32::Foundation::RECT {
                        left: 64,
                        top: 32,
                        right: 80,
                        bottom: 48,
                    };
                    let theirs = texture(size.format, D3D11_BIND_RENDER_TARGET);
                    paint(&theirs, [0.2, 0.4, 0.6, 1.0], None);
                    paint(&theirs, [0.0, 0.0, 1.0, 1.0], Some(corner));
                    paint(&theirs, [0.0, 0.0, 1.0, 1.0], Some(late));
                    making.hud = Some(theirs);
                    let about = About {
                        marked: false,
                        at: now,
                        before: None,
                        scene: making.scene.clone(),
                        has_hud: false,
                    };
                    work.give(2, &mut copies, &making, about, &back).unwrap();
                    assert_eq!(at(&work.slots[2].hud, 4, 4), [0, 255, 0, 255]);
                    assert_eq!(at(&work.slots[2].hud, 40, 20), [0; 4]);
                    let [x, y] = [0, 1].map(|i| g_times[i]);
                    let there = at(&work.slots[2].hud, 72 * x / 100, 40 * y / 100);
                    assert_eq!(there, [0, 0, 255, 255]);
                }

                // No menu não há cena: a imagem inteira, do tamanho em que é mostrada.
                let about = About {
                    marked: false,
                    at: now,
                    before: None,
                    scene: None,
                    has_hud: false,
                };
                work.give(1, &mut copies, &Making::default(), about, &back)
                    .unwrap();
                assert_eq!(at(&work.slots[1].color, 4, 4), [255, 0, 0, 255]);
                assert_eq!(at(&work.slots[1].color, 40, 20), [51, 102, 153, 255]);
            }
        }
    }
}
