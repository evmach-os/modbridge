//! O quadro do meio pela geração da NVIDIA: mostra o instante entre as duas últimas imagens do jogo e, em seguida, a nova.
//!
//! ```text
//!  imagem nova ─► feed ─► NVIDIA, um gerador por olho ─► cor do meio ─┐
//!              └► Ahead, meio intervalo para trás ─► profundidade dele ├─► Ahead ─► com os olhos onde estão agora
//!              └──────────────────────── depois ───────────────────────┘
//! ```
//!
//! Nada é adivinhado, então o que se mexe não deixa rastro. Custa segurar a imagem nova por um quadro do headset. A cabeça não paga
//! isso: as duas imagens são levadas para a posição atual dela, como na Reprojeção.

use std::path::PathBuf;
use std::sync::mpsc::{Receiver, TryRecvError, channel};
use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

use mb_dlss::middle::{Generator, Lens, Matrix, Next, Shape};
use mb_dlss::{D3d12, Runtime};
use mb_vr::math::{Pose, Quat, Vec3};
use mb_vr::{View, math::Fov};
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::DXGI_ERROR_WAIT_TIMEOUT;
use windows::core::{Error, Interface, Result};

use crate::ahead::{Ahead, Maker, Piece, inside, moved, pieces};
use crate::capture::{Image, Taken};
use crate::gpu::{self, Clock};
use crate::stereo::Shot;

const FILE: &str = "nvngx_dlssg.dll";
const IN_FLIGHT: usize = 3;
/// Na fila de desenho, os 3 ms da geração custavam quase 6 ao jogo.
const KIND: D3D12_COMMAND_LIST_TYPE = D3D12_COMMAND_LIST_TYPE_COMPUTE;
const WAIT_MS: u32 = 1000;
/// Preparar a biblioteca e os geradores, fora da thread de VR.
const PREPARE_MS: u32 = 20_000;
/// O do meio fica até esta parte do intervalo do jogo. Com duas imagens do headset por intervalo, é uma para cada.
const UNTIL: f32 = 0.3;
/// Quantas imagens seguidas a biblioteca precisa ter depois de um corte. Com uma só, a do meio sai quase igual à nova.
const SETTLED: u32 = 2;
/// Com menos quadros do headset que isto por imagem do jogo, a do meio tomaria o lugar da nova.
const ROOM: f32 = 1.25;
/// Imagens mais espaçadas que isto (22 por segundo) não têm um meio que valha a pena.
const SLOWEST: Duration = Duration::from_millis(45);
/// A lente que abre ou fecha mais que isto de uma imagem para a outra, em radianos, é de outra cena. Um zoom rápido a 30 por segundo fica abaixo.
const OTHER_LENS: f32 = 0.1;

/// Quadros do headset com a imagem do meio e com a do jogo, para o console de desenvolvimento.
#[cfg(debug_assertions)]
pub static SHOWN: [std::sync::atomic::AtomicU32; 2] =
    [const { std::sync::atomic::AtomicU32::new(0) }; 2];

#[cfg(debug_assertions)]
fn count(which: usize) {
    SHOWN[which].fetch_add(1, std::sync::atomic::Ordering::Relaxed);
}

/// A imagem do meio ainda é a da vez? `since`: desde que a nova chegou; `whole`: entre as duas do jogo; `tick`: entre dois quadros
/// do headset.
fn is_early(since: Duration, whole: Duration, tick: Duration) -> bool {
    whole > tick.mul_f32(ROOM) && since < whole.mul_f32(UNTIL)
}

/// Mais uma imagem: `follows` = ela continua a de antes.
fn joined(before: u32, follows: bool) -> u32 {
    if follows { before.saturating_add(1) } else { 0 }
}

type Made = std::result::Result<Vec<Generator<'static>>, String>;

