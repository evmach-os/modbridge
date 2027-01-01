//! A imagem do jogo, copiada na hora do `Present` e guardada até o headset precisar.
//!
//! ```text
//!  thread do jogo (Present)                          thread de VR
//!  backbuffer ─cópia na fila do jogo─► [4 lugares] ─última pronta─► imagem do headset (fila nossa)
//!                      └ fence `copied`       └ fence `read`
//! ```
//!
//! Regras para não atrapalhar o jogo:
//!
//! - **O `Present` nunca espera.** Trava ocupada ou nenhum lugar livre: aquele quadro não vai para o headset.
//! - **Nenhuma referência à swapchain ou aos buffers dela sobrevive ao `Present`.** Uma só faria o `ResizeBuffers` do
//!   jogo falhar. A swapchain é lembrada apenas pelo endereço.
//! - A cópia vai para a fila que apresenta a swapchain, entre o desenho do jogo e o `Present`: a ordem fica certa sem
//!   nenhuma espera a mais.

use std::collections::VecDeque;
use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicU64, AtomicUsize, Ordering::*};
use std::sync::{Mutex, MutexGuard, PoisonError, TryLockError};
use std::time::Instant;

use crate::window::Window;
use mb_vr::Eye;
use mb_vr::math::Pose;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::*;
use windows::Win32::System::Diagnostics::Debug::ReadProcessMemory;
use windows::Win32::System::Threading::GetCurrentProcess;
use windows::core::{Interface, Result};

use crate::board::Board;
use crate::cadence::{Cadence, Measured};
use crate::color::Source as Color;
use crate::gpu;
use crate::stereo::{Depth, Hands, ImageDepth, ImageOverlay, ImageShot, Motion, Overlay, Shot};
use crate::whole::{Gate, ImageWhole};
use crate::{ImageHead, ImageRead, Log};

/// Até 3 cópias na GPU, a que a thread de VR está lendo e a que ela ainda guarda para os quadros intermediários.
const SLOTS: usize = 5;
/// Com uma imagem por olho: dois pares na GPU mais o que está sendo lido e o que está guardado.
const PAIR_SLOTS: usize = 8;
/// Swapchain menor que isto não é a do jogo.
const MIN_SIDE: u32 = 64;
/// Quadros seguidos de uma swapchain menor, sem nenhum da atual, para ela tomar o lugar: a atual já morreu.
const TAKEOVER: u32 = 10;
/// Trocas de swapchain anotadas no log; depois disto, silêncio.
const MAX_NOTES: u32 = 20;
/// Falhas seguidas até desistir.
const MAX_ERRORS: u32 = 30;
/// Quadros procurando a fila dentro da swapchain antes de aceitar a última usada.
const SEARCH_PRESENTS: u32 = 120;
/// Bytes do objeto da swapchain olhados na busca pela fila.
const SCAN: usize = 0x1000;
const REMEMBERED: usize = 4;
const GPU_WAIT_MS: u32 = 2000;
/// Na thread do jogo. Ele só muda os buffers com a fila dele vazia, então isto quase nunca espera.
const RESIZE_WAIT_MS: u32 = 250;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Image {
    pub width: u32,
    pub height: u32,
    pub format: DXGI_FORMAT,
}

/// Tamanho e formato da cópia da profundidade.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct DepthShape {
    width: u32,
    height: u32,
    format: DXGI_FORMAT,
}

impl DepthShape {
    /// `None` = profundidade que não sabemos copiar.
    pub(crate) fn of(texture: &ID3D12Resource, area: [u32; 4]) -> Option<Self> {
        // SAFETY: textura viva.
        let d = unsafe { texture.GetDesc() };
        let [left, top, width, height] = area.map(u64::from);
        let plain = d.Dimension == D3D12_RESOURCE_DIMENSION_TEXTURE2D
            && d.SampleDesc.Count == 1
            && width > 0
            && height > 0
            && left + width <= d.Width
            && top + height <= u64::from(d.Height);
        Some(Self {
            width: d.Width as u32,
            height: d.Height,
            format: depth_formats(d.Format).filter(|_| plain)?.0,
        })
    }
}

impl DepthShape {
    /// O mesmo para uma imagem de cor de 8 bits, como um HUD com alfa.
    pub(crate) fn of_color(texture: &ID3D12Resource, area: [u32; 4]) -> Option<Self> {
        // SAFETY: textura viva.
        let d = unsafe { texture.GetDesc() };
        let whole = d.Dimension == D3D12_RESOURCE_DIMENSION_TEXTURE2D
            && d.SampleDesc.Count == 1
            && area == [0, 0, d.Width as u32, d.Height];
        let known = matches!(
            d.Format,
            DXGI_FORMAT_R8G8B8A8_TYPELESS
                | DXGI_FORMAT_R8G8B8A8_UNORM
                | DXGI_FORMAT_R8G8B8A8_UNORM_SRGB
        );
        (whole && known).then_some(Self {
            width: d.Width as u32,
            height: d.Height,
            format: DXGI_FORMAT_R8G8B8A8_TYPELESS,
        })
    }

    /// O mesmo para vetores de movimento.
    pub(crate) fn of_motion(texture: &ID3D12Resource, area: [u32; 4]) -> Option<Self> {
        // SAFETY: textura viva.
        let d = unsafe { texture.GetDesc() };
        let [left, top, width, height] = area.map(u64::from);
        let plain = d.Dimension == D3D12_RESOURCE_DIMENSION_TEXTURE2D
            && d.SampleDesc.Count == 1
            && width > 0
            && height > 0
            && left + width <= d.Width
            && top + height <= u64::from(d.Height);
        let format = match d.Format {
            DXGI_FORMAT_R16G16_TYPELESS => DXGI_FORMAT_R16G16_FLOAT,
            DXGI_FORMAT_R32G32_TYPELESS => DXGI_FORMAT_R32G32_FLOAT,
            DXGI_FORMAT_R16G16B16A16_TYPELESS => DXGI_FORMAT_R16G16B16A16_FLOAT,
            f @ (DXGI_FORMAT_R16G16_FLOAT
            | DXGI_FORMAT_R16G16_SNORM
            | DXGI_FORMAT_R32G32_FLOAT
            | DXGI_FORMAT_R16G16B16A16_FLOAT) => f,
            _ => return None,
        };
        plain.then_some(Self {
            width: d.Width as u32,
            height: d.Height,
            format,
        })
    }

    /// Para duas imagens, uma embaixo da outra.
    pub(crate) fn doubled(self) -> Self {
        Self {
            height: self.height * 2,
            ..self
        }
    }

    /// Uma cópia vazia, em `COMMON`.
    pub(crate) fn texture(&self, device: &ID3D12Device) -> Result<ID3D12Resource> {
        Slots::texture(device, (self.width, self.height), self.format)
    }
}

/// Formato da nossa cópia, sem tipo, e o que um shader usa para lê-la.
fn depth_formats(source: DXGI_FORMAT) -> Option<(DXGI_FORMAT, DXGI_FORMAT)> {
    Some(match source {
        DXGI_FORMAT_D32_FLOAT | DXGI_FORMAT_R32_TYPELESS | DXGI_FORMAT_R32_FLOAT => {
            (DXGI_FORMAT_R32_TYPELESS, DXGI_FORMAT_R32_FLOAT)
        }
        DXGI_FORMAT_D32_FLOAT_S8X24_UINT
        | DXGI_FORMAT_R32G8X24_TYPELESS
        | DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS => (
            DXGI_FORMAT_R32G8X24_TYPELESS,
            DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS,
        ),
        DXGI_FORMAT_D24_UNORM_S8_UINT
        | DXGI_FORMAT_R24G8_TYPELESS
        | DXGI_FORMAT_R24_UNORM_X8_TYPELESS => (
            DXGI_FORMAT_R24G8_TYPELESS,
            DXGI_FORMAT_R24_UNORM_X8_TYPELESS,
        ),
        DXGI_FORMAT_D16_UNORM | DXGI_FORMAT_R16_TYPELESS | DXGI_FORMAT_R16_UNORM => {
            (DXGI_FORMAT_R16_TYPELESS, DXGI_FORMAT_R16_UNORM)
        }
        _ => return None,
    })
}

/// Tudo o que decide quais texturas os lugares têm.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
struct Shape {
    image: Image,
    pairs: bool,
    depth: Option<DepthShape>,
    overlay: Option<DepthShape>,
    motion: Option<DepthShape>,
}