enum Engine {
    Preparing(Receiver<Made>),
    Ready(Vec<Generator<'static>>),
}

struct Frame {
    allocator: ID3D12CommandAllocator,
    list: ID3D12GraphicsCommandList,
    done: u64,
    /// O que este quadro lê, vivo até a GPU terminar.
    sources: Vec<ID3D12Resource>,
}

/// O que depende do tamanho e do formato das imagens.
struct Work {
    image: Image,
    shape: Shape,
    /// Uma por olho, do tamanho da imagem inteira. A primeira recebe a parte da outra no fim.
    outputs: Vec<ID3D12Resource>,
    engine: Engine,
}

pub struct Halfway {
    device: ID3D12Device,
    /// A de VR, e a que gera.
    queue: ID3D12CommandQueue,
    aside: ID3D12CommandQueue,
    /// A de VR já leu a imagem do meio anterior.
    read: ID3D12Fence,
    frames: Vec<Frame>,
    fence: ID3D12Fence,
    sent: u64,
    clock: Clock,
    work: Option<Work>,
    /// A última imagem entregue: quando o jogo a começou e a câmera dela.
    last: Option<(Instant, Option<Pose>)>,
    /// Quantas imagens seguidas a biblioteca já juntou à anterior.
    joined: u32,
    /// Quando a última imagem apareceu pela primeira vez, e o quadro do headset anterior.
    arrived: Option<Instant>,
    stepped: Option<Instant>,
    /// De onde se vê a do meio, enquanto ela vale.
    middle: Option<Shot>,
    /// Acha a profundidade da imagem do meio.
    under: Ahead,
    /// Leva o que vai ser mostrado para onde os olhos estão.
    here: Ahead,
}

fn failed(text: impl Into<String>) -> Error {
    Error::new(windows::Win32::Foundation::E_FAIL, text.into())
}

/// Onde podem estar os arquivos da NVIDIA: as pastas do DLSS do mod e a do jogo.
fn folders() -> Vec<PathBuf> {
    let mut all = mb_dlss::service::folders();
    let game = std::env::current_exe();
    all.extend(game.ok().and_then(|exe| Some(exe.parent()?.to_path_buf())));
    all
}

/// Uma por device, de pé até o processo fechar.
fn runtime(device: &ID3D12Device) -> std::result::Result<&'static Runtime<D3d12>, String> {
    static ONE: Mutex<Option<(usize, &'static Runtime<D3d12>)>> = Mutex::new(None);
    let mut one = ONE.lock().unwrap_or_else(PoisonError::into_inner);
    let id = device.as_raw() as usize;
    if let Some((of, ready)) = *one
        && of == id
    {
        return Ok(ready);
    }
    let folders = folders();
    // Sem o arquivo, o driver oferece uma cópia dele que diz servir, mas recusa todo quadro.
    if !folders.iter().any(|f| f.join(FILE).is_file()) {
        return Err(format!("falta o arquivo {FILE}"));
    }
    let folders: Vec<_> = folders.iter().map(PathBuf::as_path).collect();
    let ready: &'static _ = Box::leak(Box::new(Runtime::start(
        device,
        &folders,
        &std::env::temp_dir(),
    )?));
    *one = Some((id, ready));
    Ok(ready)
}

/// Os geradores de `count` olhos, prontos para usar. Leva de décimos a alguns segundos.
fn prepare(device: &ID3D12Device, shape: Shape, count: usize) -> Made {
    let runtime = runtime(device)?;
    let text = |e: Error| e.to_string();
    let queue = gpu::compute_queue(device).map_err(text)?;
    let (allocator, list) = gpu::command_list_for(device, KIND).map_err(text)?;
    // SAFETY: objetos deste device, vivos até a fence chegar.
    unsafe {
        list.Reset(&allocator, None).map_err(text)?;
        let made: Made = (0..count)
            .map(|_| runtime.generator(&list, shape))
            .collect();
        list.Close().map_err(text)?;
        let made = made?;
        let fence: ID3D12Fence = device.CreateFence(0, D3D12_FENCE_FLAG_NONE).map_err(text)?;
        queue.ExecuteCommandLists(&[Some(list.cast().map_err(text)?)]);
        queue.Signal(&fence, 1).map_err(text)?;
        if !gpu::wait(&fence, 1, PREPARE_MS) {
            // A placa ainda pode estar usando tudo isto.
            gpu::leak(&queue);
            gpu::leak(&allocator);
            gpu::leak(&list);
            gpu::leak(&fence);
            std::mem::forget(made);
            return Err("a placa não terminou de preparar a geração".into());
        }
        Ok(made)
    }
}

/// Dos nossos eixos (a frente é −Z) para os da biblioteca (a frente é +Z).
fn flip(v: Vec3) -> [f32; 3] {
    [v.x, v.y, -v.z]
}

/// Dos eixos da câmera para a imagem, e a volta.
fn projection(fov: Fov, [a, b]: [f32; 2]) -> [Matrix; 2] {
    let [l, r, u, d] = [fov.left, fov.right, fov.up, fov.down].map(f32::tan);
    let (x, y) = (2.0 / (r - l), 2.0 / (u - d));
    [
        [
            [x, 0.0, 0.0, 0.0],
            [0.0, y, 0.0, 0.0],
            [-(r + l) / (r - l), -(u + d) / (u - d), -b / a, 1.0],
            [0.0, 0.0, 1.0 / a, 0.0],
        ],
        [
            [1.0 / x, 0.0, 0.0, 0.0],
            [0.0, 1.0 / y, 0.0, 0.0],
            [0.0, 0.0, 0.0, a],
            [(r + l) / 2.0, (u + d) / 2.0, 1.0, b],
        ],
    ]
}

/// A câmera de um olho, `step`, que leva um ponto dos eixos dela para os da imagem anterior, e `old`, a abertura que a anterior tinha.
fn lens(
    View { pose, fov }: View,
    step: Pose,
    old: Fov,
    inverse_metres: [f32; 2],
    far: Option<f32>,
) -> Lens {
    let Fov {
        left,
        right,
        up,
        down,
    } = fov;
    let [l, r, u, d] = [left, right, up, down].map(f32::tan);
    let [a, b] = inverse_metres;
    let [view_to_clip, clip_to_view] = projection(fov, inverse_metres);
    let [old_to_clip, clip_to_old] = projection(old, inverse_metres);
    let through = |from: &Matrix, step: Pose, to: &Matrix| {
        let axes = [Vec3::RIGHT, Vec3::UP, Vec3::FORWARD].map(|v| flip(step.rotation.rotate(v)));
        let mut m = [[0.0, 0.0, 0.0, 1.0]; 4];
        for (row, [x, y, z]) in m.iter_mut().zip(axes) {
            *row = [x, y, z, 0.0];
        }
        m[3][..3].copy_from_slice(&flip(step.position));
        times(&times(from, &m), to)
    };
    let axis = |v| flip(pose.rotation.rotate(v));
    let nearest = 1.0 / (a + b).max(b);
    Lens {
        view_to_clip,
        clip_to_view,
        clip_to_before: through(&clip_to_view, step, &old_to_clip),
        before_to_clip: through(&clip_to_old, step.inverse(), &view_to_clip),
        at: flip(pose.position),
        up: axis(Vec3::UP),
        right: axis(Vec3::RIGHT),
        ahead: axis(Vec3::FORWARD),
        near: nearest,
        far: far.unwrap_or(10_000.0),
        fov: up - down,
        aspect: (r - l) / (u - d),
    }
}

fn times(a: &Matrix, b: &Matrix) -> Matrix {
    std::array::from_fn(|i| std::array::from_fn(|j| (0..4).map(|k| a[i][k] * b[k][j]).sum()))
}

pub(crate) fn half(a: Pose, b: Pose) -> Pose {
    toward(a, b, 0.5)
}

/// De `a` para `b`, a parte `t` do caminho. Para giros pequenos, como os de uma imagem para outra.
pub(crate) fn toward(a: Pose, b: Pose, t: f32) -> Pose {
    let (p, q) = (a.rotation, b.rotation);
    // Soma do lado mais curto do giro.
    let dot = p.x * q.x + p.y * q.y + p.z * q.z + p.w * q.w;
    let (m, n) = (1.0 - t, if dot < 0.0 { -t } else { t });
    let turn = Quat::new(
        m * p.x + n * q.x,
        m * p.y + n * q.y,
        m * p.z + n * q.z,
        m * p.w + n * q.w,
    );
    Pose::new(a.position.lerp(b.position, t), turn.normalized())
}

/// A abertura no meio de um zoom. `None` = é outra lente.
fn half_fov(a: Fov, b: Fov) -> Option<Fov> {
    let mid = |a: f32, b: f32| {
        ((a - b).abs() < OTHER_LENS).then_some(if a == b { b } else { (a + b) / 2.0 })
    };
    Some(Fov {
        left: mid(a.left, b.left)?,
        right: mid(a.right, b.right)?,
        up: mid(a.up, b.up)?,
        down: mid(a.down, b.down)?,
    })
}

/// De onde se vê o instante entre `old` e `new`. `None` = feitas de jeitos diferentes, ou com outra lente. Um jogo abre e fecha a lente aos
/// poucos, ao mirar ou ao entrar num lugar apertado: isso não é um corte, e a geração segue.
fn between(old: Shot, new: Shot) -> Option<Shot> {
    let mid = |a: View, b: View| {
        Some(View {
            pose: half(a.pose, b.pose),
            fov: half_fov(a.fov, b.fov)?,
        })
    };
    let both = |a: [View; 2], b: [View; 2]| Some([mid(a[0], b[0])?, mid(a[1], b[1])?]);
    match (old, new) {
        (
            Shot::One {
                main: m,
                image: a,
                views: x,
            },
            Shot::One { main, image, views },
        ) if m == main => Some(Shot::One {
            main,
            image: mid(a, image)?,
            views: both(x, views)?,
        }),
        (Shot::Same { views: a }, Shot::Same { views }) => Some(Shot::Same {
            views: both(a, views)?,
        }),
        (Shot::Both { views: a }, Shot::Both { views }) => Some(Shot::Both {
            views: both(a, views)?,
        }),
        (
            Shot::Half {
                eye: e, view: a, ..
            },
            Shot::Half { pair, eye, view },
        ) if e == eye => Some(Shot::Half {
            pair,
            eye,
            view: mid(a, view)?,
        }),
        _ => None,
    }
}