/// A swapchain do jogo, já com a fila dela.
struct Source {
    /// Só o endereço: ver a documentação do módulo.
    swapchain: usize,
    device: ID3D12Device,
    queue: ID3D12CommandQueue,
    image: Image,
    hdr_output: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum State {
    Free,
    /// Cópia enviada; pronta quando a fence `copied` chegar ao valor.
    Copied(u64),
    /// Com a thread de VR.
    Reading,
}

struct Slot {
    texture: ID3D12Resource,
    allocator: ID3D12CommandAllocator,
    list: ID3D12GraphicsCommandList,
    state: State,
    color: Color,
    made: Made,
    /// A cópia da profundidade, se o jogo entrega.
    depth: Option<ID3D12Resource>,
    /// De onde ela veio neste quadro, viva até o lugar ser usado de novo.
    depth_from: Option<Depth>,
    /// A dos vetores de movimento, que vêm junto com ela.
    motion: Option<ID3D12Resource>,
    /// Idem, para a camada com alfa.
    overlay: Option<ID3D12Resource>,
    overlay_from: Option<Overlay>,
    /// Livre de verdade quando a fence `read` chegar aqui.
    read_until: u64,
}

struct Slots {
    device: ID3D12Device,
    shape: Shape,
    items: Vec<Slot>,
    copied: ID3D12Fence,
    copies: u64,
    read: ID3D12Fence,
    reads: u64,
}

/// O que se sabe de como uma imagem foi feita.
#[derive(Clone, Copy)]
struct Made {
    /// Quando o jogo a começou, ou a mostrou, se ele não souber.
    at: Instant,
    head: Option<Pose>,
    shot: Option<Shot>,
    /// A imagem logo antes dela.
    before: Option<(Shot, Instant)>,
}

/// Imagem emprestada à thread de VR. Devolver com [`Capture::give_back`].
pub struct Taken {
    pub texture: ID3D12Resource,
    pub image: Image,
    pub color: Color,
    /// O olhar com que o jogo fez esta imagem, se ele souber dizer.
    pub head: Option<Pose>,
    /// De que olho é, e com que câmera foi feita, se ele souber dizer.
    pub shot: Option<Shot>,
    /// Quando o jogo a começou (ou a mostrou, se ele não souber), e a imagem logo antes dela.
    pub at: Instant,
    pub before: Option<(Shot, Instant)>,
    pub depth: Option<TakenDepth>,
    /// Nossa cópia da camada do mesmo quadro, para ler como `R8G8B8A8_UNORM_SRGB`.
    pub overlay: Option<Overlay>,
    /// A fila de VR sinaliza `read` com `value` depois de ler.
    pub read: ID3D12Fence,
    pub value: u64,
    index: usize,
}

impl Taken {
    /// Uma imagem que não passou por esta captura, como a de um jogo em DirectX 11. `index` volta em [`Self::index`].
    pub fn from_elsewhere(
        texture: ID3D12Resource,
        image: Image,
        color: Color,
        read: (ID3D12Fence, u64),
        index: usize,
    ) -> Self {
        Self {
            texture,
            image,
            color,
            head: None,
            shot: None,
            at: Instant::now(),
            before: None,
            depth: None,
            overlay: None,
            read: read.0,
            value: read.1,
            index,
        }
    }

    pub fn index(&self) -> usize {
        self.index
    }
}

#[cfg(test)]
impl Taken {
    pub(crate) fn de_teste(
        device: &ID3D12Device,
        texture: ID3D12Resource,
        image: Image,
        color: Color,
    ) -> Self {
        Self {
            texture,
            image,
            color,
            head: None,
            shot: None,
            at: Instant::now(),
            before: None,
            depth: None,
            overlay: None,
            // SAFETY: device vivo.
            read: unsafe { device.CreateFence(0, D3D12_FENCE_FLAG_NONE) }.unwrap(),
            value: 0,
            index: 0,
        }
    }
}

impl Taken {
    /// A mesma imagem, redesenhada em outras texturas. Só a original é devolvida.
    pub(crate) fn with(&self, texture: ID3D12Resource, shot: Shot, depth: TakenDepth) -> Self {
        Self {
            texture,
            shot: Some(shot),
            depth: Some(depth),
            overlay: self.overlay.clone(),
            read: self.read.clone(),
            ..*self
        }
    }
}

/// A profundidade da mesma imagem. Em `COMMON`, como a cor, e com a mesma fence.
pub struct TakenDepth {
    pub texture: ID3D12Resource,
    /// Formato para a vista de leitura.
    pub format: DXGI_FORMAT,
    pub near: f32,
    pub far: Option<f32>,
    pub reversed: bool,
    /// Ver [`Depth`].
    pub area: [u32; 4],
    pub hands: Option<Hands>,
    /// O último bit de cada valor diz se o ponto é de um personagem. Não muda a distância.
    pub marked: bool,
    pub camera: Option<Pose>,
    pub motion: Option<TakenMotion>,
}

/// Os vetores de movimento da mesma imagem. Ver [`Motion`].
pub struct TakenMotion {
    pub texture: ID3D12Resource,
    pub format: DXGI_FORMAT,
    pub area: [u32; 4],
    pub scale: [f32; 2],
}

impl TakenDepth {
    /// Profundidade → 1/metros: `[0] * p + [1]`.
    pub fn inverse_metres(&self) -> [f32; 2] {
        let far = self.far.map_or(0.0, |f| 1.0 / f);
        let near = 1.0 / self.near;
        if self.reversed {
            [near - far, far]
        } else {
            [far - near, near]
        }
    }
}

/// O que mostrar: uma imagem para os dois olhos, ou o par completo.
pub struct Picture {
    /// A do olho esquerdo, ou a única.
    pub left: Taken,
    pub right: Option<Taken>,
}

impl Picture {
    pub fn images(&self) -> impl Iterator<Item = &Taken> {
        std::iter::once(&self.left).chain(&self.right)
    }

    /// Leva as poses das câmeras para outro espaço.
    pub fn move_views(&mut self, to: impl Fn(Pose) -> Pose) {
        for taken in std::iter::once(&mut self.left).chain(&mut self.right) {
            let before = taken.before.as_mut().map(|(shot, _)| shot);
            for shot in taken.shot.as_mut().into_iter().chain(before) {
                match shot {
                    Shot::Half { view, .. } => view.pose = to(view.pose),
                    Shot::One { image, views, .. } => {
                        image.pose = to(image.pose);
                        views.iter_mut().for_each(|v| v.pose = to(v.pose))
                    }
                    Shot::Same { views } | Shot::Both { views } => {
                        views.iter_mut().for_each(|v| v.pose = to(v.pose))
                    }
                }
            }
        }
    }
}

/// Uma cópia pronta ou a caminho, para [`choose`].
#[derive(Debug, Clone, Copy, Default)]
struct Copied {
    /// Ordem de chegada.
    value: u64,
    /// A GPU terminou.
    ready: bool,
    /// `None` = serve sozinha.
    half: Option<(u64, Eye)>,
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
struct Choice {
    /// Posições da imagem esquerda (ou única) e da direita.
    show: Option<(usize, Option<usize>)>,
    /// Um bit por posição que não serve mais.
    free: u32,
    /// Metades soltas sem nunca terem tido a outra.
    broken: u32,
}

/// A imagem inteira mais nova: uma sozinha ou um par completo. Metade sem a outra espera, até chegar algo mais novo.
fn choose(copies: &[Copied]) -> Choice {
    let mate = |(pair, eye): (u64, Eye)| {
        move |c: &Copied| c.half.is_some_and(|(p, e)| p == pair && e != eye)
    };
    let mut best: Option<(u64, usize, Option<usize>)> = None;
    for (i, c) in copies.iter().enumerate().filter(|(_, c)| c.ready) {
        let found = match c.half {
            None => (c.value, i, None),
            Some(half) => {
                let other = copies
                    .iter()
                    .enumerate()
                    .filter(|(_, o)| o.ready && mate(half)(o))
                    .max_by_key(|(_, o)| o.value);
                let Some((j, o)) = other else { continue };
                let (left, right) = if half.1 == Eye::Left { (i, j) } else { (j, i) };
                (c.value.max(o.value), left, Some(right))
            }
        };
        // Com a mesma nota, a metade repetida mais nova ganha da mais velha.
        let score = |b: (u64, usize, Option<usize>)| {
            (b.0, copies[b.1].value + b.2.map_or(0, |r| copies[r].value))
        };
        if best.is_none_or(|b| score(found) > score(b)) {
            best = Some(found);
        }
    }
    let mut choice = Choice {
        show: best.map(|(_, left, right)| (left, right)),
        ..Default::default()
    };
    let newest = copies.iter().max_by_key(|c| c.value);
    for (i, c) in copies.iter().enumerate().filter(|(_, c)| c.ready) {
        if best.is_some_and(|(_, l, r)| i == l || r == Some(i)) {
            continue;
        }
        let alone = c.half.is_some_and(|h| !copies.iter().any(mate(h)));
        let old = best.is_some_and(|(value, ..)| c.value < value);
        // O jogo já passou para outra imagem: a metade que falta não vem mais.
        let missed = alone && newest.is_some_and(|n| n.half.map(|h| h.0) != c.half.map(|h| h.0));
        let repeated = c.half.is_some()
            && copies
                .iter()
                .any(|o| o.ready && o.half == c.half && o.value > c.value);
        if old || missed || repeated {
            choice.free |= 1 << i;
            choice.broken += (alone && !repeated) as u32;
        }
    }
    choice
}

/// A última imagem de cada olho: qual foi, na conta de `ours`, e quando. As que servem aos dois ficam na primeira.
#[derive(Default)]
struct Lasts([Option<(u64, Shot, Instant)>; 2]);

impl Lasts {
    /// Quando uma imagem foi feita, e a anterior dela.
    fn next(
        &mut self,
        number: u64,
        shot: Option<Shot>,
        at: Instant,
    ) -> (Instant, Option<(Shot, Instant)>) {
        let Some(shot) = shot else {
            self.0 = [None; 2];
            return (at, None);
        };
        let (which, gap, at) = match shot {
            Shot::Half { pair, eye, .. } => {
                // As duas do par mostram o mesmo instante do jogo.
                let first = self.0[1 - eye.index()].filter(
                    |(_, other, _)| matches!(other, Shot::Half { pair: p, .. } if *p == pair),
                );
                (eye.index(), 2, first.map_or(at, |(_, _, then)| then))
            }
            _ => (0, 1, at),
        };
        // Só vale a vizinha: é dela que os vetores de movimento falam.
        let before = self.0[which]
            .replace((number, shot, at))
            .filter(|(n, ..)| n + gap == number)
            .map(|(_, shot, at)| (shot, at));
        (at, before)
    }
}

#[derive(Default)]
struct Inner {
    stopped: bool,
    /// O jogo manda uma imagem por olho.
    pairs: bool,
    depth: Option<DepthShape>,
    warned_depth: bool,
    overlay: Option<DepthShape>,
    warned_overlay: bool,
    motion: Option<DepthShape>,
    /// As últimas imagens do jogo, copiadas ou não.
    last: Lasts,
    source: Option<Source>,
    slots: Option<Slots>,
    /// Swapchains que vimos nascer, com a fila.
    created: VecDeque<(usize, ID3D12CommandQueue)>,
    /// Cor declarada por swapchain.
    colors: VecDeque<(usize, DXGI_COLOR_SPACE_TYPE)>,
    /// Device da swapchain cuja fila ainda não conhecemos.
    search: Option<ID3D12Device>,
    search_presents: u32,
    /// Swapchain que quer o lugar da atual: endereço, quadros da atual quando começou e quadros dela.
    rival: (usize, u64, u32),
    gate: Gate,
    notes: u32,
    errors: u32,
    over: Over,
}

/// O que se escreve por cima da imagem do jogo.
#[derive(Default)]
struct Over {
    board: Option<Board>,
    /// Já foi, neste quadro.
    written: bool,
}

/// O jogo disse que esta imagem é HDR?
fn declared_hdr(colors: &VecDeque<(usize, DXGI_COLOR_SPACE_TYPE)>, address: usize) -> bool {
    let declared = colors.iter().rev().find(|(a, _)| *a == address);
    declared.is_some_and(|(_, c)| *c == DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020)
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct Counters {
    pub presents: u64,
    pub copied: u64,
    pub skipped: u64,
    /// Imagens inteiras do mundo entregues à thread de VR: um par, ou uma que serve aos dois olhos.
    pub images: u64,
    /// Pares entregues à thread de VR, e metades que nunca tiveram a outra.
    pub pairs: u64,
    pub broken: u64,
    /// Imagens com alguma parte de outro quadro, que não foram usadas.
    pub refused: u64,
}

pub struct Capture {
    log: Log,
    image_head: ImageHead,
    image_read: ImageRead,
    image_shot: ImageShot,
    image_depth: ImageDepth,
    image_overlay: ImageOverlay,
    image_whole: ImageWhole,
    /// O headset está mostrando: vale a pena copiar.
    want: AtomicBool,
    known: AtomicUsize,
    /// A janela da swapchain acompanhada.
    window: Mutex<Option<Window>>,
    /// Quadros da swapchain acompanhada.
    ours: AtomicU64,
    searching: AtomicBool,
    lost: AtomicBool,
    presents: AtomicU64,
    copied: AtomicU64,
    skipped: AtomicU64,
    images: AtomicU64,
    pairs: AtomicU64,
    broken: AtomicU64,
    refused: AtomicU64,
    /// A última imagem do jogo foi recusada.
    refusing: AtomicBool,
    /// Fora de `inner`: um quadro conta mesmo com ela ocupada.
    cadence: Mutex<Cadence>,
    inner: Mutex<Inner>,
    /// Imagens devolvidas com o jogo dentro do `Present`: voltam ao lugar assim que der.
    returned: Mutex<Vec<(Taken, bool)>>,
    /// Filas `DIRECT` vistas em uso durante a busca, a mais recente no fim.
    queues: Mutex<Vec<ID3D12CommandQueue>>,
    failure: Mutex<Option<String>>,
}

fn is_lost(e: &windows::core::Error) -> bool {
    [
        DXGI_ERROR_DEVICE_REMOVED,
        DXGI_ERROR_DEVICE_RESET,
        DXGI_ERROR_DEVICE_HUNG,
    ]
    .contains(&e.code())
}

impl Capture {
    pub fn new(
        log: Log,
        image_head: ImageHead,
        image_read: ImageRead,
        image_shot: ImageShot,
        image_depth: ImageDepth,
        image_overlay: ImageOverlay,
        image_whole: ImageWhole,
    ) -> Self {
        Self {
            log,
            image_head,
            image_read,
            image_shot,
            image_depth,
            image_overlay,
            image_whole,
            want: AtomicBool::new(false),
            known: AtomicUsize::new(0),
            window: Mutex::new(None),
            ours: AtomicU64::new(0),
            searching: AtomicBool::new(false),
            lost: AtomicBool::new(false),
            presents: AtomicU64::new(0),
            copied: AtomicU64::new(0),
            skipped: AtomicU64::new(0),
            images: AtomicU64::new(0),
            pairs: AtomicU64::new(0),
            broken: AtomicU64::new(0),
            refused: AtomicU64::new(0),
            refusing: AtomicBool::new(false),
            cadence: Mutex::default(),
            inner: Mutex::default(),
            returned: Mutex::default(),
            queues: Mutex::default(),
            failure: Mutex::default(),
        }
    }

    fn lock(&self) -> MutexGuard<'_, Inner> {
        self.inner.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// Para a thread de VR: `None` se o jogo está dentro do `Present`. Ele pode travar ali, e o headset não espera por ele.
    fn try_lock(&self) -> Option<MutexGuard<'_, Inner>> {
        let mut inner = match self.inner.try_lock() {
            Ok(inner) => inner,
            Err(TryLockError::Poisoned(e)) => e.into_inner(),
            Err(TryLockError::WouldBlock) => return None,
        };
        self.settle(&mut inner);
        Some(inner)
    }

    fn cadence(&self) -> MutexGuard<'_, Cadence> {
        self.cadence.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// O tempo dos quadros novos do jogo desde a última pergunta.
    pub(crate) fn measured(&self) -> Vec<Measured> {
        self.cadence().take()
    }

    fn returned(&self) -> MutexGuard<'_, Vec<(Taken, bool)>> {
        (self.returned.lock()).unwrap_or_else(PoisonError::into_inner)
    }

    /// Põe no lugar o que foi devolvido. Sempre antes de trocar os lugares: `retire` precisa saber até onde a GPU lê.
    fn settle(&self, inner: &mut Inner) {
        for (taken, used) in self.returned().drain(..) {
            // Lugares trocados enquanto ela estava fora: a imagem é dos antigos, e some com ela.
            if let Some(slots) = &mut inner.slots
                && slots.read.as_raw() == taken.read.as_raw()
                && let Some(slot) = slots.items.get_mut(taken.index)
            {
                slot.state = State::Free;
                if used {
                    slot.read_until = taken.value;
                }
            }
        }
    }

    // ---- chamado pelos desvios, nas threads do jogo ----

    pub fn after_present(&self, swapchain: usize) {
        if self.known.load(Acquire) == swapchain {
            crate::guest::after();
            mb_latency::service::after_present();
        }
    }