impl Halfway {
    /// `queue`: a fila de VR.
    pub fn new(device: &ID3D12Device, queue: &ID3D12CommandQueue) -> Result<Self> {
        let aside = gpu::compute_queue(device)?;
        let frames = (0..IN_FLIGHT)
            .map(|_| {
                gpu::command_list_for(device, KIND).map(|(allocator, list)| Frame {
                    allocator,
                    list,
                    done: 0,
                    sources: Vec::new(),
                })
            })
            .collect::<Result<Vec<_>>>()?;
        Ok(Self {
            frames,
            // SAFETY: device vivo.
            fence: unsafe { device.CreateFence(0, D3D12_FENCE_FLAG_NONE) }?,
            sent: 0,
            // SAFETY: idem.
            read: unsafe { device.CreateFence(0, D3D12_FENCE_FLAG_NONE) }?,
            clock: Clock::new(device, &aside, IN_FLIGHT)?,
            aside,
            work: None,
            last: None,
            joined: 0,
            arrived: None,
            stepped: None,
            middle: None,
            under: Ahead::new(device, queue)?,
            here: Ahead::new(device, queue)?,
            device: device.clone(),
            queue: queue.clone(),
        })
    }

    fn wait(&self, value: u64) -> Result<()> {
        if gpu::wait(&self.fence, value, WAIT_MS) {
            return Ok(());
        }
        Err(Error::new(
            DXGI_ERROR_WAIT_TIMEOUT,
            "a GPU não terminou o quadro do meio anterior",
        ))
    }

    /// Os geradores já servem para esta imagem?
    fn ready(&mut self, image: Image, shape: Shape, eyes: usize) -> Result<bool> {
        let same = |w: &Work| (w.image, w.shape, w.outputs.len()) == (image, shape, eyes);
        if !self.work.as_ref().is_some_and(same) {
            self.wait(self.sent)?;
            self.work = None;
            if !gpu::writable(&self.device, image.format) {
                let format = image.format.0;
                return Err(failed(format!("a placa não escreve no formato {format}")));
            }
            let size = (image.width, image.height);
            let flags = D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            let outputs = (0..eyes)
                .map(|_| gpu::texture(&self.device, size, image.format, flags))
                .collect::<Result<_>>()?;
            let (tell, hear) = channel();
            let device = self.device.clone();
            std::thread::Builder::new()
                .name("modbridge-geracao".into())
                .spawn(move || tell.send(prepare(&device, shape, eyes)))
                .map_err(|e| failed(e.to_string()))?;
            self.work = Some(Work {
                image,
                shape,
                outputs,
                engine: Engine::Preparing(hear),
            });
        }
        let Some(work) = &mut self.work else {
            return Ok(false);
        };
        if let Engine::Preparing(hear) = &work.engine {
            match hear.try_recv() {
                Ok(made) => work.engine = Engine::Ready(made.map_err(failed)?),
                Err(TryRecvError::Empty) => return Ok(false),
                Err(e) => return Err(failed(e.to_string())),
            }
            // A história começa nesta imagem.
            self.last = None;
        }
        Ok(true)
    }