    pub fn before_present(&self, swapchain: &IDXGISwapChain) {
        let address = swapchain.as_raw() as usize;
        self.presents.fetch_add(1, Relaxed);
        if self.lost.load(Acquire) {
            return;
        }
        if self.known.load(Acquire) == address {
            self.ours.fetch_add(1, Relaxed);
            mb_latency::service::before_present();
            if mb_menu::perf::on() {
                mb_menu::perf::frame(Instant::now(), (self.image_read)());
            }
            if !self.want.load(Acquire) && !crate::notice::any() {
                self.cadence().pause();
                return;
            }
        }
        // SAFETY: swapchain viva, dentro do `Present` dela.
        let window = || unsafe { swapchain.GetDesc() }.map(|d| d.OutputWindow);
        if self.known.load(Acquire) != address && window().is_ok_and(crate::intel::is_ours) {
            return;
        }
        let now = Instant::now();
        let Ok(mut inner) = self.inner.try_lock() else {
            self.skipped.fetch_add(1, Relaxed);
            if self.known.load(Acquire) == address {
                self.cadence().unseen(now);
            }
            return;
        };
        if inner.stopped {
            return;
        }
        let done = self.present(&mut inner, swapchain, address, now);
        self.finish(&mut inner, swapchain, address);
        match done {
            Ok(()) => inner.errors = 0,
            Err(e) if is_lost(&e) => {
                drop(inner);
                self.device_lost(&e.message());
            }
            Err(e) => {
                inner.errors += 1;
                if inner.errors == MAX_ERRORS {
                    self.fail(format!("não consegui copiar a imagem do jogo: {e}"));
                }
            }
        }
    }

    /// Escreve os avisos em `buffer`. Uma falha aqui não tira nada do resto.
    fn write(&self, over: &mut Over, source: &Source, buffer: &ID3D12Resource, hdr: bool) {
        if !crate::notice::any() || over.written {
            return;
        }
        over.board.take_if(|b| !b.serves(&source.device));
        let board = (over.board).get_or_insert_with(|| Board::new(&source.device));
        board.draw(&source.queue, buffer, source.image, hdr);
        over.written = true;
        if let Some(why) = crate::notice::trouble() {
            self.log
                .line(format!("sem avisos por cima da imagem: {why}"));
        }
    }

    /// Depois da nossa cópia: o que vai por cima da imagem, só no monitor.
    fn finish(&self, inner: &mut Inner, swapchain: &IDXGISwapChain, address: usize) {
        let Some(source) = inner.source.as_ref().filter(|s| s.swapchain == address) else {
            return;
        };
        let buffer = || -> Result<ID3D12Resource> {
            // SAFETY: a swapchain é a do jogo, dentro do `Present` dele.
            unsafe {
                let swapchain: IDXGISwapChain3 = swapchain.cast()?;
                swapchain.GetBuffer(swapchain.GetCurrentBackBufferIndex())
            }
        };
        let hdr = declared_hdr(&inner.colors, address);
        if crate::notice::any()
            && !crate::guest::is_watching()
            && let Ok(buffer) = buffer()
        {
            self.write(&mut inner.over, source, &buffer, hdr);
        }
        inner.over.written = false;
        #[cfg(debug_assertions)]
        if crate::tape::is_armed()
            && !crate::over::LIVE.load(Relaxed)
            && let Ok(buffer) = buffer()
        {
            crate::tape::shown(&source.queue, &buffer);
        }
    }

    fn present(
        &self,
        inner: &mut Inner,
        swapchain: &IDXGISwapChain,
        address: usize,
        now: Instant,
    ) -> Result<()> {
        // Swapchain de Direct3D 11 (vídeo, outro programa): não é a do jogo.
        // SAFETY: (toda a função) objetos vivos durante o `Present`; quem chama é a thread que pode usá-los.
        let Ok(device) = (unsafe { swapchain.GetDevice::<ID3D12Device>() }) else {
            return Ok(());
        };
        let swapchain: IDXGISwapChain3 = swapchain.cast()?;
        let ours = inner
            .source
            .as_ref()
            .is_some_and(|s| s.swapchain == address && s.device.as_raw() == device.as_raw());
        if !ours && !self.adopt(inner, &swapchain, address, &device)? {
            return Ok(());
        }
        let buffer: ID3D12Resource =
            unsafe { swapchain.GetBuffer(swapchain.GetCurrentBackBufferIndex()) }?;
        let desc = unsafe { buffer.GetDesc() };
        let image = Image {
            width: desc.Width as u32,
            height: desc.Height,
            format: desc.Format,
        };
        let declared = inner
            .colors
            .iter()
            .rev()
            .find(|(a, _)| *a == address)
            .map(|(_, c)| *c);
        let Inner {
            source,
            slots,
            pairs,
            depth: depth_shape,
            warned_depth,
            overlay: overlay_shape,
            warned_overlay,
            motion: motion_shape,
            last,
            gate,
            over,
            ..
        } = inner;
        let Some(source) = source else { return Ok(()) };
        if source.image != image {
            source.image = image;
            source.hdr_output = hdr_output(&swapchain);
        }
        let color = Color {
            format: image.format,
            declared,
            hdr_output: source.hdr_output,
        };
        if !self.want.load(Acquire) {
            self.cadence().pause();
            return Ok(());
        }
        // Quem cria os lugares é a thread de VR; até lá os quadros passam.
        let Some(slots) = slots
            .as_mut()
            .filter(|s| s.shape.image == image && s.device.as_raw() == source.device.as_raw())
        else {
            self.cadence().pause();
            return Ok(());
        };
        let shot = (self.image_shot)();
        let refuses = gate.refuses((self.image_whole)(), Instant::now());
        self.refusing.store(refuses, Release);
        let size = (image.width, image.height);
        if refuses {
            self.refused.fetch_add(1, Relaxed);
            self.cadence().image(now, shot, true, size);
            return Ok(());
        }
        // A mesma imagem para os dois olhos é uma tela, também a virtual: os avisos vão junto. Num olho só, seriam um borrão.
        if shot.is_none() {
            let hdr = declared == Some(DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020);
            self.write(over, source, &buffer, hdr);
        }
        // Os vetores de movimento falam do intervalo entre as cenas, não entre os `Present`.
        let read = (self.image_read)();
        mb_menu::pace::exact(read.is_some());
        let at = read.unwrap_or_else(Instant::now);
        let (at, before) = last.next(self.ours.load(Relaxed), shot, at);
        // A partir daqui a thread de VR troca os lugares pelos que faltam.
        *pairs |= matches!(shot, Some(Shot::Half { .. }));
        let mut depth = (self.image_depth)();
        if let Some(d) = &depth {
            let shape = DepthShape::of(&d.texture, d.area);
            if shape.is_none() && !std::mem::replace(warned_depth, true) {
                self.log
                    .line("não sei copiar a profundidade que o jogo entrega; seguindo sem ela");
            }
            *depth_shape = shape.or(*depth_shape);
            if shape.is_none() || slots.shape.depth != shape {
                depth = None;
            }
        }
        if let Some(d) = &mut depth {
            let shape = (d.motion.as_ref()).and_then(|m| DepthShape::of_motion(&m.texture, m.area));
            *motion_shape = shape.or(*motion_shape);
            if shape.is_none() || slots.shape.motion != shape {
                d.motion = None;
            }
        }
        let mut overlay = (self.image_overlay)();
        if let Some(o) = &overlay {
            // SAFETY: textura viva.
            let d = unsafe { o.texture.GetDesc() };
            let shape = DepthShape::of_color(&o.texture, [0, 0, d.Width as u32, d.Height]);
            if shape.is_none() {
                if !std::mem::replace(warned_overlay, true) {
                    self.log
                        .line("não sei copiar o HUD que o jogo entrega; seguindo sem ele");
                }
                overlay = None;
            } else if slots.shape.overlay != shape {
                // Sem lugar para o HUD ainda: a imagem nova entra sem ele.
                *overlay_shape = shape;
                overlay = None;
            }
        }
        let head = (self.image_head)();
        self.cadence().image(now, shot, head.is_some(), size);
        let made = Made {
            at,
            head,
            shot,
            before,
        };
        let extras = (depth, overlay);
        let (sent, broken) = slots.copy(&source.queue, &buffer, color, made, extras)?;
        if crate::over::covers() {
            crate::guest::before(&source.queue, &buffer, image);
        }
        self.broken.fetch_add(broken as u64, Relaxed);
        if sent {
            self.copied.fetch_add(1, Relaxed);
        } else {
            self.skipped.fetch_add(1, Relaxed);
        }
        Ok(())
    }

    /// Passa a acompanhar esta swapchain, se for a do jogo e se a fila dela for conhecida.
    fn adopt(
        &self,
        inner: &mut Inner,
        swapchain: &IDXGISwapChain3,
        address: usize,
        device: &ID3D12Device,
    ) -> Result<bool> {
        // SAFETY: (toda a função) swapchain e device vivos durante o `Present`.
        let desc = unsafe { swapchain.GetDesc1() }?;
        if desc.Width < MIN_SIDE
            || desc.Height < MIN_SIDE
            || unsafe { device.GetDeviceRemovedReason() }.is_err()
        {
            return Ok(false);
        }
        let area = |w: u32, h: u32| w as u64 * h as u64;
        if let Some(current) = &inner.source
            && current.swapchain != address
            && area(desc.Width, desc.Height) <= area(current.image.width, current.image.height)
        {
            let ours = self.ours.load(Relaxed);
            let (rival, since, count) = &mut inner.rival;
            if (*rival, *since) != (address, ours) {
                (*rival, *since, *count) = (address, ours, 0);
            }
            *count += 1;
            if *count < TAKEOVER {
                return Ok(false);
            }
        }
        let born = inner
            .created
            .iter()
            .rev()
            .find(|(a, q)| {
                *a == address && gpu::queue_device(q).is_some_and(|d| gpu::same(&d, device))
            })
            .map(|(_, q)| q.clone());
        // SAFETY: device vivo durante o `Present`.
        let card = unsafe { device.GetAdapterLuid() };
        mb_menu::perf::adapter(i64::from(card.HighPart) << 32 | i64::from(card.LowPart));
        let (queue, how) = match born {
            Some(q) => (q, "vista na criação"),
            None => match self.search_queue(inner, swapchain, device) {
                Some(found) => found,
                None => return Ok(false),
            },
        };
        let image = Image {
            width: desc.Width,
            height: desc.Height,
            format: desc.Format,
        };
        inner.notes += 1;
        if inner.notes <= MAX_NOTES {
            self.log.line(format!(
                "imagem do jogo: {}x{}, formato {}, fila {how}",
                image.width, image.height, image.format.0
            ));
        }
        if let Ok(d) = unsafe { swapchain.GetDesc() } {
            crate::fit::note(Window::new(d.OutputWindow));
            *self.window.lock().unwrap_or_else(PoisonError::into_inner) =
                Window::new(d.OutputWindow);
        }
        mb_latency::service::gpu(Some(mb_latency::Gpu::D3d12(device.clone(), queue.clone())));
        inner.source = Some(Source {
            swapchain: address,
            device: device.clone(),
            queue,
            image,
            hdr_output: hdr_output(swapchain),
        });
        #[cfg(debug_assertions)]
        crate::lost::watch(device, &self.log);
        inner.search = None;
        inner.search_presents = 0;
        self.searching.store(false, Release);
        self.queues().clear();
        self.known.store(address, Release);
        Ok(true)
    }

    /// Entramos depois da criação da swapchain, e o DXGI não diz qual é a fila dela. As filas em uso são anotadas por
    /// um gancho temporário; a certa é a que aparece dentro do objeto da swapchain.
    fn search_queue(
        &self,
        inner: &mut Inner,
        swapchain: &IDXGISwapChain3,
        device: &ID3D12Device,
    ) -> Option<(ID3D12CommandQueue, &'static str)> {
        if inner
            .search
            .as_ref()
            .is_none_or(|d| d.as_raw() != device.as_raw())
        {
            inner.search = Some(device.clone());
            inner.search_presents = 0;
        }
        self.searching.store(true, Release);
        let candidates: Vec<_> = self
            .queues()
            .iter()
            .filter(|q| gpu::queue_device(q).is_some_and(|d| gpu::same(&d, device)))
            .cloned()
            .collect();
        let last = candidates.last()?;
        inner.search_presents += 1;
        let words = read_object(swapchain.as_raw());
        let hits =
            |q: &ID3D12CommandQueue| words.iter().filter(|w| **w == q.as_raw() as usize).count();
        if let Some(best) = candidates.iter().max_by_key(|q| hits(q))
            && hits(best) > 0
        {
            return Some((best.clone(), "achada na swapchain"));
        }
        // TODO(fase-11, comum): nunca visto; se aparecer no log, o objeto da swapchain mudou nesta versão do Windows.
        (inner.search_presents > SEARCH_PRESENTS)
            .then(|| (last.clone(), "suposta: a última usada antes do Present"))
    }

    fn queues(&self) -> MutexGuard<'_, Vec<ID3D12CommandQueue>> {
        self.queues.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// Uma fila recebeu comandos. Só interessa durante a busca.
    pub fn queue_used(&self, queue: &ID3D12CommandQueue) {
        if !self.searching.load(Acquire) {
            return;
        }
        let Ok(mut queues) = self.queues.try_lock() else {
            return;
        };
        if let Some(i) = queues.iter().position(|q| q.as_raw() == queue.as_raw()) {
            queues[i..].rotate_left(1);
        } else if queues.len() < 64
            // SAFETY: fila viva durante a chamada do jogo.
            && unsafe { queue.GetDesc() }.Type == D3D12_COMMAND_LIST_TYPE_DIRECT
        {
            queues.push(queue.clone());
        }
    }

    /// O jogo criou uma swapchain com `device` (no D3D12, é a fila).
    pub fn created(&self, swapchain: usize, device: &windows::core::IUnknown) {
        let Ok(queue) = device.cast::<ID3D12CommandQueue>() else {
            return;
        };
        let mut inner = self.lock();
        if inner.stopped {
            return;
        }
        // O endereço pode ser o de uma swapchain que já morreu: o que se sabia dela não vale mais.
        inner.created.retain(|(a, _)| *a != swapchain);
        inner.colors.retain(|(a, _)| *a != swapchain);
        if inner
            .source
            .as_ref()
            .is_some_and(|s| s.swapchain == swapchain)
        {
            inner.source = None;
            self.known.store(0, Release);
        }
        if inner.created.len() == REMEMBERED {
            inner.created.pop_front();
        }
        inner.created.push_back((swapchain, queue));
    }

    /// O jogo trocou as filas de uma swapchain (`ResizeBuffers1`).
    pub fn queue_changed(&self, swapchain: usize, queue: &windows::core::IUnknown) {
        let declared = self
            .lock()
            .colors
            .iter()
            .find(|(a, _)| *a == swapchain)
            .map(|(_, c)| *c);
        self.created(swapchain, queue);
        if let Some(c) = declared {
            self.color_space(swapchain, c);
        }
    }

    pub fn color_space(&self, swapchain: usize, color: DXGI_COLOR_SPACE_TYPE) {
        let mut inner = self.lock();
        inner.colors.retain(|(a, _)| *a != swapchain);
        if inner.colors.len() == REMEMBERED {
            inner.colors.pop_front();
        }
        inner.colors.push_back((swapchain, color));
    }

    /// Antes de o jogo trocar os buffers, a GPU precisa ter terminado de copiá-los.
    pub fn before_resize(&self, swapchain: usize) {
        if self.known.load(Acquire) != swapchain {
            return;
        }
        crate::guest::before_resize();
        if let Some(slots) = &self.lock().slots
            && !gpu::wait(&slots.copied, slots.copies, RESIZE_WAIT_MS)
        {
            self.log
                .line("a GPU demorou a soltar a imagem antes de o jogo mudar a resolução");
        }
    }

    /// Solta o device na hora: enquanto alguém o segura, o D3D12 devolve o mesmo device perdido a quem pede um novo.
    pub fn device_lost(&self, reason: &str) {
        if self.lost.swap(true, AcqRel) {
            return;
        }
        let mut inner = self.lock();
        let why = (inner.source.as_ref()).map_or(String::new(), |s| crate::lost::why(&s.device));
        self.log
            .line(format!("o jogo perdeu a placa de vídeo: {reason} {why}"));
        self.forget(&mut inner);
        crate::guest::forget();
    }

    // ---- chamado pela thread de VR ----

    pub fn is_lost(&self) -> bool {
        self.lost.load(Acquire)
    }

    pub fn fail(&self, reason: String) {
        self.failure
            .lock()
            .unwrap_or_else(PoisonError::into_inner)
            .get_or_insert(reason);
    }

    pub fn failure(&self) -> Option<String> {
        self.failure
            .lock()
            .unwrap_or_else(PoisonError::into_inner)
            .clone()
    }

    pub fn set_want(&self, want: bool) {
        self.want.store(want, Release);
    }

    pub fn is_stopped(&self) -> bool {
        self.lock().stopped
    }

    /// Device e imagem do jogo, quando já conhecidos e o jogo não está no `Present`.
    pub fn source(&self) -> Option<(ID3D12Device, Image)> {
        let inner = self.try_lock()?;
        inner.source.as_ref().map(|s| (s.device.clone(), s.image))
    }