    /// Entrega uma imagem nova do jogo. Cada uma, uma vez, na ordem.
    fn feed(&mut self, taken: &Taken) -> Result<()> {
        let camera = taken.depth.as_ref().and_then(|d| d.camera);
        let last = self.last.replace((taken.at, camera));
        self.middle = None;
        let (Some(shot), Some(depth)) = (taken.shot, &taken.depth) else {
            self.last = None;
            return Ok(());
        };
        let Some(motion) = &depth.motion else {
            self.last = None;
            return Ok(());
        };
        if depth.area[2..] != motion.area[2..] {
            return Err(failed(
                "a profundidade e os vetores têm tamanhos diferentes",
            ));
        }
        let pieces = pieces(shot);
        let whole = [0, 0, taken.image.width, taken.image.height];
        let cut = |area| {
            pieces
                .iter()
                .map(move |p| corner(area, p))
                .collect::<Vec<_>>()
        };
        let (colors, depths, motions) = (cut(whole), cut(depth.area), cut(motion.area));
        let shape = Shape {
            size: colors[0].1,
            format: taken.image.format,
            guides: depths[0].1,
            hdr: taken.color.hdr_output,
            depth_reversed: depth.reversed,
        };
        if !self.ready(taken.image, shape, pieces.len())? {
            self.last = None;
            return Ok(());
        }
        // A anterior é a que a biblioteca guardou?
        let follows = taken.before.filter(|(_, at)| {
            last.is_some_and(|(l, _)| l == *at) && taken.at.duration_since(*at) < SLOWEST
        });
        let middle = follows.and_then(|(old, _)| between(old, shot));
        // Com a câmera do jogo, andar com o controle também conta.
        let walked = last.and_then(|(_, old)| Some(old?.inverse() * camera?));
        let old = middle.and(taken.before).map(|(shot, _)| self::pieces(shot));
        let lenses: Vec<_> = pieces
            .iter()
            .enumerate()
            .map(|(i, p)| {
                let old = old.as_ref().map(|old| old[i].view);
                let fov = old.map_or(p.view.fov, |old| old.fov);
                let old = old.map(|old| old.pose.inverse() * p.view.pose);
                let step = old.map_or(Pose::IDENTITY, |head| walked.unwrap_or(head));
                lens(p.view, step, fov, depth.inverse_metres(), depth.far)
            })
            .collect();

        let i = self.sent as usize % IN_FLIGHT;
        self.wait(self.frames[i].done)?;
        if self.frames[i].done > 0 {
            self.clock.read(i);
        }
        let Some(Work {
            outputs,
            engine: Engine::Ready(eyes),
            ..
        }) = &mut self.work
        else {
            return Ok(());
        };
        let Frame {
            allocator, list, ..
        } = &self.frames[i];
        let inputs = [&taken.texture, &depth.texture, &motion.texture];
        let (rest, read) = (
            D3D12_RESOURCE_STATE_COMMON,
            D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,
        );
        let write = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        // SAFETY: a GPU terminou com este alocador; as texturas são deste device, estão em `COMMON` e vivem até a fence chegar.
        let drawn = unsafe {
            allocator.Reset()?;
            list.Reset(allocator, None)?;
            self.clock.start(list, i);
            inputs
                .iter()
                .for_each(|t| gpu::transition(list, t, rest, read));
            outputs
                .iter()
                .for_each(|t| gpu::transition(list, t, rest, write));
            let drawn: std::result::Result<Vec<()>, String> = eyes
                .iter_mut()
                .enumerate()
                .map(|(n, eye)| {
                    let next = Next {
                        color: &taken.texture,
                        color_from: colors[n].0,
                        depth: &depth.texture,
                        depth_from: depths[n].0,
                        motion: &motion.texture,
                        motion_from: motions[n].0,
                        motion_scale: [
                            motion.scale[0] * motion.area[2] as f32,
                            motion.scale[1] * motion.area[3] as f32,
                        ],
                        output: &outputs[n],
                        output_from: colors[n].0,
                        lens: &lenses[n],
                        reset: middle.is_none(),
                    };
                    eye.draw(list, &next)
                })
                .collect();
            inputs
                .iter()
                .for_each(|t| gpu::transition(list, t, read, rest));
            outputs
                .iter()
                .for_each(|t| gpu::transition(list, t, write, rest));
            // Fora da parte dele, cada gerador escreve a imagem nova: a do meio inteira se junta na primeira saída.
            let (from, to) = (
                D3D12_RESOURCE_STATE_COPY_SOURCE,
                D3D12_RESOURCE_STATE_COPY_DEST,
            );
            for n in 1..outputs.len() {
                let ([x, y], [w, h]) = colors[n];
                gpu::transition(list, &outputs[n], rest, from);
                gpu::transition(list, &outputs[0], rest, to);
                let part = D3D12_BOX {
                    left: x,
                    top: y,
                    front: 0,
                    right: x + w,
                    bottom: y + h,
                    back: 1,
                };
                let [a, b] = [0, n].map(|k| gpu::first_subresource(&outputs[k]));
                list.CopyTextureRegion(&a, x, y, 0, &b, Some(&part));
                gpu::transition(list, &outputs[n], from, rest);
                gpu::transition(list, &outputs[0], to, rest);
            }
            self.clock.end(list, i);
            list.Close()?;
            self.sent += 1;
            self.queue.Signal(&self.read, self.sent)?;
            self.aside.Wait(&self.read, self.sent)?;
            self.aside.ExecuteCommandLists(&[Some(list.cast()?)]);
            self.aside.Signal(&self.fence, self.sent)?;
            self.queue.Wait(&self.fence, self.sent)?;
            drawn
        };
        let frame = &mut self.frames[i];
        frame.done = self.sent;
        frame.sources = inputs.map(Clone::clone).to_vec();
        drawn.map_err(failed)?;
        self.joined = joined(self.joined, middle.is_some());
        self.middle = middle.filter(|_| self.joined >= SETTLED);
        Ok(())
    }