    /// Já se sabe qual é a imagem do jogo? Ao contrário de [`Capture::source`], responde também com ele dentro do `Present`.
    pub fn is_known(&self) -> bool {
        self.known.load(Acquire) != 0
    }

    /// Device cuja fila de apresentação ainda procuramos. `None` = o jogo está no `Present`, não dá para saber.
    pub fn searching(&self) -> Option<Option<ID3D12Device>> {
        Some(self.try_lock()?.search.clone())
    }

    pub fn counters(&self) -> Counters {
        Counters {
            presents: self.presents.load(Relaxed),
            copied: self.copied.load(Relaxed),
            skipped: self.skipped.load(Relaxed),
            images: self.images.load(Relaxed),
            pairs: self.pairs.load(Relaxed),
            broken: self.broken.load(Relaxed),
            refused: self.refused.load(Relaxed),
        }
    }

    /// Está segurando a última imagem inteira: não dá para saber como o jogo andou desde ela.
    pub fn refusing(&self) -> bool {
        self.refusing.load(Acquire)
    }

    /// Deixa os lugares como a imagem atual pede. Aloca aqui, e não no `Present`, para o jogo não engasgar.
    pub fn prepare(&self) -> Result<()> {
        let Some((device, image)) = self.source() else {
            return Ok(());
        };
        let shape = {
            let Some(inner) = self.try_lock() else {
                return Ok(());
            };
            let shape = Shape {
                image,
                pairs: inner.pairs,
                depth: inner.depth,
                overlay: inner.overlay,
                motion: inner.motion,
            };
            let fits = |s: &Slots| s.shape == shape && s.device.as_raw() == device.as_raw();
            if inner.slots.as_ref().is_some_and(fits) {
                return Ok(());
            }
            shape
        };
        let new = Slots::new(device, shape)?;
        let old = {
            // Ocupada: os novos ainda não foram usados, e na próxima volta há outros.
            let Some(mut inner) = self.try_lock().filter(|i| !i.stopped) else {
                return Ok(());
            };
            inner.slots.replace(new)
        };
        retire(old, &self.log);
        Ok(())
    }

    /// A imagem inteira mais nova já pronta na GPU. `None` se não há nada mais novo que a última entregue, ou se falta
    /// um olho, ou se o jogo está no `Present`: a última continua valendo.
    pub fn take(&self) -> Option<Picture> {
        let mut inner = self.try_lock()?;
        let slots = inner.slots.as_mut()?;
        let (show, broken) = slots.newest_ready();
        self.broken.fetch_add(broken as u64, Relaxed);
        let (left, right) = show?;
        let world = slots.items[left].made.shot.is_some();
        self.images.fetch_add(world as u64, Relaxed);
        self.pairs.fetch_add(right.is_some() as u64, Relaxed);
        Some(Picture {
            left: slots.lend(left),
            right: right.map(|i| slots.lend(i)),
        })
    }

    /// `used`: a fila de VR vai sinalizar `read` de cada imagem.
    pub fn give_back(&self, picture: Picture, used: bool) {
        let images = [Some(picture.left), picture.right];
        self.returned()
            .extend(images.into_iter().flatten().map(|taken| (taken, used)));
        drop(self.try_lock());
    }

    fn forget(&self, inner: &mut Inner) {
        self.want.store(false, Release);
        self.known.store(0, Release);
        self.searching.store(false, Release);
        mb_latency::service::gpu(None);
        inner.over.board = None;
        inner.source = None;
        inner.search = None;
        inner.search_presents = 0;
        inner.created.clear();
        inner.colors.clear();
        self.queues().clear();
    }

    /// Solta as cópias, depois que a GPU terminar com elas.
    pub fn clear(&self) {
        let old = {
            let mut inner = self.lock();
            self.settle(&mut inner);
            inner.slots.take()
        };
        retire(old, &self.log);
    }

    /// A janela em que o jogo mostra a imagem.
    pub fn window(&self) -> Option<Window> {
        (self.window.lock().unwrap_or_else(PoisonError::into_inner)).clone()
    }

    /// A janela do jogo, se ela existia e foi destruída.
    pub fn closed_window(&self) -> Option<Window> {
        let window = self.window.lock().unwrap_or_else(PoisonError::into_inner);
        window.clone().filter(|w| !w.exists())
    }

    /// Volta a procurar o jogo depois de perder o device.
    pub fn rearm(&self) {
        self.lost.store(false, Release);
    }

    /// Fim: nenhuma cópia nova, nada mais preso na GPU, nenhuma referência ao jogo.
    pub fn stop(&self) {
        let mut inner = self.lock();
        inner.stopped = true;
        self.forget(&mut inner);
        drop(inner);
        self.clear();
    }
}

impl Slots {
    fn new(device: ID3D12Device, shape: Shape) -> Result<Self> {
        let image = shape.image;
        let count = if shape.pairs { PAIR_SLOTS } else { SLOTS };
        let mut items = Vec::with_capacity(count);
        for _ in 0..count {
            let texture = Self::texture(&device, (image.width, image.height), image.format)?;
            let depth = shape
                .depth
                .map(|d| Self::texture(&device, (d.width, d.height), d.format))
                .transpose()?;
            let motion = shape.motion.map(|m| m.texture(&device)).transpose()?;
            let overlay = shape.overlay.map(|o| o.texture(&device)).transpose()?;
            let (allocator, list) = gpu::command_list(&device)?;
            items.push(Slot {
                texture,
                allocator,
                list,
                state: State::Free,
                color: Color {
                    format: image.format,
                    declared: None,
                    hdr_output: false,
                },
                made: Made {
                    at: Instant::now(),
                    head: None,
                    shot: None,
                    before: None,
                },
                depth,
                depth_from: None,
                motion,
                overlay,
                overlay_from: None,
                read_until: 0,
            });
        }
        // SAFETY: device vivo.
        let fence = || unsafe { device.CreateFence::<ID3D12Fence>(0, D3D12_FENCE_FLAG_NONE) };
        Ok(Self {
            copied: fence()?,
            read: fence()?,
            device,
            shape,
            items,
            copies: 0,
            reads: 0,
        })
    }

    fn texture(
        device: &ID3D12Device,
        (width, height): (u32, u32),
        format: DXGI_FORMAT,
    ) -> Result<ID3D12Resource> {
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
            Width: width as u64,
            Height: height,
            DepthOrArraySize: 1,
            MipLevels: 1,
            Format: format,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            ..Default::default()
        };
        let heap = D3D12_HEAP_PROPERTIES {
            Type: D3D12_HEAP_TYPE_DEFAULT,
            ..Default::default()
        };
        let mut texture: Option<ID3D12Resource> = None;
        // SAFETY: device vivo; as estruturas vivem até o fim da chamada.
        unsafe {
            device.CreateCommittedResource(
                &heap,
                D3D12_HEAP_FLAG_NONE,
                &desc,
                D3D12_RESOURCE_STATE_COMMON,
                None,
                &mut texture,
            )?;
        }
        texture.ok_or_else(windows::core::Error::empty)
    }

    /// Solta as cópias prontas que já ficaram velhas. Devolve a imagem mais nova e quantas metades se perderam.
    fn newest_ready(&mut self) -> (Option<(usize, Option<usize>)>, u32) {
        // SAFETY: fence viva.
        let done = unsafe { self.copied.GetCompletedValue() };
        let mut copies = [Copied::default(); PAIR_SLOTS];
        let mut places = [0; PAIR_SLOTS];
        let mut count = 0;
        for (i, s) in self.items.iter().enumerate() {
            let State::Copied(value) = s.state else {
                continue;
            };
            places[count] = i;
            copies[count] = Copied {
                value,
                ready: value <= done,
                half: match s.made.shot {
                    Some(Shot::Half { pair, eye, .. }) => Some((pair, eye)),
                    _ => None,
                },
            };
            count += 1;
        }
        let choice = choose(&copies[..count]);
        for (n, place) in places[..count].iter().enumerate() {
            if choice.free & (1 << n) != 0 {
                self.items[*place].state = State::Free;
            }
        }
        let show = choice
            .show
            .map(|(left, right)| (places[left], right.map(|r| places[r])));
        (show, choice.broken)
    }

    /// Entrega um lugar pronto à thread de VR.
    fn lend(&mut self, index: usize) -> Taken {
        self.reads += 1;
        let slot = &mut self.items[index];
        slot.state = State::Reading;
        let depth = slot.depth_from.as_ref().zip(slot.depth.as_ref());
        let overlay = slot.overlay_from.as_ref().zip(slot.overlay.as_ref());
        Taken {
            texture: slot.texture.clone(),
            image: self.shape.image,
            color: slot.color,
            head: slot.made.head,
            shot: slot.made.shot,
            at: slot.made.at,
            before: slot.made.before,
            depth: depth.and_then(|(from, texture)| {
                // SAFETY: textura viva.
                let format = unsafe { texture.GetDesc() }.Format;
                Some(TakenDepth {
                    marked: false,
                    texture: texture.clone(),
                    format: depth_formats(format)?.1,
                    near: from.near,
                    far: from.far,
                    reversed: from.reversed,
                    area: from.area,
                    hands: from.hands,
                    camera: from.camera,
                    motion: from.motion.as_ref().zip(slot.motion.as_ref()).map(
                        |(from, texture)| {
                            TakenMotion {
                                texture: texture.clone(),
                                // SAFETY: textura viva.
                                format: unsafe { texture.GetDesc() }.Format,
                                area: from.area,
                                scale: from.scale,
                            }
                        },
                    ),
                })
            }),
            overlay: overlay.map(|(from, texture)| Overlay {
                texture: texture.clone(),
                ..*from
            }),
            read: self.read.clone(),
            value: self.reads,
            index,
        }
    }

    /// Envia a cópia. `false` se não há lugar livre. Devolve também quantas metades se perderam. A profundidade e a
    /// camada já são do tamanho dos lugares.
    fn copy(
        &mut self,
        queue: &ID3D12CommandQueue,
        buffer: &ID3D12Resource,
        color: Color,
        made: Made,
        (depth, overlay): (Option<Depth>, Option<Overlay>),
    ) -> Result<(bool, u32)> {
        let (_, broken) = self.newest_ready();
        // SAFETY: fence viva.
        let read = unsafe { self.read.GetCompletedValue() };
        let Some(slot) = self
            .items
            .iter_mut()
            .find(|s| s.state == State::Free && s.read_until <= read)
        else {
            return Ok((false, broken));
        };
        // SAFETY: a GPU terminou com este alocador e esta textura (lugar livre). O backbuffer está em `PRESENT`, como
        // o DXGI exige aqui, e volta para `PRESENT`. O jogo não o solta antes de a GPU terminar: ver `before_resize`.
        unsafe {
            slot.allocator.Reset()?;
            slot.list.Reset(&slot.allocator, None)?;
            let (from, to) = (
                D3D12_RESOURCE_STATE_COPY_SOURCE,
                D3D12_RESOURCE_STATE_COPY_DEST,
            );
            gpu::transition(&slot.list, buffer, D3D12_RESOURCE_STATE_PRESENT, from);
            gpu::transition(&slot.list, &slot.texture, D3D12_RESOURCE_STATE_COMMON, to);
            slot.list.CopyTextureRegion(
                &gpu::first_subresource(&slot.texture),
                0,
                0,
                0,
                &gpu::first_subresource(buffer),
                None,
            );
            gpu::transition(&slot.list, &slot.texture, to, D3D12_RESOURCE_STATE_COMMON);
            gpu::transition(&slot.list, buffer, from, D3D12_RESOURCE_STATE_PRESENT);
            let depth_copy = depth.as_ref().zip(slot.depth.as_ref());
            let overlay_copy = overlay.as_ref().zip(slot.overlay.as_ref());
            let motion: Option<&Motion> = depth.as_ref().and_then(|d| d.motion.as_ref());
            let motion_copy = motion.zip(slot.motion.as_ref());
            let extras = [
                motion_copy.map(|(m, copy)| (&m.texture, m.state, copy)),
                depth_copy.map(|(d, copy)| (&d.texture, d.state, copy)),
                overlay_copy.map(|(o, copy)| (&o.texture, D3D12_RESOURCE_STATE_COMMON, copy)),
            ];
            for (source, state, copy) in extras.into_iter().flatten() {
                // Um estado que já permite copiar não precisa mudar, e o D3D12 recusa a troca por ele mesmo.
                let change = !state.contains(from);
                if change {
                    gpu::transition(&slot.list, source, state, from);
                }
                gpu::transition(&slot.list, copy, D3D12_RESOURCE_STATE_COMMON, to);
                slot.list.CopyTextureRegion(
                    &gpu::first_subresource(copy),
                    0,
                    0,
                    0,
                    &gpu::first_subresource(source),
                    None,
                );
                gpu::transition(&slot.list, copy, to, D3D12_RESOURCE_STATE_COMMON);
                if change {
                    gpu::transition(&slot.list, source, from, state);
                }
            }
            slot.list.Close()?;
            queue.ExecuteCommandLists(&[Some(slot.list.cast()?)]);
            self.copies += 1;
            slot.state = State::Copied(self.copies);
            slot.color = color;
            slot.made = made;
            slot.depth_from = depth;
            slot.overlay_from = overlay;
            queue.Signal(&self.copied, self.copies)?;
        }
        Ok((true, broken))
    }
}

fn retire(slots: Option<Slots>, log: &Log) {
    let Some(slots) = slots else { return };
    let read_until = slots.items.iter().map(|s| s.read_until).max().unwrap_or(0);
    if !gpu::wait(&slots.copied, slots.copies, GPU_WAIT_MS)
        || !gpu::wait(&slots.read, read_until, GPU_WAIT_MS)
    {
        // Soltar algo que a GPU ainda usa derrubaria o jogo; vazar não.
        log.line("a GPU não terminou a tempo; a memória das cópias fica reservada");
        std::mem::forget(slots);
        mb_vr::openxr::LEAKED.store(true, Release);
    }
}

/// O monitor da janela está em HDR?
fn hdr_output(swapchain: &IDXGISwapChain3) -> bool {
    // SAFETY: swapchain viva; só consulta.
    unsafe { swapchain.GetContainingOutput() }
        .and_then(|o| o.cast::<IDXGIOutput6>())
        // SAFETY: saída viva; só consulta.
        .and_then(|o| unsafe { o.GetDesc1() })
        .is_ok_and(|d| d.ColorSpace == DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020)
}

/// Começo do objeto, em palavras. Lido pelo Windows, que recusa um endereço ruim em vez de derrubar o processo.
fn read_object(object: *mut c_void) -> Vec<usize> {
    let mut words = vec![0usize; SCAN / size_of::<usize>()];
    for size in [SCAN, SCAN / 4] {
        // SAFETY: o destino tem `SCAN` bytes.
        let read = unsafe {
            ReadProcessMemory(
                GetCurrentProcess(),
                object,
                words.as_mut_ptr().cast(),
                size,
                None,
            )
        };
        if read.is_ok() {
            words.truncate(size / size_of::<usize>());
            return words;
        }
    }
    Vec::new()
}

#[cfg(test)]
mod tests {
    use std::sync::Arc;

    use super::*;
    use crate::gpu_de_teste::{Gpu, transicao};

    fn copia(value: u64, half: Option<(u64, Eye)>) -> Copied {
        Copied {
            value,
            ready: true,
            half,
        }
    }

    /// Com o jogo no `Present`, a thread do monitor achava que não o conhecia e dormia 20 ms: quanto mais quadros por segundo, mais
    /// vezes, e acima de 100 metade das imagens se perdia.
    #[test]
    fn a_busy_game_is_still_known() {
        let capture = Capture::new(
            Log::new(|_| {}),
            Arc::new(|| None),
            Arc::new(|| None),
            Arc::new(|| None),
            Arc::new(|| None),
            Arc::new(|| None),
            Arc::new(|| true),
        );
        assert!(!capture.is_known());
        capture.known.store(1, Release);
        let _in_present = capture.lock();
        assert!(capture.source().is_none());
        assert!(capture.is_known());
    }

    #[test]
    fn each_eye_remembers_its_own_last_image() {
        let start = Instant::now();
        let at = |ms| start + std::time::Duration::from_millis(ms);
        let half = |pair, eye| Shot::Half {
            pair,
            eye,
            view: mb_vr::View {
                pose: Pose::IDENTITY,
                fov: mb_vr::math::Fov {
                    left: -0.8,
                    right: 0.8,
                    up: 0.8,
                    down: -0.8,
                },
            },
        };
        let (l, r) = (Eye::Left, Eye::Right);
        let mut last = Lasts::default();
        assert_eq!(last.next(1, Some(half(1, l)), at(0)), (at(0), None));
        // O segundo olho é do mesmo instante, por mais tarde que chegue.
        assert_eq!(last.next(2, Some(half(1, r)), at(8)), (at(0), None));
        let left = last.next(3, Some(half(2, l)), at(16));
        assert_eq!(left, (at(16), Some((half(1, l), at(0)))));
        let right = last.next(4, Some(half(2, r)), at(24));
        assert_eq!(right, (at(16), Some((half(1, r), at(0)))));
        // Faltou um par: a de antes não é vizinha.
        assert_eq!(last.next(7, Some(half(4, l)), at(48)), (at(48), None));
        last.next(8, None, at(56));
        assert_eq!(last.next(9, Some(half(5, l)), at(64)), (at(64), None));
    }