    /// O instante entre a imagem de antes e esta, visto do meio do caminho. `None` = não há, ou os geradores ainda não estão prontos.
    /// Vale até a próxima imagem.
    pub(crate) fn between(&mut self, taken: &Taken) -> Result<Option<ID3D12Resource>> {
        self.feed(taken)?;
        let output = self.work.as_ref().and_then(|w| w.outputs.first());
        Ok(self.middle.and(output.cloned()))
    }

    /// A do meio, com a profundidade dela. As texturas valem até a próxima imagem do jogo.
    fn show_middle(&mut self, taken: &Taken, shot: Shot) -> Result<Option<Taken>> {
        let Some(under) = self.under.seen_from(taken, shot, -0.5)? else {
            return Ok(None);
        };
        let output = self.work.as_ref().and_then(|w| w.outputs.first());
        let (Some(color), Some(depth)) = (output, under.depth) else {
            return Ok(None);
        };
        Ok(Some(taken.with(color.clone(), shot, depth)))
    }
}

/// Onde começa a parte de um olho em `area`, e o tamanho dela.
fn corner(area: [u32; 4], piece: &Piece) -> ([u32; 2], [u32; 2]) {
    let [x, y, w, h] = inside(area, piece.part.window()).map(|v| v as u32);
    ([x, y], [w, h])
}

impl Maker for Halfway {
    fn step(&mut self, taken: &Taken, now: [Vec3; 2], at: Instant) -> Result<Option<Taken>> {
        let tick = self.stepped.replace(at);
        let tick = tick.map_or(Duration::ZERO, |t| at.saturating_duration_since(t));
        if self.last.is_none_or(|(last, _)| last != taken.at) {
            if let Err(e) = self.feed(taken) {
                // A biblioteca não recebeu esta imagem: a história recomeça na próxima.
                self.last = None;
                return Err(e);
            }
            self.arrived = Some(at);
        }
        let whole = taken.before.map_or(Duration::ZERO, |(_, then)| {
            taken.at.saturating_duration_since(then)
        });
        let since = self
            .arrived
            .map_or(whole, |t| at.saturating_duration_since(t));
        let early = is_early(since, whole, tick);
        if let Some(shot) = self.middle.filter(|_| early)
            && let Some(middle) = self.show_middle(taken, shot)?
        {
            #[cfg(debug_assertions)]
            count(0);
            return self.here.seen_from(&middle, moved(shot, now), 0.0);
        }
        #[cfg(debug_assertions)]
        count(1);
        match taken.shot {
            Some(shot) => self.here.seen_from(taken, moved(shot, now), 0.0),
            None => Ok(None),
        }
    }

    fn spent(&mut self) -> Option<f64> {
        let ours = [self.under.spent(), self.here.spent()];
        let ours: f64 = ours.into_iter().flatten().sum();
        self.clock.mean().map(|theirs| theirs + ours)
    }
}