    #[test]
    fn so_pares_completos_aparecem() {
        use Eye::{Left as E, Right as D};
        let escolha = |lista: &[(u64, Option<(u64, Eye)>)]| {
            let c = choose(&lista.iter().map(|&(v, h)| copia(v, h)).collect::<Vec<_>>());
            (c.show, c.free, c.broken)
        };
        // Uma imagem só: a mais nova, e as velhas saem.
        assert_eq!(escolha(&[]), (None, 0, 0));
        assert_eq!(escolha(&[(2, None), (1, None)]), (Some((0, None)), 0b10, 0));
        // Metade espera a outra. Completo, o esquerdo vem primeiro, em qualquer ordem de chegada.
        assert_eq!(escolha(&[(1, Some((7, D)))]), (None, 0, 0));
        assert_eq!(
            escolha(&[(1, Some((7, D))), (2, Some((7, E)))]),
            (Some((1, Some(0))), 0, 0)
        );
        // Um par pronto e metade do seguinte: mostra o pronto e guarda a metade.
        assert_eq!(
            escolha(&[(3, Some((8, E))), (1, Some((7, E))), (2, Some((7, D)))]),
            (Some((1, Some(2))), 0, 0)
        );
        // Dois pares: o mais novo, e nenhuma metade conta como perdida.
        assert_eq!(
            escolha(&[
                (1, Some((7, E))),
                (2, Some((7, D))),
                (3, Some((8, E))),
                (4, Some((8, D)))
            ]),
            (Some((2, Some(3))), 0b11, 0)
        );
        // O outro olho nunca veio: a metade sai quando chega algo de outro par, para não ocupar lugar.
        assert_eq!(
            escolha(&[(1, Some((7, E))), (2, Some((8, E)))]),
            (None, 0b1, 1)
        );
        assert_eq!(
            escolha(&[(1, Some((7, E))), (2, None)]),
            (Some((1, None)), 0b1, 1)
        );
        // Olho repetido: vale o mais novo.
        assert_eq!(
            escolha(&[(1, Some((7, E))), (2, Some((7, E))), (3, Some((7, D)))]),
            (Some((1, Some(2))), 0b1, 0)
        );
        // A outra metade ainda está na GPU: espera.
        let mut lista = [copia(1, Some((7, E))), copia(2, Some((7, D)))];
        lista[1].ready = false;
        assert_eq!(choose(&lista), Choice::default());
    }

    /// Lê um pixel de 32 bits da primeira subimagem, de uma textura em `COMMON`.
    fn ler(gpu: &mut Gpu, textura: &ID3D12Resource) -> f32 {
        // SAFETY: objetos vivos até o fim da função, que espera a GPU; as estruturas vivem durante as chamadas.
        unsafe {
            let mut lugar = D3D12_PLACED_SUBRESOURCE_FOOTPRINT::default();
            let mut total = 0;
            let desc = textura.GetDesc();
            gpu.device.GetCopyableFootprints(
                &desc,
                0,
                1,
                0,
                Some(&mut lugar),
                None,
                None,
                Some(&mut total),
            );
            let mut destino: Option<ID3D12Resource> = None;
            gpu.device
                .CreateCommittedResource(
                    &D3D12_HEAP_PROPERTIES {
                        Type: D3D12_HEAP_TYPE_READBACK,
                        ..Default::default()
                    },
                    D3D12_HEAP_FLAG_NONE,
                    &D3D12_RESOURCE_DESC {
                        Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
                        Width: total,
                        Height: 1,
                        DepthOrArraySize: 1,
                        MipLevels: 1,
                        SampleDesc: DXGI_SAMPLE_DESC {
                            Count: 1,
                            Quality: 0,
                        },
                        Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
                        ..Default::default()
                    },
                    D3D12_RESOURCE_STATE_COPY_DEST,
                    None,
                    &mut destino,
                )
                .unwrap();
            let destino = destino.unwrap();
            let mut para = gpu::first_subresource(&destino);
            para.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
            para.Anonymous.PlacedFootprint = lugar;
            gpu.enviar(|l| {
                l.CopyTextureRegion(&para, 0, 0, 0, &gpu::first_subresource(textura), None)
            })
            .unwrap();
            gpu.esperar().unwrap();
            let mut dados = std::ptr::null_mut();
            destino.Map(0, None, Some(&mut dados)).unwrap();
            let valor = dados.cast::<f32>().read();
            destino.Unmap(0, None);
            valor
        }
    }

    #[test]
    fn a_profundidade_vai_junto_com_a_cor() {
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, std::env::var_os("MB_VR_DEPURAR").is_some()).unwrap();
        for formato in [DXGI_FORMAT_D32_FLOAT, DXGI_FORMAT_D32_FLOAT_S8X24_UINT] {
            let image = Image {
                width: 64,
                height: 32,
                format: DXGI_FORMAT_R8G8B8A8_UNORM,
            };
            let cor = gpu
                .textura(
                    (64, 32),
                    image.format,
                    D3D12_RESOURCE_FLAG_NONE,
                    D3D12_RESOURCE_STATE_PRESENT,
                    None,
                )
                .unwrap();
            // Menor que a cor, como com o upscaling ligado.
            let texture = gpu
                .textura(
                    (40, 20),
                    formato,
                    D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL,
                    D3D12_RESOURCE_STATE_DEPTH_WRITE,
                    None,
                )
                .unwrap();
            let vistas = gpu.descritores(D3D12_DESCRIPTOR_HEAP_TYPE_DSV, 1).unwrap();
            // SAFETY: recursos vivos até o fim do teste.
            unsafe {
                let vista = vistas.GetCPUDescriptorHandleForHeapStart();
                gpu.device.CreateDepthStencilView(&texture, None, vista);
                gpu.enviar(|l| {
                    l.ClearDepthStencilView(vista, D3D12_CLEAR_FLAG_DEPTH, 0.25, 0, None);
                    transicao(
                        l,
                        &texture,
                        D3D12_RESOURCE_STATE_DEPTH_WRITE,
                        D3D12_RESOURCE_STATE_DEPTH_READ,
                    );
                })
                .unwrap();
            }
            let depth = Depth {
                state: D3D12_RESOURCE_STATE_DEPTH_READ,
                near: 0.1,
                far: None,
                reversed: true,
                area: [0, 0, 40, 20],
                hands: None,
                camera: None,
                motion: None,
                texture,
            };
            let shape = Shape {
                image,
                pairs: false,
                depth: DepthShape::of(&depth.texture, depth.area),
                overlay: None,
                motion: None,
            };
            assert!(shape.depth.is_some());
            let mut slots = Slots::new(gpu.device.clone(), shape).unwrap();
            let color = Color {
                format: image.format,
                declared: None,
                hdr_output: false,
            };
            // Duas vezes: a primeira cópia tem de devolver a profundidade ao estado dela.
            for _ in 0..2 {
                let queue = gpu.queue.clone();
                let copy = slots.copy(
                    &queue,
                    &cor,
                    color,
                    Made {
                        at: Instant::now(),
                        head: None,
                        shot: None,
                        before: None,
                    },
                    (Some(depth.clone()), None),
                );
                assert_eq!(copy.unwrap(), (true, 0));
            }
            assert!(gpu::wait(&slots.copied, slots.copies, GPU_WAIT_MS));
            let (left, right) = slots.newest_ready().0.unwrap();
            assert_eq!(right, None);
            let taken = slots.lend(left).depth.unwrap();
            assert_eq!((taken.near, taken.far, taken.reversed), (0.1, None, true));
            assert_eq!(ler(&mut gpu, &taken.texture), 0.25, "{formato:?}");
            // Um quadro sem profundidade não herda a do anterior.
            let queue = gpu.queue.clone();
            slots
                .copy(
                    &queue,
                    &cor,
                    color,
                    Made {
                        at: Instant::now(),
                        head: None,
                        shot: None,
                        before: None,
                    },
                    (None, None),
                )
                .unwrap();
            assert!(gpu::wait(&slots.copied, slots.copies, GPU_WAIT_MS));
            let (left, _) = slots.newest_ready().0.unwrap();
            assert!(slots.lend(left).depth.is_none());
        }
        let avisos = gpu.avisos();
        assert!(avisos.is_empty(), "{avisos:#?}");
    }
}