impl Drop for Halfway {
    fn drop(&mut self) {
        // Soltar um gerador em uso derruba o jogo.
        if self.wait(self.sent).is_err()
            && let Some(work) = self.work.take()
        {
            std::mem::forget(work);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::ahead::tests::{COR, captura, erra, foto, gravar, ler, olho};
    use crate::gpu_de_teste::Gpu;
    use mb_dlss::middle::IDENTITY;

    fn view() -> View {
        let fov = Fov {
            left: -0.8,
            right: 0.7,
            up: 0.6,
            down: -0.65,
        };
        let turn = Quat::from_yaw(0.4);
        View {
            pose: Pose::new(Vec3::new(1.0, 2.0, 3.0), turn),
            fov,
        }
    }

    fn close(a: &Matrix, b: &Matrix) {
        for (a, b) in a.iter().flatten().zip(b.iter().flatten()) {
            assert!((a - b).abs() < 1e-3, "{a} e {b}");
        }
    }

    #[test]
    fn each_image_of_the_game_gets_one_middle() {
        let ms = |v: f32| Duration::from_secs_f32(v / 1000.0);
        // Jogo entre 40 e 90 por segundo, headset a 120.
        for whole in [25.0, 19.0, 16.7, 11.2] {
            let ticks = (0..9).map(|n| n as f32 * 8.33).take_while(|t| *t < whole);
            let middles = ticks.filter(|t| is_early(ms(*t), ms(whole), ms(8.33)));
            assert_eq!(middles.count(), 1, "{whole}");
        }
        assert!(!is_early(ms(0.0), ms(8.4), ms(8.33)));
    }

    #[test]
    fn after_a_cut_the_middle_waits_for_one_more_image() {
        let mut n = 0;
        // Corte, duas seguidas, outro corte, três seguidas.
        let shown = [false, true, true, false, true, true, true].map(|follows| {
            n = joined(n, follows);
            n >= SETTLED
        });
        assert_eq!(shown, [false, false, true, false, false, true, true]);
    }

    #[test]
    fn the_lens_goes_and_comes_back() {
        let step = Pose::new(Vec3::new(0.01, 0.0, 0.02), Quat::from_yaw(0.03));
        for metres in [[50.0, 0.0], [20.0 - 0.001, 0.001], [0.001 - 20.0, 20.0]] {
            let l = lens(view(), step, view().fov, metres, None);
            close(&times(&l.view_to_clip, &l.clip_to_view), &IDENTITY);
            close(&times(&l.clip_to_before, &l.before_to_clip), &IDENTITY);
        }
    }

    /// Um ponto do mundo cai onde a matriz diz, nas duas imagens.
    #[test]
    fn a_point_is_found_in_the_image_before() {
        let now = view();
        // A lente também abriu um pouco.
        let mut old = view();
        old.pose = Pose::new(Vec3::new(0.95, 2.0, 3.1), Quat::from_yaw(0.35));
        (old.fov.left, old.fov.up) = (-0.77, 0.58);
        let step = old.pose.inverse() * now.pose;
        let l = lens(now, step, old.fov, [50.0, 0.0], None);
        let before = projection(old.fov, [50.0, 0.0])[0];
        let world = now.pose.transform_point(Vec3::new(0.3, -0.2, -2.0));
        let on = |pose: Pose, clip: &Matrix| {
            let p = flip(pose.inverse().transform_point(world));
            let row = [[p[0], p[1], p[2], 1.0], [0.0; 4], [0.0; 4], [0.0; 4]];
            let [x, y, z, w] = times(&row, clip)[0];
            [x / w, y / w, z / w, 1.0]
        };
        let row = [on(now.pose, &l.view_to_clip), [0.0; 4], [0.0; 4], [0.0; 4]];
        let [x, y, z, w] = times(&row, &l.clip_to_before)[0];
        for (a, b) in [x / w, y / w, z / w].into_iter().zip(on(old.pose, &before)) {
            assert!((a - b).abs() < 1e-3, "{a} e {b}");
        }
    }

    #[test]
    fn the_middle_is_seen_from_halfway() {
        let new = view();
        let mut old = new;
        old.pose = Pose::new(Vec3::new(3.0, 2.0, 3.0), Quat::from_yaw(0.2));
        // O mesmo giro, escrito ao contrário.
        let r = old.pose.rotation;
        old.pose.rotation = Quat::new(-r.x, -r.y, -r.z, -r.w);
        let both = |v| Shot::Both { views: [v; 2] };
        let Some(Shot::Both { views }) = between(both(old), both(new)) else {
            panic!()
        };
        assert!(views[1].pose.position.distance(Vec3::new(2.0, 2.0, 3.0)) < 1e-5);
        assert!((views[0].pose.rotation.heading() - Quat::from_yaw(0.3).heading()).abs() < 1e-4);
        assert!(between(both(old), Shot::Same { views: [new; 2] }).is_none());
    }

    #[test]
    fn a_zoom_is_not_a_cut() {
        let new = view();
        let both = |v| Shot::Same { views: [v; 2] };
        let mut old = new;
        old.fov.up += 0.02;
        let Some(Shot::Same { views }) = between(both(old), both(new)) else {
            panic!("a lente só abriu um pouco")
        };
        assert!((views[0].fov.up - new.fov.up - 0.01).abs() < 1e-6);
        assert_eq!(views[0].fov.left, new.fov.left);
        old.fov.up += 0.2;
        assert!(between(both(old), both(new)).is_none(), "outra cena");
    }

    /// A cena da Reprojeção, com a caixa andando: a imagem do meio é a de verdade naquele instante.
    #[test]
    #[ignore = "precisa de uma placa RTX 40 e dos arquivos do DLSS na pasta de MB_DLSS_PASTA"]
    fn the_middle_matches_the_real_one() {
        let folder = std::env::var("MB_DLSS_PASTA").unwrap();
        mb_dlss::service::configure(vec![folder.into()], |_| ());
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, false).unwrap();
        let mut maker = Halfway::new(&gpu.device, &gpu.queue).unwrap();
        let start = Instant::now();
        let step = 1.0 / 60.0;
        let (mut worst, mut seen) = (0f32, 0);
        for n in 1..400 {
            // Enquanto prepara, a cena não anda.
            let ready = matches!(
                maker.work,
                Some(Work {
                    engine: Engine::Ready(_),
                    ..
                })
            );
            let k = 13 + if ready { seen } else { 0 };
            let (now, old) = (k as f32 * step, (k - 1) as f32 * step);
            let mut taken = captura(&mut gpu, now, old, start, true);
            // Com uma imagem para os dois olhos, a de antes é do mesmo.
            let whole = |shot| match shot {
                Shot::Half { view, .. } => Shot::Same { views: [view; 2] },
                other => other,
            };
            taken.shot = taken.shot.map(whole);
            taken.before = taken.before.map(|(s, at)| (whole(s), at));
            let mid = (now + old) / 2.0;
            let eyes = [olho(mid).position; 2];
            let made = maker.step(&taken, eyes, taken.at).unwrap().unwrap();
            if !ready {
                assert!(maker.middle.is_none() && n < 399, "não ficou pronta");
                std::thread::sleep(Duration::from_millis(20));
                continue;
            }
            seen += 1;
            if maker.middle.is_none() {
                continue;
            }
            let Some(Shot::Same { views }) = made.shot else {
                panic!()
            };
            let right = foto(views[0].pose, mid);
            let image = ler(&mut gpu, &made.texture);
            let (wrong, still) = (erra(&image, &right), erra(&foto(olho(now), now), &right));
            println!("quadro {k}: {wrong:.2}%, a imagem nova no lugar dela {still:.2}%");
            gravar(&format!("meio-{k}.png"), &image);
            gravar(&format!("meio-{k}-certa.png"), &right);
            worst = worst.max(wrong / still);
            // Depois, a própria imagem nova.
            let later = taken.at + Duration::from_secs_f32(step / 2.0);
            let eyes = [olho(now).position; 2];
            let made = maker.step(&taken, eyes, later).unwrap().unwrap();
            assert!(erra(&ler(&mut gpu, &made.texture), &foto(olho(now), now)) < 1.0);
            if seen > 12 {
                break;
            }
        }
        assert!(seen > 12 && worst < 0.5, "{seen} vistos, {worst}");
        assert_eq!(COR, (640, 480));
        println!("{:?} ms de GPU por quadro", maker.spent());
    }

    /// O que a biblioteca entrega depois de um corte, imagem por imagem: diz se [`SETTLED`] é mesmo preciso.
    #[test]
    #[ignore = "precisa de uma placa RTX 40 e dos arquivos do DLSS na pasta de MB_DLSS_PASTA"]
    fn what_comes_out_after_a_cut() {
        let folder = std::env::var("MB_DLSS_PASTA").unwrap();
        mb_dlss::service::configure(vec![folder.into()], |_| ());
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, false).unwrap();
        let mut maker = Halfway::new(&gpu.device, &gpu.queue).unwrap();
        let (start, step) = (Instant::now(), 1.0 / 60.0);
        let give = |maker: &mut Halfway, gpu: &mut Gpu, k: i32| {
            let (now, old) = (k as f32 * step, (k - 1) as f32 * step);
            let mut taken = captura(gpu, now, old, start, true);
            let whole = |shot| match shot {
                Shot::Half { view, .. } => Shot::Same { views: [view; 2] },
                other => other,
            };
            taken.shot = taken.shot.map(whole);
            taken.before = taken.before.map(|(s, at)| (whole(s), at));
            maker.feed(&taken).unwrap();
            let ready = matches!(&maker.work, Some(w) if matches!(w.engine, Engine::Ready(_)));
            ready.then(|| {
                let made = ler(gpu, &maker.work.as_ref().unwrap().outputs[0]);
                let mid = (now + old) / 2.0;
                let right = foto(half(olho(old), olho(now)), mid);
                (erra(&made, &right), erra(&made, &foto(olho(now), now)))
            })
        };
        let patient = |n: i32| {
            std::thread::sleep(Duration::from_millis(20));
            assert!(n < 399, "não ficou pronta");
        };
        for n in 0..400 {
            if give(&mut maker, &mut gpu, 13).is_some() {
                break;
            }
            patient(n);
        }
        // Dois cortes, para não confundir o corte com o começo.
        for first in [20, 40] {
            for (n, k) in (first..first + 5).enumerate() {
                let (middle, new) = give(&mut maker, &mut gpu, k).unwrap();
                let shown = maker.middle.is_some();
                println!(
                    "{n} depois do corte: longe do meio {middle:.2}%, da nova {new:.2}%, mostrada: {shown}"
                );
                assert_eq!(shown, n as u32 >= SETTLED);
                assert!(!shown || middle < 2.0, "{middle}");
            }
        }
    }
}
